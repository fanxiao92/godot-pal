using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pal.Game.Editor;

// Offline validator for Pal.Extract `extract-world` v1 bundles. Never used at runtime.
internal sealed class WorldImportBundle : IDisposable
{
    internal readonly string Root;
    internal JsonElement Manifest, WorldScenes, EventObjects, Objects, ObjectScripts, NewGameBaseline;
    internal readonly SortedDictionary<int, JsonElement> Palettes = new();
    internal readonly SortedDictionary<int, (JsonElement Map, JsonElement Tiles, string? PreviewPng)> Maps = new();
    internal readonly SortedDictionary<int, JsonElement> Sprites = new();
    internal readonly SortedDictionary<string, Image> Images = new(StringComparer.Ordinal);
    private readonly HashSet<string> artifacts = new(StringComparer.Ordinal);
    private readonly HashSet<string> dependencies = new(StringComparer.Ordinal);
    internal const int MaximumArtifactCount = 1_048_576;
    private static readonly string[] ArchiveNames = { "data.mkf", "gop.mkf", "map.mkf", "mgo.mkf", "pat.mkf", "sss.mkf" };

    internal WorldImportBundle(string root) { Root = root; }

    internal static int Int(JsonElement e, string field) => e.GetProperty(field).GetInt32();
    internal static string Text(JsonElement e, string field) => e.GetProperty(field).GetString() ?? throw new InvalidDataException(field + " must not be null");
    internal static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }

    internal string FilePath(string relative)
    {
        Require(!string.IsNullOrEmpty(relative) && !relative.Contains('\\') && !relative.Contains(':') && !relative.Any(char.IsControl), $"Invalid root-relative path: {relative}");
        var parts = relative.Split('/');
        Require(parts.All(p => p.Length > 0 && p != "." && p != ".." && p.TrimEnd(' ', '.') == p && p.IndexOfAny(Path.GetInvalidFileNameChars()) < 0), $"Invalid root-relative path: {relative}");
        string full = Path.GetFullPath(Path.Combine(Root, relative));
        Require(full.StartsWith(Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal), $"Path escapes package root: {relative}");
        return full;
    }

    private static bool IsHash(string text) => Regex.IsMatch(text, "^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal JsonElement Read(string path)
    {
        if (path != "manifest.json") { Require(artifacts.Contains(path), $"Unlisted dependency: {path}"); dependencies.Add(path); }
        var file = new FileInfo(FilePath(path));
        Require(file.Exists && file.Length <= 64 * 1024 * 1024, $"Missing or oversized JSON: {path}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file.FullName));
        CheckProperties(doc.RootElement);
        var data = doc.RootElement.Clone();
        Require(Int(data, "formatVersion") == 1, $"{path}: unsupported formatVersion (expected 1)");
        return data;
    }

    private static void CheckProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in value.EnumerateObject()) { Require(names.Add(p.Name), $"Duplicate JSON property: {p.Name}"); CheckProperties(p.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) CheckProperties(item);
    }

    internal void Validate()
    {
        Manifest = Read("manifest.json");
        Require(Text(Manifest, "command") == "extract-world", "manifest command must be extract-world");

        var entries = Manifest.GetProperty("artifacts").EnumerateArray().ToArray();
        Require(entries.Length is > 0 and <= MaximumArtifactCount, $"manifest artifact count is invalid ({entries.Length}; max {MaximumArtifactCount})");
        var paths = entries.Select(e => Text(e, "path")).ToArray();
        Require(paths.SequenceEqual(paths.Order(StringComparer.Ordinal)) && paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == paths.Length,
            "manifest artifacts must be unique and ordinal sorted");

        var identity = new StringBuilder();
        foreach (var entry in entries)
        {
            string path = Text(entry, "path"), hash = Text(entry, "sha256");
            Require(path != "manifest.json", "manifest cannot hash itself");
            string full = FilePath(path);
            long length = entry.GetProperty("byteLength").GetInt64();
            Require(length is >= 0 and <= 128 * 1024 * 1024 && IsHash(hash), $"{path}: invalid artifact identity");
            Require(File.Exists(full), $"{path}: missing artifact");
            Require(new FileInfo(full).Length == length, $"{path}: byteLength mismatch");
            Require(Hash(File.ReadAllBytes(full)) == hash, $"{path}: SHA-256 mismatch");
            artifacts.Add(path);
            identity.Append(path).Append('\t').Append(length.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(hash).Append('\n');
        }

        string bundleHash = Text(Manifest, "bundleSha256");
        Require(IsHash(bundleHash) && Hash(Encoding.UTF8.GetBytes(identity.ToString())) == bundleHash, "manifest bundleSha256 mismatch");

        var actual = Directory.GetFiles(Root, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(Root, p).Replace('\\', '/'))
            .Where(p => p != "manifest.json")
            .ToHashSet(StringComparer.Ordinal);
        Require(actual.SetEquals(artifacts), "manifest does not describe the complete package file set");

        var sources = Manifest.GetProperty("sources").EnumerateArray().ToArray();
        Require(sources.Select(s => Text(s, "name")).SequenceEqual(ArchiveNames), "manifest sources must identify the six M1 archives in ordinal order");
        foreach (var source in sources)
            Require(source.GetProperty("byteLength").GetInt64() >= 0 && IsHash(Text(source, "sha256")), "manifest source identity invalid");

        foreach (string path in artifacts.Where(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
            DecodePng(path);

        var parameters = Manifest.GetProperty("parameters");
        int defaultPaletteId = Int(parameters, "paletteId");
        string lighting = Text(parameters, "lighting");
        bool includePreview = parameters.GetProperty("includePreview").GetBoolean();
        Require(defaultPaletteId is >= 0 and <= 65535 && lighting is "day" or "night", "manifest parameters invalid");

        var resources = Manifest.GetProperty("resources");
        Require(Text(resources, "worldScenes") == "world-scenes.json", "manifest worldScenes entry invalid");
        Require(Text(resources, "eventObjects") == "event-object.json", "manifest eventObjects entry invalid");
        Require(Text(resources, "objects") == "object.json", "manifest objects entry invalid");
        Require(Text(resources, "objectScripts") == "object-scripts.json", "manifest objectScripts entry invalid");
        Require(Text(resources, "newGameBaseline") == "new-game-baseline.json", "manifest newGameBaseline entry invalid");

        WorldScenes = Read("world-scenes.json");
        EventObjects = Read("event-object.json");
        Objects = Read("object.json");
        ObjectScripts = Read("object-scripts.json");
        NewGameBaseline = Read("new-game-baseline.json");

        // 1. Palettes
        var paletteRefs = resources.GetProperty("palettes").EnumerateArray().ToArray();
        Require(paletteRefs.Length > 0, "world bundle requires at least one palette");
        foreach (var r in paletteRefs)
        {
            int pid = Int(r, "id");
            string path = $"palettes/{pid}.json";
            Require(pid is >= 0 and <= 65535 && Text(r, "path") == path, $"palette {pid}: invalid reference");
            var pal = Read(path);
            Require(Int(pal, "paletteId") == pid && Text(pal, "lighting") == lighting && Text(pal, "selectedLighting") is "day" or "night", $"palette {pid}: metadata mismatch");
            ValidateColors(pal.GetProperty("colors"), $"palette {pid}.colors");
            ValidateColors(pal.GetProperty("dayColors"), $"palette {pid}.dayColors");
            bool hasNight = pal.GetProperty("hasNightColors").GetBoolean();
            var nightEl = pal.GetProperty("nightColors");
            if (hasNight) ValidateColors(nightEl, $"palette {pid}.nightColors");
            else Require(nightEl.ValueKind == JsonValueKind.Null, $"palette {pid}: nightColors must be null when hasNightColors is false");
            Source(pal.GetProperty("source"), "pat.mkf", pid);
            Palettes.Add(pid, pal);
        }
        Require(Palettes.ContainsKey(defaultPaletteId), "default palette missing from palettes list");
        var renderColors = Palettes[defaultPaletteId].GetProperty("colors").EnumerateArray().ToArray();

        // 2. Maps + Tiles
        foreach (var r in resources.GetProperty("maps").EnumerateArray())
        {
            int mapId = Int(r, "id");
            string mapPath = $"maps/{mapId}/map.json";
            string tilesPath = $"maps/{mapId}/tiles.json";
            Require(mapId is > 0 and <= 65535 && Text(r, "map") == mapPath && Text(r, "tiles") == tilesPath, $"map {mapId}: invalid references");
            var map = Read(mapPath);
            var tiles = Read(tilesPath);
            Require(Int(map, "mapId") == mapId && Int(tiles, "mapId") == mapId, $"map {mapId}: ID mismatch");
            Source(map.GetProperty("source"), "map.mkf", mapId);
            Source(tiles.GetProperty("source"), "gop.mkf", mapId);
            var tileFrames = Frames(tiles, $"maps/{mapId}/tiles", renderColors);
            Require(Int(map, "width") == 64 && Int(map, "height") == 128 && Int(map, "halfRows") == 2
                && Int(map, "decodedByteLength") == 65536 && Text(map, "cellOrder") == "[y,x,h]", $"map {mapId}: dimensions/order invalid");
            var cells = map.GetProperty("cells").EnumerateArray().ToArray();
            Require(cells.Length == 16384, $"map {mapId}: requires 16384 cells");
            for (int i = 0; i < cells.Length; i++)
            {
                var c = cells[i];
                uint raw = c.GetProperty("raw").GetUInt32();
                int bottom = (int)((raw & 255) | ((raw >> 4) & 256));
                int top = (int)(((raw >> 16) & 255) | ((raw >> 20) & 256)) - 1;
                var t = c.GetProperty("topFrame");
                Require(Int(c, "y") == i / 128 && Int(c, "x") == i / 2 % 64 && Int(c, "h") == i % 2, $"map {mapId} cell {i}: coordinate/order mismatch");
                Require(Int(c, "bottomFrame") == bottom && (top < 0 ? t.ValueKind == JsonValueKind.Null : t.GetInt32() == top), $"map {mapId} cell {i}: raw frame mismatch");
                Require(tileFrames.Contains(bottom) && (top < 0 || tileFrames.Contains(top)), $"map {mapId} cell {i}: missing tile frame");
                Require(Int(c, "bottomHeight") == (int)((raw >> 8) & 15) && Int(c, "topHeight") == (int)((raw >> 24) & 15)
                    && c.GetProperty("blocked").GetBoolean() == ((raw & 0x2000) != 0), $"map {mapId} cell {i}: raw height/blocked mismatch");
            }
            string? previewPng = null;
            var previewEl = map.GetProperty("preview");
            if (includePreview)
            {
                previewPng = $"maps/{mapId}/preview.png";
                Require(previewEl.ValueKind == JsonValueKind.Object && Text(previewEl, "png") == previewPng
                    && Int(previewEl, "width") == 2048 && Int(previewEl, "height") == 2048, $"map {mapId}: preview metadata invalid");
                Png(previewPng, 2048, 2048);
            }
            else
            {
                Require(previewEl.ValueKind == JsonValueKind.Null, $"map {mapId}: preview must be null when includePreview is false");
            }
            Maps.Add(mapId, (map, tiles, previewPng));
        }

        // 3. Sprites
        foreach (var r in resources.GetProperty("sprites").EnumerateArray())
        {
            int spriteId = Int(r, "id");
            string path = $"sprites/{spriteId}.json";
            Require(spriteId is > 0 and <= 65535 && Text(r, "path") == path, $"sprite {spriteId}: invalid reference");
            var sprite = Read(path);
            Require(Int(sprite, "spriteId") == spriteId && Int(sprite, "decodedByteLength") is > 0 and <= 8 * 1024 * 1024, $"sprite {spriteId}: ID/length invalid");
            Source(sprite.GetProperty("source"), "mgo.mkf", spriteId);
            var frames = Frames(sprite, $"sprites/{spriteId}", renderColors);
            int count = Int(sprite, "frameCount");
            Require(count is > 0 and <= 4096 && Enumerable.Range(0, count).All(frames.Contains), $"sprite {spriteId}: nominal frames missing");
            Sprites.Add(spriteId, sprite);
        }

        // 4. Validate scene/object/baseline consistency
        int totalScenes = Int(WorldScenes, "totalSceneCount");
        var sceneRows = WorldScenes.GetProperty("scenes").EnumerateArray().ToArray();
        Require(totalScenes > 0 && sceneRows.Length == totalScenes, "world-scenes totalSceneCount mismatch");
        int totalEventObjects = EventObjects.GetProperty("records").GetArrayLength();
        foreach (var row in sceneRows)
        {
            int start = Int(row, "wEventObjectIndex"), end = Int(row, "nextEventObjectIndex");
            Require(start >= 0 && end >= start && end <= totalEventObjects, $"scene {Int(row, "sceneId")}: object range out of bounds");
            if (row.GetProperty("selected").GetBoolean())
            {
                int mapId = Int(row, "mapId");
                Require(mapId == 0 || Maps.ContainsKey(mapId), $"selected scene {Int(row, "sceneId")}: missing map {mapId}");
                foreach (var sid in row.GetProperty("spriteIds").EnumerateArray())
                    Require(Sprites.ContainsKey(sid.GetInt32()), $"selected scene {Int(row, "sceneId")}: missing sprite {sid.GetInt32()}");
            }
        }
        Require(NewGameBaseline.GetProperty("roles").GetArrayLength() == 6, "new-game-baseline requires 6 roles");
        Require(dependencies.SetEquals(artifacts), "world package has artifacts outside the complete static resource set");
    }

    private static void ValidateColors(JsonElement element, string context)
    {
        var colors = element.EnumerateArray().ToArray();
        Require(colors.Length == 256, $"{context}: requires 256 colors");
        foreach (var color in colors)
            foreach (string field in new[] { "r", "g", "b" })
                Require(Int(color, field) is >= 0 and <= 255, $"{context}: color component out of range");
    }

    private static void Source(JsonElement data, string archive, int chunk) =>
        Require(Text(data, "archive") == archive && Int(data, "chunk") == chunk, "resource source archive/chunk mismatch");

    private HashSet<int> Frames(JsonElement data, string prefix, JsonElement[] colors)
    {
        var result = new HashSet<int>();
        long totalPixels = 0;
        foreach (var frame in data.GetProperty("frames").EnumerateArray())
        {
            int id = Int(frame, "index"), w = Int(frame, "width"), h = Int(frame, "height");
            Require(id is >= 0 and <= 65535 && result.Add(id), prefix + ": duplicate/invalid frame index");
            Require(Int(frame, "sourceOffset") >= 0 && w > 0 && h > 0 && (long)w * h <= 16 * 1024 * 1024, prefix + ": invalid frame size/offset");
            totalPixels += (long)w * h;
            Require(totalPixels <= 16 * 1024 * 1024, prefix + ": frame pixel budget exceeded");
            byte[] indices = frame.GetProperty("indices").GetBytesFromBase64();
            byte[] alpha = frame.GetProperty("alpha").GetBytesFromBase64();
            Require(indices.Length == (long)w * h && alpha.Length == indices.Length, prefix + ": incomplete frame planes");
            string png = $"{prefix}/{id}.png";
            Require(Text(frame, "png") == png, prefix + ": invalid root-relative PNG reference");
            var image = Png(png, w, h);
            image.Convert(Image.Format.Rgba8);
            byte[] pixels = image.GetData();
            for (int i = 0; i < indices.Length; i++)
            {
                var color = colors[indices[i]];
                Require(pixels[i * 4] == Int(color, "r") && pixels[i * 4 + 1] == Int(color, "g")
                    && pixels[i * 4 + 2] == Int(color, "b") && pixels[i * 4 + 3] == alpha[i],
                    $"{png}: PNG RGBA disagrees with palette/indices/independent alpha at pixel {i}");
            }
        }
        Require(result.Count > 0, prefix + ": no frames");
        return result;
    }

    private void DecodePng(string path)
    {
        byte[] bytes = File.ReadAllBytes(FilePath(path));
        Require(bytes.Length >= 24 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), path + ": invalid PNG signature");
        int w = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)), h = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
        Require(w > 0 && h > 0 && (long)w * h <= 16 * 1024 * 1024, path + ": PNG dimensions exceed budget");
        var image = new Image();
        Require(image.LoadPngFromBuffer(bytes) == Error.Ok && !image.IsEmpty(), path + ": PNG decode failed");
        Images.Add(path, image);
    }

    private Image Png(string path, int width, int height)
    {
        Require(artifacts.Contains(path) && Images.ContainsKey(path), path + ": missing PNG");
        dependencies.Add(path);
        var image = Images[path];
        Require(image.GetWidth() == width && image.GetHeight() == height, path + ": PNG dimension mismatch");
        return image;
    }

    public void Dispose() { Images.Clear(); }
}
