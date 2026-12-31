using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    // Replay needs the effective filter flag for planning, but never the original expression.
    public bool Filtered => FilterSha256 != null;
    public string? FilterSha256 { get; init; } = FilterDigest(Filter);

    internal static string? FilterDigest(string? filter) => string.IsNullOrWhiteSpace(filter)
        ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(filter)));
}

internal sealed record DirectTestScope(string Project, string? FilterSha256)
{
    public string[] Categories { get; init; } = [];
    public bool IncludeRealAssets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GameManifestSha256 { get; init; }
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
    private const int CurrentVersion = 2;
    public int Version { get; private init; } = CurrentVersion;
    public string Scope { get; init; } = "verification";
    public string[] Independent => ["gpu-e2e", "device-input", "visual-review"];

    private static readonly string[] Preflight = ["unit-boundary", "repo-hygiene", "check-map"];
    private static readonly string[] Dotnet = ["core-unit", "gas-unit", "inventory-unit", "interaction-unit", "narrative-unit", "tabledata-unit", "rpg-unit", "analyzers-unit", "build-unit", "extract-unit", "solver-unit", "extract-integration", "solver-integration"];
    private static readonly string[] Full = [.. Preflight, "check-ledger", "check-tabledata", "solution-build", "resource-lint", .. Dotnet, "prepare", "game:*"];

    internal static IEnumerable<string> FullTestChecks => Full.Where(RequiresTrx);
    public static bool RequiresTrx(string id) => TestProjectName(id) != null;

    // TestOrchestrator writes trx/{DotnetTestStepOptions.Name}.trx, including one file for the Game union.
    internal static string? TestProjectName(string id) => id switch
    {
        "core-unit" => "Pal.Core.UnitTests",
        "gas-unit" => "Pal.Gameplay.GAS.UnitTests",
        "inventory-unit" => "Pal.Gameplay.Inventory.UnitTests",
        "interaction-unit" => "Pal.Gameplay.Interaction.UnitTests",
        "narrative-unit" => "Pal.Gameplay.Narrative.UnitTests",
        "tabledata-unit" => "Pal.Gameplay.TableData.UnitTests",
        "rpg-unit" => "Pal.Rpg.Tests",
        "analyzers-unit" => "Pal.Analyzers.Tests",
        "build-unit" => "Pal.Build.Tests",
        "extract-unit" => "Pal.Extract.UnitTests",
        "solver-unit" => "Pal.BattleSolver.UnitTests",
        "extract-integration" => "Pal.Extract.IntegrationTests",
        "solver-integration" => "Pal.BattleSolver.IntegrationTests",
        "prepare" => "Pal.Prepare.Tests",
        _ when id.StartsWith("game:", StringComparison.Ordinal) && id.Length > 5 => "Pal.Game.Tests",
        _ => null,
    };

    public static VerificationPlan ForScope(string command, string? godotPath) => ForScope(command, godotPath, CurrentVersion);

    // Project a PR verification plan onto one CI job. Returns null when the job is exempt under L0/L1/L2.
    internal static VerificationPlan? ForCiJob(string job, VerificationPlan prPlan, string? godotPath = null)
    {
        if (job is not ("preflight" or "dotnet" or "prepare" or "game"))
            throw new InvalidOperationException("Unknown CI job.");
        var command = $"ci {job}";
        if (job == "preflight" || prPlan.Level == "L3")
            return ForScope(command, godotPath, CurrentVersion);
        if (prPlan.Level == "L0")
            return null;

        var required = prPlan.Required.ToHashSet(StringComparer.Ordinal);
        return job switch
        {
            "dotnet" => ForScope(command, godotPath, CurrentVersion) with
            {
                Required =
                [
                    .. Preflight,
                    .. (required.Contains("check-ledger") ? ["check-ledger"] : Array.Empty<string>()),
                    .. (required.Contains("check-tabledata") ? ["check-tabledata"] : Array.Empty<string>()),
                    "solution-build",
                    .. Dotnet.Where(required.Contains),
                ],
            },
            "prepare" => required.Contains("prepare") ? ForScope(command, godotPath, CurrentVersion) : null,
            "game" => prPlan.Required.SingleOrDefault(id => id.StartsWith("game:", StringComparison.Ordinal)) is { } gameCheck
                ? ForScope(command, godotPath, CurrentVersion) with { Required = ["resource-lint", gameCheck] }
                : null,
            _ => throw new InvalidOperationException("Unknown CI job."),
        };
    }

    internal static bool IsSatisfiedBy(string requiredCheck, IReadOnlySet<string> executedChecks)
    {
        if (executedChecks.Contains(requiredCheck)) return true;
        if (requiredCheck.StartsWith("game:", StringComparison.Ordinal) && executedChecks.Contains("game:*"))
            return true;
        if (requiredCheck.StartsWith("game:", StringComparison.Ordinal) && requiredCheck != "game:*")
        {
            var needed = requiredCheck[5..].Split('|');
            foreach (var executed in executedChecks)
            {
                if (!executed.StartsWith("game:", StringComparison.Ordinal) || executed == "game:*") continue;
                var present = executed[5..].Split('|').ToHashSet(StringComparer.Ordinal);
                if (needed.All(present.Contains)) return true;
            }
        }
        return false;
    }

    internal static VerificationPlan ReadForExpectedScope(string command, JsonElement recorded, VerificationPlan? expectedScope, bool allowSuperset = false)
    {
        const string mismatch = "Verification plan disagrees with the command or recorded selection.";
        if (command is not ("ci preflight" or "ci dotnet" or "ci prepare" or "ci game"))
            return ReadForReplay(command, recorded);
        var version = recorded.GetProperty("version").GetInt32();
        if (version != CurrentVersion) throw new InvalidOperationException(mismatch);
        var baseline = expectedScope ?? ForScope(command, null, version);
        if (!allowSuperset)
        {
            var canonicalExact = JsonSerializer.SerializeToElement(baseline, JsonSerializerOptions.Web);
            if (!JsonElement.DeepEquals(recorded, canonicalExact))
                throw new InvalidOperationException(mismatch);
            return baseline;
        }
        if (!recorded.TryGetProperty("required", out var reqEl) || reqEl.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException(mismatch);
        var recordedRequired = reqEl.EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
        if (recordedRequired.Length == 0 ||
            recordedRequired.Distinct(StringComparer.Ordinal).Count() != recordedRequired.Length ||
            recordedRequired.Any(id => !IsSafeCheckId(id)))
            throw new InvalidOperationException(mismatch);
        var recordedSet = recordedRequired.ToHashSet(StringComparer.Ordinal);
        if (expectedScope != null && !expectedScope.Required.All(id => IsSatisfiedBy(id, recordedSet)))
            throw new InvalidOperationException(mismatch);
        // When a job was optional (expectedScope == null) but ran conservatively anyway, require at least valid job checks.
        var template = ForScope(command, null, version);
        var expected = template with { Required = recordedRequired };
        var canonical = JsonSerializer.SerializeToElement(expected, JsonSerializerOptions.Web);
        if (!JsonElement.DeepEquals(recorded, canonical))
            throw new InvalidOperationException(mismatch);
        return expected;
    }

    internal static VerificationPlan ReadForSupersetReplay(string command, JsonElement recorded) =>
        ReadForExpectedScope(command, recorded, expectedScope: ForScope(command, null, CurrentVersion), allowSuperset: true);

    private static bool IsSafeCheckId(string id)
    {
        if (id == "game:*") return true;
        if (id.StartsWith("game:", StringComparison.Ordinal) && id.Length > 5)
        {
            var parts = id[5..].Split('|');
            return parts.Length > 0 && parts.All(part =>
                part.Length is >= 2 and <= 64 &&
                !part.Equals("E2E", StringComparison.OrdinalIgnoreCase) &&
                !part.Equals("RealAssets", StringComparison.OrdinalIgnoreCase) &&
                part.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'));
        }
        return id.Length is >= 2 and <= 64 && char.IsAsciiLetterLower(id[0]) &&
            id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
    }

    private static VerificationPlan ForScope(string command, string? godotPath, int version)
    {
        // Fixed job scopes are not impact decisions. An omitted check is not an exemption from the other jobs.
        string[] checks = command switch
        {
            "test check-arch" => [.. Preflight, "check-ledger", "analyzers-unit", "solution-build"],
            "ci preflight" => [.. Preflight],
            "ci dotnet" when version == 1 => [.. Preflight, "check-ledger", .. Dotnet],
            "ci dotnet" => [.. Preflight, "check-ledger", "check-tabledata", "solution-build", .. Dotnet],
            "ci prepare" => ["resource-lint", "prepare"],
            "ci game" => ["resource-lint", "game:*"],
            _ => throw new InvalidOperationException("Unknown verification scope."),
        };
        var options = new VerificationOptions(command == "ci dotnet", null, false, godotPath);
        return new(options, null, null, "partial", [], checks, new Dictionary<string, string>(), []) { Scope = command, Version = version };
    }

    internal static bool IsGitObjectId(string commit) =>
        commit.Length is 40 or 64 && commit.All(char.IsAsciiHexDigit) && commit.Any(c => c != '0');

    public static VerificationPlan ReadForReplay(string command, JsonElement recorded)
    {
        const string mismatch = "Verification plan disagrees with the command or recorded selection.";
        var version = recorded.GetProperty("version").GetInt32();
        if (version is not (1 or CurrentVersion)) throw new InvalidOperationException(mismatch);
        VerificationPlan expected;
        if (command is "test full" or "test all" or "test affected")
        {
            var baseCommit = recorded.GetProperty("baseCommit").GetString();
            AffectedSelectionResult? selection;
            VerificationOptions? options;
            try
            {
                selection = recorded.GetProperty("changes").Deserialize<AffectedSelectionResult>(JsonSerializerOptions.Web);
                options = recorded.GetProperty("options").Deserialize<VerificationOptions>(JsonSerializerOptions.Web);
            }
            catch (JsonException ex)
            {
                // Serializer diagnostics can contain private input. Never echo them in report errors.
                throw new InvalidOperationException(mismatch, ex);
            }

            if (selection == null || options == null || options.FilterSha256 is { } digest &&
                (digest.Length != 64 || !digest.All(char.IsAsciiHexDigitUpper))) throw new InvalidOperationException(mismatch);
            if (version == 1)
            {
                if (baseCommit == null || !IsGitObjectId(baseCommit) || selection.MapVersion != 1 || !MatchesV1(command, selection))
                    throw new InvalidOperationException(mismatch);
            }
            else
            {
                if (selection.Git is not { } git || git.MergeBase != baseCommit || !ValidComparison(git))
                    throw new InvalidOperationException(mismatch);
                selection = AffectedRules.ReplayV2(selection, command is "test full" or "test all");
            }
            expected = FromSelection(baseCommit, selection, options) with { Version = version };
        }
        else
        {
            expected = ForScope(command, null, version);
        }

        // Never normalize the supplied JSON: missing or extra evidence must fail the comparison.
        var canonical = version == 1 && expected.Changes is { } old
            ? V1SelectionPlan(expected, old) : JsonSerializer.SerializeToElement(expected, JsonSerializerOptions.Web);
        if (!JsonElement.DeepEquals(recorded, canonical)) throw new InvalidOperationException(mismatch);
        return expected;
    }

    private static bool ValidComparison(GitComparison git)
    {
        if (git.TestedCommit == null || !IsGitObjectId(git.TestedCommit) || git.TrustFailures == null ||
            git.Source is not ("local" or "pull_request") || git.Source == "local" && git.PullRequestHead != null) return false;
        foreach (var id in new[] { git.BaseTip, git.MergeBase, git.PullRequestHead })
            if (id != null && (!IsGitObjectId(id) || id.Length != git.TestedCommit.Length)) return false;
        // A missing merge base is a recorded reason for full verification, not the PR base tip.
        return (!git.Trusted && git.MergeBase == null) ||
            git.MergeBase != null && git.BaseTip != null && (git.Source == "local" || git.PullRequestHead != null);
    }

    // Project the historical wire shape, not the v2 DTO defaults introduced after these runs were written.
    private static JsonElement V1SelectionPlan(VerificationPlan plan, AffectedSelectionResult selection) =>
        JsonSerializer.SerializeToElement(new
        {
            plan.Version, plan.Scope, plan.Options, plan.BaseCommit, plan.Level, plan.Modules, plan.Required,
            plan.AllowedSkips, plan.EscalationReasons, plan.Independent,
            changes = new
            {
                selection.MapVersion, selection.Mode, selection.Reason, selection.ChangedFiles,
                fileDecisions = selection.FileDecisions.Select(d => new { d.File, d.Rules, d.Action, d.Targets, d.Reason }),
                selection.UnmatchedFiles, selection.Targets,
            },
        }, JsonSerializerOptions.Web);

    private static bool MatchesV1(string command, AffectedSelectionResult selection)
    {
        if (string.IsNullOrWhiteSpace(selection.Reason) || selection.ChangedFiles == null || selection.Targets == null ||
            selection.UnmatchedFiles == null || selection.FileDecisions == null ||
            selection.ChangedFiles.Count != selection.FileDecisions.Count)
            return false;

        // Version 1 records --all in the selection reason, not as a separate command or option.
        const string explicitFull = "Explicit full verification requested.";
        var reasons = new List<string>();
        if (command is "test full" or "test all" || selection.Reason.StartsWith(explicitFull, StringComparison.Ordinal))
            reasons.Add(explicitFull);

        var unmatched = new List<string>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < selection.ChangedFiles.Count; i++)
        {
            var file = selection.ChangedFiles[i];
            var decision = selection.FileDecisions[i];
            if (string.IsNullOrWhiteSpace(file) || (i > 0 && string.CompareOrdinal(selection.ChangedFiles[i - 1], file) >= 0) ||
                decision == null || decision.File != file || decision.Targets == null || decision.Rules == null ||
                decision.Rules.Any(string.IsNullOrWhiteSpace))
                return false;

            switch (decision.Action)
            {
                case "full" when decision.Targets is ["full"] && decision.Rules.Count == 0:
                    if (decision.Reason != "unmatched path -> safe fallback to full") return false;
                    unmatched.Add(file);
                    reasons.Add($"Unmatched path '{file}' triggers safe fallback to full.");
                    break;
                case "full" when decision.Targets is ["full"]:
                    if (decision.Reason != "matched mandatory full-fallback rule") return false;
                    reasons.Add($"File '{file}' matched full-fallback rule ({string.Join(", ", decision.Rules)}).");
                    break;
                case "none" when decision.Rules.Count > 0 && decision.Targets.Count == 0:
                    if (decision.Reason != "docs/reference only (no-op)") return false;
                    break;
                case "targeted" when decision.Rules.Count > 0 && decision.Targets.Count > 0:
                    if (decision.Reason != "matched target rules" ||
                        decision.Targets.Any(t => string.IsNullOrWhiteSpace(t) || !RequiresTrx(t)) ||
                        !decision.Targets.SequenceEqual(decision.Targets.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)))
                        return false;
                    targets.UnionWith(decision.Targets);
                    break;
                default:
                    return false;
            }
        }

        if (!selection.UnmatchedFiles.SequenceEqual(unmatched)) return false;
        if (reasons.Count > 0)
        {
            // AffectedSelector's v1 full selection is not the expanded L3 checklist.
            return selection.Mode == "full" && selection.Reason == string.Join(' ', reasons) &&
                selection.Targets is ["core-unit", "extract-unit", "extract-integration", "solver-unit", "solver-integration", "prepare", "game:*"];
        }
        if (targets.Count == 0)
            return selection.Mode == "no-op" && selection.Targets.Count == 0 && selection.Reason == (selection.ChangedFiles.Count == 0
                ? "No changed files detected." : "Only documentation/reference files changed; no tests required.");

        if (selection.Mode != "targeted" || (selection.Reason != "Targeted incremental selection." &&
            !targets.Any(t => t.StartsWith("game:", StringComparison.Ordinal) &&
                selection.Reason == $"Targeted incremental selection (Pal.Core transitive Game narrowed to {t}).")))
            return false;
        if (targets.Contains("game:*"))
            targets.RemoveWhere(t => t.StartsWith("game:", StringComparison.Ordinal) && t != "game:*");
        return selection.Targets.SequenceEqual(targets.Order(StringComparer.OrdinalIgnoreCase));
    }

    public static VerificationPlan FromSelection(string? baseCommit, AffectedSelectionResult selection, VerificationOptions options)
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
            options = options with { Filter = null, FilterSha256 = null };
            required.AddRange(Full);
        }
        else if (level != "L0")
        {
            var game = selection.Targets.Where(t => t.StartsWith("game:", StringComparison.Ordinal)).ToArray();
            if (game.Any(t => t.Equals("game:E2E", StringComparison.OrdinalIgnoreCase) || t.Equals("game:RealAssets", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Local-only categories cannot be selected by the affected map.");
            if (selection.Targets.Contains("prepare") || game.Length > 0) required.Add("resource-lint");
            if (selection.Targets.Contains("tabledata-unit")) required.Add("check-tabledata");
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

        var modules = selection.MapVersion == 1
            ? selection.FileDecisions.SelectMany(d => d.Rules).Distinct().Order(StringComparer.Ordinal).ToArray()
            : selection.Modules;
        string[] escalations = level != "L3" ? [] : selection.MapVersion == 1 ? [selection.Reason] : selection.MandatoryReasons;
        return new(options, baseCommit, selection, level, modules, required.Distinct().ToArray(),
            Full.Except(required).ToDictionary(id => id, _ => selection.Reason), escalations);
    }

    // Expand a v2 full plan into its exact L1/L2 candidate plan ONLY when every affected module is admitted
    // and no mandatory risk, trust, or unmatched-file escalation exists. Uses ShadowCandidate.FromFullPlan
    // as the single source of truth across preflight, ci-gate, ci-shadow, and ci-verify.
    internal static VerificationPlan FromAdmittedCandidate(VerificationPlan fullPlan, IReadOnlySet<string> admittedModules)
    {
        if (fullPlan.Version != CurrentVersion ||
            fullPlan.Changes is not { MapVersion: 2, CandidateLevel: "L1" or "L2", UnmatchedFiles.Count: 0, Git.Trusted: true } changes ||
            changes.Modules.Length == 0 ||
            changes.FileDecisions.Any(d => d.Action == "full") ||
            changes.MandatoryReasons.Any(r => !r.StartsWith("Not admitted:", StringComparison.Ordinal)) ||
            !changes.Modules.All(admittedModules.Contains))
        {
            return fullPlan;
        }
        return ShadowCandidate.FromFullPlan(fullPlan).Plan;
    }

    // Apply recovery restrictions monotonically before execution. Never downgrades an existing higher level.
    internal VerificationPlan ApplyRecovery(Pal.Build.Commands.RecoveryDecision decision)
    {
        if (!decision.RequireL3 || Level == "L3") return this;
        var reasons = new List<string>(EscalationReasons);
        if (decision.GlobalL3) reasons.Add("recovery:global-l3");
        if (decision.Merge != Pal.Build.Commands.MergeRestriction.NoHold) reasons.Add($"recovery:hold:{decision.Merge}");
        if (decision.FusedModules.Length > 0) reasons.Add($"recovery:fused:{string.Join(',', decision.FusedModules)}");
        if (decision.MissingAdmission.Length > 0) reasons.Add($"recovery:unadmitted:{string.Join(',', decision.MissingAdmission)}");
        if (reasons.Count == EscalationReasons.Length) reasons.Add("recovery:require-l3");
        return this with
        {
            Level = "L3",
            Options = Options with { Filter = null, FilterSha256 = null },
            Required = [.. Full],
            AllowedSkips = new Dictionary<string, string>(),
            EscalationReasons = reasons.Distinct(StringComparer.Ordinal).ToArray(),
        };
    }
}

internal sealed class VerificationRun(string? testedCommit, VerificationPlan plan)
{
    public static bool IsVerification(string command) => command is
        "test affected" or "test full" or "test all" or "test check-arch" or "ci preflight" or "ci dotnet" or "ci prepare" or "ci game";

    // Output isolation is broader than plan ownership. Direct runs, previews and the gate never acquire a plan here.
    internal static bool ProtectsEvidence(string command) => IsVerification(command) || command is
        "test unit" or "test integration" or "test game" or "ci recovery" or "ci gate" or "ci shadow" or "ci verify" or "report";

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
        return File.Exists(dir) || Path.Exists(Path.Combine(dir, "run-summary.json")) || Path.Exists(Path.Combine(dir, "raw")) ||
            Path.Exists(Path.Combine(dir, "trx")) || Path.Exists(Path.Combine(dir, "game-manifest.json")) ||
            Path.Exists(Path.Combine(dir, "summary.md")) || Path.Exists(Path.Combine(dir, "ci-shadow.json")) ||
            Path.Exists(Path.Combine(dir, "public")) ||
            Path.Exists(Path.Combine(dir, "ci-upload.sha256")) || Path.Exists(Path.Combine(dir, "ci-upload.sha256.pending"));
    }

    [JsonIgnore]
    public TrxTimingReport Timings { get; } = new();
    public Guid RunId { get; } = Guid.NewGuid();
    public string? TestedCommit { get; } = testedCommit;
    public VerificationPlan Plan { get; } = plan;
    [JsonIgnore]
    internal VerificationPlan? ActivePrPlan { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ShadowPlanStamp? ShadowPlan { get; internal set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CiDeclaredRows[]? DeclaredRows { get; internal set; }
    public List<VerificationStep> Executed { get; } = [];
    public IEnumerable<string> Unverified => Plan.Required.Except(Executed.Where(step => step.Status == "passed").Select(step => step.Id));

    public static async Task<VerificationRun> PlanAsync(string root, string? baseRef, bool forceAll, VerificationOptions options, CancellationToken token)
    {
        if (options.IncludeRealAssets && (IsCi("GITHUB_ACTIONS") || IsCi("CI")))
            throw new InvalidOperationException("Verification planning: --include-real-assets is local-only.");

        static bool IsCi(string key) => PalEnvironment.Get(key)?.ToLowerInvariant() is "true" or "1";
        var stage = "Git HEAD";
        try
        {
            var commit = await ReadHeadAsync(root, token).ConfigureAwait(false);
            stage = "Git comparison";
            var selection = await AffectedSelector.AnalyzeAsync(root, baseRef, forceAll, token).ConfigureAwait(false);
            if (selection.Git is not { } git || git.TestedCommit != commit || !VerificationPlan.IsGitObjectId(commit) ||
                await ReadHeadAsync(root, token).ConfigureAwait(false) != commit)
                throw new AffectedAnalysisException("affected.git", "Missing or changed tested commit during planning.");
            stage = "verification plan";
            return new(commit, VerificationPlan.FromSelection(git.MergeBase, selection, options));
        }
        catch (Exception ex) when (ex is not (AffectedAnalysisException or OperationCanceledException))
        {
            // AffectedAnalysisException carries a safe code and message. Other Git and parser errors can contain paths.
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
