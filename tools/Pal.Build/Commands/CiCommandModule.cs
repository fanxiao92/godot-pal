using System.CommandLine;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Pal.Build.Arch;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Testing;

namespace Pal.Build.Commands;

public sealed class CiCommandModule : IPalCommandModule
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var ciCommand = new Command("ci", "Run CI verification jobs with JUnit XML and Markdown summary emission.");

        RegisterCiDotnet(ciCommand, executor);
        RegisterCiPrepare(ciCommand, executor);
        RegisterCiGame(ciCommand, executor);

        rootCommand.Subcommands.Add(ciCommand);
    }

    private static void RegisterCiDotnet(Command ciCommand, PalCommandExecutor executor)
    {
        var cmd = new Command("dotnet", "[T1/T2 Job 1] LFS pointer guard, unit boundary, repo hygiene, map self-check, ledger, unit (--coverage), and pure-.NET integration.");
        cmd.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "ci dotnet",
            async (ctx, token) =>
            {
                var logger = ctx.Io.CreateLogger<CiCommandModule>();
                logger.LogInformation("CI guard: verifying no Git LFS pointers in committable trees (src/tests/tools)");
                var lfsPointerPattern = "^version " + "https://git-lfs";
                var grepRes = await ProcessRunner.RunCaptureAsync(
                    "git",
                    ["grep", "--cached", "-l", "-e", lfsPointerPattern, "--", "src", "tests", "tools"],
                    ctx.RepoRoot,
                    token).ConfigureAwait(false);
                if (grepRes.ExitCode > 1)
                {
                    throw new InvalidOperationException($"git grep failed with exit {grepRes.ExitCode}.");
                }

                var pointers = grepRes.StdOut
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (grepRes.ExitCode == 0 && pointers.Length > 0)
                {
                    throw new InvalidOperationException(
                        $"LFS pointers inside committable trees (src/tests/tools): {string.Join(", ", pointers)}");
                }

                logger.LogInformation("CI guard: verifying unit boundary");
                UnitBoundaryChecker.Verify(ctx.RepoRoot, output: ctx.Io.StdOut);

                logger.LogInformation("CI guard: verifying repo hygiene (--all-docs)");
                await RepoHygieneChecker.VerifyAsync(ctx.RepoRoot, allDocs: true, output: ctx.Io.StdOut, cancellationToken: token).ConfigureAwait(false);

                logger.LogInformation("CI guard: verifying affected map self-check");
                var mapResult = await AffectedSelector.CheckMapIntegrityAsync(ctx.RepoRoot, AffectedSelector.DefaultMapPath, token).ConfigureAwait(false);
                if (!mapResult.Passed)
                {
                    throw new InvalidOperationException("Affected map self-check failed:\n - " + string.Join("\n - ", mapResult.Errors));
                }

                logger.LogInformation("CI guard: verifying capability ledger zero-drift");
                await CapabilityLedgerChecker.VerifyOrUpdateAsync(ctx.RepoRoot, update: false, output: ctx.Io.StdOut, cancellationToken: token).ConfigureAwait(false);

                await TestOrchestrator.RunUnitTargetAsync(ctx, null, null, coverage: true, emitJunit: true, token).ConfigureAwait(false);
                await TestOrchestrator.RunIntegrationTargetAsync(ctx, "extract", null, null, emitJunit: true, token).ConfigureAwait(false);
                await TestOrchestrator.RunIntegrationTargetAsync(ctx, "solver", null, null, emitJunit: true, token).ConfigureAwait(false);
            },
            ct,
            onSummaryWritten: WriteCiMarkdownSummaryAsync));

        ciCommand.Subcommands.Add(cmd);
    }

    private static void RegisterCiPrepare(Command ciCommand, PalCommandExecutor executor)
    {
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path.",
        };

        var cmd = new Command("prepare", "[T1/T2 Job 2] Prepare integration tests (requires Godot).");
        cmd.Options.Add(godotPathOption);
        cmd.SetAction((parseResult, ct) =>
        {
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "ci prepare",
                (ctx, token) => TestOrchestrator.RunIntegrationTargetAsync(ctx, "prepare", null, godotPath, emitJunit: true, token),
                ct,
                onSummaryWritten: WriteCiMarkdownSummaryAsync);
        });

        ciCommand.Subcommands.Add(cmd);
    }

    private static void RegisterCiGame(Command ciCommand, PalCommandExecutor executor)
    {
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path.",
        };

        var cmd = new Command("game", "[T1/T2 Job 3] Pal.Game.Tests non-RealAssets/non-E2E suite with JUnit & blame-hang (requires Godot).");
        cmd.Options.Add(godotPathOption);
        cmd.SetAction((parseResult, ct) =>
        {
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "ci game",
                (ctx, token) => TestOrchestrator.RunGameTargetAsync(
                    ctx,
                    Array.Empty<string>(),
                    null,
                    godotPath,
                    includeRealAssets: false,
                    emitJunit: true,
                    blameHang: true,
                    noBuild: false,
                    lockOwner: "ci-game",
                    cancellationToken: token),
                ct,
                onSummaryWritten: WriteCiMarkdownSummaryAsync);
        });

        ciCommand.Subcommands.Add(cmd);
    }

    private static async Task WriteCiMarkdownSummaryAsync(
        PalCommandContext context,
        RunSummary summary,
        CancellationToken cancellationToken)
    {
        var commitSha = await ReportCommandModule.TryGetCurrentCommitShaAsync(context.RepoRoot, cancellationToken).ConfigureAwait(false);
        var ciFailures = new List<TrxFailure>();
        foreach (var relTrx in context.TrxFiles)
        {
            var trxFull = RepoRootResolver.ResolvePathUnderRoot(context.ArtifactsDir, relTrx);
            ciFailures.AddRange(TestReportEngine.ReadTrxFailures(trxFull));
        }

        var summaryPath = Path.Combine(context.ArtifactsDir, "run-summary.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Encoding.UTF8));
        var md = TestReportEngine.FormatMarkdownReport([doc.RootElement], commitSha, "summary", ciFailures);

        var mdPath = Path.Combine(context.ArtifactsDir, "summary.md");
        File.WriteAllText(mdPath, md, Utf8NoBom);

        var ghStepSummary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrWhiteSpace(ghStepSummary))
        {
            var parent = Path.GetDirectoryName(ghStepSummary);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.AppendAllText(ghStepSummary, md, Utf8NoBom);
        }
    }
}
