using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class Win95AssetBaselineCliTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"pal-baseline-cli-{Guid.NewGuid():N}");

    public Win95AssetBaselineCliTests()
    {
        Directory.CreateDirectory(root);
    }

    [Fact]
    public async Task Export_asset_baseline_cli_emits_valid_json_matching_static_source()
    {
        var result = await CliProcess.Run(root, "export-asset-baseline");
        Assert.True(result.ExitCode == 0, $"stderr={result.Stderr}");
        Assert.Empty(result.Stderr);

        JsonObject json = JsonNode.Parse(result.Stdout)!.AsObject();
        Assert.Equal(Win95AssetBaseline.FormatVersion, json["formatVersion"]!.GetValue<int>());
        Assert.Equal("pal-98-win95", json["baseline"]!.GetValue<string>());

        JsonObject hardcoded = json["hardcoded"]!.AsObject();
        Assert.Equal(Win95AssetBaseline.HardcodedDataSpriteChunks, ReadInts(hardcoded["dataSpriteChunks"]!.AsArray()));
        Assert.Equal(Win95AssetBaseline.HardcodedFbpIds, ReadInts(hardcoded["fbpIds"]!.AsArray()));
        Assert.Equal(Win95AssetBaseline.HardcodedMgoIds, ReadInts(hardcoded["mgoIds"]!.AsArray()));
        Assert.Equal(Win95AssetBaseline.HardcodedRngIds, ReadInts(hardcoded["rngIds"]!.AsArray()));
        Assert.Equal(Win95AssetBaseline.IntroPaletteIds, ReadInts(hardcoded["introPaletteIds"]!.AsArray()));
        Assert.Equal(Win95AssetBaseline.HardcodedBgmIds, ReadInts(hardcoded["bgmIds"]!.AsArray()));
        Assert.Equal(Win95AssetBaseline.HardcodedSfxIds, ReadInts(hardcoded["sfxIds"]!.AsArray()));
        Assert.Equal(4, json["fixedArchives"]!.AsArray().Count);
    }

    [Fact]
    public void AssetStagingPipeline_exports_full_campaign_and_omits_deprecated_subdomains()
    {
        string repoRoot = FindRepoRoot();
        string stagingPipelinePath = Path.Combine(repoRoot, "tools", "Pal.Build", "Assets", "AssetStagingPipeline.cs");
        string text = File.ReadAllText(stagingPipelinePath);

        Assert.DoesNotContain("SummonSprites", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("summon-sprites", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("T3DefaultBgmIds", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Resolve-T3PrepareScope", text, StringComparison.Ordinal);

        Assert.Contains("\"--bgm-ids\", \"all\"", text, StringComparison.Ordinal);
        Assert.Contains("\"--sfx-ids\", \"all\"", text, StringComparison.Ordinal);
        Assert.Contains("\"--rng-ids\", \"all\"", text, StringComparison.Ordinal);
        Assert.Contains("\"--fbp-ids\", \"all\"", text, StringComparison.Ordinal);
        Assert.Contains("\"--mgo-ids\", \"default\"", text, StringComparison.Ordinal);
    }

    private static int[] ReadInts(JsonArray arr) => arr.Select(n => n!.GetValue<int>()).ToArray();

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "GodotPal.sln")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new InvalidOperationException("Could not locate repository root containing GodotPal.sln.");
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
