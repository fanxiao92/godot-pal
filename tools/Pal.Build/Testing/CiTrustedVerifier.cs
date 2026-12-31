using System.Security.Cryptography;
using System.Text.Json;
using Pal.Build.Arch;
using Pal.Build.Cli;
using Pal.Build.Commands;
using Pal.Build.Core;

namespace Pal.Build.Testing;

internal sealed class CiTrustedVerifier
{
    internal const string WorkflowPath = ".github/workflows/ci-trusted-verify.yml";
    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false };

    internal ShadowReport? Observation { get; private set; }
    private sealed record VerifyResult(PalCommandContext Owner, object[] Steps, int Passed, int Skipped, bool Verified, string Details);
    private VerifyResult? _result;

    internal async Task RunAsync(PalCommandContext context, CancellationToken token, IGitHubTrustedApi? injectedApi = null)
    {
        var failures = new List<string>();
        var steps = new List<object>();
        var details = new List<string>();
        var verifiedPassed = 0;
        var verifiedSkipped = 0;
        var verified = false;
        var stage = "actions-context";

        void Record(object step, string detail)
        {
            object snapshot = JsonSerializer.SerializeToElement(step, JsonSerializerOptions.Web);
            steps.Add(snapshot);
            context.Steps.Add(snapshot);
            details.Add("- " + detail);
        }

        static CiGateError Code(Exception error) => error switch
        {
            OperationCanceledException => CiGateError.Cancelled,
            CiGateFailure failure when Enum.IsDefined(failure.Code) => failure.Code,
            _ => CiGateError.InvalidEvidence,
        };

        void Reject(CiGateError code, string? job = null, string? check = null)
        {
            var errorCode = code.ToString();
            var name = $"{job ?? "ci-verify"}: not verified";
            var diagnostic = $"{job ?? "ci-verify"}/{stage}{(check == null ? "" : "/" + check)}: {errorCode}";
            Record(new { name, job, check, stage, errorCode }, $"未核实：`{diagnostic}`");
            failures.Add(diagnostic);
        }

        IGitHubTrustedApi? ownedApi = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (PalEnvironment.Get("GITHUB_ACTIONS") != "true" ||
                PalEnvironment.Get("GITHUB_EVENT_NAME") != "workflow_run")
                throw new CiGateFailure("Trusted verification requires a clean default-branch workflow_run context.", CiGateError.ActionsContext);
            if (CiGatePlan.EnvironmentValue("PAL_CI_CANCELLED") != "false")
                throw new CiGateFailure("Trusted verification cancelled.", CiGateError.Cancelled);

            var repository = GitHubTrustedClient.ValidateRepository(CiGatePlan.EnvironmentValue("GITHUB_REPOSITORY"));
            var reference = CiGatePlan.EnvironmentValue("GITHUB_REF");
            var mainCheckoutSha = CiGatePlan.EnvironmentValue("GITHUB_SHA").ToLowerInvariant();
            if (reference != "refs/heads/main" ||
                !ShadowIdentity.Digest(mainCheckoutSha, 40) ||
                Path.GetRelativePath(CiGatePlan.EnvironmentValue("GITHUB_WORKSPACE"), context.RepoRoot) != "." ||
                CiGatePlan.EnvironmentValue("GITHUB_WORKFLOW_REF") != $"{repository}/{WorkflowPath}@refs/heads/main" ||
                CiGatePlan.EnvironmentValue("GITHUB_WORKFLOW_SHA").ToLowerInvariant() != mainCheckoutSha)
                throw new CiGateFailure("Trusted verification requires a clean default-branch workflow_run context.", CiGateError.ActionsContext);

            stage = "checkout";
            await CiGatePlan.RequireCleanAsync(context.RepoRoot, token).ConfigureAwait(false);
            if (await VerificationRun.ReadHeadAsync(context.RepoRoot, token).ConfigureAwait(false) != mainCheckoutSha)
                throw new CiGateFailure("Default-branch checkout HEAD mismatch.", CiGateError.UntrustedCheckout);

            stage = "event";
            using var eventDoc = JsonDocument.Parse(File.ReadAllBytes(CiGatePlan.EnvironmentValue("GITHUB_EVENT_PATH")), StrictJson);
            var eventRoot = eventDoc.RootElement;
            if (eventRoot.GetProperty("action").GetString() != "completed" ||
                eventRoot.GetProperty("repository").GetProperty("full_name").GetString() != repository)
                throw new CiGateFailure("Unexpected workflow_run event payload.", CiGateError.ActionsContext);

            var runElement = eventRoot.GetProperty("workflow_run");
            var targetRunId = runElement.GetProperty("id").GetInt64();
            var targetAttempt = runElement.GetProperty("run_attempt").GetInt32();
            var targetPath = runElement.GetProperty("path").GetString() ?? "";
            var targetEvent = runElement.GetProperty("event").GetString() ?? "";
            if (targetRunId <= 0 || targetAttempt <= 0 || targetPath != CiTrustedGovernanceLoader.CiWorkflowPath ||
                targetEvent is not ("pull_request" or "push"))
                throw new CiGateFailure("Unsupported target workflow_run source.", CiGateError.ActionsContext);

            IGitHubTrustedApi api;
            if (injectedApi != null)
            {
                api = injectedApi;
            }
            else
            {
                var apiUrl = PalEnvironment.Get("GITHUB_API_URL");
                if (string.IsNullOrWhiteSpace(apiUrl)) apiUrl = "https://api.github.com";
                ownedApi = new GitHubTrustedClient(apiUrl, CiGatePlan.EnvironmentValue("GITHUB_TOKEN"));
                api = ownedApi;
            }

            stage = "remote-run";
            var remoteRun = await api.GetWorkflowRunAttemptAsync(repository, targetRunId, targetAttempt, token).ConfigureAwait(false);
            if (remoteRun.Id != targetRunId || remoteRun.Attempt != targetAttempt ||
                remoteRun.Path != CiTrustedGovernanceLoader.CiWorkflowPath || remoteRun.Event != targetEvent ||
                remoteRun.Status != "completed")
                throw new CiGateFailure("Target workflow run metadata disagrees with event.", CiGateError.InvalidEvidence);

            if (remoteRun.Conclusion == "cancelled")
                throw new CiGateFailure("Target workflow run was cancelled.", CiGateError.UpstreamCancelled);

            var scratchRoot = Path.Combine(context.ArtifactsDir, "raw-trusted");
            Directory.CreateDirectory(scratchRoot);

            if (targetEvent == "push")
            {
                await VerifyMainPushAsync(context, api, repository, remoteRun, scratchRoot, Record, Reject,
                    (p, s) =>
                    {
                        verifiedPassed += p;
                        verifiedSkipped += s;
                        context.Counts.Passed = verifiedPassed;
                        context.Counts.Skipped = verifiedSkipped;
                        context.Counts.Total = verifiedPassed + verifiedSkipped;
                    },
                    s => stage = s, token).ConfigureAwait(false);
            }
            else
            {
                var prNumbers = runElement.TryGetProperty("pull_requests", out var prs) && prs.ValueKind == JsonValueKind.Array
                    ? prs.EnumerateArray().Where(p => p.TryGetProperty("number", out _)).Select(p => p.GetProperty("number").GetInt64()).Distinct().ToArray()
                    : [];
                var prNumber = prNumbers.Length == 1 ? prNumbers[0]
                    : remoteRun.PullRequestNumbers.Length == 1 ? remoteRun.PullRequestNumbers[0]
                    : throw new CiGateFailure("Cannot uniquely identify pull request for workflow_run.", CiGateError.PullRequestEvent);

                await VerifyPullRequestAsync(context, api, repository, prNumber, remoteRun, scratchRoot, failures, Record, Reject,
                    (p, s) =>
                    {
                        verifiedPassed += p;
                        verifiedSkipped += s;
                        context.Counts.Passed = verifiedPassed;
                        context.Counts.Skipped = verifiedSkipped;
                        context.Counts.Total = verifiedPassed + verifiedSkipped;
                    },
                    s => stage = s, token).ConfigureAwait(false);
            }

            stage = "final-checkout";
            await CiGatePlan.RequireCleanAsync(context.RepoRoot, token).ConfigureAwait(false);
            if (await VerificationRun.ReadHeadAsync(context.RepoRoot, token).ConfigureAwait(false) != mainCheckoutSha)
                throw new CiGateFailure("Default-branch checkout changed during verification.", CiGateError.UntrustedCheckout);
            token.ThrowIfCancellationRequested();

            if (failures.Count == 0) verified = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ex is OperationCanceledException) Reject(CiGateError.Cancelled);
            else Reject(Code(ex));
        }
        finally
        {
            ownedApi?.Dispose();
        }

        _result = new(context, [.. steps], verifiedPassed, verifiedSkipped, verified, string.Join("\n", details));
        if (failures.Count != 0)
        {
            context.FailureStatusOverride = "failed";
            throw new CiGateFailure(string.Join("; ", failures));
        }
    }

    private async Task VerifyMainPushAsync(
        PalCommandContext context,
        IGitHubTrustedApi api,
        string repository,
        GitHubWorkflowRun remoteRun,
        string scratchRoot,
        Action<object, string> record,
        Action<CiGateError, string?, string?> reject,
        Action<int, int> addCounts,
        Action<string> setStage,
        CancellationToken token)
    {
        setStage("main-identity");
        if (remoteRun.HeadBranch != "main")
            throw new CiGateFailure("Main push verification requires refs/heads/main.", CiGateError.InvalidEvidence);

        var mainHead = await api.GetRefCommitAsync(repository, "heads/main", token).ConfigureAwait(false);
        var isLatestMain = string.Equals(remoteRun.HeadSha, mainHead, StringComparison.Ordinal);

        setStage("jobs");
        var jobsResult = await api.ListWorkflowRunJobsAsync(repository, remoteRun.Id, remoteRun.Attempt, token).ConfigureAwait(false);
        if (!jobsResult.Complete) throw new CiGateFailure("Incomplete GitHub jobs list.", CiGateError.InvalidEvidence);

        var timing = CiTrustedGovernanceLoader.ComputeTrustedTiming(remoteRun, jobsResult.Items, new Dictionary<string, double?>(StringComparer.Ordinal));
        record(new
        {
            name = $"Trusted Main L3: {remoteRun.HeadSha}",
            kind = "push-main",
            runId = remoteRun.Id,
            attempt = remoteRun.Attempt,
            commit = remoteRun.HeadSha,
            mainHead,
            isLatestMain,
            wallSec = timing.WallSec,
            runnerMinutes = timing.RunnerMinutes,
            timingSource = timing.Source,
        }, $"主干 L3 · Actions `{remoteRun.Id}/{remoteRun.Attempt}` · 提交 `{remoteRun.HeadSha}` · 最新主干 `{(isLatestMain ? "是" : "否")}`" +
            (timing.WallSec != null ? $" · 墙钟 {timing.WallSec:F1}s · Runner {timing.RunnerMinutes:F2} min" : ""));

        var artifactsResult = await api.ListWorkflowRunArtifactsAsync(repository, remoteRun.Id, token).ConfigureAwait(false);
        if (!artifactsResult.Complete) throw new CiGateFailure("Incomplete GitHub artifacts list.", CiGateError.InvalidEvidence);

        var mainIdentity = new CiMainIdentity(
            repository,
            "push",
            "refs/heads/main",
            $"{repository}/{CiTrustedGovernanceLoader.CiWorkflowPath}@refs/heads/main",
            remoteRun.HeadSha,
            remoteRun.Id,
            remoteRun.Attempt,
            CiMainIdentity.ComputePlanDigest());
        var replay = new CiBatchReplay(mainIdentity);

        foreach (var job in CiJobBinding.Jobs)
        {
            setStage("upstream");
            string? currentCheck = null;
            try
            {
                var remoteJob = jobsResult.Items.SingleOrDefault(j => j.Name == job);
                if (remoteJob == null || remoteJob.Status != "completed" || remoteJob.Conclusion != "success")
                {
                    reject(remoteJob?.Conclusion == "cancelled" ? CiGateError.UpstreamCancelled : CiGateError.UpstreamFailed, job, null);
                    continue;
                }

                setStage("artifact-download");
                var artifactName = $"ci-{job}-{remoteRun.Id}-{remoteRun.Attempt}";
                var artifact = artifactsResult.Items.SingleOrDefault(a => a.Name == artifactName && !a.Expired);
                if (artifact == null)
                {
                    reject(CiGateError.InvalidEvidence, job, null);
                    continue;
                }
                var jobDir = Path.Combine(scratchRoot, artifactName);
                await api.DownloadAndExtractArtifactAsync(repository, artifact.Id, jobDir, token).ConfigureAwait(false);

                setStage("bound-replay");
                var summaryPath = Path.Combine(jobDir, "run-summary.json");
                var summaryBytes = File.ReadAllBytes(summaryPath);
                var digest = Convert.ToHexString(SHA256.HashData(summaryBytes));
                using var doc = JsonDocument.Parse(summaryBytes, StrictJson);
                var summary = doc.RootElement;
                CiJobBinding.RequirePassed(summary);
                var runGuid = summary.GetProperty("verification").GetProperty("runId").GetGuid();
                CiJobBinding.Create(mainIdentity, job, runGuid).RequireIdentity(summary, $"ci {job}", runGuid, remoteRun.HeadSha);
                replay.Replay(jobDir, job, runGuid, summary, failed: false, token);

                setStage("collection-match");
                var scope = VerificationPlan.ForScope($"ci {job}", null);
                foreach (var id in scope.Required.Where(VerificationPlan.RequiresTrx))
                {
                    currentCheck = id;
                    replay.RequireComplete(job, id);
                }
                currentCheck = null;

                var counts = summary.GetProperty("counts");
                var passed = counts.GetProperty("passed").GetInt32();
                var skipped = counts.GetProperty("skipped").GetInt32();
                addCounts(passed, skipped);
                record(new { name = $"{job}: verified", runId = runGuid, summarySha256 = digest, passed, skipped },
                    $"`{job}` 已独立核实（`{runGuid:D}`）：通过 {passed}，平台例外 {skipped}");
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                reject(ex is CiGateFailure f ? f.Code : CiGateError.InvalidEvidence, job, currentCheck);
            }
        }
    }

    private async Task VerifyPullRequestAsync(
        PalCommandContext context,
        IGitHubTrustedApi api,
        string repository,
        long prNumber,
        GitHubWorkflowRun remoteRun,
        string scratchRoot,
        List<string> failures,
        Action<object, string> record,
        Action<CiGateError, string?, string?> reject,
        Action<int, int> addCounts,
        Action<string> setStage,
        CancellationToken token)
    {
        setStage("pr-identity");
        var pr = await api.GetPullRequestAsync(repository, prNumber, token).ConfigureAwait(false);
        if (pr.Number != prNumber || pr.BaseRef != "main")
            throw new CiGateFailure("Pull request does not target main.", CiGateError.PullRequestEvent);
        if (!string.Equals(pr.HeadSha, remoteRun.HeadSha, StringComparison.Ordinal))
            throw new CiGateFailure("Pull request head has moved past this workflow run.", CiGateError.StalePullRequestHead);

        setStage("latest-run");
        var runsForHead = await api.ListWorkflowRunsForHeadAsync(repository, "ci.yml", "pull_request", pr.HeadSha, token).ConfigureAwait(false);
        if (!runsForHead.Complete)
            throw new CiGateFailure("Incomplete workflow run history for PR head.", CiGateError.InvalidEvidence);

        var matchingRuns = runsForHead.Items
            .Where(r => r.Path == CiTrustedGovernanceLoader.CiWorkflowPath &&
                (r.PullRequestNumbers.Length == 0 || r.PullRequestNumbers.Contains(prNumber)))
            .ToArray();
        var latestRun = matchingRuns
            .OrderByDescending(r => r.RunNumber)
            .ThenByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .FirstOrDefault();
        if (latestRun == null || latestRun.Id != remoteRun.Id || latestRun.Attempt != remoteRun.Attempt)
            throw new CiGateFailure("A newer workflow run or attempt supersedes this run.", CiGateError.SupersededRun);

        setStage("monotone-full");
        var timeline = await api.ListIssueTimelineAsync(repository, prNumber, token).ConfigureAwait(false);
        var monotoneFull = CiMonotoneFullPolicy.Evaluate(pr, timeline.Items, timeline.Complete);
        record(new
        {
            name = $"PR #{prNumber} provenance & monotone escalation",
            pullRequest = prNumber,
            prState = pr.State,
            baseSha = pr.BaseSha,
            headSha = pr.HeadSha,
            runId = remoteRun.Id,
            attempt = remoteRun.Attempt,
            monotoneFull = monotoneFull.Required,
            monotoneReason = monotoneFull.Reason,
            escalatedAt = monotoneFull.EscalatedAt,
        }, $"PR #{prNumber} · 最新有效运行 `{remoteRun.Id}/{remoteRun.Attempt}` · Head `{pr.HeadSha}` · `ci:full` 单调升级：`{(monotoneFull.Required ? monotoneFull.Reason : "否")}`");

        if (monotoneFull.Required && monotoneFull.EscalatedAt is { } escalatedAt && remoteRun.CreatedAt < escalatedAt)
            reject(CiGateError.MonotoneFullRequired, null, null);

        setStage("jobs");
        var jobsResult = await api.ListWorkflowRunJobsAsync(repository, remoteRun.Id, remoteRun.Attempt, token).ConfigureAwait(false);
        if (!jobsResult.Complete) throw new CiGateFailure("Incomplete GitHub jobs list.", CiGateError.InvalidEvidence);

        var artifactsResult = await api.ListWorkflowRunArtifactsAsync(repository, remoteRun.Id, token).ConfigureAwait(false);
        if (!artifactsResult.Complete) throw new CiGateFailure("Incomplete GitHub artifacts list.", CiGateError.InvalidEvidence);

        // Download preflight first to obtain the bound testedCommit and CiIdentity, then verify all fields against GitHub API.
        setStage("artifact-download");
        var downloaded = new Dictionary<string, (string Dir, JsonElement Summary, string Digest, Guid RunGuid, bool Failed)>(StringComparer.Ordinal);
        var skippedJobs = new List<string>();
        CiIdentity? boundIdentity = null;

        foreach (var job in CiJobBinding.Jobs)
        {
            var remoteJob = jobsResult.Items.SingleOrDefault(j => j.Name == job);
            var artifactName = $"ci-{job}-{remoteRun.Id}-{remoteRun.Attempt}";
            var artifact = artifactsResult.Items.SingleOrDefault(a => a.Name == artifactName && !a.Expired);
            if (job != "preflight" && remoteJob is { Status: "completed", Conclusion: "skipped" })
            {
                skippedJobs.Add(job);
                continue;
            }
            if (remoteJob == null || remoteJob.Status != "completed" || remoteJob.Conclusion != "success")
            {
                reject(remoteJob?.Conclusion == "cancelled" ? CiGateError.UpstreamCancelled : CiGateError.UpstreamFailed, job, null);
                continue;
            }
            if (artifact == null)
            {
                reject(CiGateError.InvalidEvidence, job, null);
                continue;
            }

            var jobDir = Path.Combine(scratchRoot, artifactName);
            await api.DownloadAndExtractArtifactAsync(repository, artifact.Id, jobDir, token).ConfigureAwait(false);
            var summaryPath = Path.Combine(jobDir, "run-summary.json");
            if (!File.Exists(summaryPath))
            {
                reject(CiGateError.InvalidEvidence, job, null);
                continue;
            }
            var summaryBytes = File.ReadAllBytes(summaryPath);
            var digest = Convert.ToHexString(SHA256.HashData(summaryBytes));
            using var doc = JsonDocument.Parse(summaryBytes, StrictJson);
            var summary = doc.RootElement.Clone();
            CiJobBinding.RequirePassed(summary);
            var recorded = CiJobBinding.ReadRecorded(summary, out var recordedJob, allowSupersetScope: true, allowReducedPrScope: true);
            if (recorded is not CiIdentity id || recordedJob != job ||
                id.Repository != repository || id.PullRequest != prNumber ||
                id.HeadCommit != pr.HeadSha || id.ActionsRunId != remoteRun.Id || id.Attempt != remoteRun.Attempt)
            {
                reject(CiGateError.InvalidEvidence, job, null);
                continue;
            }
            if (boundIdentity == null) boundIdentity = id;
            else if (boundIdentity != id)
            {
                reject(CiGateError.InvalidEvidence, job, null);
                continue;
            }

            var runGuid = summary.GetProperty("verification").GetProperty("runId").GetGuid();
            downloaded[job] = (jobDir, summary, digest, runGuid, false);
        }

        if (boundIdentity == null)
        {
            reject(CiGateError.InvalidEvidence, "preflight", null);
            return;
        }

        // Compute authoritative impact & plan strictly on main's trusted checkout + GitHub PR file diff.
        setStage("trusted-impact");
        var prFiles = await api.ListPullRequestFilesAsync(repository, prNumber, token).ConfigureAwait(false);
        var compare = await api.CompareCommitsAsync(repository, boundIdentity.BaseCommit, pr.HeadSha, token).ConfigureAwait(false);
        var mergeBase = compare?.MergeBaseSha;
        var changedPaths = prFiles.Items
            .SelectMany(f => string.IsNullOrWhiteSpace(f.PreviousFilename) ? [f.Filename] : new[] { f.Filename, f.PreviousFilename! })
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var trustFailures = new List<string>();
        if (!prFiles.Complete) trustFailures.Add("pr-files-truncated");
        if (mergeBase == null) trustFailures.Add("missing-merge-base");

        var gitComparison = new GitComparison("pull_request", boundIdentity.BaseCommit, mergeBase, pr.HeadSha, boundIdentity.TestedCommit, [.. trustFailures]);
        AffectedSelectionResult selection;
        AffectedSelectionResult fullSelection;
        try
        {
            selection = AffectedSelector.ResolveSelection(context.RepoRoot, new ComparedPaths(changedPaths, gitComparison), forceAll: trustFailures.Count > 0);
            fullSelection = AffectedSelector.ResolveSelection(context.RepoRoot, new ComparedPaths(changedPaths, gitComparison), forceAll: true);
        }
        catch (AffectedAnalysisException ex) when (ex.Code == "affected.test-owner")
        {
            // PR introduces test files in a new test project not yet present in main's affected-map.
            // Conservatively escalate to full L3 instead of failing trusted-impact with InvalidEvidence.
            trustFailures.Add("pr-test-owner-outside-main-map");
            var fallbackGit = gitComparison with { TrustFailures = [.. trustFailures] };
            var mainSuites = AffectedSelector.ResolveSelection(context.RepoRoot, new ComparedPaths([], fallbackGit), forceAll: true).PublicSuiteCategories;
            var fallbackDecisions = changedPaths
                .Select(p => new AffectedFileDecision(p, [], "full", [], "Unmatched path: unknown production or shared input."))
                .ToArray();
            var fullTargets = VerificationPlan.FullTestChecks.ToArray();
            var fallback = new AffectedSelectionResult(
                2,
                "full",
                string.Join(' ', fallbackGit.TrustFailures),
                changedPaths,
                fallbackDecisions,
                changedPaths,
                fullTargets)
            {
                Git = fallbackGit,
                CandidateLevel = "L3",
                CandidateTargets = fullTargets,
                Modules = [],
                RequiredSets = [],
                MandatoryReasons = [.. fallbackGit.TrustFailures],
                UnadmittedModules = [],
                PublicSuiteCategories = mainSuites,
            };
            selection = fallback;
            fullSelection = fallback;
        }
        var candidatePlan = VerificationPlan.FromSelection(mergeBase, selection, new VerificationOptions(true, null, false, null));
        var fullPlan = VerificationPlan.FromSelection(mergeBase, fullSelection, new VerificationOptions(true, null, false, null));

        var affectedModules = selection.Modules.Where(CiRecoveryPolicy.IsModule).Distinct(StringComparer.Ordinal).ToArray();
        var candidateChange = new RecoveryChange(checked((int)prNumber), pr.HeadSha, boundIdentity.TestedCommit);

        // Load cross-verified governance state strictly from protected main + GitHub API.
        setStage("recovery");
        var loader = new CiTrustedGovernanceLoader(api, repository);
        var mainHead = await api.GetRefCommitAsync(repository, "heads/main", token).ConfigureAwait(false);

        VerifiedNoImpact? noImpact = null;
        if (trustFailures.Count == 0 && mergeBase != null && boundIdentity.BaseCommit == mainHead &&
            candidatePlan is { Version: 2, Level: "L0", EscalationReasons.Length: 0 } &&
            candidatePlan.Changes is { MapVersion: 2, Mode: "no-op", Targets.Count: 0, UnmatchedFiles.Count: 0, CandidateLevel: "L0", MandatoryReasons.Length: 0 })
        {
            noImpact = new VerifiedNoImpact(candidateChange, mainHead, mergeBase, new VerificationRun(boundIdentity.TestedCommit, candidatePlan));
        }

        var governance = await loader.LoadRecoveryStateAsync(candidateChange, noImpact, scratchRoot, token).ConfigureAwait(false);
        var decision = CiRecoveryPolicy.Evaluate(affectedModules, [], governance.State, candidateChange);
        var verifiedAdmitted = governance.State?.Admissions.Select(a => a.Module).ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        var resolvedCandidate = !decision.RequireL3 && candidatePlan.Level != "L0"
            ? VerificationPlan.FromAdmittedCandidate(candidatePlan, verifiedAdmitted)
            : candidatePlan;
        var enforcedPlan = resolvedCandidate.ApplyRecovery(decision);
        if (monotoneFull.Required && enforcedPlan.Level != "L3")
        {
            enforcedPlan = fullPlan with
            {
                EscalationReasons = enforcedPlan.EscalationReasons.Append($"monotone:{monotoneFull.Reason}").Distinct(StringComparer.Ordinal).ToArray(),
            };
        }
        if (enforcedPlan.Level is ("L1" or "L2") && affectedModules.Length > 0)
        {
            var (missComplete, blockingMissIssues) = await loader.CheckLiveOpenSelectionMissAsync(affectedModules, token).ConfigureAwait(false);
            if (!missComplete || blockingMissIssues.Length > 0)
            {
                var missReason = !missComplete
                    ? "live-open-miss-incomplete"
                    : $"live-open-miss:{string.Join(',', blockingMissIssues)}";
                enforcedPlan = fullPlan with
                {
                    EscalationReasons = enforcedPlan.EscalationReasons.Append(missReason).Distinct(StringComparer.Ordinal).ToArray(),
                };
            }
        }

        record(new
        {
            name = $"Trusted recovery policy: {decision.Merge}",
            mainHead = governance.MainHead,
            ledgerSha256 = governance.LedgerSha256,
            governanceDiagnostics = governance.Diagnostics,
            affectedModules,
            merge = decision.Merge.ToString(),
            openIncidents = decision.OpenIncidents.Length,
            globalL3 = decision.GlobalL3,
            fusedModules = decision.FusedModules,
            missingAdmission = decision.MissingAdmission,
            requireL3 = decision.RequireL3 || enforcedPlan.Level == "L3",
            candidateLevel = candidatePlan.Level,
            enforcedLevel = enforcedPlan.Level,
        }, $"治理核验：合并状态 `{decision.Merge}` · 要求 L3 `{(decision.RequireL3 || monotoneFull.Required || enforcedPlan.Level == "L3" ? "是" : "否")}` · 候选 `{candidatePlan.Level}` → 实际要求 `{enforcedPlan.Level}`" +
            (governance.LedgerSha256 == null ? "（主干尚无受控治理台账）" : ""));

        if (decision.Merge == MergeRestriction.Unknown)
            reject(CiGateError.RecoveryTrustUnknown, null, null);
        else if (decision.Merge is not (MergeRestriction.NoHold or MergeRestriction.AuthorizedRecovery))
            reject(CiGateError.RecoveryBlocked, null, null);

        // Replay all downloaded PR job artifacts with full row-level proof against the authoritative enforced plan.
        var isVerifiedReducedPlan = enforcedPlan.Level is ("L0" or "L1" or "L2") && !monotoneFull.Required && !decision.RequireL3;
        var authoritativePlan = isVerifiedReducedPlan ? enforcedPlan : fullPlan;
        var gatePlan = new CiGatePlan(boundIdentity, authoritativePlan);
        var verifyCheckoutSuites = !changedPaths.Any(p => p.StartsWith("tests/Pal.Game.Tests/", StringComparison.Ordinal));
        var evidence = new CiPrEvidence(gatePlan, verifyCheckoutSuites);
        var completedChecks = new HashSet<string>(StringComparer.Ordinal);

        foreach (var job in CiJobBinding.Jobs)
        {
            if (!downloaded.TryGetValue(job, out var item)) continue;
            setStage("bound-replay");
            string? currentCheck = null;
            try
            {
                var expectedJobScope = VerificationPlan.ForCiJob(job, authoritativePlan);
                var recordedJobScope = VerificationPlan.ReadForExpectedScope(
                    $"ci {job}",
                    item.Summary.GetProperty("verification").GetProperty("plan"),
                    expectedJobScope,
                    allowSuperset: true);
                evidence.Replay(item.Dir, job, item.RunGuid, item.Summary, failed: false, token,
                    allowSupersetScope: true, expectedScope: expectedJobScope);
                setStage("collection-match");
                foreach (var id in recordedJobScope.Required.Where(VerificationPlan.RequiresTrx))
                {
                    currentCheck = id;
                    evidence.RequireComplete(job, id);
                }
                currentCheck = null;

                var counts = item.Summary.GetProperty("counts");
                var passed = counts.GetProperty("passed").GetInt32();
                var skipped = counts.GetProperty("skipped").GetInt32();
                addCounts(passed, skipped);
                completedChecks.UnionWith(recordedJobScope.Required);
                record(new { name = $"{job}: verified", runId = item.RunGuid, summarySha256 = item.Digest, passed, skipped },
                    $"`{job}` 已独立核实（`{item.RunGuid:D}`）：通过 {passed}，平台例外 {skipped}");
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                reject(ex is CiGateFailure f ? f.Code : CiGateError.InvalidEvidence, job, currentCheck);
            }
        }

        // Verify any skipped downstream jobs strictly against the authoritative main-branch enforced plan.
        setStage("coverage");
        foreach (var job in skippedJobs)
        {
            var expectedJobScope = VerificationPlan.ForCiJob(job, authoritativePlan);
            var omitted = VerificationPlan.ForScope($"ci {job}", null).Required.Except(completedChecks).ToArray();
            var exempt = isVerifiedReducedPlan && expectedJobScope == null && omitted.Length > 0 && omitted.All(id =>
                !authoritativePlan.Required.Contains(id) &&
                authoritativePlan.AllowedSkips.TryGetValue(id, out var reason) && !string.IsNullOrWhiteSpace(reason));
            if (exempt)
                record(new { name = $"{job}: exempt", omitted }, $"`{job}` 计划豁免（{authoritativePlan.Level}）：`{string.Join(", ", omitted)}`");
            else
                reject(CiGateError.UnplannedSkip, job, null);
        }

        var missingRequired = authoritativePlan.Required.Where(id => !VerificationPlan.IsSatisfiedBy(id, completedChecks)).ToArray();
        if (missingRequired.Length > 0)
        {
            record(new { name = "Unverified checks", missing = missingRequired }, $"未验证：`{string.Join(", ", missingRequired)}`");
            reject(CiGateError.MissingChecks, null, null);
        }

        // Produce trusted shadow report with real GitHub Actions timing + main-branch ShadowSourceLookup.
        // Reduced L0/L1/L2 runs intentionally skip full L3 jobs/checks, so full-run shadow comparison runs only for full L3 runs.
        setStage("shadow-sources");
        if (skippedJobs.Count == 0 && VerificationPlan.FullTestChecks.All(completedChecks.Contains) &&
            mergeBase != null && downloaded.TryGetValue("preflight", out var preflightItem) &&
            preflightItem.Summary.GetProperty("verification").TryGetProperty("shadowPlan", out var stampEl) &&
            stampEl.TryGetProperty("candidateSha256", out var candShaEl) && candShaEl.ValueKind == JsonValueKind.String &&
            ShadowIdentity.Digest(candShaEl.GetString()))
        {
            var baseShadowIdentity = new ShadowIdentity(
                mergeBase,
                pr.HeadSha,
                boundIdentity.TestedCommit,
                remoteRun.Id,
                remoteRun.Attempt,
                fullPlan.Version,
                candShaEl.GetString()!);
            var (rawShadowEvidence, _, shadowTiming, boundaries) = await loader.LoadShadowSourcesAsync(
                baseShadowIdentity, governance.MainHead, affectedModules, remoteRun, jobsResult.Items, token).ConfigureAwait(false);

            var effectiveIdentity = baseShadowIdentity;
            if (boundaries.Count > 0)
            {
                var baseCandidate = ShadowCandidate.FromFullPlan(fullPlan);
                var promoted = baseCandidate with
                {
                    Modules = baseCandidate.Modules.Select(m => boundaries.TryGetValue(m.Id, out var b) ? m with { Boundary = b } : m).ToArray(),
                };
                effectiveIdentity = baseShadowIdentity with { PlanSha256 = promoted.Fingerprint() };
            }
            var reboundEvidence = rawShadowEvidence.Select(e => e with { Identity = effectiveIdentity }).ToArray();
            var byModule = reboundEvidence.ToDictionary(e => e.Module, StringComparer.Ordinal);
            ShadowSourceLookup reboundLookup = (requestedIdentity, requestedModule) =>
                requestedIdentity == effectiveIdentity && byModule.TryGetValue(requestedModule, out var verifiedSource)
                    ? new ShadowVerifiedSources(verifiedSource, shadowTiming)
                    : null;
            Observation = evidence.Compare(failures, reboundEvidence, reboundLookup, shadowTiming, boundaries);
        }
    }

    internal string RenderCheckedVerify(PalCommandContext context, RunSummary summary, CancellationToken token)
    {
        const string header = "### 默认分支可信核验（ci-verify）\n\n";
        var res = _result;
        if (context.CommandLabel != "ci verify" || summary.Command != "ci verify" ||
            res != null && !ReferenceEquals(res.Owner, context))
            throw new CiGateFailure("Unexpected trusted verify summary owner.");

        if (summary.Status is ("failed" or "error") && summary.ExitCode == 1)
        {
            var reason = res == null ? "- 未核实：`ci-verify/executor: NotStarted`"
                : res.Verified ? "- 核验已完成，发布未成功。\n" + res.Details : res.Details;
            return header + "**未通过**\n\n" + reason + "\n";
        }

        if (res is not { Verified: true } || token.IsCancellationRequested ||
            summary.Status != "passed" || summary.ExitCode != 0 || summary.ErrorMsg != null ||
            context.SuccessStatus != "passed" || context.FailureStatusOverride != null ||
            !ReferenceEquals(summary.Steps, context.Steps) || !ReferenceEquals(summary.Counts, context.Counts) ||
            !context.Steps.SequenceEqual(res.Steps, ReferenceEqualityComparer.Instance) ||
            context.Counts.Passed != res.Passed || context.Counts.Skipped != res.Skipped ||
            context.Counts.Failed != 0 || context.Counts.Total != res.Passed + res.Skipped)
            throw new CiGateFailure("Missing or inconsistent checked trusted verify result.");

        return header + $"**可信核验通过**（通过 {res.Passed}，平台例外 {res.Skipped}）。\n\n" + res.Details + "\n";
    }
}
