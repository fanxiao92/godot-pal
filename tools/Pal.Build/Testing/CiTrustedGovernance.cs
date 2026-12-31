using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pal.Build.Commands;
using Pal.Build.Core;

namespace Pal.Build.Testing;

internal sealed record MonotoneFullDecision(bool Required, string Reason, DateTimeOffset? EscalatedAt);

// Evaluates per-head monotone ci:full escalation solely from GitHub PR state + chronological timeline.
// Once ci:full is active on the current PR head (either inherited at push or added afterwards), removing it never downgrades.
internal static class CiMonotoneFullPolicy
{
    internal const string FullLabel = "ci:full";

    internal static MonotoneFullDecision Evaluate(
        GitHubPullRequest pr,
        IReadOnlyList<GitHubTimelineEvent> timeline,
        bool timelineComplete)
    {
        if (!timelineComplete)
            return new(true, "ci:full-timeline-incomplete", null);

        var currentHasFull = pr.Labels.Contains(FullLabel, StringComparer.Ordinal);
        DateTimeOffset? lastLabeledAt = null;
        var headIndex = -1;
        for (var i = 0; i < timeline.Count; i++)
        {
            var ev = timeline[i];
            if (ev.Event == "labeled" && ev.LabelName == FullLabel)
                lastLabeledAt = ev.CreatedAt;
            if ((ev.Event == "committed" && ev.CommitId == pr.HeadSha) ||
                (ev.Event == "head_ref_force_pushed" && (ev.AfterSha == pr.HeadSha || ev.CommitId == pr.HeadSha)))
                headIndex = i;
        }

        if (currentHasFull)
            return new(true, "ci:full-current", lastLabeledAt ?? pr.CreatedAt);

        if (headIndex < 0)
        {
            // Cannot locate when the current head became active; conservatively treat any historical ci:full as binding.
            return lastLabeledAt != null || timeline.Any(e => e.Event == "labeled" && e.LabelName == FullLabel)
                ? new(true, "ci:full-head-unlocated-conservative", lastLabeledAt)
                : new(false, "no-ci-full", null);
        }

        var hasLabel = false;
        var escalatedOnHead = false;
        DateTimeOffset? escalatedAt = null;
        for (var i = 0; i < timeline.Count; i++)
        {
            var ev = timeline[i];
            if (ev.Event == "labeled" && ev.LabelName == FullLabel)
            {
                hasLabel = true;
                if (i > headIndex)
                {
                    escalatedOnHead = true;
                    escalatedAt = ev.CreatedAt;
                }
            }
            else if (ev.Event == "unlabeled" && ev.LabelName == FullLabel)
            {
                hasLabel = false;
            }

            if (i == headIndex && hasLabel)
            {
                escalatedOnHead = true;
                escalatedAt = ev.CreatedAt ?? lastLabeledAt;
            }
        }

        return escalatedOnHead
            ? new(true, "ci:full-monotone-history", escalatedAt)
            : new(false, "no-ci-full", null);
    }
}

// Strict schema for governance files stored ONLY on the protected main branch (.github/ci-governance/).
// Every claim in these files is cross-checked against live GitHub API facts before entering TrustedRecoveryState or ShadowAdmission.
internal sealed class RecoveryLedgerDocument
{
    public int Version { get; init; }
    public RecoveryLedgerCase[] Cases { get; init; } = [];
    public RecoveryLedgerMainProof? LatestMain { get; init; }
    public RecoveryLedgerReadmission[] Admissions { get; init; } = [];
    public RecoveryLedgerCandidateProof[] CandidateIndependentRuns { get; init; } = [];
}

internal sealed class RecoveryLedgerCase
{
    public int Issue { get; init; }
    public string Origin { get; init; } = "Main";
    public RecoveryLedgerRun FailedRun { get; init; } = new();
    public string? Failure { get; init; }
    public string Cause { get; init; } = "";
    public string[] Modules { get; init; } = [];
    public RecoveryLedgerAuthorization? Authorization { get; init; }
    public RecoveryLedgerResolution? Resolution { get; init; }
    public RecoveryLedgerRepair? Repair { get; init; }
    public RecoveryLedgerClosure? Closure { get; init; }
}

internal sealed class RecoveryLedgerRun
{
    public string Commit { get; init; } = "";
    public long RunId { get; init; }
    public int Attempt { get; init; }
}

internal sealed class RecoveryLedgerChange
{
    public int PullRequest { get; init; }
    public string Head { get; init; } = "";
    public string TestedCommit { get; init; } = "";
}

internal sealed class RecoveryLedgerAuthorization
{
    public long ReviewId { get; init; }
    public RecoveryLedgerChange Change { get; init; } = new();
}

internal sealed class RecoveryLedgerResolution
{
    public long ReviewId { get; init; }
    public string MainFix { get; init; } = "";
}

internal sealed class RecoveryLedgerRepair
{
    public string BusinessFix { get; init; } = "";
    public string RuleFix { get; init; } = "";
    public string Regression { get; init; } = "";
}

internal sealed class RecoveryLedgerMainProof
{
    public RecoveryLedgerRun Run { get; init; } = new();
    public string Source { get; init; } = "Gate";
}

internal sealed class RecoveryLedgerClosure
{
    public long ReviewId { get; init; }
    public int ReviewPullRequest { get; init; }
    public string MainAtReview { get; init; } = "";
    public RecoveryLedgerMainProof Green { get; init; } = new();
}

internal sealed class RecoveryLedgerReadmission
{
    public string Module { get; init; } = "";
    public long ReviewId { get; init; }
    public int ReviewPullRequest { get; init; }
    public string? MergeCommit { get; init; }
    public RecoveryLedgerRun Run { get; init; } = new();
}

internal sealed class RecoveryLedgerCandidateProof
{
    public RecoveryLedgerChange Change { get; init; } = new();
    public RecoveryLedgerRun Run { get; init; } = new();
}

internal sealed class ShadowModuleLedgerDocument
{
    public int Version { get; init; }
    public string Module { get; init; } = "";
    public string Boundary { get; init; } = "Unknown";
    public string RulesSourcePath { get; init; } = "";
    public string RulesSourceSha256 { get; init; } = "";
    public string[] RuleTestKeys { get; init; } = [];
    public string HistorySourcePath { get; init; } = "";
    public string HistorySourceSha256 { get; init; } = "";
    public string[] RegressionKeys { get; init; } = [];
    public string FilterSourcePath { get; init; } = "";
    public string FilterSourceSha256 { get; init; } = "";
    public ShadowLedgerRow[] Filtered { get; init; } = [];
    public string ReviewSourcePath { get; init; } = "";
    public string ReviewSourceSha256 { get; init; } = "";
    public int[] OpenMissIssues { get; init; } = [];
    public double? ModuleExtraWorkSec { get; init; }
}

internal sealed class ShadowLedgerRow
{
    public string Key { get; init; } = "";
    public string[] Sets { get; init; } = [];
    public string Outcome { get; init; } = "Passed";
    public double? DurationSec { get; init; }
}

internal sealed record LoadedGovernance(
    string MainHead,
    TrustedRecoveryState? State,
    string? LedgerSha256,
    string[] Diagnostics);

// Loads and cross-verifies governance state strictly from protected main + live GitHub API.
// Never trusts PR files, local summaries, or unverified self-declarations.
internal sealed class CiTrustedGovernanceLoader(IGitHubTrustedApi api, string repository)
{
    internal const string RecoveryLedgerPath = ".github/ci-governance/recovery-ledger.json";
    internal const string ShadowLedgerDirectory = ".github/ci-governance/shadow";
    internal const string CiWorkflowPath = ".github/workflows/ci.yml";
    internal const string IndependentL3WorkflowPath = ".github/workflows/ci-independent-l3.yml";
    internal const string SelectionMissLabel = "ci:selection-miss";

    private static readonly JsonSerializerOptions StrictLedgerJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    private readonly Dictionary<string, bool> _maintainerCache = new(StringComparer.OrdinalIgnoreCase);

    internal async Task<LoadedGovernance> LoadRecoveryStateAsync(
        RecoveryChange? candidate,
        VerifiedNoImpact? verifiedNoImpact,
        string scratchRoot,
        CancellationToken token)
    {
        var diagnostics = new List<string>();
        var mainHead = await api.GetRefCommitAsync(repository, "heads/main", token).ConfigureAwait(false);
        var ledgerFile = await api.GetFileAtCommitAsync(repository, RecoveryLedgerPath, mainHead, token).ConfigureAwait(false);
        if (ledgerFile == null)
        {
            diagnostics.Add("no-recovery-ledger-on-main");
            return new(mainHead, null, null, [.. diagnostics]);
        }

        RecoveryLedgerDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<RecoveryLedgerDocument>(ledgerFile.Bytes, StrictLedgerJson);
        }
        catch (JsonException)
        {
            throw new CiGateFailure("Malformed recovery ledger on protected main.", CiGateError.InvalidEvidence);
        }

        if (doc == null || doc.Version != 1)
            throw new CiGateFailure("Unsupported recovery ledger version on protected main.", CiGateError.InvalidEvidence);

        var verifiedResolutions = new List<CauseResolution>();
        var verifiedRepairs = new List<SelectionRepair>();
        var rawCases = new List<(RecoveryLedgerCase Raw, CiIncident Incident, RecoveryAuthorization? Auth, CauseResolution? Res, SelectionRepair? Repair)>();

        foreach (var item in doc.Cases)
        {
            var incident = ParseIncident(item);
            // Cross-verify incident provenance; never silently drop an incident on API mismatch.
            if (!await VerifyIncidentProvenanceAsync(incident, token).ConfigureAwait(false))
                diagnostics.Add($"incident-unverified:{incident.Id.Issue}");

            RecoveryAuthorization? authorization = null;
            if (item.Authorization is { } rawAuth && incident.Origin == IncidentOrigin.Main)
            {
                var change = new RecoveryChange(rawAuth.Change.PullRequest, rawAuth.Change.Head, rawAuth.Change.TestedCommit);
                if (await VerifyMaintainerApprovalAsync(change.PullRequest, rawAuth.ReviewId, change.Head, token).ConfigureAwait(false))
                    authorization = new RecoveryAuthorization(incident.Id, rawAuth.ReviewId, change);
                else
                    diagnostics.Add($"authorization-unverified:{incident.Id.Issue}");
            }

            CauseResolution? resolution = null;
            if (item.Resolution is { } rawRes && authorization != null && CiRecoveryPolicy.IsCommit(rawRes.MainFix))
            {
                if (await VerifyMaintainerApprovalAsync(authorization.Change.PullRequest, rawRes.ReviewId, null, token).ConfigureAwait(false))
                {
                    resolution = new CauseResolution(authorization, rawRes.ReviewId, rawRes.MainFix);
                    verifiedResolutions.Add(resolution);
                }
                else
                {
                    diagnostics.Add($"resolution-unverified:{incident.Id.Issue}");
                }
            }

            SelectionRepair? repair = null;
            if (item.Repair is { } rawRepair &&
                CiRecoveryPolicy.IsCommit(rawRepair.BusinessFix) &&
                CiRecoveryPolicy.IsCommit(rawRepair.RuleFix) &&
                CiRecoveryPolicy.IsCommit(rawRepair.Regression))
            {
                if (incident.Origin == IncidentOrigin.Shadow)
                {
                    repair = new SelectionRepair(null, rawRepair.BusinessFix, rawRepair.RuleFix, rawRepair.Regression, incident.Id);
                    verifiedRepairs.Add(repair);
                }
                else if (resolution != null)
                {
                    repair = new SelectionRepair(resolution, rawRepair.BusinessFix, rawRepair.RuleFix, rawRepair.Regression);
                    verifiedRepairs.Add(repair);
                }
            }

            rawCases.Add((item, incident, authorization, resolution, repair));
        }

        var cases = new List<RecoveryCase>();
        foreach (var (raw, incident, auth, res, repair) in rawCases)
        {
            RecordedClosure? closure = null;
            if (raw.Closure is { } rawClosure && res != null && CiRecoveryPolicy.IsCommit(rawClosure.MainAtReview))
            {
                var reviewOk = await VerifyMaintainerApprovalAsync(rawClosure.ReviewPullRequest, rawClosure.ReviewId, null, token).ConfigureAwait(false);
                var green = reviewOk
                    ? await VerifyMainProofAsync(rawClosure.Green, rawClosure.MainAtReview, [res], scratchRoot, token).ConfigureAwait(false)
                    : null;
                if (reviewOk && green != null)
                    closure = new RecordedClosure(rawClosure.ReviewId, rawClosure.MainAtReview, green);
                else
                    diagnostics.Add($"closure-unverified:{incident.Id.Issue}");
            }
            cases.Add(new RecoveryCase(incident, auth, res, repair, closure));
        }

        VerifiedMainL3? latestMain = null;
        if (doc.LatestMain != null)
        {
            latestMain = await VerifyMainProofAsync(doc.LatestMain, mainHead, verifiedResolutions, scratchRoot, token).ConfigureAwait(false);
            if (latestMain == null) diagnostics.Add("latest-main-proof-unverified");
        }

        var admissions = new List<ShadowReadmission>();
        foreach (var rawAdmission in doc.Admissions)
        {
            var hasReviewApproval = rawAdmission.ReviewId > 0;
            var hasMaintainerMerge = rawAdmission.ReviewId == 0 && rawAdmission.ReviewPullRequest > 0;
            if (!CiRecoveryPolicy.IsModule(rawAdmission.Module) || (!hasReviewApproval && !hasMaintainerMerge))
            {
                diagnostics.Add("admission-invalid");
                continue;
            }
            var run = new CiRun(rawAdmission.Run.Commit, rawAdmission.Run.RunId, rawAdmission.Run.Attempt);
            if (!run.Valid)
            {
                diagnostics.Add($"admission-run-invalid:{rawAdmission.Module}");
                continue;
            }
            bool approvalOk;
            string? verifiedMergeCommit = null;
            if (hasReviewApproval)
            {
                approvalOk = await VerifyMaintainerApprovalAsync(rawAdmission.ReviewPullRequest, rawAdmission.ReviewId, null, token).ConfigureAwait(false);
            }
            else
            {
                verifiedMergeCommit = await VerifyMaintainerMergedPrAsync(rawAdmission.ReviewPullRequest, rawAdmission.MergeCommit, mainHead, token).ConfigureAwait(false);
                approvalOk = verifiedMergeCommit != null;
            }
            var runOk = approvalOk && await VerifyCompletedSuccessRunAsync(run, expectedWorkflow: CiWorkflowPath, expectedEvent: null, token).ConfigureAwait(false);
            if (!approvalOk || !runOk)
            {
                diagnostics.Add($"admission-unverified:{rawAdmission.Module}");
                continue;
            }
            var coveredRepairs = new List<SelectionRepair>();
            foreach (var rep in verifiedRepairs)
            {
                if (await IsAncestorAsync(rep.BusinessFix, run.Commit, token).ConfigureAwait(false) &&
                    await IsAncestorAsync(rep.RuleFix, run.Commit, token).ConfigureAwait(false) &&
                    await IsAncestorAsync(rep.Regression, run.Commit, token).ConfigureAwait(false))
                    coveredRepairs.Add(rep);
            }
            admissions.Add(new ShadowReadmission(rawAdmission.Module, run, rawAdmission.ReviewId, coveredRepairs, verifiedMergeCommit));
        }

        IndependentCandidateL3? candidateFull = null;
        if (candidate != null)
        {
            var match = doc.CandidateIndependentRuns.FirstOrDefault(r =>
                r.Change.PullRequest == candidate.PullRequest &&
                r.Change.Head == candidate.Head &&
                r.Change.TestedCommit == candidate.TestedCommit);
            if (match != null)
            {
                var run = new CiRun(match.Run.Commit, match.Run.RunId, match.Run.Attempt);
                if (run.Valid && run.Commit == candidate.TestedCommit &&
                    await VerifyCompletedSuccessRunAsync(run, expectedWorkflow: IndependentL3WorkflowPath, expectedEvent: null, token).ConfigureAwait(false))
                    candidateFull = new IndependentCandidateL3(candidate, run);
                else
                    diagnostics.Add("candidate-independent-l3-unverified");
            }
        }

        var state = new TrustedRecoveryState(mainHead, cases, latestMain, admissions, candidateFull, verifiedNoImpact);
        return new(mainHead, state, ledgerFile.Sha256, [.. diagnostics]);
    }

    internal async Task<(IReadOnlyList<ShadowEvidence> Evidence, ShadowSourceLookup Lookup, ShadowTiming Timing, IReadOnlyDictionary<string, ShadowBoundary> Boundaries)> LoadShadowSourcesAsync(
        ShadowIdentity identity,
        string mainHead,
        IReadOnlyList<string> modules,
        GitHubWorkflowRun targetRun,
        IReadOnlyList<GitHubWorkflowJob> targetJobs,
        CancellationToken token)
    {
        var timing = ComputeTrustedTiming(targetRun, targetJobs, new Dictionary<string, double?>(StringComparer.Ordinal));
        var boundaries = new Dictionary<string, ShadowBoundary>(StringComparer.Ordinal);
        var openMissResult = await api.ListOpenIssuesByLabelAsync(repository, SelectionMissLabel, token).ConfigureAwait(false);
        if (!openMissResult.Complete)
        {
            // Incomplete open-miss query: fail closed, provide timing only, no module admissions.
            return ([], (_, _) => null, timing, boundaries);
        }

        var evidenceList = new List<ShadowEvidence>();
        var verifiedByModule = new Dictionary<string, ShadowEvidence>(StringComparer.Ordinal);
        var moduleExtra = new Dictionary<string, double?>(StringComparer.Ordinal);

        foreach (var module in modules.Distinct(StringComparer.Ordinal))
        {
            if (!CiRecoveryPolicy.IsModule(module)) continue;
            var file = await api.GetFileAtCommitAsync(repository, $"{ShadowLedgerDirectory}/{module}.json", mainHead, token).ConfigureAwait(false);
            if (file == null) continue;

            ShadowModuleLedgerDocument? doc;
            try
            {
                doc = JsonSerializer.Deserialize<ShadowModuleLedgerDocument>(file.Bytes, StrictLedgerJson);
            }
            catch (JsonException)
            {
                continue;
            }
            if (doc == null || doc.Version != 1 || doc.Module != module) continue;

            if (!await VerifySourceDigestAsync(doc.RulesSourcePath, doc.RulesSourceSha256, mainHead, token).ConfigureAwait(false) ||
                !await VerifySourceDigestAsync(doc.HistorySourcePath, doc.HistorySourceSha256, mainHead, token).ConfigureAwait(false) ||
                !await VerifySourceDigestAsync(doc.FilterSourcePath, doc.FilterSourceSha256, mainHead, token).ConfigureAwait(false) ||
                !await VerifySourceDigestAsync(doc.ReviewSourcePath, doc.ReviewSourceSha256, mainHead, token).ConfigureAwait(false))
                continue;

            var liveOpenForModule = openMissResult.Items
                .Where(issue => issue.State == "open" &&
                    (issue.Labels.Contains($"ci:module:{module}", StringComparer.OrdinalIgnoreCase) ||
                     !issue.Labels.Any(l => l.StartsWith("ci:module:", StringComparison.OrdinalIgnoreCase))))
                .Select(i => i.Number)
                .Order()
                .ToArray();

            var mergedOpen = doc.OpenMissIssues.Union(liveOpenForModule).Order().ToArray();
            var rows = new List<ShadowRow>();
            var rowsValid = true;
            foreach (var row in doc.Filtered)
            {
                if (!Enum.TryParse<ShadowOutcome>(row.Outcome, out var outcome) || outcome.ToString() != row.Outcome)
                {
                    rowsValid = false;
                    break;
                }
                rows.Add(new ShadowRow(row.Key, row.Sets, outcome, row.DurationSec));
            }
            if (!rowsValid) continue;

            var evidence = new ShadowEvidence(
                identity,
                module,
                doc.RulesSourceSha256,
                doc.RuleTestKeys,
                doc.HistorySourceSha256,
                doc.RegressionKeys,
                doc.FilterSourceSha256,
                [.. rows],
                doc.ReviewSourceSha256,
                mergedOpen);
            if (Enum.TryParse<ShadowBoundary>(doc.Boundary, out var parsedBoundary) && parsedBoundary.ToString() == doc.Boundary)
                boundaries[module] = parsedBoundary;
            evidenceList.Add(evidence);
            verifiedByModule[module] = evidence;
            if (doc.ModuleExtraWorkSec != null) moduleExtra[module] = doc.ModuleExtraWorkSec;
        }

        var finalTiming = ComputeTrustedTiming(targetRun, targetJobs, moduleExtra);
        ShadowSourceLookup lookup = (requestedIdentity, requestedModule) =>
            requestedIdentity == identity && verifiedByModule.TryGetValue(requestedModule, out var verified)
                ? new ShadowVerifiedSources(verified, finalTiming)
                : null;
        return (evidenceList, lookup, finalTiming, boundaries);
    }

    internal static ShadowTiming ComputeTrustedTiming(
        GitHubWorkflowRun run,
        IReadOnlyList<GitHubWorkflowJob> jobs,
        IReadOnlyDictionary<string, double?> moduleExtraWorkSec)
    {
        var completed = jobs.Where(j => j.CompletedAt != null).Select(j => j.CompletedAt!.Value).ToArray();
        double? wallSec = completed.Length > 0
            ? Math.Max(0, (completed.Max() - run.CreatedAt).TotalSeconds)
            : null;
        var startedJobs = jobs.Where(j => j.StartedAt != null && j.CompletedAt != null).ToArray();
        double? runnerMinutes = startedJobs.Length > 0
            ? startedJobs.Sum(j => Math.Max(0, (j.CompletedAt!.Value - j.StartedAt!.Value).TotalMinutes))
            : null;
        var overheadJobs = startedJobs.Where(j => j.Name is "preflight" or "ci-gate" or "PR shadow report (not a gate)").ToArray();
        double? extraWorkSec = overheadJobs.Length > 0
            ? overheadJobs.Sum(j => Math.Max(0, (j.CompletedAt!.Value - j.StartedAt!.Value).TotalSeconds))
            : null;
        var canonical = JsonSerializer.SerializeToUtf8Bytes(new
        {
            run.Id,
            run.Attempt,
            run.CreatedAt,
            wallSec,
            runnerMinutes,
            extraWorkSec,
            jobs = jobs.OrderBy(j => j.Id).Select(j => new { j.Id, j.Name, j.Status, j.Conclusion, j.StartedAt, j.CompletedAt }),
        }, JsonSerializerOptions.Web);
        var digest = Convert.ToHexString(SHA256.HashData(canonical));
        return new ShadowTiming(digest, wallSec, runnerMinutes, extraWorkSec, moduleExtraWorkSec);
    }

    private async Task<bool> VerifySourceDigestAsync(string path, string expectedSha256, string commitSha, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(path) || !ShadowIdentity.Digest(expectedSha256)) return false;
        var content = await api.GetFileAtCommitAsync(repository, path, commitSha, token).ConfigureAwait(false);
        return content != null && string.Equals(content.Sha256, expectedSha256, StringComparison.Ordinal);
    }

    private async Task<bool> VerifyIncidentProvenanceAsync(CiIncident incident, CancellationToken token)
    {
        var issue = await api.GetIssueAsync(repository, incident.Id.Issue, token).ConfigureAwait(false);
        if (issue == null) return false;
        try
        {
            var run = await api.GetWorkflowRunAttemptAsync(repository, incident.Id.FailedRun.RunId, incident.Id.FailedRun.Attempt, token).ConfigureAwait(false);
            if (run.Path != CiWorkflowPath || run.HeadSha != incident.Id.FailedRun.Commit) return false;
            return incident.Origin == IncidentOrigin.Main
                ? run.Event == "push" && run.HeadBranch == "main" && run.Conclusion != "success"
                : run.Event == "pull_request";
        }
        catch (CiGateFailure)
        {
            return false;
        }
    }

    internal async Task<(bool Complete, int[] BlockingIssues)> CheckLiveOpenSelectionMissAsync(
        IReadOnlyList<string> modules,
        CancellationToken token)
    {
        var openMissResult = await api.ListOpenIssuesByLabelAsync(repository, SelectionMissLabel, token).ConfigureAwait(false);
        if (!openMissResult.Complete) return (false, []);
        var moduleSet = modules.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var blocking = openMissResult.Items
            .Where(issue => issue.State == "open" &&
                (issue.Labels.Any(l => l.StartsWith("ci:module:", StringComparison.OrdinalIgnoreCase) && moduleSet.Contains(l["ci:module:".Length..])) ||
                 !issue.Labels.Any(l => l.StartsWith("ci:module:", StringComparison.OrdinalIgnoreCase))))
            .Select(i => i.Number)
            .Order()
            .ToArray();
        return (true, blocking);
    }

    // Read-only PR-side scheduling hint from the PR base commit tree only (never from PR working tree files).
    // Authoritative enforcement always happens in default-branch ci-verify against live GitHub API state.
    internal static async Task<IReadOnlySet<string>> TryReadBaseAdmittedModulesAsync(
        string repoRoot,
        string baseCommit,
        CancellationToken token)
    {
        var empty = new HashSet<string>(StringComparer.Ordinal);
        if (!CiRecoveryPolicy.IsCommit(baseCommit)) return empty;
        try
        {
            var show = await ProcessRunner.RunCaptureAsync("git", ["show", $"{baseCommit}:{RecoveryLedgerPath}"], repoRoot, token).ConfigureAwait(false);
            if (show.ExitCode != 0 || string.IsNullOrWhiteSpace(show.StdOut)) return empty;
            var doc = JsonSerializer.Deserialize<RecoveryLedgerDocument>(show.StdOut, StrictLedgerJson);
            if (doc == null || doc.Version != 1) return empty;

            var fused = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in doc.Cases)
            {
                var incident = ParseIncident(item);
                if (incident.Cause == IncidentCause.SharedMechanism) return empty;
                if (incident.Origin == IncidentOrigin.Main && item.Closure == null) return empty;
                if (incident.Cause == IncidentCause.SelectionMiss)
                {
                    foreach (var m in incident.Modules) fused.Add(m);
                }
            }

            var grouped = doc.Admissions
                .Where(a => CiRecoveryPolicy.IsModule(a.Module) &&
                    a.ReviewPullRequest > 0 &&
                    (a.ReviewId > 0 || (a.ReviewId == 0 && a.MergeCommit is { } mc && CiRecoveryPolicy.IsCommit(mc))) &&
                    new CiRun(a.Run.Commit, a.Run.RunId, a.Run.Attempt).Valid)
                .GroupBy(a => a.Module, StringComparer.Ordinal);

            var admitted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in grouped)
            {
                if (group.Count() != 1) continue;
                if (fused.Contains(group.Key)) continue;
                admitted.Add(group.Key);
            }
            return admitted;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return empty;
        }
    }

    private async Task<string?> VerifyMaintainerMergedPrAsync(
        long pullRequest,
        string? expectedMergeCommit,
        string mainHead,
        CancellationToken token)
    {
        if (pullRequest <= 0) return null;
        try
        {
            var pr = await api.GetPullRequestAsync(repository, pullRequest, token).ConfigureAwait(false);
            if (!pr.Merged || pr.BaseRef != "main" || string.IsNullOrWhiteSpace(pr.MergedByLogin) ||
                string.IsNullOrWhiteSpace(pr.MergeCommitSha) || !CiRecoveryPolicy.IsCommit(pr.MergeCommitSha))
                return null;
            if (!string.IsNullOrWhiteSpace(expectedMergeCommit) &&
                !string.Equals(pr.MergeCommitSha, expectedMergeCommit, StringComparison.Ordinal))
                return null;

            var permission = await api.GetCollaboratorPermissionAsync(repository, pr.MergedByLogin, token).ConfigureAwait(false);
            if (permission is not ("admin" or "maintain")) return null;
            if (!await IsAncestorAsync(pr.MergeCommitSha, mainHead, token).ConfigureAwait(false)) return null;
            return pr.MergeCommitSha;
        }
        catch (CiGateFailure)
        {
            return null;
        }
    }

    private async Task<bool> VerifyMaintainerApprovalAsync(long pullRequest, long reviewId, string? requiredHeadCommit, CancellationToken token)
    {
        if (pullRequest <= 0 || reviewId <= 0) return false;
        var review = await api.GetPullRequestReviewAsync(repository, pullRequest, reviewId, token).ConfigureAwait(false);
        if (review == null || review.State != "APPROVED" || string.IsNullOrWhiteSpace(review.AuthorLogin)) return false;
        if (requiredHeadCommit != null && !string.Equals(review.CommitId, requiredHeadCommit, StringComparison.Ordinal)) return false;
        if (!_maintainerCache.TryGetValue(review.AuthorLogin, out var isMaintainer))
        {
            var permission = await api.GetCollaboratorPermissionAsync(repository, review.AuthorLogin, token).ConfigureAwait(false);
            isMaintainer = permission is "admin" or "maintain" or "write";
            _maintainerCache[review.AuthorLogin] = isMaintainer;
        }
        return isMaintainer;
    }

    private async Task<VerifiedMainL3?> VerifyMainProofAsync(
        RecoveryLedgerMainProof raw,
        string expectedMainCommit,
        IReadOnlyList<CauseResolution> resolutions,
        string scratchRoot,
        CancellationToken token)
    {
        if (!Enum.TryParse<FullProofSource>(raw.Source, out var source) || source.ToString() != raw.Source) return null;
        var run = new CiRun(raw.Run.Commit, raw.Run.RunId, raw.Run.Attempt);
        if (!run.Valid || run.Commit != expectedMainCommit) return null;

        var expectedWorkflow = source == FullProofSource.Independent ? IndependentL3WorkflowPath : CiWorkflowPath;
        var expectedEvent = source == FullProofSource.Independent ? null : "push";
        if (!await VerifyCompletedSuccessRunAsync(run, expectedWorkflow, expectedEvent, token, requireMainBranch: true).ConfigureAwait(false))
            return null;

        // For Gate (ci.yml push main), also replay all four job artifacts when available on GitHub Actions.
        if (source == FullProofSource.Gate &&
            !await VerifyMainRunArtifactsAsync(run, scratchRoot, token).ConfigureAwait(false))
            return null;

        var covered = new List<CauseResolution>();
        foreach (var resolution in resolutions)
        {
            if (await IsAncestorAsync(resolution.MainFix, run.Commit, token).ConfigureAwait(false))
                covered.Add(resolution);
        }
        return new VerifiedMainL3(run, source, covered);
    }

    private async Task<bool> VerifyCompletedSuccessRunAsync(
        CiRun run,
        string expectedWorkflow,
        string? expectedEvent,
        CancellationToken token,
        bool requireMainBranch = false)
    {
        try
        {
            var remote = await api.GetWorkflowRunAttemptAsync(repository, run.RunId, run.Attempt, token).ConfigureAwait(false);
            if (remote.Path != expectedWorkflow || remote.Status != "completed" || remote.Conclusion != "success" ||
                remote.HeadSha != run.Commit || remote.Attempt != run.Attempt)
                return false;
            if (expectedEvent != null && remote.Event != expectedEvent) return false;
            if (requireMainBranch && remote.HeadBranch != "main") return false;

            var jobs = await api.ListWorkflowRunJobsAsync(repository, run.RunId, run.Attempt, token).ConfigureAwait(false);
            if (!jobs.Complete) return false;
            if (expectedWorkflow == CiWorkflowPath)
            {
                foreach (var name in CiJobBinding.Jobs)
                {
                    var match = jobs.Items.SingleOrDefault(j => j.Name == name);
                    if (match == null || match.Status != "completed" || match.Conclusion != "success") return false;
                }
            }
            else if (jobs.Items.Count == 0 || jobs.Items.Any(j => j.Status != "completed" || j.Conclusion != "success"))
            {
                return false;
            }
            return true;
        }
        catch (CiGateFailure)
        {
            return false;
        }
    }

    private async Task<bool> VerifyMainRunArtifactsAsync(CiRun run, string scratchRoot, CancellationToken token)
    {
        try
        {
            var artifacts = await api.ListWorkflowRunArtifactsAsync(repository, run.RunId, token).ConfigureAwait(false);
            if (!artifacts.Complete) return false;
            var mainIdentity = new CiMainIdentity(
                repository,
                "push",
                "refs/heads/main",
                $"{repository}/{CiWorkflowPath}@refs/heads/main",
                run.Commit,
                run.RunId,
                run.Attempt,
                CiMainIdentity.ComputePlanDigest());
            var replay = new CiBatchReplay(mainIdentity);
            var batchDir = Path.Combine(scratchRoot, $"main-proof-{run.RunId}-{run.Attempt}-{Guid.NewGuid():N}");
            foreach (var job in CiJobBinding.Jobs)
            {
                var artifactName = $"ci-{job}-{run.RunId}-{run.Attempt}";
                var artifact = artifacts.Items.SingleOrDefault(a => a.Name == artifactName && !a.Expired);
                if (artifact == null) return false;
                var jobDir = Path.Combine(batchDir, artifactName);
                await api.DownloadAndExtractArtifactAsync(repository, artifact.Id, jobDir, token).ConfigureAwait(false);
                var summaryBytes = File.ReadAllBytes(Path.Combine(jobDir, "run-summary.json"));
                using var doc = JsonDocument.Parse(summaryBytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var summary = doc.RootElement;
                CiJobBinding.RequirePassed(summary);
                var recordedRunId = summary.GetProperty("verification").GetProperty("runId").GetGuid();
                CiJobBinding.Create(mainIdentity, job, recordedRunId)
                    .RequireIdentity(summary, $"ci {job}", recordedRunId, run.Commit);
                replay.Replay(jobDir, job, recordedRunId, summary, failed: false, token);
                foreach (var check in VerificationPlan.ForScope($"ci {job}", null).Required.Where(VerificationPlan.RequiresTrx))
                    replay.RequireComplete(job, check);
            }
            return true;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return false;
        }
    }

    private async Task<bool> IsAncestorAsync(string baseSha, string headSha, CancellationToken token)
    {
        if (baseSha == headSha) return true;
        var compare = await api.CompareCommitsAsync(repository, baseSha, headSha, token).ConfigureAwait(false);
        return compare?.IsAncestor == true;
    }

    private static CiIncident ParseIncident(RecoveryLedgerCase raw)
    {
        if (!Enum.TryParse<IncidentOrigin>(raw.Origin, out var origin) || origin.ToString() != raw.Origin)
            throw new CiGateFailure("Invalid incident origin in recovery ledger.", CiGateError.InvalidEvidence);
        if (!Enum.TryParse<IncidentCause>(raw.Cause, out var cause) || cause.ToString() != raw.Cause)
            throw new CiGateFailure("Invalid incident cause in recovery ledger.", CiGateError.InvalidEvidence);
        MainFailure? failure = null;
        if (raw.Failure != null)
        {
            if (!Enum.TryParse<MainFailure>(raw.Failure, out var parsed) || parsed.ToString() != raw.Failure)
                throw new CiGateFailure("Invalid main failure in recovery ledger.", CiGateError.InvalidEvidence);
            failure = parsed;
        }
        return new CiIncident(
            new IncidentId(raw.Issue, new CiRun(raw.FailedRun.Commit, raw.FailedRun.RunId, raw.FailedRun.Attempt)),
            failure,
            cause,
            raw.Modules,
            origin);
    }
}
