using System.Security.Cryptography;
using System.Text.Json;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Testing;

internal enum CiGateError
{
    InvalidEvidence, ActionsContext, PullRequestEvent, UntrustedCheckout, InvalidPlan, Cancelled,
    UpstreamFailed, UpstreamCancelled, UnplannedSkip, MissingChecks, MissingCollectionProof,
    MissingRow, AmbiguousRow, CollectionMismatch, UnsupportedSkip, ZeroCases,
    StalePullRequestHead, SupersededRun, MonotoneFullRequired, RecoveryBlocked, RecoveryTrustUnknown,
}

internal sealed class CiGateFailure(string message, CiGateError code = CiGateError.InvalidEvidence) : InvalidOperationException(message)
{
    internal CiGateError Code => code;
}

internal sealed class CiGate
{
    private readonly HashSet<Guid> runIds = [];
    internal ShadowReport? Observation { get; private set; }
    private sealed record GateResult(PalCommandContext Owner, object[] Steps, int Passed, int Skipped, bool Verified, string Details);
    private GateResult? result;

    internal async Task RunAsync(PalCommandContext context, string? from, CancellationToken token)
    {
        var reportOnly = context.CommandLabel == "ci shadow";
        var failures = new List<string>();
        var steps = new List<object>();
        var details = new List<string>();
        string[] required = [];
        var completed = new HashSet<string>(StringComparer.Ordinal);
        var verifiedPassed = 0;
        var verifiedSkipped = 0;
        var verified = false;

        // Snapshot each generated step, including nested arrays. The executor shares the list and counts with its summary.
        void Record(object step, string detail)
        {
            object snapshot = JsonSerializer.SerializeToElement(step);
            steps.Add(snapshot);
            context.Steps.Add(snapshot);
            details.Add("- " + detail);
        }

        var stage = "actions-inputs";
        static CiGateError Code(Exception error) => error switch
        {
            OperationCanceledException => CiGateError.Cancelled,
            CiGateFailure failure when Enum.IsDefined(failure.Code) => failure.Code,
            _ => CiGateError.InvalidEvidence,
        };

        // Only local stages, job/scope identifiers and closed error codes enter the public report.
        void Reject(CiGateError code, string? job = null, string? check = null)
        {
            var errorCode = code.ToString();
            var name = $"{job ?? "ci-gate"}: not verified";
            var diagnostic = $"{job ?? "ci-gate"}/{stage}{(check == null ? "" : "/" + check)}: {errorCode}";
            Record(new { name, job, check, stage, errorCode }, $"未核实：`{diagnostic}`");
            failures.Add(diagnostic);
        }

        void ReportMissingChecks()
        {
            var missing = required.Where(id => !VerificationPlan.IsSatisfiedBy(id, completed)).ToArray();
            if (missing.Length == 0) return;
            stage = "coverage";
            Record(new { name = "Unverified checks", missing }, $"未验证：`{string.Join(", ", missing)}`");
            Reject(CiGateError.MissingChecks);
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (CiGatePlan.EnvironmentValue("PAL_CI_CANCELLED") != "false")
                throw new CiGateFailure("Workflow cancelled or cancellation state unknown.", CiGateError.Cancelled);
            stage = "plan";
            var plan = await CiGatePlan.CreateAsync(context.RepoRoot, reportOnly ? "ci-shadow" : "ci-gate", token).ConfigureAwait(false);
            var evidence = new CiPrEvidence(plan);
            var identity = plan.Identity;
            required = plan.Plan.Required.ToArray();
            var independent = plan.Plan.Independent;
            Record(new
            {
                name = $"Observation: {plan.Plan.Level} ({identity.FullReason}) at {identity.TestedCommit}",
                identity = JsonSerializer.SerializeToElement(identity, JsonSerializerOptions.Web),
                required, allowedSkips = plan.Plan.AllowedSkips, independent,
            }, $"PR #{identity.PullRequest} · Actions `{identity.ActionsRunId}/{identity.Attempt}` · `{plan.Plan.Level}`（`{identity.FullReason}`）\n" +
                $"- Base `{identity.BaseCommit}` · Head `{identity.HeadCommit}` · 受测 `{identity.TestedCommit}`\n" +
                $"- 比较祖先 `{plan.Plan.BaseCommit ?? "不可用"}` · {(plan.Plan.Level == "L0" ? "L0 纯文档快车道" : plan.Plan.Level is ("L1" or "L2") ? $"{plan.Plan.Level} 准入分级验证（`{identity.FullReason}`）" : "本轮仍全量")}\n" +
                $"- 计划 `{identity.PlanSha256}` · 必跑：`{string.Join(", ", required)}`\n" +
                $"- 独立验收（本门禁不证明）：`{string.Join(", ", independent)}`");
            stage = "needs";
            using var needs = JsonDocument.Parse(CiGatePlan.EnvironmentValue("PAL_CI_NEEDS"), new JsonDocumentOptions { AllowDuplicateProperties = false });
            stage = "download-directory";
            var input = InputDirectory(from, context.ArtifactsDir);
            var skipped = new List<string>();
            foreach (var job in CiJobBinding.Jobs)
            {
                stage = "upstream";
                string? check = null;
                try
                {
                    token.ThrowIfCancellationRequested();
                    var expectedScope = VerificationPlan.ForCiJob(job, plan.Plan);
                    var scope = expectedScope ?? VerificationPlan.ForScope($"ci {job}", null);
                    var upstream = needs.RootElement.GetProperty(job);
                    var state = upstream.GetProperty("result").GetString();
                    if (state == "skipped" && job != "preflight")
                    {
                        if (reportOnly) Reject(CiGateError.UnplannedSkip, job);
                        else skipped.Add(job);
                        continue;
                    }
                    var directory = Path.Combine(input, $"ci-{job}-{identity.ActionsRunId}-{identity.Attempt}");
                    if (state != "success")
                    {
                        Reject(state switch
                        {
                            "failure" => CiGateError.UpstreamFailed, "cancelled" => CiGateError.UpstreamCancelled,
                            "skipped" => CiGateError.UnplannedSkip, _ => CiGateError.InvalidEvidence,
                        }, job);
                        // A failed upload, setup abort or cancellation is not evidence of a test failure.
                        if (state == "failure" && upstream.TryGetProperty("outputs", out var failedOutputs) &&
                            failedOutputs.TryGetProperty("ci_failure_sha256", out var receipt) && receipt.GetString() is { Length: > 0 } failureDigest)
                        {
                            stage = "failure-receipt";
                            var failed = ReadEnvelope(directory, failureDigest, identity, scope, job, out var failedRun);
                            if (failed.GetProperty("status").GetString() is not ("failed" or "error") || failed.GetProperty("exitCode").GetInt32() != 1 ||
                                string.IsNullOrWhiteSpace(failed.GetProperty("errorMsg").GetString()))
                                throw new CiGateFailure("Failed job and diagnostic receipt disagree.");
                            Record(new { name = $"{job}: diagnostic only", runId = failedRun, failureSha256 = failureDigest },
                                $"`{job}` 失败摘要已关联本次运行 `{failedRun:D}`，指纹仅供定位，不计入通过。");
                            if (reportOnly)
                            {
                                stage = "failure-replay";
                                if (failedOutputs.TryGetProperty("ci_summary_sha256", out var success) && !string.IsNullOrEmpty(success.GetString()) ||
                                    failedOutputs.TryGetProperty("ci_run_id", out var successfulRun) && !string.IsNullOrEmpty(successfulRun.GetString()))
                                    throw new CiGateFailure("Conflicting success and failure receipts.");
                                evidence.Replay(directory, job, failedRun, failed, true, token, shadowOnly: true, expectedScope: scope);
                            }
                        }
                        continue;
                    }
                    stage = "artifact-receipt";
                    var outputs = upstream.GetProperty("outputs");
                    var summary = ReadEnvelope(directory, outputs.GetProperty("ci_summary_sha256").GetString(), identity, scope, job, out var runId);
                    if (runId.ToString("D") != outputs.GetProperty("ci_run_id").GetString() ||
                        outputs.TryGetProperty("ci_failure_sha256", out var conflicting) && !string.IsNullOrEmpty(conflicting.GetString()))
                        throw new CiGateFailure("Missing or contradictory success receipt.");
                    CiJobBinding.RequirePassed(summary);
                    stage = "bound-replay";
                    evidence.Replay(directory, job, runId, summary, false, token, shadowOnly: reportOnly, expectedScope: scope);
                    stage = "collection-match";
                    foreach (var id in scope.Required.Where(VerificationPlan.RequiresTrx))
                    {
                        check = id;
                        try { evidence.RequireComplete(job, id); }
                        catch (CiGateFailure ex) when (reportOnly) { Reject(ex.Code, job, id); }
                    }
                    if (reportOnly) continue; // A preview can explain every gap but never credits a check or a gate.
                    check = null;
                    // Replay also checks all non-test steps and the final totals. Only now credit the job.
                    stage = "job-totals";
                    var counts = summary.GetProperty("counts");
                    var passed = counts.GetProperty("passed").GetInt32();
                    var platformSkips = counts.GetProperty("skipped").GetInt32();
                    var total = checked(verifiedPassed + verifiedSkipped + counts.GetProperty("total").GetInt32());
                    Record(new
                    {
                        name = $"{job}: verified", runId, summarySha256 = outputs.GetProperty("ci_summary_sha256").GetString(),
                        checks = scope.Required, passed, skipped = platformSkips,
                    }, $"`{job}` 已核实（`{runId:D}`）：`{string.Join(", ", scope.Required)}`；通过 {passed}，平台例外 {platformSkips}");
                    completed.UnionWith(scope.Required);
                    verifiedPassed += passed;
                    verifiedSkipped += platformSkips;
                    context.Counts.Passed = verifiedPassed;
                    context.Counts.Skipped = verifiedSkipped;
                    context.Counts.Total = total;
                }
                catch (Exception ex)
                {
                    if (ex is OperationCanceledException) throw;
                    Reject(Code(ex), job, check);
                }
            }

            async Task CheckFinalCheckoutAsync()
            {
                stage = "final-checkout";
                token.ThrowIfCancellationRequested();
                // Neither aggregate imports resources or runs tests. A dirty tree can change suite ownership without moving HEAD.
                await CiGatePlan.RequireCleanAsync(context.RepoRoot, token).ConfigureAwait(false);
                if (await VerificationRun.ReadHeadAsync(context.RepoRoot, token).ConfigureAwait(false) != identity.TestedCommit)
                    throw new CiGateFailure("Final checkout mismatch.", CiGateError.UntrustedCheckout);
                token.ThrowIfCancellationRequested();
            }

            if (reportOnly)
            {
                await CheckFinalCheckoutAsync().ConfigureAwait(false);
                Observation = evidence.Compare(failures);
                token.ThrowIfCancellationRequested();
                context.SuccessStatus = "preview";
                return;
            }
            stage = "coverage";
            foreach (var job in skipped)
            {
                // Shared checks (preflight, resource lint) may already have been proved by a different required job.
                var expectedJobScope = VerificationPlan.ForCiJob(job, plan.Plan);
                var omitted = VerificationPlan.ForScope($"ci {job}", null).Required.Except(completed).ToArray();
                var exempt = expectedJobScope == null && omitted.Length > 0 && omitted.All(id => !required.Contains(id) &&
                    plan.Plan.AllowedSkips.TryGetValue(id, out var reason) && !string.IsNullOrWhiteSpace(reason));
                if (!exempt) Reject(CiGateError.UnplannedSkip, job);
                else Record(new { name = $"{job}: exempt", omitted }, $"`{job}` 计划豁免：`{string.Join(", ", omitted)}`");
            }
            ReportMissingChecks();
            if (failures.Count == 0)
            {
                await CheckFinalCheckoutAsync().ConfigureAwait(false);
                verified = true;
            }
        }
        catch (Exception ex)
        {
            Reject(Code(ex));
            ReportMissingChecks();
        }
        if (reportOnly) Observation = ShadowReport.PlanFailed(null, stage == "plan" ? ShadowPlanningStage.Plan : ShadowPlanningStage.Unknown,
            diagnostics: failures);
        result = new(context, steps.ToArray(), verifiedPassed, verifiedSkipped, verified, string.Join("\n", details));
        if (failures.Count != 0)
        {
            context.FailureStatusOverride = "failed";
            throw new CiGateFailure(string.Join("; ", failures));
        }
    }

    // Called inside the publisher's withdrawal boundary. Do not read files, replay checks, or render mutable step text here.
    internal string RenderCheckedGate(PalCommandContext context, RunSummary summary, CancellationToken token)
    {
        const string header = "### PR 观察门禁（ci-gate）\n\n";
        var evidence = result;
        if (context.CommandLabel != "ci gate" || summary.Command != "ci gate" ||
            evidence != null && !ReferenceEquals(evidence.Owner, context))
            throw new CiGateFailure("Unexpected gate summary owner.");

        if (summary.Status is ("failed" or "error") && summary.ExitCode == 1)
        {
            // The executor can reject output reuse before RunAsync, or the publisher can withdraw a checked result.
            var reason = evidence == null ? "- 未核实：`ci-gate/executor: NotStarted`"
                : evidence.Verified ? "- 核验已完成，发布未成功。\n" + evidence.Details : evidence.Details;
            return header + "**未通过**\n\n" + reason + "\n";
        }

        if (evidence is not { Verified: true } || token.IsCancellationRequested ||
            summary.Status != "passed" || summary.ExitCode != 0 || summary.ErrorMsg != null ||
            context.SuccessStatus != "passed" || context.FailureStatusOverride != null ||
            !ReferenceEquals(summary.Steps, context.Steps) || !ReferenceEquals(summary.Counts, context.Counts) ||
            !context.Steps.SequenceEqual(evidence.Steps, ReferenceEqualityComparer.Instance) ||
            context.Counts.Passed != evidence.Passed || context.Counts.Skipped != evidence.Skipped ||
            context.Counts.Failed != 0 || context.Counts.Total != evidence.Passed + evidence.Skipped ||
            context.Verification != null || summary.Verification != null || context.TestScope != null || summary.TestScope != null ||
            context.TrxFiles.Count != 0 || summary.TrxFiles is not { Count: 0 } || summary.NativeExitCode != null ||
            context.Coverage.Count != 0 || summary.Coverage is not { Count: 0 } ||
            context.CoverageFiles.Count != 0 || summary.CoverageFiles is not { Count: 0 } || context.E2E != null || summary.E2E != null)
            throw new CiGateFailure("Missing or inconsistent checked gate result.");

        return header + $"**上游证据核验通过**（通过 {evidence.Passed}，平台例外 {evidence.Skipped}）。发布结果以 Job 最终状态为准。\n\n" +
            evidence.Details + "\n";
    }

    private static string InputDirectory(string? from, string output)
    {
        if (string.IsNullOrWhiteSpace(from) || !Path.IsPathFullyQualified(from))
            throw new CiGateFailure("ci gate requires --from <absolute Actions download directory>.");
        var directory = new DirectoryInfo(from);
        if (directory.Parent == null || Path.GetRelativePath(CiGatePlan.EnvironmentValue("RUNNER_TEMP"), directory.Parent.FullName) != "." ||
            directory.Exists && directory.LinkTarget != null)
            throw new CiGateFailure("Expected an isolated download directory directly under RUNNER_TEMP.");
        static bool Contains(string parent, string child)
        {
            var relative = Path.GetRelativePath(parent, child);
            return !Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..";
        }
        if (Contains(directory.FullName, output) || Contains(output, directory.FullName))
            throw new CiGateFailure("CI input and output must be disjoint.");
        return directory.FullName;
    }

    // Provenance and fixed scope only. Never infer the outcome from a matching digest.
    private JsonElement ReadEnvelope(string directory, string? digest, CiIdentity identity, VerificationPlan scope, string job, out Guid runId)
    {
        var path = Path.Combine(directory, "run-summary.json");
        if (!File.Exists(path)) throw new CiGateFailure("Missing run-summary.json.");
        if (new DirectoryInfo(directory).LinkTarget != null || new FileInfo(path).LinkTarget != null)
            throw new CiGateFailure("Linked evidence is not allowed.");
        var bytes = File.ReadAllBytes(path);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != digest)
            throw new CiGateFailure("Summary digest disagrees with this job's Actions output.");
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var summary = document.RootElement;
        var verification = summary.GetProperty("verification");
        runId = verification.GetProperty("runId").GetGuid();
        if (runId == Guid.Empty || !runIds.Add(runId)) throw new CiGateFailure("Missing or duplicate verification runId.");
        CiJobBinding.Create(identity, job, runId).RequireIdentity(summary, scope.Scope, runId, identity.TestedCommit);
        if (!JsonElement.DeepEquals(verification.GetProperty("plan"), JsonSerializer.SerializeToElement(scope, JsonSerializerOptions.Web)))
            throw new CiGateFailure("Verification scope plan mismatch.");

        var trx = new DirectoryInfo(Path.Combine(directory, "trx"));
        if (trx.Exists && (trx.LinkTarget != null || trx.EnumerateFileSystemInfos().Any(file => file.LinkTarget != null)))
            throw new CiGateFailure("Linked TRX evidence is not allowed.");
        return summary.Clone();
    }
}
