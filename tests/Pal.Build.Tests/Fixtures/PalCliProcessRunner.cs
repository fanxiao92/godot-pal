using System.Diagnostics;
using System.Text;

namespace Pal.Build.Tests.Fixtures;

public sealed record ProcessRunTimings(
    TimeSpan ProcessExitDuration,
    TimeSpan OutputDrainDuration,
    TimeSpan TotalDuration)
{
    public static ProcessRunTimings Empty { get; } = new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
}

public sealed record ProcessRunResult(int ExitCode, string StdOut, string StdErr)
{
    public ProcessRunTimings Timings { get; init; } = ProcessRunTimings.Empty;
}

public static class PalCliProcessRunner
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static readonly string[] GitRepositoryRedirects =
    [
        "GIT_DIR", "GIT_WORK_TREE", "GIT_IMPLICIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_QUARANTINE_PATH",
        "GIT_SHALLOW_FILE", "GIT_GRAFT_FILE", "GIT_NAMESPACE", "GIT_REPLACE_REF_BASE", "GIT_TEMPLATE_DIR",
        "GIT_CONFIG", "GIT_CONFIG_COUNT", "GIT_CONFIG_PARAMETERS",
    ];

    public static string CliDllPath
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "cli", "Pal.Build.dll");
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Compiled Pal.Build.dll not found at '{path}'.", path);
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

    public static ProcessRunResult RunCli(
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null,
        TimeSpan? timeout = null)
    {
        var fullArgs = new List<string> { CliDllPath };
        fullArgs.AddRange(arguments);

        return RunProcess(
            GetRealDotnetPath(),
            fullArgs,
            workingDirectory ?? FindRepositoryRoot(),
            environmentOverrides,
            timeout ?? DefaultTimeout);
    }

    public static ProcessRunResult RunProcess(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string?>>? environmentOverrides = null,
        TimeSpan? timeout = null)
    {
        var psi = CreateProcessStartInfo(fileName, arguments, workingDirectory, environmentOverrides);

        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stdout.AppendLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stderr.AppendLine(e.Data);
            }
        };

        var totalSw = Stopwatch.StartNew();
        var exitSw = Stopwatch.StartNew();
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{fileName}'.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var effectiveTimeout = timeout ?? DefaultTimeout;
        if (!process.WaitForExit((int)effectiveTimeout.TotalMilliseconds))
        {
            TestCleanupHelper.TryKillProcessTree(process);

            throw new TimeoutException($"Process '{fileName}' timed out after {effectiveTimeout.TotalSeconds:0.#}s.");
        }

        exitSw.Stop();
        var drainSw = Stopwatch.StartNew();
        process.WaitForExit();
        drainSw.Stop();
        totalSw.Stop();

        return new ProcessRunResult(process.ExitCode, stdout.ToString(), stderr.ToString())
        {
            Timings = new ProcessRunTimings(exitSw.Elapsed, drainSw.Elapsed, totalSw.Elapsed),
        };
    }

    public static ProcessStartInfo CreateProcessStartInfo(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string?>>? environmentOverrides = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        // A fixture has its own Git history and can only publish to explicitly supplied test channels.
        foreach (var key in new[] { "GITHUB_STEP_SUMMARY", "GITHUB_OUTPUT", "GITHUB_ENV", "GITHUB_EVENT_NAME", "GITHUB_EVENT_PATH",
                     "GITHUB_HEAD_REF", "GITHUB_WORKSPACE", "GITHUB_JOB" })
            psi.Environment.Remove(key);
        if (environmentOverrides is not null)
        {
            foreach (var (key, value) in environmentOverrides)
            {
                if (value is null)
                {
                    psi.Environment.Remove(key);
                }
                else
                {
                    psi.Environment[key] = value;
                }
            }
        }

        // WorkingDirectory cannot override Git's repository paths. Strip them after merging
        // overrides, including for CLI children that launch Git, but keep GIT_CEILING_DIRECTORIES.
        foreach (var key in GitRepositoryRedirects)
        {
            psi.Environment.Remove(key);
        }

        return psi;
    }

    private static string GetRealDotnetPath()
    {
        var envHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(envHost) && File.Exists(envHost))
        {
            return envHost;
        }

        return OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    }
}
