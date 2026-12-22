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
    public void CheckLedgerCli_ComparePath_EmitsRedactedPhaseDiagnosticsToStderr_WithoutPollutingStdout()
    {
        using var fixture = CreateFakeLedgerRepoFixture();
        var outDir = fixture.CreateArtifactDir("diag-compare");

        var result = PalCliProcessRunner.RunCli(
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
    public void CheckLedgerCli_UpdateAndDriftFailure_ReportUpdateFailedCompareAndCleanupPhases()
    {
        using var fixture = CreateFakeLedgerRepoFixture();
        var isolatedLedger = Path.Combine(fixture.RootDir, "isolated-ledger.md");
        var updateOut = fixture.CreateArtifactDir("diag-update");

        var updateRes = PalCliProcessRunner.RunCli(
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
        var driftRes = PalCliProcessRunner.RunCli(
            ["test", "check-ledger", "--ledger-path", isolatedLedger, "--repo-root", fixture.RepoDir, "--out", driftOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(1, driftRes.ExitCode);
        Assert.Contains("[ledger] phase=compare status=failed", driftRes.StdErr, StringComparison.Ordinal);
        Assert.Contains("[ledger] phase=fixture-cleanup status=passed", driftRes.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.RepoDir, driftRes.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    private static FakeRepoFixture CreateFakeLedgerRepoFixture()
    {
        var fixture = new FakeRepoFixture(createMinimalRepo: true);
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, "tools", "Pal.Extract", "Pal.Extract.csproj"),
            "<Project />\n");

        var winScript = string.Join(
            "\r\n",
            "@echo off",
            "setlocal enabledelayedexpansion",
            "set OUT_FILE=",
            ":loop",
            "if \"%~1\"==\"\" goto done",
            "if \"%~1\"==\"--output\" (",
            "  set OUT_FILE=%~2",
            "  shift",
            "  shift",
            "  goto loop",
            ")",
            "shift",
            "goto loop",
            ":done",
            "if not \"%OUT_FILE%\"==\"\" (",
            "  > \"%OUT_FILE%\" echo # Fake Ledger",
            ")",
            "exit /b 0") + "\r\n";

        var unixScript = string.Join(
            "\n",
            "#!/usr/bin/env sh",
            "OUT_FILE=\"\"",
            "while [ $# -gt 0 ]; do",
            "  if [ \"$1\" = \"--output\" ]; then",
            "    OUT_FILE=\"$2\"",
            "    shift 2",
            "    continue",
            "  fi",
            "  shift",
            "done",
            "if [ -n \"$OUT_FILE\" ]; then",
            "  printf '# Fake Ledger\\n' > \"$OUT_FILE\"",
            "fi",
            "exit 0") + "\n";

        fixture.WriteFakeExecutable("dotnet", winScript, unixScript);
        return fixture;
    }
}
