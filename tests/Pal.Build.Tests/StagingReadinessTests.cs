using System.Text;
using System.Text.Json;
using Pal.Build.Assets;
using Pal.Build.Tests.Fixtures;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class StagingReadinessTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    [Fact]
    public void ValidateStagingReadyOrThrow_Succeeds_WhenManifestSubdomainsAndAuditMarkerMatch()
    {
        using var fixture = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, stagingDir) = CreateFullyStagedFixture(fixture.Root);

        using var _ = new ScopedEnvVars(
            ("PAL_RAW_DATA_DIR", rawDir),
            ("PAL_CACHE_DIR", cacheDir));

        var readiness = ExternalAssetPackInspector.InspectStagingReadiness(requireRawData: true);
        Assert.True(readiness.IsReady, readiness.Reason);
        Assert.Empty(readiness.MissingOrStaleSubdomains);
        Assert.True(readiness.ClosureAuditReady);
        Assert.Null(readiness.Reason);
        Assert.Equal(Path.GetFullPath(stagingDir), readiness.StagingInfo.StagingDir);

        var info = ExternalAssetPackInspector.ValidateStagingReadyOrThrow();
        Assert.Equal(Path.GetFullPath(stagingDir), info.StagingDir);
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("text")]
    [InlineData("uncompressed")]
    [InlineData("short")]
    [InlineData("locked")]
    [InlineData("file-for-directory")]
    public void MatchingStampsCannotHideInvalidMarker(string defect)
    {
        using var fixture = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, stagingDir) = CreateFullyStagedFixture(fixture.Root);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", rawDir), ("PAL_CACHE_DIR", cacheDir));
        Assert.True(ExternalAssetPackInspector.ValidateStagingReadyOrThrow().StagingHit);

        string marker = Path.Combine(stagingDir, "World", "WorldManifest.res");
        using var locked = defect == "locked" ? File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        switch (defect)
        {
            case "directory":
                File.Delete(marker);
                Directory.CreateDirectory(marker);
                break;
            case "text": File.WriteAllText(marker, "[gd_resource]", Utf8NoBom); break;
            case "uncompressed":
                File.WriteAllBytes(marker, Pal.Extract.Tests.GodotBinaryFixture.BuildRsrcBytes("Resource", null, [], [], [("", "Resource", [])]));
                break;
            case "short": File.WriteAllBytes(marker, "RSC"u8.ToArray()); break;
            case "locked": break;
            case "file-for-directory":
                string directory = Path.Combine(stagingDir, "FireEffects", "Sprites");
                Directory.Delete(directory);
                File.WriteAllBytes(directory, Pal.Extract.Tests.GodotBinaryFixture.CompressedResource());
                break;
            default: throw new ArgumentException(defect);
        }

        var readiness = ExternalAssetPackInspector.InspectStagingReadiness();
        Assert.False(readiness.IsReady);
        Assert.True(readiness.ClosureAuditReady);
        Assert.Equal(defect == "file-for-directory" ? "fire-effects" : "world", Assert.Single(readiness.MissingOrStaleSubdomains));
        var ex = Assert.Throws<InvalidOperationException>(() => ExternalAssetPackInspector.ValidateStagingReadyOrThrow());
        Assert.Contains("make assets-stage", ex.Message);
        Assert.DoesNotContain(stagingDir, ex.Message);
    }

    [Fact]
    public async Task GoldensHitFollowsManifestThroughDirectoryLinkLikeStatusAndConfig()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (raw, cache, _) = CreateFullyStagedFixture(fixture.RootDir);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", raw), ("PAL_CACHE_DIR", cache));
        var before = ExternalAssetPackInspector.GetStagingInfo(requireRawData: true);
        Assert.False(before.GoldensHit);
        string target = Path.Combine(fixture.RootDir, "golden-target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "golden-manifest.json"), "{}");
        Directory.CreateDirectory(Path.Combine(cache, "goldens"));
        await fixture.CreateDirectoryLinkAsync(before.GoldensDir!, target);
        foreach (string name in new[] { "assets", "audio" })
            SyntheticAssetPack.Write(fixture.RepoDir, name, before.PrepareSignature!);
        Assert.True(ExternalAssetPackInspector.ResolveExternalAssetPackConfig(fixture.RepoDir, fixture.RepoDir).GoldensHit);
        Assert.True(Pal.Build.Testing.ExternalAssetPackConfigResolver.Resolve(fixture.RepoDir, fixture.RepoDir).GoldensHit);
        Assert.True(ExternalAssetPackInspector.GetStagingInfo(requireRawData: true).GoldensHit, "Staging lost a linked golden manifest");
    }

    [Fact]
    public void LegacyWorldRestageCannotReplaceAuditedBinaryPackInput()
    {
        using var fixture = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, _) = CreateFullyStagedFixture(fixture.Root);
        using var env = new ScopedEnvVars(("PAL_RAW_DATA_DIR", rawDir), ("PAL_CACHE_DIR", cacheDir));
        var audited = ExternalAssetPackInspector.ValidateStagingReadyOrThrow();
        string hash = ExternalAssetPackInspector.GetRawDataHash(rawDir);
        string packInput = Path.Combine(audited.StagingDir!, "World", "WorldManifest.res");
        byte[] before = File.ReadAllBytes(packInput);

        // A text-format worktree publishes World between our audit and the packer's read.
        string legacyWorld = Path.Combine(cacheDir, "staging", hash, "World");
        if (Directory.Exists(legacyWorld)) Directory.Delete(legacyWorld, recursive: true);
        Directory.CreateDirectory(legacyWorld);
        File.WriteAllText(Path.Combine(legacyWorld, "WorldManifest.tres"), "legacy");

        Assert.True(File.Exists(packInput), "Legacy staging replaced the audited WorldManifest.res");
        Assert.Equal(before, File.ReadAllBytes(packInput));
        var hit = ExternalAssetPackInspector.ValidateStagingReadyOrThrow();
        Assert.True(hit.StagingHit);
        Assert.Equal(audited.StagingDir, hit.StagingDir);
        Assert.Equal(Path.Combine(cacheDir, "staging", hash + "-rscc-v1"), hit.StagingDir);
        Assert.Equal(Path.Combine(cacheDir, "goldens", hash), hit.GoldensDir);
        Assert.Equal(hash, hit.RawHash);
        Assert.Equal($"raw:sha256-{hash}", hit.PrepareSignature);
        Assert.Equal("legacy", File.ReadAllText(Path.Combine(legacyWorld, "WorldManifest.tres")));
    }

    [Theory]
    [InlineData("missing-staging-dir")]
    [InlineData("legacy-asset-root")]
    [InlineData("stale-subdomain-stamp")]
    [InlineData("missing-subdomain-marker")]
    [InlineData("missing-closure-audit")]
    [InlineData("stale-closure-audit-plan")]
    [InlineData("raw-archive-mutated")]
    public void ValidateStagingReadyOrThrow_FailsClosedWithAssetsStageHint_WhenMissingOrStale(string scenario)
    {
        using var fixture = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, stagingDir) = CreateFullyStagedFixture(fixture.Root);

        switch (scenario)
        {
            case "missing-staging-dir":
                Directory.Delete(stagingDir, recursive: true);
                break;

            case "legacy-asset-root":
            {
                var manifestPath = Path.Combine(stagingDir, "cache-manifest.json");
                var text = File.ReadAllText(manifestPath, Encoding.UTF8)
                    .Replace("\"res://Assets\"", "\"res://LegacyRoot\"", StringComparison.Ordinal);
                File.WriteAllText(manifestPath, text, Utf8NoBom);
                break;
            }

            case "stale-subdomain-stamp":
                File.WriteAllText(
                    Path.Combine(stagingDir, ".stamps", "dialogue.json"),
                    """{"name":"dialogue","hash":"stale000000000000"}""",
                    Utf8NoBom);
                break;

            case "missing-subdomain-marker":
                File.Move(Path.Combine(stagingDir, "World", "WorldManifest.res"),
                    Path.Combine(stagingDir, "World", "WorldManifest.tres"));
                break;

            case "missing-closure-audit":
                File.Delete(Path.Combine(stagingDir, ExternalAssetPackInspector.ClosureAuditStampRelPath));
                break;

            case "stale-closure-audit-plan":
            {
                var auditPath = Path.Combine(stagingDir, ExternalAssetPackInspector.ClosureAuditStampRelPath);
                var text = File.ReadAllText(auditPath, Encoding.UTF8);
                using var doc = JsonDocument.Parse(text);
                var oldPlan = doc.RootElement.GetProperty("planHash").GetString()!;
                File.WriteAllText(auditPath, text.Replace(oldPlan, "0000000000000000", StringComparison.Ordinal), Utf8NoBom);
                break;
            }

            case "raw-archive-mutated":
                File.WriteAllBytes(Path.Combine(rawDir, "sss.mkf"), Encoding.UTF8.GetBytes("mutated-sss-archive"));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }

        using var _ = new ScopedEnvVars(
            ("PAL_RAW_DATA_DIR", rawDir),
            ("PAL_CACHE_DIR", cacheDir));

        var readiness = ExternalAssetPackInspector.InspectStagingReadiness(requireRawData: true);
        Assert.False(readiness.IsReady);
        Assert.False(string.IsNullOrWhiteSpace(readiness.Reason));

        var ex = Assert.Throws<InvalidOperationException>(() => ExternalAssetPackInspector.ValidateStagingReadyOrThrow());
        Assert.Contains("make assets-stage", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(rawDir, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(cacheDir, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(stagingDir, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static (string RawDir, string CacheDir, string StagingDir) CreateFullyStagedFixture(string root)
    {
        var rawDir = Path.Combine(root, "secret-raw-readiness");
        var cacheDir = Path.Combine(root, "secret-cache-readiness");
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
                }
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

    private sealed class ScopedEnvVars : IDisposable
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
