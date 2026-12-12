using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godot;
using Pal.Core.Save;

namespace Pal.Game.Tests.E2E;

/// <summary>Metadata record for a Segment Checkpoint exported at the end of a C1 segment (ADR-0013 / M12-3 #377).</summary>
public sealed class SegmentCheckpointMetadata
{
    public int SchemaVersion { get; set; } = 1;
    public string SegmentName { get; set; } = "";
    public string SaveFileName { get; set; } = "";
    public string SaveSha256 { get; set; } = "";
    public string? RpgFileName { get; set; }
    public int? SceneId { get; set; }
    public int? MapId { get; set; }
    public int? LeaderX { get; set; }
    public int? LeaderY { get; set; }
    public int PartyCount { get; set; }
    public uint Cash { get; set; }
    public int? ResumeStepIndex { get; set; }
    public string ExportedAtUtc { get; set; } = "";
}

/// <summary>
/// Manages local Segment Checkpoints under gitignored .artifacts/checkpoints/ for strict serial relay
/// (S0 -> S1 -> ... -> S5) and local single-segment breakpoint resume. Never pollutes tracked repository files.
/// </summary>
public static class SegmentCheckpointStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string GetMetadataPath(string checkpointDir, string segmentName) =>
        Path.Combine(checkpointDir, $"{SanitizeSegmentName(segmentName)}.checkpoint.json");

    public static string GetSavePath(string checkpointDir, string segmentName) =>
        Path.Combine(checkpointDir, $"{SanitizeSegmentName(segmentName)}.save.json");

    public static SegmentCheckpointMetadata ExportRawSaveBytes(
        string checkpointDir,
        string segmentName,
        byte[] saveBytes,
        ProbeSnapshot? probe = null,
        byte[]? optionalRpgBytes = null,
        int? resumeStepIndex = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpointDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(segmentName);
        if (saveBytes is null || saveBytes.Length == 0)
            throw new InvalidDataException($"Cannot export empty save bytes for segment '{segmentName}'.");

        Directory.CreateDirectory(checkpointDir);
        string safeName = SanitizeSegmentName(segmentName);
        string saveFileName = $"{safeName}.save.json";
        string savePath = Path.Combine(checkpointDir, saveFileName);
        File.WriteAllBytes(savePath, saveBytes);
        string sha = Convert.ToHexStringLower(SHA256.HashData(saveBytes));

        string? rpgFileName = null;
        if (optionalRpgBytes is { Length: > 0 })
        {
            rpgFileName = $"{safeName}.RPG";
            File.WriteAllBytes(Path.Combine(checkpointDir, rpgFileName), optionalRpgBytes);
        }

        var meta = new SegmentCheckpointMetadata
        {
            SchemaVersion = 1,
            SegmentName = segmentName,
            SaveFileName = saveFileName,
            SaveSha256 = sha,
            RpgFileName = rpgFileName,
            SceneId = probe?.WorldSceneId,
            MapId = probe?.WorldMapId,
            LeaderX = probe?.LeaderX,
            LeaderY = probe?.LeaderY,
            PartyCount = probe?.PartyCount ?? 0,
            Cash = probe?.PartyCash ?? 0u,
            ResumeStepIndex = resumeStepIndex,
            ExportedAtUtc = DateTime.UtcNow.ToString("O")
        };
        File.WriteAllText(
            GetMetadataPath(checkpointDir, segmentName),
            JsonSerializer.Serialize(meta, JsonOptions) + "\n",
            new UTF8Encoding(false));
        return meta;
    }

    public static (SegmentCheckpointMetadata Metadata, byte[] SaveBytes) LoadVerifiedCheckpoint(
        string checkpointDir,
        string segmentName)
    {
        string metaPath = GetMetadataPath(checkpointDir, segmentName);
        if (!File.Exists(metaPath))
            throw new FileNotFoundException(
                $"Predecessor Segment Checkpoint '{segmentName}' not found at '{metaPath}'. Serial relay requires running predecessor segments first.",
                metaPath);

        var meta = JsonSerializer.Deserialize<SegmentCheckpointMetadata>(File.ReadAllText(metaPath, Encoding.UTF8))
            ?? throw new InvalidDataException($"Segment Checkpoint metadata '{metaPath}' deserialized to null.");

        string savePath = Path.Combine(checkpointDir, meta.SaveFileName);
        if (!File.Exists(savePath))
            throw new FileNotFoundException($"Segment Checkpoint save payload missing: '{savePath}'.", savePath);

        byte[] bytes = File.ReadAllBytes(savePath);
        string actualSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actualSha, meta.SaveSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Segment Checkpoint '{segmentName}' SHA256 mismatch (expected={meta.SaveSha256}, actual={actualSha}).");

        return (meta, bytes);
    }

    public static SegmentCheckpointMetadata ExportFromLiveSlot(
        Main main,
        string checkpointDir,
        string segmentName,
        int sourceSlot,
        ProbeSnapshot? probe = null,
        int? resumeStepIndex = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        var storage = main.SaveStorage
            ?? throw new InvalidOperationException("ExportFromLiveSlot requires an active Main.SaveStorage.");
        byte[] bytes = storage.ReadSlot(sourceSlot)
            ?? throw new InvalidDataException($"Slot {sourceSlot} is empty; save before exporting Segment Checkpoint '{segmentName}'.");
        return ExportRawSaveBytes(checkpointDir, segmentName, bytes, probe, resumeStepIndex: resumeStepIndex);
    }

    public static SegmentCheckpointMetadata ImportIntoSaveSlot(
        Main main,
        string checkpointDir,
        string predecessorSegment,
        int targetSlot,
        string? saveNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        var (meta, bytes) = LoadVerifiedCheckpoint(checkpointDir, predecessorSegment);
        ValidateCheckpointContentIdentity(bytes, main.SaveContentIdentity, predecessorSegment);
        var storage = !string.IsNullOrWhiteSpace(saveNamespace)
            ? new PlayerSaveStorage(saveNamespace)
            : main.SaveStorage ?? throw new InvalidOperationException("ImportIntoSaveSlot requires Main.SaveStorage or an explicit saveNamespace.");
        var result = storage.WriteSlot(targetSlot, bytes);
        if (!result.Published)
            throw new IOException($"Failed to write Segment Checkpoint '{predecessorSegment}' into slot {targetSlot}: {result.Reason}");
        return meta;
    }

    internal static void ValidateCheckpointContentIdentity(byte[] saveBytes, string? activeContentIdentity, string segmentName)
    {
        if (string.IsNullOrWhiteSpace(activeContentIdentity)) return;
        using var doc = JsonDocument.Parse(saveBytes);
        if (!doc.RootElement.TryGetProperty("contentIdentity", out var prop) || prop.ValueKind != JsonValueKind.String)
            return;
        string? checkpointIdentity = prop.GetString();
        if (!string.IsNullOrWhiteSpace(checkpointIdentity)
            && !string.Equals(checkpointIdentity, activeContentIdentity, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Segment Checkpoint '{segmentName}' contentIdentity mismatch " +
                $"(checkpoint={checkpointIdentity}, activeAssets={activeContentIdentity}). " +
                "Regenerate the predecessor checkpoint against the active asset pack before running this scenario.");
        }
    }

    private static string SanitizeSegmentName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }
        return sb.Length == 0 ? "segment" : sb.ToString();
    }
}
