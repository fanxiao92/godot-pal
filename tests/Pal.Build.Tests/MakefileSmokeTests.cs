using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class MakefileSmokeTests
{
    private static readonly string[] IsolatedMakeEnvironmentVariables =
    [
        // GNU Make sub-make propagation variables
        "MAKEFLAGS",
        "MAKEOVERRIDES",
        "MFLAGS",
        "MAKELEVEL",
        "GNUMAKEFLAGS",

        // Root Makefile ?= selection and override variables
        "DOTNET",
        "CONFIG",
        "PROJECT",
        "FILTER",
        "BASE",
        "GODOT_PATH",
        "PLATFORM",
        "DESTINATION",
        "CATEGORY",
        "SCENARIO",
        "PANEL",
        "PHASE",
        "FROM",
        "FORMAT",
        "OUT",
        "ORACLE_ACTION",
        "ONLY",
        "OUT_DIR",
        "ASSETS_PCK_DIR",
        "VERSION",
        "VERSION_CODE",
        "SIGNING",
        "PREPARE_ASSETS",
        "EMBED_ASSETS",
        "JDK_HOME",
        "ANDROID_SDK",
        "TEMPLATES_DIR",
        "ARGS",
    ];

    private static IEnumerable<KeyValuePair<string, string?>> BuildIsolatedMakeEnvironment(
        IEnumerable<KeyValuePair<string, string?>>? outerEnvironment = null)
    {
        if (outerEnvironment is not null)
        {
            foreach (var pair in outerEnvironment)
            {
                yield return pair;
            }
        }

        foreach (var variable in IsolatedMakeEnvironmentVariables)
        {
            yield return new KeyValuePair<string, string?>(variable, null);
        }
    }

    private static Task<ProcessRunResult> RunMakeAsync(params string[] args)
    {
        return RunMakeWithOuterEnvironmentAsync(outerEnvironment: null, args);
    }

    private static Task<ProcessRunResult> RunMakeWithOuterEnvironmentAsync(
        IEnumerable<KeyValuePair<string, string?>>? outerEnvironment,
        params string[] args)
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        return PalCliProcessRunner.RunProcessAsync(
            "make",
            args,
            repoRoot,
            BuildIsolatedMakeEnvironment(outerEnvironment));
    }

    [Fact]
    public async Task MakeHelp_ListsCoreTargetsAndVariables()
    {
        var result = await RunMakeAsync("help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("lint", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("unit", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("integration", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("affected", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("check-map", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("check-arch", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("check-ledger", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("tabledata-gen", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("check-tabledata", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("tabledata-setup-git-diff", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("godot-install", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("godot-install-templates", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("godot-locate", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("godot-import", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("demo-verify", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("game", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("e2e", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("full", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("report", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ci-dotnet", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ci-prepare", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ci-game", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("inspect", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("solve-battle", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("oracle", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("sync-skills", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-stage", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-prepare", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-pack", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-status", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-audit", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-inspect", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("package-win64", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("package-android", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("android-doctor", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PROJECT", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("FILTER", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("BASE", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ARGS", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("GODOT_PATH", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PLATFORM", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("DESTINATION", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ORACLE_ACTION", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("VERSION", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("VERSION_CODE", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("SIGNING", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PREPARE_ASSETS", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("EMBED_ASSETS", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("JDK_HOME", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ANDROID_SDK", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("TEMPLATES_DIR", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_AffectedAndArchTargets_ExpandPalCliCommandsCleanly()
    {
        var affectedDefault = await RunMakeAsync("-n", "affected");
        Assert.Equal(0, affectedDefault.ExitCode);
        Assert.Contains("dotnet run --project tools/Pal.Build/Pal.Build.csproj --configuration Debug --artifacts-path .artifacts/pal-build-host -- test affected", affectedDefault.StdOut, StringComparison.Ordinal);

        var affectedScoped = await RunMakeAsync("-n", "affected", "BASE=origin/main", "OUT=.artifacts/plan", "FILTER=Smoke", "ARGS=--explain");
        Assert.Contains("--out \".artifacts/plan\"", affectedScoped.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"Smoke\"", affectedScoped.StdOut, StringComparison.Ordinal);
        Assert.Equal(0, affectedScoped.ExitCode);
        Assert.Contains("--base \"origin/main\"", affectedScoped.StdOut, StringComparison.Ordinal);
        Assert.Contains("--explain", affectedScoped.StdOut, StringComparison.Ordinal);

        var checkMap = await RunMakeAsync("-n", "check-map");
        Assert.Equal(0, checkMap.ExitCode);
        Assert.Contains("test check-map", checkMap.StdOut, StringComparison.Ordinal);

        var checkArch = await RunMakeAsync("-n", "check-arch", "OUT=.artifacts/arch");
        Assert.Contains("--out \".artifacts/arch\"", checkArch.StdOut, StringComparison.Ordinal);
        Assert.Equal(0, checkArch.ExitCode);
        Assert.Contains("test check-arch", checkArch.StdOut, StringComparison.Ordinal);

        var checkLedger = await RunMakeAsync("-n", "check-ledger", "ARGS=--update");
        Assert.Equal(0, checkLedger.ExitCode);
        Assert.Contains("test check-ledger", checkLedger.StdOut, StringComparison.Ordinal);
        Assert.Contains("--update", checkLedger.StdOut, StringComparison.Ordinal);

        var lintGuard = await RunMakeAsync("-n", "lint-guard");
        Assert.Equal(0, lintGuard.ExitCode);
        Assert.Contains("test lint-guard", lintGuard.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_Lint_ExpandsMandatoryAnalyzersTargetsAndOverrides()
    {
        var defaultResult = await RunMakeAsync("-n", "lint");
        Assert.Equal(0, defaultResult.ExitCode);
        Assert.Contains("dotnet build tests/Pal.Game.Tests/Pal.Game.Tests.csproj", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--configuration Debug", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("-t:Rebuild", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("-p:BuildProjectReferences=true", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("-p:RunAnalyzers=true", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("-p:RunAnalyzersDuringBuild=true", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("-p:EnableNETAnalyzers=true", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("-p:NoWarn=NU1605", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("-p:WarningsAsErrors=PAL0007", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tools/Pal.Build/Lint.targets", defaultResult.StdOut, StringComparison.Ordinal);

        var releaseResult = await RunMakeAsync("-n", "lint", "CONFIG=Release", "ARGS=--no-restore");
        Assert.Equal(0, releaseResult.ExitCode);
        Assert.Contains("--configuration Release", releaseResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--no-restore", releaseResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_Unit_ExpandsAllPureUnitProjectsAndSupportsProjectFilterArgs()
    {
        var allResult = await RunMakeAsync("-n", "unit");
        Assert.Equal(0, allResult.ExitCode);
        Assert.Contains("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--settings tests/unit.runsettings", allResult.StdOut, StringComparison.Ordinal);

        var scopedResult = await RunMakeAsync("-n", "unit", "PROJECT=core", "FILTER=FullyQualifiedName~Smoke", "ARGS=--no-build");
        Assert.Equal(0, scopedResult.ExitCode);
        Assert.Contains("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Extract.UnitTests.csproj", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"FullyQualifiedName~Smoke\"", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--no-build", scopedResult.StdOut, StringComparison.Ordinal);

        var gasScopedResult = await RunMakeAsync("-n", "unit", "PROJECT=gas");
        Assert.Equal(0, gasScopedResult.ExitCode);
        Assert.Contains("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", gasScopedResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Core.UnitTests.csproj", gasScopedResult.StdOut, StringComparison.Ordinal);

        var inventoryScopedResult = await RunMakeAsync("-n", "unit", "PROJECT=inventory");
        Assert.Equal(0, inventoryScopedResult.ExitCode);
        Assert.Contains("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", inventoryScopedResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Core.UnitTests.csproj", inventoryScopedResult.StdOut, StringComparison.Ordinal);

        var interactionScopedResult = await RunMakeAsync("-n", "unit", "PROJECT=interaction");
        Assert.Equal(0, interactionScopedResult.ExitCode);
        Assert.Contains("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", interactionScopedResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Core.UnitTests.csproj", interactionScopedResult.StdOut, StringComparison.Ordinal);

        var narrativeScopedResult = await RunMakeAsync("-n", "unit", "PROJECT=narrative");
        Assert.Equal(0, narrativeScopedResult.ExitCode);
        Assert.Contains("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", narrativeScopedResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Core.UnitTests.csproj", narrativeScopedResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_Integration_ExpandsPureDotNetSubsetAndSupportsProjectFilterArgs()
    {
        var allResult = await RunMakeAsync("-n", "integration");
        Assert.Equal(0, allResult.ExitCode);
        Assert.Contains("tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj", allResult.StdOut, StringComparison.Ordinal);

        var scopedResult = await RunMakeAsync("-n", "integration", "PROJECT=build", "FILTER=FullyQualifiedName~Lint", "ARGS=--no-build");
        Assert.Equal(0, scopedResult.ExitCode);
        Assert.Contains("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Extract.IntegrationTests.csproj", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"FullyQualifiedName~Lint\"", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--no-build", scopedResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_OuterProjectAndMakeOverrides_DoNotPolluteDefaultUnitAndIntegrationTargets()
    {
        KeyValuePair<string, string?>[] outerMakeEnv =
        [
            new("PROJECT", "build"),
            new("FILTER", "FullyQualifiedName~OuterContamination"),
            new("ARGS", "--outer-contaminated-arg"),
            new("CONFIG", "Release"),
            new("MAKEFLAGS", "w -- PROJECT=build FILTER=FullyQualifiedName~OuterContamination"),
            new("MAKEOVERRIDES", "PROJECT=build FILTER=FullyQualifiedName~OuterContamination"),
            new("MFLAGS", "-w"),
            new("MAKELEVEL", "1"),
            new("GNUMAKEFLAGS", " -- PROJECT=build"),
            new("PAL_SMOKE_USER_ENV_PRESERVED", "keep-me"),
        ];

        var defaultUnit = await RunMakeWithOuterEnvironmentAsync(outerMakeEnv, "-n", "unit");
        Assert.Equal(0, defaultUnit.ExitCode);
        Assert.Contains("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("--configuration Debug", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("OuterContamination", defaultUnit.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--outer-contaminated-arg", defaultUnit.StdOut, StringComparison.Ordinal);

        var defaultIntegration = await RunMakeWithOuterEnvironmentAsync(outerMakeEnv, "-n", "integration");
        Assert.Equal(0, defaultIntegration.ExitCode);
        Assert.Contains("tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", defaultIntegration.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj", defaultIntegration.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", defaultIntegration.StdOut, StringComparison.Ordinal);
        Assert.Contains("--configuration Debug", defaultIntegration.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("OuterContamination", defaultIntegration.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--outer-contaminated-arg", defaultIntegration.StdOut, StringComparison.Ordinal);

        var explicitUnit = await RunMakeWithOuterEnvironmentAsync(outerMakeEnv, "-n", "unit", "PROJECT=core", "FILTER=FullyQualifiedName~ExplicitUnit");
        Assert.Equal(0, explicitUnit.ExitCode);
        Assert.Contains("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", explicitUnit.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", explicitUnit.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"FullyQualifiedName~ExplicitUnit\"", explicitUnit.StdOut, StringComparison.Ordinal);

        var explicitIntegration = await RunMakeWithOuterEnvironmentAsync(outerMakeEnv, "-n", "integration", "PROJECT=build", "FILTER=FullyQualifiedName~ExplicitInt");
        Assert.Equal(0, explicitIntegration.ExitCode);
        Assert.Contains("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", explicitIntegration.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", explicitIntegration.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"FullyQualifiedName~ExplicitInt\"", explicitIntegration.StdOut, StringComparison.Ordinal);

        var psi = ProcessRunner.CreateStartInfo(
            "make",
            ["-n", "unit"],
            PalCliProcessRunner.FindRepositoryRoot(),
            BuildIsolatedMakeEnvironment(outerMakeEnv));
        Assert.False(psi.Environment.ContainsKey("PROJECT"));
        Assert.False(psi.Environment.ContainsKey("MAKEFLAGS"));
        Assert.False(psi.Environment.ContainsKey("MAKEOVERRIDES"));
        Assert.False(psi.Environment.ContainsKey("MFLAGS"));
        Assert.False(psi.Environment.ContainsKey("MAKELEVEL"));
        Assert.False(psi.Environment.ContainsKey("GNUMAKEFLAGS"));
        Assert.False(psi.Environment.ContainsKey("FILTER"));
        Assert.Equal("keep-me", psi.Environment["PAL_SMOKE_USER_ENV_PRESERVED"]);
        Assert.True(psi.Environment.ContainsKey("PATH"));
    }

    [Fact]
    public async Task MakeDryRun_GodotTargets_ExpandPalCliSubcommandsAndOptionalVariables()
    {
        var installDefault = await RunMakeAsync("-n", "godot-install");
        Assert.Equal(0, installDefault.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", installDefault.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- godot install --platform auto", installDefault.StdOut, StringComparison.Ordinal);

        var installCustom = await RunMakeAsync("-n", "godot-install", "PLATFORM=linux", "DESTINATION=/tmp/godot", "ARGS=--json");
        Assert.Equal(0, installCustom.ExitCode);
        Assert.Contains("-- godot install --platform linux", installCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--destination \"/tmp/godot\"", installCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", installCustom.StdOut, StringComparison.Ordinal);

        var templatesCustom = await RunMakeAsync("-n", "godot-install-templates", "DESTINATION=/tmp/tpl");
        Assert.Equal(0, templatesCustom.ExitCode);
        Assert.Contains("-- godot install-templates", templatesCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--destination \"/tmp/tpl\"", templatesCustom.StdOut, StringComparison.Ordinal);

        var locateCustom = await RunMakeAsync("-n", "godot-locate", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, locateCustom.ExitCode);
        Assert.Contains("-- godot locate", locateCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", locateCustom.StdOut, StringComparison.Ordinal);

        var importCustom = await RunMakeAsync("-n", "godot-import", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, importCustom.ExitCode);
        Assert.Contains("-- godot import", importCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", importCustom.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_TestOrchestrationAndCiAndReportTargets_ExpandCleanly()
    {
        var intPrepare = await RunMakeAsync("-n", "integration", "PROJECT=prepare", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, intPrepare.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", intPrepare.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- test integration --project prepare", intPrepare.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", intPrepare.StdOut, StringComparison.Ordinal);

        var gameRun = await RunMakeAsync("-n", "game", "CATEGORY=Smoke", "FILTER=World", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, gameRun.ExitCode);
        Assert.Contains("-- test game", gameRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--category \"Smoke\"", gameRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"World\"", gameRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", gameRun.StdOut, StringComparison.Ordinal);

        var e2eRun = await RunMakeAsync("-n", "e2e", "SCENARIO=world-new-game-cross-scene", "PHASE=0");
        Assert.Equal(0, e2eRun.ExitCode);
        Assert.Contains("-- test e2e --gpu", e2eRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--scenario \"world-new-game-cross-scene\"", e2eRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--phase \"0\"", e2eRun.StdOut, StringComparison.Ordinal);

        var fullRun = await RunMakeAsync("-n", "full");
        Assert.Equal(0, fullRun.ExitCode);
        Assert.Contains("-- test full", fullRun.StdOut, StringComparison.Ordinal);

        var reportRun = await RunMakeAsync("-n", "report", "FROM=.artifacts/pal/run1", "FORMAT=summary", "OUT=report.md");
        Assert.Equal(0, reportRun.ExitCode);
        Assert.Contains("-- report", reportRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--from \".artifacts/pal/run1\"", reportRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--format \"summary\"", reportRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--out \"report.md\"", reportRun.StdOut, StringComparison.Ordinal);

        var ciDotnet = await RunMakeAsync("-n", "ci-dotnet");
        Assert.Equal(0, ciDotnet.ExitCode);
        Assert.Contains("-- ci dotnet", ciDotnet.StdOut, StringComparison.Ordinal);

        var ciPrepare = await RunMakeAsync("-n", "ci-prepare", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, ciPrepare.ExitCode);
        Assert.Contains("-- ci prepare", ciPrepare.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", ciPrepare.StdOut, StringComparison.Ordinal);

        var ciGame = await RunMakeAsync("-n", "ci-game", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, ciGame.ExitCode);
        Assert.Contains("-- ci game", ciGame.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", ciGame.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_HelperTargets_ExpandPalCliSubcommandsAndPassthroughArgs()
    {
        var inspectRes = await RunMakeAsync("-n", "inspect", "ARGS=--scene 4");
        Assert.Equal(0, inspectRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", inspectRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- inspect --scene 4", inspectRes.StdOut, StringComparison.Ordinal);

        var solverRes = await RunMakeAsync("-n", "solve-battle", "ARGS=--input setup.json");
        Assert.Equal(0, solverRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", solverRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- solve-battle --input setup.json", solverRes.StdOut, StringComparison.Ordinal);

        var oracleDefault = await RunMakeAsync("-n", "oracle");
        Assert.Equal(0, oracleDefault.ExitCode);
        Assert.Contains("-- oracle status", oracleDefault.StdOut, StringComparison.Ordinal);

        var oracleCustom = await RunMakeAsync("-n", "oracle", "ORACLE_ACTION=compose-review", "ARGS=--bundle-manifest m.json");
        Assert.Equal(0, oracleCustom.ExitCode);
        Assert.Contains("-- oracle compose-review --bundle-manifest m.json", oracleCustom.StdOut, StringComparison.Ordinal);

        var syncRes = await RunMakeAsync("-n", "sync-skills");
        Assert.Equal(0, syncRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", syncRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- sync-skills", syncRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_AssetsTargets_ExpandPalCliSubcommandsAndOptionalVariables()
    {
        var stageDefault = await RunMakeAsync("-n", "assets-stage");
        Assert.Equal(0, stageDefault.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", stageDefault.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- assets stage", stageDefault.StdOut, StringComparison.Ordinal);

        var stageCustom = await RunMakeAsync("-n", "assets-stage", "GODOT_PATH=/tmp/godot-bin", "ARGS=--json");
        Assert.Equal(0, stageCustom.ExitCode);
        Assert.Contains("-- assets stage", stageCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", stageCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", stageCustom.StdOut, StringComparison.Ordinal);

        var prepareDefault = await RunMakeAsync("-n", "assets-prepare");
        Assert.Equal(0, prepareDefault.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", prepareDefault.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- assets prepare", prepareDefault.StdOut, StringComparison.Ordinal);

        var prepareCustom = await RunMakeAsync("-n", "assets-prepare", "GODOT_PATH=/tmp/godot-bin", "ARGS=--domain audio");
        Assert.Equal(0, prepareCustom.ExitCode);
        Assert.Contains("-- assets prepare", prepareCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", prepareCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--domain audio", prepareCustom.StdOut, StringComparison.Ordinal);

        var packCustom = await RunMakeAsync("-n", "assets-pack", "ONLY=audio", "OUT_DIR=/tmp/pcks", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, packCustom.ExitCode);
        Assert.Contains("-- assets pack --only audio", packCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--out-dir \"/tmp/pcks\"", packCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", packCustom.StdOut, StringComparison.Ordinal);

        var statusCustom = await RunMakeAsync("-n", "assets-status", "ASSETS_PCK_DIR=/tmp/pcks", "ARGS=--json");
        Assert.Equal(0, statusCustom.ExitCode);
        Assert.Contains("-- assets status", statusCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--assets-pck-dir \"/tmp/pcks\"", statusCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", statusCustom.StdOut, StringComparison.Ordinal);

        var auditCustom = await RunMakeAsync("-n", "assets-audit", "ASSETS_PCK_DIR=/tmp/pcks", "ARGS=--json");
        Assert.Equal(0, auditCustom.ExitCode);
        Assert.Contains("-- assets audit", auditCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--assets-pck-dir \"/tmp/pcks\"", auditCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", auditCustom.StdOut, StringComparison.Ordinal);

        var inspectCustom = await RunMakeAsync("-n", "assets-inspect", "ARGS=--json");
        Assert.Equal(0, inspectCustom.ExitCode);
        Assert.Contains("-- assets inspect", inspectCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", inspectCustom.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_PackageWin64_ExpandsPalCliCommandAndOptionalVariables()
    {
        var defaultRes = await RunMakeAsync("-n", "package-win64");
        Assert.Equal(0, defaultRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- package win64", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--prepare-assets", defaultRes.StdOut, StringComparison.Ordinal);

        var customRes = await RunMakeAsync(
            "-n",
            "package-win64",
            "VERSION=v1.2.3",
            "PREPARE_ASSETS=1",
            "OUT_DIR=/tmp/pkg-out",
            "GODOT_PATH=/tmp/godot-bin",
            "ARGS=--timeout-seconds 900");
        Assert.Equal(0, customRes.ExitCode);
        Assert.Contains("-- package win64", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--version \"v1.2.3\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--prepare-assets", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--out \"/tmp/pkg-out\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--timeout-seconds 900", customRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_AndroidDoctor_ExpandsPalCliCommandAndOptionalVariables()
    {
        var defaultRes = await RunMakeAsync("-n", "android-doctor");
        Assert.Equal(0, defaultRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- android doctor", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--jdk-home", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--android-sdk", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--templates-dir", defaultRes.StdOut, StringComparison.Ordinal);

        var customRes = await RunMakeAsync(
            "-n",
            "android-doctor",
            "JDK_HOME=/tmp/jdk-17",
            "ANDROID_SDK=/tmp/android-sdk",
            "TEMPLATES_DIR=/tmp/templates",
            "ARGS=--json");
        Assert.Equal(0, customRes.ExitCode);
        Assert.Contains("-- android doctor", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--jdk-home \"/tmp/jdk-17\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--android-sdk \"/tmp/android-sdk\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--templates-dir \"/tmp/templates\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", customRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_PackageAndroid_ExpandsPalCliCommandAndOptionalVariables()
    {
        var defaultRes = await RunMakeAsync("-n", "package-android");
        Assert.Equal(0, defaultRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- package android", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--signing debug", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--embed-assets", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--version-code", defaultRes.StdOut, StringComparison.Ordinal);

        var customRes = await RunMakeAsync(
            "-n",
            "package-android",
            "VERSION=v1.2.3",
            "VERSION_CODE=42001",
            "SIGNING=release",
            "EMBED_ASSETS=1",
            "OUT_DIR=/tmp/android-out",
            "GODOT_PATH=/tmp/godot-bin",
            "JDK_HOME=/tmp/jdk-17",
            "ANDROID_SDK=/tmp/android-sdk",
            "TEMPLATES_DIR=/tmp/templates",
            "ARGS=--timeout-seconds 1200");
        Assert.Equal(0, customRes.ExitCode);
        Assert.Contains("-- package android", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--version \"v1.2.3\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--version-code \"42001\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--signing release", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--embed-assets", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--out \"/tmp/android-out\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--jdk-home \"/tmp/jdk-17\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--android-sdk \"/tmp/android-sdk\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--templates-dir \"/tmp/templates\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--timeout-seconds 1200", customRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Makefile_ContainsZeroShellDialectInRecipes()
    {
        var makefilePath = Path.Combine(PalCliProcessRunner.FindRepositoryRoot(), "Makefile");
        Assert.True(File.Exists(makefilePath), $"Expected Makefile at {makefilePath}");

        var bytes = File.ReadAllBytes(makefilePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "Makefile must be UTF-8 without BOM.");

        var lines = File.ReadAllLines(makefilePath);
        foreach (var line in lines)
        {
            Assert.DoesNotContain("$(shell", line, StringComparison.Ordinal);
            if (!line.StartsWith('\t'))
            {
                continue;
            }

            var trimmed = line.TrimStart('\t');
            if (trimmed.StartsWith("$(info", StringComparison.Ordinal) || trimmed.StartsWith("$(error", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.DoesNotContain("&&", trimmed, StringComparison.Ordinal);
            Assert.DoesNotContain("||", trimmed, StringComparison.Ordinal);
            Assert.DoesNotContain(";", trimmed, StringComparison.Ordinal);
            Assert.DoesNotContain("`", trimmed, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\b(export|mkdir|rm)\s", trimmed);
        }
    }

    [Fact]
    public void HostIsolationGuard_RejectsWindowsExecutionInsideSolutionPalBuildBin_AndAllowsIsolatedArtifacts()
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var solutionBinAssembly = Path.Combine(repoRoot, "tools", "Pal.Build", "bin", "Debug", "net10.0", "Pal.Build.dll");
        var isolatedHostAssembly = Path.Combine(repoRoot, ".artifacts", "pal-build-host", "bin", "Pal.Build", "debug", "Pal.Build.dll");
        var testCliAssembly = Path.Combine(repoRoot, "tests", "Pal.Build.Tests", "bin", "Debug", "net10.0", "cli", "Pal.Build.dll");

        var error = Assert.Throws<InvalidOperationException>(() =>
            Pal.Build.Testing.TestOrchestrator.EnsureHostIsolatedFromSolutionOutput(repoRoot, solutionBinAssembly, isWindows: true));
        Assert.Contains("--artifacts-path .artifacts/pal-build-host", error.Message, StringComparison.Ordinal);

        Pal.Build.Testing.TestOrchestrator.EnsureHostIsolatedFromSolutionOutput(repoRoot, isolatedHostAssembly, isWindows: true);
        Pal.Build.Testing.TestOrchestrator.EnsureHostIsolatedFromSolutionOutput(repoRoot, testCliAssembly, isWindows: true);
        Pal.Build.Testing.TestOrchestrator.EnsureHostIsolatedFromSolutionOutput(repoRoot, solutionBinAssembly, isWindows: false);
    }

    [Fact]
    public async Task MakeDryRun_TableDataTargetsAndUnitProject_DelegateCorrectly()
    {
        var genRes = await RunMakeAsync("-n", "tabledata-gen");
        Assert.Equal(0, genRes.ExitCode);
        Assert.Contains("-- tabledata gen", genRes.StdOut, StringComparison.Ordinal);

        var checkRes = await RunMakeAsync("-n", "check-tabledata");
        Assert.Equal(0, checkRes.ExitCode);
        Assert.Contains("-- tabledata check", checkRes.StdOut, StringComparison.Ordinal);

        var setupDiffRes = await RunMakeAsync("-n", "tabledata-setup-git-diff");
        Assert.Equal(0, setupDiffRes.ExitCode);
        Assert.Contains("-- tabledata setup-git-diff", setupDiffRes.StdOut, StringComparison.Ordinal);

        var unitRes = await RunMakeAsync("-n", "unit", "PROJECT=tabledata");
        Assert.Equal(0, unitRes.ExitCode);
        Assert.Contains("tests/Pal.Gameplay.TableData.UnitTests/Pal.Gameplay.TableData.UnitTests.csproj", unitRes.StdOut, StringComparison.Ordinal);

        var rpgUnitRes = await RunMakeAsync("-n", "unit", "PROJECT=rpg");
        Assert.Equal(0, rpgUnitRes.ExitCode);
        Assert.Contains("tests/Pal.Rpg.Tests/Pal.Rpg.Tests.csproj", rpgUnitRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeDryRun_DemoVerify_DelegatesToPalBuildAndForwardsOptions()
    {
        var defaultRes = await RunMakeAsync("-n", "demo-verify");
        Assert.Equal(0, defaultRes.ExitCode);
        Assert.Contains("-- demo verify", defaultRes.StdOut, StringComparison.Ordinal);

        var customRes = await RunMakeAsync(
            "-n",
            "demo-verify",
            "GODOT_PATH=/tmp/godot-mono",
            "OUT=/tmp/demo-out",
            "ARGS=--timeout-seconds 90");
        Assert.Equal(0, customRes.ExitCode);
        Assert.Contains("-- demo verify", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-mono\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--out \"/tmp/demo-out\"", customRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("--timeout-seconds 90", customRes.StdOut, StringComparison.Ordinal);
    }
}
