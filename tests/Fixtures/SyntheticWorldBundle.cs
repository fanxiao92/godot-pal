using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pal.TestFixtures;

// Public, copyright-free 3-scene interconnected synthetic world fixture matching
// Pal.Extract `extract-world` v1 output schema (no MKF, no copyrighted data).
// Topology:
// - Scene 1 (Start Room): mapId=1, onEnter=1, onTeleport=2, objects [0..2) -> sprites 10, 11
// - Scene 2 (Town Square): mapId=1 (shared map!), onEnter=3, onTeleport=0, objects [2..3) -> sprite 10 (shared sprite!)
// - Scene 3 (Cave): mapId=2 (distinct map), onEnter=0, onTeleport=4, objects [3..4) -> sprite 12
// - Party roles 0..5 use walk sprites 1..6; followers use sprites 20, 21
// - Palettes: 0 (day+night), 1 (day-only)
public static class SyntheticWorldBundle
{
    public static readonly int[] SelectedSceneIds = [1, 2, 3];
    public static readonly int[] UniqueMapIds = [1, 2];
    public static readonly int[] UniqueSpriteIds = [1, 2, 3, 4, 5, 6, 10, 11, 12, 20, 21];
    public static readonly int[] UniquePaletteIds = [0, 1];

    public static void Write(string root, bool includePreview = false, string lighting = "day")
    {
        Directory.CreateDirectory(root);

        // 1. Palettes (0: day+night, 1: day-only)
        var day0 = Enumerable.Range(0, 256).Select(i => new { r = (byte)((i * 40) & 255), g = (byte)20, b = (byte)80 }).ToArray();
        var night0 = Enumerable.Range(0, 256).Select(i => new { r = (byte)((i * 20) & 255), g = (byte)10, b = (byte)40 }).ToArray();
        var day1 = Enumerable.Range(0, 256).Select(i => new { r = (byte)((i * 12) & 255), g = (byte)60, b = (byte)30 }).ToArray();
        var renderColors = lighting == "night" ? night0 : day0;

        WriteJson(root, "palettes/0.json", new
        {
            formatVersion = 1,
            paletteId = 0,
            lighting,
            selectedLighting = lighting == "night" ? "night" : "day",
            hasNightColors = true,
            colors = lighting == "night" ? night0 : day0,
            dayColors = day0,
            nightColors = night0,
            source = new { archive = "pat.mkf", chunk = 0, componentConversion = "six-bit << 2" },
        });
        WriteJson(root, "palettes/1.json", new
        {
            formatVersion = 1,
            paletteId = 1,
            lighting,
            selectedLighting = "day",
            hasNightColors = false,
            colors = day1,
            dayColors = day1,
            nightColors = (object?)null,
            source = new { archive = "pat.mkf", chunk = 1, componentConversion = "six-bit << 2" },
        });

        object Frame(string prefix, int index, int width = 2, int height = 2)
        {
            byte[] indices = width == 2 ? [0, 1, 0, 2] : [1];
            byte[] alpha = width == 2 ? [255, 255, 0, 255] : [255];
            string png = $"{prefix}/{index}.png";
            byte[] rgba = new byte[width * height * 4];
            for (int i = 0; i < indices.Length; i++)
            {
                var c = renderColors[indices[i]];
                rgba[i * 4] = c.r;
                rgba[i * 4 + 1] = c.g;
                rgba[i * 4 + 2] = c.b;
                rgba[i * 4 + 3] = alpha[i];
            }
            WritePng(Path.Combine(root, png), width, height, rgba);
            return new { index, sourceOffset = 4 + index * 12, width, height, png, indices, alpha };
        }

        // 2. Maps (1 and 2) + Tiles
        foreach (int mapId in UniqueMapIds)
        {
            WriteJson(root, $"maps/{mapId}/tiles.json", new
            {
                formatVersion = 1,
                mapId,
                source = new { archive = "gop.mkf", chunk = mapId, encoding = "raw sprite/RLE" },
                frames = new[] { Frame($"maps/{mapId}/tiles", 0), Frame($"maps/{mapId}/tiles", 1, 1, 1) },
            });

            string? previewPath = null;
            if (includePreview)
            {
                previewPath = $"maps/{mapId}/preview.png";
                WritePng(Path.Combine(root, previewPath), 2048, 2048, new byte[2048 * 2048 * 4]);
            }

            WriteJson(root, $"maps/{mapId}/map.json", new
            {
                formatVersion = 1,
                mapId,
                width = 64,
                height = 128,
                halfRows = 2,
                cellOrder = "[y,x,h]",
                decodedByteLength = 65536,
                source = new { archive = "map.mkf", chunk = mapId, encoding = "Windows YJ2" },
                preview = previewPath is null ? null : new { png = previewPath, originX = 0, originY = 0, width = 2048, height = 2048 },
                cells = Enumerable.Range(0, 16384).Select(i =>
                {
                    int y = i / 128, x = i / 2 % 64, h = i % 2;
                    (uint Raw, int Bottom, int? Top, int BottomHeight, int TopHeight, bool Blocked) cell = (mapId, y, x, h) switch
                    {
                        (1, 0, 0, 0) => (0x03022500u, 0, 1, 5, 3, true),
                        (1, 1, 3, 0) => (0x07012401u, 1, 0, 4, 7, true),
                        (1, 127, 63, 1) => (0x83022500u, 0, 1, 5, 3, true),
                        (2, 3, 1, 1) => (0x02020900u, 0, 1, 9, 2, false),
                        (2, 5, 7, 1) => (0x00000c01u, 1, null, 12, 0, false),
                        _ => (0u, 0, null, 0, 0, false),
                    };
                    return new
                    {
                        y, x, h,
                        raw = cell.Raw,
                        bottomFrame = cell.Bottom,
                        topFrame = cell.Top,
                        bottomHeight = cell.BottomHeight,
                        topHeight = cell.TopHeight,
                        blocked = cell.Blocked,
                    };
                }),
            });
        }

        // 3. Deduplicated Sprites
        foreach (int spriteId in UniqueSpriteIds)
        {
            WriteJson(root, $"sprites/{spriteId}.json", new
            {
                formatVersion = 1,
                spriteId,
                source = new { archive = "mgo.mkf", chunk = spriteId, encoding = "Windows YJ2" },
                decodedByteLength = 64,
                frameCount = 2,
                frames = new[] { Frame($"sprites/{spriteId}", 0), Frame($"sprites/{spriteId}", 1) },
            });
        }

        // 4. World metadata + tables
        var partyRoleSprites = Enumerable.Range(0, 6)
            .Select(roleId => new { roleId, nameWord = 0, wSpriteNum = roleId + 1, walkFrames = 3, sprite = $"sprites/{roleId + 1}.json" })
            .ToArray();
        var followerSprites = new[]
        {
            new { wSpriteNum = 20, sprite = "sprites/20.json" },
            new { wSpriteNum = 21, sprite = "sprites/21.json" },
        };

        WriteJson(root, "world-scenes.json", new
        {
            formatVersion = 1,
            totalSceneCount = 3,
            selectedSceneIds = SelectedSceneIds,
            scenes = new[]
            {
                new { sceneId = 1, mapId = 1, wScriptOnEnter = 1, wScriptOnTeleport = 2, wEventObjectIndex = 0, nextEventObjectIndex = 2, selected = true, spriteIds = new[] { 10, 11 } },
                new { sceneId = 2, mapId = 1, wScriptOnEnter = 3, wScriptOnTeleport = 0, wEventObjectIndex = 2, nextEventObjectIndex = 3, selected = true, spriteIds = new[] { 10 } },
                new { sceneId = 3, mapId = 2, wScriptOnEnter = 0, wScriptOnTeleport = 4, wEventObjectIndex = 3, nextEventObjectIndex = 4, selected = true, spriteIds = new[] { 12 } },
            },
            partyRoleSprites,
            followerSprites,
            uniqueMapIds = UniqueMapIds,
            uniqueSpriteIds = UniqueSpriteIds,
            uniquePaletteIds = UniquePaletteIds,
        });

        WriteJson(root, "event-object.json", new
        {
            formatVersion = 1,
            profile = "faithful",
            fileId = "event-object",
            records = new[]
            {
                new { vanishTime = 0, x = 160, y = 128, layer = 0, triggerScript = 1, autoScript = 0, state = 1, triggerMode = 1, spriteNum = 10, spriteFrames = 1, direction = 0, currentFrameNum = 0, scriptIdleFrame = 0, spritePtrOffset = 0, spriteFramesAuto = 0, scriptIdleFrameCountAuto = 0 },
                new { vanishTime = 0, x = 224, y = 160, layer = 0, triggerScript = 2, autoScript = 0, state = 2, triggerMode = 4, spriteNum = 11, spriteFrames = 1, direction = 1, currentFrameNum = 0, scriptIdleFrame = 0, spritePtrOffset = 0, spriteFramesAuto = 0, scriptIdleFrameCountAuto = 0 },
                new { vanishTime = 0, x = 192, y = 144, layer = 0, triggerScript = 3, autoScript = 0, state = 1, triggerMode = 1, spriteNum = 10, spriteFrames = 1, direction = 0, currentFrameNum = 0, scriptIdleFrame = 0, spritePtrOffset = 0, spriteFramesAuto = 0, scriptIdleFrameCountAuto = 0 },
                new { vanishTime = -3, x = 256, y = 192, layer = -1, triggerScript = 4, autoScript = 0, state = 0, triggerMode = 4, spriteNum = 12, spriteFrames = 1, direction = 0, currentFrameNum = 0, scriptIdleFrame = 0, spritePtrOffset = 0, spriteFramesAuto = 0, scriptIdleFrameCountAuto = 0 },
            },
        });

        WriteJson(root, "object.json", new
        {
            formatVersion = 1,
            profile = "faithful",
            fileId = "object",
            records = new object[]
            {
                new { view = "player", reserved = new[] { 0, 0 }, scriptOnFriendDeath = 1, scriptOnDying = 2, padding = new[] { 0, 0, 0 } },
                new { view = "item", bitmap = 197, price = 150, scriptOnUse = 1, scriptOnEquip = 2, scriptOnThrow = 0, scriptDesc = 3, flags = 7 },
                new { view = "magic", magicId = 47, reserved1 = 0, scriptOnSuccess = 2, scriptOnUse = 1, scriptDesc = 3, reserved2 = 0, flags = 18 },
                new { view = "enemy", enemyId = 138, resistanceToSorcery = 5, scriptOnTurnStart = 1, scriptOnBattleEnd = 2, scriptOnReady = 3, padding = new[] { 0, 0 } },
                new { view = "poison", poisonLevel = 2, color = 16, playerScript = 1, reserved = 0, enemyScript = 2, padding = new[] { 0, 0 } },
                new { view = "undetermined", data = new[] { 0, 0, 0, 0, 0, 0, 0 } },
            },
        });

        WriteJson(root, "object-scripts.json", new
        {
            formatVersion = 1,
            profile = "faithful",
            fileId = "object-scripts",
            entries = new object[]
            {
                new { id = "object-0-player-friend-death", owner = new { type = "object", id = 0 }, view = "player", slot = "player.wScriptOnFriendDeath", kind = "trigger", target = "L0001", sourceAddress = 1 },
                new { id = "object-1-item-use", owner = new { type = "object", id = 1 }, view = "item", slot = "item.wScriptOnUse", kind = "trigger", target = "L0001", sourceAddress = 1 },
                new { id = "object-4-poison-player", owner = new { type = "object", id = 4 }, view = "poison", slot = "poison.wPlayerScript", kind = "trigger", target = "L0001", sourceAddress = 1 },
            },
        });

        var roles = Enumerable.Range(0, 6).Select(roleId =>
        {
            int level = roleId + 1;
            object Track() => new { exp = 0, level, count = 0 };
            return new
            {
                roleId,
                avatar = roleId,
                battleSprite = roleId,
                spriteNum = roleId + 1,
                nameWord = 0,
                attackAll = 0,
                level,
                maxHp = 100 + roleId * 10,
                maxMp = 50 + roleId * 5,
                hp = 100 + roleId * 10,
                mp = 50 + roleId * 5,
                equipment = new int[6],
                attackStrength = 20 + roleId,
                magicStrength = 15 + roleId,
                defense = 10 + roleId,
                dexterity = 12 + roleId,
                fleeRate = 10,
                poisonResistance = 0,
                elementalResistance = new int[5],
                coveredBy = 0,
                magic = new int[32],
                walkFrames = 3,
                cooperativeMagic = 0,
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
        }).ToArray();

        WriteJson(root, "new-game-baseline.json", new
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
        });

        Rehash(root, includePreview, lighting);
    }

    public static void WriteEvents(string eventsRoot)
    {
        Directory.CreateDirectory(eventsRoot);
        File.WriteAllText(Path.Combine(eventsRoot, "index.json"), """
        {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":5,"byteLength":40,"sha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"},"files":["world"]}
        """);
        File.WriteAllText(Path.Combine(eventsRoot, "world.json"), """
        {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[
        {"id":"scene-1-enter","owner":{"type":"scene","id":1},"slot":"wScriptOnEnter","kind":"trigger","target":"L0001","sourceAddress":1},
        {"id":"scene-1-teleport","owner":{"type":"scene","id":1},"slot":"wScriptOnTeleport","kind":"trigger","target":"L0002","sourceAddress":2},
        {"id":"scene-2-enter","owner":{"type":"scene","id":2},"slot":"wScriptOnEnter","kind":"trigger","target":"L0003","sourceAddress":3},
        {"id":"scene-3-teleport","owner":{"type":"scene","id":3},"slot":"wScriptOnTeleport","kind":"trigger","target":"L0004","sourceAddress":4}
        ],"commands":[
        {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
        {"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}},
        {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
        {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
        {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
        ]}
        """);
    }

    public static void Rehash(string root, bool includePreview = false, string lighting = "day")
    {
        var artifacts = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetFileName(p) != "manifest.json")
            .Select(p => new
            {
                path = Path.GetRelativePath(root, p).Replace('\\', '/'),
                byteLength = new FileInfo(p).Length,
                sha256 = Hash(File.ReadAllBytes(p)),
            })
            .OrderBy(a => a.path, StringComparer.Ordinal)
            .ToArray();
        string identity = string.Concat(artifacts.Select(a => FormattableString.Invariant($"{a.path}\t{a.byteLength}\t{a.sha256}\n")));
        WriteJson(root, "manifest.json", new
        {
            formatVersion = 1,
            command = "extract-world",
            parameters = new
            {
                scenes = "all",
                selectedSceneIds = SelectedSceneIds,
                paletteId = 0,
                lighting,
                includePreview,
            },
            sources = new[] { "data.mkf", "gop.mkf", "map.mkf", "mgo.mkf", "pat.mkf", "sss.mkf" }
                .Select(name => new { name, byteLength = 128, sha256 = new string('a', 64) }),
            deduplication = new
            {
                sceneCount = SelectedSceneIds.Length,
                uniqueMapIds = UniqueMapIds,
                uniqueSpriteIds = UniqueSpriteIds,
                uniquePaletteIds = UniquePaletteIds,
            },
            resources = new
            {
                worldScenes = "world-scenes.json",
                eventObjects = "event-object.json",
                objects = "object.json",
                objectScripts = "object-scripts.json",
                newGameBaseline = "new-game-baseline.json",
                maps = UniqueMapIds.Select(id => new
                {
                    id,
                    map = $"maps/{id}/map.json",
                    tiles = $"maps/{id}/tiles.json",
                    preview = includePreview ? $"maps/{id}/preview.png" : (string?)null,
                }).ToArray(),
                sprites = UniqueSpriteIds.Select(id => new { id, path = $"sprites/{id}.json" }).ToArray(),
                palettes = UniquePaletteIds.Select(id => new { id, path = $"palettes/{id}.json" }).ToArray(),
            },
            artifacts,
            bundleSha256 = Hash(Encoding.UTF8.GetBytes(identity)),
        });
    }

    public static void Mutate(string root, string path, Action<JsonNode> mutation, bool rehash = true)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(root, path)))!;
        mutation(node);
        File.WriteAllText(Path.Combine(root, path), node.ToJsonString());
        if (rehash) Rehash(root);
    }

    public static void WriteJson(string root, string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
        File.WriteAllText(Path.Combine(root, path), JsonSerializer.Serialize(value));
    }

    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void WritePng(string path, int width, int height, byte[] rgba)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        stream.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk("IHDR", header);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, true))
            for (int y = 0; y < height; y++) { z.WriteByte(0); z.Write(rgba, y * width * 4, width * 4); }
        Chunk("IDAT", compressed.ToArray());
        Chunk("IEND", []);
        void Chunk(string type, byte[] data)
        {
            byte[] n = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(n, data.Length);
            stream.Write(n);
            byte[] bytes = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            stream.Write(bytes);
            uint crc = uint.MaxValue;
            foreach (byte b in bytes) { crc ^= b; for (int k = 0; k < 8; k++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0); }
            BinaryPrimitives.WriteUInt32BigEndian(n, ~crc);
            stream.Write(n);
        }
    }
}
