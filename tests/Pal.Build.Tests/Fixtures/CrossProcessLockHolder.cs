using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Pal.Build.Tests.Fixtures;

/// <summary>Holds a real cross-process FileShare.None lock for the duration of the supplied action.</summary>
public sealed class CrossProcessLockHolder(string lockPath, string ownerLabel = "external-holder", int? slot = null,
    string? worktree = null, string? worktreeKey = null, bool writeSidecar = true)
{
    public int Pid { get; private set; }
    public string? Token { get; } = writeSidecar ? Guid.NewGuid().ToString("N") : null;

    public Task RunAsync(Action action) => RunAsync(() =>
    {
        action();
        return Task.CompletedTask;
    });

    public Task RunAsync(Func<Task> action)
    {
        var dir = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var metadata = new Dictionary<string, object?> { ["pid"] = 0, ["owner"] = ownerLabel };
        if (slot.HasValue) metadata["slot"] = slot.Value;
        if (!string.IsNullOrWhiteSpace(worktree)) metadata["worktree"] = worktree;
        if (!string.IsNullOrWhiteSpace(worktreeKey)) metadata["worktreeKey"] = worktreeKey;
        metadata["acquiredAtUtc"] = DateTime.UtcNow.ToString("O");
        metadata["token"] = Token;

        const string script = """
            $ErrorActionPreference = 'Stop'
            $lockPath = $env:PAL_TEST_LOCK_PATH
            $sidecar = $lockPath + '.owner.json'
            $json = ([string]$env:PAL_TEST_LOCK_METADATA).Replace('"pid":0', '"pid":' + $PID)
            $stream = [IO.FileStream]::new($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
            try {
                if ($json) {
                    $json += "`n"
                    [IO.File]::WriteAllText($sidecar, $json, [Text.UTF8Encoding]::new($false))
                }
                [Console]::Out.WriteLine('READY')
                [Console]::Out.Flush()
                [void][Console]::In.ReadLine()
            } finally {
                try {
                    if ($json -and [IO.File]::Exists($sidecar) -and [IO.File]::ReadAllText($sidecar) -ceq $json) {
                        [IO.File]::Delete($sidecar)
                    }
                } finally { $stream.Dispose() }
            }
            """;
        // Keep paths and tokens out of the command line without changing the parent's environment.
        var start = new ProcessStartInfo(ResolvePowerShellExecutable());
        start.Environment["PAL_TEST_LOCK_PATH"] = lockPath;
        start.Environment["PAL_TEST_LOCK_METADATA"] = writeSidecar ? JsonSerializer.Serialize(metadata) : string.Empty;
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        return RunChildAsync(start, TimeSpan.FromSeconds(15), action);
    }

    internal async Task RunChildAsync(ProcessStartInfo start, TimeSpan readyTimeout, Func<Task> action,
        Func<Process, Task, Task>? beforeTerminate = null, Action<Task>? observeDeferredRelease = null)
    {
        start.UseShellExecute = false;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = start.StandardErrorEncoding = new UTF8Encoding(false);
        using var deadline = new CancellationTokenSource(readyTimeout);
        var child = new Process { StartInfo = start };
        var pending = new List<Task>();
        Task? exit = null;
        Task cleanupWork = Task.CompletedTask;
        CancellationTokenSource? budget = null;
        bool started = false;
        int? ownerPid = null;
        try
        {
            try { started = child.Start(); }
            catch (Win32Exception error)
            {
                throw new InvalidOperationException($"Lock holder could not start (OS error {error.NativeErrorCode}).");
            }
            if (!started) throw new InvalidOperationException("Lock holder did not start.");

            // Arm once: Windows can expose a termination code before the handle is signaled.
            exit = child.WaitForExitAsync();
            pending.Add(exit);
            ownerPid = Pid = child.Id;
            // Discard diagnostics: even a failed PowerShell command can echo script text and tokens.
            pending.Add(DrainAsync(child.StandardError));
            var ready = child.StandardOutput.ReadLineAsync();
            pending.Add(ready);
            try
            {
                var first = await Task.WhenAny(ready, exit).WaitAsync(deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                if (first != ready || (await ready)?.Trim() != "READY" || child.HasExited)
                    throw new InvalidOperationException("Lock holder failed before READY.");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException("Lock holder timed out waiting for READY.");
            }

            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            pending.Add(DrainAsync(child.StandardOutput));
            await action();
            if (child.HasExited) throw new InvalidOperationException("Lock holder exited before release.");

            // EOF also releases the lock if the parent dies. Never wait for output before signaling it.
            pending.Add(child.StandardInput.DisposeAsync().AsTask());
            var released = Task.WhenAll(pending);
            pending = [released];
            await released.WaitAsync(TimeSpan.FromSeconds(5));
            if (child.ExitCode != 0) throw new InvalidOperationException($"Lock holder exited with code {child.ExitCode}.");
        }
        catch (Exception primary) when (started)
        {
            // A failed assertion or handshake stays primary even when termination also fails.
            budget = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var token = budget.Token;
            pending.Add(Task.Run(() => child.StandardInput.BaseStream.Dispose()));
            pending.Add(Task.Run(() => child.StandardOutput.Dispose()));
            pending.Add(Task.Run(() => child.StandardError.Dispose()));
            pending.Add(Task.Run(async () =>
            {
                if (beforeTerminate is not null && exit is not null) await beforeTerminate(child, exit);
                if (exit?.IsCompletedSuccessfully == true || child.HasExited) return;
                try { child.Kill(); }
                catch (InvalidOperationException) when (child.HasExited) { }
            }));
            // Even a failed Kill must not bypass exit confirmation or sidecar ownership checks.
            var cleanup = Task.Run(async () =>
            {
                if (exit is null) throw new InvalidOperationException("No exit notification.");
                await exit.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (ownerPid.HasValue) RemoveAbandonedSidecar(ownerPid.Value, token);
            });
            pending.Add(cleanup);
            cleanupWork = Task.WhenAll(pending);
            try { await cleanupWork.WaitAsync(token); }
            catch (Exception secondary)
            {
                primary.Data["LockHolderCleanup"] = cleanup.IsCompletedSuccessfully
                    ? $"Process exit confirmed; cleanup: {secondary.GetType().Name}"
                    : $"Cleanup incomplete: {cleanup.Exception?.GetBaseException().GetType().Name ?? secondary.GetType().Name}";
            }
            throw;
        }
        finally
        {
            // The original exit task remains in cleanupWork even if the sidecar check has timed out.
            void Release(Task completed)
            {
                _ = completed.Exception;
                budget?.Dispose();
                child.Dispose();
            }
            if (cleanupWork.IsCompleted) Release(cleanupWork);
            else
            {
                var release = cleanupWork.ContinueWith(Release, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                observeDeferredRelease?.Invoke(release);
            }
        }
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        using (reader)
        {
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            await reader.BaseStream.CopyToAsync(Stream.Null);
        }
    }

    private void RemoveAbandonedSidecar(int ownerPid, CancellationToken cancellation)
    {
        var sidecar = lockPath + ".owner.json";
        if (Token is null || !File.Exists(sidecar)) return;
        // A killed child cannot run its finally. Reacquire before inspecting and deleting, never after unlocking.
        using var lease = File.Open(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (!File.Exists(sidecar)) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(sidecar));
        if (doc.RootElement.TryGetProperty("token", out var token) && token.GetString() == Token &&
            doc.RootElement.TryGetProperty("pid", out var pid) && pid.GetInt32() == ownerPid)
        {
            cancellation.ThrowIfCancellationRequested();
            File.Delete(sidecar);
        }
    }

    private static string ResolvePowerShellExecutable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var candidates = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : new[] { "pwsh" };
        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            foreach (var name in candidates)
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full)) return full;
            }
        }
        return candidates[0];
    }
}
