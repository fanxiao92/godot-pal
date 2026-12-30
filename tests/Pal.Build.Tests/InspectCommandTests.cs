using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class InspectCommandTests
{
    [Fact]
    public async Task Inspect_Help_ExitsZero_ListsCorpusAudit_AndWritesZeroFilesInRepo()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 99);
        var env = fixture.CreateIsolatedEnv();
        var beforeFiles = SnapshotRepoFiles(fixture.RepoDir);

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["inspect", "--help"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--raw-dir", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--corpus-audit", result.StdOut, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
        Assert.Equal(beforeFiles, SnapshotRepoFiles(fixture.RepoDir));
    }

    [Fact]
    public async Task Inspect_MissingRawDir_FailsClosed_WithoutInvokingDotnetOrWritingInRepo()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var env = fixture.CreateIsolatedEnv();
        var beforeFiles = SnapshotRepoFiles(fixture.RepoDir);

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["inspect", "--repo-root", fixture.RepoDir, "--scene", "4"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("PAL_RAW_DATA_DIR", result.StdErr, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
        Assert.Equal(beforeFiles, SnapshotRepoFiles(fixture.RepoDir));
    }

    [Fact]
    public async Task Inspect_ReusesEnvLocalRawDir_RedirectsBuildToStdErr_AcquiresZeroLocks_AndWritesZeroRepoFiles()
    {
        using var fixture = new FakeRepoFixture();
        var rawDir = Path.Combine(fixture.RootDir, "raw-mkf");
        Directory.CreateDirectory(rawDir);
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".env.local"),
            $"PAL_RAW_DATA_DIR={rawDir}\n");

        WriteFakeInspectDotnet(fixture, buildExit: 0, queryExit: 0, queryOutput: "{\"scene\":4}");

        var engineLockPath = Path.Combine(fixture.RootDir, "locks", "engine.lock");
        var oracleLockPath = Path.Combine(fixture.RootDir, "locks", "oracle.lock");
        var gpuLockDir = Path.Combine(fixture.RootDir, "locks", "gpu");
        await new CrossProcessLockHolder(engineLockPath, ownerLabel: "busy-godot").RunAsync(async () =>
        {
            await new CrossProcessLockHolder(oracleLockPath, ownerLabel: "busy-oracle").RunAsync(async () =>
            {
                var env = fixture.CreateIsolatedEnv(
                    disableEnvLocal: false,
                    extra: new Dictionary<string, string?>
                    {
                        ["PAL_ENGINE_LOCK_PATH"] = engineLockPath,
                        ["PAL_ORACLE_LOCK_PATH"] = oracleLockPath,
                        ["PAL_GPU_SLOT_LOCK_DIR"] = gpuLockDir,
                    });

                var beforeFiles = SnapshotRepoFiles(fixture.RepoDir);

                var result = await PalCliProcessRunner.RunInProcessAsync(
                    ["inspect", "--repo-root", fixture.RepoDir, "--scene", "4", "--corpus-audit"],
                    workingDirectory: fixture.RepoDir,
                    environmentOverrides: env);

                Assert.Equal(0, result.ExitCode);
                Assert.Equal("{\"scene\":4}", result.StdOut.Trim());
                Assert.Contains("FAKE_BUILD_NOISE", result.StdErr, StringComparison.Ordinal);
                Assert.DoesNotContain("FAKE_BUILD_NOISE", result.StdOut, StringComparison.Ordinal);

                var calls = fixture.ReadCalls();
                Assert.Equal(2, calls.Count);
                Assert.StartsWith("dotnet build ", calls[0], StringComparison.Ordinal);
                Assert.Contains("Pal.Extract.csproj", calls[0], StringComparison.Ordinal);
                Assert.Contains("--configuration Debug", calls[0], StringComparison.Ordinal);
                Assert.Contains("--disable-build-servers", calls[0], StringComparison.Ordinal);

                Assert.Contains("Pal.Extract.dll", calls[1], StringComparison.Ordinal);
                Assert.Contains("query-world", calls[1], StringComparison.Ordinal);
                Assert.Contains($"--input {rawDir}", calls[1], StringComparison.Ordinal);
                Assert.Contains("--scene 4", calls[1], StringComparison.Ordinal);
                Assert.Contains("--corpus-audit", calls[1], StringComparison.Ordinal);

                Assert.Equal(beforeFiles, SnapshotRepoFiles(fixture.RepoDir));
            });
        });
    }

    [Fact]
    public async Task Inspect_ExplicitRawDir_PropagatesQueryExitCode_AndStopsOnBuildFailure()
    {
        using var fixture = new FakeRepoFixture();
        var rawDir = Path.Combine(fixture.RootDir, "explicit-raw");
        Directory.CreateDirectory(rawDir);
        var env = fixture.CreateIsolatedEnv();

        WriteFakeInspectDotnet(fixture, buildExit: 42, queryExit: 0, queryOutput: "SHOULD_NOT_RUN");
        var buildFail = await PalCliProcessRunner.RunInProcessAsync(
            ["inspect", "--repo-root", fixture.RepoDir, "--raw-dir", rawDir, "--team", "19"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, buildFail.ExitCode);
        Assert.Single(fixture.ReadCalls());
        Assert.DoesNotContain("SHOULD_NOT_RUN", buildFail.StdOut, StringComparison.Ordinal);

        File.Delete(fixture.CallsLogPath);
        WriteFakeInspectDotnet(fixture, buildExit: 0, queryExit: 7, queryOutput: "query-err-out");
        var queryFail = await PalCliProcessRunner.RunInProcessAsync(
            ["inspect", "--repo-root", fixture.RepoDir, "--raw-dir", rawDir, "--team", "19"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(7, queryFail.ExitCode);
        Assert.Equal(2, fixture.ReadCalls().Count);
    }

    private static void WriteFakeInspectDotnet(
        FakeRepoFixture fixture,
        int buildExit,
        int queryExit,
        string queryOutput)
    {
        var win = string.Join("\r\n", new[]
        {
            "@echo off",
            "setlocal",
            ">> \"%PAL_TEST_CALLS_LOG%\" echo dotnet %*",
            "if /I \"%1\"==\"build\" (",
            "  echo FAKE_BUILD_NOISE",
            $"  exit /b {buildExit}",
            ")",
            $"echo {queryOutput}",
            $"exit /b {queryExit}",
        }) + "\r\n";

        var unix = string.Join("\n", new[]
        {
            "#!/usr/bin/env sh",
            "printf 'dotnet %s\\n' \"$*\" >> \"$PAL_TEST_CALLS_LOG\"",
            "if [ \"$1\" = \"build\" ]; then",
            "  printf 'FAKE_BUILD_NOISE\\n'",
            $"  exit {buildExit}",
            "fi",
            $"printf '%s\\n' '{queryOutput}'",
            $"exit {queryExit}",
        }) + "\n";

        fixture.WriteFakeExecutable("dotnet", win, unix);
    }

    private static string[] SnapshotRepoFiles(string repoDir)
    {
        return Directory
            .EnumerateFileSystemEntries(repoDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
    }
}
