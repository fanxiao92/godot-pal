using System.Text;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CapabilityLedgerAndArchTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void CheckLedger_SyncedRepoPasses_AndIsolatedCopyUpdateAndDriftDetected()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);

        var syncedOut = fixture.CreateArtifactDir("ledger-synced");
        var syncedRes = PalCliProcessRunner.RunCli(
            ["test", "check-ledger", "--repo-root", realRepo, "--out", syncedOut],
            realRepo,
            timeout: TimeSpan.FromSeconds(120));
        Assert.Equal(0, syncedRes.ExitCode);
        Assert.Contains("PASS capability-ledger:", syncedRes.StdOut, StringComparison.Ordinal);

        var freshLedger = Path.Combine(fixture.RootDir, "fresh-capabilities-ledger.md");
        var updateOut = fixture.CreateArtifactDir("ledger-update");
        var updateRes = PalCliProcessRunner.RunCli(
            ["test", "check-ledger", "--update", "--ledger-path", freshLedger, "--repo-root", realRepo, "--out", updateOut],
            realRepo,
            timeout: TimeSpan.FromSeconds(120));
        Assert.Equal(0, updateRes.ExitCode);
        Assert.True(File.Exists(freshLedger));

        var verifyOut = fixture.CreateArtifactDir("ledger-verify");
        var verifyRes = PalCliProcessRunner.RunCli(
            ["test", "check-ledger", "--ledger-path", freshLedger, "--repo-root", realRepo, "--out", verifyOut],
            realRepo,
            timeout: TimeSpan.FromSeconds(120));
        Assert.Equal(0, verifyRes.ExitCode);
        Assert.Contains("PASS capability-ledger:", verifyRes.StdOut, StringComparison.Ordinal);

        var tamperedLedger = Path.Combine(fixture.RootDir, "tampered-capabilities-ledger.md");
        var origText = File.ReadAllText(freshLedger, Utf8NoBom);
        File.WriteAllText(tamperedLedger, origText + "\n<!-- tampered -->\n", Utf8NoBom);

        var driftOut = fixture.CreateArtifactDir("ledger-drift");
        var driftRes = PalCliProcessRunner.RunCli(
            ["test", "check-ledger", "--ledger-path", tamperedLedger, "--repo-root", realRepo, "--out", driftOut],
            realRepo,
            timeout: TimeSpan.FromSeconds(120));
        Assert.Equal(1, driftRes.ExitCode);
        var combined = driftRes.StdOut + "\n" + driftRes.StdErr;
        Assert.Contains("check-ledger --update", combined, StringComparison.Ordinal);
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
