using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Pal.Game.Tests.E2E;

/// <summary>
/// Out-of-process NDJSON policy bridge implementing IPlaytestPolicy (ADR-0013 / M12-4 #378).
/// Communicates with a local external AI agent process via stdin/stdout JSON lines (1 Observation -> 1 Action),
/// keeping the test binary completely free of cloud LLM SDKs and API credentials.
/// </summary>
public sealed class ExternalPolicyBridge : IPlaytestPolicy, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly int stepTimeoutMs;
    private readonly SemaphoreSlim requests = new(1, 1);
    private readonly CancellationTokenSource shutdown = new();
    private Task? disposal;
    private Session? session;
    private readonly List<Task> pendingCleanup = new();
    private CancellationTokenSource? cleanupDeadline;
    private const string CleanupFailure = "External policy process exit was not confirmed during cleanup.";

    internal ProcessStartInfo StartInfo { get; }
    internal Task? SessionExit => session?.Exit;
    internal Task? LastCleanup { get; private set; }
    internal Action<TimeSpan, CancellationToken>? TimeoutStarted { get; set; }
    internal Func<Task, Task>? BeforeTerminationAsync { get; set; }

    public ExternalPolicyBridge(
        string name,
        string executable,
        IReadOnlyList<string>? arguments = null,
        int stepTimeoutMs = 15000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        Name = name;
        this.stepTimeoutMs = Math.Max(500, stepTimeoutMs);
        StartInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };
        foreach (string arg in arguments ?? Array.Empty<string>())
            StartInfo.ArgumentList.Add(arg);
    }

    public string Name { get; }

    public async Task<PlaytestAction?> DecideNextAsync(PlaytestObservation observation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ThrowIfStopped(ct);
        await requests.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Start and pipe setup must not run on the Godot synchronization context.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            ThrowIfStopped(ct);
            if (session is not null && session.Exit.IsCompleted)
            {
                await CloseAsync().ConfigureAwait(false);
                ThrowIfStopped(ct);
            }
            if (session is null)
            {
                lock (shutdown)
                {
                    ThrowIfStopped(ct);
                    cleanupDeadline?.Dispose();
                    cleanupDeadline = null;
                }
                session = new Session(StartInfo);
            }
            ThrowIfStopped(ct);
            using var step = CancellationTokenSource.CreateLinkedTokenSource(ct, shutdown.Token);
            step.CancelAfter(stepTimeoutMs);
            try
            {
                step.Token.ThrowIfCancellationRequested();
                var reply = await session.ExchangeAsync(observation, step.Token).WaitAsync(step.Token).ConfigureAwait(false);
                step.Token.ThrowIfCancellationRequested();
                var action = ParseAction(reply);
                if (action is null)
                {
                    // Even a well-formed stop can be followed by buffered output on a still-live pipe.
                    await CloseAsync().ConfigureAwait(false);
                    ThrowIfStopped(ct);
                }
                return action;
            }
            catch (OperationCanceledException) when (step.IsCancellationRequested)
            {
                ThrowIfStopped(ct);
                throw new TimeoutException($"ExternalPolicyBridge '{Name}' timed out after {stepTimeoutMs}ms exchanging an action JSON line.");
            }
        }
        catch (Exception primary)
        {
            // NDJSON has no request IDs. Never let a late reply satisfy the next decision.
            try { await CloseAsync(interrupted: !shutdown.IsCancellationRequested).ConfigureAwait(false); }
            catch (Exception) { RecordCleanupFailure(primary); }
            throw;
        }
        finally { requests.Release(); }
    }

    private void ThrowIfStopped(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(shutdown.IsCancellationRequested, this);
    }

    private PlaytestAction? ParseAction(string? responseLine)
    {
        if (string.IsNullOrWhiteSpace(responseLine)) return null;
        string trimmed = responseLine.Trim();

        PlaytestAction? action;
        try
        {
            action = JsonSerializer.Deserialize<PlaytestAction>(trimmed, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"ExternalPolicyBridge '{Name}' returned malformed action JSON at byte {ex.BytePositionInLine}.");
        }

        if (action is null || string.Equals(action.Kind, "stop", StringComparison.OrdinalIgnoreCase))
            return null;

        return action;
    }

    // Unlike await using, a failing finally must not overwrite the driver's exception or cancellation.
    internal async Task RunAndDisposeAsync(Func<ExternalPolicyBridge, Task> run)
    {
        try { await run(this); }
        catch (Exception primary)
        {
            try { await DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { RecordCleanupFailure(primary); }
            throw;
        }
        await DisposeAsync().ConfigureAwait(false);
    }

    private static void RecordCleanupFailure(Exception primary)
    {
        if (!primary.Data.IsReadOnly) primary.Data["ExternalPolicyCleanup"] = CleanupFailure;
    }

    public ValueTask DisposeAsync()
    {
        lock (shutdown)
        {
            if (disposal is null)
            {
                // Start before cancellation and the semaphore wait. A decision already closing this
                // session and all repeated disposals race the same monotonic timer, never a fresh one.
                var deadline = CleanupDeadline();
                disposal = WaitForCleanupAsync(DisposeCoreAsync(), deadline);
            }
            return new ValueTask(disposal);
        }
    }

    // Called under the shutdown lock. Only the waits use this token, never the session's exit or I/O.
    private CancellationToken CleanupDeadline() =>
        (cleanupDeadline ??= StartTimeout(TimeSpan.FromSeconds(2))).Token;

    private CancellationTokenSource StartTimeout(TimeSpan duration)
    {
        var timeout = new CancellationTokenSource(duration);
        TimeoutStarted?.Invoke(duration, timeout.Token);
        return timeout;
    }

    private async Task DisposeCoreAsync()
    {
        // Mark shutdown immediately, but never run linked cancellation callbacks under the lock.
        await shutdown.CancelAsync().ConfigureAwait(false);
        await requests.WaitAsync().ConfigureAwait(false);
        try
        {
            if (session is not null) await Detach(interrupted: false, disposing: true).ConfigureAwait(false);
            if (pendingCleanup.Exists(cleanup => !cleanup.IsCompletedSuccessfully))
                throw new InvalidOperationException(CleanupFailure);
        }
        finally
        {
            // A decision can still need the shared token after the disposal waiter has timed out.
            cleanupDeadline!.Dispose();
            shutdown.Dispose();
            requests.Release();
        }
    }

    private async Task CloseAsync(bool interrupted = false)
    {
        if (session is null) return;
        CancellationToken deadline;
        lock (shutdown) deadline = CleanupDeadline();
        var cleanup = Detach(interrupted, disposing: false);
        try { await WaitForCleanupAsync(cleanup, deadline).ConfigureAwait(false); }
        catch
        {
            pendingCleanup.RemoveAll(task => task.IsCompletedSuccessfully);
            pendingCleanup.Add(cleanup);
            throw;
        }
    }

    private Task Detach(bool interrupted, bool disposing)
    {
        var owned = session!;
        session = null;
        var beforeTermination = BeforeTerminationAsync;
        return LastCleanup = Task.Run(() => owned.StopAsync(interrupted, disposing, beforeTermination, StartTimeout));
    }

    private static async Task WaitForCleanupAsync(Task cleanup, CancellationToken deadline)
    {
        // The observer and owner outlive the caller's wait, including a late semaphore acquisition.
        try { await ObserveAsync(cleanup).WaitAsync(deadline).ConfigureAwait(false); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new InvalidOperationException(CleanupFailure);
        }
        if (!cleanup.IsCompletedSuccessfully) throw new InvalidOperationException(CleanupFailure);
    }

    private static async Task ObserveAsync(Task task) =>
        await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private sealed class Session
    {
        private readonly Process process;
        private readonly Task stderr;
        private Task exchange = Task.CompletedTask;

        internal Session(ProcessStartInfo start)
        {
            try { process = Process.Start(start) ?? throw new InvalidOperationException("External policy did not start."); }
            catch (Win32Exception error)
            {
                throw new Win32Exception(error.NativeErrorCode, $"External policy could not start (OS error {error.NativeErrorCode}).");
            }
            // Arm the handle notification before any kill; an exit code alone can precede handle signaling.
            Exit = process.WaitForExitAsync();
            stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        }

        internal Task Exit { get; }

        internal Task<string?> ExchangeAsync(PlaytestObservation observation, CancellationToken token)
        {
            // Anonymous pipe I/O can ignore cancellation. Bound the wait, not just individual stream calls.
            var pending = Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();
                string line = JsonSerializer.Serialize(observation, JsonOptions);
                token.ThrowIfCancellationRequested();
                await process.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
                await process.StandardInput.FlushAsync().ConfigureAwait(false);
                return await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            });
            exchange = pending;
            return pending;
        }

        internal async Task StopAsync(bool interrupted, bool disposing, Func<Task, Task>? beforeTerminationAsync,
            Func<TimeSpan, CancellationTokenSource> startTimeout)
        {
            // Never flush a blocked writer on the caller's thread. Only normal disposal retains the
            // original tree fallback, and only after stdin has closed and a full second has elapsed.
            var eof = Task.Run(() => process.StandardInput.BaseStream.Dispose());
            try
            {
                bool allowTree = false;
                if (!interrupted)
                {
                    // A shutdown can also interrupt a blocked write. In that case only the owned
                    // process may be stopped, without waiting indefinitely for the writer to unblock.
                    if (disposing || exchange.IsCompleted) await ObserveAsync(eof).ConfigureAwait(false);
                    if (!Exit.IsCompletedSuccessfully)
                    {
                        using var grace = startTimeout(TimeSpan.FromSeconds(1));
                        try { await ObserveAsync(Exit).WaitAsync(grace.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (grace.IsCancellationRequested)
                        {
                            allowTree = disposing && eof.IsCompletedSuccessfully;
                        }
                    }
                }
                if (beforeTerminationAsync is not null) await beforeTerminationAsync(Exit).ConfigureAwait(false);
                if (!Exit.IsCompletedSuccessfully && !process.HasExited)
                {
                    try { process.Kill(entireProcessTree: allowTree); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                }
            }
            finally
            {
                // No stream or handle is released while a late exchange, drain or termination still uses it.
                await Task.WhenAll(ObserveAsync(Exit), ObserveAsync(eof), ObserveAsync(exchange), ObserveAsync(stderr))
                    .ConfigureAwait(false);
                using var handle = process;
                using var output = process.StandardOutput;
                using var error = process.StandardError;
                await Exit.ConfigureAwait(false);
            }
        }
    }
}
