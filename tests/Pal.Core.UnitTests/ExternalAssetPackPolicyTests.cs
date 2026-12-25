using System.IO;
using System.Linq;
using Pal.Core;
using Xunit;

namespace Pal.Core.UnitTests;

public class ExternalAssetPackPolicyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedEntryRejectsLiteralSeparator(bool directory)
    {
        const string root = "FireEffects/Sprites";
        string name = directory ? @"nested\child" : @"nested\0.res";
        var attributes = directory ? FileAttributes.Directory : FileAttributes.Normal;
        var error = Assert.Throws<InvalidDataException>(() => ExternalAssetPackPolicy.FindPreparedRemap(root,
            path => path == root ? [(root + "/" + name, name, attributes)] : []));
        Assert.DoesNotContain("nested", error.ToString());
        Assert.Contains("Invalid prepared entry name", error.Message);
    }

    [Fact]
    public void PreparedEntryAcceptsNativePaths()
    {
        const string root = @"C:\stage\FireEffects";
        const string sprites = root + @"\Sprites";
        Assert.Null(ExternalAssetPackPolicy.FindPreparedRemap(root, path => path switch
        {
            root => [(sprites, "Sprites", FileAttributes.Directory)],
            sprites => [(sprites + @"\0.res", "0.res", FileAttributes.Normal)],
            _ => throw new InvalidOperationException(),
        }));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PreparedRemapScanRedactsEnumerationFailures(bool lazy, bool denied)
    {
        const string root = "C:/private-sentinel";
        Exception failure = denied ? new UnauthorizedAccessException(root) : new IOException(root);
        IEnumerable<(string, string, FileAttributes)> ReadEntries()
        {
            yield return ("ok.res", "ok.res", FileAttributes.Normal);
            throw failure;
        }

        var error = Record.Exception(() => ExternalAssetPackPolicy.FindPreparedRemap(root,
            _ => lazy ? ReadEntries() : throw failure));
        Assert.True(error is InvalidDataException, "Prepared scan propagated an unsafe filesystem error");
        Assert.Equal("Cannot inspect prepared assets for resource remaps.", error.Message);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(root, error.ToString());
    }

    [Theory]
    [InlineData("PAL-ASSETS.PCK", "unused/deep/file.tres")]
    [InlineData("pal-audio.pck", "Assets/Packs/pal-audio.manifest.TRES")]
    [InlineData("PAL-ASSETS.PCK", "Assets/unused/deep/file.ReMaP")]
    [InlineData("pal-audio.pck", "Assets/unused/deep/file.ReMaP")]
    public void BaseDirectoryChecksNamesWithoutReadingEntryPayloads(string pack, string relative) =>
        AssertRejectedEntry(pack, relative);

    [Theory]
    [InlineData("PAL-ASSETS.PCK", "Assets/Audio/Bgm/song.res")]
    [InlineData("pal-audio.pck", "Assets/World/WorldManifest.res")]
    [InlineData("pal-audio.pck", "Assets/CutsceneVideos/3.ogv")]
    public void BaseDirectoryRejectsForeignDomain(string pack, string relative) =>
        AssertRejectedEntry(pack, relative);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BaseDirectoryOmitsUnsafeNamesFromBothViolations(bool remap)
    {
        const string pack = "PAL-ASSETS.PCK";
        string[] unsafeNames =
        [
            @"Z:\sentinel\x", @"\\sentinel\share\x", "/sentinel/x", "/Assets/Audio/sentinel",
            "res:///sentinel/x", "Assets/Audio/Z:/sentinel", "Assets/Audio/../sentinel",
            "Assets/Audio//sentinel", "Assets/Audio/./sentinel", "Assets/Audio/sentinel\r\nx",
            "Assets/Audio/sentinel\0x", "Assets/Audio/sentinel\u2028x", "Assets/Audio/sentinel\u202ex",
            "Assets/Audio/sentinel" + new string('x', 512),
        ];
        foreach (string name in unsafeNames)
        {
            if (!remap && !name.TrimStart('/').StartsWith("Assets/Audio/", StringComparison.Ordinal)) continue;
            string message = RejectionMessage(pack, name + (remap ? ".ReMaP" : ".res"));
            string expected = remap
                ? "PAL-ASSETS.PCK: Forbidden resource remap '<omitted>' in prepared assets or base packs. Re-run `make assets-pack`."
                : "PAL-ASSETS.PCK: resource '<omitted>' belongs to the other base pack. Re-run `make assets-pack`.";
            Assert.True(message == expected, "Unsafe base pack name was not omitted");
        }
    }

    [Fact]
    public void BasePackRejectsUnreferencedTextResource()
    {
        const string uri = "res://Assets/unused/deep/file.TrEs";
        string? violation = ExternalAssetPackPolicy.BasePackEntryViolation("PAL-AUDIO.PCK", uri);
        Assert.NotNull(violation);
        Assert.Contains(uri, violation);
        Assert.Equal(2, violation.Split("make assets-pack").Length);
    }

    [Fact]
    public void PatchAllowsOrdinaryTextResource() =>
        Assert.Null(ExternalAssetPackPolicy.BasePackEntryViolation("pal-patch-01.pck", "res://Assets/unused/deep/file.TrEs"));

    [Fact]
    public void BaseDirectoryRejectsMagicWithoutEchoingBytes()
    {
        using var stream = new MemoryStream(new byte[100]);
        stream.Write("X\r\nY"u8);
        var error = Assert.Throws<InvalidDataException>(() =>
            ExternalAssetPackPolicy.ValidateBasePackDirectory(stream, "pal-assets.pck"));
        Assert.True(error.Message == "Invalid GDPC magic header: expected 'GDPC'.", "GDPC magic echoed untrusted bytes");
    }

    [Fact]
    public void BaseDirectoryPreservesSafeNamesAndRelativeRemapDiagnostics()
    {
        const string uri = "res://Assets/aUdIo/曲目 01-test.ReMaP";
        Assert.Contains(uri, RejectionMessage("pal-assets.pck", uri));
        Assert.Contains("Audio/曲目 01-test.ReMaP", ExternalAssetPackPolicy.RemapViolation("Audio/曲目 01-test.ReMaP"));
    }

    private static void AssertRejectedEntry(string pack, string relative)
    {
        string message = RejectionMessage(pack, relative);
        Assert.Contains("res://" + relative, message);
        Assert.Contains(pack, message);
        Assert.Equal(2, message.Split("make assets-pack").Length);
    }

    private static string RejectionMessage(string pack, string relative)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("GDPC"u8);
        writer.Write(2u);
        writer.Write(new byte[88]); // version fields, flags, file_base and reserved words
        writer.Write(1u);
        void Entry(string relative)
        {
            byte[] path = System.Text.Encoding.UTF8.GetBytes(relative + "\0\0");
            writer.Write(path.Length);
            writer.Write(path);
            writer.Write(ulong.MaxValue); // Not readable; mounting only probes directory metadata.
            writer.Write(64UL);
            writer.Write(new byte[20]);
        }
        Entry("Assets/unused/unused.remap.res");
        ExternalAssetPackPolicy.ValidateBasePackDirectory(stream, pack);
        stream.Position = 96;
        writer.Write(2u);
        stream.Position = stream.Length;
        Entry(relative);
        var error = Record.Exception(() => ExternalAssetPackPolicy.ValidateBasePackDirectory(stream, pack));
        Assert.True(error is InvalidDataException, "Expected a base pack violation");
        ExternalAssetPackPolicy.ValidateBasePackDirectory(stream, "pal-patch-01.pck");
        return error.Message;
    }

    [Fact]
    public void OptionalBaseOverlayCannotOmitItsManifest()
    {
        var location = new ExternalAssetPackLocation(ExternalAssetPackSource.ExecutableDirectory, "packs");
        var plan = ExternalAssetPackPolicy.BuildOverlayMountPlan(location, true, ["PAL-AUDIO.PCK"]);
        var entry = Assert.Single(plan.Packs);
        Assert.False(entry.Required);
        Assert.Equal("res://Assets/Packs/pal-audio.manifest.res", entry.ManifestUri);
        var error = Assert.Throws<InvalidDataException>(() => ExternalAssetPackPolicy.ValidateManifest(entry, null, false));
        Assert.Contains(entry.ManifestUri, error.Message);
        Assert.Contains("make assets-pack", error.Message);
    }

    [Fact]
    public void ExtractCliOption_ParsesStandaloneAndCombinedArguments()
    {
        var empty = ExternalAssetPackPolicy.ExtractCliOption([]);
        Assert.Null(empty.AssetsPackDir);
        Assert.Empty(empty.RemainingArguments);

        var standalone = ExternalAssetPackPolicy.ExtractCliOption(["--assets-pck-dir", "D:/pal-packs"]);
        Assert.Equal("D:/pal-packs", standalone.AssetsPackDir);
        Assert.Empty(standalone.RemainingArguments);

        var combined = ExternalAssetPackPolicy.ExtractCliOption(
            ["--unknown-flag", "value", "--assets-pck-dir", "D:/pal-packs"]);
        Assert.Equal("D:/pal-packs", combined.AssetsPackDir);
        Assert.Equal(["--unknown-flag", "value"], combined.RemainingArguments);
    }

    [Theory]
    [InlineData("--assets-pck-dir")]
    [InlineData("--assets-pck-dir", "")]
    [InlineData("--assets-pck-dir", "--title-menu")]
    [InlineData("--assets-pck-dir", "D:/a", "--assets-pck-dir", "D:/b")]
    public void ExtractCliOption_RejectsMissingOrDuplicateValues(params string[] args)
    {
        Assert.Throws<InvalidDataException>(() => ExternalAssetPackPolicy.ExtractCliOption(args));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void ShouldShowFailureAlert_OnlyInNonHeadlessTemplateBuilds(
        bool isTemplateBuild,
        bool isHeadless,
        bool expected)
    {
        Assert.Equal(expected, ExternalAssetPackPolicy.ShouldShowFailureAlert(isTemplateBuild, isHeadless));
    }

    [Fact]
    public void ResolveLocation_FollowsUnifiedThreeTierPriority()
    {
        // Tier 1: CLI --assets-pck-dir overrides env and default
        var fromCli = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: "D:/cli-packs",
            envAssetsPackDir: "D:/env-packs",
            isTemplateBuild: true,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs");
        Assert.Equal(ExternalAssetPackSource.CliArgument, fromCli.Source);
        Assert.Equal("D:/cli-packs", fromCli.LocationPath);

        // Tier 2: PAL_ASSETS_PACK_DIR overrides default
        var fromEnv = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: null,
            envAssetsPackDir: "D:/env-packs",
            isTemplateBuild: false,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs");
        Assert.Equal(ExternalAssetPackSource.EnvironmentVariable, fromEnv.Source);
        Assert.Equal("D:/env-packs", fromEnv.LocationPath);

        // Tier 3 (template export): executable directory
        var fromExe = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: null,
            envAssetsPackDir: "",
            isTemplateBuild: true,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs");
        Assert.Equal(ExternalAssetPackSource.ExecutableDirectory, fromExe.Source);
        Assert.Equal("D:/exe-dir", fromExe.LocationPath);

        // Tier 3 (non-template / editor / dev / test runner): worktree-local .artifacts/asset-packs
        var fromWorktree = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: null,
            envAssetsPackDir: null,
            isTemplateBuild: false,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs");
        Assert.Equal(ExternalAssetPackSource.WorktreeLocalDirectory, fromWorktree.Source);
        Assert.Equal("D:/wt/.artifacts/asset-packs", fromWorktree.LocationPath);

        // Explicit whitespace CLI or env fails closed
        var whitespaceCliErr = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation("   ", null, isTemplateBuild: false, "D:/exe-dir", "D:/wt/.artifacts/asset-packs"));
        Assert.Contains("--assets-pck-dir", whitespaceCliErr.Message);

        var whitespaceEnvErr = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation(null, "   ", isTemplateBuild: true, "D:/exe-dir", "D:/wt/.artifacts/asset-packs"));
        Assert.Contains("PAL_ASSETS_PACK_DIR", whitespaceEnvErr.Message);

        // Missing default dir fails closed
        Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation(null, null, isTemplateBuild: true, executableDir: " ", worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs"));
        Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation(null, null, isTemplateBuild: false, executableDir: "D:/exe-dir", worktreeLocalPackDir: null));
    }

    [Fact]
    public void BuildMountPlan_FailsClosedWhenExplicitCliOrEnvLocationMissingWithoutFallback()
    {
        var cliLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.CliArgument, "D:/missing-cli");
        var cliError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(cliLocation, locationExists: false, []));
        Assert.Contains("--assets-pck-dir", cliError.Message);
        Assert.Contains("D:/missing-cli", cliError.Message);
        Assert.Contains("will not fall back", cliError.Message);
        Assert.Contains("make assets-pack", cliError.Message);

        var envLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.EnvironmentVariable, "D:/missing-env");
        var envError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(envLocation, locationExists: false, []));
        Assert.Contains("PAL_ASSETS_PACK_DIR", envError.Message);
        Assert.Contains("D:/missing-env", envError.Message);
        Assert.Contains("will not fall back", envError.Message);
        Assert.Contains("make assets-pack", envError.Message);
    }

    [Theory]
    [InlineData(new string[] { }, new[] { "pal-assets.pck", "pal-audio.pck" })]
    [InlineData(new[] { "pal-assets.pck" }, new[] { "pal-audio.pck" })]
    [InlineData(new[] { "pal-audio.pck" }, new[] { "pal-assets.pck" })]
    public void BuildMountPlan_ReportsExactMissingRequiredPacks(string[] present, string[] expectedMissing)
    {
        var location = new ExternalAssetPackLocation(ExternalAssetPackSource.ExecutableDirectory, "D:/game");
        var error = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(location, locationExists: true, present));

        foreach (string missingPack in expectedMissing)
            Assert.Contains(missingPack, error.Message);
        Assert.Contains("D:/game", error.Message);
        Assert.Contains("PAL_ASSETS_PACK_DIR", error.Message);
        Assert.Contains("--assets-pck-dir", error.Message);
        Assert.Contains("make assets-pack", error.Message);
    }

    [Fact]
    public void BuildMountPlan_OrdersRequiredPacksThenAscendingPatchPacksWithCanonicalPalManifestUris()
    {
        var location = new ExternalAssetPackLocation(ExternalAssetPackSource.ExecutableDirectory, "D:/game");
        string[] entries =
        [
            "Pal.Game.pck",
            "pal-patch-10-hotfix.pck",
            "pal-audio.pck",
            "pal-patch-.pck",
            "pal-patch-02-dialogue.pck",
            "pal-patch-01-base.pck",
            "readme.txt",
            "pal-assets.pck",
        ];

        var plan = ExternalAssetPackPolicy.BuildMountPlan(location, locationExists: true, entries);

        Assert.Equal(5, plan.Packs.Count);
        Assert.Equal("pal-assets.pck", plan.Packs[0].PackFileName);
        Assert.True(plan.Packs[0].Required);
        Assert.Equal("assets", plan.Packs[0].ExpectedPackKind);
        Assert.Equal("res://Assets/Packs/pal-assets.manifest.res", plan.Packs[0].ManifestUri);

        Assert.Equal("pal-audio.pck", plan.Packs[1].PackFileName);
        Assert.True(plan.Packs[1].Required);
        Assert.Equal("audio", plan.Packs[1].ExpectedPackKind);
        Assert.Equal("res://Assets/Packs/pal-audio.manifest.res", plan.Packs[1].ManifestUri);

        Assert.Equal("pal-patch-01-base.pck", plan.Packs[2].PackFileName);
        Assert.False(plan.Packs[2].Required);
        Assert.Equal("patch", plan.Packs[2].ExpectedPackKind);
        Assert.Equal("res://Assets/Packs/pal-patch-01-base.manifest.res", plan.Packs[2].ManifestUri);

        Assert.Equal("pal-patch-02-dialogue.pck", plan.Packs[3].PackFileName);
        Assert.Equal("pal-patch-10-hotfix.pck", plan.Packs[4].PackFileName);
    }

    [Fact]
    public void ValidateManifest_EnforcesRequiredPresencePackKindAndPrepareSignatureWithoutFormatVersion()
    {
        var requiredEntry = new ExternalAssetPackEntry(
            "pal-assets.pck",
            "res://Assets/Packs/pal-assets.manifest.res",
            Required: true,
            ExpectedPackKind: "assets");

        ExternalAssetPackPolicy.ValidateManifest(
            requiredEntry,
            new ExternalAssetPackManifestSnapshot("assets", "sig-abc"),
            manifestResourceExists: true);

        var missingError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(requiredEntry, null, manifestResourceExists: false));
        Assert.Contains("pal-assets.pck", missingError.Message);
        Assert.Contains("make assets-pack", missingError.Message);

        var badKindError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                requiredEntry,
                new ExternalAssetPackManifestSnapshot("audio", "sig-abc"),
                manifestResourceExists: true));
        Assert.Contains("PackKind", badKindError.Message);
        Assert.Contains("make assets-pack", badKindError.Message);

        var emptySigError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                requiredEntry,
                new ExternalAssetPackManifestSnapshot("assets", "   "),
                manifestResourceExists: true));
        Assert.Contains("PrepareSignature", emptySigError.Message);
        Assert.Contains("make assets-pack", emptySigError.Message);
    }

    [Fact]
    public void ValidateManifest_AllowsPatchWithoutManifestButValidatesPackKindAndSignatureWhenPresent()
    {
        var patchEntry = new ExternalAssetPackEntry(
            "pal-patch-01.pck",
            "res://Assets/Packs/pal-patch-01.manifest.res",
            Required: false,
            ExpectedPackKind: "patch");

        // Optional patch without manifest -> allowed
        ExternalAssetPackPolicy.ValidateManifest(patchEntry, null, manifestResourceExists: false);

        // Optional patch with PackKind = "patch" -> allowed
        ExternalAssetPackPolicy.ValidateManifest(
            patchEntry,
            new ExternalAssetPackManifestSnapshot("patch", "sig-patch"),
            manifestResourceExists: true);

        // Optional patch with mismatched PackKind -> fail-closed
        var kindError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                patchEntry,
                new ExternalAssetPackManifestSnapshot("assets", "sig-patch"),
                manifestResourceExists: true));
        Assert.Contains("pal-patch-01.pck", kindError.Message);
        Assert.Contains("PackKind", kindError.Message);

        // Optional patch with corrupt/non-manifest resource at manifest URI -> fail-closed
        var corruptError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(patchEntry, null, manifestResourceExists: true));
        Assert.Contains("pal-patch-01.pck", corruptError.Message);
    }

    [Fact]
    public void BuildAndroidExternalPacksDir_ResolvesAppPrivateExternalStoragePacksSubdir()
    {
        Assert.Equal(
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs",
            ExternalAssetPackPolicy.BuildAndroidExternalPacksDir());

        Assert.Equal(
            "/sdcard/Android/data/io.github.fanxiao92.godotpal/files/packs",
            ExternalAssetPackPolicy.BuildAndroidExternalPacksDir("/sdcard/"));
    }

    [Fact]
    public void ResolveLocation_AndroidIgnoresCliAndEnvAndResolvesFixedPacksDirectory()
    {
        var resolvedDefault = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: "D:/cli-packs",
            envAssetsPackDir: "D:/env-packs",
            isTemplateBuild: true,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs",
            isAndroid: true);
        Assert.Equal(ExternalAssetPackSource.AndroidExternalPacksDirectory, resolvedDefault.Source);
        Assert.Equal(
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs",
            resolvedDefault.LocationPath);

        // Even whitespace CLI/env values are ignored on Android (zero-CLI / zero-env policy)
        var resolvedCustom = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: "   ",
            envAssetsPackDir: "   ",
            isTemplateBuild: false,
            executableDir: null,
            worktreeLocalPackDir: null,
            isAndroid: true,
            androidExternalPacksDir: "/sdcard/Android/data/io.github.fanxiao92.godotpal/files/packs");
        Assert.Equal(ExternalAssetPackSource.AndroidExternalPacksDirectory, resolvedCustom.Source);
        Assert.Equal(
            "/sdcard/Android/data/io.github.fanxiao92.godotpal/files/packs",
            resolvedCustom.LocationPath);

        Assert.Throws<InvalidDataException>(() => ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: null,
            envAssetsPackDir: null,
            isTemplateBuild: true,
            executableDir: null,
            worktreeLocalPackDir: null,
            isAndroid: true,
            androidExternalPacksDir: "   "));
    }

    [Fact]
    public void BuildMountPlan_AndroidShellMissingPacksUsesAndroidRemediationWithoutDesktopFlags()
    {
        var location = new ExternalAssetPackLocation(
            ExternalAssetPackSource.AndroidExternalPacksDirectory,
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs");

        var error = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(location, locationExists: false, []));

        Assert.Contains("Android external packs directory", error.Message);
        Assert.Contains("/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs", error.Message);
        Assert.Contains("adb push", error.Message);
        Assert.Contains("make assets-pack", error.Message);
        Assert.DoesNotContain("will not fall back", error.Message);
        Assert.DoesNotContain("--assets-pck-dir", error.Message);
        Assert.DoesNotContain("PAL_ASSETS_PACK_DIR", error.Message);
    }

    [Fact]
    public void BuildOverlayMountPlan_ReturnsEmptyWhenDefaultDirectoryMissingOrContainsOnlyHostPack()
    {
        var androidLocation = new ExternalAssetPackLocation(
            ExternalAssetPackSource.AndroidExternalPacksDirectory,
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs");

        var missingAndroidPlan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            androidLocation,
            locationExists: false,
            []);
        Assert.Same(androidLocation, missingAndroidPlan.Location);
        Assert.Empty(missingAndroidPlan.Packs);

        var exeLocation = new ExternalAssetPackLocation(
            ExternalAssetPackSource.ExecutableDirectory,
            "D:/embedded-win64");
        var missingExePlan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            exeLocation,
            locationExists: false,
            []);
        Assert.Same(exeLocation, missingExePlan.Location);
        Assert.Empty(missingExePlan.Packs);

        var worktreeLocation = new ExternalAssetPackLocation(
            ExternalAssetPackSource.WorktreeLocalDirectory,
            "D:/wt/.artifacts/asset-packs");
        var missingWorktreePlan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            worktreeLocation,
            locationExists: false,
            []);
        Assert.Same(worktreeLocation, missingWorktreePlan.Location);
        Assert.Empty(missingWorktreePlan.Packs);

        var hostOnlyPlan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            exeLocation,
            locationExists: true,
            ["Pal.Game.pck", "pal-patch-.pck", "README.txt"]);
        Assert.Empty(hostOnlyPlan.Packs);
    }

    [Fact]
    public void BuildOverlayMountPlan_FailsClosedWhenExplicitCliOrEnvOverrideDirectoryMissing()
    {
        var cliLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.CliArgument, "D:/missing-overlay-cli");
        var cliError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildOverlayMountPlan(cliLocation, locationExists: false, []));
        Assert.Contains("--assets-pck-dir", cliError.Message);
        Assert.Contains("D:/missing-overlay-cli", cliError.Message);
        Assert.Contains("will not fall back", cliError.Message);

        var envLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.EnvironmentVariable, "D:/missing-overlay-env");
        var envError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildOverlayMountPlan(envLocation, locationExists: false, []));
        Assert.Contains("PAL_ASSETS_PACK_DIR", envError.Message);
        Assert.Contains("D:/missing-overlay-env", envError.Message);
        Assert.Contains("will not fall back", envError.Message);
    }

    [Fact]
    public void BuildOverlayMountPlan_OrdersOptionalOverlaysDeterministicallyAndAllowsPatchOnly()
    {
        var location = new ExternalAssetPackLocation(
            ExternalAssetPackSource.AndroidExternalPacksDirectory,
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs");

        var patchOnly = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            location,
            locationExists: true,
            ["pal-patch-02-fix.pck", "pal-patch-01-base.pck", "Pal.Game.pck"]);
        Assert.Equal(2, patchOnly.Packs.Count);
        Assert.Equal("pal-patch-01-base.pck", patchOnly.Packs[0].PackFileName);
        Assert.False(patchOnly.Packs[0].Required);
        Assert.Equal(ExternalAssetPackPolicy.PatchPackKind, patchOnly.Packs[0].ExpectedPackKind);
        Assert.Equal("pal-patch-02-fix.pck", patchOnly.Packs[1].PackFileName);
        Assert.False(patchOnly.Packs[1].Required);

        var fullOverlay = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            location,
            locationExists: true,
            ["pal-patch-10.pck", "pal-audio.pck", "pal-patch-02.pck", "pal-assets.pck", "Pal.Game.pck"]);
        Assert.Equal(
            ["pal-assets.pck", "pal-audio.pck", "pal-patch-02.pck", "pal-patch-10.pck"],
            fullOverlay.Packs.Select(p => p.PackFileName).ToArray());
        Assert.All(fullOverlay.Packs, entry => Assert.False(entry.Required));
        Assert.Equal(ExternalAssetPackPolicy.AssetsPackKind, fullOverlay.Packs[0].ExpectedPackKind);
        Assert.Equal(ExternalAssetPackPolicy.AudioPackKind, fullOverlay.Packs[1].ExpectedPackKind);
        Assert.Equal(ExternalAssetPackPolicy.PatchPackKind, fullOverlay.Packs[2].ExpectedPackKind);
    }

    [Fact]
    public void EmbeddedCoreAssetMarkerUris_ReferenceCanonicalResAssetsManifests()
    {
        Assert.Contains("res://Assets/World/WorldManifest.res", ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris);
        Assert.Contains("res://Assets/CampaignData/PalCampaignData.res", ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris);
        Assert.Contains("res://Assets/Audio/PalAudioManifest.res", ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris);
        Assert.Contains("res://Assets/Cutscenes/PalCutsceneManifest.res", ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris);
    }
}
