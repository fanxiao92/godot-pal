using Pal.Build.Arch;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CapabilityLedgerAndArchTests
{
    [Fact]
    public void CheckLedger_RealCliSmoke_SyncedRepoPassesWithoutModifyingWorkspaceLedgers()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var workspaceCapPath = Path.Combine(realRepo, CapabilityLedgerChecker.DefaultCapabilityLedgerRel.Replace('/', Path.DirectorySeparatorChar));
        var workspaceAssetPath = Path.Combine(realRepo, CapabilityLedgerChecker.DefaultAssetLedgerRel.Replace('/', Path.DirectorySeparatorChar));
        var capBefore = CaptureFileState(workspaceCapPath);
        var assetBefore = CaptureFileState(workspaceAssetPath);

        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var syncedOut = fixture.CreateArtifactDir("ledger-smoke-pass");

        var res = PalCliProcessRunner.RunCli(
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

    [Fact]
    public void CheckLedger_RealCliSmoke_FailureExitCodeAndRepairGuidanceOnStdErr()
    {
        using var fixture = FakeRepoFixture.CreateFakeLedgerRepo();
        var driftedLedger = Path.Combine(fixture.RootDir, "drifted-capabilities-ledger.md");
        FakeRepoFixture.WriteFile(driftedLedger, "# Drifted Ledger\n");
        var failOut = fixture.CreateArtifactDir("ledger-smoke-fail");

        var res = PalCliProcessRunner.RunCli(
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
    public void CheckArch_RunsFiveStepsWithoutPowerShellSyntax_AndFailsFastOnBoundaryViolation()
    {
        using var fixture = new FakeRepoFixture();
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "_stray.py"), "# stray\n");

        var outDir = fixture.CreateArtifactDir("arch-fail");
        var res = PalCliProcessRunner.RunCli(
            ["test", "check-arch", "--repo-root", fixture.RepoDir, "--out", outDir],
            fixture.RepoDir);

        Assert.Equal(1, res.ExitCode);
        var combined = res.StdOut + "\n" + res.StdErr;
        Assert.Contains("[check-arch 1/5] Unit boundary", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("PowerShell syntax", combined, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[boundary:root-files]", combined, StringComparison.Ordinal);
    }
}
