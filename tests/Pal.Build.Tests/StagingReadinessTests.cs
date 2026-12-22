using System.Text;
using System.Text.Json;
using Pal.Build.Assets;
using Pal.Build.Tests.Fixtures;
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
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var (rawDir, cacheDir, stagingDir) = CreateFullyStagedFixture(fixture);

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
    [InlineData("missing-staging-dir")]
    [InlineData("legacy-asset-root")]
    [InlineData("stale-subdomain-stamp")]
    [InlineData("missing-subdomain-marker")]
    [InlineData("missing-closure-audit")]
    [InlineData("stale-closure-audit-plan")]
    [InlineData("raw-archive-mutated")]
    public void ValidateStagingReadyOrThrow_FailsClosedWithAssetsStageHint_WhenMissingOrStale(string scenario)
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var (rawDir, cacheDir, stagingDir) = CreateFullyStagedFixture(fixture);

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
                File.Delete(Path.Combine(stagingDir, "World", "WorldManifest.tres"));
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

    private static (string RawDir, string CacheDir, string StagingDir) CreateFullyStagedFixture(FakeRepoFixture fixture)
    {
        var rawDir = Path.Combine(fixture.RootDir, "secret-raw-readiness");
        var cacheDir = Path.Combine(fixture.RootDir, "secret-cache-readiness");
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

        var stagingDir = Path.Combine(cacheDir, "staging", rawHash);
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
                    File.WriteAllText(markerPath, "[gd_resource]\n", Utf8NoBom);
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
