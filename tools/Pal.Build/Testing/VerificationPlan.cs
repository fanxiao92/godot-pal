using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Pal.Build.Arch;
using Pal.Build.Core;

namespace Pal.Build.Testing;

internal sealed record VerificationOptions(
    bool Coverage,
    [property: JsonIgnore] string? Filter,
    bool IncludeRealAssets,
    [property: JsonIgnore] string? GodotPath)
{
    public bool Filtered => !string.IsNullOrWhiteSpace(Filter);
    public string? FilterSha256 => FilterDigest(Filter);

    internal static string? FilterDigest(string? filter) => string.IsNullOrWhiteSpace(filter)
        ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(filter)));
}

internal sealed record DirectTestScope(string Project, string? FilterSha256)
{
    public string[] Categories { get; init; } = [];
    public bool IncludeRealAssets { get; init; }
    public bool Filtered => FilterSha256 != null || Categories.Length > 0;
}

internal sealed record VerificationPlan(
    VerificationOptions Options,
    string? BaseCommit,
    AffectedSelectionResult? Changes,
    string Level,
    string[] Modules,
    string[] Required,
    IReadOnlyDictionary<string, string> AllowedSkips,
    string[] EscalationReasons)
{
    public int Version => 1;
    public string Scope { get; init; } = "verification";
    public string[] Independent => ["gpu-e2e", "device-input", "visual-review"];

    private static readonly string[] Preflight = ["unit-boundary", "repo-hygiene", "check-map"];
    private static readonly string[] Dotnet = ["core-unit", "analyzers-unit", "build-unit", "extract-unit", "solver-unit", "extract-integration", "solver-integration"];
    private static readonly string[] Full = [.. Preflight, "check-ledger", "solution-build", "resource-lint", .. Dotnet, "prepare", "game:*"];

    public static bool RequiresTrx(string id) =>
        Dotnet.Contains(id) || id == "prepare" || id.StartsWith("game:", StringComparison.Ordinal);

    public static VerificationPlan ForScope(string command, string? godotPath)
    {
        // Fixed job scopes are not impact decisions. An omitted check is not an exemption from the other jobs.
        string[] checks = command switch
        {
            "test check-arch" => [.. Preflight, "check-ledger", "analyzers-unit", "solution-build"],
            "ci preflight" => [.. Preflight],
            "ci dotnet" => [.. Preflight, "check-ledger", .. Dotnet],
            "ci prepare" => ["resource-lint", "prepare"],
            "ci game" => ["resource-lint", "game:*"],
            _ => throw new InvalidOperationException("Unknown verification scope."),
        };
        var options = new VerificationOptions(command == "ci dotnet", null, false, godotPath);
        return new(options, null, null, "partial", [], checks, new Dictionary<string, string>(), []) { Scope = command };
    }

    public static VerificationPlan FromSelection(string baseCommit, AffectedSelectionResult selection, VerificationOptions options)
    {
        var required = new List<string>(Preflight);
        var level = selection.Mode switch
        {
            "full" => "L3",
            "no-op" => "L0",
            _ when selection.Targets.Any(t => t.StartsWith("game:", StringComparison.Ordinal) && t != "game:Smoke") => "L2",
            _ => "L1",
        };
        if (level == "L3")
        {
            options = options with { Filter = null };
            required.AddRange(Full);
        }
        else if (level != "L0")
        {
            var game = selection.Targets.Where(t => t.StartsWith("game:", StringComparison.Ordinal)).ToArray();
            if (game.Any(t => t.Equals("game:E2E", StringComparison.OrdinalIgnoreCase) || t.Equals("game:RealAssets", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Local-only categories cannot be selected by the affected map.");
            if (selection.Targets.Contains("prepare") || game.Length > 0) required.Add("resource-lint");
            if (selection.Targets.Contains("core-unit"))
            {
                if (!options.Filtered) required.Add("analyzers-unit");
                required.Add("build-unit");
            }
            required.AddRange(selection.Targets.Except(game));
            if (game.Length > 0)
            {
                var categories = game.Contains("game:*") ? "*" : string.Join('|', game.Select(t => t[5..]).Order(StringComparer.Ordinal));
                required.Add($"game:{categories}");
            }
        }

        var modules = selection.FileDecisions.SelectMany(d => d.Rules).Distinct().Order(StringComparer.Ordinal).ToArray();
        return new(options, baseCommit, selection, level, modules, required.Distinct().ToArray(),
            Full.Except(required).ToDictionary(id => id, _ => selection.Reason),
            level == "L3" ? [selection.Reason] : []);
    }
}

internal sealed class VerificationRun(string? testedCommit, VerificationPlan plan)
{
    public static bool IsVerification(string command) => command is
        "test affected" or "test full" or "test all" or "test check-arch" or "ci preflight" or "ci dotnet" or "ci prepare" or "ci game";

    public static string OutputLabel(string root, string directory)
    {
        var relative = RepoRootResolver.ConvertToRepoRelativePath(root, directory);
        return relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? "<external-output>" : relative;
    }

    public static bool HasEvidence(string root, string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        var dir = Path.GetFullPath(output, root);
        return Path.Exists(Path.Combine(dir, "run-summary.json")) || Path.Exists(Path.Combine(dir, "raw")) || Path.Exists(Path.Combine(dir, "trx"));
    }

    [JsonIgnore]
    public TrxTimingReport Timings { get; } = new();
    public Guid RunId { get; } = Guid.NewGuid();
    public string? TestedCommit { get; } = testedCommit;
    public VerificationPlan Plan { get; } = plan;
    public List<VerificationStep> Executed { get; } = [];
    public IEnumerable<string> Unverified => Plan.Required.Except(Executed.Where(step => step.Status == "passed").Select(step => step.Id));

    public static async Task<VerificationRun> PlanAsync(string root, string? baseRef, bool forceAll, VerificationOptions options, CancellationToken token)
    {
        if (options.IncludeRealAssets && (IsCi("GITHUB_ACTIONS") || IsCi("CI")))
            throw new InvalidOperationException("Verification planning: --include-real-assets is local-only.");

        static bool IsCi(string key) => Environment.GetEnvironmentVariable(key)?.ToLowerInvariant() is "true" or "1";
        var stage = "Git HEAD";
        try
        {
            var commit = await ReadHeadAsync(root, token).ConfigureAwait(false);
            stage = "Git comparison";
            var git = await AffectedSelector.GetChangedFilesFromGitAsync(root, baseRef, token).ConfigureAwait(false);
            stage = AffectedSelector.DefaultMapPath + " / solution graph";
            var selection = AffectedSelector.ResolveSelection(root, git.Files, forceAll: forceAll);
            return new(commit, VerificationPlan.FromSelection(git.BaseCommit, selection, options));
        }
        catch (Exception ex)
        {
            // Git refs, parser diagnostics and exception messages may contain private paths.
            throw new InvalidOperationException($"Verification planning failed at {stage} ({ex.GetType().Name}).", ex);
        }
    }

    public static async Task<string> ReadHeadAsync(string root, CancellationToken token)
    {
        var head = await ProcessRunner.RunCaptureAsync("git", ["rev-parse", "--verify", "HEAD"], root, token).ConfigureAwait(false);
        if (head.ExitCode != 0 || string.IsNullOrWhiteSpace(head.StdOut))
            throw new InvalidOperationException("Cannot identify tested Git HEAD.");
        return head.StdOut.Trim();
    }
}
