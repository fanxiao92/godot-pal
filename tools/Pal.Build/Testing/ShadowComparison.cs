using System.Security.Cryptography;
using System.Text.Json;
using Pal.Build.Arch;

namespace Pal.Build.Testing;

internal sealed record ShadowIdentity(string BaseCommit, string PrHead, string TestedCommit, long RunId, int Attempt,
    int PlanVersion, string PlanSha256)
{
    internal static bool Digest(string? value, int length = 64) => value != null && value.Length == length &&
        value.All(char.IsAsciiHexDigit) && value.Any(c => c != '0');

    internal bool Matches(VerificationPlan plan, string fingerprint) => RunId > 0 && Attempt > 0 &&
        Digest(BaseCommit, 40) && Digest(PrHead, 40) && Digest(TestedCommit, 40) &&
        BaseCommit == plan.BaseCommit && PlanVersion == plan.Version && PlanSha256 == fingerprint &&
        plan.Changes?.Git is { Source: "pull_request", Trusted: true } git && git.MergeBase == BaseCommit &&
        git.PullRequestHead == PrHead && git.TestedCommit == TestedCommit;
}

// Preflight pins the candidate before any tests. This observation never participates in job identity equality.
internal sealed record ShadowPlanStamp(string? Level, string? CandidateSha256, string? FailedStage)
{
    internal static ShadowPlanStamp Capture(VerificationPlan full)
    {
        if (full.Changes?.Git is not { Trusted: true } || full.BaseCommit == null)
            return new(null, null, nameof(ShadowPlanningStage.ComparisonBase));
        var stage = ShadowPlanningStage.SetExpansion;
        try
        {
            var candidate = ShadowCandidate.FromFullPlan(full);
            if (candidate.Plan.Level is not ("L0" or "L1" or "L2" or "L3"))
                return new(null, null, nameof(ShadowPlanningStage.Plan));
            stage = ShadowPlanningStage.Fingerprint;
            return new(candidate.Plan.Level, candidate.Fingerprint(), null);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            // Only the optional in-memory projection is isolated. Mandatory mapping and checkout failures still stop CI.
            return new(null, null, stage.ToString());
        }
    }
}

internal enum ShadowGroup { Unknown, Ordinary, Documentation, HighRisk }
internal enum ShadowReason { Unknown, NoChange, Documentation, RuleHit, SharedImpact, HighRisk, Unmapped, UntrustedBase, NotAdmitted, ForcedFull, Suspension, ShadowFullCi }
internal enum ShadowBoundary { Unknown, LowRisk, Other }
internal sealed record ShadowModule(string Id, ShadowBoundary Boundary, string[] Sets);
internal sealed record ShadowSelection(string Check, string FullCheck, string Set);
internal sealed record ShadowCandidate(VerificationPlan Plan, ShadowGroup Group, ShadowReason[] Reasons,
    ShadowSelection[] Selections, ShadowModule[] Modules)
{
    // Calculate using the same immutable diff as full CI, before reading any results. This plan is never executed.
    internal static ShadowCandidate FromFullPlan(VerificationPlan full)
    {
        if (full is not { Level: "L3" or "L0", Changes: { MapVersion: 2 } changes })
            throw new InvalidDataException("Expected the complete CI impact analysis.");
        var level = changes.CandidateLevel;
        var reasons = new List<ShadowReason>();
        if (changes.Git is not { Trusted: true }) reasons.Add(ShadowReason.UntrustedBase);
        if (changes.UnmatchedFiles.Count != 0) reasons.Add(ShadowReason.Unmapped);
        var risk = changes.FileDecisions.Any(d => d.Action == "full" && d.Rules.Count != 0);
        if (risk) reasons.Add(ShadowReason.HighRisk);
        if (level == "L0") reasons.Add(changes.ChangedFiles.Count == 0 ? ShadowReason.NoChange : ShadowReason.Documentation);
        if (level is "L1" or "L2") reasons.Add(changes.Modules.Length > 1 ? ShadowReason.SharedImpact : ShadowReason.RuleHit);
        var group = risk ? ShadowGroup.HighRisk : level == "L0" ? ShadowGroup.Documentation :
            changes.Modules.Length > 0 || level is "L1" or "L2" ? ShadowGroup.Ordinary : ShadowGroup.Unknown;
        var (plan, selections) = Expand(changes.FileDecisions);
        var modules = changes.Modules.Select(module =>
        {
            // A multi-owner rule is an indivisible union. Include common inputs in each module's own estimate.
            var own = level == "L3" || changes.Modules.Length == 1 ? selections :
                Expand(changes.FileDecisions.Where(d => d.Modules.Length == 0 || d.Modules.Contains(module))).Selections;
            return new ShadowModule(module, ShadowBoundary.Unknown, own.Select(s => s.Set).ToArray());
        }).ToArray();
        return new(plan, group, reasons.ToArray(), selections, modules);

        (VerificationPlan Plan, ShadowSelection[] Selections) Expand(IEnumerable<AffectedFileDecision> input)
        {
            if (level == "L3")
                return (full, full.Required.Where(VerificationPlan.RequiresTrx).Select(id => new ShadowSelection(id, id, id)).ToArray());
            var decisions = input.ToArray();
            var targets = decisions.SelectMany(d => d.Targets).ToHashSet(StringComparer.Ordinal);
            var game = new SortedSet<string>(StringComparer.Ordinal);
            if (level == "L2")
            {
                // AffectedRules adds both defaults for engine-impacting L2 changes. Reapply both for each module too.
                targets.Add("game:Smoke");
                var expansion = GameRegressionSets.Expand(decisions.SelectMany(d => d.Sets).Append("Smoke"));
                targets.UnionWith(expansion.RelatedChecks);
                game.UnionWith(expansion.Sets.Where(s => s.GameClasses.Length > 0).Select(s => s.Id));
                // Explicit adapter categories and class unions can share a name (notably Smoke).
                game.UnionWith(targets.Where(t => t.StartsWith("game:", StringComparison.Ordinal)).Select(t => "Category_" + t[5..]));
                targets.RemoveWhere(t => t.StartsWith("game:", StringComparison.Ordinal));
                targets.UnionWith(game.Select(id => "game:" + id));
            }
            else if (level == "L1")
            {
                // Pure .NET L1 changes never require Godot or game:Smoke.
                var pureSets = decisions.SelectMany(d => d.Sets).Distinct(StringComparer.Ordinal).ToArray();
                if (pureSets.Length > 0)
                {
                    var expansion = GameRegressionSets.Expand(pureSets);
                    targets.UnionWith(expansion.RelatedChecks);
                }
            }
            var candidate = changes with
            {
                Mode = level == "L0" ? "no-op" : "targeted", Targets = targets.Order(StringComparer.Ordinal).ToArray(),
                Reason = level == "L0" ? "DocumentationOrEmpty" : "OutsideCandidate", MandatoryReasons = [],
            };
            var snapshot = VerificationPlan.FromSelection(full.BaseCommit, candidate, full.Options) with { Level = level };
            var selections = new List<ShadowSelection>();
            foreach (var check in snapshot.Required.Where(VerificationPlan.RequiresTrx))
            {
                if (check.StartsWith("game:", StringComparison.Ordinal))
                    selections.AddRange(game.Select(id => new ShadowSelection(check, "game:*", id)));
                else selections.Add(new(check, check, check));
            }
            return (snapshot, selections.ToArray());
        }
    }

    // Bind the expansion too: a different business union can share the same physical Game check.
    public string Fingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, JsonSerializerOptions.Web)));
}

internal enum ShadowCoverage { Unknown, Complete, Incomplete, Ambiguous }
internal enum ShadowOutcome { Unknown, Passed, Failed, Skipped, Aborted, UnreliableFailure }
internal enum ShadowRunState { Unknown, Passed, TestFailures, Incomplete, Cancelled, Contradictory, Aborted, TimedOut, MissingArtifact }
internal enum ShadowRange { Unknown, FullCi, L3, Partial }
internal sealed record ShadowKey(string Id, bool Parameterized);
internal sealed record ShadowSet(string Id, ShadowCoverage Coverage, ShadowKey[] Expected, string? Check = null)
{
    // Only a successfully read physical assembly can count unsupported methods. This is not a row count.
    internal int? UnresolvedDeclarations { get; init; }
}
internal sealed record ShadowRow(string Key, string[] Sets, ShadowOutcome Outcome, double? DurationSec);
internal sealed record ShadowRun(ShadowIdentity Identity, ShadowRange Range, ShadowRunState State, ShadowReason[] Reasons,
    string[] Required, string[] Executed, IReadOnlyDictionary<string, ShadowReason> Exemptions, string[] Unverified,
    ShadowSet[] Inventory, ShadowRow[] Rows, ShadowTiming Timing)
{
    internal IReadOnlyList<string> Diagnostics { get; init; } = [];
    internal string? BaseTip { get; init; }
    internal string? FullPlanSha256 { get; init; }
    internal string[] Escalations { get; init; } = [];
    internal string[] UnadmittedModules { get; init; } = [];
    internal IReadOnlyDictionary<string, CiReplayedJob>? ReplayedJobs { get; init; }
}

internal sealed class ShadowComparison
{
    private readonly Dictionary<string, HashSet<string>> _members = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _owners = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reliable = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ambiguous = new(StringComparer.Ordinal);
    private readonly HashSet<string> _roots;
    internal HashSet<string> ExpectedChecks { get; }
    internal HashSet<string> UnverifiedRoots { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Gaps { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, ShadowRow> Cases { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Parameterized { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Selected { get; }
    internal List<ShadowRow> Hit { get; } = [];
    internal List<ShadowRow> Miss { get; } = [];
    internal List<ShadowRow> Unknown { get; } = [];
    internal string Fingerprint { get; }
    internal bool Bound { get; }
    internal bool Complete => Gaps.Count == 0;

    public static ShadowReport Compare(ShadowIdentity planned, ShadowCandidate candidate, ShadowRun full,
        IReadOnlyList<ShadowEvidence> evidence, ShadowSourceLookup? sources = null)
    {
        var comparison = new ShadowComparison(planned, candidate, full);
        return ShadowReport.Create(planned, candidate, full, comparison, evidence, sources);
    }

    private ShadowComparison(ShadowIdentity planned, ShadowCandidate candidate, ShadowRun full)
    {
        var plan = candidate.Plan;
        Fingerprint = candidate.Fingerprint();
        Bound = planned == full.Identity && planned.Matches(plan, Fingerprint);
        if (!Bound) Gaps.Add("identity-or-plan-mismatch");
        ExpectedChecks = FullChecks(plan, full.Range);
        _roots = ExpectedChecks.Where(VerificationPlan.RequiresTrx).ToHashSet(StringComparer.Ordinal);
        if (full.Range is not (ShadowRange.FullCi or ShadowRange.L3) || _roots.Count == 0 ||
            full.State is not (ShadowRunState.Passed or ShadowRunState.TestFailures)) Gaps.Add("full-run-unverified");
        if (!Unique(full.Required) || !Unique(full.Executed) || !ExpectedChecks.SetEquals(full.Required) ||
            !ExpectedChecks.SetEquals(full.Executed) || full.Unverified.Length != 0 || full.Exemptions.Count != 0)
            Gaps.Add("full-checks-incomplete-or-exempt");

        foreach (var set in full.Inventory) Index(set);
        foreach (var set in full.Inventory)
        {
            var check = InventoryCheck(set);
            var root = check == null ? null : Root(check);
            if (root != null && _roots.Contains(root) && _members.TryGetValue(root, out var members) &&
                _members[set.Id].IsSubsetOf(members) && (!VerificationPlan.RequiresTrx(set.Id) || check == set.Id)) continue;
            _reliable.Remove(set.Id);
            _ambiguous.UnionWith(_members[set.Id]);
            Gaps.Add("inventory-wrong-check");
        }
        if (_roots.Except(_reliable).Any()) Gaps.Add("full-inventory-missing");
        foreach (var (key, owners) in _owners)
        {
            if (owners.Count(_roots.Contains) == 1) continue;
            Gaps.Add("missing-or-ambiguous-full-check");
            _ambiguous.Add(key);
        }

        var sets = candidate.Selections.Select(s => s.Set).ToHashSet(StringComparer.Ordinal);
        var checks = plan.Required.Where(VerificationPlan.RequiresTrx).ToHashSet(StringComparer.Ordinal);
        if (plan.AllowedSkips.Keys.Where(VerificationPlan.RequiresTrx).Except(_roots).Any())
            Gaps.Add("full-range-missing-planned-suite");
        var validPlan = plan is { Scope: "verification", Level: "L0" or "L1" or "L2" or "L3", Changes: not null } &&
            !plan.Options.Filtered && !plan.Options.IncludeRealAssets && Unique(plan.Required) &&
            !VerificationPlan.ForScope("ci preflight", null).Required.Except(plan.Required).Any() &&
            !plan.Required.Intersect(plan.AllowedSkips.Keys).Any() && (plan.Level == "L0") == (checks.Count == 0);
        if (!validPlan || !checks.SetEquals(candidate.Selections.Select(s => s.Check)) ||
            !Unique(candidate.Selections.Select(s => s.Set))) Gaps.Add("candidate-scope-unverified");
        foreach (var root in _roots)
        {
            if (!RootKnown(root, checks, candidate, full)) UnverifiedRoots.Add(root);
        }
        if (plan.Required.Except(checks).Except(full.Executed).Any()) Gaps.Add("candidate-check-not-run");
        // A fingerprint binds the submitted snapshot, not the consistency of its three module lists.
        var modules = candidate.Modules.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        if (modules.Count != candidate.Modules.Length || !Unique(plan.Modules) || !modules.SetEquals(plan.Modules) ||
            plan.Changes is not { } impact || !Unique(impact.Modules) || !modules.SetEquals(impact.Modules) ||
            candidate.Modules.Any(m => !Unique(m.Sets) || m.Sets.Length == 0 || m.Sets.Except(sets).Any()) ||
            modules.Count != 0 && !sets.SetEquals(candidate.Modules.SelectMany(m => m.Sets))) Gaps.Add("module-scope-invalid");
        if (candidate.Reasons.Length == 0 || full.Reasons.Length == 0 ||
            candidate.Reasons.Concat(full.Reasons).Any(r => r == ShadowReason.Unknown || !Enum.IsDefined(r))) Gaps.Add("reason-missing");
        Selected = Keys(sets);
        if (plan.Level == "L3" && !Selected.SetEquals(_owners.Keys)) Gaps.Add("full-candidate-incomplete");

        // Validate duplicates before interpreting any failure. A bad sibling check need not erase a known counterexample.
        foreach (var row in full.Rows)
        {
            if (!ValidRow(row) || !Cases.TryAdd(row.Key, row) || !_owners.TryGetValue(row.Key, out var owners) ||
                !owners.SetEquals(row.Sets) || !owners.Overlaps(_roots))
            {
                _ambiguous.Add(row.Key);
                UnverifiedRoots.UnionWith(row.Sets.Where(_roots.Contains));
                Gaps.Add("unstable-duplicate-or-wrong-membership");
            }
            if (row.Outcome is not (ShadowOutcome.Passed or ShadowOutcome.Failed)) Gaps.Add("case-unverified");
        }
        foreach (var key in _ambiguous) Cases.Remove(key);
        foreach (var missing in _owners.Keys.Except(Cases.Keys))
        {
            Gaps.Add("expected-case-missing");
            UnverifiedRoots.UnionWith(_owners[missing].Where(_roots.Contains));
        }
        if (UnverifiedRoots.Count != 0) Gaps.Add("root-evidence-incomplete");
        var observedRoots = _roots.Except(UnverifiedRoots).ToHashSet(StringComparer.Ordinal);
        var observedSelection = Keys(candidate.Selections.Where(s => observedRoots.Contains(s.FullCheck)).Select(s => s.Set));
        // A contradictory conclusion invalidates failure attribution, unlike a missing sibling artifact.
        var conflictsWithFailure = full.State is ShadowRunState.Passed or ShadowRunState.Contradictory;
        foreach (var row in full.Rows.Where(r => r.Outcome is ShadowOutcome.Failed or ShadowOutcome.UnreliableFailure))
        {
            if (conflictsWithFailure || !Bound || !validPlan || row.Outcome != ShadowOutcome.Failed || !Cases.ContainsKey(row.Key) ||
                !row.Sets.Any(observedRoots.Contains)) Unknown.Add(row);
            else if (observedSelection.Contains(row.Key)) Hit.Add(row);
            else Miss.Add(row);
        }
        if (Unknown.Count != 0 || (full.State == ShadowRunState.TestFailures && Hit.Count + Miss.Count == 0))
            Gaps.Add("failure-evidence-inconsistent");
    }

    private static HashSet<string> FullChecks(VerificationPlan plan, ShadowRange range)
    {
        if (range == ShadowRange.L3 && plan.Changes is { } changes)
            return VerificationPlan.FromSelection(plan.BaseCommit, changes with { Mode = "full" }, plan.Options)
                .Required.ToHashSet(StringComparer.Ordinal);

        return CiJobBinding.Jobs.SelectMany(job => VerificationPlan.ForScope($"ci {job}", null).Required).ToHashSet(StringComparer.Ordinal);
    }

    private static string Root(string check) => check.StartsWith("game:", StringComparison.Ordinal) ? "game:*" : check;

    // Resolve even unselected sets from the independent manifest, never from candidate selections.
    private static string? InventoryCheck(ShadowSet set)
    {
        if (set.Check == null && (set.Id == "*" || set.Id.Contains('|'))) return null;
        var check = set.Check ?? (VerificationPlan.RequiresTrx(set.Id) ? set.Id : "game:" + set.Id);
        if (check.StartsWith("game:", StringComparison.Ordinal) && check != "game:*" &&
            check[5..].Split('|').Any(name => string.IsNullOrWhiteSpace(name) || name.Contains(':') || name.Contains('*')))
            return null;
        return check;
    }

    // A missing unit inventory cannot make a known Game failure disappear, or vice versa.
    private bool RootKnown(string root, HashSet<string> checks, ShadowCandidate candidate, ShadowRun full)
    {
        if (!_reliable.Contains(root) || full.Required.Count(id => id == root) != 1 ||
            full.Executed.Count(id => id == root) != 1 || full.Exemptions.ContainsKey(root)) return false;
        var expected = checks.Where(check => Root(check) == root).ToHashSet(StringComparer.Ordinal);
        var selections = candidate.Selections.Where(s => Root(s.Check) == root || s.FullCheck == root).ToArray();
        if (!expected.SetEquals(selections.Select(s => s.Check)) ||
            (candidate.Plan.Level == "L3" && !expected.Contains(root))) return false;
        var declared = full.Inventory.Where(set => !_roots.Contains(set.Id) && InventoryCheck(set) is { } check && expected.Contains(check));
        if (declared.Select(set => set.Id).Except(selections.Select(s => s.Set)).Any()) return false;
        foreach (var selection in selections)
        {
            if (selection.FullCheck != root || !_reliable.Contains(selection.Set) ||
                candidate.Selections.Count(s => s.Set == selection.Set) != 1 ||
                !_members[selection.Set].IsSubsetOf(_members[root])) return false;
            var inventory = full.Inventory.Single(set => set.Id == selection.Set);
            if (InventoryCheck(inventory) != selection.Check) return false;
        }
        return !expected.Contains(root) || _members[root].SetEquals(Keys(selections.Where(s => s.Check == root).Select(s => s.Set)));
    }

    private void Index(ShadowSet set)
    {
        var keys = set.Expected.Select(k => k.Id).ToHashSet(StringComparer.Ordinal);
        if (!_members.TryAdd(set.Id, keys) || string.IsNullOrWhiteSpace(set.Id) || set.Coverage != ShadowCoverage.Complete ||
            keys.Count == 0 || keys.Count != set.Expected.Length || keys.Any(string.IsNullOrWhiteSpace))
        {
            _reliable.Remove(set.Id);
            Gaps.Add("inventory-ambiguous-empty-or-incomplete");
        }
        else _reliable.Add(set.Id);
        foreach (var key in set.Expected)
        {
            if (!_owners.TryGetValue(key.Id, out var owners)) _owners.Add(key.Id, owners = new(StringComparer.Ordinal));
            if (owners.Count != 0 && Parameterized.Contains(key.Id) != key.Parameterized)
            {
                _ambiguous.Add(key.Id);
                Gaps.Add("parameter-identity-conflict");
            }
            owners.Add(set.Id);
            if (key.Parameterized) Parameterized.Add(key.Id);
        }
    }

    internal static bool Unique(IEnumerable<string> keys)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return keys.All(k => !string.IsNullOrWhiteSpace(k) && seen.Add(k));
    }

    internal static bool ValidRow(ShadowRow row) => !string.IsNullOrWhiteSpace(row.Key) && row.Sets.Length > 0 && Unique(row.Sets);
    internal bool HasInventory(string[] sets) => Bound && sets.Length != 0 && Unique(sets) &&
        sets.All(set => _reliable.Contains(set) && !_members[set].Overlaps(_ambiguous));
    internal HashSet<string> Keys(IEnumerable<string> sets) => sets.Where(_members.ContainsKey).SelectMany(s => _members[s]).ToHashSet(StringComparer.Ordinal);
    internal IEnumerable<string> Owners(string key) => _owners[key];
}
