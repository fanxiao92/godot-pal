using System.Diagnostics;
using System.Text;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Core.Logging;

namespace Pal.Build.Tests.Fixtures;

public sealed record ProcessRunTimings(
    TimeSpan ProcessExitDuration,
    TimeSpan OutputDrainDuration,
    TimeSpan TotalDuration);

public sealed record ProcessRunResult(int ExitCode, string StdOut, string StdErr, ProcessRunTimings Timings);

public static class PalCliProcessRunner
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static readonly string[] HostActionsEnvVars =
    [
        "GITHUB_ACTIONS", "GITHUB_STEP_SUMMARY", "GITHUB_OUTPUT", "GITHUB_ENV",
        "GITHUB_EVENT_NAME", "GITHUB_EVENT_PATH", "GITHUB_BASE_REF", "GITHUB_HEAD_REF",
        "GITHUB_WORKSPACE", "GITHUB_JOB", "GITHUB_REF", "GITHUB_SHA",
        "GITHUB_WORKFLOW_REF", "GITHUB_WORKFLOW_SHA", "GITHUB_RUN_ID", "GITHUB_RUN_ATTEMPT",
        "GITHUB_REPOSITORY",
    ];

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

    public static async Task<ProcessRunResult> RunInProcessAsync(
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IEnumerable<KeyValuePair<string, string?>>? environmentOverrides = null,
        TimeSpan? timeout = null,
        string? standardInput = null,
        CancellationToken cancellationToken = default)
    {
        var repoDir = workingDirectory ?? FindRepositoryRoot();
        var argList = arguments.ToList();
        var hasRepoRoot = argList.Any(a => string.Equals(a, "--repo-root", StringComparison.Ordinal));
        var isHelpOrVersion = argList.Any(a => a is "--help" or "-h" or "-?" or "--version");
        if (!hasRepoRoot && !isHelpOrVersion)
        {
            argList.Add("--repo-root");
            argList.Add(repoDir);
        }

        var effectiveOverrides = HostActionsEnvVars.Select(static key => new KeyValuePair<string, string?>(key, null))
            .Append(new KeyValuePair<string, string?>("PAL_NO_ENV_LOCAL", "1"))
            .Concat(FakeRepoFixture.CreateGitEnvironment(repoDir))
            .Concat(environmentOverrides ?? [])
            .Concat(GitRepositoryRedirects.Select(static key => new KeyValuePair<string, string?>(key, null)))
            .ToArray();

        var envLookup = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var (key, value) in effectiveOverrides)
        {
            envLookup[key] = value;
        }

        var extraExternalRoots = new List<string>();
        if (envLookup.TryGetValue("PAL_ASSETS_PACK_DIR", out var packDir) && !string.IsNullOrWhiteSpace(packDir))
            extraExternalRoots.Add(packDir);
        if (envLookup.TryGetValue("PAL_RAW_DATA_DIR", out var rawDir) && !string.IsNullOrWhiteSpace(rawDir))
            extraExternalRoots.Add(rawDir);
        var redactor = new LogPathRedactor(
            worktreeRoot: repoDir,
            homeRoot: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            caseInsensitive: OperatingSystem.IsWindows(),
            additionalExternalAssetRoots: extraExternalRoots);

        using var stdin = new StringReader(standardInput ?? string.Empty);
        using var stdout = new StringWriter(new StringBuilder());
        using var stderr = new StringWriter(new StringBuilder());
        using var loggingHost = CliLoggingHost.Create(stderr, pathRedactor: redactor, useStderrWriterSink: true);
        var io = new PalCliIo(stdin, stdout, stderr, loggingHost.LoggerFactory, loggingHost.PathRedactor);

        using var timeoutCts = timeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (timeoutCts is not null && timeout.HasValue)
        {
            timeoutCts.CancelAfter(timeout.Value);
        }

        var effectiveToken = timeoutCts?.Token ?? cancellationToken;
        var clock = Stopwatch.StartNew();
        var exitCode = await PalCliApp.RunAsync(argList.ToArray(), io, ledgerExporter: null, effectiveOverrides, effectiveToken)
            .ConfigureAwait(false);
        clock.Stop();
        return new ProcessRunResult(exitCode, stdout.ToString(), stderr.ToString(),
            new ProcessRunTimings(clock.Elapsed, TimeSpan.Zero, clock.Elapsed));
    }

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

        // Direct Git setup and probes bypass the CLI fixture environment. Strip inherited host
        // Actions variables and apply Git defaults first so explicit per-test overrides still win,
        // then strip Git repository redirects last (matching CreateProcessStartInfo) so
        // WorkingDirectory is never hijacked by GIT_DIR / GIT_INDEX_FILE.
        var effectiveOverrides = HostActionsEnvVars.Select(static key => new KeyValuePair<string, string?>(key, null))
            .Concat(string.Equals(fileName, "git", StringComparison.OrdinalIgnoreCase)
                ? FakeRepoFixture.CreateGitEnvironment(workingDirectory)
                : [])
            .Concat(environmentOverrides ?? [])
            .Concat(GitRepositoryRedirects.Select(static key => new KeyValuePair<string, string?>(key, null)));

        var result = await ProcessRunner.RunCaptureAsync(fileName, arguments, workingDirectory,
            environmentOverrides: effectiveOverrides, onPhase: RecordPhase,
            timeout: timeout ?? DefaultTimeout, standardInput: standardInput, killTreeOnTimeout: true);
        return new ProcessRunResult(result.ExitCode, result.StdOut, result.StdErr,
            new ProcessRunTimings(exit, total - exit, total));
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
        foreach (var key in HostActionsEnvVars)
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
