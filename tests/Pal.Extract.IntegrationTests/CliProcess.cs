using System.Diagnostics;
using Pal.Tests.Fixtures;

namespace Pal.Extract.Tests;

internal static class CliProcess
{
    internal static Task<(int ExitCode, string Stdout, string Stderr)> Run(
        string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "cli", "Pal.Extract.dll"));
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return ProcessOutputCapture.RunAsync(start, TimeSpan.FromSeconds(15), killTreeOnTimeout: true);
    }
}
