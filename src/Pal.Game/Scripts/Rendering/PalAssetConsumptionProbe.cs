using System;
using System.Collections.Generic;

namespace Pal.Game.Rendering;

/// <summary>Sanitized summary of observed <c>gpSpriteUI</c> (DATA.MKF #9, frames 0..70) slice hits.</summary>
public sealed record UiSpriteCoverageSummary(
    int TotalTrackedFrames,
    int LitCount,
    int[] LitFrames,
    int[] UnlitFrames);

/// <summary>Read-only sanitized runtime asset consumption snapshot (#421 / M14-10 Layer C).
/// Contains ONLY asset category names and integer IDs/frame indices/hit counts — never copyrighted text,
/// raw bytes, or machine-local paths.</summary>
public sealed record PalAssetConsumptionSnapshot(
    int FormatVersion,
    IReadOnlyDictionary<string, IReadOnlyDictionary<int, int>> Categories,
    UiSpriteCoverageSummary UiSpriteSummary);

/// <summary>
/// Layer C read-only in-memory runtime asset consumption probe (#421 / M14-10).
/// Disabled by default (zero overhead, zero file I/O, zero env reads in normal gameplay).
/// Enabled explicitly by E2E / acceptance harnesses to prove real retail assets actually reached
/// rendering/playback exits.
/// </summary>
public static class PalAssetConsumptionProbe
{
    public const int FormatVersion = 1;
    public const int UiSpriteTrackedFrameCount = 71; // frames 0..70

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Dictionary<int, int>> Counters = new(StringComparer.Ordinal);
    private static volatile bool enabled;

    public static bool IsEnabled => enabled;

    public static void EnableAndReset()
    {
        lock (Gate)
        {
            Counters.Clear();
            enabled = true;
        }
    }

    public static void Disable()
    {
        lock (Gate)
        {
            enabled = false;
        }
    }

    public static void Reset()
    {
        lock (Gate)
        {
            Counters.Clear();
        }
    }

    public static void RecordUiSlice(int frameIndex) => Record("uiSlice", frameIndex);
    public static void RecordFullscreenFbp(int fbpId) => Record("fbp", fbpId);
    public static void RecordPalette(int paletteId) => Record("palette", paletteId);
    public static void RecordBattleEffect(int frameIndex) => Record("battleEffect", frameIndex);
    public static void RecordAudioBgm(int trackId) => Record("bgm", trackId);
    public static void RecordAudioSfx(int sfxId) => Record("sfx", sfxId);
    public static void RecordCutsceneRng(int rngId) => Record("rng", rngId);
    public static void RecordCutsceneMgo(int mgoId) => Record("mgo", mgoId);

    public static void Record(string category, int assetId)
    {
        if (!enabled || assetId < 0 || string.IsNullOrWhiteSpace(category))
            return;
        lock (Gate)
        {
            if (!enabled) return;
            if (!Counters.TryGetValue(category, out var bucket))
            {
                bucket = new Dictionary<int, int>();
                Counters[category] = bucket;
            }
            bucket[assetId] = bucket.TryGetValue(assetId, out int cur) ? cur + 1 : 1;
        }
    }

    public static PalAssetConsumptionSnapshot Snapshot()
    {
        lock (Gate)
        {
            var cats = new SortedDictionary<string, IReadOnlyDictionary<int, int>>(StringComparer.Ordinal);
            foreach (var (cat, bucket) in Counters)
                cats[cat] = new SortedDictionary<int, int>(bucket);

            var lit = new List<int>();
            var unlit = new List<int>();
            Counters.TryGetValue("uiSlice", out var uiBucket);
            for (int f = 0; f < UiSpriteTrackedFrameCount; f++)
            {
                if (uiBucket is not null && uiBucket.TryGetValue(f, out int hits) && hits > 0)
                    lit.Add(f);
                else
                    unlit.Add(f);
            }

            return new PalAssetConsumptionSnapshot(
                FormatVersion,
                cats,
                new UiSpriteCoverageSummary(UiSpriteTrackedFrameCount, lit.Count, lit.ToArray(), unlit.ToArray()));
        }
    }
}
