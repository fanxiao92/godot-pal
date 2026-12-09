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
    public void T3Assets_default_scope_covers_all_engine_hardcoded_assets_and_omits_deprecated_summon_subdomain()
    {
        string repoRoot = FindRepoRoot();
        string t3AssetsPath = Path.Combine(repoRoot, "scripts", "pal", "T3Assets.psm1");
        string text = File.ReadAllText(t3AssetsPath);

        Assert.DoesNotContain("SummonSprites", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("summon-sprites", text, StringComparison.OrdinalIgnoreCase);

        HashSet<int> bgmIds = ParseScriptIntList(text, "T3DefaultBgmIds");
        foreach (int id in Win95AssetBaseline.HardcodedBgmIds)
            Assert.Contains(id, bgmIds);
        Assert.DoesNotContain(50, bgmIds);

        HashSet<int> sfxIds = ParseScriptIntList(text, "T3DefaultSfxIds");
        foreach (int id in Win95AssetBaseline.HardcodedSfxIds)
            Assert.Contains(id, sfxIds);

        HashSet<int> rngIds = ParseScriptIntList(text, "T3DefaultCutsceneRngIds");
        foreach (int id in Win95AssetBaseline.HardcodedRngIds)
            Assert.Contains(id, rngIds);

        Assert.Matches(@"\$script:T3DefaultCutsceneFbpIds\s*=\s*'default'", text);
        Assert.Matches(@"\$script:T3DefaultCutsceneMgoIds\s*=\s*'default'", text);
    }

    private static int[] ReadInts(JsonArray arr) => arr.Select(n => n!.GetValue<int>()).ToArray();

    private static HashSet<int> ParseScriptIntList(string text, string variableName)
    {
        Match m = Regex.Match(text, $@"\$script:{Regex.Escape(variableName)}\s*=\s*'([^']+)'");
        Assert.True(m.Success, $"Could not find $script:{variableName} in T3Assets.psm1");
        return m.Groups[1].Value
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(int.Parse)
            .ToHashSet();
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "pal.ps1")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new InvalidOperationException("Could not locate repository root containing pal.ps1.");
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
