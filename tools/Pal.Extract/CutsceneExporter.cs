using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using static Pal.Extract.ExportSupport;

namespace Pal.Extract;

public enum CutsceneSelectionMode
{
    All,
    None,
    Default,
    Explicit
}

public sealed record CutsceneIdSelection(CutsceneSelectionMode Mode, IReadOnlyList<int> ExplicitIds);

/// <summary>
/// Offline cutscene asset exporter for RNG.MKF (raw differential frame bytecodes in compact PRNG v1 .bin),
/// FBP.MKF (320x200 8-bit indexed bitmaps in raw 64,000-byte .bin), and MGO.MKF cutscene/title/ending sprites
/// (0x47, 0x49, 571, 572, 0x27b -> authoritative 8-bit indices/alpha JSON).
/// Emits cutscene-manifest.json for downstream #314 Godot native resource packing.
/// </summary>
public static class CutsceneExporter
{
    private const int MaximumRngChunkBytes = 16 * 1024 * 1024;
    private const int MaximumMgoChunkBytes = 8 * 1024 * 1024;
    private const int MaximumMgoPixels = 16 * 1024 * 1024;
    private const int MaximumChunks = 65536;

    /// <summary>WIN95 status/equip/mainmenu (0, 1, 2) + title/splash (3, 4) + ending/credits (59..77) FBP chunk IDs.</summary>
    public static IReadOnlyList<int> DefaultCutsceneFbpIds => Win95AssetBaseline.HardcodedFbpIds;

    /// <summary>WIN95 title/splash (0x47=71, 0x49=73) + ending animation (571, 572) + ending petals (0x27b=635) MGO sprite IDs.</summary>
    public static IReadOnlyList<int> DefaultCutsceneMgoIds => Win95AssetBaseline.HardcodedMgoIds;

    /// <summary>WIN95 trademark (6) + ending (10, 11) RNG movie IDs.</summary>
    public static IReadOnlyList<int> DefaultCutsceneRngIds => Win95AssetBaseline.HardcodedRngIds;

    public static bool TryParseSelection(string value, bool allowDefault, out CutsceneIdSelection selection)
    {
        selection = default!;
        if (string.IsNullOrWhiteSpace(value)) return false;

        if (string.Equals(value, "all", StringComparison.Ordinal))
        {
            selection = new CutsceneIdSelection(CutsceneSelectionMode.All, []);
            return true;
        }

        if (string.Equals(value, "none", StringComparison.Ordinal))
        {
            selection = new CutsceneIdSelection(CutsceneSelectionMode.None, []);
            return true;
        }

        if (allowDefault && string.Equals(value, "default", StringComparison.Ordinal))
        {
            selection = new CutsceneIdSelection(CutsceneSelectionMode.Default, []);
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
        selection = new CutsceneIdSelection(CutsceneSelectionMode.Explicit, ids);
        return true;
    }

    public static void Export(
        string input,
        string output,
        CutsceneIdSelection rngSelection,
        CutsceneIdSelection fbpSelection,
        CutsceneIdSelection mgoSelection)
    {
        if (rngSelection.Mode == CutsceneSelectionMode.None
            && fbpSelection.Mode == CutsceneSelectionMode.None
            && mgoSelection.Mode == CutsceneSelectionMode.None)
        {
            throw new InvalidDataException("At least one of --rng-ids, --fbp-ids, or --mgo-ids must select entries.");
        }

        var requiredNamesList = new List<string>(3);
        if (rngSelection.Mode != CutsceneSelectionMode.None) requiredNamesList.Add("rng.mkf");
        if (fbpSelection.Mode != CutsceneSelectionMode.None) requiredNamesList.Add("fbp.mkf");
        if (mgoSelection.Mode != CutsceneSelectionMode.None) requiredNamesList.Add("mgo.mkf");
        string[] requiredNames = [.. requiredNamesList];

        output = ExportPaths.Validate(input, output, requiredNames);
        var archives = MkfArchive.OpenRequired(input, requiredNames, MaximumChunks);
        string staging = Path.Combine(Path.GetTempPath(), $"pal-cutscenes-{Guid.NewGuid():N}");

        try
        {
            MkfArchive? rngArchive = archives.FirstOrDefault(a => string.Equals(a.Name, "rng.mkf", StringComparison.OrdinalIgnoreCase));
            MkfArchive? fbpArchive = archives.FirstOrDefault(a => string.Equals(a.Name, "fbp.mkf", StringComparison.OrdinalIgnoreCase));
            MkfArchive? mgoArchive = archives.FirstOrDefault(a => string.Equals(a.Name, "mgo.mkf", StringComparison.OrdinalIgnoreCase));

            Directory.CreateDirectory(staging);

            // 1. RNG movies (outer MKF -> inner MKF -> YJ2 -> compact PRNG v1 raw differential bytecode binary).
            var rngEntries = new JsonArray();
            var emptyRngIds = new JsonArray();
            int rngExported = 0, rngEmpty = 0, totalRngFrames = 0;

            if (rngArchive is not null)
            {
                int[] targetIds = ResolveTargetIds(rngArchive, rngSelection, DefaultCutsceneRngIds);
                string rngDir = Path.Combine(staging, "rng");
                foreach (int id in targetIds)
                {
                    byte[] raw = rngArchive.ReadChunk(id, MaximumRngChunkBytes);
                    if (raw.Length == 0)
                    {
                        emptyRngIds.Add(id);
                        rngEmpty++;
                        continue;
                    }

                    ExtractedRngMovie movie = DecodeResource("rng.mkf", id, () => RngMovieExtractor.UnpackMovie(raw));
                    byte[] binary = RngMovieExtractor.SerializeMovie(movie);

                    Directory.CreateDirectory(rngDir);
                    string fileName = $"rng_{id:D4}.bin";
                    File.WriteAllBytes(Path.Combine(rngDir, fileName), binary);

                    rngEntries.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["binaryPath"] = $"rng/{fileName}",
                        ["format"] = "prng-v1",
                        ["width"] = FbpImageDecoder.ScreenWidth,
                        ["height"] = FbpImageDecoder.ScreenHeight,
                        ["frameCount"] = movie.Frames.Count,
                        ["totalBytecodeBytes"] = movie.TotalBytecodeBytes,
                        ["binaryByteLength"] = binary.Length,
                        ["sourceArchive"] = "rng.mkf",
                        ["sourceChunkBytes"] = raw.Length,
                        ["sourceSha256"] = Convert.ToHexStringLower(SHA256.HashData(raw)),
                        ["binarySha256"] = Convert.ToHexStringLower(SHA256.HashData(binary))
                    });
                    rngExported++;
                    totalRngFrames += movie.Frames.Count;
                }
            }

            // 2. FBP images (320x200 8-bit indexed bitmaps, raw 64,000-byte binary for LUT pipeline).
            var fbpEntries = new JsonArray();
            var emptyFbpIds = new JsonArray();
            int fbpExported = 0, fbpEmpty = 0;

            if (fbpArchive is not null)
            {
                int[] targetIds = ResolveTargetIds(fbpArchive, fbpSelection, DefaultCutsceneFbpIds);
                string fbpDir = Path.Combine(staging, "fbp");
                foreach (int id in targetIds)
                {
                    byte[] raw = fbpArchive.ReadChunk(id, MaximumMgoChunkBytes);
                    if (raw.Length == 0)
                    {
                        emptyFbpIds.Add(id);
                        fbpEmpty++;
                        continue;
                    }

                    DecodedBattleSprite decoded = DecodeResource("fbp.mkf", id, () => FbpImageDecoder.Decode(raw, FbpImageDecoder.ScreenBytes));
                    byte[] indices = decoded.Frames[0].Pixels;

                    Directory.CreateDirectory(fbpDir);
                    string fileName = $"fbp_{id:D4}.bin";
                    File.WriteAllBytes(Path.Combine(fbpDir, fileName), indices);

                    fbpEntries.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["indicesPath"] = $"fbp/{fileName}",
                        ["format"] = "indexed-8bit-raw",
                        ["width"] = FbpImageDecoder.ScreenWidth,
                        ["height"] = FbpImageDecoder.ScreenHeight,
                        ["byteLength"] = indices.Length,
                        ["sourceArchive"] = "fbp.mkf",
                        ["sourceChunkBytes"] = raw.Length,
                        ["sourceSha256"] = Convert.ToHexStringLower(SHA256.HashData(raw)),
                        ["indicesSha256"] = Convert.ToHexStringLower(SHA256.HashData(indices))
                    });
                    fbpExported++;
                }
            }

            // 3. MGO sprites (YJ2 -> SpriteDecoder frames with authoritative 8-bit indices/alpha planes).
            var mgoEntries = new JsonArray();
            var emptyMgoIds = new JsonArray();
            int mgoExported = 0, mgoEmpty = 0;

            if (mgoArchive is not null)
            {
                int[] targetIds = ResolveTargetIds(mgoArchive, mgoSelection, DefaultCutsceneMgoIds);
                string spritesDir = Path.Combine(staging, "sprites");
                foreach (int id in targetIds)
                {
                    byte[] raw = mgoArchive.ReadChunk(id, MaximumMgoChunkBytes);
                    if (raw.Length == 0)
                    {
                        emptyMgoIds.Add(id);
                        mgoEmpty++;
                        continue;
                    }

                    List<IndexedImage> frames = DecodeResource("mgo.mkf", id, () =>
                    {
                        byte[] decompressed = Yj2Decoder.Decode(raw, MaximumMgoChunkBytes);
                        int count = SpriteDecoder.GetFrameCount(decompressed);
                        int remainingPixels = MaximumMgoPixels;
                        var list = new List<IndexedImage>(count);
                        for (int frameIndex = 0; frameIndex < count; frameIndex++)
                        {
                            IndexedImage frame = DecodeResource("frame", frameIndex,
                                () => SpriteDecoder.DecodeFrame(decompressed, frameIndex, remainingPixels));
                            remainingPixels -= checked(frame.Width * frame.Height);
                            list.Add(frame);
                        }
                        return list;
                    });

                    Directory.CreateDirectory(spritesDir);
                    string fileName = $"mgo_{id:D4}.json";
                    var framesArray = new JsonArray();
                    for (int frameIndex = 0; frameIndex < frames.Count; frameIndex++)
                    {
                        IndexedImage frame = frames[frameIndex];
                        framesArray.Add(new JsonObject
                        {
                            ["frameIndex"] = frameIndex,
                            ["width"] = frame.Width,
                            ["height"] = frame.Height,
                            ["indicesBase64"] = Convert.ToBase64String(frame.Pixels),
                            ["alphaBase64"] = Convert.ToBase64String(frame.Alpha)
                        });
                    }

                    var spriteDoc = new JsonObject
                    {
                        ["formatVersion"] = 1,
                        ["id"] = id,
                        ["sourceArchive"] = "mgo.mkf",
                        ["encoding"] = "Windows YJ2",
                        ["frameCount"] = frames.Count,
                        ["frames"] = framesArray
                    };
                    WriteJson(spritesDir, fileName, spriteDoc);
                    byte[] docBytes = File.ReadAllBytes(Path.Combine(spritesDir, fileName));

                    mgoEntries.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["spritePath"] = $"sprites/{fileName}",
                        ["frameCount"] = frames.Count,
                        ["sourceArchive"] = "mgo.mkf",
                        ["sourceChunkBytes"] = raw.Length,
                        ["sourceSha256"] = Convert.ToHexStringLower(SHA256.HashData(raw)),
                        ["spriteSha256"] = Convert.ToHexStringLower(SHA256.HashData(docBytes))
                    });
                    mgoExported++;
                }
            }

            var sourcesObj = new JsonObject();
            if (rngArchive is not null) sourcesObj["rngMkf"] = DescribeArchive(rngArchive);
            if (fbpArchive is not null) sourcesObj["fbpMkf"] = DescribeArchive(fbpArchive);
            if (mgoArchive is not null) sourcesObj["mgoMkf"] = DescribeArchive(mgoArchive);

            var manifest = new JsonObject
            {
                ["formatVersion"] = 1,
                ["command"] = "export-cutscenes",
                ["selection"] = new JsonObject
                {
                    ["rng"] = SelectionModeString(rngSelection.Mode),
                    ["rngIds"] = new JsonArray(rngSelection.ExplicitIds.Select(i => JsonValue.Create(i)).ToArray()),
                    ["fbp"] = SelectionModeString(fbpSelection.Mode),
                    ["fbpIds"] = new JsonArray(fbpSelection.ExplicitIds.Select(i => JsonValue.Create(i)).ToArray()),
                    ["mgo"] = SelectionModeString(mgoSelection.Mode),
                    ["mgoIds"] = new JsonArray(mgoSelection.ExplicitIds.Select(i => JsonValue.Create(i)).ToArray())
                },
                ["sources"] = sourcesObj,
                ["rngMovies"] = rngEntries,
                ["emptyRngIds"] = emptyRngIds,
                ["fbpImages"] = fbpEntries,
                ["emptyFbpIds"] = emptyFbpIds,
                ["mgoSprites"] = mgoEntries,
                ["emptyMgoIds"] = emptyMgoIds,
                ["summary"] = new JsonObject
                {
                    ["rngExported"] = rngExported,
                    ["rngEmpty"] = rngEmpty,
                    ["totalRngFrames"] = totalRngFrames,
                    ["fbpExported"] = fbpExported,
                    ["fbpEmpty"] = fbpEmpty,
                    ["mgoExported"] = mgoExported,
                    ["mgoEmpty"] = mgoEmpty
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
            WriteJson(output, "cutscene-manifest.json", manifest);
        }
        finally
        {
            foreach (var opened in archives) opened.Dispose();
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static int[] ResolveTargetIds(MkfArchive archive, CutsceneIdSelection selection, IReadOnlyList<int> defaultIds)
    {
        if (selection.Mode == CutsceneSelectionMode.All)
            return Enumerable.Range(0, archive.Chunks.Count).ToArray();

        IReadOnlyList<int> requested = selection.Mode == CutsceneSelectionMode.Default ? defaultIds : selection.ExplicitIds;
        foreach (int id in requested)
        {
            if (id < 0 || id >= archive.Chunks.Count)
                throw new InvalidDataException($"{archive.Name}: chunk {id}: index is outside the archive (0..{archive.Chunks.Count - 1}).");
        }
        return [.. requested];
    }

    private static JsonObject DescribeArchive(MkfArchive archive) => new()
    {
        ["archive"] = archive.Name,
        ["byteLength"] = archive.ByteLength,
        ["sha256"] = archive.Sha256,
        ["chunkCount"] = archive.Chunks.Count
    };

    private static string SelectionModeString(CutsceneSelectionMode mode) => mode switch
    {
        CutsceneSelectionMode.All => "all",
        CutsceneSelectionMode.None => "none",
        CutsceneSelectionMode.Default => "default",
        CutsceneSelectionMode.Explicit => "explicit",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };
}
