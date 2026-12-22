using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Pal.Build.Core;
using Pal.Core.Logging;

namespace Pal.Build.Arch;

public enum LedgerCheckPhase
{
    ExportCapabilityLedger,
    ExportAssetConsumptionLedger,
    Compare,
    Update,
    FixtureCleanup,
}

public sealed record LedgerCheckPhaseEvent(
    LedgerCheckPhase Phase,
    string Status,
    double ElapsedMs,
    string? Detail = null);

public interface ICapabilityLedgerExporter
{
    Task ExportCapabilityLedgerAsync(
        string repositoryRoot,
        string outputPath,
        ILogger? logger = null,
        CancellationToken cancellationToken = default);

    Task ExportAssetConsumptionLedgerAsync(
        string repositoryRoot,
        string outputPath,
        ILogger? logger = null,
        CancellationToken cancellationToken = default);
}

public sealed class DotnetPalExtractLedgerExporter : ICapabilityLedgerExporter
{
    public static DotnetPalExtractLedgerExporter Instance { get; } = new();

    public async Task ExportCapabilityLedgerAsync(
        string repositoryRoot,
        string outputPath,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        var extractProj = ResolveExtractProjectPath(repositoryRoot);
        var exitCode = await ProcessRunner.RunStreamingAsync(
            "dotnet",
            ["run", "--project", extractProj, "--configuration", "Debug", "--", "export-capability-ledger", "--output", outputPath, "--repo-root", repositoryRoot],
            repositoryRoot,
            cancellationToken,
            logger: logger).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"Pal.Extract export-capability-ledger failed (exit {exitCode}).");
        }
    }

    public async Task ExportAssetConsumptionLedgerAsync(
        string repositoryRoot,
        string outputPath,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        var extractProj = ResolveExtractProjectPath(repositoryRoot);
        var exitCode = await ProcessRunner.RunStreamingAsync(
            "dotnet",
            ["run", "--project", extractProj, "--configuration", "Debug", "--", "export-asset-consumption-ledger", "--output", outputPath, "--repo-root", repositoryRoot],
            repositoryRoot,
            cancellationToken,
            logger: logger).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"Pal.Extract export-asset-consumption-ledger failed (exit {exitCode}).");
        }
    }

    private static string ResolveExtractProjectPath(string repositoryRoot)
    {
        var extractProj = Path.Combine(repositoryRoot, "tools", "Pal.Extract", "Pal.Extract.csproj");
        if (!File.Exists(extractProj))
        {
            throw new FileNotFoundException($"Missing Pal.Extract project: {extractProj}", extractProj);
        }

        return extractProj;
    }
}

public static class CapabilityLedgerChecker
{
    public const string DefaultCapabilityLedgerRel = "docs/generated/capabilities-ledger.md";
    public const string DefaultAssetLedgerRel = "docs/generated/asset-consumption-ledger.md";

    public static string FormatPhaseName(LedgerCheckPhase phase) => phase switch
    {
        LedgerCheckPhase.ExportCapabilityLedger => "export-capability-ledger",
        LedgerCheckPhase.ExportAssetConsumptionLedger => "export-asset-consumption-ledger",
        LedgerCheckPhase.Compare => "compare",
        LedgerCheckPhase.Update => "update",
        LedgerCheckPhase.FixtureCleanup => "fixture-cleanup",
        _ => phase.ToString(),
    };

    public static async Task VerifyOrUpdateAsync(
        string repositoryRoot,
        bool update = false,
        string? ledgerPath = null,
        TextWriter? output = null,
        CancellationToken cancellationToken = default,
        ILogger? logger = null,
        LogPathRedactor? pathRedactor = null,
        Action<LedgerCheckPhaseEvent>? onPhase = null,
        ICapabilityLedgerExporter? exporter = null)
    {
        var writer = output ?? TextWriter.Null;
        var root = Path.GetFullPath(repositoryRoot);
        var effectiveExporter = exporter ?? DotnetPalExtractLedgerExporter.Instance;

        var hasCustomLedgerPath = !string.IsNullOrWhiteSpace(ledgerPath);
        var targetLedgerPath = hasCustomLedgerPath
            ? Path.GetFullPath(ledgerPath!)
            : Path.Combine(root, DefaultCapabilityLedgerRel.Replace('/', Path.DirectorySeparatorChar));
        var targetAssetLedgerPath = Path.Combine(root, DefaultAssetLedgerRel.Replace('/', Path.DirectorySeparatorChar));

        var tempDir = Path.Combine(Path.GetTempPath(), "pal-ledger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var tempOut = Path.Combine(tempDir, "capabilities-ledger.md");
        var tempAssetOut = Path.Combine(tempDir, "asset-consumption-ledger.md");

        try
        {
            var capSw = Stopwatch.StartNew();
            LogPhaseStart(LedgerCheckPhase.ExportCapabilityLedger, logger);
            try
            {
                writer.WriteLine("==> Generating capability ledger from code truth (Pal.Extract)");
                await effectiveExporter.ExportCapabilityLedgerAsync(root, tempOut, logger, cancellationToken).ConfigureAwait(false);

                if (!File.Exists(tempOut))
                {
                    throw new InvalidOperationException($"Capability ledger output was not created: {tempOut}");
                }

                capSw.Stop();
                EmitPhaseComplete(LedgerCheckPhase.ExportCapabilityLedger, "passed", capSw.Elapsed.TotalMilliseconds, detail: null, logger, onPhase);
            }
            catch (Exception ex)
            {
                capSw.Stop();
                EmitPhaseComplete(LedgerCheckPhase.ExportCapabilityLedger, "failed", capSw.Elapsed.TotalMilliseconds, ex.GetType().Name, logger, onPhase);
                throw;
            }

            var assetSw = Stopwatch.StartNew();
            LogPhaseStart(LedgerCheckPhase.ExportAssetConsumptionLedger, logger);
            try
            {
                writer.WriteLine("==> Verifying Layer B asset consumption registry & ledger (Pal.Extract)");
                await effectiveExporter.ExportAssetConsumptionLedgerAsync(root, tempAssetOut, logger, cancellationToken).ConfigureAwait(false);

                if (!File.Exists(tempAssetOut))
                {
                    throw new InvalidOperationException($"Asset consumption ledger output was not created: {tempAssetOut}");
                }

                assetSw.Stop();
                EmitPhaseComplete(LedgerCheckPhase.ExportAssetConsumptionLedger, "passed", assetSw.Elapsed.TotalMilliseconds, detail: null, logger, onPhase);
            }
            catch (Exception ex)
            {
                assetSw.Stop();
                EmitPhaseComplete(LedgerCheckPhase.ExportAssetConsumptionLedger, "failed", assetSw.Elapsed.TotalMilliseconds, ex.GetType().Name, logger, onPhase);
                throw;
            }

            var applyPhase = update ? LedgerCheckPhase.Update : LedgerCheckPhase.Compare;
            var applySw = Stopwatch.StartNew();
            LogPhaseStart(applyPhase, logger);
            try
            {
                var generatedBytes = await File.ReadAllBytesAsync(tempOut, cancellationToken).ConfigureAwait(false);
                var generatedText = Encoding.UTF8.GetString(generatedBytes);
                var generatedAssetBytes = await File.ReadAllBytesAsync(tempAssetOut, cancellationToken).ConfigureAwait(false);
                var generatedAssetText = Encoding.UTF8.GetString(generatedAssetBytes);

                if (update)
                {
                    var parent = Path.GetDirectoryName(targetLedgerPath);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    await File.WriteAllBytesAsync(targetLedgerPath, generatedBytes, cancellationToken).ConfigureAwait(false);
                    writer.WriteLine($"UPDATED capability ledger: {DefaultCapabilityLedgerRel} ({generatedText.Split('\n').Length} lines)");

                    if (!hasCustomLedgerPath)
                    {
                        var assetParent = Path.GetDirectoryName(targetAssetLedgerPath);
                        if (!string.IsNullOrEmpty(assetParent))
                        {
                            Directory.CreateDirectory(assetParent);
                        }

                        await File.WriteAllBytesAsync(targetAssetLedgerPath, generatedAssetBytes, cancellationToken).ConfigureAwait(false);
                        writer.WriteLine($"UPDATED asset consumption ledger: {DefaultAssetLedgerRel} ({generatedAssetText.Split('\n').Length} lines)");
                    }

                    applySw.Stop();
                    EmitPhaseComplete(applyPhase, "passed", applySw.Elapsed.TotalMilliseconds, detail: null, logger, onPhase);
                    return;
                }

                if (!File.Exists(targetLedgerPath))
                {
                    if (!hasCustomLedgerPath)
                    {
                        writer.WriteLine($"PASS capability-ledger: code-truth consistency verified (static {DefaultCapabilityLedgerRel} absent).");
                    }
                    else
                    {
                        throw new InvalidOperationException($"Capability ledger missing: {DefaultCapabilityLedgerRel}. Regenerate with: make check-ledger ARGS=\"--update\" (or dotnet run --project tools/Pal.Build -- test check-ledger --update)");
                    }
                }
                else
                {
                    var actualBytes = await File.ReadAllBytesAsync(targetLedgerPath, cancellationToken).ConfigureAwait(false);
                    var actualText = Encoding.UTF8.GetString(actualBytes);

                    if (!actualBytes.AsSpan().SequenceEqual(generatedBytes))
                    {
                        var genLines = generatedText.Split('\n');
                        var actLines = actualText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                        var firstDiff = -1;
                        var maxLines = Math.Max(genLines.Length, actLines.Length);
                        for (var idx = 0; idx < maxLines; idx++)
                        {
                            var a = idx < actLines.Length ? actLines[idx] : "<EOF>";
                            var g = idx < genLines.Length ? genLines[idx] : "<EOF>";
                            if (!string.Equals(a, g, StringComparison.Ordinal))
                            {
                                firstDiff = idx + 1;
                                break;
                            }
                        }

                        var crlfNote = actualText.Contains("\r\n", StringComparison.Ordinal) ? " (file contains CRLF; ledger requires LF)" : string.Empty;
                        throw new InvalidOperationException($"Capability ledger drift detected in {DefaultCapabilityLedgerRel} at line {firstDiff}{crlfNote}. Regenerate with: dotnet run --project tools/Pal.Build -- test check-ledger --update");
                    }

                    writer.WriteLine($"PASS capability-ledger: {DefaultCapabilityLedgerRel} is up-to-date ({generatedText.Split('\n').Length} lines, LF).");
                }

                if (!hasCustomLedgerPath)
                {
                    if (!File.Exists(targetAssetLedgerPath))
                    {
                        writer.WriteLine($"PASS asset-consumption-ledger: code-truth & Win95AssetBaseline bidirectional alignment verified (static {DefaultAssetLedgerRel} absent).");
                    }
                    else
                    {
                        var actualAssetBytes = await File.ReadAllBytesAsync(targetAssetLedgerPath, cancellationToken).ConfigureAwait(false);
                        if (!actualAssetBytes.AsSpan().SequenceEqual(generatedAssetBytes))
                        {
                            throw new InvalidOperationException($"Asset consumption ledger drift detected in {DefaultAssetLedgerRel}. Regenerate with: dotnet run --project tools/Pal.Build -- test check-ledger --update");
                        }

                        writer.WriteLine($"PASS asset-consumption-ledger: {DefaultAssetLedgerRel} is up-to-date ({generatedAssetText.Split('\n').Length} lines, LF).");
                    }
                }

                applySw.Stop();
                EmitPhaseComplete(applyPhase, "passed", applySw.Elapsed.TotalMilliseconds, detail: null, logger, onPhase);
            }
            catch (Exception ex)
            {
                applySw.Stop();
                EmitPhaseComplete(applyPhase, "failed", applySw.Elapsed.TotalMilliseconds, ex.GetType().Name, logger, onPhase);
                throw;
            }
        }
        finally
        {
            var cleanupSw = Stopwatch.StartNew();
            var redactedTempDir = RedactTempPath(tempDir, pathRedactor);
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }

                cleanupSw.Stop();
                EmitPhaseComplete(LedgerCheckPhase.FixtureCleanup, "passed", cleanupSw.Elapsed.TotalMilliseconds, redactedTempDir, logger, onPhase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                cleanupSw.Stop();
                EmitPhaseComplete(LedgerCheckPhase.FixtureCleanup, "warning", cleanupSw.Elapsed.TotalMilliseconds, $"{ex.GetType().Name}:{redactedTempDir}", logger, onPhase);
            }
        }
    }

    private static void LogPhaseStart(LedgerCheckPhase phase, ILogger? logger)
    {
        logger?.LogInformation("[ledger] phase={Phase} status=started", FormatPhaseName(phase));
    }

    private static void EmitPhaseComplete(
        LedgerCheckPhase phase,
        string status,
        double elapsedMs,
        string? detail,
        ILogger? logger,
        Action<LedgerCheckPhaseEvent>? onPhase)
    {
        var roundedMs = Math.Round(elapsedMs, 1);
        var phaseName = FormatPhaseName(phase);
        onPhase?.Invoke(new LedgerCheckPhaseEvent(phase, status, roundedMs, detail));

        if (logger is null)
        {
            return;
        }

        if (string.IsNullOrEmpty(detail))
        {
            logger.LogInformation(
                "[ledger] phase={Phase} status={Status} elapsedMs={ElapsedMs:0.0}",
                phaseName,
                status,
                roundedMs);
        }
        else
        {
            logger.LogInformation(
                "[ledger] phase={Phase} status={Status} elapsedMs={ElapsedMs:0.0} detail={Detail}",
                phaseName,
                status,
                roundedMs,
                detail);
        }
    }

    private static string RedactTempPath(string tempDir, LogPathRedactor? pathRedactor)
    {
        if (pathRedactor is not null)
        {
            var redacted = pathRedactor.Redact(tempDir);
            if (redacted.StartsWith('<'))
            {
                return redacted;
            }
        }

        return "<temp>/" + Path.GetFileName(tempDir);
    }
}
