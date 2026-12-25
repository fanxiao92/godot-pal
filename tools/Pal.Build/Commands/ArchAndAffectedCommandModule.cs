using System.CommandLine;
using Microsoft.Extensions.Logging;
using Pal.Build.Arch;
using Pal.Build.Cli;
using Pal.Build.Testing;

namespace Pal.Build.Commands;

public sealed class ArchAndAffectedCommandModule : IPalCommandModule
{
    private readonly ICapabilityLedgerExporter _ledgerExporter;

    public ArchAndAffectedCommandModule(
        ICapabilityLedgerExporter? ledgerExporter = null)
    {
        _ledgerExporter = ledgerExporter ?? DotnetPalExtractLedgerExporter.Instance;
    }

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var testCommand = PalGlobalOptions.FindOrCreateSubcommand(rootCommand, "test", "Run verification and test suites.");

        RegisterAffectedCommand(testCommand, executor);
        RegisterCheckMapCommand(testCommand, executor);
        RegisterCheckLedgerCommand(testCommand, executor);
        RegisterCheckArchCommand(testCommand, executor);

        var boundaryProjectOption = new Option<string[]>("--project")
        {
            Description = "Unit project boundary scope (repeatable: core, cli-unit, solver).",
            AllowMultipleArgumentsPerToken = true,
        };

        var checkBoundaryCommand = new Command("check-boundary", "Verify repository root allowlist and pure-.NET unit project boundaries.");
        checkBoundaryCommand.Options.Add(boundaryProjectOption);
        checkBoundaryCommand.SetAction((parseResult, ct) =>
        {
            var requestedProjects = parseResult.GetValue(boundaryProjectOption);
            var projects = requestedProjects is { Length: > 0 } ? requestedProjects : null;
            return executor.ExecuteAsync(
                parseResult,
                "test check-boundary",
                (ctx, _) =>
                {
                    UnitBoundaryChecker.Verify(ctx.RepoRoot, projects, ctx.Io.StdOut);
                    return Task.CompletedTask;
                },
                ct);
        });
        testCommand.Subcommands.Add(checkBoundaryCommand);

        var allDocsOption = new Option<bool>("--all-docs")
        {
            Description = "Scan all non-reference markdown files and enforce orphan document reachability.",
        };

        var checkHygieneCommand = new Command("check-hygiene", "Verify repository hygiene guards (links, anchors, .uid pairing, privacy, assets, configs).");
        checkHygieneCommand.Options.Add(allDocsOption);
        checkHygieneCommand.SetAction((parseResult, ct) =>
        {
            var allDocs = parseResult.GetValue(allDocsOption);
            return executor.ExecuteAsync(
                parseResult,
                "test check-hygiene",
                (ctx, token) => RepoHygieneChecker.VerifyAsync(ctx.RepoRoot, allDocs, output: ctx.Io.StdOut, cancellationToken: token),
                ct);
        });
        testCommand.Subcommands.Add(checkHygieneCommand);
    }

    private void RegisterAffectedCommand(Command testCommand, PalCommandExecutor executor)
    {
        var baseOption = new Option<string?>("--base")
        {
            Description = "Local Git base (default: origin/main or main); pull requests use the event base and head.",
        };
        var explainOption = new Option<bool>("--explain")
        {
            Description = "Preview the verification plan and write run-summary.json without starting checks.",
        };
        var allOption = new Option<bool>("--all")
        {
            Description = "Bypass incremental selection and select full test suite.",
        };
        var coverageOption = new Option<bool>("--coverage")
        {
            Description = "Collect code coverage when running tests.",
        };
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Narrow targeted tests for diagnosis; not applied to mandatory full verification.",
        };
        var includeRealAssetsOption = new Option<bool>("--include-real-assets")
        {
            Description = "Include RealAssets category when running Game targets.",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit path to Godot executable.",
        };

        var affectedCommand = new Command("affected", "Select and run affected tests based on git changes and tests/affected-map.json.");
        affectedCommand.Options.Add(baseOption);
        affectedCommand.Options.Add(explainOption);
        affectedCommand.Options.Add(allOption);
        affectedCommand.Options.Add(coverageOption);
        affectedCommand.Options.Add(filterOption);
        affectedCommand.Options.Add(includeRealAssetsOption);
        affectedCommand.Options.Add(godotPathOption);

        affectedCommand.SetAction((parseResult, ct) =>
        {
            var baseRef = parseResult.GetValue(baseOption);
            var explainOnly = parseResult.GetValue(explainOption);
            var forceAll = parseResult.GetValue(allOption);
            var execOptions = new VerificationOptions(
                Coverage: parseResult.GetValue(coverageOption),
                Filter: parseResult.GetValue(filterOption),
                IncludeRealAssets: parseResult.GetValue(includeRealAssetsOption),
                GodotPath: parseResult.GetValue(godotPathOption));

            return executor.ExecuteAsync(
                parseResult,
                "test affected",
                async (ctx, token) =>
                {
                    ctx.Verification = await VerificationRun.PlanAsync(ctx.RepoRoot, baseRef, forceAll, execOptions, token).ConfigureAwait(false);
                    var sel = ctx.Verification.Plan.Changes!;
                    if (explainOnly) ctx.SuccessStatus = "preview";
                    var comparisonBase = sel.Git?.MergeBase ?? "<unavailable>";
                    ctx.Io.StdOut.WriteLine($"Affected selection (map v{sel.MapVersion}, base {comparisonBase}): mode={sel.Mode}");
                    if (sel.Git is { } git)
                        ctx.Io.StdOut.WriteLine($"Git {git.Source}: trusted={git.Trusted}, baseTip={git.BaseTip ?? "-"}, mergeBase={git.MergeBase ?? "-"}, prHead={git.PullRequestHead ?? "-"}, tested={git.TestedCommit}");
                    ctx.Io.StdOut.WriteLine($"Candidate {sel.CandidateLevel}: {string.Join(", ", sel.CandidateTargets)}");
                    ctx.Io.StdOut.WriteLine($"Modules: {string.Join(", ", sel.Modules)}; required sets: {string.Join(", ", sel.RequiredSets)}");
                    ctx.Io.StdOut.WriteLine($"Actual {sel.ActualLevel}. Reason: {sel.Reason}");
                    foreach (var dec in sel.FileDecisions)
                    {
                        var rText = dec.Rules.Count > 0 ? string.Join(',', dec.Rules) : "<unmatched>";
                        var scope = dec.Targets.Concat(dec.Sets.Select(set => $"set:{set}"));
                        var tText = string.Join(',', scope.DefaultIfEmpty(dec.Action == "full" ? "full" : "none"));
                        var path = dec.File.Any(char.IsControl) ? System.Text.Json.JsonSerializer.Serialize(dec.File) : dec.File;
                        ctx.Io.StdOut.WriteLine($"  {path} -> [{rText}] -> {tText} ({dec.Action}; {string.Join(',', dec.Modules)})");
                    }

                    var selectedText = sel.Targets.Count > 0 ? string.Join(", ", sel.Targets) : "<none (no-op)>";
                    ctx.Io.StdOut.WriteLine($"Selected targets: {selectedText}");

                    var plan = ctx.Verification.Plan;
                    ctx.Io.StdOut.WriteLine($"{plan.Level} required: {string.Join(", ", plan.Required)}");
                    ctx.Io.StdOut.WriteLine($"Plan exemptions: {string.Join(", ", plan.AllowedSkips.Keys)}");
                    ctx.Io.StdOut.WriteLine($"Independent acceptance: {string.Join(", ", plan.Independent)}");
                    if (explainOnly)
                    {
                        ctx.Io.StdOut.WriteLine("PREVIEW: no checks executed.");
                        return;
                    }
                    await VerificationExecutor.ExecuteAsync(ctx, token).ConfigureAwait(false);
                },
                ct);
        });

        testCommand.Subcommands.Add(affectedCommand);
    }

    private static void RegisterCheckMapCommand(Command testCommand, PalCommandExecutor executor)
    {
        var checkMapCommand = new Command("check-map", "Run MSBuild dependency graph & tests/affected-map.json self-check.");
        checkMapCommand.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "test check-map",
            async (ctx, token) =>
            {
                var logger = ctx.Io.CreateLogger<ArchAndAffectedCommandModule>();
                logger.LogInformation("Checking MSBuild dependency graph and tests/affected-map.json");
                var result = await AffectedSelector.CheckMapIntegrityAsync(ctx.RepoRoot, AffectedSelector.DefaultMapPath, token).ConfigureAwait(false);
                if (!result.Passed)
                {
                    throw new InvalidOperationException("Affected map self-check failed:\n - " + string.Join("\n - ", result.Errors));
                }

                ctx.Io.StdOut.WriteLine($"PASS map self-check: {result.CheckedProjects} solution projects verified.");
            },
            ct));
        testCommand.Subcommands.Add(checkMapCommand);
    }

    private void RegisterCheckLedgerCommand(Command testCommand, PalCommandExecutor executor)
    {
        var updateOption = new Option<bool>("--update")
        {
            Description = "Regenerate and overwrite ledger files with code-truth output.",
        };
        var ledgerPathOption = new Option<string?>("--ledger-path")
        {
            Description = "Override target capability ledger file path (for isolated verification).",
        };

        var checkLedgerCommand = new Command("check-ledger", "Verify code-derived capability and asset consumption ledgers have zero drift.");
        checkLedgerCommand.Options.Add(updateOption);
        checkLedgerCommand.Options.Add(ledgerPathOption);
        checkLedgerCommand.SetAction((parseResult, ct) =>
        {
            var update = parseResult.GetValue(updateOption);
            var ledgerPath = parseResult.GetValue(ledgerPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "test check-ledger",
                (ctx, token) => CapabilityLedgerChecker.VerifyOrUpdateAsync(
                    ctx.RepoRoot,
                    update,
                    ledgerPath,
                    output: ctx.Io.StdOut,
                    cancellationToken: token,
                    logger: ctx.Io.LoggerFactory.CreateLogger(typeof(CapabilityLedgerChecker).FullName!),
                    pathRedactor: ctx.Io.PathRedactor,
                    onPhase: phase => ctx.Steps.Add(new
                    {
                        phase = CapabilityLedgerChecker.FormatPhaseName(phase.Phase),
                        status = phase.Status,
                        elapsedMs = phase.ElapsedMs,
                    }),
                    exporter: _ledgerExporter),
                ct);
        });
        testCommand.Subcommands.Add(checkLedgerCommand);
    }

    private static void RegisterCheckArchCommand(Command testCommand, PalCommandExecutor executor)
    {
        var checkArchCommand = new Command("check-arch", "Run unit boundary, repo hygiene (--all-docs), affected-map self-check, capability ledger, and analyzer tests + solution build.");
        checkArchCommand.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "test check-arch",
            (ctx, token) => VerificationExecutor.RunScopeAsync(ctx, null, token),
            ct));
        testCommand.Subcommands.Add(checkArchCommand);
    }
}
