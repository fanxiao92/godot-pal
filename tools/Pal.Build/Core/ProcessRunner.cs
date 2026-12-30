using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Pal.Core.Logging;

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

internal sealed class CheckProcessException(string phase, int exitCode, string message) : InvalidOperationException(message)
{
    public string Phase { get; } = phase;
    public int ExitCode { get; } = exitCode;
}

public static class ProcessRunner
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static Task<int> RunStreamingAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null,
        ILogger? logger = null,
        Action<ProcessPhaseEvent>? onPhase = null)
    {
        if (PalEnvironment.CurrentIo is { } scopedIo)
        {
            var outLock = new object();
            var errLock = new object();
            return RunAsync(
                executable,
                arguments,
                workingDirectory,
                environmentOverrides,
                OutputPumps.Lines(
                    line => { lock (outLock) scopedIo.StdOut.WriteLine(line); },
                    line => { lock (errLock) scopedIo.StdErr.WriteLine(line); }),
                cancellationToken,
                logger,
                onPhase);
        }

        return RunAsync(executable, arguments, workingDirectory, environmentOverrides, null, cancellationToken, logger, onPhase);
    }

    public static Task<int> RunRedirectingOutputToStdErrAsync(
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
        var stderrLock = new object();
        void WriteLineToStderr(string line)
        {
            lock (stderrLock)
            {
                effectiveStderr.WriteLine(line);
            }
        }

        return RunAsync(
            executable,
            arguments,
            workingDirectory,
            environmentOverrides,
            OutputPumps.Lines(WriteLineToStderr, WriteLineToStderr),
            cancellationToken,
            logger,
            onPhase);
    }

    public static async Task<CapturedProcessResult> RunCaptureAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default,
        IEnumerable<KeyValuePair<string, string?>>? environmentOverrides = null,
        ILogger? logger = null,
        Action<ProcessPhaseEvent>? onPhase = null,
        TimeSpan? timeout = null,
        string? standardInput = null,
        bool createNoWindow = false,
        bool killTreeOnTimeout = false)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var exitCode = await RunAsync(
            executable,
            arguments,
            workingDirectory,
            environmentOverrides,
            OutputPumps.Lines(line => stdout.AppendLine(line), line => stderr.AppendLine(line)),
            cancellationToken,
            logger,
            onPhase,
            timeout,
            standardInput,
            createNoWindow,
            killTreeOnTimeout).ConfigureAwait(false);

        return new CapturedProcessResult(exitCode, stdout.ToString(), stderr.ToString());
    }

    // NUL-framed protocols must not pass through line events, newline conversion or BOM detection.
    internal static async Task<CapturedProcessResult> RunCaptureRawAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null)
    {
        var psi = CreateStartInfo(ResolveExecutableOnPath(executable), arguments, workingDirectory, environmentOverrides);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new InvalidOperationException("Cannot start capture process.");

        using var output = new MemoryStream();
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken), stderr,
            process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        var text = new UTF8Encoding(false, true).GetString(output.GetBuffer(), 0, checked((int)output.Length));
        return new CapturedProcessResult(process.ExitCode, text, await stderr.ConfigureAwait(false));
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
        var combined = new StringBuilder();
        var stderrBuffer = new StringBuilder();
        var sync = new object();

        void WriteOutput(string line)
        {
            lock (sync)
            {
                combined.AppendLine(line);
            }

            effectiveStdout.WriteLine(line);
        }

        void WriteError(string line)
        {
            lock (sync)
            {
                combined.AppendLine(line);
                stderrBuffer.AppendLine(line);
            }

            effectiveStderr.WriteLine(line);
        }

        var exitCode = await RunAsync(executable, arguments, workingDirectory, environmentOverrides,
            OutputPumps.Lines(WriteOutput, WriteError), cancellationToken, logger, onPhase).ConfigureAwait(false);

        return new CapturedProcessResult(exitCode, combined.ToString(), stderrBuffer.ToString());
    }

    /// <summary>Capture exact text, including original line endings and unterminated final lines.</summary>
    public static async Task<CapturedProcessResult> RunCaptureWithTimeoutAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        int timeoutSeconds,
        IReadOnlyDictionary<string, string?>? environmentOverrides,
        CancellationToken cancellationToken,
        Func<string, string>? sanitizeDiagnostics = null,
        bool killTreeOnTimeout = false,
        Action<int, TimeSpan>? onSlowProcess = null)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var pumps = new OutputPumps(
            (reader, token) => ReadTextAsync(reader, stdout, token),
            (reader, token) => ReadTextAsync(reader, stderr, token));
        try
        {
            var exitCode = await RunAsync(executable, arguments, workingDirectory, environmentOverrides,
                pumps, cancellationToken, logger: null, onPhase: null, TimeSpan.FromSeconds(timeoutSeconds),
                killTreeOnTimeout: killTreeOnTimeout, onSlowProcess: onSlowProcess).ConfigureAwait(false);
            return new CapturedProcessResult(exitCode, stdout.ToString(), stderr.ToString());
        }
        catch (Exception error)
        {
            var partialOut = PartialText(stdout, workingDirectory, sanitizeDiagnostics);
            var partialErr = PartialText(stderr, workingDirectory, sanitizeDiagnostics);
            if (error is TimeoutException)
            {
                throw new TimeoutException(
                    $"{error.Message}\nPartial stdout:\n{partialOut}\nPartial stderr:\n{partialErr}", error);
            }

            if (partialOut.Length != 0 || partialErr.Length != 0)
            {
                error.Data["PartialStdOut"] = partialOut;
                error.Data["PartialStdErr"] = partialErr;
            }

            throw;
        }
    }

    private static string PartialText(StringBuilder buffer, string workingDirectory, Func<string, string>? sanitize)
    {
        try
        {
            string text;
            lock (buffer) { text = buffer.ToString(); }
            if (text.Length == 0) return text;

            // Redact before truncating: a cut through a credential could prevent the sanitizer matching it.
            sanitize ??= PalEnvironment.CreatePathRedactor(
                LogPathRedactor.TryDiscoverWorktreeRoot(workingDirectory) ?? workingDirectory).RedactText;
            var safe = sanitize(text);
            const int limit = 8192;
            return safe.Length <= limit ? safe : safe[..limit] + "… [truncated]";
        }
        catch (Exception)
        {
            // A faulty sanitizer must neither expose the original text nor replace the primary failure.
            return "<diagnostics unavailable>";
        }
    }

    private sealed record OutputPumps(
        Func<StreamReader, CancellationToken, Task> StdOut,
        Func<StreamReader, CancellationToken, Task> StdErr)
    {
        public static OutputPumps Lines(Action<string> stdout, Action<string> stderr) => new(
            (reader, token) => ReadLinesAsync(reader, stdout, token),
            (reader, token) => ReadLinesAsync(reader, stderr, token));
    }

    private static async Task PumpAsync(StreamReader reader, Func<StreamReader, CancellationToken, Task> pump, CancellationToken token)
    {
        using (reader)
        {
            // A buffered read can complete synchronously. Start both consumers before invoking either sink inline.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            await pump(reader, token).ConfigureAwait(false);
        }
    }

    private static async Task ReadLinesAsync(StreamReader reader, Action<string> write, CancellationToken token)
    {
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            token.ThrowIfCancellationRequested();
            write(line);
        }
    }

    private static async Task ReadTextAsync(StreamReader reader, StringBuilder buffer, CancellationToken token)
    {
        var chunk = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(chunk.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            // A timed-out read may still be unwinding when the caller snapshots partial diagnostics.
            lock (buffer) { buffer.Append(chunk, 0, count); }
        }
    }

    private static async Task WriteInputAsync(Stream input, string text, CancellationToken token)
    {
        // Close the pipe to signal EOF. No buffered writer may flush synchronously during timeout cleanup.
        await using (input.ConfigureAwait(false))
        {
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            await input.WriteAsync(Utf8NoBom.GetBytes(text), token).ConfigureAwait(false);
        }
    }

    private static async Task<int> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string?>>? environmentOverrides,
        OutputPumps? pumps,
        CancellationToken cancellationToken,
        ILogger? logger,
        Action<ProcessPhaseEvent>? onPhase,
        TimeSpan? timeout = null,
        string? standardInput = null,
        bool createNoWindow = false,
        bool killTreeOnTimeout = false,
        Action<int, TimeSpan>? onSlowProcess = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = timeout.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        deadline?.CancelAfter(timeout.GetValueOrDefault());
        var budget = deadline?.Token ?? cancellationToken;
        var resolved = ResolveExecutableOnPath(executable);
        var executableName = FormatSafeExecutableName(executable, resolved);
        var psi = CreateStartInfo(resolved, arguments, workingDirectory, environmentOverrides);
        psi.CreateNoWindow = createNoWindow;
        if (standardInput is not null)
        {
            psi.RedirectStandardInput = true;
            psi.StandardInputEncoding = Utf8NoBom;
        }

        if (pumps is not null)
        {
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = psi.StandardErrorEncoding = Utf8NoBom;
        }

        var process = new Process { StartInfo = psi };
        var stop = new CancellationTokenSource();
        var cleanupDeadline = new CancellationTokenSource();
        var pending = new List<Task>(4);
        Task? exit = null;
        var started = false;
        var notifyingStart = false;
        int? exitCode = null;
        Timer? slowProcessTimer = null;
        Stopwatch? totalClock = null;
        var slowReportGate = new object();
        var slowReportClosed = false;
        void ReportSlowProcess(bool finalReport = false)
        {
            if (onSlowProcess is null || totalClock is null) return;
            lock (slowReportGate)
            {
                if (slowReportClosed) return;
                if (finalReport) slowReportClosed = true;
                try { onSlowProcess(process.Id, totalClock.Elapsed); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    // Diagnostics are best effort and must not interrupt timeout cleanup.
                }
            }
        }
        void StopSlowProcessTimer()
        {
            lock (slowReportGate)
            {
                slowReportClosed = true;
            }

            slowProcessTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            slowProcessTimer?.Dispose();
            slowProcessTimer = null;
        }
        try
        {
            budget.ThrowIfCancellationRequested();
            // An observer may cancel and throw with the same token as the runner's budget.
            notifyingStart = true;
            EmitPhase(ProcessExecutionPhase.ProcessStart, executableName, 0, null, pumps is not null, logger, onPhase);
            notifyingStart = false;
            budget.ThrowIfCancellationRequested();
            var clock = Stopwatch.StartNew();
            totalClock = Stopwatch.StartNew();
            try
            {
                started = process.Start();
            }
            catch (Win32Exception error)
            {
                throw new Win32Exception(error.NativeErrorCode, $"Failed to start process '{executableName}' (OS error {error.NativeErrorCode}).");
            }

            if (!started)
            {
                throw new InvalidOperationException($"Failed to start process '{executableName}'.");
            }

            if (onSlowProcess is not null && timeout.HasValue)
            {
                var warningDelay = TimeSpan.FromSeconds(Math.Floor(timeout.Value.TotalSeconds * 0.9));
                slowProcessTimer = new Timer(_ => ReportSlowProcess(), null, warningDelay, Timeout.InfiniteTimeSpan);
            }

            // Do not use Begin*ReadLine: WaitForExitAsync would then also wait for inherited pipes.
            // Keep the original notification armed through stream cancellation and any Kill failure.
            exit = process.WaitForExitAsync(cleanupDeadline.Token);
            pending.Add(exit);
            if (pumps is not null)
            {
                pending.Add(PumpAsync(process.StandardOutput, pumps.StdOut, stop.Token));
                pending.Add(PumpAsync(process.StandardError, pumps.StdErr, stop.Token));
            }

            if (standardInput is not null)
            {
                pending.Add(WriteInputAsync(process.StandardInput.BaseStream, standardInput, stop.Token));
            }

            // A failed writer must interrupt the wait even if the child is blocked on its full pipe.
            while (pending.Count != 0)
            {
                var completed = await Task.WhenAny(pending).WaitAsync(budget).ConfigureAwait(false);
                pending.Remove(completed);
                await completed.ConfigureAwait(false);
                if (completed == exit && exitCode is null)
                {
                    StopSlowProcessTimer();
                    exitCode = process.ExitCode;
                    EmitPhase(ProcessExecutionPhase.ProcessExit, executableName, clock.Elapsed.TotalMilliseconds,
                        exitCode, pumps is not null, logger, onPhase);
                    clock.Restart();
                }
            }

            budget.ThrowIfCancellationRequested();
            if (pumps is not null)
            {
                EmitPhase(ProcessExecutionPhase.OutputDrain, executableName, clock.Elapsed.TotalMilliseconds,
                    exitCode, true, logger, onPhase);
            }

            return process.ExitCode;
        }
        catch (Exception error)
        {
            var canceled = !notifyingStart && error is OperationCanceledException cancellation &&
                cancellation.CancellationToken == budget && budget.IsCancellationRequested;
            var timedOut = canceled && !cancellationToken.IsCancellationRequested;
            if (started && timedOut && exitCode is null)
            {
                slowProcessTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                ReportSlowProcess(finalReport: true);
            }
            StopSlowProcessTimer();
            // Only an opted-in execution deadline owns descendants, never cancellation, faults or drain.
            var killTree = killTreeOnTimeout && timedOut && exitCode is null;
            var cleanup = started
                ? await CleanupAsync(process, exit, stop, cleanupDeadline, pending, killTree).ConfigureAwait(false)
                : "not started";
            if (timedOut)
            {
                var phase = exitCode is null ? "process execution" : $"output drain after exit {exitCode}";
                throw new TimeoutException(FormattableString.Invariant(
                    $"Process '{executableName}' timed out after {timeout?.TotalSeconds} seconds during {phase} ({cleanup})."), error);
            }

            if (canceled)
            {
                throw new OperationCanceledException($"Process '{executableName}' canceled ({cleanup}).", error, cancellationToken);
            }

            error.Data["ProcessCleanup"] = cleanup;
            throw;
        }
        finally
        {
            StopSlowProcessTimer();
            void DisposeResources()
            {
                cleanupDeadline.Dispose();
                stop.Dispose();
                process.Dispose();
            }

            // A native operation may still own the process or its streams after the cleanup deadline.
            if (pending.TrueForAll(task => task.IsCompleted)) DisposeResources();
            else _ = Task.WhenAll(pending).ContinueWith(completed =>
            {
                _ = completed.Exception;
                DisposeResources();
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private static async Task<string> CleanupAsync(
        Process process, Task? exit, CancellationTokenSource stop, CancellationTokenSource cleanupDeadline,
        List<Task> pending, bool killTree)
    {
        cleanupDeadline.CancelAfter(TimeSpan.FromSeconds(2));
        var token = cleanupDeadline.Token;
        // Do not queue the synchronous Kill behind potentially blocking pipe closes on the same worker.
        var terminate = exit?.IsCompletedSuccessfully == true ? Task.CompletedTask : Task.Factory.StartNew(() =>
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: killTree); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        pending.Add(terminate);
        pending.Add(stop.CancelAsync());
        if (process.StartInfo.RedirectStandardOutput)
        {
            pending.Add(Task.Run(() => process.StandardOutput.BaseStream.Dispose()));
            pending.Add(Task.Run(() => process.StandardError.BaseStream.Dispose()));
        }

        if (process.StartInfo.RedirectStandardInput)
        {
            pending.Add(Task.Run(() => process.StandardInput.BaseStream.Dispose()));
        }

        var all = Task.WhenAll(pending);
        try
        {
            await all.WaitAsync(token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A native pipe read can outlive cleanup. Observe its eventual fault without losing the original failure.
            _ = all.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        var status = exit?.IsCompletedSuccessfully == true ? "process exit confirmed" : "process exit unconfirmed";
        if (terminate.Exception is { } failure)
        {
            status += $"; termination failed: {failure.GetBaseException().GetType().Name}";
        }

        return all.IsCompleted ? status : status + "; cleanup deadline reached";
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

    public static ProcessStartInfo CreateStartInfo(
        string resolvedExecutable,
        IEnumerable<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string?>>? environmentOverrides)
    {
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };

        if (OperatingSystem.IsWindows() && IsWindowsBatchScript(resolvedExecutable))
        {
            psi.FileName = PalEnvironment.Get("ComSpec") ?? "cmd.exe";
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

        ApplyEnvironmentOverrides(psi, PalEnvironment.CurrentOverrides);
        ApplyEnvironmentOverrides(psi, environmentOverrides);

        return psi;
    }

    private static void ApplyEnvironmentOverrides(
        ProcessStartInfo psi,
        IEnumerable<KeyValuePair<string, string?>>? overrides)
    {
        if (overrides is null)
        {
            return;
        }

        foreach (var (key, value) in overrides)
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

        var pathEnv = PalEnvironment.Get("PATH");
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

        var pathExt = PalEnvironment.Get("PATHEXT");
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
