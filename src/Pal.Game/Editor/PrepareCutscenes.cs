using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godot;
using Microsoft.Extensions.Logging;
using Pal.Game.Logging;
using Pal.Game.Profiles;
using Pal.Game.Resources;

namespace Pal.Game.Editor;

/// <summary>Result returned by offline <see cref="PrepareCutscenes.Prepare"/>.</summary>
public sealed record PrepareCutscenesResult(
    string ManifestUri,
    int RngCount,
    int FbpCount,
    int MgoCount,
    string BundleSha256);

/// <summary>Explicit offline cutscene preparation (M9-9 #314): consumes one Pal.Extract export-cutscenes
/// package (cutscene-manifest.json + PRNG v1 .bin + 64,000-byte FBP .bin + MGO sprite .json) and publishes
/// binary native Godot resources (PalRngMovie.res, PalFbpImage.res, PalCutsceneSprite.res) plus an
/// independent PalCutsceneManifest.res. Never referenced by Main or runtime scripts.</summary>
public partial class PrepareCutscenes : Node
{
    public const string Marker = "PAL_PREPARE_CUTSCENES:";
    private const long MaximumPackageBytes = 512L * 1024 * 1024; // 512 MiB
    private const int MaximumRngFrameCount = 8192;
    private const int MaximumRngFrameBytes = 65536;
    private static readonly byte[] PrngMagic = [(byte)'P', (byte)'R', (byte)'N', (byte)'G'];

    public override void _Ready()
    {
        using var loggingHost = GameLoggingHost.CreateForGodot();
        var logger = loggingHost.LoggerFactory.CreateLogger<PrepareCutscenes>();
        try
        {
            string[] args = OS.GetCmdlineUserArgs();
            Require(args.Length == 4 && args[0] == "--cutscene-input" && args[2] == "--cutscene-output",
                "invalid cutscene prepare arguments");
            var result = Prepare(args[1], args[3]);
            ProtocolOutput.WriteLine($"{Marker}rng={result.RngCount};fbp={result.FbpCount};mgo={result.MgoCount};manifest={result.ManifestUri}");
            loggingHost.FlushAndDispose();
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            ProtocolOutput.WriteError("Cutscene native import failed: " + error.Message);
            EditorToolLog.ToolFailed(logger, nameof(PrepareCutscenes), error.Message);
            loggingHost.FlushAndDispose();
            GetTree().Quit(1);
        }
    }

    public static PrepareCutscenesResult Prepare(string inputDirectory, string outputDirectory)
    {
        string input = Normalize(inputDirectory), output = Normalize(outputDirectory);
        var createdDirectories = new List<string>();
        var publishedFiles = new List<string>();
        try
        {
            string assets = Normalize(ProjectSettings.GlobalizePath("res://Assets"));
            ValidatePaths(input, output, assets);
            string relative = Path.GetRelativePath(assets, output);
            output = Normalize(Path.Combine(assets, relative));
            string outputUri = "res://Assets/" + relative.Replace('\\', '/');
            NativeContentDependencies.ValidateUri(outputUri);
            CheckOutput(output);

            CutscenePackage package = ReadPackage(input);
            Dictionary<string, string> inputState = SnapshotInput(input);

            CreateOwnedDirectory(output, createdDirectories);
            string rngDir = Path.Combine(output, "Rng");
            string fbpDir = Path.Combine(output, "Fbp");
            string spritesDir = Path.Combine(output, "Sprites");

            var manifest = new PalCutsceneManifest
            {
                FormatVersion = 1,
                BundleSha256 = package.ManifestSha256,
                EmptyRngIds = package.EmptyRngIds,
                EmptyFbpIds = package.EmptyFbpIds,
                EmptyMgoIds = package.EmptyMgoIds,
            };

            foreach (var source in package.ArchiveSources)
            {
                manifest.ArchiveSources.Add(new Godot.Collections.Dictionary
                {
                    ["archive"] = source.Archive,
                    ["byteLength"] = source.ByteLength,
                    ["sha256"] = source.Sha256,
                    ["chunkCount"] = source.ChunkCount,
                });
            }

            if (package.RngMovies.Count > 0)
                CreateOwnedDirectory(rngDir, createdDirectories);

            foreach (var entry in package.RngMovies)
            {
                string fileName = $"rng_{entry.Id:D4}.res";
                string uri = $"{outputUri}/Rng/{fileName}";
                string diskPath = Path.Combine(rngDir, fileName);

                var res = new PalRngMovie
                {
                    MovieId = entry.Id,
                    Width = PalFbpImage.ExpectedWidth,
                    Height = PalFbpImage.ExpectedHeight,
                    FrameCount = entry.FrameCount,
                    FrameOffsets = entry.FrameOffsets,
                    FrameBytecodeBlob = entry.FrameBytecodeBlob,
                    SourceArchive = entry.SourceArchive,
                    SourceSha256 = entry.SourceSha256,
                    BinarySha256 = entry.BinarySha256,
                };
                Require(ResourceSaver.Save(res, uri, ResourceSaver.SaverFlags.Compress) == Error.Ok, "could not save native PalRngMovie: " + uri);
                publishedFiles.Add(diskPath);

                manifest.RngMovieUris[entry.Id] = uri;
                manifest.RngFrameCounts[entry.Id] = entry.FrameCount;
            }

            if (package.FbpImages.Count > 0)
                CreateOwnedDirectory(fbpDir, createdDirectories);

            foreach (var entry in package.FbpImages)
            {
                string fileName = $"fbp_{entry.Id:D4}.res";
                string uri = $"{outputUri}/Fbp/{fileName}";
                string diskPath = Path.Combine(fbpDir, fileName);

                var res = new PalFbpImage
                {
                    FbpId = entry.Id,
                    Width = PalFbpImage.ExpectedWidth,
                    Height = PalFbpImage.ExpectedHeight,
                    Indices = entry.Indices,
                    SourceArchive = entry.SourceArchive,
                    SourceSha256 = entry.SourceSha256,
                    IndicesSha256 = entry.IndicesSha256,
                };
                Require(ResourceSaver.Save(res, uri, ResourceSaver.SaverFlags.Compress) == Error.Ok, "could not save native PalFbpImage: " + uri);
                publishedFiles.Add(diskPath);

                manifest.FbpImageUris[entry.Id] = uri;
            }

            if (package.MgoSprites.Count > 0)
                CreateOwnedDirectory(spritesDir, createdDirectories);

            foreach (var entry in package.MgoSprites)
            {
                string fileName = $"mgo_{entry.Id:D4}.res";
                string uri = $"{outputUri}/Sprites/{fileName}";
                string diskPath = Path.Combine(spritesDir, fileName);

                var res = new PalCutsceneSprite
                {
                    SpriteId = entry.Id,
                    FrameCount = entry.FrameCount,
                    FrameWidths = entry.FrameWidths,
                    FrameHeights = entry.FrameHeights,
                    FramePixelOffsets = entry.FramePixelOffsets,
                    IndicesBlob = entry.IndicesBlob,
                    AlphaBlob = entry.AlphaBlob,
                    SourceArchive = entry.SourceArchive,
                    SourceSha256 = entry.SourceSha256,
                    SpriteSha256 = entry.SpriteSha256,
                };
                Require(ResourceSaver.Save(res, uri, ResourceSaver.SaverFlags.Compress) == Error.Ok, "could not save native PalCutsceneSprite: " + uri);
                publishedFiles.Add(diskPath);

                manifest.MgoSpriteUris[entry.Id] = uri;
                manifest.MgoFrameCounts[entry.Id] = entry.FrameCount;
            }

            string manifestUri = $"{outputUri}/PalCutsceneManifest.res";
            string manifestDiskPath = Path.Combine(output, "PalCutsceneManifest.res");
            Require(ResourceSaver.Save(manifest, manifestUri, ResourceSaver.SaverFlags.Compress) == Error.Ok, "could not save PalCutsceneManifest.res: " + manifestUri);
            publishedFiles.Add(manifestDiskPath);

            RequireOutputPublished(output, publishedFiles);

            // Checked readback through the production loader before reporting success.
            var verified = NativeCutsceneManifest.Load(manifestUri);
            Require(verified.RngMovieUris.Count == package.RngMovies.Count, "RNG readback count mismatch");
            Require(verified.FbpImageUris.Count == package.FbpImages.Count, "FBP readback count mismatch");
            Require(verified.MgoSpriteUris.Count == package.MgoSprites.Count, "MGO readback count mismatch");

            foreach (var entry in package.RngMovies)
            {
                var loaded = verified.LoadRngMovie(entry.Id);
                Require(loaded is not null
                    && loaded.FrameCount == entry.FrameCount
                    && loaded.FrameBytecodeBlob.SequenceEqual(entry.FrameBytecodeBlob),
                    $"RNG {entry.Id} readback mismatch");
            }
            foreach (var entry in package.FbpImages)
            {
                var loaded = verified.LoadFbpImage(entry.Id);
                Require(loaded is not null && loaded.Indices.SequenceEqual(entry.Indices),
                    $"FBP {entry.Id} readback mismatch");
            }
            foreach (var entry in package.MgoSprites)
            {
                var loaded = verified.LoadMgoSprite(entry.Id);
                Require(loaded is not null
                    && loaded.IndicesBlob.SequenceEqual(entry.IndicesBlob)
                    && loaded.AlphaBlob.SequenceEqual(entry.AlphaBlob),
                    $"MGO {entry.Id} readback mismatch");
            }

            RequireInputUnchanged(input, inputState);
            RequireOutputPublished(output, publishedFiles);

            return new PrepareCutscenesResult(
                manifestUri,
                package.RngMovies.Count,
                package.FbpImages.Count,
                package.MgoSprites.Count,
                package.ManifestSha256);
        }
        catch
        {
            foreach (string file in publishedFiles)
            {
                try
                {
                    PreparationPathSafety.CheckNoReparse(file, allowMissing: true);
                    if (File.Exists(file)) File.Delete(file);
                }
                catch { }
            }
            for (int i = createdDirectories.Count - 1; i >= 0; i--)
            {
                try
                {
                    PreparationPathSafety.CheckNoReparse(createdDirectories[i], allowMissing: true);
                    if (Directory.Exists(createdDirectories[i])) Directory.Delete(createdDirectories[i], false);
                }
                catch { }
            }
            throw;
        }
    }

    private sealed record ArchiveSourceInput(string Archive, long ByteLength, string Sha256, int ChunkCount);
    private sealed record RngMovieInput(
        int Id,
        int FrameCount,
        int[] FrameOffsets,
        byte[] FrameBytecodeBlob,
        string SourceArchive,
        string SourceSha256,
        string BinarySha256);
    private sealed record FbpImageInput(
        int Id,
        byte[] Indices,
        string SourceArchive,
        string SourceSha256,
        string IndicesSha256);
    private sealed record MgoSpriteInput(
        int Id,
        int FrameCount,
        int[] FrameWidths,
        int[] FrameHeights,
        int[] FramePixelOffsets,
        byte[] IndicesBlob,
        byte[] AlphaBlob,
        string SourceArchive,
        string SourceSha256,
        string SpriteSha256);
    private sealed record CutscenePackage(
        string ManifestSha256,
        List<ArchiveSourceInput> ArchiveSources,
        List<RngMovieInput> RngMovies,
        List<FbpImageInput> FbpImages,
        List<MgoSpriteInput> MgoSprites,
        int[] EmptyRngIds,
        int[] EmptyFbpIds,
        int[] EmptyMgoIds);

    private static CutscenePackage ReadPackage(string input)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            files.Add(Relative(input, path), path);

        long totalBytes = 0;
        byte[] ReadFile(string relative)
        {
            if (!files.TryGetValue(relative, out string? full))
                throw new InvalidDataException(relative + " is missing from the cutscene package");
            using FileStream lease = PreparationPathSafety.OpenStableRead(full);
            Require(lease.Length <= MaximumPackageBytes, relative + " exceeds the cutscene package size limit");
            totalBytes += lease.Length;
            Require(totalBytes <= MaximumPackageBytes, "cutscene package exceeds the 512 MiB preparation limit");
            byte[] bytes = new byte[checked((int)lease.Length)];
            lease.ReadExactly(bytes);
            return bytes;
        }

        byte[] manifestBytes = ReadFile("cutscene-manifest.json");
        string manifestSha = Sha256Hex(manifestBytes);
        using var doc = ParseJson(manifestBytes, "cutscene-manifest.json");
        JsonElement root = doc.RootElement;
        Require(root.ValueKind == JsonValueKind.Object, "cutscene-manifest.json root must be a JSON object");

        int formatVersion = GetRequiredInt(root, "formatVersion", "cutscene-manifest.json", 1, 1);
        Require(formatVersion == 1, "cutscene-manifest.json formatVersion must be 1");
        string command = GetRequiredString(root, "command", "cutscene-manifest.json");
        Require(string.Equals(command, "export-cutscenes", StringComparison.Ordinal),
            "cutscene-manifest.json command must be export-cutscenes");

        var archiveSources = new List<ArchiveSourceInput>();
        if (root.TryGetProperty("sources", out JsonElement sourcesEl) && sourcesEl.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in sourcesEl.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                string archive = GetRequiredString(prop.Value, "archive", $"sources.{prop.Name}");
                long byteLength = GetRequiredLong(prop.Value, "byteLength", $"sources.{prop.Name}", 0, long.MaxValue);
                string sha = GetRequiredHex64(prop.Value, "sha256", $"sources.{prop.Name}");
                int chunkCount = GetRequiredInt(prop.Value, "chunkCount", $"sources.{prop.Name}", 0, int.MaxValue);
                archiveSources.Add(new ArchiveSourceInput(archive, byteLength, sha, chunkCount));
            }
        }

        var rngMovies = ReadRngMovies(root, ReadFile);
        var fbpImages = ReadFbpImages(root, ReadFile);
        var mgoSprites = ReadMgoSprites(root, ReadFile);
        Require(rngMovies.Count > 0 || fbpImages.Count > 0 || mgoSprites.Count > 0,
            "cutscene-manifest.json must declare at least one RNG movie, FBP image, or MGO sprite");

        int[] emptyRngIds = ReadIntArray(root, "emptyRngIds");
        int[] emptyFbpIds = ReadIntArray(root, "emptyFbpIds");
        int[] emptyMgoIds = ReadIntArray(root, "emptyMgoIds");

        return new CutscenePackage(
            manifestSha, archiveSources, rngMovies, fbpImages, mgoSprites,
            emptyRngIds, emptyFbpIds, emptyMgoIds);
    }

    private static List<RngMovieInput> ReadRngMovies(JsonElement root, Func<string, byte[]> readFile)
    {
        var result = new List<RngMovieInput>();
        if (!root.TryGetProperty("rngMovies", out JsonElement arrayEl))
            return result;

        Require(arrayEl.ValueKind == JsonValueKind.Array, "cutscene-manifest.json.rngMovies must be an array");
        var seenIds = new HashSet<int>();
        int ordinal = 0;
        foreach (JsonElement item in arrayEl.EnumerateArray())
        {
            string ctx = $"cutscene-manifest.json.rngMovies[{ordinal++}]";
            Require(item.ValueKind == JsonValueKind.Object, ctx + " must be an object");

            int id = GetRequiredInt(item, "id", ctx, 0, ushort.MaxValue);
            Require(seenIds.Add(id), $"{ctx}: duplicate id {id}");

            string binaryPath = GetRequiredRelativePath(item, "binaryPath", ctx);
            string format = GetRequiredString(item, "format", ctx);
            Require(string.Equals(format, "prng-v1", StringComparison.Ordinal), $"{ctx}: format must be prng-v1");
            int width = GetRequiredInt(item, "width", ctx, PalFbpImage.ExpectedWidth, PalFbpImage.ExpectedWidth);
            int height = GetRequiredInt(item, "height", ctx, PalFbpImage.ExpectedHeight, PalFbpImage.ExpectedHeight);
            int expectedFrames = GetRequiredInt(item, "frameCount", ctx, 0, MaximumRngFrameCount);
            string sourceArchive = GetRequiredString(item, "sourceArchive", ctx);
            string sourceSha256 = GetRequiredHex64(item, "sourceSha256", ctx);
            string binarySha256 = GetRequiredHex64(item, "binarySha256", ctx);

            byte[] binBytes = readFile(binaryPath);
            Require(string.Equals(Sha256Hex(binBytes), binarySha256, StringComparison.Ordinal),
                $"{ctx}: binarySha256 mismatch for '{binaryPath}'");

            (int[] offsets, byte[] blob) = ParsePrngBinary(binBytes, expectedFrames, binaryPath);
            _ = width;
            _ = height;

            result.Add(new RngMovieInput(id, expectedFrames, offsets, blob, sourceArchive, sourceSha256, binarySha256));
        }

        return result;
    }

    private static (int[] Offsets, byte[] Blob) ParsePrngBinary(byte[] data, int expectedFrames, string path)
    {
        Require(data.Length >= 12, $"{path}: PRNG binary is truncated");
        Require(data.AsSpan(0, 4).SequenceEqual(PrngMagic), $"{path}: PRNG magic mismatch");
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2));
        Require(version == 1, $"{path}: unsupported PRNG version {version}");
        uint frameCountU32 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
        Require(frameCountU32 == (uint)expectedFrames, $"{path}: PRNG frameCount ({frameCountU32}) does not match manifest ({expectedFrames})");

        int headerAndTable = checked(12 + expectedFrames * 4);
        Require(data.Length >= headerAndTable, $"{path}: PRNG frame length table is truncated");

        var offsets = new int[expectedFrames + 1];
        int totalPayload = 0;
        for (int i = 0; i < expectedFrames; i++)
        {
            uint lenU32 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12 + i * 4, 4));
            Require(lenU32 <= MaximumRngFrameBytes, $"{path}: frame {i} length {lenU32} exceeds limit");
            offsets[i] = totalPayload;
            totalPayload = checked(totalPayload + (int)lenU32);
        }
        offsets[expectedFrames] = totalPayload;

        Require(headerAndTable + totalPayload == data.Length,
            $"{path}: PRNG payload length mismatch ({data.Length - headerAndTable} != {totalPayload})");

        byte[] blob = new byte[totalPayload];
        if (totalPayload > 0)
            Buffer.BlockCopy(data, headerAndTable, blob, 0, totalPayload);

        return (offsets, blob);
    }

    private static List<FbpImageInput> ReadFbpImages(JsonElement root, Func<string, byte[]> readFile)
    {
        var result = new List<FbpImageInput>();
        if (!root.TryGetProperty("fbpImages", out JsonElement arrayEl))
            return result;

        Require(arrayEl.ValueKind == JsonValueKind.Array, "cutscene-manifest.json.fbpImages must be an array");
        var seenIds = new HashSet<int>();
        int ordinal = 0;
        foreach (JsonElement item in arrayEl.EnumerateArray())
        {
            string ctx = $"cutscene-manifest.json.fbpImages[{ordinal++}]";
            Require(item.ValueKind == JsonValueKind.Object, ctx + " must be an object");

            int id = GetRequiredInt(item, "id", ctx, 0, ushort.MaxValue);
            Require(seenIds.Add(id), $"{ctx}: duplicate id {id}");

            string indicesPath = GetRequiredRelativePath(item, "indicesPath", ctx);
            string format = GetRequiredString(item, "format", ctx);
            Require(string.Equals(format, "indexed-8bit-raw", StringComparison.Ordinal), $"{ctx}: format must be indexed-8bit-raw");
            int width = GetRequiredInt(item, "width", ctx, PalFbpImage.ExpectedWidth, PalFbpImage.ExpectedWidth);
            int height = GetRequiredInt(item, "height", ctx, PalFbpImage.ExpectedHeight, PalFbpImage.ExpectedHeight);
            int byteLength = GetRequiredInt(item, "byteLength", ctx, PalFbpImage.ExpectedByteLength, PalFbpImage.ExpectedByteLength);
            string sourceArchive = GetRequiredString(item, "sourceArchive", ctx);
            string sourceSha256 = GetRequiredHex64(item, "sourceSha256", ctx);
            string indicesSha256 = GetRequiredHex64(item, "indicesSha256", ctx);

            byte[] indices = readFile(indicesPath);
            Require(indices.Length == PalFbpImage.ExpectedByteLength,
                $"{ctx}: FBP '{indicesPath}' must be {PalFbpImage.ExpectedByteLength} bytes, got {indices.Length}");
            Require(string.Equals(Sha256Hex(indices), indicesSha256, StringComparison.Ordinal),
                $"{ctx}: indicesSha256 mismatch for '{indicesPath}'");

            _ = width;
            _ = height;
            _ = byteLength;

            result.Add(new FbpImageInput(id, indices, sourceArchive, sourceSha256, indicesSha256));
        }

        return result;
    }

    private static List<MgoSpriteInput> ReadMgoSprites(JsonElement root, Func<string, byte[]> readFile)
    {
        var result = new List<MgoSpriteInput>();
        if (!root.TryGetProperty("mgoSprites", out JsonElement arrayEl))
            return result;

        Require(arrayEl.ValueKind == JsonValueKind.Array, "cutscene-manifest.json.mgoSprites must be an array");
        var seenIds = new HashSet<int>();
        int ordinal = 0;
        foreach (JsonElement item in arrayEl.EnumerateArray())
        {
            string ctx = $"cutscene-manifest.json.mgoSprites[{ordinal++}]";
            Require(item.ValueKind == JsonValueKind.Object, ctx + " must be an object");

            int id = GetRequiredInt(item, "id", ctx, 0, ushort.MaxValue);
            Require(seenIds.Add(id), $"{ctx}: duplicate id {id}");

            string spritePath = GetRequiredRelativePath(item, "spritePath", ctx);
            int expectedFrames = GetRequiredInt(item, "frameCount", ctx, 1, 1024);
            string sourceArchive = GetRequiredString(item, "sourceArchive", ctx);
            string sourceSha256 = GetRequiredHex64(item, "sourceSha256", ctx);
            string spriteSha256 = GetRequiredHex64(item, "spriteSha256", ctx);

            byte[] docBytes = readFile(spritePath);
            Require(string.Equals(Sha256Hex(docBytes), spriteSha256, StringComparison.Ordinal),
                $"{ctx}: spriteSha256 mismatch for '{spritePath}'");

            using var spriteDoc = ParseJson(docBytes, spritePath);
            JsonElement sRoot = spriteDoc.RootElement;
            Require(sRoot.ValueKind == JsonValueKind.Object, $"{spritePath}: root must be an object");
            int sVersion = GetRequiredInt(sRoot, "formatVersion", spritePath, 1, 1);
            Require(sVersion == 1, $"{spritePath}: formatVersion must be 1");
            int sId = GetRequiredInt(sRoot, "id", spritePath, id, id);
            int sFrameCount = GetRequiredInt(sRoot, "frameCount", spritePath, expectedFrames, expectedFrames);
            Require(sRoot.TryGetProperty("frames", out JsonElement framesEl) && framesEl.ValueKind == JsonValueKind.Array,
                $"{spritePath}: frames array is required");

            var widths = new int[sFrameCount];
            var heights = new int[sFrameCount];
            var offsets = new int[sFrameCount + 1];
            var indicesList = new List<byte>();
            var alphaList = new List<byte>();
            int fIdx = 0;
            foreach (JsonElement frameEl in framesEl.EnumerateArray())
            {
                Require(fIdx < sFrameCount, $"{spritePath}: frame array exceeds frameCount {sFrameCount}");
                string fCtx = $"{spritePath}.frames[{fIdx}]";
                Require(frameEl.ValueKind == JsonValueKind.Object, fCtx + " must be an object");
                int w = GetRequiredInt(frameEl, "width", fCtx, 1, 1024);
                int h = GetRequiredInt(frameEl, "height", fCtx, 1, 1024);
                int pixelCount = checked(w * h);

                byte[] frameIndices = Convert.FromBase64String(GetRequiredString(frameEl, "indicesBase64", fCtx));
                byte[] frameAlpha = Convert.FromBase64String(GetRequiredString(frameEl, "alphaBase64", fCtx));
                Require(frameIndices.Length == pixelCount, $"{fCtx}: indices length {frameIndices.Length} != {pixelCount}");
                Require(frameAlpha.Length == pixelCount, $"{fCtx}: alpha length {frameAlpha.Length} != {pixelCount}");

                widths[fIdx] = w;
                heights[fIdx] = h;
                offsets[fIdx] = indicesList.Count;
                indicesList.AddRange(frameIndices);
                alphaList.AddRange(frameAlpha);
                fIdx++;
            }
            Require(fIdx == sFrameCount, $"{spritePath}: expected {sFrameCount} frames, got {fIdx}");
            offsets[sFrameCount] = indicesList.Count;
            _ = sId;

            result.Add(new MgoSpriteInput(
                id, sFrameCount, widths, heights, offsets,
                indicesList.ToArray(), alphaList.ToArray(),
                sourceArchive, sourceSha256, spriteSha256));
        }

        return result;
    }

    private static string GetRequiredRelativePath(JsonElement item, string name, string ctx)
    {
        string rel = GetRequiredString(item, name, ctx);
        Require(!rel.StartsWith('/') && !rel.Contains("..", StringComparison.Ordinal) && !rel.Contains('\\'),
            $"{ctx}: invalid relative {name} '{rel}'");
        return rel;
    }

    private static int[] ReadIntArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<int>();
        foreach (JsonElement item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int val))
                list.Add(val);
        }
        return list.ToArray();
    }

    private static JsonDocument ParseJson(byte[] bytes, string label)
    {
        try
        {
            string text = new UTF8Encoding(false, true).GetString(bytes);
            return JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (Exception e) { throw new InvalidDataException($"{label}: invalid UTF-8 JSON ({e.Message})"); }
    }

    private static int GetRequiredInt(JsonElement obj, string name, string ctx, int min, int max)
    {
        int val = 0;
        Require(obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out val),
            $"{ctx}.{name} must be an integer");
        Require(val >= min && val <= max, $"{ctx}.{name} ({val}) out of range [{min}..{max}]");
        return val;
    }

    private static long GetRequiredLong(JsonElement obj, string name, string ctx, long min, long max)
    {
        long val = 0;
        Require(obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out val),
            $"{ctx}.{name} must be an integer");
        Require(val >= min && val <= max, $"{ctx}.{name} ({val}) out of range [{min}..{max}]");
        return val;
    }

    private static string GetRequiredString(JsonElement obj, string name, string ctx)
    {
        Require(obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String,
            $"{ctx}.{name} must be a string");
        return el.GetString()!;
    }

    private static string GetRequiredHex64(JsonElement obj, string name, string ctx)
    {
        string value = GetRequiredString(obj, name, ctx);
        Require(value.Length == 64 && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')),
            $"{ctx}.{name} must be 64 lowercase hex characters");
        return value;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void ValidatePaths(string input, string output, string assets)
    {
        string project = Normalize(ProjectSettings.GlobalizePath("res://"));
        Require(IsInside(output, assets) && !SamePath(output, assets), "native cutscene output must be a subdirectory under project Assets");
        Require(!IsInside(input, project), "cutscene package input must be outside src/Pal.Game");
        Require(!IsInside(output, input) && !IsInside(input, output), "cutscene package input and output must not overlap");
        PreparationPathSafety.CheckNoReparse(input, allowMissing: false);
        PreparationPathSafety.CheckTreeNoReparse(input);
        PreparationPathSafety.CheckNoReparse(output, allowMissing: true);
        Require(Directory.Exists(input), "cutscene package input directory does not exist");
    }

    private static void CheckOutput(string output)
    {
        Require(!File.Exists(output), "cutscene output path is an existing file");
        if (Directory.Exists(output))
        {
            Require(!Directory.EnumerateFileSystemEntries(output).Any(),
                "cutscene output directory must be new or empty; no overwrite is supported");
        }
    }

    private static void CreateOwnedDirectory(string directory, List<string> createdDirectories)
    {
        if (Directory.Exists(directory)) return;
        Directory.CreateDirectory(directory);
        createdDirectories.Add(directory);
    }

    private static Dictionary<string, string> SnapshotInput(string input)
    {
        var snap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            snap[Relative(input, path)] = Sha256Hex(File.ReadAllBytes(path));
        return snap;
    }

    private static void RequireInputUnchanged(string input, Dictionary<string, string> before)
    {
        var after = SnapshotInput(input);
        Require(before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out string? v) && v == kv.Value),
            "cutscene package input changed during preparation");
    }

    private static void RequireOutputPublished(string output, List<string> publishedFiles)
    {
        PreparationPathSafety.CheckTreeNoReparse(output);
        foreach (string file in publishedFiles)
            Require(File.Exists(file), "expected published cutscene file is missing: " + file);
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static bool IsInside(string child, string parent)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return child.Equals(parent, cmp) || child.StartsWith(parent + Path.DirectorySeparatorChar, cmp);
    }
    private static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
