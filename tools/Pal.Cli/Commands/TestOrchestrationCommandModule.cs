using System.CommandLine;
using Pal.Cli.Cli;
using Pal.Cli.Testing;

namespace Pal.Cli.Commands;

public sealed class TestOrchestrationCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var testCommand = FindOrCreateSubcommand(rootCommand, "test", "Run verification and test suites.");

        RegisterUnitCommand(testCommand, executor);
        RegisterIntegrationCommand(testCommand, executor);
        RegisterGameCommand(testCommand, executor);
        RegisterE2ECommand(testCommand, executor);
        RegisterFullCommand(testCommand, "full", executor);
        RegisterFullCommand(testCommand, "all", executor);

        var c1DemoPolicyCommand = new Command("c1-demo-policy", "Internal NDJSON external policy agent for controlled C1 subsegment verification.")
        {
            Hidden = true,
        };
        c1DemoPolicyCommand.SetAction((_, _) => Task.FromResult(C1DemoPolicyRunner.Run()));
        rootCommand.Subcommands.Add(c1DemoPolicyCommand);

        var fixtureModeOption = new Option<string?>("--mode")
        {
            Description = "Process fixture mode: InheritedParent|InheritedChild|Live|Output.",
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
        processFixtureCommand.SetAction((parseResult, _) =>
            Task.FromResult(ProcessFixtureRunner.Run(
                parseResult.GetValue(fixtureModeOption),
                parseResult.GetValue(fixtureChildPidOption))));
        rootCommand.Subcommands.Add(processFixtureCommand);
    }

    private static void RegisterUnitCommand(Command testCommand, PalCommandExecutor executor)
    {
        var projectOption = new Option<string?>("--project")
        {
            Description = "Unit project scope: core|analyzers|extract|solver|cli.",
        };
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Test filter expression.",
        };
        var coverageOption = new Option<bool>("--coverage")
        {
            Description = "Enable coverlet.collector XPlat Code Coverage.",
        };

        var cmd = new Command("unit", "Run pure-.NET unit tests (core, analyzers, extract, solver, cli).");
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
            Description = "Integration project scope: extract|solver|prepare|cli.",
        };
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Test filter expression.",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (for prepare).",
        };

        var cmd = new Command("integration", "Run Extract CLI, Solver CLI, CLI, and Prepare integration tests.");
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

    private static void RegisterGameCommand(Command testCommand, PalCommandExecutor executor)
    {
        var categoryOption = new Option<string[]>("--category")
        {
            Description = "GdUnit [TestCategory] filter (repeatable).",
            AllowMultipleArgumentsPerToken = true,
        };
        var filterOption = new Option<string?>("--filter")
        {
            Description = "Additional test filter expression.",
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

        var cmd = new Command("game", "Run tests/Pal.Game.Tests under mandatory lint, engine lock, and isolated user://.");
        cmd.Options.Add(categoryOption);
        cmd.Options.Add(filterOption);
        cmd.Options.Add(includeRealAssetsOption);
        cmd.Options.Add(blameHangOption);
        cmd.Options.Add(noBuildOption);
        cmd.Options.Add(godotPathOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var categories = parseResult.GetValue(categoryOption) ?? Array.Empty<string>();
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
                    cancellationToken: token),
                ct);
        });

        testCommand.Subcommands.Add(cmd);
    }

    private static void RegisterE2ECommand(Command testCommand, PalCommandExecutor executor)
    {
        var gpuOption = new Option<bool>("--gpu")
        {
            Description = "Real GPU mode (required for T3 E2E).",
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

        var cmd = new Command("e2e", "[T3] End-to-end GPU YAML regression scenarios (--gpu required).");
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

        var cmd = new Command(name, "Run committable full suite (check-map + lint + unit + integration + game).");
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
                (ctx, token) => TestOrchestrator.RunFullTestSuiteAsync(ctx, coverage, godotPath, includeRealAssets, token),
                ct);
        });

        testCommand.Subcommands.Add(cmd);
    }

    private static Command FindOrCreateSubcommand(RootCommand rootCommand, string name, string description)
    {
        foreach (var existing in rootCommand.Subcommands)
        {
            if (string.Equals(existing.Name, name, StringComparison.Ordinal))
            {
                return existing;
            }
        }

        var created = new Command(name, description);
        rootCommand.Subcommands.Add(created);
        return created;
    }
}
