using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class LocalEnvLoadingTests
{
    private static readonly string[] InspectedVars =
    [
        "PAL_RAW_DATA_DIR",
        "PAL_REFERENCE_RUNNER_DIR",
        "PAL_CACHE_DIR",
        "PAL_ASSETS_PACK_DIR",
        "PAL_DISALLOWED_KEY",
    ];

    [Fact]
    public async Task LocalEnv_LoadsWhitelistedKeys_StripsQuotes_IgnoresCommentsAndUnlistedKeys()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0, dumpEnvVars: InspectedVars);

        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".env.local"),
            """
            # comment line
            PAL_RAW_DATA_DIR="C:\raw-data"
            PAL_REFERENCE_RUNNER_DIR='C:\ref-runner'
            PAL_CACHE_DIR=C:\cache-dir
            PAL_ASSETS_PACK_DIR=C:\packs-dir
            PAL_DISALLOWED_KEY=should-not-load
            """);

        var outDir = fixture.CreateArtifactDir("env-basic");
        var env = fixture.CreateIsolatedEnv(
            disableEnvLocal: false,
            extra: new Dictionary<string, string?> { ["PAL_DISALLOWED_KEY"] = null });

        var result = await PalCliProcessRunner.RunCliAsync(
            ["lint", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Contains(@"ENV:PAL_RAW_DATA_DIR=C:\raw-data", calls);
        Assert.Contains(@"ENV:PAL_REFERENCE_RUNNER_DIR=C:\ref-runner", calls);
        Assert.Contains(@"ENV:PAL_CACHE_DIR=C:\cache-dir", calls);
        Assert.Contains(@"ENV:PAL_ASSETS_PACK_DIR=C:\packs-dir", calls);
        Assert.Contains("ENV:PAL_DISALLOWED_KEY=", calls);
    }

    [Fact]
    public async Task LocalEnv_NeverOverwritesExistingNonEmptyProcessEnv()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0, dumpEnvVars: InspectedVars);

        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".env.local"),
            "PAL_RAW_DATA_DIR=from-file\nPAL_CACHE_DIR=cache-from-file\n");

        var outDir = fixture.CreateArtifactDir("env-precedence");
        var env = fixture.CreateIsolatedEnv(
            disableEnvLocal: false,
            extra: new Dictionary<string, string?>
            {
                ["PAL_RAW_DATA_DIR"] = "from-process",
            });

        var result = await PalCliProcessRunner.RunCliAsync(
            ["lint", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Contains("ENV:PAL_RAW_DATA_DIR=from-process", calls);
        Assert.Contains("ENV:PAL_CACHE_DIR=cache-from-file", calls);
    }

    [Fact]
    public async Task LocalEnv_SkippedWhenPalNoEnvLocalIsOne()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0, dumpEnvVars: InspectedVars);

        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".env.local"),
            "PAL_RAW_DATA_DIR=should-not-load\n");

        var outDir = fixture.CreateArtifactDir("env-disabled");
        var env = fixture.CreateIsolatedEnv(disableEnvLocal: true);

        var result = await PalCliProcessRunner.RunCliAsync(
            ["lint", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Contains("ENV:PAL_RAW_DATA_DIR=", calls);
    }

    [Fact]
    public async Task LocalEnv_FallsBackToGitWorktreeMainRepoRoot()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0, dumpEnvVars: InspectedVars);

        var mainRepoDir = Path.Combine(fixture.RootDir, "main-repo");
        var worktreeGitDir = Path.Combine(mainRepoDir, ".git", "worktrees", "wt-481");
        Directory.CreateDirectory(worktreeGitDir);

        FakeRepoFixture.WriteFile(
            Path.Combine(mainRepoDir, ".env.local"),
            "PAL_RAW_DATA_DIR=from-main-repo\nPAL_CACHE_DIR=main-cache\n");
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".env.local"),
            "PAL_CACHE_DIR=worktree-cache\n");
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".git"),
            $"gitdir: {worktreeGitDir}\n");

        var outDir = fixture.CreateArtifactDir("env-worktree");
        var env = fixture.CreateIsolatedEnv(disableEnvLocal: false);

        var result = await PalCliProcessRunner.RunCliAsync(
            ["lint", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Contains("ENV:PAL_RAW_DATA_DIR=from-main-repo", calls);
        Assert.Contains("ENV:PAL_CACHE_DIR=worktree-cache", calls);
    }

    [Fact]
    public async Task RepoRoot_ResolvedUpwardToGodotPalSln_WhenOptionOmitted()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0, dumpEnvVars: InspectedVars);

        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".env.local"),
            "PAL_RAW_DATA_DIR=found-via-upward-search\n");

        var nestedDir = Path.Combine(fixture.RepoDir, "tests", "Pal.Game.Tests");
        Directory.CreateDirectory(nestedDir);

        var outDir = fixture.CreateArtifactDir("upward-root");
        var env = fixture.CreateIsolatedEnv(disableEnvLocal: false);

        var result = await PalCliProcessRunner.RunCliAsync(
            ["lint", "--out", outDir],
            workingDirectory: nestedDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Contains("ENV:PAL_RAW_DATA_DIR=found-via-upward-search", calls);
    }
}
