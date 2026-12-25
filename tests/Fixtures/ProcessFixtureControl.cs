using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Pal.Tests.Fixtures;

// One session per process test. Neither the control traffic nor its lifetime depends on redirected stdio.
internal sealed class ProcessFixtureControl : IAsyncDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _session;
    private volatile bool _connected;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ProcessFixtureControl(string? interruptedLease = null)
        : this(interruptedLease, expectInterruption: interruptedLease is not null) { }

    // This writer belongs to the test, not to an exclusive process invocation.
    internal static ProcessFixtureControl ForInheritedWriter(string leasePath) => new(leasePath, expectInterruption: false);

    internal static ProcessFixtureControl WithLeaseReady(string leasePath, bool expectInterruption) =>
        new(leasePath, expectInterruption, acknowledgeLease: true);

    private ProcessFixtureControl(string? leasePath, bool expectInterruption, bool acknowledgeLease = false)
    {
        var name = $"pal-{Guid.NewGuid():N}";
        EnvironmentOverrides = new Dictionary<string, string?>
        {
            ["PAL_PROCESS_FIXTURE_PIPE"] = name,
            ["PAL_PROCESS_FIXTURE_LEASE"] = leasePath,
        };
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _session = ServeAsync(expectInterruption, acknowledgeLease, _stop.Token);
    }

    public IReadOnlyDictionary<string, string?> EnvironmentOverrides { get; }
    public bool Connected => _connected;
    public Task WaitForReadyAsync() => _ready.Task.WaitAsync(TimeSpan.FromSeconds(3));

    // Safe in a ProcessExit callback even when the descendant has not connected (or was never started).
    public void Release() => _release.TrySetResult();

    public Task ConfirmAsync() => _session.WaitAsync(TimeSpan.FromSeconds(2));

    internal void VerifyLeaseHeld(Action<string> record)
    {
        var path = EnvironmentOverrides["PAL_PROCESS_FIXTURE_LEASE"]!;
        try
        {
            // GO precedes CreateNew. Probe immediately on return, without waiting for a late writer.
            using var unexpected = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            throw new InvalidOperationException("The controlled writer's lease was available before RELEASE.");
        }
        catch (IOException error) when (IsSharingViolation(error.HResult))
        {
            record($"Before RELEASE: exclusive open blocked (0x{error.HResult:X8}).");
        }
    }

    internal async Task VerifyAndReleaseInheritedWriterAsync(Action<string> record)
    {
        var path = EnvironmentOverrides["PAL_PROCESS_FIXTURE_LEASE"]!;
        Exception? primary = null;
        try
        {
            VerifyLeaseHeld(record);
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            Release();
            try { await ConfirmAsync(); } // D precedes the completion marker; wait for disconnect too.
            catch (Exception secondary) when (primary is not null)
            {
                primary.Data["WriterConfirmation"] = secondary.GetType().Name;
            }
        }

        using var released = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        if (released.Length != 1 || released.ReadByte() != 1)
            throw new InvalidDataException("Missing inherited writer completion marker.");
        record("After RELEASE, D and disconnect: exclusive open succeeded, marker=1.");
    }

    // Pause the real termination worker before its first handle access, never the independent exit wait.
    internal sealed class TerminationGate
    {
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Process? _process;
        private SafeProcessHandle? _handle;
        private Task? _deferredRelease;
        private readonly TaskCompletionSource<Task> _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task<Task> Entered => _entered.Task;
        // Process.Dispose can return without raising Component.Disposed. Observe the actual Release continuation.
        internal Task Disposed => _deferredRelease ?? throw new InvalidOperationException("Release was not deferred.");
        internal void ObserveDeferredRelease(Task release) => _deferredRelease = release;
        internal void Resume() => _resume.TrySetResult();

        internal SafeProcessHandle VerifyHandleOpen()
        {
            if (_handle is not { IsClosed: false, IsInvalid: false } || _process is null ||
                !ReferenceEquals(_process.SafeHandle, _handle) || _process.HasExited)
                throw new InvalidOperationException("The original process handle must remain usable until termination resumes.");
            return _handle;
        }

        internal Task PauseAsync(Process process, Task exit)
        {
            _process = process;
            _handle = process.SafeHandle;
            _entered.SetResult(exit);
            return _resume.Task;
        }
    }

    // Windows ERROR_SHARING_VIOLATION; Unix nonblocking flock reports raw EWOULDBLOCK.
    private static bool IsSharingViolation(int code)
    {
        if (OperatingSystem.IsWindows()) return code == unchecked((int)0x80070020);
        if (OperatingSystem.IsLinux()) return code == 11;
        return (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) && code == 35;
    }

    private async Task ServeAsync(bool expectInterruption, bool acknowledgeLease, CancellationToken token)
    {
        await _pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        _connected = true;
        // The fixture must receive GO before emitting output that could trigger cancellation or a sink fault.
        await _pipe.WriteAsync(acknowledgeLease ? "A"u8.ToArray() : "G"u8.ToArray(), token).ConfigureAwait(false);
        var reply = new byte[1];
        if (acknowledgeLease)
        {
            await _pipe.ReadExactlyAsync(reply, token).ConfigureAwait(false);
            if (reply[0] != 'A') throw new IOException("Process fixture did not acknowledge lease acquisition.");
        }
        _ready.TrySetResult();
        if (!expectInterruption)
        {
            await _release.Task.WaitAsync(token);
            await _pipe.WriteAsync("R"u8.ToArray(), token);
            await _pipe.ReadExactlyAsync(reply, token);
            if (reply[0] != 'D') throw new IOException("Process fixture did not acknowledge release.");
        }
        if (await _pipe.ReadAsync(reply, token) != 0)
            throw new IOException("Unexpected process fixture completion instead of disconnect.");
    }

    public async ValueTask DisposeAsync()
    {
        // Abort pending accepts and signal EOF on assertion failures without masking the primary exception.
        _stop.Cancel();
        _pipe.Dispose();
        try { await ConfirmAsync(); }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
        finally { _stop.Dispose(); }
    }
}
