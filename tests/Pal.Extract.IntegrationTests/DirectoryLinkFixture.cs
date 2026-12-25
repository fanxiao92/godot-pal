using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Extract.Tests;

internal static class DirectoryLinkFixture
{
    internal static async Task CreateAsync(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        var result = await ProcessOutputCapture.RunJunctionAsync(link, target);
        Assert.True(result.ExitCode == 0, $"mklink /J failed with exit code {result.ExitCode}.");
    }
}
