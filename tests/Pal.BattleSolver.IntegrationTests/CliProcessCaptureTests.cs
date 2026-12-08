using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Pal.BattleSolver.Tests;

public sealed class CliProcessCaptureTests
{
    [Fact]
    public async Task Inherited_output_handles_are_bounded_by_the_process_deadline()
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        string childPid = Path.Combine(evidence, "fixture-child.pid");
        var elapsed = Stopwatch.StartNew();
        Exception? failure;
        try
        {
            failure = await Record.ExceptionAsync(() => CliProcessCapture.Run(
                Fixture("InheritedParent", childPid), evidence, TimeSpan.FromSeconds(3)));
        }
        finally
        {
            if (File.Exists(childPid))
            {
                try
                {
                    using var child = Process.GetProcessById(int.Parse(File.ReadAllText(childPid)));
                    if (!child.HasExited) child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (ArgumentException) { } // Our finite fixture has already exited.
            }
        }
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
        var elapsed = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => CliProcessCapture.Run(
            Fixture("Live"), evidence, TimeSpan.FromSeconds(3)));
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5.5), "A live process must not extend the cleanup deadline.");
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "result.json")));
        AssertTimeoutEvidence(evidence, result.RootElement, "wait-exit");
        Assert.NotEqual(JsonValueKind.Null, result.RootElement.GetProperty("exitCode").ValueKind);
        Assert.Equal("live stdout" + Environment.NewLine, File.ReadAllText(Path.Combine(evidence, "stdout.log")));
        Assert.Equal("live stderr" + Environment.NewLine, File.ReadAllText(Path.Combine(evidence, "stderr.log")));
        Assert.Contains("kill-tree", ReadPhases(evidence));
        try
        {
            using var process = Process.GetProcessById(result.RootElement.GetProperty("pid").GetInt32());
            Assert.True(process.HasExited, "Capture must not leave its timed-out process running.");
        }
        catch (ArgumentException) { } // Our process has already been reaped.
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

    private static ProcessStartInfo Fixture(string mode, string childPid = "")
    {
        var start = new ProcessStartInfo("pwsh")
        {
            WorkingDirectory = CliProcessCapture.RepositoryDirectory(), UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[]
        {
            "-NoProfile", "-NonInteractive", "-File",
            Path.Combine(CliProcessCapture.RepositoryDirectory(), "tests", "Pal.BattleSolver.IntegrationTests", "ProcessFixture.ps1"),
            "-Mode", mode, "-ChildPidFile", childPid
        }) start.ArgumentList.Add(argument);
        return start;
    }
}
