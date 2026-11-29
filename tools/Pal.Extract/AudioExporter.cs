using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using static Pal.Extract.ExportSupport;

namespace Pal.Extract;

public enum AudioSelectionMode
{
    All,
    None,
    Explicit
}

public sealed record AudioIdSelection(AudioSelectionMode Mode, IReadOnlyList<int> ExplicitIds);

/// <summary>
/// Offline audio exporter for MUS.MKF (cleanroom RIX/OPL2 2-pass seamless loop -> 22.05 kHz 16-bit mono WAV)
/// and Sounds.mkf (mono WAV PCM normalization, losslessly upgrading 8-bit unsigned to 16-bit signed PCM).
/// </summary>
public static class AudioExporter
{
    private const int MaximumChunkBytes = 16 * 1024 * 1024;
    private const int MaximumChunks = 65536;

    public static bool TryParseSelection(string value, out AudioIdSelection selection)
    {
        selection = default!;
        if (string.IsNullOrWhiteSpace(value)) return false;

        if (string.Equals(value, "all", StringComparison.Ordinal))
        {
            selection = new AudioIdSelection(AudioSelectionMode.All, []);
            return true;
        }

        if (string.Equals(value, "none", StringComparison.Ordinal))
        {
            selection = new AudioIdSelection(AudioSelectionMode.None, []);
            return true;
        }

        string[] parts = value.Split(',');
        var ids = new List<int>(parts.Length);
        var seen = new HashSet<int>();
        foreach (string part in parts)
        {
            if (part.Length == 0 || !part.All(char.IsAsciiDigit)
                || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                || id < 0 || !seen.Add(id))
            {
                return false;
            }
            ids.Add(id);
        }

        if (ids.Count == 0) return false;
        ids.Sort();
        selection = new AudioIdSelection(AudioSelectionMode.Explicit, ids);
        return true;
    }

    public static void Export(
        string input,
        string output,
        AudioIdSelection bgmSelection,
        AudioIdSelection sfxSelection)
    {
        if (bgmSelection.Mode == AudioSelectionMode.None && sfxSelection.Mode == AudioSelectionMode.None)
            throw new InvalidDataException("At least one of --bgm-ids or --sfx-ids must select audio entries.");

        var requiredNamesList = new List<string>(2);
        if (bgmSelection.Mode != AudioSelectionMode.None) requiredNamesList.Add("mus.mkf");
        if (sfxSelection.Mode != AudioSelectionMode.None) requiredNamesList.Add("sounds.mkf");
        string[] requiredNames = [.. requiredNamesList];

        output = ExportPaths.Validate(input, output, requiredNames);
        var archives = MkfArchive.OpenRequired(input, requiredNames, MaximumChunks);
        string staging = Path.Combine(Path.GetTempPath(), $"pal-audio-{Guid.NewGuid():N}");

        try
        {
            MkfArchive? musArchive = archives.FirstOrDefault(a => string.Equals(a.Name, "mus.mkf", StringComparison.OrdinalIgnoreCase));
            MkfArchive? soundsArchive = archives.FirstOrDefault(a => string.Equals(a.Name, "sounds.mkf", StringComparison.OrdinalIgnoreCase));

            Directory.CreateDirectory(staging);

            var bgmEntries = new JsonArray();
            var emptyBgmIds = new JsonArray();
            int bgmExported = 0, bgmEmpty = 0;

            if (musArchive is not null)
            {
                int[] targetIds = ResolveTargetIds(musArchive, bgmSelection);
                string bgmDir = Path.Combine(staging, "bgm");
                foreach (int id in targetIds)
                {
                    byte[] raw = musArchive.ReadChunk(id, MaximumChunkBytes);
                    if (raw.Length == 0)
                    {
                        emptyBgmIds.Add(id);
                        bgmEmpty++;
                        continue;
                    }

                    RixRenderedAudio rendered = DecodeResource("mus.mkf", id, () => RixSequencer.RenderTwoPassLoop(raw));
                    byte[] wavBytes = WavPcmCodec.EncodeMono16Bit(rendered.Samples, rendered.SampleRate);

                    Directory.CreateDirectory(bgmDir);
                    string fileName = $"bgm_{id:D4}.wav";
                    File.WriteAllBytes(Path.Combine(bgmDir, fileName), wavBytes);

                    double durationSeconds = rendered.SampleRate > 0
                        ? Math.Round(rendered.Samples.Length / (double)rendered.SampleRate, 6)
                        : 0.0;

                    bgmEntries.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["wavPath"] = $"bgm/{fileName}",
                        ["format"] = "pcm_s16le",
                        ["sampleRate"] = rendered.SampleRate,
                        ["channels"] = rendered.Channels,
                        ["bitsPerSample"] = rendered.BitsPerSample,
                        ["sampleCount"] = rendered.Samples.Length,
                        ["durationSeconds"] = durationSeconds,
                        ["loop"] = new JsonObject
                        {
                            ["mode"] = "forward",
                            ["renderPasses"] = rendered.PassCount,
                            ["beginSample"] = rendered.LoopBeginSample,
                            ["endSample"] = rendered.LoopEndSample,
                            ["ticksPerPass"] = rendered.TotalTicksPerPass,
                            ["tickRateHz"] = RixSequencer.TickRateHz
                        },
                        ["rhythmMode"] = rendered.RhythmMode,
                        ["instrumentCount"] = rendered.InstrumentCount,
                        ["sourceArchive"] = "mus.mkf",
                        ["sourceChunkBytes"] = raw.Length,
                        ["sourceSha256"] = Convert.ToHexStringLower(SHA256.HashData(raw)),
                        ["wavSha256"] = Convert.ToHexStringLower(SHA256.HashData(wavBytes))
                    });
                    bgmExported++;
                }
            }

            var sfxEntries = new JsonArray();
            var emptySfxIds = new JsonArray();
            int sfxExported = 0, sfxEmpty = 0, sfxUpgradedFrom8Bit = 0;

            if (soundsArchive is not null)
            {
                int[] targetIds = ResolveTargetIds(soundsArchive, sfxSelection);
                string sfxDir = Path.Combine(staging, "sfx");
                foreach (int id in targetIds)
                {
                    byte[] raw = soundsArchive.ReadChunk(id, MaximumChunkBytes);
                    if (raw.Length == 0)
                    {
                        emptySfxIds.Add(id);
                        sfxEmpty++;
                        continue;
                    }

                    DecodedWavPcm decoded = DecodeResource("sounds.mkf", id, () => WavPcmCodec.DecodeAndNormalizeMono(raw));
                    byte[] wavBytes = WavPcmCodec.EncodeMono16Bit(decoded.Samples, decoded.SampleRate);
                    bool upgraded = decoded.SourceBitsPerSample == 8;
                    if (upgraded) sfxUpgradedFrom8Bit++;

                    Directory.CreateDirectory(sfxDir);
                    string fileName = $"sfx_{id:D4}.wav";
                    File.WriteAllBytes(Path.Combine(sfxDir, fileName), wavBytes);

                    double durationSeconds = decoded.SampleRate > 0
                        ? Math.Round(decoded.Samples.Length / (double)decoded.SampleRate, 6)
                        : 0.0;

                    sfxEntries.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["wavPath"] = $"sfx/{fileName}",
                        ["format"] = "pcm_s16le",
                        ["sampleRate"] = decoded.SampleRate,
                        ["channels"] = 1,
                        ["bitsPerSample"] = 16,
                        ["sourceBitsPerSample"] = decoded.SourceBitsPerSample,
                        ["normalizedFrom8BitUnsigned"] = upgraded,
                        ["sampleCount"] = decoded.Samples.Length,
                        ["durationSeconds"] = durationSeconds,
                        ["loop"] = new JsonObject
                        {
                            ["mode"] = "none",
                            ["beginSample"] = 0,
                            ["endSample"] = 0
                        },
                        ["sourceArchive"] = "sounds.mkf",
                        ["sourceChunkBytes"] = raw.Length,
                        ["sourceSha256"] = Convert.ToHexStringLower(SHA256.HashData(raw)),
                        ["wavSha256"] = Convert.ToHexStringLower(SHA256.HashData(wavBytes))
                    });
                    sfxExported++;
                }
            }

            var sourcesObj = new JsonObject();
            if (musArchive is not null)
                sourcesObj["musMkf"] = DescribeArchive(musArchive);
            if (soundsArchive is not null)
                sourcesObj["soundsMkf"] = DescribeArchive(soundsArchive);

            var manifest = new JsonObject
            {
                ["formatVersion"] = 1,
                ["command"] = "export-audio",
                ["selection"] = new JsonObject
                {
                    ["bgm"] = SelectionModeString(bgmSelection.Mode),
                    ["bgmIds"] = new JsonArray(bgmSelection.ExplicitIds.Select(i => JsonValue.Create(i)).ToArray()),
                    ["sfx"] = SelectionModeString(sfxSelection.Mode),
                    ["sfxIds"] = new JsonArray(sfxSelection.ExplicitIds.Select(i => JsonValue.Create(i)).ToArray())
                },
                ["sources"] = sourcesObj,
                ["bgm"] = bgmEntries,
                ["emptyBgmIds"] = emptyBgmIds,
                ["sfx"] = sfxEntries,
                ["emptySfxIds"] = emptySfxIds,
                ["summary"] = new JsonObject
                {
                    ["bgmExported"] = bgmExported,
                    ["bgmEmpty"] = bgmEmpty,
                    ["sfxExported"] = sfxExported,
                    ["sfxEmpty"] = sfxEmpty,
                    ["sfxUpgradedFrom8Bit"] = sfxUpgradedFrom8Bit
                }
            };

            // Verify input archives did not change mid-export.
            var after = MkfArchive.OpenRequired(input, requiredNames, MaximumChunks);
            try
            {
                if (!archives.Select(a => (a.Name, a.ByteLength, a.Sha256))
                    .SequenceEqual(after.Select(a => (a.Name, a.ByteLength, a.Sha256))))
                {
                    throw new InvalidDataException("Input archives changed during export.");
                }
            }
            finally
            {
                foreach (var reopened in after) reopened.Dispose();
            }

            ExportPaths.Validate(input, output, requiredNames);
            Directory.CreateDirectory(output);
            foreach (string path in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(output, Path.GetRelativePath(staging, path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(path, target, overwrite: false);
            }

            // Publish manifest last so partial copy failures never advertise a complete export.
            WriteJson(output, "audio-manifest.json", manifest);
        }
        finally
        {
            foreach (var opened in archives) opened.Dispose();
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static int[] ResolveTargetIds(MkfArchive archive, AudioIdSelection selection)
    {
        if (selection.Mode == AudioSelectionMode.All)
            return Enumerable.Range(0, archive.Chunks.Count).ToArray();

        foreach (int id in selection.ExplicitIds)
        {
            if (id < 0 || id >= archive.Chunks.Count)
                throw new InvalidDataException($"{archive.Name}: chunk {id}: index is outside the archive (0..{archive.Chunks.Count - 1}).");
        }
        return [.. selection.ExplicitIds];
    }

    private static JsonObject DescribeArchive(MkfArchive archive) => new()
    {
        ["archive"] = archive.Name,
        ["byteLength"] = archive.ByteLength,
        ["sha256"] = archive.Sha256,
        ["chunkCount"] = archive.Chunks.Count
    };

    private static string SelectionModeString(AudioSelectionMode mode) => mode switch
    {
        AudioSelectionMode.All => "all",
        AudioSelectionMode.None => "none",
        AudioSelectionMode.Explicit => "explicit",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };
}
