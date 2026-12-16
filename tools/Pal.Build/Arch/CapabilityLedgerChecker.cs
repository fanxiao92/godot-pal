using System.Text;
using Pal.Build.Core;

namespace Pal.Build.Arch;

public static class CapabilityLedgerChecker
{
    public const string DefaultCapabilityLedgerRel = "docs/generated/capabilities-ledger.md";
    public const string DefaultAssetLedgerRel = "docs/generated/asset-consumption-ledger.md";

    public static async Task VerifyOrUpdateAsync(
        string repositoryRoot,
        bool update = false,
        string? ledgerPath = null,
        TextWriter? output = null,
        CancellationToken cancellationToken = default)
    {
        var writer = output ?? TextWriter.Null;
        var root = Path.GetFullPath(repositoryRoot);
        var extractProj = Path.Combine(root, "tools", "Pal.Extract", "Pal.Extract.csproj");
        if (!File.Exists(extractProj))
        {
            throw new FileNotFoundException($"Missing Pal.Extract project: {extractProj}", extractProj);
        }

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
            writer.WriteLine("==> Generating capability ledger from code truth (Pal.Extract)");
            var capExit = await ProcessRunner.RunStreamingAsync(
                "dotnet",
                ["run", "--project", extractProj, "--configuration", "Debug", "--", "export-capability-ledger", "--output", tempOut, "--repo-root", root],
                root,
                cancellationToken).ConfigureAwait(false);
            if (capExit != 0)
            {
                throw new InvalidOperationException($"Pal.Extract export-capability-ledger failed (exit {capExit}).");
            }

            if (!File.Exists(tempOut))
            {
                throw new InvalidOperationException($"Capability ledger output was not created: {tempOut}");
            }

            writer.WriteLine("==> Verifying Layer B asset consumption registry & ledger (Pal.Extract)");
            var assetExit = await ProcessRunner.RunStreamingAsync(
                "dotnet",
                ["run", "--project", extractProj, "--configuration", "Debug", "--", "export-asset-consumption-ledger", "--output", tempAssetOut, "--repo-root", root],
                root,
                cancellationToken).ConfigureAwait(false);
            if (assetExit != 0)
            {
                throw new InvalidOperationException($"Pal.Extract export-asset-consumption-ledger failed (exit {assetExit}).");
            }

            if (!File.Exists(tempAssetOut))
            {
                throw new InvalidOperationException($"Asset consumption ledger output was not created: {tempAssetOut}");
            }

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
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort temp cleanup.
            }
        }
    }
}
