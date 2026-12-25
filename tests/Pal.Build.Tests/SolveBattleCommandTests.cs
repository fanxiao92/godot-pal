using System.Text.Json;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class SolveBattleCommandTests
{
    [Fact]
    public async Task SolveBattle_Help_ExitsZero_WithoutInvokingDotnet()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 99);
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunCliAsync(
            ["solve-battle", "--help"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--input", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--batch", result.StdOut, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
    }

    [Theory]
    [MemberData(nameof(InvalidArgumentCases))]
    public async Task SolveBattle_InvalidArgs_FailBeforeDotnet_AndPersistErrorSummary(string[] rawArgs)
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var artifactsBase = Path.Combine(fixture.RootDir, "pal-artifacts");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_ARTIFACTS_DIR"] = artifactsBase,
        });

        var args = new List<string> { "solve-battle", "--repo-root", fixture.RepoDir };
        args.AddRange(rawArgs);

        var result = await PalCliProcessRunner.RunCliAsync(
            args,
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(fixture.ReadCalls());
        Assert.Contains("--input", result.StdErr, StringComparison.Ordinal);

        var summaryPath = FindSingleRunSummary(artifactsBase);
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("solve-battle", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        Assert.Contains("--input", doc.RootElement.GetProperty("errorMsg").GetString(), StringComparison.Ordinal);
    }

    public static IEnumerable<object[]> InvalidArgumentCases()
    {
        yield return [Array.Empty<string>()];
        yield return [new[] { "--input" }];
        yield return [new[] { "--input", "--goal", "win" }];
        yield return [new[] { "--input", "setup.json", "--batch", "manifest.json", "--out", "out-dir" }];
        yield return [new[] { "--batch", "manifest.json" }];
        yield return [new[] { "--batch", "manifest.json", "--out", "out-dir", "--summary" }];
        yield return [new[] { "--batch", "manifest.json", "--out", "out-dir", "--goal", "win" }];
        yield return [new[] { "--input", "setup.json", "--goal", "bogus" }];
        yield return [new[] { "--input", "setup.json", "--node-limit", "0" }];
        yield return [new[] { "--input", "setup.json", "--beam-width", "0" }];
        yield return [new[] { "--input", "setup.json", "--candidate-limit", "0" }];
        yield return [new[] { "--input", "setup.json", "--round-limit", "-1" }];
        yield return [new[] { "--input", "setup.json", "--time-limit-ms", "-1" }];
        yield return [new[] { "--input", "setup.json", "--beam-width", "999999999999999999999" }];
        yield return [new[] { "--input", "setup.json", "--input", "setup.json" }];
        yield return [new[] { "--input", "setup.json", "--unknown", "1" }];
    }

    [Fact]
    public async Task SolveBattle_HappyPath_RedirectsBuildToStdErr_PersistsStagesAndSummary_AndKeepsJsonStdOutClean()
    {
        using var fixture = new FakeRepoFixture();
        var artifactsBase = Path.Combine(fixture.RootDir, "pal-artifacts");
        var inputPath = Path.Combine(fixture.RootDir, "battle-setup.json");
        var reportPath = Path.Combine(fixture.RootDir, "report.json");
        FakeRepoFixture.WriteFile(inputPath, "{}\n");

        WriteFakeSolverDotnet(fixture, buildExit: 0, solverExit: 0, reportToWrite: reportPath);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_ARTIFACTS_DIR"] = artifactsBase,
        });

        var result = await PalCliProcessRunner.RunCliAsync(
            [
                "solve-battle",
                "--repo-root", fixture.RepoDir,
                "--input", inputPath,
                "--goal", "win",
                "--round-limit", "1",
                "--out", reportPath,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("{\"conclusion\":\"found\"}", result.StdOut.Trim());
        Assert.Contains("FAKE_SOLVER_BUILD_MSG", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("FAKE_SOLVER_BUILD_MSG", result.StdOut, StringComparison.Ordinal);
        Assert.True(File.Exists(reportPath));

        var calls = fixture.ReadCalls();
        Assert.Equal(2, calls.Count);
        Assert.StartsWith("dotnet build ", calls[0], StringComparison.Ordinal);
        Assert.Contains("Pal.BattleSolver.Cli.csproj", calls[0], StringComparison.Ordinal);
        Assert.Contains("--disable-build-servers", calls[0], StringComparison.Ordinal);
        Assert.Contains("Pal.BattleSolver.Cli.dll", calls[1], StringComparison.Ordinal);
        Assert.Contains("--goal win", calls[1], StringComparison.Ordinal);
        Assert.Contains("--round-limit 1", calls[1], StringComparison.Ordinal);

        var summaryPath = FindSingleRunSummary(artifactsBase);
        var hostDir = Path.GetDirectoryName(summaryPath)!;
        var stagesPath = Path.Combine(hostDir, "stages.jsonl");
        Assert.True(File.Exists(stagesPath), $"Expected stages.jsonl at {stagesPath}");

        var stages = ReadStages(stagesPath);
        Assert.Equal(
            new[] { "build-enter", "build-returned", "solver-enter", "solver-returned" },
            stages.Select(s => s.GetProperty("phase").GetString()).ToArray());

        double prevElapsed = -1.0;
        foreach (var stage in stages)
        {
            var elapsed = stage.GetProperty("elapsedMs").GetDouble();
            Assert.True(elapsed >= prevElapsed, $"elapsedMs must be monotonic: {elapsed} < {prevElapsed}");
            prevElapsed = elapsed;
        }

        Assert.Equal(0, stages[1].GetProperty("nativeExitCode").GetInt32());
        Assert.Equal(0, stages[3].GetProperty("nativeExitCode").GetInt32());
        Assert.True(stages[3].GetProperty("reportExists").GetBoolean());

        using var summaryDoc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("solve-battle", summaryDoc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", summaryDoc.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, summaryDoc.RootElement.GetProperty("nativeExitCode").GetInt32());
    }

    [Fact]
    public async Task SolveBattle_LeadingGlobalRepoRoot_ParsesViaSystemCommandLine_WithoutDroppingArgs()
    {
        using var fixture = new FakeRepoFixture();
        var artifactsBase = Path.Combine(fixture.RootDir, "pal-artifacts");
        var inputPath = Path.Combine(fixture.RootDir, "battle-setup.json");
        var reportPath = Path.Combine(fixture.RootDir, "report.json");
        FakeRepoFixture.WriteFile(inputPath, "{}\n");

        WriteFakeSolverDotnet(fixture, buildExit: 0, solverExit: 0, reportToWrite: reportPath);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_ARTIFACTS_DIR"] = artifactsBase,
        });

        var result = await PalCliProcessRunner.RunCliAsync(
            [
                "--repo-root", fixture.RepoDir,
                "solve-battle",
                "--input", inputPath,
                "--goal", "win",
                "--round-limit", "2",
                "--out", reportPath,
            ],
            workingDirectory: fixture.RootDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("{\"conclusion\":\"found\"}", result.StdOut.Trim());
        Assert.True(File.Exists(reportPath));

        var calls = fixture.ReadCalls();
        Assert.Equal(2, calls.Count);
        Assert.Contains("Pal.BattleSolver.Cli.csproj", calls[0], StringComparison.Ordinal);
        Assert.Contains("Pal.BattleSolver.Cli.dll", calls[1], StringComparison.Ordinal);
        Assert.Contains("--input", calls[1], StringComparison.Ordinal);
        Assert.Contains("--goal win", calls[1], StringComparison.Ordinal);
        Assert.Contains("--round-limit 2", calls[1], StringComparison.Ordinal);
        Assert.Contains("--out", calls[1], StringComparison.Ordinal);

        var summaryPath = FindSingleRunSummary(artifactsBase);
        using var summaryDoc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("solve-battle", summaryDoc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", summaryDoc.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, summaryDoc.RootElement.GetProperty("nativeExitCode").GetInt32());
    }

    [Fact]
    public async Task SolveBattle_BuildFailure_StopsBeforeSolver_AndPreservesNativeExitCodeInArtifacts()
    {
        using var fixture = new FakeRepoFixture();
        var artifactsBase = Path.Combine(fixture.RootDir, "pal-artifacts");
        var inputPath = Path.Combine(fixture.RootDir, "battle-setup.json");
        FakeRepoFixture.WriteFile(inputPath, "{}\n");

        WriteFakeSolverDotnet(fixture, buildExit: 72, solverExit: 0, reportToWrite: null);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_ARTIFACTS_DIR"] = artifactsBase,
        });

        var result = await PalCliProcessRunner.RunCliAsync(
            ["solve-battle", "--repo-root", fixture.RepoDir, "--input", inputPath],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Single(calls);
        Assert.StartsWith("dotnet build ", calls[0], StringComparison.Ordinal);

        var summaryPath = FindSingleRunSummary(artifactsBase);
        var hostDir = Path.GetDirectoryName(summaryPath)!;
        var stages = ReadStages(Path.Combine(hostDir, "stages.jsonl"));
        Assert.Equal(new[] { "build-enter", "build-returned" }, stages.Select(s => s.GetProperty("phase").GetString()).ToArray());
        Assert.Equal(72, stages[1].GetProperty("nativeExitCode").GetInt32());

        using var summaryDoc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("failed", summaryDoc.RootElement.GetProperty("status").GetString());
        Assert.Equal(72, summaryDoc.RootElement.GetProperty("nativeExitCode").GetInt32());
    }

    [Fact]
    public async Task SolveBattle_SolverNonZeroExit_PropagatesNativeExitCode_AndRecordsSummary()
    {
        using var fixture = new FakeRepoFixture();
        var artifactsBase = Path.Combine(fixture.RootDir, "pal-artifacts");
        var inputPath = Path.Combine(fixture.RootDir, "battle-setup.json");
        FakeRepoFixture.WriteFile(inputPath, "{}\n");

        WriteFakeSolverDotnet(fixture, buildExit: 0, solverExit: 3, reportToWrite: null);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_ARTIFACTS_DIR"] = artifactsBase,
        });

        var result = await PalCliProcessRunner.RunCliAsync(
            ["solve-battle", "--repo-root", fixture.RepoDir, "--input", inputPath],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(2, fixture.ReadCalls().Count);

        var summaryPath = FindSingleRunSummary(artifactsBase);
        var hostDir = Path.GetDirectoryName(summaryPath)!;
        var stages = ReadStages(Path.Combine(hostDir, "stages.jsonl"));
        Assert.Equal(
            new[] { "build-enter", "build-returned", "solver-enter", "solver-returned" },
            stages.Select(s => s.GetProperty("phase").GetString()).ToArray());
        Assert.Equal(3, stages[3].GetProperty("nativeExitCode").GetInt32());

        using var summaryDoc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("error", summaryDoc.RootElement.GetProperty("status").GetString());
        Assert.Equal(3, summaryDoc.RootElement.GetProperty("nativeExitCode").GetInt32());
    }

    private static string FindSingleRunSummary(string artifactsBase)
    {
        var hostRoot = Path.Combine(artifactsBase, "solve-battle-host");
        Assert.True(Directory.Exists(hostRoot), $"Expected solve-battle-host directory at {hostRoot}");
        var summaries = Directory.GetFiles(hostRoot, "run-summary.json", SearchOption.AllDirectories);
        Assert.Single(summaries);
        return summaries[0];
    }

    private static List<JsonElement> ReadStages(string stagesPath)
    {
        var list = new List<JsonElement>();
        foreach (var line in File.ReadAllLines(stagesPath))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var doc = JsonDocument.Parse(line);
            list.Add(doc.RootElement.Clone());
        }

        return list;
    }

    private static void WriteFakeSolverDotnet(
        FakeRepoFixture fixture,
        int buildExit,
        int solverExit,
        string? reportToWrite)
    {
        var winLines = new List<string>
        {
            "@echo off",
            "setlocal",
            ">> \"%PAL_TEST_CALLS_LOG%\" echo dotnet %*",
            "if /I \"%1\"==\"build\" (",
            "  echo FAKE_SOLVER_BUILD_MSG",
            $"  exit /b {buildExit}",
            ")",
        };
        if (!string.IsNullOrEmpty(reportToWrite))
        {
            winLines.Add($"> \"{reportToWrite}\" echo {{\"conclusion\":\"found\"}}");
        }
        winLines.Add("echo {\"conclusion\":\"found\"}");
        winLines.Add($"exit /b {solverExit}");

        var unixLines = new List<string>
        {
            "#!/usr/bin/env sh",
            "printf 'dotnet %s\\n' \"$*\" >> \"$PAL_TEST_CALLS_LOG\"",
            "if [ \"$1\" = \"build\" ]; then",
            "  printf 'FAKE_SOLVER_BUILD_MSG\\n'",
            $"  exit {buildExit}",
            "fi",
        };
        if (!string.IsNullOrEmpty(reportToWrite))
        {
            unixLines.Add($"printf '{{\"conclusion\":\"found\"}}\\n' > \"{reportToWrite}\"");
        }
        unixLines.Add("printf '{\"conclusion\":\"found\"}\\n'");
        unixLines.Add($"exit {solverExit}");

        fixture.WriteFakeExecutable("dotnet", string.Join("\r\n", winLines) + "\r\n", string.Join("\n", unixLines) + "\n");
    }
}
