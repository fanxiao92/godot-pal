using Microsoft.Extensions.Logging;
using Pal.Build.Core;
using Pal.Build.Packaging;
using Pal.Build.Tests.Fixtures;
using Pal.Core.Logging;
using Xunit;

namespace Pal.Build.Tests;

public sealed class ProcessRunnerDiagnosticsTests
{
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
        var error = await Assert.ThrowsAsync<TimeoutException>(() => PackagingHelper.RunCaptureWithTimeoutAsync(
            ResolveFakeExecutablePath(fixture, "slow-export"), [], fixture.RootDir, 2, null, CancellationToken.None,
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
        var result = await PackagingHelper.RunCaptureWithTimeoutAsync(
            ResolveFakeExecutablePath(fixture, "fast-export"), [], fixture.RootDir, 30, null, CancellationToken.None,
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
    public void PalCliProcessRunner_RecordsProcessExitAndOutputDrainTimings()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        fixture.WriteFakeExecutable(
            "runner-timing-probe",
            "@echo off\r\necho timed-out-check\r\nexit /b 0\r\n",
            "#!/usr/bin/env sh\necho timed-out-check\nexit 0\n");

        var executablePath = ResolveFakeExecutablePath(fixture, "runner-timing-probe");

        var res = PalCliProcessRunner.RunProcess(
            executablePath,
            Array.Empty<string>(),
            fixture.RootDir);

        Assert.Equal(0, res.ExitCode);
        Assert.True(res.Timings.ProcessExitDuration >= TimeSpan.Zero);
        Assert.True(res.Timings.OutputDrainDuration >= TimeSpan.Zero);
        Assert.True(res.Timings.TotalDuration >= res.Timings.ProcessExitDuration);
    }

    private static string ResolveFakeExecutablePath(FakeRepoFixture fixture, string name) =>
        OperatingSystem.IsWindows()
            ? Path.Combine(fixture.BinDir, $"{name}.cmd")
            : Path.Combine(fixture.BinDir, name);
}
