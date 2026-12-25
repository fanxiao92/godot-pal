using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Pal.Tests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace Pal.BattleSolver.Tests;

public sealed class CliProcessCaptureTests(ITestOutputHelper testOutput)
{
    [Fact]
    public async Task ProcessOutputCapture_Preserves_nonzero_exit_and_both_unterminated_streams()
    {
        var start = Fixture("Output");
        start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
        var result = await ProcessOutputCapture.RunAsync(start, TimeSpan.FromSeconds(3));
        Assert.Equal(7, result.ExitCode);
        Assert.Equal($"正常 stdout 中文{Environment.NewLine}{new string('O', 262144)}", result.Stdout);
        Assert.Equal($"正常 stderr 中文{Environment.NewLine}{new string('E', 262144)}", result.Stderr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessOutputCapture_Stops_live_writer_before_returning_the_primary_failure(bool invalidEncoding)
    {
        var leasePath = Path.Combine(CliProcessCapture.CreateEvidenceDirectory(), "live.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: leasePath);
        var start = Fixture("Live", control);
        // The fixture writes UTF-8. A strict UTF-32 decoder faults before the writer closes its pipe.
        if (invalidEncoding) start.StandardErrorEncoding = new UTF32Encoding(false, false, true);
        var error = await Record.ExceptionAsync(() => ProcessOutputCapture.RunAsync(start, TimeSpan.FromSeconds(3)));
        if (invalidEncoding) Assert.IsType<DecoderFallbackException>(error);
        else Assert.IsType<TimeoutException>(error);
        using var lease = File.Open(leasePath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(0, lease.Length);
        await control.ConfirmAsync();
    }

    [Fact]
    public async Task ProcessOutputCapture_Inherited_writer_cannot_turn_an_expired_drain_into_success()
    {
        var leasePath = Path.Combine(CliProcessCapture.CreateEvidenceDirectory(), "inherited.lock");
        await using var control = ProcessFixtureControl.ForInheritedWriter(leasePath);
        var outcome = Record.ExceptionAsync(() => ProcessOutputCapture.RunAsync(
            Fixture("InheritedParent", control), TimeSpan.FromSeconds(3)));
        // Release even a broken implementation, but never count the test guard as the runner's timeout.
        bool guardExpired = false;
        try { await outcome.WaitAsync(TimeSpan.FromSeconds(5.5)); }
        catch (TimeoutException) { guardExpired = true; }
        if (guardExpired)
        {
            control.Release();
            await control.ConfirmAsync();
        }
        else
        {
            await control.VerifyAndReleaseInheritedWriterAsync(testOutput.WriteLine);
        }
        var error = Assert.IsType<TimeoutException>(await outcome.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(guardExpired);
        Assert.Equal(0, error.Data["ExitCode"]);
    }

    [Fact]
    public async Task ProcessOutputCapture_DefaultTimeoutKeepsHandleUntilExitAndLeavesInheritedWriterToOwner()
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        string parentLease = Path.Combine(evidence, "parent.lock");
        string writerLease = Path.Combine(evidence, "writer.lock");
        await using var parent = ProcessFixtureControl.WithLeaseReady(parentLease, expectInterruption: true);
        await using var writer = ProcessFixtureControl.WithLeaseReady(writerLease, expectInterruption: false);
        var start = Fixture("LiveParent", parent);
        start.Environment["PAL_PROCESS_FIXTURE_WRITER_PIPE"] = writer.EnvironmentOverrides["PAL_PROCESS_FIXTURE_PIPE"];
        start.Environment["PAL_PROCESS_FIXTURE_WRITER_LEASE"] = writerLease;
        var gate = new ProcessFixtureControl.TerminationGate();
        var diagnostics = new ProcessOutputCapture.Diagnostics();
        var elapsed = Stopwatch.StartNew();
        var outcome = Record.ExceptionAsync(() => ProcessOutputCapture.RunAsync(start, TimeSpan.FromSeconds(3),
            diagnostics, beforeTerminate: gate.PauseAsync, observeDeferredRelease: gate.ObserveDeferredRelease));
        try
        {
            await Task.WhenAll(parent.WaitForReadyAsync(), writer.WaitForReadyAsync());
            Task exit = await gate.Entered.WaitAsync(TimeSpan.FromSeconds(3.5));
            var error = Assert.IsType<TimeoutException>(await outcome.WaitAsync(TimeSpan.FromSeconds(2.5)));
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5.5));
            Assert.Null(error.Data["ExitCode"]);
            Assert.Null(diagnostics.ExitCode);
            Assert.False(exit.IsCompleted);
            Assert.False(gate.Disposed.IsCompleted);
            parent.VerifyLeaseHeld(testOutput.WriteLine);
            var handle = gate.VerifyHandleOpen();
            gate.Resume();
            await Task.WhenAll(exit, parent.ConfirmAsync()).WaitAsync(TimeSpan.FromSeconds(2));
            using var lease = File.Open(parentLease, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(0, lease.Length);
            await writer.VerifyAndReleaseInheritedWriterAsync(testOutput.WriteLine);
            await gate.Disposed.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(handle.IsClosed);
        }
        finally
        {
            gate.Resume();
            writer.Release();
        }
    }

    [Fact]
    public async Task EvidenceFailuresCannotSkipLateTerminationOrReplaceTheDeadline()
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        string path = Path.Combine(evidence, "live.lock");
        await using var control = ProcessFixtureControl.WithLeaseReady(path, expectInterruption: true);
        var gate = new ProcessFixtureControl.TerminationGate();
        int failedResults = 0;
        void FailEvidence(string name)
        {
            if (name is "deadline-exceeded" or "cleanup-start" or "kill-tree" ||
                (name == "result:failed" && ++failedResults == 1)) throw new IOException("private-probe");
        }

        var elapsed = Stopwatch.StartNew();
        var outcome = Record.ExceptionAsync(() => CliProcessCapture.Run(Fixture("Live", control), evidence,
            TimeSpan.FromSeconds(3), gate.PauseAsync, FailEvidence, gate.ObserveDeferredRelease));
        try
        {
            await control.WaitForReadyAsync();
            Task exit = await gate.Entered.WaitAsync(TimeSpan.FromSeconds(3.5));
            var error = Assert.IsType<TimeoutException>(await outcome.WaitAsync(TimeSpan.FromSeconds(2.5)));
            Assert.Contains("wait-exit", error.Message);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5.5));
            Assert.False(exit.IsCompleted);
            Assert.False(gate.Disposed.IsCompleted);
            control.VerifyLeaseHeld(testOutput.WriteLine);
            var json = File.ReadAllText(Path.Combine(evidence, "result.json"));
            Assert.DoesNotContain("private-probe", json);
            using var result = JsonDocument.Parse(json);
            Assert.Equal("failed", result.RootElement.GetProperty("status").GetString());
            Assert.True(result.RootElement.GetProperty("timedOut").GetBoolean());
            Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("exitCode").ValueKind);
            Assert.Equal(4, result.RootElement.GetProperty("cleanupErrors").EnumerateArray()
                .Count(e => e.GetString()!.StartsWith("evidence ", StringComparison.Ordinal)));
            Assert.Equal(2, failedResults);
            var handle = gate.VerifyHandleOpen();
            gate.Resume();
            await Task.WhenAll(exit, gate.Disposed, control.ConfirmAsync()).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(handle.IsClosed);
            using var lease = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(0, lease.Length);
            foreach (string log in new[] { "stdout.log", "stderr.log" })
            {
                using var closed = File.Open(Path.Combine(evidence, log), FileMode.Open, FileAccess.Read, FileShare.None);
                Assert.True(closed.Length > 0);
            }
        }
        finally { gate.Resume(); }
    }

    [Theory]
    [InlineData("cleanup-start")]
    [InlineData("result:completed")]
    public async Task EvidenceFailureAloneFailsAnOtherwiseCompleteRun(string stage)
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        var failure = new IOException("evidence write failed");
        var error = await Record.ExceptionAsync(() => CliProcessCapture.Run(Fixture("Output"), evidence,
            TimeSpan.FromSeconds(3), beforeEvidenceWrite: name => { if (name == stage) throw failure; }));
        Assert.Same(failure, error);
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "result.json")));
        Assert.Equal("failed", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("failed-complete", ReadPhases(evidence)[^1]);
    }

    [Fact]
    public async Task OpeningSecondLogFailureReleasesFirstLogBeforeReturning()
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        Directory.CreateDirectory(Path.Combine(evidence, "stderr.log"));
        var error = await Record.ExceptionAsync(() => CliProcessCapture.Run(Fixture("Output"), evidence, TimeSpan.FromSeconds(3)));
        Assert.True(error is UnauthorizedAccessException or IOException);
        using var log = File.Open(Path.Combine(evidence, "stdout.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(0, log.Length);
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "result.json")));
        Assert.Equal("failed", result.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("pid").ValueKind);
    }

    [Fact]
    public async Task Inherited_output_handles_are_bounded_by_the_process_deadline()
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        await using var control = ProcessFixtureControl.ForInheritedWriter(Path.Combine(evidence, "inherited.lock"));
        var elapsed = Stopwatch.StartNew();
        var failure = await Record.ExceptionAsync(() => CliProcessCapture.Run(
            Fixture("InheritedParent", control), evidence, TimeSpan.FromSeconds(3)));
        await control.VerifyAndReleaseInheritedWriterAsync(testOutput.WriteLine);
        Assert.True(failure is TimeoutException,
            "The process deadline must also bound inherited stdout/stderr after the parent exits.");
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5.5), "Failure cleanup must be bounded too.");
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "result.json")));
        Assert.Equal(0, result.RootElement.GetProperty("exitCode").GetInt32());
        AssertTimeoutEvidence(evidence, result.RootElement, "wait-streams");
        Assert.Equal("parent stdout" + Environment.NewLine + "child stdout" + Environment.NewLine,
            File.ReadAllText(Path.Combine(evidence, "stdout.log")));
        Assert.Equal("parent stderr" + Environment.NewLine + "child stderr" + Environment.NewLine,
            File.ReadAllText(Path.Combine(evidence, "stderr.log")));
    }

    [Fact]
    public async Task A_live_process_is_stopped_with_bounded_cleanup_and_partial_dual_stream_evidence()
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        var leasePath = Path.Combine(evidence, "live.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: leasePath);
        var elapsed = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => CliProcessCapture.Run(
            Fixture("Live", control), evidence, TimeSpan.FromSeconds(3)));
        using var lease = File.Open(leasePath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(0, lease.Length);
        await control.ConfirmAsync();
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5.5), "A live process must not extend the cleanup deadline.");
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "result.json")));
        AssertTimeoutEvidence(evidence, result.RootElement, "wait-exit");
        Assert.NotEqual(JsonValueKind.Null, result.RootElement.GetProperty("exitCode").ValueKind);
        Assert.Equal("live stdout" + Environment.NewLine, File.ReadAllText(Path.Combine(evidence, "stdout.log")));
        Assert.Equal("live stderr" + Environment.NewLine, File.ReadAllText(Path.Combine(evidence, "stderr.log")));
        Assert.Contains("kill-tree", ReadPhases(evidence));
        Assert.Contains("cleanup-wait-exit", ReadPhases(evidence));
    }

    [Fact]
    public async Task Normal_exit_preserves_the_exit_code_and_complete_raw_dual_streams()
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        var captured = await CliProcessCapture.Run(Fixture("Output"), evidence, TimeSpan.FromSeconds(3));
        string stdout = "正常 stdout 中文" + Environment.NewLine + new string('O', 262144);
        string stderr = "正常 stderr 中文" + Environment.NewLine + new string('E', 262144);
        Assert.Equal(7, captured.ExitCode);
        Assert.Equal(stdout, captured.Stdout);
        Assert.Equal(stderr, captured.Stderr);
        Assert.Equal(Encoding.UTF8.GetBytes(stdout), File.ReadAllBytes(Path.Combine(evidence, "stdout.log")));
        Assert.Equal(Encoding.UTF8.GetBytes(stderr), File.ReadAllBytes(Path.Combine(evidence, "stderr.log")));
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "result.json")));
        Assert.Equal("completed", result.RootElement.GetProperty("status").GetString());
        Assert.True(result.RootElement.GetProperty("stdoutComplete").GetBoolean());
        Assert.True(result.RootElement.GetProperty("stderrComplete").GetBoolean());
        Assert.False(result.RootElement.GetProperty("timedOut").GetBoolean());
        Assert.Empty(result.RootElement.GetProperty("cleanupErrors").EnumerateArray());
        Assert.Equal("completed", ReadPhases(evidence)[^1]);
    }

    private static void AssertTimeoutEvidence(string evidence, JsonElement result, string phase)
    {
        Assert.Equal("failed", result.GetProperty("status").GetString());
        Assert.True(result.GetProperty("timedOut").GetBoolean());
        Assert.Equal(phase, result.GetProperty("failurePhase").GetString());
        Assert.Equal(2, result.GetProperty("cleanupLimitSeconds").GetInt32());
        Assert.Empty(result.GetProperty("cleanupErrors").EnumerateArray());
        string[] phases = ReadPhases(evidence);
        Assert.True(Array.IndexOf(phases, phase) < Array.IndexOf(phases, "deadline-exceeded"),
            "The blocking phase must be recorded before the deadline failure.");
        Assert.True(Array.IndexOf(phases, "deadline-exceeded") < Array.IndexOf(phases, "cleanup-start"),
            "The original deadline failure must be recorded before cleanup starts.");
        Assert.Equal("failed-complete", phases[^1]);
    }

    private static string[] ReadPhases(string evidence)
    {
        double previous = -1;
        return File.ReadLines(Path.Combine(evidence, "stages.jsonl")).Select(line =>
        {
            using var stage = JsonDocument.Parse(line);
            double elapsed = stage.RootElement.GetProperty("elapsedMs").GetDouble();
            Assert.True(elapsed >= previous, "Stage timestamps must use one monotonic elapsed clock.");
            previous = elapsed;
            return stage.RootElement.GetProperty("phase").GetString()!;
        }).ToArray();
    }

    private static ProcessStartInfo Fixture(string mode, ProcessFixtureControl? control = null)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = CliProcessCapture.RepositoryDirectory(), UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "pal-cli", "Pal.Build.dll"),
            "process-fixture",
            "--mode", mode
        }) start.ArgumentList.Add(argument);
        if (control is not null)
            foreach (var (key, value) in control.EnvironmentOverrides) start.Environment[key] = value;
        return start;
    }
}
