using System.Text;
using System.Text.Json;
using Pal.Build.Assets;
using Pal.Build.Packaging;
using Pal.Build.Tests.Fixtures;
using Pal.Core;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class EmbeddedAssetsGuardTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    private const string DualPresetExportConfig = """
        [preset.0]

        name="Windows Desktop"
        platform="Windows Desktop"
        export_filter="all_resources"
        exclude_filter="Assets/*, Editor/*, Samples/*, gdunit4_testadapter_v5/*"

        [preset.0.options]

        binary_format/architecture="x86_64"

        [preset.1]

        name="Android"
        platform="Android"
        export_filter="all_resources"
        exclude_filter="Assets/*, Editor/*, Samples/*, gdunit4_testadapter_v5/*"

        [preset.1.options]

        architectures/arm64-v8a=true
        """;

    [Fact]
    public async Task EnterAsync_AlreadyCanceled_LeavesPresetsAndExistingAssetsUntouched()
    {
        using var fixture = new FakeRepoFixture();
        var game = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        var preset = Path.Combine(game, "export_presets.cfg");
        var sentinel = Path.Combine(game, "Assets", "keep.txt");
        FakeRepoFixture.WriteFile(preset, DualPresetExportConfig);
        FakeRepoFixture.WriteFile(sentinel, "keep");
        var token = new CancellationToken(canceled: true);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop", token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(DualPresetExportConfig, File.ReadAllText(preset));
        Assert.Equal("keep", File.ReadAllText(sentinel));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnterAsync_GitFailureOmitsBothStreamsFromExceptionAndData(bool cancel)
    {
        using var fixture = new FakeRepoFixture();
        var game = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        var preset = Path.Combine(game, "export_presets.cfg");
        FakeRepoFixture.WriteFile(preset, DualPresetExportConfig);
        Directory.CreateDirectory(Path.Combine(fixture.RepoDir, ".git"));
        await using var control = cancel
            ? ProcessFixtureControl.WithLeaseReady(Path.Combine(fixture.RootDir, "status.lock"), expectInterruption: false)
            : null;
        var env = fixture.CreateIsolatedEnv(extra: control?.EnvironmentOverrides);
        fixture.WriteDiagnosticTool("git", env, "probe-key.jks probe-user", "probe-pass", cancel ? null : 23);
        using var scope = new ScopedEnvVars(env.Select(pair => (pair.Key, pair.Value)).ToArray());
        using var stop = new CancellationTokenSource();
        var pending = EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Android", stop.Token);
        if (control is not null)
        {
            await control.WaitForReadyAsync();
            stop.Cancel();
        }
        var error = await Record.ExceptionAsync(() => pending);
        if (control is not null)
        {
            // Cancellation owns only the shell, not its controlled writer.
            await control.VerifyAndReleaseInheritedWriterAsync(_ => { });
            var canceled = Assert.IsAssignableFrom<OperationCanceledException>(error);
            Assert.Equal(stop.Token, canceled.CancellationToken);
            Assert.True(canceled.Message.Contains("process exit confirmed", StringComparison.Ordinal));
            foreach (var key in new[] { "PartialStdOut", "PartialStdErr" })
                Assert.True(canceled.Data[key] as string == "<git status output omitted>", "Unsafe or missing partial Git diagnostic.");
        }
        else
        {
            var failure = Assert.IsType<InvalidOperationException>(error);
            Assert.True(failure.Message.Contains("git status exited 23", StringComparison.Ordinal));
        }
        Assert.False(error!.ToString().Contains("probe-", StringComparison.OrdinalIgnoreCase), "Git exception exposed signing data.");
        Assert.Equal(DualPresetExportConfig, File.ReadAllText(preset));
        Assert.False(Directory.Exists(Path.Combine(game, "Assets")));
    }

    [Fact]
    public async Task EnterAsync_DirtyExportPresetsInGitRepo_FailsClosedWithoutTouchingAssetsOrConfig()
    {
        using var fixture = new FakeRepoFixture();
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        FakeRepoFixture.WriteFile(exportPresetsPath, DualPresetExportConfig + "\n");
        await fixture.InitGitRepoAndCommitAsync();

        // Introduce an uncommitted local modification to export_presets.cfg.
        var dirtyContent = DualPresetExportConfig + "\n; local uncommitted edit\n";
        FakeRepoFixture.WriteFile(exportPresetsPath, dirtyContent);
        var dirtyBytes = File.ReadAllBytes(exportPresetsPath);

        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, _) = CreateFullyStagedFixture(staging.Root);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", rawDir), ("PAL_CACHE_DIR", cacheDir));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop"));

        Assert.Contains("export_presets.cfg", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("uncommitted", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.Equal(dirtyBytes, File.ReadAllBytes(exportPresetsPath));
    }

    [Theory]
    [InlineData("missing-staging")]
    [InlineData("missing-closure-audit")]
    public async Task EnterAsync_MissingOrStaleStaging_FailsClosedWithAssetsStageHint(string scenario)
    {
        using var fixture = new FakeRepoFixture();
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        FakeRepoFixture.WriteFile(exportPresetsPath, DualPresetExportConfig + "\n");
        await fixture.InitGitRepoAndCommitAsync();
        var originalBytes = File.ReadAllBytes(exportPresetsPath);

        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, stagingDir) = CreateFullyStagedFixture(staging.Root);
        if (scenario == "missing-staging")
        {
            Directory.Delete(stagingDir, recursive: true);
        }
        else
        {
            File.Delete(Path.Combine(stagingDir, ExternalAssetPackInspector.ClosureAuditStampRelPath));
        }

        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", rawDir), ("PAL_CACHE_DIR", cacheDir));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop"));

        Assert.Contains("make assets-stage", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.Equal(originalBytes, File.ReadAllBytes(exportPresetsPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StagedRemapOmitsUnsafeNames(bool copy)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        Assert.True(ExternalAssetPackInspector.InspectStagingReadiness().IsReady);
        var collect = typeof(EmbeddedAssetsGuard).GetMethod("CopyAllowedDomains",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .CreateDelegate<Func<string, string, int>>();
        foreach (string name in new[] { "sentinel\u202e", "sentinel\u2028", "sentinel make assets-pack", "sentinel make assets-stage" })
        {
            string file = Path.Combine(staging, "World", name + ".ReMaP");
            FakeRepoFixture.WriteFile(file, "[remap]");
            var error = Assert.Throws<InvalidOperationException>(() =>
            {
                if (copy) collect(staging, Path.Combine(fixture.RootDir, "target"));
                else ExternalAssetPackInspector.ValidateStagingReadyOrThrow();
            });
            Assert.True(!error.Message.Contains("sentinel", StringComparison.Ordinal), "Staged remap exposed unsafe name");
            Assert.Contains("Forbidden resource remap '<omitted>'", error.Message);
            Assert.Equal(2, error.Message.Split("make assets-stage").Length);
            Assert.DoesNotContain("make assets-pack", error.Message);
            File.Delete(file);
        }
    }

    [Fact]
    public void CopyAllowedDomainsRedactsLateCopyFailures()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        const string relative = "World/nested/late.res";
        FakeRepoFixture.WriteFile(Path.Combine(staging, relative), "synthetic");
        Assert.True(ExternalAssetPackInspector.InspectStagingReadiness().IsReady);

        var copy = typeof(EmbeddedAssetsGuard).GetMethod("CopyAllowedDomains",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .CreateDelegate<Func<string, string, int>>();
        string target = Path.Combine(fixture.RootDir, "private-target");
        string destination = Path.Combine(target, relative);
        Assert.True(copy(staging, target) > 0);
        Assert.Equal("synthetic", File.ReadAllText(destination));
        File.Delete(destination);
        Directory.CreateDirectory(destination);
        var failure = Record.Exception(() => copy(staging, target));
        Assert.True(failure is InvalidOperationException, "Late copy propagated a filesystem exception");
        Assert.Equal("Cannot copy prepared assets for embedding. Run `make assets-stage`.", failure.Message);
        Assert.Null(failure.InnerException);
        Assert.DoesNotContain(fixture.RootDir, failure.ToString());
    }

    [Fact]
    public void PreparedRemapChecksFileLinkNamesButNeverDescendsDirectoryLinks()
    {
        const FileAttributes link = FileAttributes.ReparsePoint;
        const FileAttributes dir = FileAttributes.Directory;
        const string file = "root/plain.remap/song.ReMaP";
        string? found = ExternalAssetPackPolicy.FindPreparedRemap("root", path => path switch
        {
            "root" => [("root/plain.remap", "plain.remap", dir), ("root/alias.remap", "alias.remap", dir | link)],
            "root/plain.remap" => [("root/plain.remap/track.res", "track.res", link), (file, "song.ReMaP", link)],
            _ => throw new InvalidOperationException("Followed a directory link"),
        });
        Assert.True(found == file, $"File link name missed: {found ?? "none"}");
    }

    [Fact]
    public async Task ReadyCacheChecksFileLinkNamesButSkipsDirectoryLinks()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        string target = Path.Combine(fixture.RootDir, "sentinel");
        FakeRepoFixture.WriteFile(Path.Combine(target, "must-not-visit.remap"), "sentinel");
        await fixture.CreateDirectoryLinkAsync(Path.Combine(staging, "Audio", "dir.remap"), target);
        Directory.CreateDirectory(Path.Combine(staging, "Audio", "empty.remap"));
        Assert.True(ExternalAssetPackInspector.InspectStagingReadiness().IsReady);
        const string relative = "Audio/unused/deep/link.ReMaP";
        string file = Path.Combine(staging, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string absent = Path.Combine(target, "absent");
        try
        {
            try { File.CreateSymbolicLink(file, absent); }
            catch (Exception ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314)
            {
                // No symlink privilege: exercise the regular-file control, not the link case.
                File.WriteAllText(file, "control");
            }
            var readiness = ExternalAssetPackInspector.InspectStagingReadiness();
            Assert.False(readiness.IsReady);
            Assert.Contains(relative, readiness.Reason);
            Assert.DoesNotContain(staging, readiness.Reason);
        }
        finally
        {
            try { if (new FileInfo(file).LinkTarget == absent) File.Delete(file); }
            catch (Exception ex) { throw new AggregateException("Failed to remove fixture file link.", ex); }
        }
    }

    [Theory]
    [InlineData("staging")]
    [InlineData(".stamps")]
    [InlineData("World")]
    [InlineData("Dialogue/Dialogue")]
    [InlineData("FireEffects/Sprites")]
    public async Task StagingWritePreflightRejectsLinkedPaths(string relative)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        var plan = ExternalAssetPackInspector.GetSubdomainPlan(ExternalAssetPackInspector.GetRawArchiveMap(raw),
            ExternalAssetPackInspector.GetCutsceneAviFingerprint(raw));
        string stamp = Path.Combine(staging, ExternalAssetPackInspector.ClosureAuditStampRelPath);
        byte[] before = File.ReadAllBytes(stamp);
        string link = Path.GetFullPath(Path.Combine(relative == "staging" ? cache : staging, relative));
        string target = Path.Combine(fixture.RootDir, "private-target");
        Directory.Move(link, target);
        await fixture.CreateDirectoryLinkAsync(link, target);
        var error = Assert.Throws<InvalidOperationException>(() =>
            ExternalAssetPackInspector.ValidateStagingPathsForWrite(staging, plan));
        Assert.Contains("Unsafe staging path", error.Message);
        Assert.DoesNotContain(fixture.RootDir, error.Message);
        string originalStamp = relative is "staging" or ".stamps" ? Path.Combine(target, Path.GetRelativePath(link, stamp)) : stamp;
        Assert.Equal(before, File.ReadAllBytes(originalStamp));
    }

    [Fact]
    public async Task StagingWritePreflightAllowsMissingAndUnrelatedPaths()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        var plan = ExternalAssetPackInspector.GetSubdomainPlan(ExternalAssetPackInspector.GetRawArchiveMap(raw),
            ExternalAssetPackInspector.GetCutsceneAviFingerprint(raw));
        string missing = Path.Combine(cache, "not-created", "new");
        ExternalAssetPackInspector.ValidateStagingPathsForWrite(missing, plan);
        Assert.False(Directory.Exists(missing));
        ExternalAssetPackInspector.ValidateStagingPathsForWrite(staging, plan);
        string target = Directory.CreateDirectory(Path.Combine(fixture.RootDir, "unrelated")).FullName;
        await fixture.CreateDirectoryLinkAsync(Path.Combine(staging, "World", "unrelated"), target);
        ExternalAssetPackInspector.ValidateStagingPathsForWrite(staging, plan);
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Theory]
    [InlineData("World", false)]
    [InlineData("World", true)]
    [InlineData("Dialogue/Dialogue", false)]
    [InlineData("FireEffects/Sprites", false)]
    [InlineData(".stamps", false)]
    [InlineData("staging", false)]
    public async Task MatchingStampsCannotAuthorizeLinkedCachePath(string relative, bool embed)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string presets = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        FakeRepoFixture.WriteFile(presets, DualPresetExportConfig);
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        Assert.True(ExternalAssetPackInspector.InspectStagingReadiness().IsReady);
        string link = Path.GetFullPath(Path.Combine(relative == "staging" ? cache : staging, relative));
        string target = Path.Combine(fixture.RootDir, "private-target");
        Directory.Move(link, target);
        await fixture.CreateDirectoryLinkAsync(link, target);
        if (embed)
        {
            var error = await Record.ExceptionAsync(async () =>
            {
                using var guard = await EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop");
            });
            Assert.True(error is not null, "Embed accepted linked World");
            Assert.IsType<InvalidOperationException>(error);
            Assert.Contains("make assets-stage", error.Message);
            Assert.DoesNotContain(fixture.RootDir, error.Message);
            Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
            Assert.Equal(DualPresetExportConfig, File.ReadAllText(presets));
        }
        var readiness = ExternalAssetPackInspector.InspectStagingReadiness();
        Assert.False(readiness.IsReady, $"Readiness followed linked {relative}");
        Assert.DoesNotContain(fixture.RootDir, readiness.Reason);
        if (relative is ".stamps" or "staging") Assert.False(readiness.ClosureAuditReady);
        else Assert.Contains(relative switch
        {
            "World" => "world",
            "Dialogue/Dialogue" => "dialogue",
            "FireEffects/Sprites" => "fire-effects",
            _ => throw new ArgumentException(relative),
        }, readiness.MissingOrStaleSubdomains);
    }

    [Theory]
    [InlineData("World")]
    [InlineData("Dialogue/Dialogue")]
    public async Task MarkerCaseCannotAuthorizeEmbed(string relative)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string presets = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        FakeRepoFixture.WriteFile(presets, DualPresetExportConfig);
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        Assert.True(ExternalAssetPackInspector.InspectStagingReadiness().IsReady);
        string path = Path.Combine(staging, relative);
        Directory.Move(path, path + ".tmp");
        Directory.Move(path + ".tmp", Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(path).ToLowerInvariant()));

        var readiness = ExternalAssetPackInspector.InspectStagingReadiness();
        Assert.False(readiness.IsReady, "Readiness accepted a mis-cased marker path");
        Assert.Equal(relative == "World" ? "world" : "dialogue", Assert.Single(readiness.MissingOrStaleSubdomains));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var guard = await EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop");
        });
        Assert.Contains("make assets-stage", error.Message);
        Assert.Equal(DualPresetExportConfig, File.ReadAllText(presets));
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
    }

    [Fact]
    public async Task MatchingAuditStampCannotAuthorizeBrokenWorldTrailer()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string presets = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        FakeRepoFixture.WriteFile(presets, DualPresetExportConfig);
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        Assert.True(ExternalAssetPackInspector.InspectStagingReadiness().IsReady);
        string marker = Path.Combine(staging, "World", "WorldManifest.res");
        byte[] data = File.ReadAllBytes(marker);
        data[^1] ^= 1;
        File.WriteAllBytes(marker, data);

        var readiness = ExternalAssetPackInspector.InspectStagingReadiness();
        var error = await Record.ExceptionAsync(async () =>
        {
            using var guard = await EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop");
        });
        Assert.False(readiness.IsReady && error is null, "Readiness and embed accepted a broken World trailer");
        Assert.False(readiness.IsReady);
        Assert.True(readiness.StagingInfo.StagingHit);
        Assert.True(readiness.ClosureAuditReady);
        Assert.Equal("world", Assert.Single(readiness.MissingOrStaleSubdomains));
        Assert.Contains("make assets-stage", Assert.IsType<InvalidOperationException>(error).Message);
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.Equal(DualPresetExportConfig, File.ReadAllText(presets));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MatchingAuditStampCannotAuthorizeRemap(bool embed)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var presets = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        FakeRepoFixture.WriteFile(presets, DualPresetExportConfig);
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        Assert.True(ExternalAssetPackInspector.InspectStagingReadiness().IsReady);
        const string relative = "Audio/unreferenced/deep/song.res.ReMaP";
        FakeRepoFixture.WriteFile(Path.Combine(staging, relative), "[remap]");
        if (embed)
        {
            var error = await Record.ExceptionAsync(async () =>
            {
                using var guard = await EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop");
            });
            Assert.True(error is InvalidOperationException, "Embed copied remap from audited cache");
            Assert.Contains(relative, error!.Message);
            Assert.Contains("make assets-stage", error.Message);
            Assert.DoesNotContain(staging, error.Message);
            Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
            Assert.Equal(DualPresetExportConfig, File.ReadAllText(presets));
        }
        else
        {
            var readiness = ExternalAssetPackInspector.InspectStagingReadiness();
            Assert.False(readiness.IsReady, "Readiness accepted remap with matching audit stamp");
            Assert.Contains(relative, readiness.Reason);
            Assert.DoesNotContain(staging, readiness.Reason);
        }
    }

    [Fact]
    public async Task EnterAsync_HappyPath_Stages12DomainWhitelistStripsMetadataPatchesTargetPresetOnlyAndRestoresAtomically()
    {
        using var fixture = new FakeRepoFixture();
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        FakeRepoFixture.WriteFile(exportPresetsPath, DualPresetExportConfig + "\n");
        await fixture.InitGitRepoAndCommitAsync();
        var originalBytes = File.ReadAllBytes(exportPresetsPath);

        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, stagingDir) = CreateFullyStagedFixture(staging.Root);

        // Plant metadata and stray files in stagingDir root and inside a domain subdir.
        FakeRepoFixture.WriteFile(Path.Combine(stagingDir, ".gdignore"), string.Empty);
        Directory.CreateDirectory(Path.Combine(stagingDir, "Packs"));
        File.WriteAllBytes(Path.Combine(stagingDir, "Packs", "pal-assets.manifest.res"),
            Pal.Extract.Tests.GodotBinaryFixture.PackManifest("assets", "sig"));
        FakeRepoFixture.WriteFile(Path.Combine(stagingDir, ".godot", "uid_cache.bin"), "cache");
        FakeRepoFixture.WriteFile(Path.Combine(stagingDir, "StrayDir", "leak.txt"), "stray");
        FakeRepoFixture.WriteFile(Path.Combine(stagingDir, "stray-root.txt"), "stray");
        FakeRepoFixture.WriteFile(Path.Combine(stagingDir, "World", ".gdignore"), string.Empty);
        FakeRepoFixture.WriteFile(Path.Combine(stagingDir, "World", "cache-manifest.json"), "{}");
        FakeRepoFixture.WriteFile(Path.Combine(stagingDir, "World", "sss.mkf"), "raw-forbidden");
        FakeRepoFixture.WriteFile(Path.Combine(stagingDir, "CutsceneVideos", "1.ogv"), "ogv-bytes");

        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", rawDir), ("PAL_CACHE_DIR", cacheDir));

        var assetsDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets");
        using (var guard = await EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop"))
        {
            Assert.Equal(Path.GetFullPath(assetsDir), guard.StagedAssetsDir);
            Assert.True(Directory.Exists(assetsDir));

            // All 12 whitelisted domains are staged.
            Assert.True(File.Exists(Path.Combine(assetsDir, "Dialogue", "Dialogue", "Font.res")));
            Assert.True(File.Exists(Path.Combine(assetsDir, "World", "WorldManifest.res")));
            Assert.True(File.Exists(Path.Combine(assetsDir, "Audio", "PalAudioManifest.res")));
            Assert.True(File.Exists(Path.Combine(assetsDir, "Cutscenes", "PalCutsceneManifest.res")));
            Assert.True(File.Exists(Path.Combine(assetsDir, "CutsceneVideos", "1.ogv")));
            Assert.True(File.Exists(Path.Combine(assetsDir, "CampaignData", "PalCampaignData.res")));
            Assert.True(File.Exists(Path.Combine(assetsDir, "UiSprite", "Sprites", "9.res")));
            Assert.True(File.Exists(Path.Combine(assetsDir, "EffectSprite", "Sprites", "10.res")));
            Assert.True(Directory.Exists(Path.Combine(assetsDir, "FireEffects", "Sprites")));
            Assert.True(Directory.Exists(Path.Combine(assetsDir, "FighterSprites", "Sprites")));
            Assert.True(Directory.Exists(Path.Combine(assetsDir, "EnemySprites", "Sprites")));
            Assert.True(Directory.Exists(Path.Combine(assetsDir, "ItemBitmaps", "Sprites")));

            // All metadata, stray files, and raw archives are stripped.
            Assert.False(Directory.Exists(Path.Combine(assetsDir, ".stamps")));
            Assert.False(File.Exists(Path.Combine(assetsDir, ".gdignore")));
            Assert.False(File.Exists(Path.Combine(assetsDir, "cache-manifest.json")));
            Assert.False(Directory.Exists(Path.Combine(assetsDir, "Packs")));
            Assert.False(Directory.Exists(Path.Combine(assetsDir, ".godot")));
            Assert.False(Directory.Exists(Path.Combine(assetsDir, "StrayDir")));
            Assert.False(File.Exists(Path.Combine(assetsDir, "stray-root.txt")));
            Assert.False(File.Exists(Path.Combine(assetsDir, "World", ".gdignore")));
            Assert.False(File.Exists(Path.Combine(assetsDir, "World", "cache-manifest.json")));
            Assert.False(File.Exists(Path.Combine(assetsDir, "World", "sss.mkf")));

            // Target preset exclude_filter removes Assets/* while keeping Editor/Samples/gdunit4;
            // non-target preset (Android) remains untouched.
            var patched = File.ReadAllText(exportPresetsPath, Encoding.UTF8);
            var preset0End = patched.IndexOf("[preset.1]", StringComparison.Ordinal);
            var preset0Section = patched[..preset0End];
            var preset1Section = patched[preset0End..];

            Assert.DoesNotContain("Assets/*", preset0Section, StringComparison.Ordinal);
            Assert.Contains("Editor/*", preset0Section, StringComparison.Ordinal);
            Assert.Contains("Samples/*", preset0Section, StringComparison.Ordinal);
            Assert.Contains("gdunit4_testadapter_v5/*", preset0Section, StringComparison.Ordinal);
            Assert.Contains("exclude_filter=\"Assets/*, Editor/*, Samples/*, gdunit4_testadapter_v5/*\"", preset1Section, StringComparison.Ordinal);
        }

        // After Dispose: Assets removed and export_presets.cfg byte-for-byte identical.
        Assert.False(Directory.Exists(assetsDir));
        Assert.Equal(originalBytes, File.ReadAllBytes(exportPresetsPath));
    }

    [Fact]
    public async Task EnterAsync_WindowsRestoreFailure_DoesNotReplacePresetWriteError()
    {
        // Windows preserves the read-only attribute on copy and enforces FileShare.Delete on rename.
        if (!OperatingSystem.IsWindows()) return;

        using var fixture = new FakeRepoFixture();
        var game = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        var preset = Path.Combine(game, "export_presets.cfg");
        FakeRepoFixture.WriteFile(preset, DualPresetExportConfig);
        var (raw, cache, staging) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        var source = Path.Combine(staging, "World", "readonly.res");
        var copy = Path.Combine(game, "Assets", "World", "readonly.res");
        FakeRepoFixture.WriteFile(source, "synthetic");
        using var denyReplace = File.Open(preset, FileMode.Open, FileAccess.Read, FileShare.Read);
        File.SetAttributes(source, FileAttributes.ReadOnly);
        try
        {
            var error = await Record.ExceptionAsync(() => EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop"));

            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.Contains(nameof(PackagingHelper.WriteBytesAtomically), error.StackTrace);
            Assert.True(File.Exists(copy));
            var diagnostic = Assert.IsType<string>(error.Data["PackagingRestore"]);
            Assert.Contains("Exception (0x", diagnostic);
            Assert.DoesNotContain(fixture.RootDir, diagnostic);
            Assert.Equal(DualPresetExportConfig, File.ReadAllText(preset));
            Assert.Empty(Directory.EnumerateFiles(game, ".export_presets.cfg.tmp.*"));
        }
        finally
        {
            File.SetAttributes(source, FileAttributes.Normal);
            if (File.Exists(copy)) File.SetAttributes(copy, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task Dispose_RestoreFailure_StillRemovesStagedAssetsAndThrowsAggregate()
    {
        using var fixture = new FakeRepoFixture();
        var game = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        var preset = Path.Combine(game, "export_presets.cfg");
        FakeRepoFixture.WriteFile(preset, DualPresetExportConfig);
        var (raw, cache, _) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        using var guard = await EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop");
        File.Delete(preset);
        Directory.CreateDirectory(preset);

        var error = Assert.Throws<AggregateException>(guard.Dispose);

        Assert.Contains("Failed to restore original", Assert.Single(error.InnerExceptions).Message);
        Assert.False(Directory.Exists(guard.StagedAssetsDir));
        Assert.Empty(Directory.EnumerateFiles(game, ".export_presets.cfg.tmp.*"));
    }

    [Fact]
    public async Task Dispose_OnExceptionInsideScope_AtomicallyRemovesAssetsAndRestoresExactExportPresetsBytes()
    {
        using var fixture = new FakeRepoFixture();
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        FakeRepoFixture.WriteFile(exportPresetsPath, DualPresetExportConfig + "\n");
        await fixture.InitGitRepoAndCommitAsync();
        var originalBytes = File.ReadAllBytes(exportPresetsPath);

        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, _) = CreateFullyStagedFixture(staging.Root);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", rawDir), ("PAL_CACHE_DIR", cacheDir));

        var assetsDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets");

        await Assert.ThrowsAsync<IOException>(async () =>
        {
            using var guard = await EmbeddedAssetsGuard.EnterAsync(fixture.RepoDir, "Windows Desktop");
            Assert.True(Directory.Exists(assetsDir));
            throw new IOException("Simulated export crash");
        });

        Assert.False(Directory.Exists(assetsDir));
        Assert.Equal(originalBytes, File.ReadAllBytes(exportPresetsPath));
    }

    private static (string RawDir, string CacheDir, string StagingDir) CreateFullyStagedFixture(string root)
    {
        var rawDir = Path.Combine(root, "secret-raw-guard");
        var cacheDir = Path.Combine(root, "secret-cache-guard");
        Directory.CreateDirectory(rawDir);
        foreach (var archive in ExternalAssetPackInspector.CoreRawArchives)
        {
            File.WriteAllBytes(Path.Combine(rawDir, archive), Encoding.UTF8.GetBytes("raw-" + archive));
        }

        var rawHashes = ExternalAssetPackInspector.GetRawArchiveMap(rawDir);
        var aviFingerprint = ExternalAssetPackInspector.GetCutsceneAviFingerprint(rawDir);
        var plan = ExternalAssetPackInspector.GetSubdomainPlan(rawHashes, aviFingerprint);
        var planHash = ExternalAssetPackInspector.ComputeSubdomainPlanHash(plan);
        var rawHash = ExternalAssetPackInspector.GetRawDataHash(rawDir);
        var prepareSignature = $"raw:sha256-{rawHash}";

        var stagingDir = ExternalAssetPackInspector.GetStagingDirectory(cacheDir, rawHash);
        var stampsDir = Path.Combine(stagingDir, ".stamps");
        Directory.CreateDirectory(stampsDir);

        var subdomainHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sub in plan)
        {
            subdomainHashes[sub.Name] = sub.Hash;
            File.WriteAllText(
                Path.Combine(stampsDir, $"{sub.Name}.json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["name"] = sub.Name,
                    ["subdir"] = sub.Subdir,
                    ["hash"] = sub.Hash,
                    ["updatedAtUtc"] = DateTime.UtcNow.ToString("O"),
                }, IndentedJson) + "\n",
                Utf8NoBom);

            if (!string.IsNullOrWhiteSpace(sub.MarkerRelPath))
            {
                var markerPath = Path.Combine(stagingDir, sub.MarkerRelPath);
                if (Path.HasExtension(markerPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
                    File.WriteAllBytes(markerPath, Pal.Extract.Tests.GodotBinaryFixture.CompressedResource());
                }
                else
                {
                    Directory.CreateDirectory(markerPath);
                    File.WriteAllBytes(Path.Combine(markerPath, "0.res"), Pal.Extract.Tests.GodotBinaryFixture.CompressedResource());
                }
            }
            else
            {
                Directory.CreateDirectory(Path.Combine(stagingDir, sub.Subdir));
            }
        }

        File.WriteAllText(
            Path.Combine(stagingDir, "cache-manifest.json"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["rawHash"] = rawHash,
                ["prepareSignature"] = prepareSignature,
                ["assetRootUri"] = ExternalAssetPackInspector.CanonicalAssetRootUri,
                ["subdomains"] = subdomainHashes,
                ["createdAtUtc"] = DateTime.UtcNow.ToString("O"),
            }, IndentedJson) + "\n",
            Utf8NoBom);

        File.WriteAllText(
            Path.Combine(stagingDir, ExternalAssetPackInspector.ClosureAuditStampRelPath),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["rawHash"] = rawHash,
                ["prepareSignature"] = prepareSignature,
                ["assetRootUri"] = ExternalAssetPackInspector.CanonicalAssetRootUri,
                ["planHash"] = planHash,
                ["passed"] = true,
                ["auditedAtUtc"] = DateTime.UtcNow.ToString("O"),
            }, IndentedJson) + "\n",
            Utf8NoBom);

        return (rawDir, cacheDir, stagingDir);
    }

    internal sealed class ScopedEnvVars : IDisposable
    {
        private readonly (string Name, string? Previous)[] _saved;

        public ScopedEnvVars(params (string Name, string? Value)[] overrides)
        {
            _saved = new (string, string?)[overrides.Length];
            for (var i = 0; i < overrides.Length; i++)
            {
                var (name, value) = overrides[i];
                _saved[i] = (name, Environment.GetEnvironmentVariable(name));
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            for (var i = _saved.Length - 1; i >= 0; i--)
            {
                Environment.SetEnvironmentVariable(_saved[i].Name, _saved[i].Previous);
            }
        }
    }
}
