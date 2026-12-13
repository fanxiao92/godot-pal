using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using static Pal.Extract.ExportSupport;

namespace Pal.Extract;

public sealed record WorldSceneSelection(bool IsAll, IReadOnlyList<int> ExplicitSceneIds);

public static class WorldBundleExporter
{
    private static readonly string[] RequiredNames = ["data.mkf", "gop.mkf", "map.mkf", "mgo.mkf", "pat.mkf", "sss.mkf"];
    private const int MaximumChunkBytes = 64 * 1024 * 1024;
    private const int ScriptRecordBytes = 8;
    private const int OpcodeSetPlayerSprite = 0x0065;
    private const int OpcodeSetPalette = 0x008B;
    private const int OpcodeSetFollower = 0x0098;
    private const int OpcodeChangeSceneMap = 0x0099;
    private const int OpcodeQuitGame = 0x00A0;
    private const int MaxPlayerRoles = 6;
    private const int MaxPlayerEquipments = 6;
    private const int MaxPlayerMagics = 32;
    private const int NumMagicElementals = 5;

    /// <summary>WIN95 PAL_TrademarkScreen (PAT 3) + PAL_SplashScreen (PAT 1) palette chunk indices.</summary>
    public static IReadOnlyList<int> IntroPaletteIds => Win95AssetBaseline.IntroPaletteIds;

    /// <summary>WIN95 PAL_EndingScreen palette chunk indices (EndingSequenceSession: 0, 4, 5, 8).</summary>
    public static IReadOnlyList<int> EndingPaletteIds => Win95AssetBaseline.EndingPaletteIds;

    public static bool TryParseSceneSelection(string value, out WorldSceneSelection selection)
    {
        selection = default!;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (string.Equals(value, "all", StringComparison.Ordinal))
        {
            selection = new WorldSceneSelection(true, []);
            return true;
        }
        string[] parts = value.Split(',');
        var ids = new List<int>(parts.Length);
        var seen = new HashSet<int>();
        foreach (string part in parts)
        {
            if (part.Length == 0 || !part.All(char.IsAsciiDigit)
                || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                || id <= 0 || !seen.Add(id))
                return false;
            ids.Add(id);
        }
        if (ids.Count == 0) return false;
        ids.Sort();
        selection = new WorldSceneSelection(false, ids);
        return true;
    }

    public static IReadOnlyList<int> CollectFollowerSpriteIds(byte[] scriptChunk)
    {
        ValidateScriptChunk(scriptChunk);
        var ids = new SortedSet<int>();
        for (int i = 0; i < scriptChunk.Length / ScriptRecordBytes; i++)
        {
            int offset = i * ScriptRecordBytes;
            if (Word(scriptChunk, offset) != OpcodeSetFollower) continue;
            int first = Word(scriptChunk, offset + 2);
            int second = Word(scriptChunk, offset + 4);
            if (first != 0) ids.Add(first);
            if (second != 0) ids.Add(second);
        }
        return [.. ids];
    }

    public static IReadOnlyList<int> CollectPlayerOverrideSpriteIds(byte[] scriptChunk)
    {
        ValidateScriptChunk(scriptChunk);
        var ids = new SortedSet<int>();
        for (int i = 0; i < scriptChunk.Length / ScriptRecordBytes; i++)
        {
            int offset = i * ScriptRecordBytes;
            if (Word(scriptChunk, offset) != OpcodeSetPlayerSprite) continue;
            int spriteNum = Word(scriptChunk, offset + 4);
            if (spriteNum != 0) ids.Add(spriteNum);
        }
        return [.. ids];
    }

    public static IReadOnlyList<int> CollectScriptPaletteIds(byte[] scriptChunk)
    {
        ValidateScriptChunk(scriptChunk);
        var ids = new SortedSet<int>();
        for (int i = 0; i < scriptChunk.Length / ScriptRecordBytes; i++)
        {
            int offset = i * ScriptRecordBytes;
            if (Word(scriptChunk, offset) != OpcodeSetPalette) continue;
            ids.Add(Word(scriptChunk, offset + 2));
        }
        return [.. ids];
    }

    public static IReadOnlyList<int> CollectDynamicMapIds(byte[] scriptChunk, IReadOnlySet<int>? selectedSceneIds = null)
    {
        ValidateScriptChunk(scriptChunk);
        var ids = new SortedSet<int>();
        for (int i = 0; i < scriptChunk.Length / ScriptRecordBytes; i++)
        {
            int offset = i * ScriptRecordBytes;
            if (Word(scriptChunk, offset) != OpcodeChangeSceneMap) continue;
            int sceneId = Word(scriptChunk, offset + 2);
            int mapNum = Word(scriptChunk, offset + 4);
            if (mapNum == 0) continue;
            if (selectedSceneIds is null || sceneId == 0 || selectedSceneIds.Contains(sceneId))
                ids.Add(mapNum);
        }
        return [.. ids];
    }

    public static bool HasEndingScript(byte[] scriptChunk)
    {
        ValidateScriptChunk(scriptChunk);
        for (int i = 0; i < scriptChunk.Length / ScriptRecordBytes; i++)
        {
            if (Word(scriptChunk, i * ScriptRecordBytes) == OpcodeQuitGame)
                return true;
        }
        return false;
    }

    public static void Export(
        string input,
        string output,
        WorldSceneSelection selection,
        int paletteId = 0,
        string lighting = "day",
        bool includePreview = true)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (paletteId < 0) throw new InvalidDataException("Palette ID must be non-negative.");
        if (lighting is not "day" and not "night") throw new InvalidDataException("Lighting must be 'day' or 'night'.");

        output = ExportPaths.Validate(input, output, RequiredNames);
        var archives = MkfArchive.OpenRequired(input, RequiredNames, 65536);
        string staging = Path.Combine(Path.GetTempPath(), $"pal-world-{Guid.NewGuid():N}");
        try
        {
            var byName = archives.ToDictionary(archive => archive.Name, StringComparer.Ordinal);
            MkfArchive dataArchive = byName["data.mkf"];
            MkfArchive gopArchive = byName["gop.mkf"];
            MkfArchive mapArchive = byName["map.mkf"];
            MkfArchive mgoArchive = byName["mgo.mkf"];
            MkfArchive patArchive = byName["pat.mkf"];
            MkfArchive sssArchive = byName["sss.mkf"];

            byte[] eventObjectsRaw = sssArchive.ReadChunk(0, MaximumChunkBytes);
            byte[] scenesRaw = sssArchive.ReadChunk(1, MaximumChunkBytes);
            byte[] objectsRaw = sssArchive.ReadChunk(ObjectUnionTable.Chunk, MaximumChunkBytes);
            byte[] scriptRaw = sssArchive.ReadChunk(ObjectUnionTable.ScriptEvidenceChunk, MaximumChunkBytes);
            byte[] storeRaw = dataArchive.ReadChunk(ObjectUnionTable.StoreEvidenceChunk, MaximumChunkBytes);
            byte[] enemyRaw = dataArchive.ReadChunk(ObjectUnionTable.EnemyEvidenceChunk, MaximumChunkBytes);
            byte[] enemyTeamRaw = dataArchive.ReadChunk(ObjectUnionTable.EnemyTeamEvidenceChunk, MaximumChunkBytes);
            byte[] playerRolesRaw = dataArchive.ReadChunk(ObjectUnionTable.PlayerRolesEvidenceChunk, MaximumChunkBytes);

            if (eventObjectsRaw.Length % 32 != 0)
                throw new InvalidDataException("sss.mkf: chunk 0: truncated 32-byte EVENTOBJECT record.");
            if (scenesRaw.Length % 8 != 0)
                throw new InvalidDataException("sss.mkf: chunk 1: truncated 8-byte SCENE record.");
            int totalSceneCount = scenesRaw.Length / 8 - 1;
            if (totalSceneCount < 1)
                throw new InvalidDataException("sss.mkf: chunk 1: requires at least one scene plus its ending boundary record.");
            if (playerRolesRaw.Length != 900)
                throw new InvalidDataException("data.mkf: chunk 3: PLAYERROLES requires exactly 900 bytes.");
            ValidateScriptChunk(scriptRaw);
            int scriptInstructionCount = scriptRaw.Length / ScriptRecordBytes;
            int totalEventObjects = eventObjectsRaw.Length / 32;

            int[] selectedSceneIds;
            if (selection.IsAll)
            {
                selectedSceneIds = Enumerable.Range(1, totalSceneCount).ToArray();
            }
            else
            {
                foreach (int sceneId in selection.ExplicitSceneIds)
                    if (sceneId < 1 || sceneId > totalSceneCount)
                        throw new InvalidDataException($"sss.mkf: chunk 1: scene {sceneId} or its next object boundary is outside the table.");
                selectedSceneIds = [.. selection.ExplicitSceneIds];
            }
            var selectedSet = selectedSceneIds.ToHashSet();

            // Decode and validate global data tables up front.
            JsonObject eventObjectDocument = DataTableSchema.DecodeTable(DataTables.EventObject, eventObjectsRaw);
            DataTableSchema.ValidateDocument(DataTables.EventObject, eventObjectDocument);

            ObjectViewEvidence viewEvidence = ObjectUnionTable.ReadViewEvidence(
                storeRaw, enemyRaw, enemyTeamRaw, playerRolesRaw, scriptRaw);
            JsonObject objectDocument = ObjectUnionTable.DecodeTable(objectsRaw, viewEvidence);
            ObjectUnionTable.ValidateDocument(objectsRaw.Length, objectDocument);
            JsonObject objectScriptsDocument = ObjectUnionTable.ExportScriptEntriesDocument(
                objectsRaw, viewEvidence, scriptInstructionCount);

            // Parse all EVENTOBJECT records once for sprite frame requirements.
            var allEventObjects = new SceneObject[totalEventObjects];
            for (int i = 0; i < totalEventObjects; i++)
            {
                int p = i * 32;
                allEventObjects[i] = new SceneObject(
                    i + 1, Signed(eventObjectsRaw, p), Word(eventObjectsRaw, p + 2), Word(eventObjectsRaw, p + 4),
                    Signed(eventObjectsRaw, p + 6), Word(eventObjectsRaw, p + 8), Word(eventObjectsRaw, p + 10),
                    Signed(eventObjectsRaw, p + 12), Word(eventObjectsRaw, p + 14), Word(eventObjectsRaw, p + 16),
                    Word(eventObjectsRaw, p + 18), Word(eventObjectsRaw, p + 20), Word(eventObjectsRaw, p + 22),
                    Word(eventObjectsRaw, p + 24), Word(eventObjectsRaw, p + 26), Word(eventObjectsRaw, p + 28),
                    Word(eventObjectsRaw, p + 30));
            }

            // Parse all SCENE metadata and gather deduplicated map/sprite requirements from selected scenes.
            var worldScenes = new List<WorldSceneRecord>(totalSceneCount);
            var uniqueMapIds = new SortedSet<int>();
            var uniqueSpriteIds = new SortedSet<int>();
            var selectedFramesBySprite = new Dictionary<int, HashSet<int>>();

            for (int sceneId = 1; sceneId <= totalSceneCount; sceneId++)
            {
                int offset = (sceneId - 1) * 8;
                int mapId = Word(scenesRaw, offset);
                int scriptOnEnter = Word(scenesRaw, offset + 2);
                int scriptOnTeleport = Word(scenesRaw, offset + 4);
                int start = Word(scenesRaw, offset + 6);
                int end = Word(scenesRaw, offset + 14);
                if (start > end || end > totalEventObjects)
                    throw new InvalidDataException($"sss.mkf: chunk 1: scene {sceneId} object range is outside chunk 0 or reversed.");

                var sceneSpriteIds = new SortedSet<int>();
                bool isSelected = selectedSet.Contains(sceneId);
                for (int objIdx = start; objIdx < end; objIdx++)
                {
                    SceneObject obj = allEventObjects[objIdx];
                    if (obj.wSpriteNum == 0) continue;
                    sceneSpriteIds.Add(obj.wSpriteNum);
                    if (isSelected)
                    {
                        uniqueSpriteIds.Add(obj.wSpriteNum);
                        if (!selectedFramesBySprite.TryGetValue(obj.wSpriteNum, out var frames))
                        {
                            frames = new HashSet<int>();
                            selectedFramesBySprite[obj.wSpriteNum] = frames;
                        }
                        if (obj.InitialFrameIndex is int frameIndex) frames.Add(frameIndex);
                    }
                }
                if (isSelected && mapId > 0) uniqueMapIds.Add(mapId);

                worldScenes.Add(new WorldSceneRecord(
                    sceneId, mapId, scriptOnEnter, scriptOnTeleport, start, end, isSelected, [.. sceneSpriteIds]));
            }

            // All 6 party role walk sprites + follower walk sprites.
            var partyRoleSprites = new List<PartyRoleSpriteManifest>(MaxPlayerRoles);
            for (int roleId = 0; roleId < MaxPlayerRoles; roleId++)
            {
                int spriteNum = Word(playerRolesRaw, (12 + roleId) * 2);
                int nameWord = Word(playerRolesRaw, (18 + roleId) * 2);
                int walkFrames = Word(playerRolesRaw, (384 + roleId) * 2);
                if (spriteNum != 0) uniqueSpriteIds.Add(spriteNum);
                partyRoleSprites.Add(new PartyRoleSpriteManifest(
                    roleId, nameWord, spriteNum, walkFrames, SpriteReference(spriteNum)));
            }

            IReadOnlyList<int> followerSpriteIds = CollectFollowerSpriteIds(scriptRaw);
            var followerSprites = new List<FollowerSpriteManifest>(followerSpriteIds.Count);
            foreach (int spriteNum in followerSpriteIds)
            {
                uniqueSpriteIds.Add(spriteNum);
                followerSprites.Add(new FollowerSpriteManifest(spriteNum, SpriteReference(spriteNum)!));
            }

            foreach (int spriteNum in CollectPlayerOverrideSpriteIds(scriptRaw))
                uniqueSpriteIds.Add(spriteNum);

            // Dynamic maps from 0x0099 (changeSceneMap) script instructions.
            IReadOnlySet<int>? mapSceneFilter = selection.IsAll ? null : selectedSet;
            foreach (int mapId in CollectDynamicMapIds(scriptRaw, mapSceneFilter))
                uniqueMapIds.Add(mapId);

            // Deduplicated palettes: requested palette + any 0x008B setPalette references
            // + WIN95 intro palettes (PAT 1, PAT 3) + WIN95 ending palettes (PAT 0, 4, 5, 8).
            // When 0x00A0 (quitGame / WIN95 ending) is present in SSS.MKF, both intro and ending palettes are required (missing chunks fail).
            // Otherwise, any non-empty intro palette chunk present in pat.mkf is always included (covering default & full scopes),
            // and in --scenes all exports any non-empty ending palette chunk present in pat.mkf is also included.
            var uniquePaletteIds = new SortedSet<int> { paletteId };
            foreach (int pid in CollectScriptPaletteIds(scriptRaw)) uniquePaletteIds.Add(pid);
            if (HasEndingScript(scriptRaw))
            {
                foreach (int pid in IntroPaletteIds) uniquePaletteIds.Add(pid);
                foreach (int pid in EndingPaletteIds) uniquePaletteIds.Add(pid);
            }
            else
            {
                foreach (int pid in IntroPaletteIds)
                    if (pid < patArchive.Chunks.Count && patArchive.Chunks[pid].ByteLength > 0)
                        uniquePaletteIds.Add(pid);
                if (selection.IsAll)
                {
                    foreach (int pid in EndingPaletteIds)
                        if (pid < patArchive.Chunks.Count && patArchive.Chunks[pid].ByteLength > 0)
                            uniquePaletteIds.Add(pid);
                }
            }

            var decodedPalettes = new SortedDictionary<int, (DecodedPalette Active, DecodedPalette Day, DecodedPalette? Night)>();
            foreach (int pid in uniquePaletteIds)
            {
                var entry = DecodeResource("pat.mkf", pid, () =>
                {
                    byte[] raw = patArchive.ReadChunk(pid, 1536);
                    var day = PaletteDecoder.Decode(raw, night: false);
                    DecodedPalette? night = raw.Length == 1536 ? PaletteDecoder.Decode(raw, night: true) : null;
                    var active = lighting == "night" && night is not null ? night : day;
                    return (active, day, night);
                });
                decodedPalettes.Add(pid, entry);
            }
            DecodedPalette renderPalette = decodedPalettes[paletteId].Active;

            // Decode each unique mapId once.
            var decodedMaps = new SortedDictionary<int, DecodedWorldMap>();
            foreach (int mapId in uniqueMapIds)
            {
                byte[] rawMap = DecodeResource("map.mkf", mapId,
                    () => Yj2Decoder.Decode(mapArchive.ReadChunk(mapId, 8 * 1024 * 1024), 65536));
                if (rawMap.Length != 65536)
                    throw new InvalidDataException($"map.mkf: chunk {mapId}: map dimensions require exactly 65536 decoded bytes.");
                var cells = new MapCell[16384];
                for (int i = 0; i < cells.Length; i++)
                {
                    uint d = BinaryPrimitives.ReadUInt32LittleEndian(rawMap.AsSpan(i * 4));
                    int top = (int)(((d >> 16) & 255) | ((d >> 20) & 256)) - 1;
                    cells[i] = new MapCell(i / 128, i / 2 % 64, i % 2, d,
                        (int)((d & 255) | ((d >> 4) & 256)), top < 0 ? null : top,
                        (int)((d >> 8) & 15), (int)((d >> 24) & 15), (d & 0x2000) != 0);
                }
                byte[] tileSprite = gopArchive.ReadChunk(mapId, 8 * 1024 * 1024);
                SortedDictionary<int, IndexedImage> frames = DecodeResource("gop.mkf", mapId,
                    () => MapExporter.DecodeTiles(tileSprite, cells, allowTrailingData: true));
                IndexedImage? preview = includePreview ? MapExporter.RenderPreview(cells, frames) : null;
                decodedMaps.Add(mapId, new DecodedWorldMap(mapId, rawMap.Length, cells, frames, preview));
            }

            // Decode each unique spriteId once.
            var decodedSprites = new SortedDictionary<int, SceneSprite>();
            foreach (int spriteId in uniqueSpriteIds)
            {
                SceneSprite sprite = DecodeResource("mgo.mkf", spriteId, () =>
                {
                    byte[] raw = Yj2Decoder.Decode(mgoArchive.ReadChunk(spriteId, 8 * 1024 * 1024), 8 * 1024 * 1024);
                    int count = SpriteDecoder.GetFrameCount(raw, strictOffsets: false);
                    if (count is < 1 or > 4096)
                        throw new InvalidDataException("Sprite frame count is empty or exceeds the resource limit.");
                    IEnumerable<int> selected = selectedFramesBySprite.TryGetValue(spriteId, out var extra) ? extra : [];
                    var indices = Enumerable.Range(0, count).Concat(selected).Distinct().Order();
                    int remainingPixels = IndexedImage.MaxPixels;
                    var frames = new List<IndexedImage>();
                    foreach (int index in indices)
                    {
                        var frame = DecodeResource("frame", index, () =>
                            SpriteDecoder.TryDecodeFrame(raw, index, out var decoded, remainingPixels, allowTrailingData: true) ? decoded : null);
                        if (frame is null) continue;
                        remainingPixels -= frame.Pixels.Length;
                        frames.Add(frame);
                    }
                    if (frames.Count == 0)
                        throw new InvalidDataException("Sprite contains no decodable frames.");
                    return new SceneSprite(spriteId, raw.Length, count, frames);
                });
                decodedSprites.Add(spriteId, sprite);
            }

            // Write all outputs to staging.
            Directory.CreateDirectory(staging);

            // 1. Palettes
            Directory.CreateDirectory(Path.Combine(staging, "palettes"));
            var paletteRefs = new List<object>(decodedPalettes.Count);
            foreach (var (pid, (active, day, night)) in decodedPalettes)
            {
                string path = $"palettes/{pid}.json";
                WriteJson(staging, path, new
                {
                    formatVersion = 1,
                    paletteId = pid,
                    lighting,
                    selectedLighting = active.UsesNightColors ? "night" : "day",
                    hasNightColors = night is not null,
                    colors = active.Colors,
                    dayColors = day.Colors,
                    nightColors = night?.Colors,
                    source = new { archive = "pat.mkf", chunk = pid, componentConversion = "six-bit << 2" },
                });
                paletteRefs.Add(new { id = pid, path });
            }

            // 2. Maps + Tiles
            var mapRefs = new List<object>(decodedMaps.Count);
            foreach (var (mapId, map) in decodedMaps)
            {
                string mapDir = Path.Combine(staging, "maps", $"{mapId}");
                string tilesDir = Path.Combine(mapDir, "tiles");
                Directory.CreateDirectory(tilesDir);
                foreach (var frame in map.Frames.Values)
                    File.WriteAllBytes(Path.Combine(tilesDir, $"{frame.FrameIndex}.png"), PngWriter.Encode(frame, renderPalette.Colors));
                string? previewPath = null;
                if (map.Preview is not null)
                {
                    previewPath = $"maps/{mapId}/preview.png";
                    File.WriteAllBytes(Path.Combine(mapDir, "preview.png"), PngWriter.Encode(map.Preview, renderPalette.Colors));
                }
                WriteJson(staging, $"maps/{mapId}/tiles.json", new
                {
                    formatVersion = 1,
                    mapId,
                    source = new { archive = "gop.mkf", chunk = mapId, encoding = "raw sprite/RLE" },
                    frames = map.Frames.Values.Select(frame => new
                    {
                        index = frame.FrameIndex,
                        frame.SourceOffset,
                        frame.Width,
                        frame.Height,
                        png = $"maps/{mapId}/tiles/{frame.FrameIndex}.png",
                        indices = frame.Pixels,
                        frame.Alpha,
                    }),
                });
                WriteJson(staging, $"maps/{mapId}/map.json", new
                {
                    formatVersion = 1,
                    mapId,
                    width = 64,
                    height = 128,
                    halfRows = 2,
                    cellOrder = "[y,x,h]",
                    decodedByteLength = map.DecodedByteLength,
                    source = new { archive = "map.mkf", chunk = mapId, encoding = "Windows YJ2" },
                    preview = previewPath is null ? null : new
                    {
                        png = previewPath,
                        originX = 0,
                        originY = 0,
                        width = 2048,
                        height = 2048,
                    },
                    cells = map.Cells,
                });
                mapRefs.Add(new
                {
                    id = mapId,
                    map = $"maps/{mapId}/map.json",
                    tiles = $"maps/{mapId}/tiles.json",
                    preview = previewPath,
                });
            }

            // 3. Sprites
            var spriteRefs = new List<object>(decodedSprites.Count);
            foreach (var (spriteId, sprite) in decodedSprites)
            {
                string spriteDir = Path.Combine(staging, "sprites", $"{spriteId}");
                Directory.CreateDirectory(spriteDir);
                foreach (var frame in sprite.Frames)
                    File.WriteAllBytes(Path.Combine(spriteDir, $"{frame.FrameIndex}.png"), PngWriter.Encode(frame, renderPalette.Colors));
                WriteJson(staging, $"sprites/{spriteId}.json", new
                {
                    formatVersion = 1,
                    spriteId,
                    source = new { archive = "mgo.mkf", chunk = spriteId, encoding = "Windows YJ2" },
                    decodedByteLength = sprite.DecodedByteLength,
                    frameCount = sprite.FrameCount,
                    frames = sprite.Frames.Select(frame => new
                    {
                        index = frame.FrameIndex,
                        frame.SourceOffset,
                        frame.Width,
                        frame.Height,
                        png = $"sprites/{spriteId}/{frame.FrameIndex}.png",
                        indices = frame.Pixels,
                        frame.Alpha,
                    }),
                });
                spriteRefs.Add(new { id = spriteId, path = $"sprites/{spriteId}.json" });
            }

            // 4. World metadata, full event-object table, object union + script entries, and new-game baseline.
            WriteJson(staging, "world-scenes.json", new
            {
                formatVersion = 1,
                totalSceneCount,
                selectedSceneIds,
                scenes = worldScenes,
                partyRoleSprites,
                followerSprites,
                uniqueMapIds = uniqueMapIds.ToArray(),
                uniqueSpriteIds = uniqueSpriteIds.ToArray(),
                uniquePaletteIds = uniquePaletteIds.ToArray(),
            });
            WriteJson(staging, "event-object.json", eventObjectDocument);
            WriteJson(staging, "object.json", objectDocument);
            WriteJson(staging, "object-scripts.json", objectScriptsDocument);
            WriteJson(staging, "new-game-baseline.json", BuildNewGameBaseline(playerRolesRaw, partyRoleSprites, followerSprites));

            // 5. Compute deterministic artifact identities and manifest.
            var artifacts = Directory.GetFiles(staging, "*", SearchOption.AllDirectories)
                .Select(path => new ArtifactIdentity(
                    Path.GetRelativePath(staging, path).Replace('\\', '/'),
                    new FileInfo(path).Length,
                    HashFile(path)))
                .OrderBy(artifact => artifact.Path, StringComparer.Ordinal)
                .ToArray();
            string identity = string.Concat(artifacts.Select(artifact => FormattableString.Invariant(
                $"{artifact.Path}\t{artifact.ByteLength}\t{artifact.Sha256}\n")));
            var manifest = new
            {
                formatVersion = 1,
                command = "extract-world",
                parameters = new
                {
                    scenes = selection.IsAll ? "all" : string.Join(",", selectedSceneIds),
                    selectedSceneIds,
                    paletteId,
                    lighting,
                    includePreview,
                },
                sources = archives.Select(archive => new { name = archive.Name, archive.ByteLength, archive.Sha256 }),
                deduplication = new
                {
                    sceneCount = selectedSceneIds.Length,
                    uniqueMapIds = uniqueMapIds.ToArray(),
                    uniqueSpriteIds = uniqueSpriteIds.ToArray(),
                    uniquePaletteIds = uniquePaletteIds.ToArray(),
                },
                resources = new
                {
                    worldScenes = "world-scenes.json",
                    eventObjects = "event-object.json",
                    objects = "object.json",
                    objectScripts = "object-scripts.json",
                    newGameBaseline = "new-game-baseline.json",
                    maps = mapRefs,
                    sprites = spriteRefs,
                    palettes = paletteRefs,
                },
                artifacts,
                bundleSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),
            };
            WriteJson(staging, "manifest.json", manifest);

            // Detect source changes before publishing.
            var after = MkfArchive.OpenRequired(input, RequiredNames, 65536);
            try
            {
                if (!archives.Select(a => (a.Name, a.ByteLength, a.Sha256))
                    .SequenceEqual(after.Select(a => (a.Name, a.ByteLength, a.Sha256))))
                    throw new InvalidDataException("Input archives changed during export.");
            }
            finally { foreach (var archive in after) archive.Dispose(); }

            ExportPaths.Validate(input, output, RequiredNames);
            Directory.CreateDirectory(output);
            foreach (var artifact in artifacts)
            {
                string target = Path.Combine(output, artifact.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(staging, artifact.Path), target, overwrite: false);
            }
            // Publish manifest last so partial copies are never advertised as complete.
            File.Copy(Path.Combine(staging, "manifest.json"), Path.Combine(output, "manifest.json"), overwrite: false);
        }
        finally
        {
            foreach (var archive in archives) archive.Dispose();
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static object BuildNewGameBaseline(
        byte[] playerRolesRaw,
        List<PartyRoleSpriteManifest> partyRoleSprites,
        List<FollowerSpriteManifest> followerSprites)
    {
        var roles = new object[MaxPlayerRoles];
        for (int roleId = 0; roleId < MaxPlayerRoles; roleId++)
        {
            int level = RoleWord(playerRolesRaw, 6, roleId);
            var equipment = new int[MaxPlayerEquipments];
            for (int slot = 0; slot < MaxPlayerEquipments; slot++)
                equipment[slot] = RoleWord(playerRolesRaw, 11 + slot, roleId);
            var elementalResistance = new int[NumMagicElementals];
            for (int elem = 0; elem < NumMagicElementals; elem++)
                elementalResistance[elem] = RoleWord(playerRolesRaw, 23 + elem, roleId);
            var magic = new int[MaxPlayerMagics];
            for (int slot = 0; slot < MaxPlayerMagics; slot++)
                magic[slot] = RoleWord(playerRolesRaw, 32 + slot, roleId);
            object Track() => new { exp = 0, level, count = 0 };
            roles[roleId] = new
            {
                roleId,
                avatar = RoleWord(playerRolesRaw, 0, roleId),
                battleSprite = RoleWord(playerRolesRaw, 1, roleId),
                spriteNum = RoleWord(playerRolesRaw, 2, roleId),
                nameWord = RoleWord(playerRolesRaw, 3, roleId),
                attackAll = RoleWord(playerRolesRaw, 4, roleId),
                level,
                maxHp = RoleWord(playerRolesRaw, 7, roleId),
                maxMp = RoleWord(playerRolesRaw, 8, roleId),
                hp = RoleWord(playerRolesRaw, 9, roleId),
                mp = RoleWord(playerRolesRaw, 10, roleId),
                equipment,
                attackStrength = RoleWord(playerRolesRaw, 17, roleId),
                magicStrength = RoleWord(playerRolesRaw, 18, roleId),
                defense = RoleWord(playerRolesRaw, 19, roleId),
                dexterity = RoleWord(playerRolesRaw, 20, roleId),
                fleeRate = RoleWord(playerRolesRaw, 21, roleId),
                poisonResistance = RoleWord(playerRolesRaw, 22, roleId),
                elementalResistance,
                coveredBy = RoleWord(playerRolesRaw, 31, roleId),
                magic,
                walkFrames = RoleWord(playerRolesRaw, 64, roleId),
                cooperativeMagic = RoleWord(playerRolesRaw, 65, roleId),
                experienceTracks = new
                {
                    primary = Track(),
                    health = Track(),
                    magic = Track(),
                    attack = Track(),
                    magicPower = Track(),
                    defense = Track(),
                    dexterity = Track(),
                    flee = Track(),
                },
            };
        }

        return new
        {
            formatVersion = 1,
            profile = "faithful",
            initialState = new
            {
                sceneId = 1,
                enteringScene = true,
                viewportX = 0,
                viewportY = 0,
                partyOffsetX = 160,
                partyOffsetY = 112,
                layer = 0,
                partyDirection = 0,
                cash = 0,
                musicId = 0,
                paletteId = 0,
                nightPalette = false,
                collectValue = 0,
                chaseRange = 1,
                chaseSpeedChangeCycles = 0,
                battleMusicId = 0,
                battleFieldId = 0,
                screenWave = 0,
                maxPartyMemberIndex = 0,
                partyRoleIds = new[] { 0 },
                followerCount = 0,
                followers = Array.Empty<int>(),
                trail = Enumerable.Range(0, 5).Select(_ => new { x = 0, y = 0, direction = 0 }).ToArray(),
            },
            roles,
            partyRoleSprites,
            followerSprites,
        };
    }

    private static void ValidateScriptChunk(byte[] scriptChunk)
    {
        if (scriptChunk.Length % ScriptRecordBytes != 0)
            throw new InvalidDataException($"sss.mkf: chunk 4: byte length {scriptChunk.Length} is not a multiple of {ScriptRecordBytes} bytes.");
    }

    private static int RoleWord(byte[] playerRolesRaw, int row, int roleId) =>
        Word(playerRolesRaw, (row * MaxPlayerRoles + roleId) * 2);

    private static string? SpriteReference(int id) => id == 0 ? null : $"sprites/{id}.json";

    private static ushort Word(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));
    private static short Signed(byte[] bytes, int offset) => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset));

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private sealed record WorldSceneRecord(
        int SceneId,
        int MapId,
        int wScriptOnEnter,
        int wScriptOnTeleport,
        int wEventObjectIndex,
        int NextEventObjectIndex,
        bool Selected,
        int[] SpriteIds);

    private sealed record PartyRoleSpriteManifest(int RoleId, int NameWord, int wSpriteNum, int WalkFrames, string? Sprite);
    private sealed record FollowerSpriteManifest(int wSpriteNum, string Sprite);
    private sealed record DecodedWorldMap(int MapId, int DecodedByteLength, MapCell[] Cells, SortedDictionary<int, IndexedImage> Frames, IndexedImage? Preview);
    private sealed record ArtifactIdentity(string Path, long ByteLength, string Sha256);

    internal static string? SpriteReferencePublic(int id) => SpriteReference(id);
}

internal sealed record SceneSprite(int Id, int DecodedByteLength, int FrameCount, List<IndexedImage> Frames);

internal sealed record SceneObject(int Id, short sVanishTime, ushort x, ushort y, short sLayer,
    ushort wTriggerScript, ushort wAutoScript, short sState, ushort wTriggerMode, ushort wSpriteNum,
    ushort nSpriteFrames, ushort wDirection, ushort wCurrentFrameNum, ushort nScriptIdleFrame,
    ushort wSpritePtrOffset, ushort nSpriteFramesAuto, ushort wScriptIdleFrameCountAuto)
{
    public string? Sprite => WorldBundleExporter.SpriteReferencePublic(wSpriteNum);
    public int? InitialFrameIndex => wSpriteNum == 0 ? null : wDirection * nSpriteFrames +
        (nSpriteFrames == 3 ? wCurrentFrameNum switch { 2 => 0, 3 => 2, _ => wCurrentFrameNum } : wCurrentFrameNum);
    public bool InitiallyVisible => wSpriteNum != 0 && sState > 0 && sVanishTime <= 0;
}
