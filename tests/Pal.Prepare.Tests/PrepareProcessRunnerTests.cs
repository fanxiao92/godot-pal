using Xunit;

namespace Pal.Prepare.Tests;

public sealed class PrepareProcessRunnerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithGameProject_WaitsForOwnerAndReleasesOnExit(bool fail)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = PrepareProcessRunner.WithGameProject(async () =>
        {
            entered.SetResult();
            await release.Task;
            if (fail) throw new InvalidOperationException();
            return new PrepareProcessRunner.Result(0, "first");
        });
        await entered.Task;
        var second = PrepareProcessRunner.WithGameProject(() =>
            Task.FromResult(new PrepareProcessRunner.Result(0, "second")));
        try
        {
            Assert.False(second.IsCompleted);
        }
        finally
        {
            release.SetResult();
        }

        if (fail) await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        else Assert.Equal("first", (await first).Text);
        Assert.Equal("second", (await second).Text);
    }
}
