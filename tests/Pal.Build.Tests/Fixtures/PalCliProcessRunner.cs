using System.Diagnostics;
using Pal.Build.Core;

namespace Pal.Build.Tests.Fixtures;

public sealed record ProcessRunTimings(
    TimeSpan ProcessExitDuration,
    TimeSpan OutputDrainDuration,
    TimeSpan TotalDuration);

public sealed record ProcessRunResult(int ExitCode, string StdOut, string StdErr, ProcessRunTimings Timings);

public static class PalCliProcessRunner
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public static string CliDllPath
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "cli", "Pal.Build.dll");
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("Compiled Pal.Build.dll not found in the test output.");
            }

            return path;
        }
    }

    public static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "GodotPal.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate GodotPal.sln above test output directory.");
    }

    public static Task<ProcessRunResult> RunCliAsync(
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null,
        TimeSpan? timeout = null,
        string? standardInput = null) =>
        RunProcessAsync(GetRealDotnetPath(), [CliDllPath, .. arguments], workingDirectory ?? FindRepositoryRoot(),
            environmentOverrides, timeout, standardInput);

    public static async Task<ProcessRunResult> RunProcessAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string?>>? environmentOverrides = null,
        TimeSpan? timeout = null,
        string? standardInput = null)
    {
        // Phase diagnostics round to tenths of a millisecond. Keep full Stopwatch precision for tests.
        var clock = new Stopwatch();
        var exit = TimeSpan.Zero;
        var total = TimeSpan.Zero;
        void RecordPhase(ProcessPhaseEvent phase)
        {
            switch (phase.Phase)
            {
                case ProcessExecutionPhase.ProcessStart: clock.Start(); break;
                case ProcessExecutionPhase.ProcessExit: exit = clock.Elapsed; break;
                case ProcessExecutionPhase.OutputDrain: total = clock.Elapsed; break;
            }
        }

        // Direct Git setup and probes bypass the CLI fixture environment. Apply defaults first
        // so explicit per-test overrides still win.
        if (string.Equals(fileName, "git", StringComparison.OrdinalIgnoreCase))
        {
            environmentOverrides = FakeRepoFixture.CreateGitEnvironment(workingDirectory).Concat(environmentOverrides ?? []);
        }

        var result = await ProcessRunner.RunCaptureAsync(fileName, arguments, workingDirectory,
            environmentOverrides: environmentOverrides, onPhase: RecordPhase,
            timeout: timeout ?? DefaultTimeout, standardInput: standardInput, killTreeOnTimeout: true);
        return new ProcessRunResult(result.ExitCode, result.StdOut, result.StdErr,
            new ProcessRunTimings(exit, total - exit, total));
    }

    internal static string GetRealDotnetPath()
    {
        var envHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(envHost) && File.Exists(envHost))
        {
            return envHost;
        }

        return OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    }
}
