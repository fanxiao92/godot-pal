using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Testing;

internal abstract record CiBatchIdentity(string Repository, string TestedCommit, long ActionsRunId, long Attempt, string PlanSha256);

internal sealed record CiIdentity(
    string Repository, long PullRequest, string BaseCommit, string HeadCommit, string TestedCommit,
    long ActionsRunId, long Attempt, string Action, string FullReason, string PlanSha256)
    : CiBatchIdentity(Repository, TestedCommit, ActionsRunId, Attempt, PlanSha256);

// Main is a push of one immutable tree, not a PR with invented base/head or a manual dispatch.
internal sealed record CiMainIdentity(string Repository, string EventName, string Ref, string WorkflowRef,
    string TestedCommit, long ActionsRunId, long Attempt, string PlanSha256)
    : CiBatchIdentity(Repository, TestedCommit, ActionsRunId, Attempt, PlanSha256)
{
    private const string Main = "refs/heads/main";

    // Fingerprint all four fixed scopes, including the repeated responsibilities of independent runners.
    internal static string ComputePlanDigest() => PlanDigest();

    private static string PlanDigest() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        CiJobBinding.Jobs.Select(job => VerificationPlan.ForScope($"ci {job}", null)), JsonSerializerOptions.Web)));

    internal bool Valid => !string.IsNullOrWhiteSpace(Repository) && EventName == "push" && Ref == Main &&
        WorkflowRef == $"{Repository}/.github/workflows/ci.yml@{Main}" && TestedCommit is { Length: 40 } &&
        TestedCommit.All(char.IsAsciiHexDigitLower) && TestedCommit.Any(c => c != '0') && ActionsRunId > 0 && Attempt > 0 &&
        PlanSha256 == PlanDigest();

    internal static async Task<CiMainIdentity> CreateAsync(string root, CancellationToken token)
    {
        try
        {
            var identity = new CiMainIdentity(CiGatePlan.EnvironmentValue("GITHUB_REPOSITORY"),
                CiGatePlan.EnvironmentValue("GITHUB_EVENT_NAME"), CiGatePlan.EnvironmentValue("GITHUB_REF"),
                CiGatePlan.EnvironmentValue("GITHUB_WORKFLOW_REF"), CiGatePlan.EnvironmentValue("GITHUB_SHA"),
                CiGatePlan.PositiveNumber("GITHUB_RUN_ID"), CiGatePlan.PositiveNumber("GITHUB_RUN_ATTEMPT"), PlanDigest());
            using var document = JsonDocument.Parse(File.ReadAllBytes(CiGatePlan.EnvironmentValue("GITHUB_EVENT_PATH")),
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            var payload = document.RootElement;
            if (!identity.Valid || payload.GetProperty("ref").GetString() != Main || payload.GetProperty("deleted").GetBoolean() ||
                payload.GetProperty("repository").GetProperty("full_name").GetString() != identity.Repository ||
                payload.GetProperty("after").GetString() != identity.TestedCommit ||
                CiGatePlan.EnvironmentValue("GITHUB_WORKFLOW_SHA") != identity.TestedCommit)
                throw new CiGateFailure("Main push and workflow disagree.");
            await CiGatePlan.RequireCleanAsync(root, token).ConfigureAwait(false);
            return identity;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            throw new CiGateFailure("Cannot establish clean main push identity.", CiGateError.UntrustedCheckout);
        }
    }
}

internal sealed record CiGatePlan(CiIdentity Identity, VerificationPlan Plan)
{
    internal static string EnvironmentValue(string name) => PalEnvironment.Get(name) is { Length: > 0 } value
        ? value : throw new CiGateFailure($"Missing Actions input: {name}.");

    internal static long PositiveNumber(string name) =>
        long.TryParse(EnvironmentValue(name), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number : throw new CiGateFailure($"Invalid Actions input: {name}.");

    private static string Commit(string? value) => value is { Length: 40 } && value.All(char.IsAsciiHexDigitLower) && value.Any(c => c != '0')
        ? value : throw new CiGateFailure("Invalid PR commit identity.");

    internal static async Task RequireCleanAsync(string root, CancellationToken token)
    {
        var status = await ProcessRunner.RunCaptureAsync("git", ["status", "--porcelain", "--untracked-files=normal"], root, token).ConfigureAwait(false);
        if (status.ExitCode != 0 || status.StdOut.Length != 0)
            throw new CiGateFailure("The Actions checkout is dirty or its state is unknown.");
    }

    internal static async Task<CiGatePlan> CreateAsync(string root, string job, CancellationToken token)
    {
        var stage = CiGateError.ActionsContext;
        try
        {
            var repository = EnvironmentValue("GITHUB_REPOSITORY");
            var reference = EnvironmentValue("GITHUB_REF");
            var tested = Commit(EnvironmentValue("GITHUB_SHA"));
            if (EnvironmentValue("GITHUB_ACTIONS") != "true" || EnvironmentValue("GITHUB_EVENT_NAME") != "pull_request" ||
                EnvironmentValue("GITHUB_JOB") != job || Path.GetRelativePath(EnvironmentValue("GITHUB_WORKSPACE"), root) != "." ||
                EnvironmentValue("GITHUB_WORKFLOW_REF") != $"{repository}/.github/workflows/ci.yml@{reference}" ||
                EnvironmentValue("GITHUB_WORKFLOW_SHA") != tested)
                throw new CiGateFailure("Expected the CI workflow for the current PR merge checkout.");

            stage = CiGateError.PullRequestEvent;
            using var document = JsonDocument.Parse(File.ReadAllBytes(EnvironmentValue("GITHUB_EVENT_PATH")),
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            var payload = document.RootElement;
            var number = payload.GetProperty("number").GetInt64();
            var action = payload.GetProperty("action").GetString();
            var pr = payload.GetProperty("pull_request");
            if (action is not ("opened" or "synchronize" or "reopened" or "ready_for_review" or "labeled" or "unlabeled") ||
                number < 1 || reference != $"refs/pull/{number}/merge" ||
                payload.GetProperty("repository").GetProperty("full_name").GetString() != repository)
                throw new CiGateFailure("PR event, repository or merge ref mismatch.");
            var baseCommit = Commit(pr.GetProperty("base").GetProperty("sha").GetString());
            var headCommit = Commit(pr.GetProperty("head").GetProperty("sha").GetString());
            var full = action == "labeled" && payload.GetProperty("label").GetProperty("name").GetString() == "ci:full" ||
                pr.GetProperty("labels").EnumerateArray().Any(label => label.GetProperty("name").GetString() == "ci:full");

            stage = CiGateError.UntrustedCheckout;
            var parents = await ProcessRunner.RunCaptureAsync("git", ["show", "-s", "--format=%P", "HEAD"], root, token).ConfigureAwait(false);
            if (parents.ExitCode != 0 || parents.StdOut.Trim() != $"{baseCommit} {headCommit}")
                throw new CiGateFailure("Git HEAD parents disagree with PR base/head or are unavailable.");
            await RequireCleanAsync(root, token).ConfigureAwait(false);

            // L0 documentation-only fast path and base-admitted L1/L2 fast paths are eligible only when ci:full is absent,
            // action is not unlabeled (preserving monotone ci:full history), and Git comparison + affected-map are trusted.
            // Base-branch recovery ledger is read strictly from baseCommit (never from the PR working tree);
            // authoritative approval, open-miss, and hold verification always runs in default-branch ci-verify.
            stage = CiGateError.InvalidPlan;
            var forceFull = full || action == "unlabeled";
            var run = await VerificationRun.PlanAsync(root, baseCommit, forceFull, new(true, null, false, null), token).ConfigureAwait(false);
            var isL0FastPath = !forceFull &&
                run.Plan.Level == "L0" &&
                run.Plan.Changes is { MapVersion: 2, Mode: "no-op", CandidateLevel: "L0", UnmatchedFiles.Count: 0, MandatoryReasons.Length: 0, Targets.Count: 0, Modules.Length: 0, Git.Trusted: true };
            var activePlan = run.Plan;
            var isAdmittedFastPath = false;
            if (!forceFull && !isL0FastPath &&
                run.Plan.Changes is { MapVersion: 2, CandidateLevel: "L1" or "L2", UnmatchedFiles.Count: 0, Git.Trusted: true } candidateChanges &&
                candidateChanges.Modules.Length > 0)
            {
                var baseAdmitted = await CiTrustedGovernanceLoader.TryReadBaseAdmittedModulesAsync(root, baseCommit, token).ConfigureAwait(false);
                var admittedPlan = VerificationPlan.FromAdmittedCandidate(run.Plan, baseAdmitted);
                if (admittedPlan.Level is ("L1" or "L2"))
                {
                    activePlan = admittedPlan;
                    isAdmittedFastPath = true;
                }
            }
            if (!isL0FastPath && !isAdmittedFastPath && activePlan.Level != "L3")
            {
                run = await VerificationRun.PlanAsync(root, baseCommit, true, new(true, null, false, null), token).ConfigureAwait(false);
                activePlan = run.Plan;
            }

            if (run.TestedCommit != tested || activePlan.Version != 2 ||
                activePlan.Changes is not { MapVersion: 2, Git: { Source: "pull_request" } git } ||
                git.BaseTip != baseCommit || git.PullRequestHead != headCommit || git.TestedCommit != tested ||
                activePlan.BaseCommit != git.MergeBase || git.Trusted && git.MergeBase == null ||
                activePlan.Options.Filtered || activePlan.Options.IncludeRealAssets ||
                (isL0FastPath ? activePlan.Level != "L0" || activePlan.AllowedSkips.Count == 0
                    : isAdmittedFastPath ? activePlan.Level is not ("L1" or "L2") || activePlan.AllowedSkips.Count == 0
                    : activePlan.Level != "L3" || activePlan.AllowedSkips.Count != 0))
                throw new CiGateFailure("Expected a valid public L0, admitted L1/L2, or L3 plan for this PR merge commit.");
            var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(activePlan, JsonSerializerOptions.Web)));
            var fullReason = full ? "ci:full"
                : isL0FastPath ? "l0-docs-fast-path"
                : isAdmittedFastPath ? (activePlan.Level == "L1" ? "admitted-l1" : "admitted-l2")
                : "observation-no-trusted-history";
            var identity = new CiIdentity(repository, number, baseCommit, headCommit, tested,
                PositiveNumber("GITHUB_RUN_ID"), PositiveNumber("GITHUB_RUN_ATTEMPT"), action,
                fullReason, digest);
            return new(identity, activePlan);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new CiGateFailure($"Cannot establish PR verification: {stage}.", stage);
        }
    }
}

// Part of the same run-summary as the executed scope; Actions outputs pin the final bytes independently of the download.
internal sealed record CiJobBinding([property: JsonPropertyName("ciBinding")] JsonElement Value)
{
    internal static IReadOnlyList<string> Jobs { get; } = ["preflight", "dotnet", "prepare", "game"];
    internal const string MainStep = "Main verification identity";
    internal const string PrStep = "PR verification identity";

    [JsonPropertyName("name")]
    public string Name => Value.GetProperty("identity").TryGetProperty("eventName", out _) ? MainStep : PrStep;

    internal static CiJobBinding Create(CiMainIdentity identity, string job, Guid runId) =>
        new(JsonSerializer.SerializeToElement(new { version = 1, identity, job, runId }, JsonSerializerOptions.Web));

    internal static CiJobBinding Create(CiIdentity identity, string job, Guid runId) =>
        new(JsonSerializer.SerializeToElement(new { version = 1, identity, job, runId }, JsonSerializerOptions.Web));

    private static string? BoundJob(PalCommandContext context)
    {
        // Local commands, dispatch and isolated CLI fixtures must not inherit the enclosing job's authority.
        var job = PalEnvironment.Get("GITHUB_JOB");
        var workspace = PalEnvironment.Get("GITHUB_WORKSPACE");
        return PalEnvironment.Get("GITHUB_ACTIONS") == "true" &&
            PalEnvironment.Get("GITHUB_EVENT_NAME") is ("pull_request" or "push") &&
            job != null && Jobs.Contains(job) && context.CommandLabel == $"ci {job}" && !string.IsNullOrEmpty(workspace) &&
            Path.GetRelativePath(workspace, context.RepoRoot) == "." ? job : null;
    }

    internal static async Task RunScopeAsync(PalCommandContext context, string? godotPath, CancellationToken token)
    {
        var job = BoundJob(context);
        if (job == null)
        {
            await VerificationExecutor.RunScopeAsync(context, godotPath, token).ConfigureAwait(false);
            return;
        }

        // Bind the run, not its outcome. A failed check keeps its provenance but cannot get a passing receipt.
        if (CiGatePlan.EnvironmentValue("GITHUB_EVENT_NAME") == "push")
        {
            var run = await VerificationExecutor.StartScopeAsync(context, godotPath, token).ConfigureAwait(false);
            var main = await CiMainIdentity.CreateAsync(context.RepoRoot, token).ConfigureAwait(false);
            if (run.TestedCommit != main.TestedCommit) throw new CiGateFailure("Main checkout disagrees with the push.");
            context.Steps.Add(Create(main, job, run.RunId));
        }
        else
        {
            var plan = await CiGatePlan.CreateAsync(context.RepoRoot, job, token).ConfigureAwait(false);
            var jobScope = VerificationPlan.ForCiJob(job, plan.Plan, godotPath)
                ?? throw new CiGateFailure($"CI job '{job}' is exempt under the active {plan.Plan.Level} plan.");
            var run = await VerificationExecutor.StartScopeAsync(context, jobScope, token).ConfigureAwait(false);
            if (run.TestedCommit != plan.Identity.TestedCommit) throw new CiGateFailure("Job verification and PR checkout disagree.");
            run.ActivePrPlan = plan.Plan;
            context.Steps.Add(Create(plan.Identity, job, run.RunId));
            if (job == "preflight") run.ShadowPlan = ShadowPlanStamp.Capture(plan.Plan);
        }
        await VerificationExecutor.ExecuteAsync(context, token).ConfigureAwait(false);
    }

    internal void RequireIdentity(JsonElement summary, string command, Guid runId, string? testedCommit)
    {
        var verification = summary.GetProperty("verification");
        var steps = summary.GetProperty("steps");
        var binding = steps.EnumerateArray().Single(step => step.TryGetProperty("ciBinding", out _));
        if (!steps[0].TryGetProperty("ciBinding", out _) || summary.GetProperty("command").GetString() != command ||
            summary.TryGetProperty("testScope", out _) || summary.TryGetProperty("nativeExitCode", out _) ||
            summary.TryGetProperty("e2e", out _) ||
            verification.GetProperty("runId").GetGuid() != runId || verification.GetProperty("testedCommit").GetString() != testedCommit ||
            !JsonElement.DeepEquals(binding, JsonSerializer.SerializeToElement(this)))
            throw new CiGateFailure("Public summary does not match this CI execution.");
    }

    // Offline replay checks internal consistency only. Neither this payload nor a report can issue a trusted green.
    internal static CiBatchIdentity? ReadRecorded(JsonElement summary, out string job, bool allowSupersetScope = false,
        VerificationPlan? expectedScope = null, bool allowReducedPrScope = false)
    {
        job = "";
        if (!summary.TryGetProperty("steps", out var steps)) return null;
        var row = steps.EnumerateArray().SingleOrDefault(s => s.TryGetProperty("ciBinding", out _));
        if (row.ValueKind == JsonValueKind.Undefined) return null;
        var binding = row.GetProperty("ciBinding");
        job = binding.GetProperty("job").GetString() ?? "";
        var runId = binding.GetProperty("runId").GetGuid();
        var command = $"ci {job}";
        if (!Jobs.Contains(job) || runId == Guid.Empty)
            throw new CiGateFailure("Unexpected bound CI scope.");
        var recordedPlan = summary.GetProperty("verification").GetProperty("plan");
        if (expectedScope != null || allowReducedPrScope)
        {
            try { VerificationPlan.ReadForExpectedScope(command, recordedPlan, expectedScope, allowSuperset: allowSupersetScope || allowReducedPrScope); }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                throw new CiGateFailure("Unexpected bound CI scope.");
            }
        }
        else if (allowSupersetScope)
        {
            try { VerificationPlan.ReadForSupersetReplay(command, recordedPlan); }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                throw new CiGateFailure("Unexpected bound CI scope.");
            }
        }
        else if (!JsonElement.DeepEquals(recordedPlan,
                JsonSerializer.SerializeToElement(VerificationPlan.ForScope(command, null), JsonSerializerOptions.Web)))
        {
            throw new CiGateFailure("Unexpected bound CI scope.");
        }

        var value = binding.GetProperty("identity");
        if (value.TryGetProperty("eventName", out _))
        {
            var main = value.Deserialize<CiMainIdentity>(JsonSerializerOptions.Web);
            if (main == null || !main.Valid) throw new CiGateFailure("Invalid main identity.");
            Create(main, job, runId).RequireIdentity(summary, command, runId, main.TestedCommit);
            return main;
        }
        var pr = value.Deserialize<CiIdentity>(JsonSerializerOptions.Web);
        if (pr == null || pr.PullRequest <= 0 || pr.ActionsRunId <= 0 || pr.Attempt <= 0 || string.IsNullOrWhiteSpace(pr.Repository) ||
            pr.Action is not ("opened" or "synchronize" or "reopened" or "ready_for_review" or "labeled" or "unlabeled") ||
            pr.FullReason is not ("ci:full" or "observation-no-trusted-history" or "l0-docs-fast-path" or "admitted-l1" or "admitted-l2") || !ShadowIdentity.Digest(pr.PlanSha256) ||
            !ShadowIdentity.Digest(pr.BaseCommit, 40) || !ShadowIdentity.Digest(pr.HeadCommit, 40) || !ShadowIdentity.Digest(pr.TestedCommit, 40))
            throw new CiGateFailure("Invalid PR identity.");
        Create(pr, job, runId).RequireIdentity(summary, command, runId, pr.TestedCommit);
        return pr;
    }

    internal static void RequirePassed(JsonElement summary)
    {
        if (summary.GetProperty("status").GetString() != "passed" || summary.GetProperty("exitCode").GetInt32() != 0 ||
            summary.GetProperty("errorMsg").ValueKind != JsonValueKind.Null)
            throw new CiGateFailure("CI execution did not pass cleanly.");
    }

    // Bind the final public bytes before the upload allowlist is committed. Neither alone proves upload success.
    internal static void Publish(PalCommandContext context, RunSummary summary)
    {
        if (summary.ExitCode != 0) return;
        try
        {
            var job = BoundJob(context);
            var binding = context.Steps.OfType<CiJobBinding>().SingleOrDefault();
            if (job == null && binding == null) return;
            if (job == null || binding == null || binding.Value.GetProperty("job").GetString() != job)
                throw new CiGateFailure("Missing or mismatched Actions binding.");
            var run = context.Verification ?? throw new CiGateFailure("Missing bound verification run.");
            var directory = new DirectoryInfo(Path.Combine(context.ArtifactsDir, "public"));
            var file = new FileInfo(Path.Combine(directory.FullName, "run-summary.json"));
            if (summary.Status != "passed" || summary.ErrorMsg != null || !directory.Exists || directory.LinkTarget != null ||
                !file.Exists || file.LinkTarget != null)
                throw new CiGateFailure("Missing final public CI summary.");
            var bytes = File.ReadAllBytes(file.FullName);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            binding.RequireIdentity(document.RootElement, context.CommandLabel, run.RunId, run.TestedCommit);
            RequirePassed(document.RootElement);
            var digest = Convert.ToHexString(SHA256.HashData(bytes));
            var extra = "";
            if (job == "preflight")
            {
                var identity = binding.Value.GetProperty("identity");
                if (!identity.TryGetProperty("eventName", out _) && run.ActivePrPlan is { } activePlan)
                {
                    var fastPath = activePlan.Level switch
                    {
                        "L0" => "l0",
                        "L1" => "l1",
                        "L2" => "l2",
                        _ => "",
                    };
                    var runDotnet = VerificationPlan.ForCiJob("dotnet", activePlan) != null ? "true" : "false";
                    var runPrepare = VerificationPlan.ForCiJob("prepare", activePlan) != null ? "true" : "false";
                    var runGame = VerificationPlan.ForCiJob("game", activePlan) != null ? "true" : "false";
                    extra = (fastPath.Length > 0 ? $"ci_fast_path={fastPath}\n" : "") +
                        $"ci_run_dotnet={runDotnet}\nci_run_prepare={runPrepare}\nci_run_game={runGame}\n";
                }
            }
            File.AppendAllText(CiGatePlan.EnvironmentValue("GITHUB_OUTPUT"),
                $"ci_run_id={run.RunId:D}\nci_summary_sha256={digest}\n{extra}");
        }
        catch (Exception)
        {
            // The public publisher owns withdrawal and the single failure write, even after a partial output append.
            throw new CiGateFailure("CI Actions receipt publication failed.");
        }
    }
}
