using System.Text.Json;
using Pal.Build.Arch;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class DemoVerifyCommandTests
{
    private const string PinnedVersion = GodotToolchain.PinnedGodotVersion;

    private static void WriteMinimalDemoProject(FakeRepoFixture fixture)
    {
        var demoDir = Path.Combine(fixture.RepoDir, "samples", "Pal.Rpg.Demo");
        Directory.CreateDirectory(demoDir);
        FakeRepoFixture.WriteFile(
            Path.Combine(demoDir, "Pal.Rpg.Demo.csproj"),
            "<Project Sdk=\"Godot.NET.Sdk/4.7.2\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
        FakeRepoFixture.WriteFile(
            Path.Combine(demoDir, "project.godot"),
            "[application]\nconfig/name=\"Pal.Rpg.Demo\"\nrun/main_scene=\"res://Scenes/DemoMain.tscn\"\n");
    }

    private static string WriteFakeDemoGodot(
        FakeRepoFixture fixture,
        string stdoutText,
        string stderrText = "",
        int exitCode = 0,
        bool dumpIsolationEnv = false,
        bool hang = false)
    {
        var godotDir = Path.Combine(fixture.RootDir, "fake-godot");
        Directory.CreateDirectory(godotDir);

        var stdoutFile = Path.Combine(godotDir, "stdout.txt");
        var stderrFile = Path.Combine(godotDir, "stderr.txt");
        FakeRepoFixture.WriteFile(stdoutFile, stdoutText);
        FakeRepoFixture.WriteFile(stderrFile, stderrText);

        if (OperatingSystem.IsWindows())
        {
            var exePath = Path.Combine(godotDir, "godot-mono.console.cmd");
            var lines = new List<string>
            {
                "@echo off",
                "setlocal",
                "if \"%~1\"==\"--version\" (",
                $"  echo {PinnedVersion}",
                "  exit /b 0",
                ")",
                ">> \"%PAL_TEST_CALLS_LOG%\" echo godot-run %*",
            };
            if (dumpIsolationEnv)
            {
                lines.Add(">> \"%PAL_TEST_CALLS_LOG%\" echo ENV:APPDATA=%APPDATA%");
                lines.Add(">> \"%PAL_TEST_CALLS_LOG%\" echo ENV:LOCALAPPDATA=%LOCALAPPDATA%");
                lines.Add(">> \"%PAL_TEST_CALLS_LOG%\" echo ENV:XDG_DATA_HOME=%XDG_DATA_HOME%");
            }
            if (!string.IsNullOrEmpty(stdoutText))
            {
                lines.Add($"type \"{stdoutFile}\"");
            }
            if (!string.IsNullOrEmpty(stderrText))
            {
                lines.Add($"type \"{stderrFile}\" 1>&2");
            }
            if (hang)
            {
                lines.Add("ping -n 10 127.0.0.1 >nul");
                lines.Add($"exit /b {exitCode}");
            }
            else
            {
                lines.Add($"exit /b {exitCode}");
            }

            FakeRepoFixture.WriteFile(exePath, string.Join("\r\n", lines) + "\r\n");
            return exePath;
        }
        else
        {
            var exePath = Path.Combine(godotDir, "godot-mono");
            var lines = new List<string>
            {
                "#!/usr/bin/env sh",
                "if [ \"$1\" = \"--version\" ]; then",
                $"  printf '%s\\n' '{PinnedVersion}'",
                "  exit 0",
                "fi",
                "printf 'godot-run %s\\n' \"$*\" >> \"$PAL_TEST_CALLS_LOG\"",
            };
            if (dumpIsolationEnv)
            {
                lines.Add("printf 'ENV:APPDATA=%s\\n' \"${APPDATA:-}\" >> \"$PAL_TEST_CALLS_LOG\"");
                lines.Add("printf 'ENV:LOCALAPPDATA=%s\\n' \"${LOCALAPPDATA:-}\" >> \"$PAL_TEST_CALLS_LOG\"");
                lines.Add("printf 'ENV:XDG_DATA_HOME=%s\\n' \"${XDG_DATA_HOME:-}\" >> \"$PAL_TEST_CALLS_LOG\"");
            }
            if (!string.IsNullOrEmpty(stdoutText))
            {
                lines.Add($"cat \"{stdoutFile}\"");
            }
            if (!string.IsNullOrEmpty(stderrText))
            {
                lines.Add($"cat \"{stderrFile}\" >&2");
            }
            if (hang)
            {
                lines.Add("sleep 10");
                lines.Add($"exit {exitCode}");
            }
            else
            {
                lines.Add($"exit {exitCode}");
            }

            FakeRepoFixture.WriteFile(exePath, string.Join("\n", lines) + "\n");
            File.SetUnixFileMode(
                exePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            return exePath;
        }
    }

    private static string[] ReadGodotRunCalls(FakeRepoFixture fixture)
    {
        if (!File.Exists(fixture.CallsLogPath))
        {
            return [];
        }

        return File.ReadAllLines(fixture.CallsLogPath)
            .Where(line => line.StartsWith("godot-run ", StringComparison.Ordinal))
            .ToArray();
    }

    [Fact]
    public async Task DemoVerify_PassingHeadlessRun_BuildsDemoIsolatesUserEnvVerifiesSummaryAndExitsZero()
    {
        using var fixture = new FakeRepoFixture();
        WriteMinimalDemoProject(fixture);
        fixture.WriteFakeDotnet(exitCode: 0);

        const string summaryPayload =
            "{\"status\":\"passed\",\"total\":1,\"passed\":1,\"failed\":0,\"scenarios\":[{\"name\":\"interaction-connectivity\",\"passed\":true,\"detail\":\"ok\"}]}";
        var fakeGodot = WriteFakeDemoGodot(
            fixture,
            stdoutText: $"PAL_DEMO_VERIFY_SUMMARY={summaryPayload}\nPAL_DEMO_VERIFY_OK: total=1 passed=1 failed=0\n",
            dumpIsolationEnv: true);

        var outDir = fixture.CreateArtifactDir("demo-verify-pass");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["demo", "verify", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir, "--json"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nStdOut:\n{result.StdOut}\nStdErr:\n{result.StdErr}");
        Assert.Contains("PAL_SUMMARY_JSON=", result.StdOut, StringComparison.Ordinal);

        var callsText = File.ReadAllText(fixture.CallsLogPath);
        Assert.Contains("dotnet build", callsText, StringComparison.Ordinal);
        Assert.Contains("Pal.Rpg.Demo.csproj", callsText, StringComparison.Ordinal);

        var godotRuns = ReadGodotRunCalls(fixture);
        var runCall = Assert.Single(godotRuns);
        Assert.Contains("--headless", runCall, StringComparison.Ordinal);
        Assert.Contains("--audio-driver Dummy", runCall, StringComparison.Ordinal);
        Assert.Contains("--verify-interaction", runCall, StringComparison.Ordinal);
        Assert.Contains("user-home", callsText, StringComparison.OrdinalIgnoreCase);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("demo verify", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("counts").GetProperty("passed").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("counts").GetProperty("failed").GetInt32());

        var demoSummaryPath = Path.Combine(outDir, "demo-verify-summary.json");
        Assert.True(File.Exists(demoSummaryPath));
    }

    [Fact]
    public async Task DemoVerify_ExitZeroWithoutStructuredSummary_FailsClosedWithoutRetry()
    {
        using var fixture = new FakeRepoFixture();
        WriteMinimalDemoProject(fixture);
        fixture.WriteFakeDotnet(exitCode: 0);
        var fakeGodot = WriteFakeDemoGodot(fixture, stdoutText: "Godot Engine v4.7.2\n");
        var outDir = fixture.CreateArtifactDir("demo-verify-missing-summary");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["demo", "verify", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(ReadGodotRunCalls(fixture));

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json")));
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public async Task DemoVerify_ExitZeroWithFailedScenarioSummary_FailsClosedWithoutRetry()
    {
        using var fixture = new FakeRepoFixture();
        WriteMinimalDemoProject(fixture);
        fixture.WriteFakeDotnet(exitCode: 0);
        const string failedPayload =
            "{\"status\":\"failed\",\"total\":1,\"passed\":0,\"failed\":1,\"scenarios\":[{\"name\":\"interaction-connectivity\",\"passed\":false,\"detail\":\"focus mismatch\"}]}";
        var fakeGodot = WriteFakeDemoGodot(
            fixture,
            stdoutText: $"PAL_DEMO_VERIFY_SUMMARY={failedPayload}\nPAL_DEMO_VERIFY_FAIL: focus mismatch\n",
            exitCode: 0);
        var outDir = fixture.CreateArtifactDir("demo-verify-failed-summary");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["demo", "verify", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(ReadGodotRunCalls(fixture));

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json")));
        Assert.Equal("failed", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("counts").GetProperty("failed").GetInt32());
    }

    [Theory]
    [InlineData(1, "PAL_DEMO_VERIFY_SUMMARY={\"status\":\"passed\",\"total\":1,\"passed\":1,\"failed\":0,\"scenarios\":[{\"name\":\"s\",\"passed\":true,\"detail\":\"ok\"}]}\nPAL_DEMO_VERIFY_OK: total=1 passed=1 failed=0\n", "")]
    [InlineData(0, "PAL_DEMO_VERIFY_SUMMARY={\"status\":\"passed\",\"total\":1,\"passed\":1,\"failed\":0,\"scenarios\":[{\"name\":\"s\",\"passed\":true,\"detail\":\"ok\"}]}\nPAL_DEMO_VERIFY_OK: total=1 passed=1 failed=0\n", "SCRIPT ERROR: Unhandled exception\n")]
    [InlineData(0, "PAL_DEMO_VERIFY_SUMMARY={\"status\":\"passed\",\"total\":1,\"passed\":1,\"failed\":0,\"scenarios\":[{\"name\":\"s\",\"passed\":true,\"detail\":\"ok\"}]}\nPAL_DEMO_VERIFY_OK: total=1 passed=1 failed=0\n", "ERROR: Failed loading resource: res://Scenes/Missing.tscn\n")]
    [InlineData(0, "PAL_DEMO_VERIFY_SUMMARY={\"status\":\"passed\",\"total\":1,\"passed\":1,\"failed\":0,\"scenarios\":[{\"name\":\"s\",\"passed\":true,\"detail\":\"ok\"}]}\nPAL_DEMO_VERIFY_OK: total=1 passed=1 failed=0\n", "SHADER ERROR: Invalid token in fragment shader\n")]
    public async Task DemoVerify_NonZeroExitOrFatalDiagnostic_FailsClosedWithoutRetry(
        int godotExitCode,
        string stdoutText,
        string stderrText)
    {
        using var fixture = new FakeRepoFixture();
        WriteMinimalDemoProject(fixture);
        fixture.WriteFakeDotnet(exitCode: 0);
        var fakeGodot = WriteFakeDemoGodot(fixture, stdoutText: stdoutText, stderrText: stderrText, exitCode: godotExitCode);
        var outDir = fixture.CreateArtifactDir($"demo-verify-fatal-{Guid.NewGuid():N}");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["demo", "verify", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(ReadGodotRunCalls(fixture));
    }

    [Fact]
    public async Task DemoVerify_BuildFailure_FailsClosedWithoutLaunchingGodotRun()
    {
        using var fixture = new FakeRepoFixture();
        WriteMinimalDemoProject(fixture);
        fixture.WriteFakeDotnet(exitCode: 1);
        var fakeGodot = WriteFakeDemoGodot(fixture, stdoutText: "should-not-run\n");
        var outDir = fixture.CreateArtifactDir("demo-verify-build-fail");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["demo", "verify", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("dotnet build", File.ReadAllText(fixture.CallsLogPath), StringComparison.Ordinal);
        Assert.Empty(ReadGodotRunCalls(fixture));
    }

    [Fact]
    public async Task DemoVerify_Timeout_KillsProcessTreeAndFailsClosedWithoutRetry()
    {
        using var fixture = new FakeRepoFixture();
        WriteMinimalDemoProject(fixture);
        fixture.WriteFakeDotnet(exitCode: 0);
        var fakeGodot = WriteFakeDemoGodot(fixture, stdoutText: "starting...\n", hang: true);
        var outDir = fixture.CreateArtifactDir("demo-verify-timeout");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["demo", "verify", "--godot-path", fakeGodot, "--timeout-seconds", "1", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(ReadGodotRunCalls(fixture));
        Assert.Contains("timed out", result.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DemoVerify_EngineLockContention_FailsClosedWithoutLaunchingGodot()
    {
        using var fixture = new FakeRepoFixture();
        WriteMinimalDemoProject(fixture);
        fixture.WriteFakeDotnet(exitCode: 0);
        var fakeGodot = WriteFakeDemoGodot(fixture, stdoutText: "should-not-run\n");
        var outDir = fixture.CreateArtifactDir("demo-verify-lock-held");
        var lockPath = Path.Combine(fixture.RootDir, "engine.lock");

        var holder = new CrossProcessLockHolder(lockPath, ownerLabel: "existing-godot-op", worktreeKey: "demo-lock-test");
        await holder.RunAsync(async () =>
        {
            var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_ENGINE_LOCK_PATH"] = lockPath,
                ["PAL_WORKTREE_LOCK_HELD_PATH"] = null,
                ["PAL_WORKTREE_LOCK_TOKEN"] = null,
            });

            var result = await PalCliProcessRunner.RunInProcessAsync(
                ["demo", "verify", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
                workingDirectory: fixture.RepoDir,
                environmentOverrides: env);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("Worktree engine serial lock is already held", result.StdErr, StringComparison.Ordinal);
            Assert.Empty(ReadGodotRunCalls(fixture));
        });
    }

    [Fact]
    public void DemoVerify_IsNotBoundIntoCiGameOrFullVerificationPlans()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var map = AffectedSelector.LoadMap(realRepo);
        var fullTargets = map.Rules.SelectMany(r => r.Targets ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(fullTargets, id => id.Contains("demo", StringComparison.OrdinalIgnoreCase));

        var ciWorkflow = File.ReadAllText(Path.Combine(realRepo, ".github", "workflows", "ci.yml"));
        Assert.DoesNotContain("demo-verify", ciWorkflow, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("demo verify", ciWorkflow, StringComparison.OrdinalIgnoreCase);
    }
}
