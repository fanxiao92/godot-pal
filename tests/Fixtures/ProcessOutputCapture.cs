using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pal.Tests.Fixtures;

internal static class ProcessOutputCapture
{
    internal static Task<(int ExitCode, string Stdout, string Stderr)> RunJunctionAsync(string link, string target) =>
        RunAsync(new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "/c", "mklink", "/J", link, target }
        }, TimeSpan.FromSeconds(30));

    // Opt-in: partial output belongs to the caller, never to an exception or an unsanitized log.
    internal sealed class Diagnostics
    {
        internal int? ProcessId { get; set; }
        internal int? ExitCode { get; set; }
        internal readonly StringBuilder Stdout = new();
        internal readonly StringBuilder Stderr = new();

        internal string PartialOutput() => Snapshot(Stdout) + "\n" + Snapshot(Stderr);

        private static string Snapshot(StringBuilder output)
        {
            const int limit = 8192;
            lock (output)
                return output.Length <= limit ? output.ToString() : output.ToString(0, limit) + " [truncated]";
        }
    }

    internal static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        ProcessStartInfo start, TimeSpan runLimit, Diagnostics? diagnostics = null, bool killTreeOnTimeout = false,
        Func<Process, Task, Task>? beforeTerminate = null, Action<Task>? observeDeferredRelease = null)
    {
        using var deadline = new CancellationTokenSource(runLimit);
        var process = new Process { StartInfo = start };
        var stop = new CancellationTokenSource();
        var pending = new List<Task>();
        Task? exit = null;
        bool started = false;
        try
        {
            try { started = process.Start(); }
            catch (Win32Exception error)
            {
                throw new Win32Exception(error.NativeErrorCode, $"Process could not start (OS error {error.NativeErrorCode}).");
            }
            if (!started) throw new InvalidOperationException("Process did not start.");

            // Windows can expose a post-Kill exit code before the handle actually signals.
            exit = process.WaitForExitAsync();
            pending.Add(exit);
            if (diagnostics is not null) diagnostics.ProcessId = process.Id;
            var stdout = ReadAsync(process.StandardOutput, diagnostics?.Stdout, stop.Token);
            pending.Add(stdout);
            var stderr = ReadAsync(process.StandardError, diagnostics?.Stderr, stop.Token);
            pending.Add(stderr);
            // A failed read must interrupt the wait even if the child is blocked writing to that pipe.
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).WaitAsync(deadline.Token).ConfigureAwait(false);
                pending.Remove(completed);
                await completed.ConfigureAwait(false);
            }
            deadline.Token.ThrowIfCancellationRequested();
            process.StandardOutput.Dispose();
            process.StandardError.Dispose();
            if (diagnostics is not null) diagnostics.ExitCode = process.ExitCode;
            return (process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        catch (Exception error) when (started)
        {
            bool expired = error is OperationCanceledException canceled &&
                canceled.CancellationToken == deadline.Token && deadline.IsCancellationRequested;
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            if (exit?.IsCompletedSuccessfully != true)
                pending.Add(TerminateAsync(process, exit, expired && killTreeOnTimeout, beforeTerminate));
            pending.Add(stop.CancelAsync());
            if (start.RedirectStandardOutput) pending.Add(Task.Run(() => process.StandardOutput.Dispose()));
            if (start.RedirectStandardError) pending.Add(Task.Run(() => process.StandardError.Dispose()));
            var all = Task.WhenAll(pending);
            pending = [all];
            try { await all.WaitAsync(cleanup.Token).ConfigureAwait(false); }
            catch (Exception) { /* Preserve the run failure. Disposal observes any late faults. */ }
            int? exitCode = exit?.IsCompletedSuccessfully == true ? process.ExitCode : null;
            if (diagnostics is not null) diagnostics.ExitCode = exitCode;
            if (expired)
            {
                var timeout = new TimeoutException($"Process and output capture exceeded {runLimit.TotalSeconds:g} seconds.", error);
                if (exitCode.HasValue) timeout.Data["ExitCode"] = exitCode.Value;
                throw timeout;
            }
            throw;
        }
        finally { DisposeAfter(pending, process, stop, observeDeferredRelease); }
    }

    private static async Task<string> ReadAsync(StreamReader reader, StringBuilder? partial, CancellationToken token)
    {
        if (partial is null) return await reader.ReadToEndAsync(token).ConfigureAwait(false);
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            lock (partial) partial.Append(buffer, 0, count);
        }
        return partial.ToString();
    }

    internal static Task TerminateAsync(Process process, Task? exit, bool killTree,
        Func<Process, Task, Task>? beforeTerminate) => Task.Run(async () =>
    {
        if (beforeTerminate is not null && exit is not null) await beforeTerminate(process, exit).ConfigureAwait(false);
        if (exit?.IsCompletedSuccessfully == true || process.HasExited) return;
        try { process.Kill(entireProcessTree: killTree); }
        catch (InvalidOperationException) when (process.HasExited) { }
    });

    internal static void DisposeAfter(List<Task> pending, Process process, CancellationTokenSource stop,
        Action<Task>? observeDeferredRelease)
    {
        void Release(Task completed)
        {
            _ = completed.Exception;
            stop.Dispose();
            process.Dispose();
        }

        // The wait budget belongs to the caller, not to the native operations using these handles.
        var all = Task.WhenAll(pending);
        if (all.IsCompleted) Release(all);
        else
        {
            var release = all.ContinueWith(Release, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            observeDeferredRelease?.Invoke(release);
        }
    }
}
