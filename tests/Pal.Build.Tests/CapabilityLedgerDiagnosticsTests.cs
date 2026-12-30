using System.Text;
using System.Text.Json;
using Pal.Build.Arch;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CapabilityLedgerDiagnosticsTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public async Task CheckLedgerCli_ComparePath_EmitsRedactedPhaseDiagnosticsToStderr_WithoutPollutingStdout()
    {
        using var fixture = FakeRepoFixture.CreateFakeLedgerRepo();
        var outDir = fixture.CreateArtifactDir("diag-compare");

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "check-ledger", "--repo-root", fixture.RepoDir, "--out", outDir, "--json"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("PASS capability-ledger:", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PAL_SUMMARY_JSON=", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[ledger]", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[process]", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("INF]", result.StdOut, StringComparison.Ordinal);

        Assert.Contains("[ledger] phase=export-capability-ledger status=passed", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=export-asset-consumption-ledger status=passed", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=compare status=passed", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=fixture-cleanup status=passed", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("[process] phase=process-start", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("[process] phase=process-exit", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.RepoDir, result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\u001b[", result.StdErr, StringComparison.Ordinal);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Utf8NoBom));
        var phases = doc.RootElement.GetProperty("steps")
            .EnumerateArray()
            .Select(s => s.GetProperty("phase").GetString() ?? string.Empty)
            .ToArray();
        Assert.Equal(
            [
                CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.ExportCapabilityLedger),
                CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.ExportAssetConsumptionLedger),
                CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.Compare),
                CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.FixtureCleanup),
            ],
            phases);
    }

    [Fact]
    public async Task CheckLedgerCli_UpdateAndDriftFailure_ReportUpdateFailedCompareAndCleanupPhases()
    {
        using var fixture = FakeRepoFixture.CreateFakeLedgerRepo();
        var isolatedLedger = Path.Combine(fixture.RootDir, "isolated-ledger.md");
        var updateOut = fixture.CreateArtifactDir("diag-update");

        var updateRes = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "check-ledger", "--update", "--ledger-path", isolatedLedger, "--repo-root", fixture.RepoDir, "--out", updateOut, "--json"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(0, updateRes.ExitCode);
        Assert.Contains("UPDATED capability ledger:", updateRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[ledger]", updateRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=update status=passed", updateRes.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=fixture-cleanup status=passed", updateRes.StdErr, StringComparison.Ordinal);

        File.AppendAllText(isolatedLedger, "\n<!-- drift -->\n", Utf8NoBom);
        var driftOut = fixture.CreateArtifactDir("diag-drift");
        var driftRes = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "check-ledger", "--ledger-path", isolatedLedger, "--repo-root", fixture.RepoDir, "--out", driftOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(1, driftRes.ExitCode);
        Assert.Contains("[ledger] phase=compare status=failed", driftRes.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=fixture-cleanup status=passed", driftRes.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.RepoDir, driftRes.StdErr, StringComparison.OrdinalIgnoreCase);
    }
}
