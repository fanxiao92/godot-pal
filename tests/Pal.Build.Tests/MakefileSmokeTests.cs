using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class MakefileSmokeTests
{
    private static ProcessRunResult RunMake(params string[] args)
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        return PalCliProcessRunner.RunProcess("make", args, repoRoot);
    }

    [Fact]
    public void MakeHelp_ListsCoreTargetsAndVariables()
    {
        var result = RunMake("help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("lint", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("unit", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("integration", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("affected", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("check-map", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("check-arch", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("check-ledger", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("godot-install", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("godot-install-templates", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("godot-locate", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("godot-import", result.StdOut, StringComparison.Ordinal);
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
        Assert.Contains("assets-prepare", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-pack", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-status", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-audit", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("assets-inspect", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("package-win64", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PROJECT", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("FILTER", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("BASE", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ARGS", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("GODOT_PATH", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PLATFORM", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("DESTINATION", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ORACLE_ACTION", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("VERSION", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PREPARE_ASSETS", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_AffectedAndArchTargets_ExpandPalCliCommandsCleanly()
    {
        var affectedDefault = RunMake("-n", "affected");
        Assert.Equal(0, affectedDefault.ExitCode);
        Assert.Contains("dotnet run --project tools/Pal.Build/Pal.Build.csproj --configuration Debug -- test affected", affectedDefault.StdOut, StringComparison.Ordinal);

        var affectedScoped = RunMake("-n", "affected", "BASE=origin/main", "ARGS=--explain");
        Assert.Equal(0, affectedScoped.ExitCode);
        Assert.Contains("--base \"origin/main\"", affectedScoped.StdOut, StringComparison.Ordinal);
        Assert.Contains("--explain", affectedScoped.StdOut, StringComparison.Ordinal);

        var checkMap = RunMake("-n", "check-map");
        Assert.Equal(0, checkMap.ExitCode);
        Assert.Contains("test check-map", checkMap.StdOut, StringComparison.Ordinal);

        var checkArch = RunMake("-n", "check-arch");
        Assert.Equal(0, checkArch.ExitCode);
        Assert.Contains("test check-arch", checkArch.StdOut, StringComparison.Ordinal);

        var checkLedger = RunMake("-n", "check-ledger", "ARGS=--update");
        Assert.Equal(0, checkLedger.ExitCode);
        Assert.Contains("test check-ledger", checkLedger.StdOut, StringComparison.Ordinal);
        Assert.Contains("--update", checkLedger.StdOut, StringComparison.Ordinal);

        var lintGuard = RunMake("-n", "lint-guard");
        Assert.Equal(0, lintGuard.ExitCode);
        Assert.Contains("test lint-guard", lintGuard.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_Lint_ExpandsMandatoryAnalyzersTargetsAndOverrides()
    {
        var defaultResult = RunMake("-n", "lint");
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

        var releaseResult = RunMake("-n", "lint", "CONFIG=Release", "ARGS=--no-restore");
        Assert.Equal(0, releaseResult.ExitCode);
        Assert.Contains("--configuration Release", releaseResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--no-restore", releaseResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_Unit_ExpandsAllPureUnitProjectsAndSupportsProjectFilterArgs()
    {
        var allResult = RunMake("-n", "unit");
        Assert.Equal(0, allResult.ExitCode);
        Assert.Contains("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--settings tests/unit.runsettings", allResult.StdOut, StringComparison.Ordinal);

        var scopedResult = RunMake("-n", "unit", "PROJECT=core", "FILTER=FullyQualifiedName~Smoke", "ARGS=--no-build");
        Assert.Equal(0, scopedResult.ExitCode);
        Assert.Contains("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Extract.UnitTests.csproj", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"FullyQualifiedName~Smoke\"", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--no-build", scopedResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_Integration_ExpandsPureDotNetSubsetAndSupportsProjectFilterArgs()
    {
        var allResult = RunMake("-n", "integration");
        Assert.Equal(0, allResult.ExitCode);
        Assert.Contains("tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", allResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj", allResult.StdOut, StringComparison.Ordinal);

        var scopedResult = RunMake("-n", "integration", "PROJECT=build", "FILTER=FullyQualifiedName~Lint", "ARGS=--no-build");
        Assert.Equal(0, scopedResult.ExitCode);
        Assert.Contains("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Extract.IntegrationTests.csproj", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"FullyQualifiedName~Lint\"", scopedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--no-build", scopedResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_GodotTargets_ExpandPalCliSubcommandsAndOptionalVariables()
    {
        var installDefault = RunMake("-n", "godot-install");
        Assert.Equal(0, installDefault.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", installDefault.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- godot install --platform auto", installDefault.StdOut, StringComparison.Ordinal);

        var installCustom = RunMake("-n", "godot-install", "PLATFORM=linux", "DESTINATION=/tmp/godot", "ARGS=--json");
        Assert.Equal(0, installCustom.ExitCode);
        Assert.Contains("-- godot install --platform linux", installCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--destination \"/tmp/godot\"", installCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", installCustom.StdOut, StringComparison.Ordinal);

        var templatesCustom = RunMake("-n", "godot-install-templates", "DESTINATION=/tmp/tpl");
        Assert.Equal(0, templatesCustom.ExitCode);
        Assert.Contains("-- godot install-templates", templatesCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--destination \"/tmp/tpl\"", templatesCustom.StdOut, StringComparison.Ordinal);

        var locateCustom = RunMake("-n", "godot-locate", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, locateCustom.ExitCode);
        Assert.Contains("-- godot locate", locateCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", locateCustom.StdOut, StringComparison.Ordinal);

        var importCustom = RunMake("-n", "godot-import", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, importCustom.ExitCode);
        Assert.Contains("-- godot import", importCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", importCustom.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_TestOrchestrationAndCiAndReportTargets_ExpandCleanly()
    {
        var intPrepare = RunMake("-n", "integration", "PROJECT=prepare", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, intPrepare.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", intPrepare.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- test integration --project prepare", intPrepare.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", intPrepare.StdOut, StringComparison.Ordinal);

        var gameRun = RunMake("-n", "game", "CATEGORY=Smoke", "FILTER=World", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, gameRun.ExitCode);
        Assert.Contains("-- test game", gameRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--category \"Smoke\"", gameRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--filter \"World\"", gameRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", gameRun.StdOut, StringComparison.Ordinal);

        var e2eRun = RunMake("-n", "e2e", "SCENARIO=world-new-game-cross-scene", "PHASE=0");
        Assert.Equal(0, e2eRun.ExitCode);
        Assert.Contains("-- test e2e --gpu", e2eRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--scenario \"world-new-game-cross-scene\"", e2eRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--phase \"0\"", e2eRun.StdOut, StringComparison.Ordinal);

        var fullRun = RunMake("-n", "full");
        Assert.Equal(0, fullRun.ExitCode);
        Assert.Contains("-- test full", fullRun.StdOut, StringComparison.Ordinal);

        var reportRun = RunMake("-n", "report", "FROM=.artifacts/pal/run1", "FORMAT=summary", "OUT=report.md");
        Assert.Equal(0, reportRun.ExitCode);
        Assert.Contains("-- report", reportRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--from \".artifacts/pal/run1\"", reportRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--format \"summary\"", reportRun.StdOut, StringComparison.Ordinal);
        Assert.Contains("--out \"report.md\"", reportRun.StdOut, StringComparison.Ordinal);

        var ciDotnet = RunMake("-n", "ci-dotnet");
        Assert.Equal(0, ciDotnet.ExitCode);
        Assert.Contains("-- ci dotnet", ciDotnet.StdOut, StringComparison.Ordinal);

        var ciPrepare = RunMake("-n", "ci-prepare", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, ciPrepare.ExitCode);
        Assert.Contains("-- ci prepare", ciPrepare.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", ciPrepare.StdOut, StringComparison.Ordinal);

        var ciGame = RunMake("-n", "ci-game", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, ciGame.ExitCode);
        Assert.Contains("-- ci game", ciGame.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", ciGame.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_HelperTargets_ExpandPalCliSubcommandsAndPassthroughArgs()
    {
        var inspectRes = RunMake("-n", "inspect", "ARGS=--scene 4");
        Assert.Equal(0, inspectRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", inspectRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- inspect --scene 4", inspectRes.StdOut, StringComparison.Ordinal);

        var solverRes = RunMake("-n", "solve-battle", "ARGS=--input setup.json");
        Assert.Equal(0, solverRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", solverRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- solve-battle --input setup.json", solverRes.StdOut, StringComparison.Ordinal);

        var oracleDefault = RunMake("-n", "oracle");
        Assert.Equal(0, oracleDefault.ExitCode);
        Assert.Contains("-- oracle status", oracleDefault.StdOut, StringComparison.Ordinal);

        var oracleCustom = RunMake("-n", "oracle", "ORACLE_ACTION=compose-review", "ARGS=--bundle-manifest m.json");
        Assert.Equal(0, oracleCustom.ExitCode);
        Assert.Contains("-- oracle compose-review --bundle-manifest m.json", oracleCustom.StdOut, StringComparison.Ordinal);

        var syncRes = RunMake("-n", "sync-skills");
        Assert.Equal(0, syncRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", syncRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- sync-skills", syncRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_AssetsTargets_ExpandPalCliSubcommandsAndOptionalVariables()
    {
        var prepareDefault = RunMake("-n", "assets-prepare");
        Assert.Equal(0, prepareDefault.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", prepareDefault.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- assets prepare", prepareDefault.StdOut, StringComparison.Ordinal);

        var prepareCustom = RunMake("-n", "assets-prepare", "GODOT_PATH=/tmp/godot-bin", "ARGS=--domain audio");
        Assert.Equal(0, prepareCustom.ExitCode);
        Assert.Contains("-- assets prepare", prepareCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", prepareCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--domain audio", prepareCustom.StdOut, StringComparison.Ordinal);

        var packCustom = RunMake("-n", "assets-pack", "ONLY=audio", "OUT_DIR=/tmp/pcks", "GODOT_PATH=/tmp/godot-bin");
        Assert.Equal(0, packCustom.ExitCode);
        Assert.Contains("-- assets pack --only audio", packCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--out-dir \"/tmp/pcks\"", packCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--godot-path \"/tmp/godot-bin\"", packCustom.StdOut, StringComparison.Ordinal);

        var statusCustom = RunMake("-n", "assets-status", "ASSETS_PCK_DIR=/tmp/pcks", "ARGS=--json");
        Assert.Equal(0, statusCustom.ExitCode);
        Assert.Contains("-- assets status", statusCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--assets-pck-dir \"/tmp/pcks\"", statusCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", statusCustom.StdOut, StringComparison.Ordinal);

        var auditCustom = RunMake("-n", "assets-audit", "ASSETS_PCK_DIR=/tmp/pcks", "ARGS=--json");
        Assert.Equal(0, auditCustom.ExitCode);
        Assert.Contains("-- assets audit", auditCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--assets-pck-dir \"/tmp/pcks\"", auditCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", auditCustom.StdOut, StringComparison.Ordinal);

        var inspectCustom = RunMake("-n", "assets-inspect", "ARGS=--json");
        Assert.Equal(0, inspectCustom.ExitCode);
        Assert.Contains("-- assets inspect", inspectCustom.StdOut, StringComparison.Ordinal);
        Assert.Contains("--json", inspectCustom.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeDryRun_PackageWin64_ExpandsPalCliCommandAndOptionalVariables()
    {
        var defaultRes = RunMake("-n", "package-win64");
        Assert.Equal(0, defaultRes.ExitCode);
        Assert.Contains("tools/Pal.Build/Pal.Build.csproj", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-- package win64", defaultRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--prepare-assets", defaultRes.StdOut, StringComparison.Ordinal);

        var customRes = RunMake(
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
}
