using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Pal.Build.Core;

public enum ProcessExecutionPhase
{
    ProcessStart,
    ProcessExit,
    OutputDrain,
}

public sealed record ProcessPhaseEvent(
    ProcessExecutionPhase Phase,
    string ExecutableName,
    double ElapsedMs,
    int? ExitCode = null,
    bool OutputRedirected = false);

public sealed record CapturedProcessResult(int ExitCode, string StdOut, string StdErr);

public static class ProcessRunner
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task<int> RunStreamingAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null,
        ILogger? logger = null,
        Action<ProcessPhaseEvent>? onPhase = null)
    {
        var resolved = ResolveExecutableOnPath(executable);
        var executableName = FormatSafeExecutableName(executable, resolved);
        var psi = CreateStartInfo(resolved, arguments, workingDirectory, environmentOverrides);

        using var process = new Process { StartInfo = psi };
        EmitPhase(ProcessExecutionPhase.ProcessStart, executableName, 0, exitCode: null, outputRedirected: false, logger, onPhase);
        var exitSw = Stopwatch.StartNew();
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{executableName}'.");
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        exitSw.Stop();
        EmitPhase(ProcessExecutionPhase.ProcessExit, executableName, exitSw.Elapsed.TotalMilliseconds, process.ExitCode, outputRedirected: false, logger, onPhase);
        return process.ExitCode;
    }

    public static async Task<int> RunRedirectingOutputToStdErrAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null,
        TextWriter? stderr = null,
        ILogger? logger = null,
        Action<ProcessPhaseEvent>? onPhase = null)
    {
        var effectiveStderr = stderr ?? TextWriter.Null;
        var resolved = ResolveExecutableOnPath(executable);
        var executableName = FormatSafeExecutableName(executable, resolved);
        var psi = CreateStartInfo(resolved, arguments, workingDirectory, environmentOverrides);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Utf8NoBom;
        psi.StandardErrorEncoding = Utf8NoBom;

        using var process = new Process { StartInfo = psi };
        var stderrLock = new object();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (stderrLock)
                {
                    effectiveStderr.WriteLine(e.Data);
                }
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (stderrLock)
                {
                    effectiveStderr.WriteLine(e.Data);
                }
            }
        };

        EmitPhase(ProcessExecutionPhase.ProcessStart, executableName, 0, exitCode: null, outputRedirected: true, logger, onPhase);
        var exitSw = Stopwatch.StartNew();
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{executableName}'.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        exitSw.Stop();
        EmitPhase(ProcessExecutionPhase.ProcessExit, executableName, exitSw.Elapsed.TotalMilliseconds, process.ExitCode, outputRedirected: true, logger, onPhase);

        var drainSw = Stopwatch.StartNew();
        process.WaitForExit();
        drainSw.Stop();
        EmitPhase(ProcessExecutionPhase.OutputDrain, executableName, drainSw.Elapsed.TotalMilliseconds, process.ExitCode, outputRedirected: true, logger, onPhase);

        return process.ExitCode;
    }

    public static async Task<CapturedProcessResult> RunCaptureAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null,
        ILogger? logger = null,
        Action<ProcessPhaseEvent>? onPhase = null)
    {
        var resolved = ResolveExecutableOnPath(executable);
        var executableName = FormatSafeExecutableName(executable, resolved);
        var psi = CreateStartInfo(resolved, arguments, workingDirectory, environmentOverrides);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Utf8NoBom;
        psi.StandardErrorEncoding = Utf8NoBom;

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

        EmitPhase(ProcessExecutionPhase.ProcessStart, executableName, 0, exitCode: null, outputRedirected: true, logger, onPhase);
        var exitSw = Stopwatch.StartNew();
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{executableName}'.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        exitSw.Stop();
        EmitPhase(ProcessExecutionPhase.ProcessExit, executableName, exitSw.Elapsed.TotalMilliseconds, process.ExitCode, outputRedirected: true, logger, onPhase);

        var drainSw = Stopwatch.StartNew();
        process.WaitForExit();
        drainSw.Stop();
        EmitPhase(ProcessExecutionPhase.OutputDrain, executableName, drainSw.Elapsed.TotalMilliseconds, process.ExitCode, outputRedirected: true, logger, onPhase);

        return new CapturedProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString());
    }

    public static async Task<CapturedProcessResult> RunStreamingAndCaptureAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        ILogger? logger = null,
        Action<ProcessPhaseEvent>? onPhase = null)
    {
        var effectiveStdout = stdout ?? TextWriter.Null;
        var effectiveStderr = stderr ?? TextWriter.Null;
        var resolved = ResolveExecutableOnPath(executable);
        var executableName = FormatSafeExecutableName(executable, resolved);
        var psi = CreateStartInfo(resolved, arguments, workingDirectory, environmentOverrides);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Utf8NoBom;
        psi.StandardErrorEncoding = Utf8NoBom;

        using var process = new Process { StartInfo = psi };
        var combined = new StringBuilder();
        var stderrBuffer = new StringBuilder();
        var sync = new object();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (sync)
                {
                    combined.AppendLine(e.Data);
                }

                effectiveStdout.WriteLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (sync)
                {
                    combined.AppendLine(e.Data);
                    stderrBuffer.AppendLine(e.Data);
                }

                effectiveStderr.WriteLine(e.Data);
            }
        };

        EmitPhase(ProcessExecutionPhase.ProcessStart, executableName, 0, exitCode: null, outputRedirected: true, logger, onPhase);
        var exitSw = Stopwatch.StartNew();
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{executableName}'.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        exitSw.Stop();
        EmitPhase(ProcessExecutionPhase.ProcessExit, executableName, exitSw.Elapsed.TotalMilliseconds, process.ExitCode, outputRedirected: true, logger, onPhase);

        var drainSw = Stopwatch.StartNew();
        process.WaitForExit();
        drainSw.Stop();
        EmitPhase(ProcessExecutionPhase.OutputDrain, executableName, drainSw.Elapsed.TotalMilliseconds, process.ExitCode, outputRedirected: true, logger, onPhase);

        return new CapturedProcessResult(process.ExitCode, combined.ToString(), stderrBuffer.ToString());
    }

    private static string FormatSafeExecutableName(string rawExecutable, string resolvedExecutable)
    {
        var name = Path.GetFileName(resolvedExecutable);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileName(rawExecutable);
        }

        return string.IsNullOrWhiteSpace(name) ? "<unknown>" : name;
    }

    private static void EmitPhase(
        ProcessExecutionPhase phase,
        string executableName,
        double elapsedMs,
        int? exitCode,
        bool outputRedirected,
        ILogger? logger,
        Action<ProcessPhaseEvent>? onPhase)
    {
        var roundedMs = Math.Round(elapsedMs, 1);
        var phaseEvent = new ProcessPhaseEvent(phase, executableName, roundedMs, exitCode, outputRedirected);
        onPhase?.Invoke(phaseEvent);

        if (logger is null)
        {
            return;
        }

        switch (phase)
        {
            case ProcessExecutionPhase.ProcessStart:
                logger.LogInformation(
                    "[process] phase=process-start executable={Executable} redirected={Redirected}",
                    executableName,
                    outputRedirected);
                break;
            case ProcessExecutionPhase.ProcessExit:
                logger.LogInformation(
                    "[process] phase=process-exit executable={Executable} exitCode={ExitCode} elapsedMs={ElapsedMs:0.0}",
                    executableName,
                    exitCode,
                    roundedMs);
                break;
            case ProcessExecutionPhase.OutputDrain:
                logger.LogInformation(
                    "[process] phase=output-drain executable={Executable} exitCode={ExitCode} elapsedMs={ElapsedMs:0.0}",
                    executableName,
                    exitCode,
                    roundedMs);
                break;
        }
    }

    private static ProcessStartInfo CreateStartInfo(
        string resolvedExecutable,
        IEnumerable<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string?>? environmentOverrides)
    {
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };

        if (OperatingSystem.IsWindows() && IsWindowsBatchScript(resolvedExecutable))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            var quotedParts = new List<string> { QuoteCmdArg(resolvedExecutable) };
            foreach (var arg in arguments)
            {
                quotedParts.Add(QuoteCmdArg(arg));
            }

            psi.Arguments = $"/d /s /c \"{string.Join(' ', quotedParts)}\"";
        }
        else
        {
            psi.FileName = resolvedExecutable;
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }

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

        return psi;
    }

    private static bool IsWindowsBatchScript(string path)
    {
        var ext = Path.GetExtension(path);
        return string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase);
    }

    private static string QuoteCmdArg(string arg)
    {
        if (string.IsNullOrEmpty(arg))
        {
            return "\"\"";
        }

        var needsQuote = false;
        foreach (var ch in arg)
        {
            if (char.IsWhiteSpace(ch) || ch is '&' or '|' or '<' or '>' or '^' or ';' or ',' or '=' or '(' or ')' or '"' or '%' or '!')
            {
                needsQuote = true;
                break;
            }
        }

        return needsQuote ? "\"" + arg.Replace("\"", "\\\"") + "\"" : arg;
    }

    internal static string ResolveExecutableOnPath(string executable)
    {
        if (Path.IsPathRooted(executable) || executable.Contains(Path.DirectorySeparatorChar) || executable.Contains(Path.AltDirectorySeparatorChar))
        {
            return executable;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return executable;
        }

        var extensions = OperatingSystem.IsWindows()
            ? GetWindowsPathExtensions(executable)
            : [string.Empty];

        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir, executable + ext);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return executable;
    }

    private static string[] GetWindowsPathExtensions(string executable)
    {
        if (Path.HasExtension(executable))
        {
            return [string.Empty];
        }

        var pathExt = Environment.GetEnvironmentVariable("PATHEXT");
        if (string.IsNullOrWhiteSpace(pathExt))
        {
            return [".exe", ".cmd", ".bat"];
        }

        return pathExt
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim())
            .Where(e => e.Length > 0)
            .ToArray();
    }
}
