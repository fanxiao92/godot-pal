namespace Pal.Build.Testing;

// Source digests locate the checked evidence, never a caller-supplied admission verdict.
internal sealed record ShadowEvidence(ShadowIdentity Identity, string Module,
    string RulesSource, string[] RuleTestKeys, string HistorySource, string[] RegressionKeys,
    string FilterSource, ShadowRow[] Filtered, string ReviewSource, int[] OpenMissIssues);

internal sealed record ShadowTiming(string Source, double? WallSec, double? RunnerMinutes, double? ExtraWorkSec,
    IReadOnlyDictionary<string, double?> ModuleExtraWorkSec);

// Only the trusted host can supply this lookup. It receives the binding, not the submitted claims.
internal delegate ShadowVerifiedSources? ShadowSourceLookup(ShadowIdentity identity, string module);
internal sealed record ShadowVerifiedSources(ShadowEvidence Evidence, ShadowTiming Timing);

internal sealed record ShadowCost(double? MeasuredFullCaseSec, double? ExtraWorkSec, double? MeasuredScopeCaseSec,
    double? EstimatedOmittedCaseSec, double? EstimatedNetWorkSec)
{
    internal static double? Measured(double? value) => value is >= 0 && double.IsFinite(value.Value) ? value : null;

    internal static ShadowCost Project(ShadowComparison comparison, HashSet<string> scope, double? extra)
    {
        var overhead = Measured(extra);
        if (!comparison.Complete || comparison.Cases.Count == 0 || comparison.Cases.Values.Any(r => Measured(r.DurationSec) == null))
            return new(null, overhead, null, null, null);

        var kept = 0d;
        var omitted = 0d;
        foreach (var row in comparison.Cases.Values)
        {
            if (scope.Contains(row.Key)) kept += row.DurationSec!.Value;
            else omitted += row.DurationSec!.Value;
        }
        if (!double.IsFinite(kept + omitted)) return new(null, overhead, null, null, null);
        return new(kept + omitted, overhead, kept, omitted, omitted - overhead);
    }
}

internal static class ShadowAdmission
{
    internal static object Evaluate(ShadowModule module, ShadowCandidate candidate, ShadowRun full,
        ShadowComparison comparison, IReadOnlyList<ShadowEvidence> evidence, ShadowSourceLookup? sources)
    {
        var matches = evidence.Where(e => e.Module == module.Id).ToArray();
        var proof = matches.Length == 1 && matches[0].Identity == full.Identity && comparison.Bound ? matches[0] : null;
        var verified = proof == null ? null : sources?.Invoke(full.Identity, module.Id);
        if (verified != null && (verified.Evidence.Identity != full.Identity || verified.Evidence.Module != module.Id)) verified = null;
        var registry = verified?.Evidence;
        var scope = comparison.Keys(module.Sets);
        // Count each matched row once even when it belongs to several of this module's logical sets.
        // Partial timings are diagnostic only, never inputs to the benefit or admission decision.
        var matched = comparison.Bound ? comparison.Cases.Values.Where(row => scope.Contains(row.Key)).ToArray() : null;
        var cost = ShadowCost.Project(comparison, scope, full.Timing.ModuleExtraWorkSec.GetValueOrDefault(module.Id));
        var gaps = new List<string>();
        if (candidate.Group != ShadowGroup.Ordinary || module.Boundary != ShadowBoundary.LowRisk ||
            candidate.Plan.Level is not ("L1" or "L2") || candidate.Plan.EscalationReasons.Length != 0 ||
            candidate.Plan.Changes?.UnmatchedFiles.Count != 0 || full.Reasons.Any(r => r != ShadowReason.ShadowFullCi) ||
            candidate.Reasons.Any(r => r is not (ShadowReason.RuleHit or ShadowReason.SharedImpact))) gaps.Add("outside-low-risk-scope");
        if (!comparison.Complete || full.State != ShadowRunState.Passed) gaps.Add("full-run-not-proven");
        if (proof == null) gaps.Add(matches.Length switch { 0 => "evidence-missing", 1 => "evidence-identity", _ => "evidence-duplicate" });

        if (verified == null) gaps.Add("independent-sources-unavailable");
        static bool SameSource(string claimed, string expected) => ShadowIdentity.Digest(claimed) && claimed == expected;
        bool Passed(string key) => comparison.Cases.TryGetValue(key, out var row) && row.Outcome == ShadowOutcome.Passed;
        var missingRules = proof?.RuleTestKeys.Where(k => !Passed(k)).ToArray() ?? [];
        var rulesBound = proof != null && registry != null && SameSource(proof.RulesSource, registry.RulesSource) &&
            proof.RuleTestKeys.SequenceEqual(registry.RuleTestKeys);
        var rulesProven = comparison.Complete && rulesBound && proof != null && full.Executed.Contains("check-map") &&
            proof.RuleTestKeys.Length != 0 && ShadowComparison.Unique(proof.RuleTestKeys) && missingRules.Length == 0;
        if (!rulesProven) gaps.Add("mapping-or-rules-unproven");

        var missedHistory = proof?.RegressionKeys.Where(k => !scope.Contains(k) || !comparison.Cases.ContainsKey(k)).ToArray() ?? [];
        var historyBound = proof != null && registry != null && SameSource(proof.HistorySource, registry.HistorySource) &&
            proof.RegressionKeys.SequenceEqual(registry.RegressionKeys);
        var historyProven = comparison.Complete && historyBound && proof != null && proof.RegressionKeys.Length != 0 &&
            ShadowComparison.Unique(proof.RegressionKeys) && missedHistory.Length == 0;
        if (!historyProven) gaps.Add("regression-not-proven");

        var filtered = proof?.Filtered ?? [];
        var missing = scope.Except(filtered.Select(r => r.Key)).ToArray();
        var unexpected = filtered.Where(row => !scope.Contains(row.Key) || !ShadowComparison.ValidRow(row) ||
            row.Outcome != ShadowOutcome.Passed || !comparison.Owners(row.Key).Intersect(module.Sets).ToHashSet().SetEquals(row.Sets))
            .Select(r => r.Key).ToArray();
        var parameters = scope.Count(comparison.Parameterized.Contains);
        var duplicateKeys = filtered.GroupBy(r => r.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        var filterBound = proof != null && registry != null && SameSource(proof.FilterSource, registry.FilterSource) &&
            filtered.Length == registry.Filtered.Length && filtered.Zip(registry.Filtered).All(pair =>
                pair.First.Key == pair.Second.Key && pair.First.Sets.SequenceEqual(pair.Second.Sets) &&
                pair.First.Outcome == pair.Second.Outcome && pair.First.DurationSec == pair.Second.DurationSec);
        var filterProven = comparison.Complete && filterBound && parameters > 0 &&
            duplicateKeys.Length == 0 && missing.Length == 0 && unexpected.Length == 0;
        if (!filterProven) gaps.Add("real-filter-or-parameters-unproven");

        // A union hit can still miss in one module's standalone projection.
        var counterexamples = comparison.Miss.Concat(comparison.Hit).Where(row => !scope.Contains(row.Key)).Select(row => row.Key).ToArray();
        var reviewBound = proof != null && registry != null && SameSource(proof.ReviewSource, registry.ReviewSource) &&
            proof.OpenMissIssues.SequenceEqual(registry.OpenMissIssues);
        var missesReviewed = reviewBound && proof != null && proof.OpenMissIssues.Length == 0 &&
            comparison.Complete && counterexamples.Length == 0 && missedHistory.Length == 0;
        if (!missesReviewed) gaps.Add("miss-review-open-or-missing");
        var timing = full.Timing;
        var timingBound = verified != null && SameSource(timing.Source, verified.Timing.Source) &&
            timing.WallSec == verified.Timing.WallSec && timing.RunnerMinutes == verified.Timing.RunnerMinutes &&
            timing.ExtraWorkSec == verified.Timing.ExtraWorkSec &&
            timing.ModuleExtraWorkSec.GetValueOrDefault(module.Id) == verified.Timing.ModuleExtraWorkSec.GetValueOrDefault(module.Id);
        var benefitProven = timingBound && ShadowCost.Measured(timing.WallSec) > 0 &&
            ShadowCost.Measured(timing.RunnerMinutes) > 0 && cost.EstimatedNetWorkSec > 0;
        if (!benefitProven) gaps.Add("benefit-unproven");

        return new
        {
            module = ShadowReport.Id(module.Id), boundary = module.Boundary.ToString(), sets = ShadowReport.Ids(module.Sets),
            review = gaps.Count == 0 ? "evidence-ready-for-review" : "retain-full", gaps,
            evidenceCount = matches.Length,
            rules = new { rulesProven, rulesBound, source = ShadowReport.Source(proof?.RulesSource),
                expected = ShadowReport.KeyIndex(proof?.RuleTestKeys ?? []), missing = ShadowReport.KeyIndex(missingRules) },
            history = new { historyProven, historyBound, source = ShadowReport.Source(proof?.HistorySource),
                regressions = ShadowReport.KeyIndex(proof?.RegressionKeys ?? []), missed = ShadowReport.KeyIndex(missedHistory) },
            filter = new { filterProven, filterBound, source = ShadowReport.Source(proof?.FilterSource),
                expected = comparison.HasInventory(module.Sets) ? scope.Count : (int?)null, declaredKeys = scope.Count, parameters,
                observed = proof?.Filtered.Length, rows = filtered.Select(ShadowReport.Row), missing = ShadowReport.KeyIndex(missing),
                unexpected = ShadowReport.KeyIndex(unexpected), duplicates = ShadowReport.KeyIndex(duplicateKeys) },
            misses = new { missesReviewed, reviewBound, source = ShadowReport.Source(proof?.ReviewSource), openMissIssues = proof?.OpenMissIssues,
                openCount = proof?.OpenMissIssues.Length, counterexamples = ShadowReport.KeyIndex(counterexamples) },
            benefit = new { benefitProven, timingBound, source = ShadowReport.Source(timing.Source),
                matchedRows = matched?.Length, matchedCaseSec = matched == null ? null : ShadowReport.ObservedSeconds(matched),
                standaloneProjection = cost },
        };
    }
}
