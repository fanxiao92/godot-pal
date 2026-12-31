using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Pal.Build.Arch;
using Pal.Build.Cli;
using Pal.Build.Commands;
using Pal.Build.Core;
using Pal.Build.TableData;

namespace Pal.Build.Testing;

internal sealed record VerificationProcess(string Phase, int ExitCode);

internal sealed class VerificationStep(string id)
{
    public string Id { get; } = id;
    public string Status { get; set; } = "failed";
    public double DurationSec { get; set; }
    public int? ExitCode { get; set; }
    public List<VerificationProcess> Processes { get; } = [];

    public void RecordProcess(string phase, int exitCode) => Processes.Add(new(phase, exitCode));

    public string? Trx { get; set; }
    public string? TrxSha256 { get; set; }

    public static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public IReadOnlyList<VerificationCase> Cases { get; set; } = [];
    public string? Error { get; set; }
    public string? FailedPhase { get; set; }

    public string DescribeFailure()
    {
        var phase = FailedPhase == null ? Id : $"{Id}/{FailedPhase}";
        var exit = ExitCode == null ? string.Empty : $", exit {ExitCode}";
        return $"Verification failed at {phase} ({Error}{exit}); see local diagnostics.";
    }
}

internal static class VerificationExecutor
{
    internal static async Task<VerificationRun> StartScopeAsync(PalCommandContext ctx, string? godotPath, CancellationToken token) =>
        await StartScopeAsync(ctx, VerificationPlan.ForScope(ctx.CommandLabel, godotPath), token).ConfigureAwait(false);

    internal static async Task<VerificationRun> StartScopeAsync(PalCommandContext ctx, VerificationPlan scopePlan, CancellationToken token)
    {
        var commit = Path.Exists(Path.Combine(ctx.RepoRoot, ".git"))
            ? await VerificationRun.ReadHeadAsync(ctx.RepoRoot, token).ConfigureAwait(false) : null;
        ctx.Verification = new VerificationRun(commit, scopePlan);
        return ctx.Verification;
    }

    public static async Task RunScopeAsync(PalCommandContext ctx, string? godotPath, CancellationToken token)
    {
        await StartScopeAsync(ctx, godotPath, token).ConfigureAwait(false);
        await ExecuteAsync(ctx, token).ConfigureAwait(false);
        if (ctx.CommandLabel == "test check-arch")
            ctx.Io.StdOut.WriteLine("PASS check-arch: boundary, repo-hygiene (--all-docs), map, capability-ledger, and compile-time guardrails all passed.");
    }

    public static async Task ExecuteAsync(PalCommandContext ctx, CancellationToken token)
    {
        var run = ctx.Verification ?? throw new InvalidOperationException("Missing verification plan.");
        var options = run.Plan.Options;
        var solutionBuilt = false;
        foreach (var id in run.Plan.Required)
        {
            token.ThrowIfCancellationRequested();
            var step = new VerificationStep(id);
            run.Executed.Add(step);
            var start = Stopwatch.GetTimestamp();
            try
            {
                await RunCheckAsync(ctx, step, options, solutionBuilt, token).ConfigureAwait(false);
                if (id == "solution-build") solutionBuilt = true;
                if (run.TestedCommit != null && run.TestedCommit != await VerificationRun.ReadHeadAsync(ctx.RepoRoot, token).ConfigureAwait(false))
                    throw new InvalidOperationException($"Git HEAD changed during {id}; verification stopped.");
                step.Status = options.Filtered && step.Trx != null ? "filtered" : "passed";
            }
            catch (Exception ex)
            {
                if (ex is CheckProcessException process)
                {
                    step.FailedPhase = process.Phase;
                    step.ExitCode = process.ExitCode;
                }
                else if (ex is ProjectGuardrailException guardrail)
                {
                    step.FailedPhase = $"[guardrail:{guardrail.Code}]";
                }
                else if (ex is HygieneViolationException violation)
                {
                    step.FailedPhase = $"[hygiene:{violation.Code}]";
                }
                step.Error = ex.GetType().Name;
                ctx.FailureStatusOverride = "failed";
                throw;
            }
            finally
            {
                step.DurationSec = Stopwatch.GetElapsedTime(start).TotalSeconds;
            }
        }

        if (run.Executed.Any(s => s.Status == "filtered")) ctx.SuccessStatus = "filtered";
        if (run.Plan.Level == "L0")
        {
            ctx.SuccessStatus = "no-tests";
            ctx.Io.StdOut.WriteLine("NO-OP: No tests required; preflight completed.");
        }
    }

    private static async Task RunCheckAsync(PalCommandContext ctx, VerificationStep step, VerificationOptions options, bool solutionBuilt, CancellationToken token)
    {
        var id = step.Id;
        var root = ctx.RepoRoot;
        var output = ctx.Io.StdOut;
        var ci = ctx.CommandLabel.StartsWith("ci ", StringComparison.Ordinal);
        var arch = ctx.CommandLabel == "test check-arch";
        var boundJob = ci && ctx.Steps.OfType<CiJobBinding>().Any();
        // Import writes local sidecars. Establish the clean Actions identity first, then reuse the successful lint.
        if (boundJob && id is ("prepare" or "game:*"))
            await GodotCommandModule.RunGodotImportWarmupAsync(ctx, options.GodotPath, token).ConfigureAwait(false);
        var logger = ci ? ctx.Io.LoggerFactory.CreateLogger(typeof(VerificationExecutor).FullName!) : null;
        switch (id)
        {
            case "unit-boundary":
                logger?.LogInformation("CI guard: verifying project guardrails");
                if (arch) output.WriteLine("==> [check-arch 1/5] Project guardrails");
                ProjectGuardrailChecker.Verify(root, output: output);
                break;
            case "repo-hygiene":
                logger?.LogInformation("CI guard: verifying repo hygiene (--all-docs)");
                if (arch) output.WriteLine("==> [check-arch 2/5] Repo hygiene (--all-docs)");
                await RepoHygieneChecker.VerifyAsync(root, allDocs: true, output: output, cancellationToken: token, processExited: step.RecordProcess).ConfigureAwait(false);
                break;
            case "check-map":
                logger?.LogInformation("CI guard: verifying affected map self-check");
                if (arch) output.WriteLine("==> [check-arch 3/5] Affected map self-check");
                var map = await AffectedSelector.CheckMapIntegrityForComparisonAsync(root, ctx.Verification?.Plan.Changes?.Git,
                    cancellationToken: token, processExited: step.RecordProcess).ConfigureAwait(false);
                if (!map.Passed) throw new InvalidOperationException("Affected map self-check failed: " + string.Join("; ", map.Errors));
                output.WriteLine($"PASS map self-check: {map.CheckedProjects} solution projects verified.");
                break;
            case "check-ledger":
                logger?.LogInformation("CI guard: verifying capability ledger zero-drift");
                if (arch) output.WriteLine("==> [check-arch 4/5] Capability ledger zero-drift");
                await CapabilityLedgerChecker.VerifyOrUpdateAsync(root, update: false, output: output, cancellationToken: token,
                    logger: ctx.Io.LoggerFactory.CreateLogger(typeof(CapabilityLedgerChecker).FullName!), pathRedactor: ctx.Io.PathRedactor,
                    exporter: new DotnetPalExtractLedgerExporter { ProcessExited = step.RecordProcess }).ConfigureAwait(false);
                break;
            case "check-tabledata":
                logger?.LogInformation("CI guard: verifying TableData double-run determinism and zero-drift");
                await TableDataPipeline.CheckAsync(root, output: output, processExited: step.RecordProcess, pathRedactor: ctx.Io.PathRedactor, cancellationToken: token).ConfigureAwait(false);
                break;
            case "solution-build":
                TestOrchestrator.EnsureHostIsolatedFromSolutionOutput(root);
                var exit = await ProcessRunner.RunStreamingAsync("dotnet",
                    ["build", Path.Combine(root, "GodotPal.sln"), "--configuration", "Debug", "--nologo", "-v", "minimal"], root, token).ConfigureAwait(false);
                step.ExitCode = exit;
                if (exit != 0) throw new InvalidOperationException($"GodotPal.sln build failed (exit {exit}).");
                if (boundJob) ctx.Verification!.DeclaredRows = CiDeclaredRows.Capture(root, token);
                break;
            case "resource-lint":
                await TestOrchestrator.EnsureLintOnceAsync(ctx, cancellationToken: token).ConfigureAwait(false);
                break;
            case "core-unit" or "gas-unit" or "inventory-unit" or "interaction-unit" or "narrative-unit" or "tabledata-unit" or "rpg-unit" or "analyzers-unit" or "build-unit" or "solver-unit" or "extract-unit":
                if (arch) output.WriteLine("==> [check-arch 5/5] Compile-time guardrails tests & build");
                await TestOrchestrator.RunUnitTargetAsync(ctx, id[..^5], options.Filter, options.Coverage,
                    emitJunit: ci, cancellationToken: token, includeCoreAnalyzers: false, noBuild: solutionBuilt).ConfigureAwait(false);
                break;
            case "prepare" or "extract-integration" or "solver-integration":
                await TestOrchestrator.RunIntegrationTargetAsync(ctx, id.Split('-')[0], options.Filter, options.GodotPath,
                    emitJunit: ci, cancellationToken: token, noBuild: solutionBuilt && id != "prepare").ConfigureAwait(false);
                break;
            case var game when game.StartsWith("game:", StringComparison.Ordinal):
                var (categories, setFilter) = ExpandGameCheckFilter(game);
                var combinedFilter = string.IsNullOrWhiteSpace(setFilter)
                    ? options.Filter
                    : string.IsNullOrWhiteSpace(options.Filter)
                        ? setFilter
                        : $"({setFilter})&({options.Filter})";
                await TestOrchestrator.RunGameTargetAsync(ctx, categories, combinedFilter, options.GodotPath, options.IncludeRealAssets,
                    emitJunit: ci, blameHang: ci, lockOwner: ci ? "ci-game" : "test-game", cancellationToken: token).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"Unknown verification check: {id}.");
        }
    }

    internal static (string[] Categories, string? Filter) ExpandGameCheckFilter(string gameCheck)
    {
        if (gameCheck == "game:*") return ([], null);
        var tokens = gameCheck[5..].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var categories = new List<string>();
        var setIds = new List<string>();
        foreach (var token in tokens)
        {
            if (token.StartsWith("Category_", StringComparison.Ordinal) && token.Length > 9)
                categories.Add(token[9..]);
            else if (GameRegressionSets.HasGameClasses(token))
                setIds.Add(token);
            else
                categories.Add(token);
        }

        if (setIds.Count == 0)
            return ([.. categories.Distinct(StringComparer.Ordinal)], null);

        var selection = GameRegressionSets.Expand(setIds);
        var unionParts = selection.GameClasses
            .Select(type => $"FullyQualifiedName~{type}.")
            .Concat(categories.Distinct(StringComparer.Ordinal).Select(cat => $"TestCategory={cat}"))
            .ToArray();
        return ([], string.Join('|', unionParts));
    }
}
