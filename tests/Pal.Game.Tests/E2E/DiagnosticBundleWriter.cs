using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Pal.Game.Tests.E2E;

/// <summary>Single checkpoint entry inside diagnostic-bundle/checkpoint-manifest.json (ADR-0013 / M12-2 #376).</summary>
public sealed class DiagnosticCheckpointEntry
{
    public string CheckpointId { get; init; } = "";
    public string Scenario { get; init; } = "";
    public string SegmentName { get; init; } = "";
    public string FrameName { get; init; } = "";
    public string TimestampUtc { get; init; } = "";
    /// <summary>Relative path under the run's .artifacts/ directory (never an absolute private host path).</summary>
    public string ScreenshotPath { get; init; } = "";
    public string? ProbePath { get; init; }
    public string ExpectedGoal { get; init; } = "";
    public PixelIntegrityMetrics? PixelMetrics { get; init; }
    public List<string> L2VisibilityInvariants { get; init; } = new();
    public List<string> RecentActions { get; init; } = new();
    public ProbeSnapshot? Probe { get; init; }
}

/// <summary>Root schema for local read-only Diagnostic Bundle (checkpoint-manifest.json).</summary>
public sealed class DiagnosticBundleManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Scenario { get; set; } = "";
    public string CommitSha { get; set; } = "";
    public string GeneratedAtUtc { get; set; } = "";
    public List<DiagnosticCheckpointEntry> Checkpoints { get; set; } = new();
}

/// <summary>
/// Writes a local read-only Diagnostic Bundle under &lt;artifactsDir&gt;/diagnostic-bundle/checkpoint-manifest.json
/// (inside gitignored .artifacts/), binding each checkpoint's 320x200 screenshot, StateProbe, L3 pixel stats,
/// L2 visibility invariants, recent action sequence, and expected sub-goal for offline L4 review.
/// </summary>
public static class DiagnosticBundleWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string GetManifestPath(string artifactsDir) =>
        Path.Combine(artifactsDir, "diagnostic-bundle", "checkpoint-manifest.json");

    public static string AppendCheckpoint(
        string artifactsDir,
        string scenario,
        string commitSha,
        DiagnosticCheckpointEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactsDir);
        ArgumentNullException.ThrowIfNull(entry);

        // Enforce relative paths only so no private host path ever enters the bundle manifest.
        if (Path.IsPathRooted(entry.ScreenshotPath))
            throw new InvalidDataException($"DiagnosticBundle ScreenshotPath must be relative to artifactsDir, got rooted path.");
        if (!string.IsNullOrWhiteSpace(entry.ProbePath) && Path.IsPathRooted(entry.ProbePath))
            throw new InvalidDataException($"DiagnosticBundle ProbePath must be relative to artifactsDir, got rooted path.");

        string manifestPath = GetManifestPath(artifactsDir);
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);

        DiagnosticBundleManifest manifest;
        if (File.Exists(manifestPath))
        {
            try
            {
                manifest = JsonSerializer.Deserialize<DiagnosticBundleManifest>(
                    File.ReadAllText(manifestPath, Encoding.UTF8))
                    ?? new DiagnosticBundleManifest();
            }
            catch (JsonException)
            {
                manifest = new DiagnosticBundleManifest();
            }
        }
        else
        {
            manifest = new DiagnosticBundleManifest();
        }

        manifest.SchemaVersion = 1;
        if (string.IsNullOrWhiteSpace(manifest.Scenario))
            manifest.Scenario = scenario;
        if (!string.IsNullOrWhiteSpace(commitSha))
            manifest.CommitSha = commitSha;
        manifest.GeneratedAtUtc = DateTime.UtcNow.ToString("O");

        // Replace existing checkpoint with same ID if re-written within a run; otherwise append.
        int existingIdx = manifest.Checkpoints.FindIndex(c =>
            string.Equals(c.CheckpointId, entry.CheckpointId, StringComparison.Ordinal));
        if (existingIdx >= 0)
            manifest.Checkpoints[existingIdx] = entry;
        else
            manifest.Checkpoints.Add(entry);

        string json = JsonSerializer.Serialize(manifest, JsonOptions) + "\n";
        File.WriteAllText(manifestPath, json, new UTF8Encoding(false));
        return manifestPath;
    }

    public static DiagnosticBundleManifest ReadManifest(string artifactsDir)
    {
        string path = GetManifestPath(artifactsDir);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Diagnostic bundle manifest not found: {path}", path);
        return JsonSerializer.Deserialize<DiagnosticBundleManifest>(File.ReadAllText(path, Encoding.UTF8))
            ?? throw new InvalidDataException("Diagnostic bundle manifest deserialized to null.");
    }
}
