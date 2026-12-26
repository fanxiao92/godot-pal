using System.Text.Json.Serialization;

namespace Pal.Build.Arch;

public sealed class AffectedMapConfig
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    [JsonPropertyName("smokeGameCategory")]
    public string SmokeGameCategory { get; set; } = "Smoke";

    [JsonPropertyName("testProjects")]
    public Dictionary<string, string> TestProjects { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("gameCategories")]
    public List<string> GameCategories { get; set; } = [];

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

    // One rule may explicitly own a union. Separate rules are never ordered overrides.
    [JsonPropertyName("modules")]
    public List<string> Modules { get; set; } = [];

    [JsonPropertyName("sets")]
    public List<string> Sets { get; set; } = [];

    // Exact files within this rule's test scope that provide infrastructure to other suites.
    [JsonPropertyName("sharedInputs")]
    public List<string> SharedInputs { get; set; } = [];

    [JsonPropertyName("narrowGameTestCategory")]
    public bool NarrowGameTestCategory { get; set; }
}

public sealed record AffectedFileDecision(
    string File,
    IReadOnlyList<string> Rules,
    string Action,
    IReadOnlyList<string> Targets,
    string Reason)
{
    public string[] Modules { get; init; } = [];
    public string[] Sets { get; init; } = [];
}

public sealed record AffectedSelectionResult(
    int MapVersion,
    string Mode,
    string Reason,
    IReadOnlyList<string> ChangedFiles,
    IReadOnlyList<AffectedFileDecision> FileDecisions,
    IReadOnlyList<string> UnmatchedFiles,
    IReadOnlyList<string> Targets)
{
    public GitComparison? Git { get; init; }
    public string CandidateLevel { get; init; } = "L3";
    public string[] CandidateTargets { get; init; } = [];
    public string[] Modules { get; init; } = [];
    public string[] RequiredSets { get; init; } = [];
    public string[] MandatoryReasons { get; init; } = [];
    public string[] UnadmittedModules { get; init; } = [];
    // Labels from this checkout only. Never accept them from a downloaded plan or as a case inventory.
    [JsonIgnore]
    internal IReadOnlyDictionary<string, string[]?>? PublicSuiteCategories { get; init; }
    public string ActualLevel => Mode == "full" ? "L3" : CandidateLevel;
}

public sealed record GitComparison(
    string Source,
    string? BaseTip,
    string? MergeBase,
    string? PullRequestHead,
    string TestedCommit,
    string[] TrustFailures)
{
    public bool Trusted => TrustFailures.Length == 0;
    // Only D/R source records prove that an absent mapped file is part of this change.
    [JsonInclude]
    public IReadOnlyList<string> RemovedPaths { get; internal init; } = [];
}

public sealed record GitChangedFilesResult(
    string BaseCommit,
    IReadOnlyList<string> Files)
{
    public GitComparison? Git { get; init; }
}

public sealed record StaticProjectGraph(
    IReadOnlyList<string> Projects,
    IReadOnlyDictionary<string, List<string>> Forward,
    IReadOnlyDictionary<string, List<string>> Reverse)
{
    internal List<(string File, string Project)> LinkedInputs { get; init; } = [];
}

// Only controlled diagnostics cross the verification/report boundary. Do not attach parser or IO exceptions.
public sealed class AffectedAnalysisException : InvalidOperationException
{
    internal AffectedAnalysisException(string code, string detail) : base($"{code}: {detail}") => Code = code;

    public string Code { get; }
    public string SafeMessage => Message;
}

public sealed record AffectedMapCheckResult(
    bool Passed,
    IReadOnlyList<string> Errors,
    int CheckedProjects,
    IReadOnlyList<string> CategoriesFound);
