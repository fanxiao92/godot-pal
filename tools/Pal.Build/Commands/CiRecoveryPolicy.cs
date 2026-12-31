using Pal.Build.Testing;

namespace Pal.Build.Commands;

internal enum MainFailure { Failed, Hung, Crashed, TimedOut, Aborted }
internal enum IncidentCause { Unclassified, SelectionMiss, CoverageGap, Environment, Stability, SharedMechanism }
internal enum MergeRestriction { Unknown, NoHold, RecoveryOnly, AuthorizedRecovery, Blocked }
internal enum FullProofSource { Gate, Independent }

internal sealed record CiRun(string Commit, long RunId, int Attempt)
{
    internal bool Valid => CiRecoveryPolicy.IsCommit(Commit) && RunId > 0 && Attempt > 0;
}

internal sealed record IncidentId(int Issue, CiRun FailedRun);
internal enum IncidentOrigin { Main, Shadow }
internal sealed record CiIncident(IncidentId Id, MainFailure? Failure, IncidentCause Cause, string[] Modules,
    IncidentOrigin Origin = IncidentOrigin.Main);
internal sealed record RecoveryChange(int PullRequest, string Head, string TestedCommit);
internal sealed record RecoveryAuthorization(IncidentId Incident, long ReviewId, RecoveryChange Change);
internal sealed record CauseResolution(RecoveryAuthorization Authorization, long ReviewId, string MainFix);
internal sealed record SelectionRepair(CauseResolution? Resolution, string BusinessFix, string RuleFix, string Regression,
    IncidentId? ShadowMiss = null);

// Trusted caller only. These are adjudicated receipts, not DTOs for PR files, CLI flags or local summaries.
// Covered entries assert inclusion/ordering checked by the issuer, not merely the presence of commit strings.
internal sealed record VerifiedMainL3(CiRun Run, FullProofSource Source, IReadOnlyList<CauseResolution> Covered);
internal sealed record IndependentCandidateL3(RecoveryChange Change, CiRun Run);
internal sealed record ShadowReadmission(string Module, CiRun Run, long ReviewId, IReadOnlyList<SelectionRepair> Covered,
    string? MaintainerMergeCommit = null);
internal sealed record RecordedClosure(long ReviewId, string MainAtReview, VerifiedMainL3 Green);
internal sealed record RecoveryCase(CiIncident Incident, RecoveryAuthorization? Authorization = null,
    CauseResolution? Resolution = null, SelectionRepair? Repair = null, RecordedClosure? Closure = null);
internal sealed record VerifiedNoImpact(RecoveryChange Change, string MainHead, string ComparisonBase, VerificationRun Run);
internal sealed record TrustedRecoveryState(string MainHead, IReadOnlyList<RecoveryCase> History,
    VerifiedMainL3? LatestMain, IReadOnlyList<ShadowReadmission> Admissions, IndependentCandidateL3? CandidateFull,
    VerifiedNoImpact? NoImpact = null);

internal sealed record RecoveryDecision(MergeRestriction Merge, IncidentId[] OpenIncidents, bool GlobalL3,
    string[] FusedModules, string[] MissingAdmission, bool RequireL3);

internal static class CiRecoveryPolicy
{
    internal static bool IsModule(string id) => id is "Menu" or "Inventory" or "Shop" or "Dialogue" or "Exploration" or
        "Battle" or "Mobile" or "Audio" or "SaveLoad" or "Extract" or "BattleSolver" or "GAS" or "GameplayInventory" or "GameplayInteraction" or "Narrative" or "TableData" or "Rpg";

    internal static bool IsCommit(string sha) => sha is { Length: 40 } && sha.All(char.IsAsciiHexDigitLower) && sha.Any(c => c != '0');

    // A projection may add restrictions. Only the independently loaded history can supply positive evidence.
    internal static RecoveryDecision Evaluate(IReadOnlyList<string> affected, IReadOnlyList<CiIncident> observed,
        TrustedRecoveryState? trusted = null, RecoveryChange? candidate = null)
    {
        var history = (trusted?.History ?? []).Concat(observed.Select(i => new RecoveryCase(i))).ToArray();
        if (affected.Any(m => !IsModule(m)) || history.Any(c => !ValidIncident(c.Incident)) ||
            history.DistinctBy(c => c.Incident.Id).Count() != history.Length ||
            trusted != null && (trusted.History == null || trusted.Admissions == null || !IsCommit(trusted.MainHead)))
            throw new InvalidOperationException("Invalid CI recovery identity, incident scope or duplicate incident; block release.");

        if (trusted?.LatestMain is { } latest)
        {
            if (latest.Run.RunId == trusted.CandidateFull?.Run.RunId)
                trusted = trusted with { LatestMain = null, CandidateFull = null };
            else if (history.Any(c => c.Incident.Id.FailedRun.RunId == latest.Run.RunId))
                trusted = trusted with { LatestMain = null };
        }

        var open = new List<IncidentId>();
        var fused = new SortedSet<string>(StringComparer.Ordinal);
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        // Decide trust before evaluating any live main closure, regardless of incident order.
        var global = history.Any(item => item.Incident.Cause == IncidentCause.SharedMechanism &&
            !Repaired(item, Resolved(item, trusted, requireIndependent: true)));
        var authorized = ValidChange(candidate);
        foreach (var item in history)
        {
            var incident = item.Incident;
            var shared = incident.Cause == IncidentCause.SharedMechanism;
            var shadow = incident.Origin == IncidentOrigin.Shadow;
            var resolved = Resolved(item, trusted, requireIndependent: global);
            if (!shadow && !resolved)
            {
                open.Add(incident.Id);
                authorized &= Approved(item) && item.Authorization!.Change == candidate;
            }

            if (incident.Cause is not (IncidentCause.SelectionMiss or IncidentCause.SharedMechanism)) continue;
            var repaired = Repaired(item, resolved);
            if (shared && !repaired) continue;
            // After a shared repair, each module still needs a new shadow decision covering that repair.
            foreach (var module in shared ? affected : incident.Modules)
            {
                if (!repaired || !Readmitted(module, item, trusted!.Admissions)) fused.Add(module);
            }
        }

        foreach (var module in affected)
        {
            if (trusted == null || Admission(module, trusted.Admissions) == null) missing.Add(module);
        }
        var merge = open.Count == 0
            ? (trusted == null ? MergeRestriction.Unknown : MergeRestriction.NoHold)
            : (authorized ? MergeRestriction.AuthorizedRecovery : MergeRestriction.RecoveryOnly);
        if (global && (!ValidChange(candidate) || trusted?.CandidateFull is not { } full || full.Change != candidate ||
            !full.Run.Valid || full.Run.Commit != candidate!.TestedCommit ||
            history.Any(c => c.Incident.Id.FailedRun.RunId == full.Run.RunId || c.Closure?.Green?.Run.RunId == full.Run.RunId)))
            merge = MergeRestriction.Blocked;

        var unknownScope = affected.Count == 0 && (merge != MergeRestriction.NoHold || !ProvenNoImpact(trusted, candidate));
        return new(merge, [.. open], global, [.. fused], [.. missing],
            global || merge == MergeRestriction.AuthorizedRecovery || unknownScope || fused.Overlaps(affected) || missing.Count != 0);
    }

    private static bool ProvenNoImpact(TrustedRecoveryState? trusted, RecoveryChange? candidate)
    {
        // Only the trusted comparison issuer can attach this run; an empty module list is not a proof.
        if (trusted?.NoImpact is not { } proof || !ValidChange(candidate) || proof.Change != candidate ||
            proof.MainHead != trusted.MainHead || proof.Run.TestedCommit != candidate!.TestedCommit) return false;
        var plan = proof.Run.Plan;
        return plan is { Version: 2, Scope: "verification", Level: "L0", EscalationReasons.Length: 0 } &&
            IsCommit(proof.ComparisonBase) && plan.BaseCommit == proof.ComparisonBase &&
            plan.Changes is { MapVersion: 2, Mode: "no-op", Targets.Count: 0, UnmatchedFiles.Count: 0,
                CandidateLevel: "L0", MandatoryReasons.Length: 0, Git: { Source: "pull_request", Trusted: true } git } changes &&
            git.MergeBase == proof.ComparisonBase && git.BaseTip == trusted.MainHead &&
            git.PullRequestHead == candidate.Head && git.TestedCommit == candidate.TestedCommit &&
            changes.ChangedFiles.SequenceEqual(changes.FileDecisions.Select(d => d.File)) &&
            changes.FileDecisions.All(d => d.Action == "none" && d.Targets.Count == 0) &&
            plan.Required.SequenceEqual(VerificationPlan.ForScope("ci preflight", null).Required);
    }

    private static bool Approved(RecoveryCase item) => item.Incident.Origin == IncidentOrigin.Main &&
        item.Authorization is { ReviewId: > 0 } approval && approval.Incident == item.Incident.Id &&
        ValidChange(approval.Change) && approval.Change.TestedCommit != item.Incident.Id.FailedRun.Commit;

    private static bool Repaired(RecoveryCase item, bool resolved) => item.Repair is { } repair &&
        (item.Incident.Origin == IncidentOrigin.Shadow ? repair.ShadowMiss == item.Incident.Id && repair.Resolution == null
            : resolved && repair.ShadowMiss == null && repair.Resolution == item.Resolution) &&
        new[] { repair.BusinessFix, repair.RuleFix, repair.Regression }.All(sha => IsCommit(sha) && sha != item.Incident.Id.FailedRun.Commit);

    private static bool Resolved(RecoveryCase item, TrustedRecoveryState? trusted, bool requireIndependent)
    {
        if (trusted == null || !Approved(item) || item.Closure is { ReviewId: <= 0 } or { Green: null }) return false;
        // Archived reviews retain the trust boundary at review time, not today's candidate proof.
        if (item.Closure == null && requireIndependent && trusted.LatestMain?.Source != FullProofSource.Independent) return false;
        var main = item.Closure?.MainAtReview ?? trusted.MainHead;
        var green = item.Closure?.Green ?? trusted.LatestMain;
        var failed = item.Incident.Id.FailedRun;
        return item.Resolution is { ReviewId: > 0 } resolution && resolution.Authorization == item.Authorization &&
            IsCommit(resolution.MainFix) && resolution.MainFix != failed.Commit && green != null && green.Run.Valid &&
            green.Run.Commit == main && green.Run.RunId != failed.RunId && green.Run.Commit != failed.Commit &&
            green.Covered.Contains(resolution) && (green.Source == FullProofSource.Independent ||
                item.Incident.Cause != IncidentCause.SharedMechanism && green.Source == FullProofSource.Gate);
    }

    private static bool ValidIncident(CiIncident incident) => incident.Id.Issue > 0 && incident.Id.FailedRun.Valid &&
        (incident.Origin == IncidentOrigin.Shadow ? incident.Failure == null &&
                incident.Cause is IncidentCause.SelectionMiss or IncidentCause.SharedMechanism
            : incident.Origin == IncidentOrigin.Main && incident.Failure is { } failure && Enum.IsDefined(failure)) &&
        Enum.IsDefined(incident.Cause) &&
        (incident.Cause == IncidentCause.SelectionMiss ? incident.Modules.Length > 0 : incident.Modules.Length == 0) &&
        incident.Modules.All(IsModule) && incident.Modules.Distinct(StringComparer.Ordinal).Count() == incident.Modules.Length;

    private static bool ValidChange(RecoveryChange? change) => change is { PullRequest: > 0 } && IsCommit(change.Head) && IsCommit(change.TestedCommit);

    private static ShadowReadmission? Admission(string module, IReadOnlyList<ShadowReadmission> admissions)
    {
        var matches = admissions.Where(a => a.Module == module).Take(2).ToArray();
        return matches.Length == 1 &&
            (matches[0].ReviewId > 0 || (matches[0].MaintainerMergeCommit is { } commit && IsCommit(commit))) &&
            matches[0].Run.Valid ? matches[0] : null;
    }

    private static bool Readmitted(string module, RecoveryCase item, IReadOnlyList<ShadowReadmission> admissions) =>
        Admission(module, admissions) is { } admission && admission.Run.RunId != item.Incident.Id.FailedRun.RunId &&
        admission.Run.Commit != item.Incident.Id.FailedRun.Commit && admission.Covered.Contains(item.Repair!);
}
