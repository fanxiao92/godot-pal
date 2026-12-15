using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace Pal.BattleSolver.Tests;

// Shared only by these process tests so liveness regressions exercise the real capture boundary.
internal static class CliProcessCapture
{
    internal static async Task<(int ExitCode, string Stdout, string Stderr)> Run(
        ProcessStartInfo start, string evidence, TimeSpan runLimit)
    {
        File.WriteAllText(Path.Combine(evidence, "command.json"), JsonSerializer.Serialize(new
        {
            executable = start.FileName, argv = start.ArgumentList.ToArray(), workingDirectory = start.WorkingDirectory,
            timeoutSeconds = runLimit.TotalSeconds
        }));
        using var process = new Process { StartInfo = start };
        using var deadline = new CancellationTokenSource(runLimit);
        var elapsed = Stopwatch.StartNew();
        // No managed output buffer: bytes already copied remain readable even on failure.
        var stdoutFile = OpenLog("stdout.log");
        var stderrFile = OpenLog("stderr.log");
        Task stdout = Task.CompletedTask, stderr = Task.CompletedTask;
        bool started = false, capturing = false;
        int? pid = null;
        string phase = "created";
        string? failurePhase = null;
        Exception? failure = null;
        var cleanupErrors = new List<string>();

        FileStream OpenLog(string name) => new(Path.Combine(evidence, name), FileMode.Create, FileAccess.Write,
            FileShare.ReadWrite, bufferSize: 1, FileOptions.Asynchronous);

        int? ExitCode()
        {
            return started && process.HasExited ? process.ExitCode : null;
        }

        void Stage(string next)
        {
            phase = next;
            File.AppendAllText(Path.Combine(evidence, "stages.jsonl"), JsonSerializer.Serialize(new
            {
                phase, elapsedMs = elapsed.Elapsed.TotalMilliseconds, pid, exitCode = ExitCode(),
                stdout = capturing ? stdout.Status.ToString() : "not-started",
                stderr = capturing ? stderr.Status.ToString() : "not-started"
            }) + "\n");
        }

        void Result(string status)
        {
            File.WriteAllText(Path.Combine(evidence, "result.json"), JsonSerializer.Serialize(new
            {
                status, pid, exitCode = ExitCode(), phase, failurePhase, elapsedMs = elapsed.Elapsed.TotalMilliseconds,
                timedOut = failure is TimeoutException, error = failure?.ToString(),
                stdoutComplete = capturing && stdout.IsCompletedSuccessfully,
                stderrComplete = capturing && stderr.IsCompletedSuccessfully,
                cleanupLimitSeconds = 2, cleanupErrors
            }));
        }

        // A bounded wait may leave an OS operation pending; observe any later fault without waiting for it.
        static void Observe(Task operation) => _ = operation.ContinueWith(
            completed => { _ = completed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        try
        {
            Stage("start");
            Result("running");
            if (!process.Start()) throw new InvalidOperationException("CLI did not start.");
            started = true;
            pid = process.Id;
            Stage("start-streams");
            stdout = process.StandardOutput.BaseStream.CopyToAsync(stdoutFile, deadline.Token);
            stderr = process.StandardError.BaseStream.CopyToAsync(stderrFile, deadline.Token);
            capturing = true;
            Observe(stdout);
            Observe(stderr);
            Stage("wait-exit");
            await process.WaitForExitAsync(deadline.Token).WaitAsync(deadline.Token);
            Stage("wait-streams");
            await Task.WhenAll(stdout, stderr).WaitAsync(deadline.Token);
            Stage("flush");
            await Task.WhenAll(stdoutFile.FlushAsync(deadline.Token), stderrFile.FlushAsync(deadline.Token))
                .WaitAsync(deadline.Token);
            Stage("run-complete");
        }
        catch (Exception error)
        {
            failurePhase = phase;
            failure = error is OperationCanceledException && deadline.IsCancellationRequested
                ? new TimeoutException($"Solver CLI exceeded {runLimit.TotalSeconds:g} seconds during {phase}.", error)
                : error;
            Stage(failure is TimeoutException ? "deadline-exceeded" : "failed");
            // Persist the original failure before any cleanup operation can stall or fail.
            Result("failed");
        }

        using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            async Task Cleanup(string name, Func<Task> action, bool allowCanceled = false)
            {
                Stage(name);
                try
                {
                    Task operation = action();
                    Observe(operation);
                    await operation.WaitAsync(cleanup.Token);
                }
                catch (OperationCanceledException) when (allowCanceled && !cleanup.IsCancellationRequested) { }
                catch (Exception error) { cleanupErrors.Add($"{name}: {error.GetType().Name}: {error.Message}"); }
            }

            Stage("cleanup-start");
            if (failure is not null && started && !process.HasExited)
            {
                await Cleanup("kill-tree", () => Task.Run(() =>
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                }));
                await Cleanup("cleanup-wait-exit", () => process.WaitForExitAsync(cleanup.Token));
            }
            await Cleanup("cancel-streams", () => deadline.CancelAsync());
            if (started)
            {
                await Cleanup("close-stdout-pipe", () => process.StandardOutput.BaseStream.DisposeAsync().AsTask());
                await Cleanup("close-stderr-pipe", () => process.StandardError.BaseStream.DisposeAsync().AsTask());
            }
            await Cleanup("cleanup-streams", () => Task.WhenAll(stdout, stderr), allowCanceled: true);
            await Cleanup("close-stdout-log", () => stdoutFile.DisposeAsync().AsTask());
            await Cleanup("close-stderr-log", () => stderrFile.DisposeAsync().AsTask());
            if (failure is null && cleanupErrors.Count > 0)
            {
                failurePhase = phase;
                failure = new IOException("CLI evidence cleanup did not complete: " + string.Join("; ", cleanupErrors));
            }
            Stage(failure is null ? "completed" : "failed-complete");
            Result(failure is null ? "completed" : "failed");
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return (process.ExitCode, File.ReadAllText(Path.Combine(evidence, "stdout.log")),
            File.ReadAllText(Path.Combine(evidence, "stderr.log")));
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
