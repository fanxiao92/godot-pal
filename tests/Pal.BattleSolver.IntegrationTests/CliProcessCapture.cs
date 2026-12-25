using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Pal.Tests.Fixtures;

namespace Pal.BattleSolver.Tests;

// Shared only by these process tests so liveness regressions exercise the real capture boundary.
internal static class CliProcessCapture
{
    internal static async Task<(int ExitCode, string Stdout, string Stderr)> Run(
        ProcessStartInfo start, string evidence, TimeSpan runLimit,
        Func<Process, Task, Task>? beforeTerminate = null, Action<string>? beforeEvidenceWrite = null,
        Action<Task>? observeDeferredRelease = null)
    {
        File.WriteAllText(Path.Combine(evidence, "command.json"), JsonSerializer.Serialize(new
        {
            executable = start.FileName, argv = start.ArgumentList.ToArray(), workingDirectory = start.WorkingDirectory,
            timeoutSeconds = runLimit.TotalSeconds
        }));
        var deadline = new CancellationTokenSource(runLimit);
        var process = new Process { StartInfo = start };
        var operations = new List<Task>();
        var elapsed = Stopwatch.StartNew();
        // No managed output buffer: bytes already copied remain readable even on failure.
        FileStream? stdoutFile = null, stderrFile = null;
        Task stdout = Task.CompletedTask, stderr = Task.CompletedTask;
        Task stdoutFlush = Task.CompletedTask, stderrFlush = Task.CompletedTask;
        Task? exit = null;
        bool started = false, capturing = false, expired = false;
        int? pid = null;
        string phase = "created";
        string? failurePhase = null;
        Exception? failure = null;
        var cleanupErrors = new List<string>();

        FileStream OpenLog(string name) => new(Path.Combine(evidence, name), FileMode.Create, FileAccess.Write,
            FileShare.ReadWrite, bufferSize: 1, FileOptions.Asynchronous);

        int? ExitCode()
        {
            return exit?.IsCompletedSuccessfully == true ? process.ExitCode : null;
        }

        void Stage(string next)
        {
            phase = next;
            beforeEvidenceWrite?.Invoke(phase);
            File.AppendAllText(Path.Combine(evidence, "stages.jsonl"), JsonSerializer.Serialize(new
            {
                phase, elapsedMs = elapsed.Elapsed.TotalMilliseconds, pid, exitCode = ExitCode(),
                stdout = capturing ? stdout.Status.ToString() : "not-started",
                stderr = capturing ? stderr.Status.ToString() : "not-started"
            }) + "\n");
        }

        void Result(string status)
        {
            beforeEvidenceWrite?.Invoke("result:" + status);
            // A failed final write must not truncate the first failure snapshot.
            string path = Path.Combine(evidence, "result.json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new
            {
                status, pid, exitCode = ExitCode(), phase, failurePhase, elapsedMs = elapsed.Elapsed.TotalMilliseconds,
                timedOut = failure is TimeoutException, error = failure?.ToString(),
                stdoutComplete = capturing && stdout.IsCompletedSuccessfully,
                stderrComplete = capturing && stderr.IsCompletedSuccessfully,
                cleanupLimitSeconds = 2, cleanupErrors
            }));
            File.Move(path + ".tmp", path, overwrite: true);
        }

        // After a failure, evidence is best effort, never a prerequisite for terminating the child.
        void Record(Action write)
        {
            try { write(); }
            catch (Exception error)
            {
                if (failure is null)
                {
                    failure = error;
                    failurePhase = phase;
                }
                else cleanupErrors.Add($"evidence {phase}: {error.GetType().Name}");
            }
        }

        try
        {
            stdoutFile = OpenLog("stdout.log");
            stderrFile = OpenLog("stderr.log");
            Stage("start");
            Result("running");
            if (!process.Start()) throw new InvalidOperationException("CLI did not start.");
            started = true;
            // Keep the original exit notification armed even when the run deadline expires.
            exit = process.WaitForExitAsync();
            operations.Add(exit);
            pid = process.Id;
            Stage("start-streams");
            stdout = process.StandardOutput.BaseStream.CopyToAsync(stdoutFile, deadline.Token);
            operations.Add(stdout);
            stderr = process.StandardError.BaseStream.CopyToAsync(stderrFile, deadline.Token);
            operations.Add(stderr);
            capturing = true;
            Stage("wait-exit");
            var pending = new List<Task> { exit, stdout, stderr };
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).WaitAsync(deadline.Token);
                pending.Remove(completed);
                await completed;
                if (completed == exit) Stage("wait-streams");
            }
            Stage("flush");
            stdoutFlush = stdoutFile.FlushAsync(deadline.Token);
            operations.Add(stdoutFlush);
            stderrFlush = stderrFile.FlushAsync(deadline.Token);
            var flush = Task.WhenAll(stdoutFlush, stderrFlush);
            operations.Add(flush);
            await flush.WaitAsync(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            Stage("run-complete");
        }
        catch (Exception error)
        {
            failurePhase = phase;
            expired = error is OperationCanceledException canceled && canceled.CancellationToken == deadline.Token &&
                deadline.IsCancellationRequested;
            failure = expired
                ? new TimeoutException($"Solver CLI exceeded {runLimit.TotalSeconds:g} seconds during {phase}.", error)
                : error;
            Record(() => Stage(failure is TimeoutException ? "deadline-exceeded" : "failed"));
            // Persist the original failure before any cleanup operation can stall or fail.
            Record(() => Result("failed"));
        }

        static async Task CloseLogAsync(FileStream file, Task copy, Task flush)
        {
            // The run already owns these errors. Never close a log underneath an outstanding write.
            await Task.WhenAll(copy, flush).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await file.DisposeAsync().ConfigureAwait(false);
        }

        try
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            async Task Cleanup(string name, Func<Task> action, bool allowCanceled = false)
            {
                Record(() => Stage(name));
                try
                {
                    Task operation = action();
                    operations.Add(operation);
                    await operation.WaitAsync(cleanup.Token);
                }
                catch (OperationCanceledException) when (allowCanceled && !cleanup.IsCancellationRequested) { }
                catch (Exception error) { cleanupErrors.Add($"{name}: {error.GetType().Name}"); }
            }

            Record(() => Stage("cleanup-start"));
            if (failure is not null && started && exit?.IsCompletedSuccessfully != true)
            {
                bool killTree = expired && failurePhase == "wait-exit";
                await Cleanup(killTree ? "kill-tree" : "kill", () =>
                    ProcessOutputCapture.TerminateAsync(process, exit, killTree, beforeTerminate));
                if (exit is not null) await Cleanup("cleanup-wait-exit", () => exit);
            }
            await Cleanup("cancel-streams", deadline.CancelAsync);
            if (started && start.RedirectStandardOutput)
                await Cleanup("close-stdout-pipe", () => Task.Run(() => process.StandardOutput.Dispose()));
            if (started && start.RedirectStandardError)
                await Cleanup("close-stderr-pipe", () => Task.Run(() => process.StandardError.Dispose()));
            await Cleanup("cleanup-streams", () => Task.WhenAll(stdout, stderr), allowCanceled: true);
            if (stdoutFile is not null) await Cleanup("close-stdout-log", () => CloseLogAsync(stdoutFile, stdout, stdoutFlush));
            if (stderrFile is not null) await Cleanup("close-stderr-log", () => CloseLogAsync(stderrFile, stderr, stderrFlush));
            if (failure is null && cleanupErrors.Count > 0)
            {
                failurePhase = phase;
                failure = new IOException("CLI evidence cleanup did not complete: " + string.Join("; ", cleanupErrors));
            }
            if (failure is null) Record(() => Stage("completed"));
            if (failure is null) Record(() => Result("completed"));
            if (failure is not null)
            {
                Record(() => Stage("failed-complete"));
                Record(() => Result("failed"));
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
            return (process.ExitCode, File.ReadAllText(Path.Combine(evidence, "stdout.log")),
                File.ReadAllText(Path.Combine(evidence, "stderr.log")));
        }
        finally { ProcessOutputCapture.DisposeAfter(operations, process, deadline, observeDeferredRelease); }
    }

    internal static string CreateEvidenceDirectory()
    {
        string evidence = Path.Combine(ArtifactsDirectory(), "solver-cli-processes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(evidence);
        return evidence;
    }

    internal static string ArtifactsDirectory()
    {
        string? configured = Environment.GetEnvironmentVariable("PAL_ARTIFACTS_DIR");
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        return Path.Combine(RepositoryDirectory(), ".artifacts", "solver-cli-tests");
    }

    internal static string RepositoryDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "GodotPal.sln")))
                return directory.FullName;
        throw new InvalidOperationException("Solver CLI process tests require the repository directory.");
    }
}
