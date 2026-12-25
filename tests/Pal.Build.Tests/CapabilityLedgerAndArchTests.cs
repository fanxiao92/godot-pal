using Pal.Build.Arch;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CapabilityLedgerAndArchTests
{
    [Fact]
    public async Task CheckLedger_RealCliSmoke_SyncedRepoPassesWithoutModifyingWorkspaceLedgers()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var workspaceCapPath = Path.Combine(realRepo, CapabilityLedgerChecker.DefaultCapabilityLedgerRel.Replace('/', Path.DirectorySeparatorChar));
        var workspaceAssetPath = Path.Combine(realRepo, CapabilityLedgerChecker.DefaultAssetLedgerRel.Replace('/', Path.DirectorySeparatorChar));
        var capBefore = CaptureFileState(workspaceCapPath);
        var assetBefore = CaptureFileState(workspaceAssetPath);

        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var syncedOut = fixture.CreateArtifactDir("ledger-smoke-pass");

        var res = await PalCliProcessRunner.RunCliAsync(
            ["test", "check-ledger", "--repo-root", realRepo, "--out", syncedOut],
            realRepo,
            timeout: TimeSpan.FromSeconds(120));

        Assert.Equal(0, res.ExitCode);
        Assert.Contains("PASS capability-ledger:", res.StdOut, StringComparison.Ordinal);
        Assert.Contains("PASS asset-consumption-ledger:", res.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[ledger]", res.StdOut, StringComparison.Ordinal);

        Assert.Contains("[ledger] phase=export-capability-ledger status=passed", res.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=export-asset-consumption-ledger status=passed", res.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=compare status=passed", res.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=fixture-cleanup status=passed", res.StdErr, StringComparison.Ordinal);

        AssertFileStateUnchanged(workspaceCapPath, capBefore);
        AssertFileStateUnchanged(workspaceAssetPath, assetBefore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckLedger_BothExportsDisableSharedBuildsBeforeTheyCanInheritCliPipes(bool forceWriter)
    {
        using var fixture = new FakeRepoFixture();
        var project = Path.Combine(fixture.RepoDir, "tools", "Pal.Extract");
        // Observe the real SDK's requested compilation mode, but never start an actual compiler server.
        FakeRepoFixture.WriteFile(Path.Combine(project, "Pal.Extract.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <OutputType>Exe</OutputType>
                <UseAppHost>true</UseAppHost>
                <ImplicitUsings>enable</ImplicitUsings>
                <RequestedSharedCompilation>$(UseSharedCompilation)</RequestedSharedCompilation>
                <UseSharedCompilation>false</UseSharedCompilation>
              </PropertyGroup>
              <Target Name="RecordCompilerMode" AfterTargets="Build">
                <WriteLinesToFile File="$(TargetDir)shared.txt" Lines="$(RequestedSharedCompilation)" Overwrite="true" />
              </Target>
            </Project>
            """);
        FakeRepoFixture.WriteFile(Path.Combine(project, "Program.cs"), """
            using System.Diagnostics;
            using System.IO.Pipes;

            if (args is ["writer"])
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var pipe = new NamedPipeClientStream(".", Environment.GetEnvironmentVariable("PAL_PROCESS_FIXTURE_PIPE")!,
                    PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.ConnectAsync(2000, stop.Token);
                    var signals = new byte[2];
                    await pipe.ReadExactlyAsync(signals, stop.Token);
                    if (signals[0] != 'G' || signals[1] != 'R') return 3;
                    Console.WriteLine("writer after CLI exit: stdout");
                    Console.Error.WriteLine("writer after CLI exit: stderr");
                    await pipe.WriteAsync("D"u8.ToArray(), stop.Token);
                    return 0;
                }
                catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException)
                {
                    return 3;
                }
            }

            if (args is not [var command, "--output", var output, "--repo-root", var root]) return 2;
            var shared = bool.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shared.txt")));
            File.WriteAllText(output, command);
            Console.WriteLine($"{command} shared={shared}");
            var forceWriter = Environment.GetEnvironmentVariable("PAL_TEST_FORCE_WRITER") == "1";
            if ((shared || forceWriter) && command == "export-asset-consumption-ledger")
            {
                using var writer = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false,
                    ArgumentList = { "writer" },
                });
            }
            return 0;
            """);

        await using var control = new ProcessFixtureControl();
        var env = fixture.CreateIsolatedEnv(prependFakeBinToPath: false, extra: control.EnvironmentOverrides);
        env["PAL_TEST_FORCE_WRITER"] = forceWriter ? "1" : null;
        env["UseSharedCompilation"] = "true";
        env["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        var result = await ProcessRunner.RunCaptureAsync(PalCliProcessRunner.GetRealDotnetPath(),
            [PalCliProcessRunner.CliDllPath, "test", "check-ledger", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir()],
            fixture.RepoDir, environmentOverrides: env, timeout: TimeSpan.FromSeconds(120), onPhase: phase =>
            {
                // A reusable writer can only produce its markers *after* the outer CLI has exited.
                if (phase.Phase == ProcessExecutionPhase.ProcessExit) control.Release();
            });

        Assert.Equal(0, result.ExitCode);
        var lateOut = result.StdOut.Contains("writer after CLI exit: stdout", StringComparison.Ordinal);
        var lateErr = result.StdErr.Contains("writer after CLI exit: stderr", StringComparison.Ordinal);
        var sharedCapability = result.StdOut.Contains("export-capability-ledger shared=True", StringComparison.Ordinal);
        var sharedAsset = result.StdOut.Contains("export-asset-consumption-ledger shared=True", StringComparison.Ordinal);
        // A connected writer can only finish draining after release. Do not wait for a nonexistent writer.
        if (control.Connected) await control.ConfirmAsync();
        if (forceWriter)
        {
            Assert.True(control.Connected && lateOut && lateErr, "Positive control did not write both inherited streams.");
        }
        else
        {
            Assert.False(lateOut || lateErr,
                $"Inherited writer after CLI exit 0: stdout={lateOut}, stderr={lateErr}; SDK shared: capability={sharedCapability}, asset={sharedAsset}.");
            Assert.False(control.Connected);
        }
        Assert.Contains("export-capability-ledger shared=False", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("export-asset-consumption-ledger shared=False", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckLedger_RealCliSmoke_FailureExitCodeAndRepairGuidanceOnStdErr()
    {
        using var fixture = FakeRepoFixture.CreateFakeLedgerRepo();
        var driftedLedger = Path.Combine(fixture.RootDir, "drifted-capabilities-ledger.md");
        FakeRepoFixture.WriteFile(driftedLedger, "# Drifted Ledger\n");
        var failOut = fixture.CreateArtifactDir("ledger-smoke-fail");

        var res = await PalCliProcessRunner.RunCliAsync(
            ["test", "check-ledger", "--ledger-path", driftedLedger, "--repo-root", fixture.RepoDir, "--out", failOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(1, res.ExitCode);
        Assert.DoesNotContain("PASS capability-ledger:", res.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("check-ledger --update", res.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[ledger]", res.StdOut, StringComparison.Ordinal);

        Assert.Contains("Capability ledger drift detected", res.StdErr, StringComparison.Ordinal);
        Assert.Contains("check-ledger --update", res.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=compare status=failed", res.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=fixture-cleanup status=passed", res.StdErr, StringComparison.Ordinal);

        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultCapabilityLedgerRel.Replace('/', Path.DirectorySeparatorChar))));
        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultAssetLedgerRel.Replace('/', Path.DirectorySeparatorChar))));
    }

    private static (bool Exists, byte[]? Bytes) CaptureFileState(string path)
        => File.Exists(path) ? (true, File.ReadAllBytes(path)) : (false, null);

    private static void AssertFileStateUnchanged(string path, (bool Exists, byte[]? Bytes) before)
    {
        Assert.Equal(before.Exists, File.Exists(path));
        if (before.Exists)
        {
            Assert.Equal(before.Bytes, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public async Task CheckArch_RunsFiveStepsWithoutPowerShellSyntax_AndFailsFastOnBoundaryViolation()
    {
        using var fixture = new FakeRepoFixture();
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "_stray.py"), "# stray\n");

        var outDir = fixture.CreateArtifactDir("arch-fail");
        var res = await PalCliProcessRunner.RunCliAsync(
            ["test", "check-arch", "--repo-root", fixture.RepoDir, "--out", outDir],
            fixture.RepoDir);

        Assert.Equal(1, res.ExitCode);
        var combined = res.StdOut + "\n" + res.StdErr;
        Assert.Contains("[check-arch 1/5] Unit boundary", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("PowerShell syntax", combined, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[boundary:root-files]", combined, StringComparison.Ordinal);
    }
}
