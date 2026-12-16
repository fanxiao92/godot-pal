using System.Text.Json.Serialization;

namespace Pal.Build.Arch;

public sealed class AffectedMapConfig
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    [JsonPropertyName("smokeGameCategory")]
    public string SmokeGameCategory { get; set; } = "Smoke";

    [JsonPropertyName("testProjects")]
    public Dictionary<string, string> TestProjects { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("rules")]
    public List<AffectedRuleConfig> Rules { get; set; } = [];
}

public sealed class AffectedRuleConfig
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("paths")]
    public List<string> Paths { get; set; } = [];

    [JsonPropertyName("action")]
    public string? Action { get; set; }

    [JsonPropertyName("project")]
    public string? Project { get; set; }

    [JsonPropertyName("targets")]
    public List<string>? Targets { get; set; }

    [JsonPropertyName("narrowGameTestCategory")]
    public bool NarrowGameTestCategory { get; set; }
}

public sealed record AffectedFileDecision(
    string File,
    IReadOnlyList<string> Rules,
    string Action,
    IReadOnlyList<string> Targets,
    string Reason);

public sealed record AffectedSelectionResult(
    int MapVersion,
    string Mode,
    string Reason,
    IReadOnlyList<string> ChangedFiles,
    IReadOnlyList<AffectedFileDecision> FileDecisions,
    IReadOnlyList<string> UnmatchedFiles,
    IReadOnlyList<string> Targets);

public sealed record GitChangedFilesResult(
    string BaseCommit,
    IReadOnlyList<string> Files);

public sealed record StaticProjectGraph(
    IReadOnlyList<string> Projects,
    IReadOnlyDictionary<string, List<string>> Forward,
    IReadOnlyDictionary<string, List<string>> Reverse);

public sealed record AffectedMapCheckResult(
    bool Passed,
    IReadOnlyList<string> Errors,
    int CheckedProjects,
    IReadOnlyList<string> CategoriesFound);
