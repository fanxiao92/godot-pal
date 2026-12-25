using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Pal.Build.Arch;
using Pal.Build.Cli;
using Pal.Build.Commands;
using Pal.Build.Core;

namespace Pal.Build.Testing;

public sealed record DotnetTestStepOptions(
    string Name,
    string ProjectRelPath,
    string? RunSettingsRelPath = null,
    int SessionTimeoutMs = 0,
    string? Filter = null,
    bool CollectCoverage = false,
    string? CoveragePackage = null,
    bool EmitJunit = false,
    bool BlameHang = false,
    bool NoBuild = false,
    bool CheckL1Anomalies = false,
    string? GodotExe = null,
    IReadOnlyDictionary<string, string?>? ExtraEnv = null);

public sealed record E2ERunOptions(
    bool Gpu,
    bool UpdateGolden,
    string? Scenario,
    string? Phase,
    bool DevSnapshot,
    string? ResumeFrom,
    string? Filter,
    bool NoBuild,
    string? GodotPath,
    string? AssetsPckDir,
    string? UiPanel = null,
    string? RejectStatus = null);

public static class TestOrchestrator
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static async Task EnsureLintOnceAsync(
        PalCommandContext context,
        string configuration = "Debug",
        CancellationToken cancellationToken = default)
    {
        if (context.ResourceLintPassed)
        {
            return;
        }

        await LintCommandModule.RunResourceLintAsync(context.RepoRoot, configuration, cancellationToken).ConfigureAwait(false);
        context.ResourceLintPassed = true;
    }

    public static async Task EnsureGodotImportCacheAsync(
        PalCommandContext context,
        string? godotPath,
        CancellationToken cancellationToken = default)
    {
        var gameCache = Path.Combine(context.RepoRoot, "src", "Pal.Game", ".godot");
        var testsCache = Path.Combine(context.RepoRoot, "tests", "Pal.Game.Tests", ".godot");
        if (Directory.Exists(gameCache) && Directory.Exists(testsCache))
        {
            return;
        }

        await EnsureLintOnceAsync(context, "Debug", cancellationToken).ConfigureAwait(false);
        await GodotCommandModule.RunGodotImportWarmupAsync(context.RepoRoot, godotPath, cancellationToken).ConfigureAwait(false);
    }

    public static async Task RunDotnetTestStepAsync(
        PalCommandContext context,
        DotnetTestStepOptions options,
        CancellationToken cancellationToken = default)
    {
        var projFull = Path.Combine(context.RepoRoot, options.ProjectRelPath.Replace('/', Path.DirectorySeparatorChar));
        var rawDir = Path.Combine(context.ArtifactsDir, "raw", options.Name);
        if (Directory.Exists(rawDir))
        {
            Directory.Delete(rawDir, recursive: true);
        }

        Directory.CreateDirectory(rawDir);
        var trxDir = Path.Combine(context.ArtifactsDir, "trx");
        Directory.CreateDirectory(trxDir);

        var trxName = $"{options.Name}.trx";
        var rawTrxPath = Path.Combine(rawDir, trxName);
        var trxPath = Path.Combine(trxDir, trxName);

        var args = new List<string>
        {
            "test",
            projFull,
            "--configuration",
            "Debug",
        };

        if (options.NoBuild)
        {
            args.Add("--no-build");
        }
        else if (string.Equals(options.Name, "Pal.Prepare.Tests", StringComparison.Ordinal))
        {
            // Pal.Build is already built and executing the current process; avoid MSB3027 apphost lock after lint rebuilds Pal.Analyzers.
            args.Add("-p:PalSkipBuildPalBuild=true");
        }

        if (!string.IsNullOrWhiteSpace(options.RunSettingsRelPath))
        {
            args.Add("--settings");
            args.Add(Path.Combine(context.RepoRoot, options.RunSettingsRelPath.Replace('/', Path.DirectorySeparatorChar)));
        }

        if (!string.IsNullOrWhiteSpace(options.Filter))
        {
            args.Add("--filter");
            args.Add(options.Filter);
        }

        args.Add("--logger");
        args.Add($"trx;LogFileName={trxName}");

        if (options.BlameHang || string.Equals(options.Name, "Pal.BattleSolver.IntegrationTests", StringComparison.Ordinal))
        {
            args.Add("--logger");
            args.Add("console;verbosity=normal");
        }

        if (options.BlameHang)
        {
            args.Add("--blame-hang");
            args.Add("--blame-hang-timeout");
            args.Add("2m");
            args.Add("--blame-hang-dump-type");
            args.Add("mini");
        }

        args.Add("--results-directory");
        args.Add(rawDir);

        if (options.CollectCoverage)
        {
            args.Add("--collect:XPlat Code Coverage");
        }

        if (string.IsNullOrWhiteSpace(options.RunSettingsRelPath) || options.SessionTimeoutMs > 0)
        {
            args.Add("--");
            if (string.IsNullOrWhiteSpace(options.RunSettingsRelPath))
            {
                args.Add("RunConfiguration.TreatNoTestsAsError=true");
            }

            if (options.SessionTimeoutMs > 0)
            {
                args.Add($"RunConfiguration.TestSessionTimeout={options.SessionTimeoutMs.ToString(CultureInfo.InvariantCulture)}");
            }
        }

        var envOverrides = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PAL_ARTIFACTS_DIR"] = context.ArtifactsDir,
        };

        if (!string.IsNullOrWhiteSpace(options.GodotExe))
        {
            var isoEnv = PalUserIsolation.GetIsolatedUserEnv(context.RepoRoot, godotExe: options.GodotExe);
            foreach (var (k, v) in isoEnv)
            {
                envOverrides[k] = v;
            }

            envOverrides["GODOT_BIN"] = options.GodotExe;
            envOverrides["PAL_TEST_GODOT"] = options.GodotExe;
        }

        if (options.ExtraEnv is not null)
        {
            foreach (var (k, v) in options.ExtraEnv)
            {
                envOverrides[k] = v;
            }
        }

        // Game, CI and E2E use different step names but the same project. Never inherit a stale fixture path.
        if (options.ProjectRelPath == "tests/Pal.Game.Tests/Pal.Game.Tests.csproj")
        {
            envOverrides["PAL_GAME_TEST_BUILD_ASSEMBLY"] = typeof(TestOrchestrator).Assembly.Location;
        }

        var logger = context.Io.LoggerFactory.CreateLogger(typeof(TestOrchestrator).FullName!);
        var consoleLogPath = Path.Combine(rawDir, "console.log");
        logger.LogInformation("Running dotnet test command: Args={Args}", context.Io.PathRedactor.RedactText(string.Join(' ', args)));

        var sw = Stopwatch.StartNew();
        int exitCode;
        if (options.CheckL1Anomalies || string.Equals(options.Name, "Pal.BattleSolver.IntegrationTests", StringComparison.Ordinal))
        {
            var captured = await ProcessRunner.RunStreamingAndCaptureAsync(
                "dotnet",
                args,
                context.RepoRoot,
                cancellationToken,
                envOverrides,
                context.Io.StdOut,
                context.Io.StdErr).ConfigureAwait(false);
            exitCode = captured.ExitCode;
            File.WriteAllText(consoleLogPath, captured.StdOut, Utf8NoBom);
        }
        else
        {
            exitCode = await ProcessRunner.RunStreamingAsync(
                "dotnet",
                args,
                context.RepoRoot,
                cancellationToken,
                envOverrides).ConfigureAwait(false);
        }

        sw.Stop();

        TrxSummary? trxCounts = null;
        if (File.Exists(rawTrxPath))
        {
            File.Copy(rawTrxPath, trxPath, overwrite: true);
            context.TrxFiles.Add(Path.GetRelativePath(context.ArtifactsDir, trxPath).Replace('\\', '/'));
            trxCounts = TestReportEngine.ReadTrxSummary(trxPath);
            context.Counts.Total += trxCounts.Total;
            context.Counts.Passed += trxCounts.Passed;
            context.Counts.Failed += trxCounts.Failed;
            context.Counts.Skipped += trxCounts.Skipped;
            context.Steps.Add(new Dictionary<string, object>
            {
                ["name"] = options.Name,
                ["total"] = trxCounts.Total,
                ["passed"] = trxCounts.Passed,
                ["failed"] = trxCounts.Failed,
                ["skipped"] = trxCounts.Skipped,
                ["durationSec"] = Math.Round(sw.Elapsed.TotalSeconds, 2),
            });

            if (options.EmitJunit)
            {
                var junitPath = Path.Combine(context.ArtifactsDir, "junit", $"{options.Name}.xml");
                TestReportEngine.ConvertTrxToJunit(trxPath, junitPath);
            }
        }
        else if (exitCode == 0)
        {
            context.FailureStatusOverride = "failed";
            throw new InvalidOperationException(
                $"Test step '{options.Name}' exited 0 but did not produce expected TRX: {rawTrxPath}");
        }

        if (options.CollectCoverage)
        {
            var covFiles = Directory.Exists(rawDir)
                ? Directory.EnumerateFiles(rawDir, "coverage.cobertura.xml", SearchOption.AllDirectories).ToList()
                : new List<string>();
            var covOutDir = Path.Combine(context.ArtifactsDir, "coverage", options.Name);
            Directory.CreateDirectory(covOutDir);

            foreach (var cf in covFiles)
            {
                var dest = Path.Combine(covOutDir, "coverage.cobertura.xml");
                File.Copy(cf, dest, overwrite: true);
                var relCov = Path.GetRelativePath(context.ArtifactsDir, dest).Replace('\\', '/');
                if (!context.CoverageFiles.Contains(relCov, StringComparer.Ordinal))
                {
                    context.CoverageFiles.Add(relCov);
                }

                foreach (var entry in TestReportEngine.ReadCoberturaCoverage(dest))
                {
                    if (string.IsNullOrWhiteSpace(options.CoveragePackage) ||
                        string.Equals(entry.Package, options.CoveragePackage, StringComparison.OrdinalIgnoreCase))
                    {
                        context.Coverage.Add(entry);
                    }
                }
            }
        }

        if (options.BlameHang && Directory.Exists(rawDir))
        {
            var blameFiles = Directory.EnumerateFiles(rawDir, "Sequence*.xml", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(rawDir, "*.dmp", SearchOption.AllDirectories))
                .ToList();
            if (blameFiles.Count > 0)
            {
                var blameDir = Path.Combine(context.ArtifactsDir, "blame");
                Directory.CreateDirectory(blameDir);
                foreach (var bf in blameFiles)
                {
                    File.Copy(bf, Path.Combine(blameDir, Path.GetFileName(bf)), overwrite: true);
                }
            }
        }

        if (options.CheckL1Anomalies)
        {
            var scanParts = new List<string>();
            if (File.Exists(consoleLogPath))
            {
                scanParts.Add(File.ReadAllText(consoleLogPath, Encoding.UTF8));
            }

            if (File.Exists(trxPath))
            {
                scanParts.Add(File.ReadAllText(trxPath, Encoding.UTF8));
            }

            var anomalies = L1LogAnomalyScanner.FindAnomalies(string.Join("\n", scanParts));
            foreach (var anom in anomalies)
            {
                if (!context.L1Anomalies.Contains(anom, StringComparer.Ordinal))
                {
                    context.L1Anomalies.Add(anom);
                }
            }

            if (anomalies.Count > 0 && exitCode == 0)
            {
                context.FailureStatusOverride = "failed";
                throw new InvalidOperationException(
                    $"L1 engine/script anomaly detected in '{options.Name}' ({anomalies.Count} match(es)): {anomalies[0]}");
            }
        }

        if (exitCode != 0)
        {
            context.FailureStatusOverride = "failed";
            throw new InvalidOperationException($"Test step '{options.Name}' failed with exit code {exitCode}.");
        }

        if (trxCounts is not null &&
            (trxCounts.Failed > 0 || (trxCounts.Outcome is not ("Completed" or "Passed"))))
        {
            context.FailureStatusOverride = "failed";
            throw new InvalidOperationException(
                $"Test step '{options.Name}' TRX reported non-passing outcome '{trxCounts.Outcome}' (failed={trxCounts.Failed}).");
        }
    }

    public static async Task RunUnitTargetAsync(
        PalCommandContext context,
        string? projectScope,
        string? filter,
        bool coverage,
        bool emitJunit = false,
        CancellationToken cancellationToken = default)
    {
        var scope = projectScope?.Trim().ToLowerInvariant() ?? string.Empty;
        var selected = new List<(string Name, string RelPath, string Package)>();

        switch (scope)
        {
            case "core":
                selected.Add(("Pal.Core.UnitTests", "tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "Pal.Core"));
                if (string.IsNullOrWhiteSpace(filter))
                {
                    selected.Add(("Pal.Analyzers.Tests", "tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj", "Pal.Analyzers"));
                }

                break;
            case "gas":
                selected.Add(("Pal.Gameplay.GAS.UnitTests", "tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", "Pal.Gameplay.GAS"));
                break;
            case "analyzers":
                selected.Add(("Pal.Analyzers.Tests", "tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj", "Pal.Analyzers"));
                break;
            case "extract":
                selected.Add(("Pal.Extract.UnitTests", "tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", "Pal.Extract"));
                break;
            case "solver":
                selected.Add(("Pal.BattleSolver.UnitTests", "tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", "Pal.BattleSolver"));
                break;
            case "build":
                selected.Add(("Pal.Build.Tests", "tests/Pal.Build.Tests/Pal.Build.Tests.csproj", "Pal.Build"));
                break;
            case "":
                selected.Add(("Pal.Core.UnitTests", "tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "Pal.Core"));
                selected.Add(("Pal.Gameplay.GAS.UnitTests", "tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", "Pal.Gameplay.GAS"));
                selected.Add(("Pal.Analyzers.Tests", "tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj", "Pal.Analyzers"));
                selected.Add(("Pal.Extract.UnitTests", "tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", "Pal.Extract"));
                selected.Add(("Pal.BattleSolver.UnitTests", "tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", "Pal.BattleSolver"));
                selected.Add(("Pal.Build.Tests", "tests/Pal.Build.Tests/Pal.Build.Tests.csproj", "Pal.Build"));
                break;
            default:
                throw new InvalidOperationException(
                    $"Unknown unit project '{projectScope}'. Allowed: core, gas, analyzers, extract, solver, build.");
        }

        foreach (var item in selected)
        {
            await RunDotnetTestStepAsync(
                context,
                new DotnetTestStepOptions(
                    Name: item.Name,
                    ProjectRelPath: item.RelPath,
                    RunSettingsRelPath: "tests/unit.runsettings",
                    Filter: filter,
                    CollectCoverage: coverage,
                    CoveragePackage: item.Package,
                    EmitJunit: emitJunit),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task RunIntegrationTargetAsync(
        PalCommandContext context,
        string? projectScope,
        string? filter,
        string? godotPath,
        bool emitJunit = false,
        CancellationToken cancellationToken = default)
    {
        var scope = projectScope?.Trim().ToLowerInvariant() ?? string.Empty;
        string[] selected = scope switch
        {
            "extract" => ["extract"],
            "solver" => ["solver"],
            "prepare" => ["prepare"],
            "build" => ["build"],
            "" => ["extract", "solver", "prepare"],
            _ => throw new InvalidOperationException(
                $"Unknown integration project '{projectScope}'. Allowed: extract, solver, prepare, build."),
        };

        if (selected.Contains("solver", StringComparer.Ordinal))
        {
            await RunDotnetTestStepAsync(
                context,
                new DotnetTestStepOptions(
                    Name: "Pal.BattleSolver.IntegrationTests",
                    ProjectRelPath: "tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj",
                    Filter: filter,
                    EmitJunit: emitJunit),
                cancellationToken).ConfigureAwait(false);
        }

        if (selected.Contains("extract", StringComparer.Ordinal))
        {
            await RunDotnetTestStepAsync(
                context,
                new DotnetTestStepOptions(
                    Name: "Pal.Extract.IntegrationTests",
                    ProjectRelPath: "tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj",
                    Filter: filter,
                    EmitJunit: emitJunit),
                cancellationToken).ConfigureAwait(false);
        }

        if (selected.Contains("build", StringComparer.Ordinal))
        {
            await RunDotnetTestStepAsync(
                context,
                new DotnetTestStepOptions(
                    Name: "Pal.Build.Tests",
                    ProjectRelPath: "tests/Pal.Build.Tests/Pal.Build.Tests.csproj",
                    Filter: filter,
                    EmitJunit: emitJunit),
                cancellationToken).ConfigureAwait(false);
        }

        if (selected.Contains("prepare", StringComparer.Ordinal))
        {
            await EnsureLintOnceAsync(context, "Debug", cancellationToken).ConfigureAwait(false);
            using var engineLock = PalLockManager.AcquireEngineLock(context.RepoRoot, "integration-prepare");
            var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(godotPath, context.RepoRoot, cancellationToken).ConfigureAwait(false);
            await RunDotnetTestStepAsync(
                context,
                new DotnetTestStepOptions(
                    Name: "Pal.Prepare.Tests",
                    ProjectRelPath: "tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj",
                    Filter: filter,
                    EmitJunit: emitJunit,
                    GodotExe: godotExe),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task RunGameTargetAsync(
        PalCommandContext context,
        IReadOnlyList<string> categories,
        string? filter,
        string? godotPath,
        bool includeRealAssets,
        bool emitJunit = false,
        bool blameHang = false,
        bool noBuild = false,
        string lockOwner = "test-game",
        CancellationToken cancellationToken = default)
    {
        await EnsureLintOnceAsync(context, "Debug", cancellationToken).ConfigureAwait(false);
        using var engineLock = PalLockManager.AcquireEngineLock(context.RepoRoot, lockOwner);
        await EnsureGodotImportCacheAsync(context, godotPath, cancellationToken).ConfigureAwait(false);
        var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(godotPath, context.RepoRoot, cancellationToken).ConfigureAwait(false);

        var parts = new List<string>();
        var explicitRealAssets = includeRealAssets || categories.Any(c => string.Equals(c, "RealAssets", StringComparison.OrdinalIgnoreCase));
        var explicitE2E = categories.Any(c => string.Equals(c, "E2E", StringComparison.OrdinalIgnoreCase));

        if (categories.Count > 0)
        {
            var catExpr = string.Join('|', categories.Select(c => $"TestCategory={c}"));
            parts.Add($"({catExpr})");
        }

        if (!explicitRealAssets)
        {
            parts.Add("TestCategory!=RealAssets");
        }

        if (!explicitE2E)
        {
            parts.Add("TestCategory!=E2E");
        }

        if (!string.IsNullOrWhiteSpace(filter))
        {
            parts.Add($"({filter})");
        }

        var combinedFilter = string.Join('&', parts);
        var extraEnv = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!explicitRealAssets && !explicitE2E)
        {
            extraEnv["PAL_ASSETS_PACK_DIR"] = null;
        }

        await RunDotnetTestStepAsync(
            context,
            new DotnetTestStepOptions(
                Name: "Pal.Game.Tests",
                ProjectRelPath: "tests/Pal.Game.Tests/Pal.Game.Tests.csproj",
                RunSettingsRelPath: "tests/Pal.Game.Tests/game.runsettings",
                Filter: combinedFilter,
                EmitJunit: emitJunit,
                BlameHang: emitJunit || blameHang,
                NoBuild: noBuild,
                GodotExe: godotExe,
                ExtraEnv: extraEnv),
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task RunFullTestSuiteAsync(
        PalCommandContext context,
        bool coverage,
        string? godotPath,
        bool includeRealAssets,
        CancellationToken cancellationToken = default)
    {
        var logger = context.Io.LoggerFactory.CreateLogger(typeof(TestOrchestrator).FullName!);
        logger.LogInformation("Checking MSBuild dependency graph and tests/affected-map.json");
        var mapResult = await AffectedSelector.CheckMapIntegrityAsync(
            context.RepoRoot,
            AffectedSelector.DefaultMapPath,
            cancellationToken).ConfigureAwait(false);
        if (!mapResult.Passed)
        {
            throw new InvalidOperationException("Affected map self-check failed:\n - " + string.Join("\n - ", mapResult.Errors));
        }

        context.Io.StdOut.WriteLine($"PASS map self-check: {mapResult.CheckedProjects} solution projects verified.");
        await EnsureLintOnceAsync(context, "Debug", cancellationToken).ConfigureAwait(false);
        await RunUnitTargetAsync(context, null, null, coverage, emitJunit: false, cancellationToken).ConfigureAwait(false);
        await RunIntegrationTargetAsync(context, null, null, godotPath, emitJunit: false, cancellationToken).ConfigureAwait(false);
        await RunGameTargetAsync(context, Array.Empty<string>(), null, godotPath, includeRealAssets, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public static async Task RunE2ETargetAsync(
        PalCommandContext context,
        E2ERunOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!options.Gpu)
        {
            throw new InvalidOperationException(
                "Real-GPU E2E scenarios require graphical rendering: pass --gpu (E2E is local GPU-only and never runs headless).");
        }

        if (!string.IsNullOrWhiteSpace(options.Filter) &&
            (!string.IsNullOrWhiteSpace(options.Scenario) ||
             !string.IsNullOrWhiteSpace(options.Phase) ||
             !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAL_E2E_SCENARIO_PATH"))))
        {
            throw new InvalidOperationException(
                "Filtered tests do not support configured YAML budgets; use --scenario and --phase instead.");
        }

        using var engineLock = PalLockManager.AcquireEngineLock(context.RepoRoot, "test-e2e");
        using var gpuSlotLock = PalLockManager.AcquireGpuSlotLock(context.RepoRoot, "test-e2e");
        using var goldenWriteLock = options.UpdateGolden
            ? PalLockManager.AcquireGoldenWriteLock(context.RepoRoot, "test-e2e-update-golden")
            : null;

        var packConfig = ExternalAssetPackConfigResolver.Resolve(context.RepoRoot, options.AssetsPckDir);
        var assetSourceLabel = $"external-pck:{packConfig.Source}";
        Directory.CreateDirectory(packConfig.GoldensDir);
        var logger = context.Io.LoggerFactory.CreateLogger(typeof(TestOrchestrator).FullName!);
        logger.LogInformation("Using canonical external read-only .pck asset packs: Source={Source}", packConfig.Source);

        await EnsureLintOnceAsync(context, "Debug", cancellationToken).ConfigureAwait(false);
        var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(options.GodotPath, context.RepoRoot, cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(options.Filter))
        {
            await RunFilteredE2EAsync(context, options, packConfig, assetSourceLabel, godotExe, cancellationToken).ConfigureAwait(false);
            return;
        }

        var scenarioFiles = E2EScenarioBudgetParser.ResolveScenarioFiles(context.RepoRoot, options.Scenario);
        var commitSha = await ReportCommandModule.TryGetCurrentCommitShaAsync(context.RepoRoot, cancellationToken).ConfigureAwait(false);

        var e2eScenarios = new List<Dictionary<string, object?>>();
        var checksumEntries = new List<Dictionary<string, object?>>();
        string? firstFailure = null;

        foreach (var yamlFile in scenarioFiles)
        {
            var scenarioName = Path.GetFileNameWithoutExtension(yamlFile);
            var phaseBudgets = E2EScenarioBudgetParser.ReadPhaseBudgets(context.RepoRoot, yamlFile);
            var phaseCount = phaseBudgets.Phases.Count;
            var mergedFrames = new List<Dictionary<string, object?>>();
            var mergedDuration = 0.0;
            var mergedProbe = true;
            var mergedStatus = "passed";
            string? mergedError = null;
            var verificationPhases = new List<JsonElement>();

            List<int> phaseIndices;
            if (!string.IsNullOrWhiteSpace(options.Phase))
            {
                if (!int.TryParse(options.Phase.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPhase) ||
                    parsedPhase < 0 ||
                    parsedPhase >= phaseCount)
                {
                    throw new InvalidOperationException(
                        $"Invalid --phase '{options.Phase}' for scenario '{scenarioName}' (expected 0..{phaseCount - 1}).");
                }

                phaseIndices = [parsedPhase];
            }
            else
            {
                phaseIndices = Enumerable.Range(0, phaseCount).ToList();
            }

            if (phaseCount > 1)
            {
                TryDeleteDirectory(Path.Combine(context.ArtifactsDir, "raw", $"e2e-{scenarioName}"));
                TryDeleteFile(Path.Combine(context.ArtifactsDir, "trx", $"e2e-{scenarioName}.trx"));
            }

            foreach (var pIdx in phaseIndices)
            {
                var stepTag = phaseCount > 1 ? $"e2e-{scenarioName}-phase{pIdx}" : $"e2e-{scenarioName}";
                TryDeleteDirectory(Path.Combine(context.ArtifactsDir, "raw", stepTag));
                TryDeleteFile(Path.Combine(context.ArtifactsDir, "trx", $"{stepTag}.trx"));
            }

            foreach (var phaseIdx in phaseIndices)
            {
                var stepName = phaseCount > 1 ? $"e2e-{scenarioName}-phase{phaseIdx}" : $"e2e-{scenarioName}";
                var stepFailed = false;
                var phaseEnv = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["PAL_ASSETS_PACK_DIR"] = packConfig.PackDir,
                    ["PAL_E2E_SCENARIO_PATH"] = yamlFile,
                    ["PAL_E2E_PHASE_INDEX"] = phaseIdx.ToString(CultureInfo.InvariantCulture),
                    ["PAL_E2E_ARTIFACTS_DIR"] = context.ArtifactsDir,
                    ["PAL_UI_QA_PANEL"] = options.UiPanel ?? string.Empty,
                    ["PAL_UI_QA_REJECT_STATUS"] = options.RejectStatus ?? string.Empty,
                    ["PAL_E2E_GOLDEN_DIR"] = options.UiPanel == null ? packConfig.GoldensDir
                        : Path.Combine(context.RepoRoot, ".artifacts", "goldens"),
                    ["PAL_E2E_UPDATE_GOLDEN"] = options.UpdateGolden ? "1" : "0",
                    ["PAL_E2E_DEV_SNAPSHOT"] = options.DevSnapshot ? "1" : "0",
                    ["PAL_E2E_RESUME_FROM"] = options.ResumeFrom ?? string.Empty,
                    ["PAL_E2E_COMMIT_SHA"] = commitSha,
                    ["PAL_E2E_AUDIO_MANIFEST"] = packConfig.AudioManifestUri,
                    ["PAL_E2E_CUTSCENE_MANIFEST"] = packConfig.CutsceneManifestUri,
                    ["PAL_E2E_CAMPAIGN_DATA"] = packConfig.CampaignDataUri,
                };

                try
                {
                    await RunDotnetTestStepAsync(
                        context,
                        new DotnetTestStepOptions(
                            Name: stepName,
                            ProjectRelPath: "tests/Pal.Game.Tests/Pal.Game.Tests.csproj",
                            RunSettingsRelPath: "tests/Pal.Game.Tests/e2e-gpu.runsettings",
                            SessionTimeoutMs: phaseBudgets.Phases[phaseIdx].SessionTimeoutMs,
                            Filter: "FullyQualifiedName=Pal.Game.Tests.E2E.E2EScenarioSuite.Run_configured_yaml_scenario",
                            NoBuild: options.NoBuild,
                            CheckL1Anomalies: true,
                            GodotExe: godotExe,
                            ExtraEnv: phaseEnv),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    stepFailed = true;
                    mergedStatus = "failed";
                    mergedError = ex.Message;
                    firstFailure ??= mergedError;
                }

                var resFile = Path.Combine(context.ArtifactsDir, "e2e-results", $"{scenarioName}.phase{phaseIdx}.json");
                if (File.Exists(resFile))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(resFile, Encoding.UTF8));
                    var phaseRes = doc.RootElement.Clone();
                    verificationPhases.Add(phaseRes);

                    if (phaseRes.TryGetProperty("DurationSec", out var durEl) && durEl.TryGetDouble(out var d))
                    {
                        mergedDuration += d;
                    }

                    if (phaseRes.TryGetProperty("ProbePassed", out var ppEl) && ppEl.ValueKind == JsonValueKind.False)
                    {
                        mergedProbe = false;
                    }

                    if (phaseRes.TryGetProperty("Status", out var stEl) &&
                        !string.Equals(stEl.GetString(), "passed", StringComparison.OrdinalIgnoreCase))
                    {
                        mergedStatus = "failed";
                        if (phaseRes.TryGetProperty("Error", out var errEl) && errEl.ValueKind == JsonValueKind.String)
                        {
                            mergedError = errEl.GetString();
                        }
                    }

                    if (phaseRes.TryGetProperty("Frames", out var framesEl) && framesEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var fr in framesEl.EnumerateArray())
                        {
                            var frameName = fr.TryGetProperty("FrameName", out var fn) ? fn.GetString() ?? string.Empty : string.Empty;
                            var fStatus = fr.TryGetProperty("Status", out var fs) ? fs.GetString() ?? string.Empty : string.Empty;
                            var fErr = fr.TryGetProperty("Error", out var fe) && fe.ValueKind == JsonValueKind.String ? fe.GetString() : null;
                            var actualPath = fr.TryGetProperty("ActualPath", out var ap) ? ap.GetString() ?? string.Empty : string.Empty;
                            var actualSha = fr.TryGetProperty("ActualSha256", out var asha) ? asha.GetString() ?? string.Empty : string.Empty;
                            var goldenSha = fr.TryGetProperty("GoldenSha256", out var gsha) && gsha.ValueKind == JsonValueKind.String ? gsha.GetString() : null;
                            var diffPath = fr.TryGetProperty("DiffPath", out var dp) && dp.ValueKind == JsonValueKind.String ? dp.GetString() : null;
                            var diffPct = fr.TryGetProperty("DiffPercent", out var dpct) && dpct.TryGetDouble(out var dv) ? dv : 0.0;
                            var tolPct = fr.TryGetProperty("TolerancePercent", out var tpct) && tpct.TryGetDouble(out var tv) ? tv : 1.0;
                            JsonElement? verificationEl = fr.TryGetProperty("Verification", out var ver) ? ver.Clone() : null;

                            mergedFrames.Add(new Dictionary<string, object?>
                            {
                                ["frameName"] = frameName,
                                ["status"] = fStatus,
                                ["error"] = fErr,
                                ["actualPath"] = actualPath,
                                ["actualSha256"] = actualSha,
                                ["goldenSha256"] = goldenSha,
                                ["diffPath"] = diffPath,
                                ["diffPercent"] = diffPct,
                                ["tolerancePercent"] = tolPct,
                                ["verification"] = verificationEl,
                            });

                            checksumEntries.Add(new Dictionary<string, object?>
                            {
                                ["scenario"] = scenarioName,
                                ["frame"] = frameName,
                                ["actualPath"] = actualPath,
                                ["actualSha256"] = actualSha,
                                ["goldenSha256"] = goldenSha,
                                ["diffPercent"] = diffPct,
                                ["status"] = fStatus,
                                ["verification"] = verificationEl,
                            });
                        }
                    }
                }
                else if (stepFailed)
                {
                    mergedProbe = false;
                }

                if (stepFailed)
                {
                    break;
                }
            }

            var verification = TestReportEngine.MergeE2EVerificationScope(verificationPhases, phaseCount);
            e2eScenarios.Add(new Dictionary<string, object?>
            {
                ["verificationMode"] = verification.VerificationMode,
                ["gameplayEligible"] = verification.GameplayEligible,
                ["containsPresentation"] = verification.ContainsPresentation,
                ["scopeComplete"] = verification.ScopeComplete,
                ["scopeMeaning"] = verification.ScopeMeaning,
                ["verificationScopes"] = verification.VerificationScopes,
                ["scenario"] = scenarioName,
                ["phases"] = phaseCount,
                ["status"] = mergedStatus,
                ["probePassed"] = mergedProbe,
                ["durationSec"] = Math.Round(mergedDuration, 2),
                ["error"] = mergedError,
                ["frames"] = mergedFrames,
            });
        }

        var checksumPath = Path.Combine(context.ArtifactsDir, "checksums.json");
        File.WriteAllText(checksumPath, JsonSerializer.Serialize(checksumEntries, IndentedJson) + "\n", Utf8NoBom);

        var contactSheetRel = File.Exists(Path.Combine(context.ArtifactsDir, "contact-sheet.png")) ? "contact-sheet.png" : null;
        var consumedAssetsPath = Path.Combine(context.ArtifactsDir, "consumed-assets.json");
        // Title-only review never enters the world, while single in-game panels skip the intro.
        IReadOnlyList<string> gateProfiles = options.UiPanel switch
        {
            null or "all" => ConsumedAssetsGate.ResolveE2ELayerCProfiles(options.Scenario, scenarioFiles),
            "title" => ["title"],
            _ => ["menu"]
        };

        var gameplayPassed = e2eScenarios.Count(s =>
            string.Equals(s["status"] as string, "passed", StringComparison.OrdinalIgnoreCase) &&
            s["gameplayEligible"] is true);
        var presentationPassed = e2eScenarios.Count(s =>
            string.Equals(s["status"] as string, "passed", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(s["verificationMode"] as string, "presentation", StringComparison.Ordinal));

        context.E2E = new Dictionary<string, object?>
        {
            ["mode"] = "yaml",
            ["assetSource"] = assetSourceLabel,
            ["cacheKey"] = packConfig.CacheKey,
            ["updateGolden"] = options.UpdateGolden,
            ["l1Passed"] = firstFailure is null && context.L1Anomalies.Count == 0,
            ["l1Anomalies"] = context.L1Anomalies.ToList(),
            ["contactSheet"] = contactSheetRel,
            ["checksums"] = "checksums.json",
            ["scenarios"] = e2eScenarios,
            ["verificationCounts"] = new Dictionary<string, int>
            {
                ["gameplayPassed"] = gameplayPassed,
                ["presentationPassed"] = presentationPassed,
            },
        };

        if (firstFailure is not null)
        {
            context.FailureStatusOverride = "failed";
            throw new InvalidOperationException(firstFailure);
        }

        if (File.Exists(consumedAssetsPath))
        {
            ConsumedAssetsGate.Validate(consumedAssetsPath, profiles: gateProfiles, output: context.Io.StdOut);
        }
        else if (e2eScenarios.Count > 0 && e2eScenarios.All(s => string.Equals(s["status"] as string, "passed", StringComparison.OrdinalIgnoreCase)))
        {
            context.FailureStatusOverride = "failed";
            throw new InvalidOperationException(
                $"Layer C consumed-assets gate failed: expected sanitized consumed-assets.json at {consumedAssetsPath} after passing E2E scenarios.");
        }
    }

    private static async Task RunFilteredE2EAsync(
        PalCommandContext context,
        E2ERunOptions options,
        ExternalAssetPackConfig packConfig,
        string assetSourceLabel,
        string godotExe,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var filteredStatus = "passed";
        string? filteredError = null;

        try
        {
            await RunDotnetTestStepAsync(
                context,
                new DotnetTestStepOptions(
                    Name: "e2e-filtered",
                    ProjectRelPath: "tests/Pal.Game.Tests/Pal.Game.Tests.csproj",
                    RunSettingsRelPath: "tests/Pal.Game.Tests/e2e-gpu.runsettings",
                    Filter: options.Filter,
                    NoBuild: options.NoBuild,
                    CheckL1Anomalies: true,
                    GodotExe: godotExe,
                    ExtraEnv: new Dictionary<string, string?>(StringComparer.Ordinal)
                    {
                        ["PAL_ASSETS_PACK_DIR"] = packConfig.PackDir,
                        ["PAL_E2E_UPDATE_GOLDEN"] = options.UpdateGolden ? "1" : "0",
                    }),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            filteredStatus = "failed";
            filteredError = ex.Message;
        }
        finally
        {
            sw.Stop();
        }

        var checksumPath = Path.Combine(context.ArtifactsDir, "checksums.json");
        if (!File.Exists(checksumPath))
        {
            File.WriteAllText(checksumPath, "[]\n", Utf8NoBom);
        }

        var contactSheetRel = File.Exists(Path.Combine(context.ArtifactsDir, "contact-sheet.png")) ? "contact-sheet.png" : null;
        context.E2E = new Dictionary<string, object?>
        {
            ["mode"] = "filtered",
            ["filter"] = options.Filter,
            ["assetSource"] = assetSourceLabel,
            ["cacheKey"] = packConfig.CacheKey,
            ["updateGolden"] = options.UpdateGolden,
            ["l1Passed"] = string.Equals(filteredStatus, "passed", StringComparison.Ordinal) && context.L1Anomalies.Count == 0,
            ["l1Anomalies"] = context.L1Anomalies.ToList(),
            ["contactSheet"] = contactSheetRel,
            ["checksums"] = "checksums.json",
            ["scenarios"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["scenario"] = "e2e-filtered",
                    ["phases"] = 1,
                    ["status"] = filteredStatus,
                    ["probePassed"] = string.Equals(filteredStatus, "passed", StringComparison.Ordinal),
                    ["durationSec"] = Math.Round(sw.Elapsed.TotalSeconds, 2),
                    ["error"] = filteredError,
                    ["frames"] = Array.Empty<object>(),
                },
            },
        };

        if (filteredError is not null)
        {
            context.FailureStatusOverride = "failed";
            throw new InvalidOperationException(filteredError);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            try { Directory.Delete(path, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void TryDeleteFile(string path)
    {
        if (File.Exists(path))
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}

public sealed class OrchestratedAffectedTargetRunner : IAffectedTargetRunner
{
    public async Task ExecuteAsync(
        PalCommandContext context,
        AffectedSelectionResult selection,
        AffectedExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        var targets = selection.Targets;
        if (!string.Equals(selection.Mode, "full", StringComparison.OrdinalIgnoreCase) &&
            (targets.Contains("prepare", StringComparer.OrdinalIgnoreCase) ||
             targets.Any(t => t.StartsWith("game:", StringComparison.OrdinalIgnoreCase))))
        {
            await TestOrchestrator.EnsureLintOnceAsync(context, "Debug", cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(selection.Mode, "full", StringComparison.OrdinalIgnoreCase))
        {
            await TestOrchestrator.RunFullTestSuiteAsync(
                context,
                options.Coverage,
                options.GodotPath,
                options.IncludeRealAssets,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (targets.Contains("core-unit", StringComparer.OrdinalIgnoreCase))
        {
            await TestOrchestrator.RunUnitTargetAsync(context, "core", options.Filter, options.Coverage, cancellationToken: cancellationToken).ConfigureAwait(false);
            await TestOrchestrator.RunUnitTargetAsync(context, "build", options.Filter, options.Coverage, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("gas-unit", StringComparer.OrdinalIgnoreCase))
        {
            await TestOrchestrator.RunUnitTargetAsync(context, "gas", options.Filter, options.Coverage, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("extract-unit", StringComparer.OrdinalIgnoreCase))
        {
            await TestOrchestrator.RunUnitTargetAsync(context, "extract", options.Filter, options.Coverage, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("solver-unit", StringComparer.OrdinalIgnoreCase))
        {
            await TestOrchestrator.RunUnitTargetAsync(context, "solver", options.Filter, options.Coverage, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("solver-integration", StringComparer.OrdinalIgnoreCase))
        {
            await TestOrchestrator.RunIntegrationTargetAsync(context, "solver", options.Filter, null, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("extract-integration", StringComparer.OrdinalIgnoreCase))
        {
            await TestOrchestrator.RunIntegrationTargetAsync(context, "extract", options.Filter, options.GodotPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("prepare", StringComparer.OrdinalIgnoreCase))
        {
            await TestOrchestrator.RunIntegrationTargetAsync(context, "prepare", options.Filter, options.GodotPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var gameTargets = targets.Where(t => t.StartsWith("game:", StringComparison.OrdinalIgnoreCase)).ToList();
        if (gameTargets.Count > 0)
        {
            var categories = gameTargets.Contains("game:*", StringComparer.OrdinalIgnoreCase)
                ? Array.Empty<string>()
                : gameTargets.Select(t => t[5..]).ToArray();

            await TestOrchestrator.RunGameTargetAsync(
                context,
                categories,
                options.Filter,
                options.GodotPath,
                options.IncludeRealAssets,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }
}
