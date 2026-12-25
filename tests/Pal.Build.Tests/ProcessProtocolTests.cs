using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class ProcessProtocolTests
{
    [Fact]
    public async Task RunCaptureAsync_InheritedWriterAcknowledgesReleaseAfterParentExit()
    {
        await using var control = new ProcessFixtureControl();
        var elapsed = Stopwatch.StartNew();
        var result = await ProcessRunner.RunCaptureAsync(PalCliProcessRunner.GetRealDotnetPath(),
            [PalCliProcessRunner.CliDllPath, "process-fixture", "--mode", "InheritedParent"], AppContext.BaseDirectory,
            environmentOverrides: control.EnvironmentOverrides, timeout: TimeSpan.FromSeconds(10), onPhase: phase =>
            {
                if (phase.Phase == ProcessExecutionPhase.ProcessExit) control.Release();
            });

        Assert.True(control.Connected, "Inherited writer exited without opening its release channel.");
        await control.ConfirmAsync();
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5.5), "Writer must close promptly on explicit release.");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"parent stdout{Environment.NewLine}child stdout{Environment.NewLine}", result.StdOut);
        Assert.Equal($"parent stderr{Environment.NewLine}child stderr{Environment.NewLine}", result.StdErr);
    }

    [Fact]
    public async Task RunCliAsync_InheritedWriterCannotTurnAnExpiredDrainIntoSuccess()
    {
        await using var control = new ProcessFixtureControl();
        var elapsed = Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<TimeoutException>(() => PalCliProcessRunner.RunCliAsync(
            ["process-fixture", "--mode", "InheritedParent"], environmentOverrides: control.EnvironmentOverrides,
            timeout: TimeSpan.FromMilliseconds(2500)));
        control.Release();
        await control.ConfirmAsync();

        Assert.Contains("output drain after exit 0", error.Message);
        Assert.Contains("2.5 seconds", error.Message);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5.5), "Drain timeout and explicit writer release must both be bounded.");
    }

    [Fact]
    public async Task RunCliAsync_PreservesBothUnterminatedLinesAndNonzeroExit()
    {
        var result = await PalCliProcessRunner.RunCliAsync(["process-fixture", "--mode", "Output"]);
        Assert.Equal(7, result.ExitCode);
        Assert.Equal($"正常 stdout 中文{Environment.NewLine}{new string('O', 262144)}{Environment.NewLine}", result.StdOut);
        Assert.Equal($"正常 stderr 中文{Environment.NewLine}{new string('E', 262144)}{Environment.NewLine}", result.StdErr);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("released")]
    [InlineData("canceled")]
    [InlineData("confirmation-only")]
    public async Task VerifyAndReleaseInheritedWriterAsync_SendsReleaseAndPreservesFirstFailure(string scenario)
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        string path = Path.Combine(fixture.RootDir, "writer.lock");
        await using var control = ProcessFixtureControl.ForInheritedWriter(path);
        using var client = new NamedPipeClientStream(".", control.EnvironmentOverrides["PAL_PROCESS_FIXTURE_PIPE"]!,
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await client.ConnectAsync(guard.Token);
        byte[] signal = new byte[1];
        await client.ReadExactlyAsync(signal, guard.Token);
        Assert.Equal((byte)'G', signal[0]);
        if (scenario == "released") File.WriteAllBytes(path, [1]);
        using var held = scenario is "canceled" or "confirmation-only" ? File.Create(path) : null;
        var canceled = new OperationCanceledException(new CancellationToken(canceled: true));
        void RecordLease(string message)
        {
            if (scenario == "canceled") throw canceled;
        }

        var outcome = Record.ExceptionAsync(() => control.VerifyAndReleaseInheritedWriterAsync(RecordLease));
        await client.ReadExactlyAsync(signal, guard.Token);
        Assert.Equal((byte)'R', signal[0]);
        if (scenario == "missing") client.Dispose();
        else await client.WriteAsync("!"u8.ToArray(), guard.Token);
        var error = await outcome.WaitAsync(guard.Token);
        switch (scenario)
        {
            case "missing": Assert.IsType<FileNotFoundException>(error); break;
            case "released": Assert.IsType<InvalidOperationException>(error); break;
            case "canceled":
                Assert.Same(canceled, error);
                Assert.Contains(nameof(RecordLease), canceled.StackTrace);
                Assert.True(canceled.CancellationToken.IsCancellationRequested);
                break;
            default:
                Assert.Contains("acknowledge release", Assert.IsType<IOException>(error).Message);
                return;
        }
        Assert.True(error!.Data["WriterConfirmation"] is nameof(IOException) or nameof(EndOfStreamException));
    }

    [Fact]
    public async Task CrossProcessLockHolder_DelayedTerminationKeepsOriginalExitAndDoesNotDeleteAfterDeadline()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        string path = Path.Combine(fixture.RootDir, "delayed.lock");
        await using var control = ProcessFixtureControl.WithLeaseReady(path, expectInterruption: true);
        var start = new ProcessStartInfo(PalCliProcessRunner.GetRealDotnetPath())
        {
            WorkingDirectory = fixture.RootDir,
            ArgumentList = { PalCliProcessRunner.CliDllPath, "process-fixture", "--mode", "Silent" },
        };
        foreach (var (key, value) in control.EnvironmentOverrides) start.Environment[key] = value;
        var holder = new CrossProcessLockHolder(path);
        var gate = new ProcessFixtureControl.TerminationGate();
        var outcome = Record.ExceptionAsync(() => holder.RunChildAsync(start, TimeSpan.FromMilliseconds(2500),
            () => throw new InvalidOperationException("Unexpected READY."), gate.PauseAsync, gate.ObserveDeferredRelease));
        try
        {
            await control.WaitForReadyAsync();
            string metadata = JsonSerializer.Serialize(new { token = holder.Token, pid = holder.Pid });
            File.WriteAllText(path + ".owner.json", metadata);
            Task exit = await gate.Entered.WaitAsync(TimeSpan.FromSeconds(3));
            var error = Assert.IsType<TimeoutException>(await outcome.WaitAsync(TimeSpan.FromSeconds(2.5)));
            Assert.Contains("READY", error.Message);
            Assert.Contains("incomplete", Assert.IsType<string>(error.Data["LockHolderCleanup"]));
            Assert.False(gate.Disposed.IsCompleted);
            Assert.False(exit.IsCompleted);
            control.VerifyLeaseHeld(_ => { });
            var handle = gate.VerifyHandleOpen();
            gate.Resume();
            await Task.WhenAll(exit, gate.Disposed, control.ConfirmAsync()).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(handle.IsClosed);
            using var lease = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Equal(1, lease.Length);
            Assert.Equal(0, lease.ReadByte());
            Assert.Equal(metadata, File.ReadAllText(path + ".owner.json"));
        }
        finally { gate.Resume(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CrossProcessLockHolder_ActionFailureRequiresBothTokenAndPidForRemoval(bool samePid)
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        string path = Path.Combine(fixture.RootDir, "replacement.lock");
        var holder = new CrossProcessLockHolder(path);
        var failure = new IOException("action failed");
        string? replacement = null;
        var error = await Record.ExceptionAsync(() => holder.RunAsync(() =>
        {
            replacement = JsonSerializer.Serialize(new
            {
                token = samePid ? "replacement" : holder.Token, pid = samePid ? holder.Pid : 0
            });
            File.WriteAllText(path + ".owner.json", replacement);
            throw failure;
        }));
        Assert.Same(failure, error);
        using var lease = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(replacement, File.ReadAllText(path + ".owner.json"));
    }

    [Fact]
    public async Task CrossProcessLockHolder_ReleasePreservesReplacedSidecar()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var path = Path.Combine(fixture.RootDir, "holder.lock");
        var sidecar = path + ".owner.json";
        const string replacement = """{"owner":"replacement"}""";
        await new CrossProcessLockHolder(path).RunAsync(() =>
        {
            Assert.True(File.Exists(sidecar));
            File.WriteAllText(sidecar, replacement);
        });

        using var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(File.Exists(sidecar), "The previous holder deleted another owner's metadata.");
        Assert.Equal(replacement, File.ReadAllText(sidecar));
    }

    [Fact]
    public async Task CrossProcessLockHolder_FailedHandshakeDoesNotExposeScriptOrLockPath()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var path = Path.Combine(fixture.RootDir, "busy.lock");
        using var busy = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new CrossProcessLockHolder(path).RunAsync(() => Assert.Fail("Contended lock reported READY.")));
        var diagnostic = error.ToString();
        Assert.False(diagnostic.Contains(fixture.RootDir, StringComparison.OrdinalIgnoreCase) ||
            diagnostic.Contains("EncodedCommand", StringComparison.OrdinalIgnoreCase) ||
            diagnostic.Contains("StdErr=", StringComparison.Ordinal), "Handshake diagnostics exposed private child context.");
        Assert.False(File.Exists(path + ".owner.json"));
    }

    [Theory]
    [InlineData("Live", false)]
    [InlineData("Silent", true)]
    public async Task CrossProcessLockHolder_RejectsInvalidOrMissingReadyAndReleasesLease(string mode, bool timeout)
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var path = Path.Combine(fixture.RootDir, "lease.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: path);
        var start = new ProcessStartInfo(PalCliProcessRunner.GetRealDotnetPath())
        {
            WorkingDirectory = fixture.RootDir,
            ArgumentList = { PalCliProcessRunner.CliDllPath, "process-fixture", "--mode", mode },
        };
        foreach (var (key, value) in control.EnvironmentOverrides) start.Environment[key] = value;
        var holder = new CrossProcessLockHolder(path, writeSidecar: false);
        var error = await Record.ExceptionAsync(() => holder.RunChildAsync(start, TimeSpan.FromMilliseconds(2500),
            () => throw new Xunit.Sdk.XunitException("Invalid child reported READY.")));
        if (timeout) Assert.IsType<TimeoutException>(error);
        else Assert.IsType<InvalidOperationException>(error);
        Assert.Contains("READY", error!.Message);
        using var lease = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(timeout ? 1 : 0, lease.Length);
        if (timeout) Assert.Equal(0, lease.ReadByte());
        await control.ConfirmAsync();
    }

    [Fact]
    public async Task CrossProcessLockHolder_ActionFailurePreservesOriginalExceptionAndReleasesOwnership()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var path = Path.Combine(fixture.RootDir, "failed-action.lock");
        var failure = new IOException("test body failed");
        var error = await Record.ExceptionAsync(() => new CrossProcessLockHolder(path).RunAsync(() => throw failure));
        Assert.Same(failure, error);
        using var lease = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.False(File.Exists(path + ".owner.json"));
    }

    [Fact]
    public async Task RunCaptureAsync_BlockedInputCannotOutliveDeadlineOrExposePayload()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var leasePath = Path.Combine(fixture.RootDir, "input.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: leasePath);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => ProcessRunner.RunCaptureAsync(
            PalCliProcessRunner.GetRealDotnetPath(), [PalCliProcessRunner.CliDllPath, "process-fixture", "--mode", "Live"],
            fixture.RootDir, environmentOverrides: control.EnvironmentOverrides,
            timeout: TimeSpan.FromMilliseconds(2500), standardInput: "private-probe" + new string('X', 1048576)));
        Assert.Contains("process exit confirmed", error.Message);
        Assert.DoesNotContain("private-probe", error.ToString());
        using var lease = File.Open(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(0, lease.Length);
        await control.ConfirmAsync();
    }

    [Fact]
    public async Task RunCaptureAsync_BlockedInputCancellationConfirmsExitAndKeepsCallerToken()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var leasePath = Path.Combine(fixture.RootDir, "cancel-input.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: leasePath);
        using var cancel = new CancellationTokenSource();
        // GO only admits the child. Wait for the child to acquire its lease before canceling.
        using var watcher = new FileSystemWatcher(fixture.RootDir, Path.GetFileName(leasePath));
        watcher.Created += (_, _) => cancel.Cancel();
        watcher.EnableRaisingEvents = true;
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunCaptureAsync(
            PalCliProcessRunner.GetRealDotnetPath(), [PalCliProcessRunner.CliDllPath, "process-fixture", "--mode", "Live"],
            fixture.RootDir, cancel.Token, control.EnvironmentOverrides,
            timeout: TimeSpan.FromMilliseconds(2500), standardInput: "private-probe" + new string('X', 1048576)));

        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Contains("process exit confirmed", error.Message);
        Assert.DoesNotContain("private-probe", error.ToString());
        using var lease = File.Open(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(0, lease.Length);
        await control.ConfirmAsync();
    }

    [Fact]
    public async Task RunCliAsync_C1DemoPolicy_DrainsWhileWritingUntilInputEof()
    {
        const int count = 8192;
        var input = string.Concat(Enumerable.Repeat("{\"stepIndex\":1}\n", count));
        var result = await PalCliProcessRunner.RunCliAsync(["c1-demo-policy"], standardInput: input, timeout: TimeSpan.FromSeconds(15));
        Assert.Equal(0, result.ExitCode);
        var replies = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(count, replies.Length);
        Assert.All(replies, line => Assert.Contains("\"kind\":\"capture\"", line));
    }
}
