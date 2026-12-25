using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Pal.Build.Core;
using Pal.Build.Packaging;
using Pal.Build.Tests.Fixtures;
using Pal.Core.Logging;
using Pal.Tests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace Pal.Build.Tests;

public sealed class ProcessRunnerDiagnosticsTests(ITestOutputHelper testOutput)
{
    private static string Dotnet => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";

    private static string[] Fixture(string mode) => [PalCliProcessRunner.CliDllPath, "process-fixture", "--mode", mode];

    [Fact]
    public async Task RunCaptureAsync_AlreadyCanceled_DoesNotStartProcess()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable("start-probe", "@echo off\r\necho started>started.txt\r\n", "#!/bin/sh\necho started > started.txt\n");
        var phases = new List<ProcessPhaseEvent>();
        var token = new CancellationToken(canceled: true);

        var error = await Record.ExceptionAsync(() => ProcessRunner.RunCaptureAsync(
            ResolveFakeExecutablePath(fixture, "start-probe"), [], fixture.RootDir, token, onPhase: phases.Add));

        Assert.Empty(phases);
        Assert.False(File.Exists(Path.Combine(fixture.RootDir, "started.txt")));
        Assert.Equal(token, Assert.IsAssignableFrom<OperationCanceledException>(error).CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunCaptureAsync_StartObserverWin32Exception_PreservesOriginalWithoutStarting(bool fromLogger)
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable("start-probe", "@echo off\r\necho started>started.txt\r\n", "#!/bin/sh\necho started > started.txt\n");
        var failure = new Win32Exception(5, "observer failed");
        var phases = new List<ProcessExecutionPhase>();
        var error = await Record.ExceptionAsync(() => ProcessRunner.RunCaptureAsync(
            ResolveFakeExecutablePath(fixture, "start-probe"), [], fixture.RootDir,
            logger: fromLogger ? new CallbackLogger(() => throw failure) : null, onPhase: phase =>
            {
                phases.Add(phase.Phase);
                if (!fromLogger) throw failure;
            }));

        Assert.Same(failure, error);
        Assert.Equal([ProcessExecutionPhase.ProcessStart], phases.ToArray());
        Assert.Equal("not started", failure.Data["ProcessCleanup"]);
        Assert.False(File.Exists(Path.Combine(fixture.RootDir, "started.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunCaptureAsync_StartObserverCancelsAndThrowsSameToken_PreservesOriginalWithoutStarting(bool fromLogger)
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable("start-probe", "@echo off\r\necho started>started.txt\r\n", "#!/bin/sh\necho started > started.txt\n");
        using var stop = new CancellationTokenSource();
        var failure = new OperationCanceledException("observer canceled", stop.Token);
        void CancelAndThrow()
        {
            stop.Cancel();
            throw failure;
        }

        var phases = new List<ProcessExecutionPhase>();
        var error = await Record.ExceptionAsync(() => ProcessRunner.RunCaptureAsync(
            ResolveFakeExecutablePath(fixture, "start-probe"), [], fixture.RootDir, stop.Token,
            logger: fromLogger ? new CallbackLogger(CancelAndThrow) : null, onPhase: phase =>
            {
                phases.Add(phase.Phase);
                if (!fromLogger) CancelAndThrow();
            }));

        Assert.Same(failure, error);
        Assert.Equal(stop.Token, failure.CancellationToken);
        Assert.True(failure.StackTrace?.Contains(nameof(CancelAndThrow), StringComparison.Ordinal) == true);
        Assert.Equal([ProcessExecutionPhase.ProcessStart], phases.ToArray());
        Assert.Equal("not started", failure.Data["ProcessCleanup"]);
        Assert.False(File.Exists(Path.Combine(fixture.RootDir, "started.txt")));
    }

    [Fact]
    public async Task RunCaptureAsync_StartObserverCancelsAndReturns_ReportsRunnerCancellationWithoutStarting()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable("start-probe", "@echo off\r\necho started>started.txt\r\n", "#!/bin/sh\necho started > started.txt\n");
        using var stop = new CancellationTokenSource();
        var phases = new List<ProcessExecutionPhase>();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunCaptureAsync(
            ResolveFakeExecutablePath(fixture, "start-probe"), [], fixture.RootDir, stop.Token, onPhase: phase =>
            {
                phases.Add(phase.Phase);
                stop.Cancel();
            }));

        Assert.Equal(stop.Token, error.CancellationToken);
        Assert.Contains("canceled (not started)", error.Message);
        Assert.Equal([ProcessExecutionPhase.ProcessStart], phases.ToArray());
        Assert.False(File.Exists(Path.Combine(fixture.RootDir, "started.txt")));
    }

    private sealed class CallbackLogger(Action log) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => log();
    }

    [Fact]
    public async Task RunCaptureAsync_NativeStartFailure_RedactsWorkingDirectory()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var missing = Path.Combine(fixture.RootDir, "missing-probe.exe");
        var error = await Assert.ThrowsAsync<Win32Exception>(() => ProcessRunner.RunCaptureAsync(missing, [], fixture.RootDir));
        Assert.Equal($"Failed to start process 'missing-probe.exe' (OS error {error.NativeErrorCode}).", error.Message);
        Assert.DoesNotContain(fixture.RootDir, error.ToString());
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("cancel-with-tree-timeout")]
    [InlineData("junction-style-timeout")]
    [InlineData("raw-tree-timeout")]
    [InlineData("cli-timeout")]
    public async Task LiveParent_OnlyAuthorizedExecutionTimeoutInterruptsInheritedWriter(string scenario)
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var parentLease = Path.Combine(fixture.RootDir, "parent.lock");
        var writerLease = Path.Combine(fixture.RootDir, "writer.lock");
        var ownsWriter = scenario is "cli-timeout" or "raw-tree-timeout";
        await using var parent = ProcessFixtureControl.WithLeaseReady(parentLease, expectInterruption: true);
        await using var writer = ProcessFixtureControl.WithLeaseReady(writerLease, expectInterruption: ownsWriter);
        var environment = new Dictionary<string, string?>(parent.EnvironmentOverrides)
        {
            ["PAL_PROCESS_FIXTURE_WRITER_PIPE"] = writer.EnvironmentOverrides["PAL_PROCESS_FIXTURE_PIPE"],
            ["PAL_PROCESS_FIXTURE_WRITER_LEASE"] = writerLease,
        };
        using var cancel = new CancellationTokenSource();
        var args = Fixture("LiveParent");
        Task run = scenario switch
        {
            "cancel" => ProcessRunner.RunCaptureAsync(Dotnet, args, fixture.RootDir, cancel.Token, environment),
            "cancel-with-tree-timeout" => ProcessRunner.RunCaptureWithTimeoutAsync(
                Dotnet, args, fixture.RootDir, 10, environment, cancel.Token, killTreeOnTimeout: true),
            "junction-style-timeout" => ProcessRunner.RunCaptureAsync(Dotnet, args, fixture.RootDir,
                environmentOverrides: environment, timeout: TimeSpan.FromSeconds(4), createNoWindow: true),
            "raw-tree-timeout" => ProcessRunner.RunCaptureWithTimeoutAsync(
                Dotnet, args, fixture.RootDir, 4, environment, CancellationToken.None, killTreeOnTimeout: true),
            "cli-timeout" => PalCliProcessRunner.RunProcessAsync(Dotnet, args, fixture.RootDir,
                environment, timeout: TimeSpan.FromSeconds(4)),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        await Task.WhenAll(parent.WaitForReadyAsync(), writer.WaitForReadyAsync());
        parent.VerifyLeaseHeld(testOutput.WriteLine);
        writer.VerifyLeaseHeld(testOutput.WriteLine);
        Assert.False(run.IsCompleted);
        var canceled = scenario is "cancel" or "cancel-with-tree-timeout";
        if (canceled) cancel.Cancel();
        var error = await Record.ExceptionAsync(() => run);
        if (canceled)
            Assert.Equal(cancel.Token, Assert.IsAssignableFrom<OperationCanceledException>(error).CancellationToken);
        else
            Assert.Contains("during process execution", Assert.IsType<TimeoutException>(error).Message);
        Assert.Contains("process exit confirmed", error!.Message);
        AssertInterrupted(parentLease);
        await parent.ConfirmAsync();
        if (ownsWriter)
        {
            await writer.ConfirmAsync();
            AssertInterrupted(writerLease);
        }
        else
        {
            await writer.VerifyAndReleaseInheritedWriterAsync(testOutput.WriteLine);
        }
    }

    [Fact]
    public async Task RunCaptureWithTimeoutAsync_InheritedPipes_TimeoutPreservesSanitizedPartialOutput()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        await using var control = ProcessFixtureControl.ForInheritedWriter(Path.Combine(fixture.RootDir, "inherited.lock"));
        var elapsed = Stopwatch.StartNew();
        var error = await Record.ExceptionAsync(() => ProcessRunner.RunCaptureWithTimeoutAsync(
            Dotnet, Fixture("InheritedParent"), AppContext.BaseDirectory, 3, control.EnvironmentOverrides, CancellationToken.None,
            text => text.Replace("child", "<redacted>", StringComparison.Ordinal)));

        await control.VerifyAndReleaseInheritedWriterAsync(testOutput.WriteLine);
        var timeout = Assert.IsType<TimeoutException>(error);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5.5), "Cleanup and explicit writer release must be bounded.");
        Assert.Contains("output drain after exit 0", timeout.Message);
        Assert.Contains("parent stdout", timeout.Message);
        Assert.Contains("parent stderr", timeout.Message);
        Assert.Contains("<redacted> stdout", timeout.Message);
        Assert.Contains("<redacted> stderr", timeout.Message);
        Assert.DoesNotContain("child", timeout.ToString());
        Assert.DoesNotContain("tree killed", timeout.Message);
    }

    [Fact]
    public async Task RunCaptureWithTimeoutAsync_LiveProcess_StopsBeforeReturningAndPreservesBothStreams()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var lease = Path.Combine(fixture.RootDir, "live.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: lease);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => ProcessRunner.RunCaptureWithTimeoutAsync(
            Dotnet, Fixture("Live"), fixture.RootDir, 3, control.EnvironmentOverrides, CancellationToken.None));

        Assert.Contains("process exit confirmed", error.Message);
        Assert.Contains("live stdout", error.Message);
        Assert.Contains("live stderr", error.Message);
        AssertInterrupted(lease);
        await control.ConfirmAsync();
    }

    [Fact]
    public async Task RunCaptureWithTimeoutAsync_SanitizerFailure_DoesNotExposeOutputOrReplaceTimeout()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var lease = Path.Combine(fixture.RootDir, "sanitize.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: lease);
        var signing = new AndroidReleaseSigningConfig("unused.jks", "unused", "live");
        var redactor = new LogPathRedactor(worktreeRoot: fixture.RootDir);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => ProcessRunner.RunCaptureWithTimeoutAsync(
            Dotnet, Fixture("Live"), fixture.RootDir, 3, control.EnvironmentOverrides, CancellationToken.None,
            text => text.Contains("stderr", StringComparison.Ordinal)
                ? throw new InvalidOperationException(text)
                : AndroidPackager.SanitizeDiagnostics(text, redactor, signing)));

        Assert.Contains("<redacted> stdout", error.Message);
        Assert.Contains("<diagnostics unavailable>", error.Message);
        Assert.DoesNotContain("live stdout", error.ToString());
        Assert.DoesNotContain("live stderr", error.ToString());
        AssertInterrupted(lease);
        await control.ConfirmAsync();
    }

    [Fact]
    public async Task LiveFixture_ControllerDisconnectExitsWithoutAcknowledgingRelease()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var writer = new LineWriter(line =>
        {
            if (line == "live stdout") ready.TrySetResult();
        });
        Task<CapturedProcessResult> capture;
        await using (var control = new ProcessFixtureControl())
        {
            capture = ProcessRunner.RunStreamingAndCaptureAsync(Dotnet, Fixture("Live"), AppContext.BaseDirectory,
                stop.Token, control.EnvironmentOverrides, stdout: writer, stderr: TextWriter.Null);
            await Task.WhenAny(ready.Task, capture);
        } // As on an assertion failure, the controller disappears without sending RELEASE.
        var result = await capture;
        Assert.True(ready.Task.IsCompletedSuccessfully);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("live stderr", result.StdErr);
    }

    [Fact]
    public async Task RunStreamingAndCaptureAsync_CanceledByOutput_StopsLiveProcessAndKeepsCallerToken()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var lease = Path.Combine(fixture.RootDir, "cancel.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: lease);
        using var cancel = new CancellationTokenSource();
        using var writer = new LineWriter(line =>
        {
            Assert.Equal("live stdout", line);
            cancel.Cancel();
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunStreamingAndCaptureAsync(
            Dotnet, Fixture("Live"), fixture.RootDir, cancel.Token, control.EnvironmentOverrides, stdout: writer));

        Assert.Equal(cancel.Token, error.CancellationToken);
        AssertInterrupted(lease);
        await control.ConfirmAsync();
    }

    [Fact]
    public async Task RunRedirectingOutputToStdErrAsync_WriterFault_InterruptsProcessAndRethrowsOriginalError()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var lease = Path.Combine(fixture.RootDir, "fault.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: lease);
        var failure = new IOException("sink failed");
        using var writer = new LineWriter(_ => throw failure);

        var error = await Assert.ThrowsAsync<IOException>(() => ProcessRunner.RunRedirectingOutputToStdErrAsync(
            Dotnet, Fixture("Live"), fixture.RootDir, environmentOverrides: control.EnvironmentOverrides, stderr: writer));

        Assert.Same(failure, error);
        AssertInterrupted(lease);
        await control.ConfirmAsync();
    }

    [Fact]
    public async Task RunCaptureAsync_CanceledOnParentExit_DoesNotReportInheritedPipesDrained()
    {
        await using var control = new ProcessFixtureControl();
        using var cancel = new CancellationTokenSource();
        var phases = new List<ProcessExecutionPhase>();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunCaptureAsync(
            Dotnet, Fixture("InheritedParent"), AppContext.BaseDirectory, cancel.Token, control.EnvironmentOverrides, onPhase: phase =>
            {
                phases.Add(phase.Phase);
                if (phase.Phase == ProcessExecutionPhase.ProcessExit)
                {
                    Assert.Equal(0, phase.ExitCode);
                    cancel.Cancel();
                }
            }));
        control.Release();
        await control.ConfirmAsync();
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Equal([ProcessExecutionPhase.ProcessStart, ProcessExecutionPhase.ProcessExit], phases.ToArray());
    }

    [Fact]
    public async Task Capture_LargeUnterminatedDualStreams_PreservesRawAndLineContractsAndNonzeroExit()
    {
        var args = Fixture("Output");
        var stdout = "正常 stdout 中文" + Environment.NewLine + new string('O', 262144);
        var stderr = "正常 stderr 中文" + Environment.NewLine + new string('E', 262144);
        var raw = await ProcessRunner.RunCaptureWithTimeoutAsync(
            Dotnet, args, AppContext.BaseDirectory, 10, null, CancellationToken.None);
        Assert.Equal(7, raw.ExitCode);
        Assert.Equal(stdout, raw.StdOut);
        Assert.Equal(stderr, raw.StdErr);

        var lines = await ProcessRunner.RunCaptureAsync(
            Dotnet, args, AppContext.BaseDirectory, timeout: TimeSpan.FromSeconds(10));
        Assert.Equal(7, lines.ExitCode);
        Assert.Equal(stdout + Environment.NewLine, lines.StdOut);
        Assert.Equal(stderr + Environment.NewLine, lines.StdErr);

        using var output = new StringWriter();
        using var errors = new StringWriter();
        var streamed = await ProcessRunner.RunStreamingAndCaptureAsync(
            Dotnet, args, AppContext.BaseDirectory, stdout: output, stderr: errors);
        Assert.Equal(7, streamed.ExitCode);
        Assert.Equal(stdout + Environment.NewLine, output.ToString());
        Assert.Equal(stderr + Environment.NewLine, errors.ToString());
        Assert.Equal(errors.ToString(), streamed.StdErr);
        Assert.Equal(output.ToString().Length + errors.ToString().Length, streamed.StdOut.Length);
        Assert.Contains("正常 stdout 中文", streamed.StdOut);
        Assert.Contains("正常 stderr 中文", streamed.StdOut);
    }

    [Fact]
    public async Task RunCaptureWithTimeoutAsync_ScriptReceivesArgumentsWorkingDirectoryAndEnvironment()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable("probe file",
            "@echo off\r\nif defined TEMP exit /b 4\r\nif not exist probe.txt exit /b 5\r\necho %1\r\necho %TEST_VALUE%\r\nexit /b 0\r\n",
            "#!/bin/sh\nif [ -n \"${HOME:-}\" ]; then exit 4; fi\n[ -f probe.txt ] || exit 5\nprintf '\"%s\"\\n%s\\n' \"$1\" \"$TEST_VALUE\"\n");
        File.WriteAllText(Path.Combine(fixture.RepoDir, "probe.txt"), "");
        var env = new Dictionary<string, string?>
        {
            [OperatingSystem.IsWindows() ? "TEMP" : "HOME"] = null,
            ["TEST_VALUE"] = "custom value",
        };
        const string argument = "two words & (test)";
        var result = await ProcessRunner.RunCaptureWithTimeoutAsync(
            ResolveFakeExecutablePath(fixture, "probe file"), [argument], fixture.RepoDir, 10, env, CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"\"{argument}\"{Environment.NewLine}custom value{Environment.NewLine}", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    private static void AssertInterrupted(string path)
    {
        using var lease = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(0, lease.Length);
    }

    private sealed class LineWriter(Action<string?> write) : StringWriter
    {
        public override void WriteLine(string? value) => write(value);
    }

    [Fact]
    public void Win64ExportSnapshot_OnlyLooksUpExpectedNamesAndReportsMissingProcesses()
    {
        var queried = new List<string>();
        var snapshot = Win64Packager.DescribeExportProcesses(
            Path.Combine("private", "Godot_v4.7.2-stable_mono_win64_console.exe"),
            name =>
            {
                queried.Add(name);
                return name switch
                {
                    "Godot_v4.7.2-stable_mono_win64_console" => [42],
                    "adb" => [91],
                    "dotnet" => [82, 74],
                    _ => [],
                };
            });

        Assert.Equal(["Godot_v4.7.2-stable_mono_win64_console", "Godot_v4.7.2-stable_mono_win64",
            "adb", "dotnet", "MSBuild", "VBCSCompiler"], queried);
        Assert.Equal("Godot_v4.7.2-stable_mono_win64_console=[42], Godot_v4.7.2-stable_mono_win64=[], adb=[91], dotnet=[74,82], MSBuild=[], VBCSCompiler=[]", snapshot);
    }

    [Fact]
    public async Task PackagingCapture_ReportsBeforeTimeoutAndBeforeCleanup_EvenIfSnapshotFails()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable("slow-export",
            "@echo off\r\necho export-started\r\npowershell -NoProfile -Command \"Start-Sleep -Seconds 30\"\r\n",
            "#!/usr/bin/env sh\necho export-started\nsleep 30\n");
        var reports = new List<(int Pid, TimeSpan Elapsed)>();
        var error = await Assert.ThrowsAsync<TimeoutException>(() => ProcessRunner.RunCaptureWithTimeoutAsync(
            ResolveFakeExecutablePath(fixture, "slow-export"), [], fixture.RootDir, 2, null, CancellationToken.None,
            killTreeOnTimeout: true,
            onSlowProcess: (pid, elapsed) =>
            {
                reports.Add((pid, elapsed));
                throw new InvalidOperationException("process disappeared");
            }));

        Assert.Equal(2, reports.Count);
        Assert.True(reports[0].Pid > 0);
        Assert.Equal(reports[0].Pid, reports[1].Pid);
        Assert.True(reports[0].Elapsed < reports[1].Elapsed);
        Assert.Contains("timed out after 2 seconds", error.Message, StringComparison.Ordinal);
        Assert.Contains("export-started", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PackagingCapture_FastExitDoesNotInspectProcesses()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable("fast-export", "@echo off\r\nexit /b 0\r\n", "#!/usr/bin/env sh\nexit 0\n");
        var reports = 0;
        var result = await ProcessRunner.RunCaptureWithTimeoutAsync(
            ResolveFakeExecutablePath(fixture, "fast-export"), [], fixture.RootDir, 30, null, CancellationToken.None,
            killTreeOnTimeout: true,
            onSlowProcess: (_, _) => reports++);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(0, reports);
    }

    [Fact]
    public async Task RunCaptureAsync_ReportsProcessStartExitAndOutputDrain_AndLogsOnlyToStderrWithoutHostPaths()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable(
            "phase-probe",
            "@echo off\r\necho probe-stdout\r\nexit /b 0\r\n",
            "#!/usr/bin/env sh\necho probe-stdout\nexit 0\n");

        var stderr = new StringWriter();
        var redactor = new LogPathRedactor(
            worktreeRoot: fixture.RootDir,
            caseInsensitive: OperatingSystem.IsWindows());
        using var logHost = CliLoggingHost.Create(
            stderr: stderr,
            configPath: Path.Combine(fixture.RootDir, "missing-logger.json"),
            pathRedactor: redactor,
            useStderrWriterSink: true);
        var logger = logHost.LoggerFactory.CreateLogger<ProcessRunnerDiagnosticsTests>();

        var phases = new List<ProcessPhaseEvent>();
        var executablePath = ResolveFakeExecutablePath(fixture, "phase-probe");

        var result = await ProcessRunner.RunCaptureAsync(
            executablePath,
            Array.Empty<string>(),
            fixture.RootDir,
            logger: logger,
            onPhase: phases.Add);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("probe-stdout", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("phase=process-", result.StdOut, StringComparison.Ordinal);

        Assert.Equal(
            [ProcessExecutionPhase.ProcessStart, ProcessExecutionPhase.ProcessExit, ProcessExecutionPhase.OutputDrain],
            phases.Select(p => p.Phase).ToArray());

        Assert.All(phases, p =>
        {
            Assert.True(p.ElapsedMs >= 0);
            Assert.True(p.OutputRedirected);
            Assert.DoesNotContain(fixture.RootDir, p.ExecutableName, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(0, phases[1].ExitCode);
        Assert.Equal(0, phases[2].ExitCode);

        var logText = stderr.ToString();
        Assert.Contains("phase=process-start", logText, StringComparison.Ordinal);
        Assert.Contains("phase=process-exit", logText, StringComparison.Ordinal);
        Assert.Contains("phase=output-drain", logText, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.RootDir, logText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunStreamingAsync_ReportsProcessStartAndExit_WithoutSpuriousOutputDrain()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable(
            "stream-probe",
            "@echo off\r\nexit /b 3\r\n",
            "#!/usr/bin/env sh\nexit 3\n");

        var phases = new List<ProcessPhaseEvent>();
        var executablePath = ResolveFakeExecutablePath(fixture, "stream-probe");

        var exitCode = await ProcessRunner.RunStreamingAsync(
            executablePath,
            Array.Empty<string>(),
            fixture.RootDir,
            onPhase: phases.Add);

        Assert.Equal(3, exitCode);
        Assert.Equal(
            [ProcessExecutionPhase.ProcessStart, ProcessExecutionPhase.ProcessExit],
            phases.Select(p => p.Phase).ToArray());
        Assert.False(phases[0].OutputRedirected);
        Assert.False(phases[1].OutputRedirected);
        Assert.Equal(3, phases[1].ExitCode);
    }

    [Fact]
    public async Task RunRedirectingAndStreamingCapture_BothReportOutputDrainPhase()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable(
            "drain-probe",
            "@echo off\r\necho hello\r\nexit /b 0\r\n",
            "#!/usr/bin/env sh\necho hello\nexit 0\n");

        var executablePath = ResolveFakeExecutablePath(fixture, "drain-probe");

        var redirectPhases = new List<ProcessPhaseEvent>();
        var redirectExit = await ProcessRunner.RunRedirectingOutputToStdErrAsync(
            executablePath,
            Array.Empty<string>(),
            fixture.RootDir,
            stderr: TextWriter.Null,
            onPhase: redirectPhases.Add);

        Assert.Equal(0, redirectExit);
        Assert.Equal(
            [ProcessExecutionPhase.ProcessStart, ProcessExecutionPhase.ProcessExit, ProcessExecutionPhase.OutputDrain],
            redirectPhases.Select(p => p.Phase).ToArray());

        var streamCapturePhases = new List<ProcessPhaseEvent>();
        var captureRes = await ProcessRunner.RunStreamingAndCaptureAsync(
            executablePath,
            Array.Empty<string>(),
            fixture.RootDir,
            stdout: TextWriter.Null,
            stderr: TextWriter.Null,
            onPhase: streamCapturePhases.Add);

        Assert.Equal(0, captureRes.ExitCode);
        Assert.Equal(
            [ProcessExecutionPhase.ProcessStart, ProcessExecutionPhase.ProcessExit, ProcessExecutionPhase.OutputDrain],
            streamCapturePhases.Select(p => p.Phase).ToArray());
    }

    [Fact]
    public async Task PalCliProcessRunner_RecordsProcessExitAndOutputDrainTimings()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable(
            "runner-timing-probe",
            "@echo off\r\necho timed-out-check\r\nexit /b 0\r\n",
            "#!/usr/bin/env sh\necho timed-out-check\nexit 0\n");

        var executablePath = ResolveFakeExecutablePath(fixture, "runner-timing-probe");

        var res = await PalCliProcessRunner.RunProcessAsync(
            executablePath,
            Array.Empty<string>(),
            fixture.RootDir);

        Assert.Equal(0, res.ExitCode);
        Assert.True(res.Timings.ProcessExitDuration >= TimeSpan.Zero);
        Assert.True(res.Timings.OutputDrainDuration >= TimeSpan.Zero);
        Assert.True(res.Timings.TotalDuration >= res.Timings.ProcessExitDuration);
        Assert.Equal(res.Timings.TotalDuration, res.Timings.ProcessExitDuration + res.Timings.OutputDrainDuration);
        Assert.True(res.Timings.ProcessExitDuration > TimeSpan.Zero);
    }

    private static string ResolveFakeExecutablePath(FakeRepoFixture fixture, string name) =>
        OperatingSystem.IsWindows()
            ? Path.Combine(fixture.BinDir, $"{name}.cmd")
            : Path.Combine(fixture.BinDir, name);
}
