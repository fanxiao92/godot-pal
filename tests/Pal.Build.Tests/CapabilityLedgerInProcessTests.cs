using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Build.Arch;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Pal.Core.Logging;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CapabilityLedgerInProcessTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const string SampleCapabilityLedger =
        "# Capability Ledger\n" +
        "line 2: opcodes\n" +
        "line 3: status ok\n";

    private const string SampleAssetLedger =
        "# Asset Consumption Ledger\n" +
        "line 2: archives\n" +
        "line 3: ui views ok\n";

    [Fact]
    public async Task CheckLedger_DefaultStaticLedgersAbsent_InvokesBothExportersOnce_AndPassesWithoutCreatingStaticFiles()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var outDir = fixture.CreateArtifactDir("inproc-default-absent");
        var exporter = new StubCapabilityLedgerExporter(SampleCapabilityLedger, SampleAssetLedger);

        var result = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--repo-root", fixture.RepoDir, "--out", outDir, "--json"],
            exporter);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, exporter.CapabilityExportCalls);
        Assert.Equal(1, exporter.AssetExportCalls);
        Assert.Contains(
            $"PASS capability-ledger: code-truth consistency verified (static {CapabilityLedgerChecker.DefaultCapabilityLedgerRel} absent).",
            result.StdOut,
            StringComparison.Ordinal);
        Assert.Contains(
            $"PASS asset-consumption-ledger: code-truth & Win95AssetBaseline bidirectional alignment verified (static {CapabilityLedgerChecker.DefaultAssetLedgerRel} absent).",
            result.StdOut,
            StringComparison.Ordinal);
        Assert.Contains("PAL_SUMMARY_JSON=", result.StdOut, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.StdErr);

        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultCapabilityLedgerRel)));
        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultAssetLedgerRel)));

        var steps = await ReadSummaryStepsAsync(outDir);
        Assert.Equal(
            [
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.ExportCapabilityLedger), "passed"),
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.ExportAssetConsumptionLedger), "passed"),
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.Compare), "passed"),
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.FixtureCleanup), "passed"),
            ],
            steps);
    }

    [Fact]
    public async Task CheckLedger_ExplicitLedgerPathMissing_FailsWithRepairGuidance_NotTreatedAsDefaultAbsent()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var outDir = fixture.CreateArtifactDir("inproc-explicit-missing");
        var missingPath = Path.Combine(fixture.RootDir, "does-not-exist-ledger.md");
        var exporter = new StubCapabilityLedgerExporter(SampleCapabilityLedger, SampleAssetLedger);

        var result = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--ledger-path", missingPath, "--repo-root", fixture.RepoDir, "--out", outDir],
            exporter);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(1, exporter.CapabilityExportCalls);
        Assert.Equal(1, exporter.AssetExportCalls);
        Assert.DoesNotContain("PASS capability-ledger:", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Capability ledger missing:", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("check-ledger --update", result.StdErr, StringComparison.Ordinal);

        var steps = await ReadSummaryStepsAsync(outDir);
        Assert.Equal(
            [
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.ExportCapabilityLedger), "passed"),
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.ExportAssetConsumptionLedger), "passed"),
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.Compare), "failed"),
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.FixtureCleanup), "passed"),
            ],
            steps);
    }

    [Fact]
    public async Task CheckLedger_UpdateIsolatedLedgerPath_ReverifiesAndDoesNotOverwriteRepoOriginalsOrAssetLedger()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var repoCapPath = Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultCapabilityLedgerRel);
        var repoAssetPath = Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultAssetLedgerRel);
        const string sentinelCap = "<!-- repo original capability ledger -->\n";
        const string sentinelAsset = "<!-- repo original asset ledger -->\n";
        FakeRepoFixture.WriteFile(repoCapPath, sentinelCap);
        FakeRepoFixture.WriteFile(repoAssetPath, sentinelAsset);

        var isolatedLedger = Path.Combine(fixture.RootDir, "isolated", "capabilities-ledger.md");
        var updateOut = fixture.CreateArtifactDir("inproc-update-isolated");
        var exporter = new StubCapabilityLedgerExporter(SampleCapabilityLedger, SampleAssetLedger);

        var updateRes = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--update", "--ledger-path", isolatedLedger, "--repo-root", fixture.RepoDir, "--out", updateOut],
            exporter);

        Assert.Equal(0, updateRes.ExitCode);
        Assert.Equal(1, exporter.CapabilityExportCalls);
        Assert.Equal(1, exporter.AssetExportCalls);
        Assert.Contains("UPDATED capability ledger:", updateRes.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("UPDATED asset consumption ledger:", updateRes.StdOut, StringComparison.Ordinal);
        Assert.True(File.Exists(isolatedLedger));
        Assert.Equal(SampleCapabilityLedger, await File.ReadAllTextAsync(isolatedLedger, Utf8NoBom));

        // Repo originals (both capability and asset consumption ledgers) must remain completely untouched.
        Assert.Equal(sentinelCap, await File.ReadAllTextAsync(repoCapPath, Utf8NoBom));
        Assert.Equal(sentinelAsset, await File.ReadAllTextAsync(repoAssetPath, Utf8NoBom));

        var verifyOut = fixture.CreateArtifactDir("inproc-verify-isolated");
        var verifyRes = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--ledger-path", isolatedLedger, "--repo-root", fixture.RepoDir, "--out", verifyOut],
            exporter);

        Assert.Equal(0, verifyRes.ExitCode);
        Assert.Equal(2, exporter.CapabilityExportCalls);
        Assert.Equal(2, exporter.AssetExportCalls);
        Assert.Contains("PASS capability-ledger:", verifyRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("is up-to-date", verifyRes.StdOut, StringComparison.Ordinal);
        Assert.Equal(string.Empty, verifyRes.StdErr);
    }

    [Fact]
    public async Task CheckLedger_UpdateDefaultPaths_WritesBothLedgers_AndReverifyPasses()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var updateOut = fixture.CreateArtifactDir("inproc-update-default");
        var exporter = new StubCapabilityLedgerExporter(SampleCapabilityLedger, SampleAssetLedger);

        var updateRes = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--update", "--repo-root", fixture.RepoDir, "--out", updateOut],
            exporter);

        Assert.Equal(0, updateRes.ExitCode);
        Assert.Contains("UPDATED capability ledger:", updateRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("UPDATED asset consumption ledger:", updateRes.StdOut, StringComparison.Ordinal);

        var repoCapPath = Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultCapabilityLedgerRel);
        var repoAssetPath = Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultAssetLedgerRel);
        Assert.Equal(SampleCapabilityLedger, await File.ReadAllTextAsync(repoCapPath, Utf8NoBom));
        Assert.Equal(SampleAssetLedger, await File.ReadAllTextAsync(repoAssetPath, Utf8NoBom));

        var verifyOut = fixture.CreateArtifactDir("inproc-verify-default");
        var verifyRes = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--repo-root", fixture.RepoDir, "--out", verifyOut],
            exporter);

        Assert.Equal(0, verifyRes.ExitCode);
        Assert.Contains($"PASS capability-ledger: {CapabilityLedgerChecker.DefaultCapabilityLedgerRel} is up-to-date", verifyRes.StdOut, StringComparison.Ordinal);
        Assert.Contains($"PASS asset-consumption-ledger: {CapabilityLedgerChecker.DefaultAssetLedgerRel} is up-to-date", verifyRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckLedger_CapabilityContentDrift_ReportsExactLineNumber_AndRepairGuidance()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var driftedLedger = Path.Combine(fixture.RootDir, "drifted-capabilities-ledger.md");
        FakeRepoFixture.WriteFile(
            driftedLedger,
            "# Capability Ledger\n" +
            "line 2: opcodes\n" +
            "line 3: DRIFTED\n");

        var outDir = fixture.CreateArtifactDir("inproc-content-drift");
        var exporter = new StubCapabilityLedgerExporter(SampleCapabilityLedger, SampleAssetLedger);

        var result = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--ledger-path", driftedLedger, "--repo-root", fixture.RepoDir, "--out", outDir],
            exporter);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Capability ledger drift detected", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("at line 3", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("CRLF", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("check-ledger --update", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckLedger_CapabilityCrlfDrift_ReportsCrlfNote_AndRepairGuidance()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var crlfLedger = Path.Combine(fixture.RootDir, "crlf-capabilities-ledger.md");
        FakeRepoFixture.WriteFile(crlfLedger, SampleCapabilityLedger.Replace("\n", "\r\n", StringComparison.Ordinal));

        var outDir = fixture.CreateArtifactDir("inproc-crlf-drift");
        var exporter = new StubCapabilityLedgerExporter(SampleCapabilityLedger, SampleAssetLedger);

        var result = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--ledger-path", crlfLedger, "--repo-root", fixture.RepoDir, "--out", outDir],
            exporter);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Capability ledger drift detected", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("(file contains CRLF; ledger requires LF)", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("check-ledger --update", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckLedger_AssetConsumptionFileDrift_FailsWithAssetDriftDiagnostic_AndRepairGuidance()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultCapabilityLedgerRel),
            SampleCapabilityLedger);
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, CapabilityLedgerChecker.DefaultAssetLedgerRel),
            SampleAssetLedger + "<!-- drifted asset row -->\n");

        var outDir = fixture.CreateArtifactDir("inproc-asset-drift");
        var exporter = new StubCapabilityLedgerExporter(SampleCapabilityLedger, SampleAssetLedger);

        var result = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--repo-root", fixture.RepoDir, "--out", outDir],
            exporter);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("PASS capability-ledger:", result.StdOut, StringComparison.Ordinal);
        Assert.Contains(
            $"Asset consumption ledger drift detected in {CapabilityLedgerChecker.DefaultAssetLedgerRel}",
            result.StdErr,
            StringComparison.Ordinal);
        Assert.Contains("check-ledger --update", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckLedger_AssetRegistryValidationFailureDuringExport_FailsExportPhase_AndCleansUpTempDir()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var outDir = fixture.CreateArtifactDir("inproc-asset-export-fail");
        var exporter = new StubCapabilityLedgerExporter(
            SampleCapabilityLedger,
            SampleAssetLedger,
            onAssetExportError: _ => new InvalidOperationException("Pal.Extract export-asset-consumption-ledger failed (exit 1)."));

        var result = await RunCheckLedgerInProcessAsync(
            ["test", "check-ledger", "--repo-root", fixture.RepoDir, "--out", outDir, "--json"],
            exporter);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(1, exporter.CapabilityExportCalls);
        Assert.Equal(1, exporter.AssetExportCalls);
        Assert.Contains("export-asset-consumption-ledger failed", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[ledger]", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PAL_SUMMARY_JSON=", result.StdOut, StringComparison.Ordinal);

        var steps = await ReadSummaryStepsAsync(outDir);
        Assert.Equal(
            [
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.ExportCapabilityLedger), "passed"),
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.ExportAssetConsumptionLedger), "failed"),
                (CapabilityLedgerChecker.FormatPhaseName(LedgerCheckPhase.FixtureCleanup), "passed"),
            ],
            steps);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCheckLedgerInProcessAsync(
        string[] args,
        ICapabilityLedgerExporter exporter)
    {
        using var stdOut = new StringWriter();
        using var stdErr = new StringWriter();
        var io = new PalCliIo(
            TextReader.Null,
            stdOut,
            stdErr,
            NullLoggerFactory.Instance,
            new LogPathRedactor());

        var exitCode = await PalCliApp.RunAsync(args, io, exporter);
        return (exitCode, stdOut.ToString(), stdErr.ToString());
    }

    private static async Task<(string Phase, string Status)[]> ReadSummaryStepsAsync(string outDir)
    {
        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath), $"Expected run-summary.json at {summaryPath}");
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(summaryPath, Utf8NoBom));
        return doc.RootElement.GetProperty("steps")
            .EnumerateArray()
            .Select(s => (
                s.GetProperty("phase").GetString() ?? string.Empty,
                s.GetProperty("status").GetString() ?? string.Empty))
            .ToArray();
    }

    private sealed class StubCapabilityLedgerExporter : ICapabilityLedgerExporter
    {
        private readonly string _capabilityContent;
        private readonly string _assetContent;
        private readonly Func<string, Exception>? _onAssetExportError;

        public StubCapabilityLedgerExporter(
            string capabilityContent,
            string assetContent,
            Func<string, Exception>? onAssetExportError = null)
        {
            _capabilityContent = capabilityContent;
            _assetContent = assetContent;
            _onAssetExportError = onAssetExportError;
        }

        public int CapabilityExportCalls { get; private set; }

        public int AssetExportCalls { get; private set; }

        public Task ExportCapabilityLedgerAsync(
            string repositoryRoot,
            string outputPath,
            ILogger? logger = null,
            CancellationToken cancellationToken = default)
        {
            CapabilityExportCalls++;
            return File.WriteAllTextAsync(outputPath, _capabilityContent, Utf8NoBom, cancellationToken);
        }

        public Task ExportAssetConsumptionLedgerAsync(
            string repositoryRoot,
            string outputPath,
            ILogger? logger = null,
            CancellationToken cancellationToken = default)
        {
            AssetExportCalls++;
            if (_onAssetExportError is not null)
            {
                throw _onAssetExportError(repositoryRoot);
            }

            return File.WriteAllTextAsync(outputPath, _assetContent, Utf8NoBom, cancellationToken);
        }
    }
}
