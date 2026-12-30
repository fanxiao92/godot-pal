using System.CommandLine;
using Pal.Build.Cli;
using Pal.Build.Testing;

namespace Pal.Build.Commands;

public sealed class TestOrchestrationCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var testCommand = PalGlobalOptions.FindOrCreateSubcommand(rootCommand, "test", "Run verification and test suites.");

        RegisterUnitCommand(testCommand, executor);
        RegisterIntegrationCommand(testCommand, executor);
        RegisterGasGodotCommand(testCommand, executor);
        RegisterGameCommand(testCommand, executor);
        RegisterE2ECommand(testCommand, executor);
        RegisterUiQaCommands(testCommand, executor);
        RegisterFullCommand(testCommand, "full", executor);
        RegisterFullCommand(testCommand, "all", executor);

        var c1DemoPolicyCommand = new Command("c1-demo-policy", "Internal NDJSON external policy agent for controlled C1 subsegment verification.")
        {
            Hidden = true,
        };
        c1DemoPolicyCommand.SetAction((_, _) => Task.FromResult(C1DemoPolicyRunner.Run(executor.Io.StdIn, executor.Io.StdOut)));
        rootCommand.Subcommands.Add(c1DemoPolicyCommand);

        var fixtureModeOption = new Option<string?>("--mode")
        {
            Description = "Process fixture mode: InheritedParent|InheritedChild|Live|Silent|Output.",
        };
        var fixtureChildPidOption = new Option<string?>("--child-pid-file")
        {
            Description = "Optional file path where InheritedParent writes the spawned child PID.",
        };
        var processFixtureCommand = new Command("process-fixture", "Internal cross-platform process capture test fixture.")
        {
            Hidden = true,
        };
        processFixtureCommand.Options.Add(fixtureModeOption);
        processFixtureCommand.Options.Add(fixtureChildPidOption);
        processFixtureCommand.SetAction((parseResult, token) =>
            ProcessFixtureRunner.RunAsync(
                parseResult.GetValue(fixtureModeOption),
                parseResult.GetValue(fixtureChildPidOption),
                executor.Io.StdIn,
                executor.Io.StdOut,
                executor.Io.StdErr,
                token));
        rootCommand.Subcommands.Add(processFixtureCommand);
    }

    private static void RegisterUnitCommand(Command testCommand, PalCommandExecutor executor)
    {
        var projectOption = new Option<string?>("--project")
        {
            Description = "Unit project scope: core|gas|inventory|narrative|tabledata|analyzers|extract|solver|build.",
        };
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Test filter expression.",
        };
        var coverageOption = new Option<bool>("--coverage")
        {
            Description = "Enable coverlet.collector XPlat Code Coverage.",
        };

        var cmd = new Command("unit", "Run pure-.NET unit tests (core, gas, inventory, narrative, tabledata, analyzers, extract, solver, build).");
        cmd.Options.Add(projectOption);
        cmd.Options.Add(filterOption);
        cmd.Options.Add(coverageOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var project = parseResult.GetValue(projectOption);
            var filter = parseResult.GetValue(filterOption);
            var coverage = parseResult.GetValue(coverageOption);
            return executor.ExecuteAsync(
                parseResult,
                "test unit",
                (ctx, token) => TestOrchestrator.RunUnitTargetAsync(ctx, project, filter, coverage, emitJunit: false, token),
                ct);
        });

        testCommand.Subcommands.Add(cmd);
    }

    private static void RegisterIntegrationCommand(Command testCommand, PalCommandExecutor executor)
    {
        var projectOption = new Option<string?>("--project")
        {
            Description = "Integration project scope: extract|solver|prepare|build.",
        };
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Test filter expression.",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (for prepare).",
        };

        var cmd = new Command("integration", "Run Extract CLI, Solver CLI, Build, and Prepare integration tests.");
        cmd.Options.Add(projectOption);
        cmd.Options.Add(filterOption);
        cmd.Options.Add(godotPathOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var project = parseResult.GetValue(projectOption);
            var filter = parseResult.GetValue(filterOption);
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "test integration",
                (ctx, token) => TestOrchestrator.RunIntegrationTargetAsync(ctx, project, filter, godotPath, emitJunit: false, token),
                ct);
        });

        testCommand.Subcommands.Add(cmd);
    }

    private static void RegisterGasGodotCommand(Command testCommand, PalCommandExecutor executor)
    {
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Additional test filter expression.",
        };
        var blameHangOption = new Option<bool>("--blame-hang")
        {
            Description = "Enable VSTest --blame-hang 2m diagnostics.",
        };
        var noBuildOption = new Option<bool>("--no-build")
        {
            Description = "Skip building before running tests.",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path.",
        };

        var cmd = new Command("gas-godot", "Run standalone Pal.Gameplay.GAS.GodotTests headless smoke suite with engine lock.");
        cmd.Options.Add(filterOption);
        cmd.Options.Add(blameHangOption);
        cmd.Options.Add(noBuildOption);
        cmd.Options.Add(godotPathOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var filter = parseResult.GetValue(filterOption);
            var blameHang = parseResult.GetValue(blameHangOption);
            var noBuild = parseResult.GetValue(noBuildOption);
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "test gas-godot",
                (ctx, token) => TestOrchestrator.RunGasGodotTargetAsync(
                    ctx,
                    filter,
                    godotPath,
                    emitJunit: false,
                    blameHang: blameHang,
                    noBuild: noBuild,
                    cancellationToken: token),
                ct);
        });

        testCommand.Subcommands.Add(cmd);
    }

    private static void RegisterGameCommand(Command testCommand, PalCommandExecutor executor)
    {
        var categoryOption = new Option<string[]>("--category")
        {
            Description = "GdUnit category union (repeatable); intersects --set. --compare-full checks filtered keys, never whole-set coverage. Category Smoke is not business Smoke.",
            AllowMultipleArgumentsPerToken = true,
        };
        var setsOption = new Option<string[]>("--set")
        {
            Description = "Game class union (repeatable): Smoke Menu Inventory Shop Dialogue Exploration Battle Mobile Audio SaveLoad. Writes game-manifest.json; without --compare-full coverage is unverified. Related .NET/Prepare checks are separate.",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true,
        };
        var exportOption = new Option<bool>("--export-manifest")
        {
            Description = "Export unfiltered public Game TRX inventory from a clean checkout. Use a new OUT under .artifacts/ for all regression runs.",
        };
        var compareOption = new Option<string?>("--compare-full")
        {
            Description = "Run --set and compare each set with an --export-manifest output directory at the same clean commit. Keep its original TRX and summary.",
        };
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Additional intersection. --compare-full supports one literal FullyQualifiedName or TestCategory comparison (=, !=, ~, !~); unsupported or ambiguous filters remain unverified and fail comparison.",
        };
        var includeRealAssetsOption = new Option<bool>("--include-real-assets")
        {
            Description = "Include RealAssets category and preserve PAL_ASSETS_PACK_DIR.",
        };
        var blameHangOption = new Option<bool>("--blame-hang")
        {
            Description = "Enable --blame-hang-timeout 2m and normal console logger.",
        };
        var noBuildOption = new Option<bool>("--no-build")
        {
            Description = "Reuse compiled test binaries (mandatory startup lint still runs).",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path.",
        };

        var cmd = new Command("game", "Run tests/Pal.Game.Tests under mandatory lint, engine lock, and isolated user://. Regression sets and manifest export exclude RealAssets/E2E and reject --include-real-assets and --no-build.");
        cmd.Options.Add(categoryOption);
        cmd.Options.Add(setsOption);
        cmd.Options.Add(exportOption);
        cmd.Options.Add(compareOption);
        cmd.Options.Add(filterOption);
        cmd.Options.Add(includeRealAssetsOption);
        cmd.Options.Add(blameHangOption);
        cmd.Options.Add(noBuildOption);
        cmd.Options.Add(godotPathOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var categories = parseResult.GetValue(categoryOption) ?? Array.Empty<string>();
            var sets = parseResult.GetValue(setsOption) ?? [];
            var export = parseResult.GetValue(exportOption);
            var compare = parseResult.GetValue(compareOption);
            var regression = sets.Length > 0 || export || compare != null;
            var filter = parseResult.GetValue(filterOption);
            var includeRealAssets = parseResult.GetValue(includeRealAssetsOption);
            var blameHang = parseResult.GetValue(blameHangOption);
            var noBuild = parseResult.GetValue(noBuildOption);
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "test game",
                (ctx, token) => TestOrchestrator.RunGameTargetAsync(
                    ctx,
                    categories,
                    filter,
                    godotPath,
                    includeRealAssets,
                    emitJunit: false,
                    blameHang: blameHang,
                    noBuild: noBuild,
                    cancellationToken: token,
                    regressionSets: sets,
                    exportManifest: export,
                    compareFull: compare),
                ct,
                defaultOutRelativePath: regression ? $".artifacts/pal/game-{Guid.NewGuid():N}" : null,
                freshOutputRoot: regression ? ".artifacts" : null);
        });

        testCommand.Subcommands.Add(cmd);
    }

    private static void RegisterUiQaCommands(Command testCommand, PalCommandExecutor executor)
    {
        var panel = new Option<string>("--panel") { DefaultValueFactory = _ => "all", Description = "UI panel to capture." };
        panel.AcceptOnlyFromAmong("all", "title", "menu", "status", "equip", "shop", "system", "slots", "items", "magic");
        var packs = new Option<string?>("--assets-pck-dir") { Description = "External read-only .pck directory." };
        var godot = new Option<string?>("--godot-path") { Description = "Godot executable path." };
        var reject = new Option<string?>("--reject-status") { Description = "Negative control: a local 320x200 incorrect status screenshot." };
        var strict = new Option<bool>("--strict") { Description = "Fail also on any unapproved screenshot." };
        var run = new Command("ui-qa", "Capture local real-GPU UI evidence; never writes goldens.")
        {
            Options = { panel, packs, godot, reject, strict }
        };
        run.SetAction((parse, ct) => executor.ExecuteAsync(parse, "test ui-qa", async (ctx, token) =>
        {
            string? bad = parse.GetValue(reject);
            string scope = parse.GetValue(panel)!;
            if (bad != null)
            {
                bad = Path.GetFullPath(bad, ctx.RepoRoot);
                if (scope is not ("all" or "status") || !File.Exists(bad))
                    throw new InvalidDataException("--reject-status requires a local PNG and the status or all panel.");
            }
            var opts = new E2ERunOptions(Gpu: true, UpdateGolden: false, Scenario: "ui-qa", Phase: null,
                DevSnapshot: false, ResumeFrom: null, Filter: null, NoBuild: false, GodotPath: parse.GetValue(godot),
                AssetsPckDir: parse.GetValue(packs), UiPanel: scope, RejectStatus: bad);
            await TestOrchestrator.RunE2ETargetAsync(ctx, opts, token).ConfigureAwait(false);
            UiQaReport.Publish(ctx, ctx.ArtifactsDir, parse.GetValue(strict));
        }, ct, defaultOutRelativePath: $"{UiQaReport.OutputRoot}/{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}",
            freshOutputRoot: UiQaReport.OutputRoot));
        testCommand.Subcommands.Add(run);

        var from = new Option<string>("--from") { Required = true, Description = "Existing UI QA evidence directory." };
        var report = new Command("ui-qa-report", "Rebuild the local HTML view from observations, without Godot or reapproval.")
        {
            Options = { from }
        };
        report.SetAction((parse, ct) => executor.ExecuteAsync(parse, "test ui-qa-report", (ctx, _) =>
        {
            UiQaReport.Publish(ctx, Path.GetFullPath(parse.GetValue(from)!, ctx.RepoRoot), strict: false);
            return Task.CompletedTask;
        }, ct, defaultOutRelativePath: $"{UiQaReport.OutputRoot}/report-{Guid.NewGuid():N}", freshOutputRoot: UiQaReport.OutputRoot));
        testCommand.Subcommands.Add(report);
    }

    private static void RegisterE2ECommand(Command testCommand, PalCommandExecutor executor)
    {
        var gpuOption = new Option<bool>("--gpu")
        {
            Description = "Real GPU mode (required for E2E).",
        };
        var scenarioOption = new Option<string?>("--scenario")
        {
            Description = "Scenario name, YAML file path, comma-separated list, or all (default: all).",
        };
        var phaseOption = new Option<string?>("--phase")
        {
            Description = "Run only a single 0-based phase index for local debugging.",
        };
        var devSnapshotOption = new Option<bool>("--dev-snapshot")
        {
            Description = "Auto-save local dev checkpoints after each clean Exploring capture.",
        };
        var resumeFromOption = new Option<string?>("--resume-from")
        {
            Description = "Load local dev checkpoint for <frame> and resume after that capture.",
        };
        var updateGoldenOption = new Option<bool>("--update-golden")
        {
            Description = "Explicitly create/refresh local golden screenshots & manifest.",
        };
        var assetsPckDirOption = new Option<string?>("--assets-pck-dir")
        {
            Description = "External .pck directory (overrides PAL_ASSETS_PACK_DIR; fail-closed).",
        };
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Filtered test expression (forbidden with --scenario/--phase).",
        };
        var noBuildOption = new Option<bool>("--no-build")
        {
            Description = "Reuse compiled test binaries (mandatory startup lint still runs).",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path.",
        };

        var cmd = new Command("e2e", "End-to-end real-GPU YAML regression scenarios (--gpu required).");
        cmd.Options.Add(gpuOption);
        cmd.Options.Add(scenarioOption);
        cmd.Options.Add(phaseOption);
        cmd.Options.Add(devSnapshotOption);
        cmd.Options.Add(resumeFromOption);
        cmd.Options.Add(updateGoldenOption);
        cmd.Options.Add(assetsPckDirOption);
        cmd.Options.Add(filterOption);
        cmd.Options.Add(noBuildOption);
        cmd.Options.Add(godotPathOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var opts = new E2ERunOptions(
                Gpu: parseResult.GetValue(gpuOption),
                UpdateGolden: parseResult.GetValue(updateGoldenOption),
                Scenario: parseResult.GetValue(scenarioOption),
                Phase: parseResult.GetValue(phaseOption),
                DevSnapshot: parseResult.GetValue(devSnapshotOption),
                ResumeFrom: parseResult.GetValue(resumeFromOption),
                Filter: parseResult.GetValue(filterOption),
                NoBuild: parseResult.GetValue(noBuildOption),
                GodotPath: parseResult.GetValue(godotPathOption),
                AssetsPckDir: parseResult.GetValue(assetsPckDirOption));

            return executor.ExecuteAsync(
                parseResult,
                "test e2e",
                (ctx, token) => TestOrchestrator.RunE2ETargetAsync(ctx, opts, token),
                ct);
        });

        testCommand.Subcommands.Add(cmd);
    }

    private static void RegisterFullCommand(Command testCommand, string name, PalCommandExecutor executor)
    {
        var coverageOption = new Option<bool>("--coverage")
        {
            Description = "Collect code coverage during unit tests.",
        };
        var includeRealAssetsOption = new Option<bool>("--include-real-assets")
        {
            Description = "Include RealAssets category during game tests.",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path.",
        };

        var cmd = new Command(name, "Run L3: preflight, ledger, solution build, resource lint, all .NET suites, Prepare and Game.");
        cmd.Options.Add(coverageOption);
        cmd.Options.Add(includeRealAssetsOption);
        cmd.Options.Add(godotPathOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var coverage = parseResult.GetValue(coverageOption);
            var includeRealAssets = parseResult.GetValue(includeRealAssetsOption);
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                $"test {name}",
                async (ctx, token) =>
                {
                    var options = new VerificationOptions(coverage, null, includeRealAssets, godotPath);
                    ctx.Verification = await VerificationRun.PlanAsync(ctx.RepoRoot, null, true, options, token).ConfigureAwait(false);
                    await VerificationExecutor.ExecuteAsync(ctx, token).ConfigureAwait(false);
                },
                ct);
        });

        testCommand.Subcommands.Add(cmd);
    }
}
