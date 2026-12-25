using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class FakeRepoFixtureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepoIsolation_GitIgnoresAncestorButFindsInitializedFixture(bool useFixtureEnvironment)
    {
        using var fixture = new FakeRepoFixture();
        var init = await PalCliProcessRunner.RunProcessAsync("git", ["init", "-q"], fixture.RootDir);
        Assert.Equal(0, init.ExitCode);
        var env = useFixtureEnvironment ? fixture.CreateIsolatedEnv() : null;
        var probe = await PalCliProcessRunner.RunProcessAsync("git", ["rev-parse", "--is-inside-work-tree"], fixture.RepoDir, env);
        Assert.NotEqual(0, probe.ExitCode);
        if (env is not null)
        {
            Assert.Equal(fixture.RootDir, env["GIT_CEILING_DIRECTORIES"]);
            Assert.Null(env["GIT_DIR"]);
            Assert.Null(env["GIT_WORK_TREE"]);
            Assert.Null(env["GIT_COMMON_DIR"]);
            Assert.Null(env["GIT_INDEX_FILE"]);
        }

        await fixture.InitGitRepoAndCommitAsync();
        var head = await PalCliProcessRunner.RunProcessAsync("git", ["rev-parse", "--verify", "HEAD"], fixture.RepoDir, env);
        Assert.Equal(0, head.ExitCode);
        Assert.NotEmpty(head.StdOut.Trim());
    }
}
