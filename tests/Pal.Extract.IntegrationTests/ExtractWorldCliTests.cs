using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class ExtractWorldCliTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"pal-world-test-{Guid.NewGuid():N}");
    private readonly string input;
    private readonly string output;
    private readonly byte[] map = new byte[65536];
    private static readonly byte[] Sprite = [2, 0, 0, 0, 2, 0, 2, 0, 2, 0, 1, 0x81, 1, 2];

    public ExtractWorldCliTests()
    {
        input = Path.Combine(directory, "input");
        output = Path.Combine(directory, "world");
        Directory.CreateDirectory(input);
        BuildDefaultFixture();
    }

    private void BuildDefaultFixture()
    {
        // 3 scenes + sentinel:
        // Scene 1: mapId=1, objects [0..2) -> sprites 10, 11
        // Scene 2: mapId=1 (shared map!), objects [2..3) -> sprite 10 (shared sprite!)
        // Scene 3: mapId=2, objects [3..4) -> sprite 12
        byte[] eventObjects =
        [
            .. EventObject(x: 100, y: 200, triggerScript: 1, autoScript: 0, state: 1, spriteNum: 10),
            .. EventObject(x: 120, y: 220, triggerScript: 0, autoScript: 2, state: 2, spriteNum: 11),
            .. EventObject(x: 140, y: 240, triggerScript: 1, autoScript: 0, state: 1, spriteNum: 10),
            .. EventObject(x: 160, y: 260, triggerScript: 2, autoScript: 0, state: 1, spriteNum: 12),
        ];
        byte[] scenes = Words(
            1, 1, 0, 0,    // scene 1: map 1, onEnter=1, range [0..2)
            1, 2, 0, 2,    // scene 2: map 1 (duplicate), onEnter=2, range [2..3)
            2, 0, 1, 3,    // scene 3: map 2, onTeleport=1, range [3..4)
            0, 0, 0, 4);   // sentinel

        WriteSceneArchive(eventObjects, scenes);
        WriteOtherArchives();
    }

    private void WriteSceneArchive(byte[] eventObjects, byte[] scenes, int paletteId = 1, int? gesture = null)
    {
        // 7 WIN95 OBJECT records (98 bytes, divisible by 14 not 12):
        // 0: player (nameWord=0), 1: item (store), 2: magic (rgwMagic), 3: enemy (enemyTeam),
        // 4: poison (0x0029), 5..6: undetermined.
        byte[] objectTable =
        [
            .. Words(0, 0, 1, 2, 0, 0, 0),       // player: friendDeath=1, dying=2
            .. Words(197, 150, 1, 2, 0, 3, 7),   // item: use=1, equip=2, throw=0, desc=3
            .. Words(47, 0, 2, 1, 3, 0, 18),     // magic: success=2, use=1, desc=3
            .. Words(138, 5, 1, 2, 3, 0, 0),     // enemy: turnStart=1, battleEnd=2, ready=3
            .. Words(2, 16, 1, 0, 2, 0, 0),      // poison: playerScript=1, enemyScript=2
            .. Words(0, 0, 0, 0, 0, 0, 0),
            .. Words(0, 0, 0, 0, 0, 0, 0),
        ];

        // Script chunk (4 instructions = 32 bytes):
        // 0: end keep
        // 1: applyPoisonToPlayer (objectId=4)
        // 2: setFollower (spriteNum0=20, spriteNum1=21)
        // 3: setPalette or setObjectGesture
        byte[] script = Words(
            0x0000, 0, 0, 0,
            0x0029, 0, 4, 0,
            0x0098, 20, 21, 0,
            gesture.HasValue ? 0x0014 : 0x008B, gesture ?? paletteId, 0, 0);

        MkfFixture.Write(input, "SSS.MKF", eventObjects, scenes, objectTable, [], script);
    }

    private void WriteOtherArchives(byte[]? eventSprite = null)
    {
        // PLAYERROLES (450 WORDs = 900 bytes):
        // All 6 roles have walk sprites [1, 2, 3, 4, 5, 6] and levels [1, 2, 3, 4, 5, 6].
        var roleWords = new int[450];
        for (int role = 0; role < 6; role++)
        {
            roleWords[12 + role] = role + 1;    // rgwSpriteNum: 1..6
            roleWords[18 + role] = 0;           // rgwName: 0 (player evidence)
            roleWords[36 + role] = role + 1;    // rgwLevel: 1..6
            roleWords[42 + role] = 100 + role;  // rgwMaxHP
            roleWords[48 + role] = 50 + role;   // rgwMaxMP
            roleWords[54 + role] = 100 + role;  // rgwHP
            roleWords[60 + role] = 50 + role;   // rgwMP
            roleWords[384 + role] = 3;          // rgwWalkFrames
        }
        roleWords[192] = 2; // rgwMagic[0][0] = 2 (magic evidence)

        byte[] store = Words(1, 0, 0, 0, 0, 0, 0, 0, 0); // item 1
        byte[] enemy = new byte[70];
        byte[] enemyTeam = Words(3, 0xFFFF, 0, 0, 0); // enemy 3

        MkfFixture.Write(input, "DATA.MKF", store, enemy, enemyTeam, Words(roleWords));

        byte[] compressedMap = Compress(map);
        MkfFixture.Write(input, "MAP.MKF", [], compressedMap, compressedMap);
        MkfFixture.Write(input, "GOP.MKF", [], Sprite, Sprite);

        // MGO chunks 0..21: populate 1..6 (party), 10..12 (scene objects), 20..21 (followers).
        byte[] compressedSprite = Compress(Sprite);
        var mgoChunks = new byte[22][];
        for (int i = 0; i < mgoChunks.Length; i++) mgoChunks[i] = [];
        foreach (int id in new[] { 1, 2, 3, 4, 5, 6, 10, 11, 12, 20, 21 })
            mgoChunks[id] = compressedSprite;
        if (eventSprite is not null) mgoChunks[10] = Compress(eventSprite);
        MkfFixture.Write(input, "MGO.MKF", mgoChunks);

        // PAT chunks 0 (day+night 1536 bytes) and 1 (day-only 768 bytes).
        var pat0 = new byte[1536];
        pat0[0] = 3; pat0[1] = 4; pat0[2] = 5;
        pat0[768] = 1; pat0[769] = 2; pat0[770] = 3;
        var pat1 = new byte[768];
        pat1[0] = 10; pat1[1] = 20; pat1[2] = 30;
        MkfFixture.Write(input, "PAT.MKF", pat0, pat1);
    }

    private void WriteWin95Campaign(int recordCount, int learned)
    {
        // MAP and MGO already contain YJ2. The other four probes must skip a short chunk.
        foreach (string name in new[] { "ABC.MKF", "F.MKF", "FBP.MKF", "FIRE.MKF" })
            MkfFixture.Write(input, name, [1, 2, 3], Compress(Sprite));
        byte[] objects = new byte[recordCount * 14];
        Words(0, 37, 0, 0, 0, 0, 32).CopyTo(objects, 14);
        Words(1, 0, 0, 0, 0, 0, 1).CopyTo(objects, 28);
        MkfFixture.Write(input, "SSS.MKF", EventObject(100, 200, 0, 0, 1, 10),
            Words(1, 0, 0, 0, 0, 0, 0, 1), objects, [1, 2, 3], new byte[8]);
        var roles = new int[450];
        for (int r = 0; r < 6; r++)
        {
            roles[12 + r] = r + 1;
            roles[36 + r] = 1;
            roles[384 + r] = 3;
        }
        roles[192] = learned;
        var enemies = new int[4 * 35];
        enemies[11] = 75;
        enemies[3 * 35 + 11] = 40;
        MkfFixture.Write(input, "DATA.MKF", Words(1, 0, 0, 0, 0, 0, 0, 0, 0), Words(enemies),
            Words(3, 0xFFFF, 0, 0, 0), Words(roles), new byte[64], new byte[12], new byte[20],
            [], [], [], [], new byte[40], [], new byte[100], new byte[200]);
    }

    [Theory]
    [InlineData(7, 2, null)]
    [InlineData(6, 2, "byte length 84 is divisible by both")]
    [InlineData(7, 1, "object 1 is referenced both as item")]
    [InlineData(3, 2, "enemy view evidence object 3 is outside the 3-record table")]
    public async Task World_and_campaign_keep_the_same_object_boundary_with_six_windows_signatures(
        int recordCount, int learned, string? rejection)
    {
        WriteWin95Campaign(recordCount, learned);
        string campaign = Path.Combine(directory, "campaign");
        var worldResult = await CliProcess.Run(directory, "extract-world", "--input", input, "--output", output, "--scenes", "all", "--no-preview");
        var campaignResult = await CliProcess.Run(directory, "export-campaign-data", "--input", input, "--output", campaign);
        foreach (var result in new[] { worldResult, campaignResult })
        {
            Assert.Empty(result.Stdout);
            Assert.True(result.ExitCode == (rejection is null ? 0 : 1), result.Stderr);
            if (rejection is not null) Assert.Contains(rejection, result.Stderr);
        }
        if (rejection is not null)
        {
            Assert.False(Directory.Exists(output));
            Assert.False(Directory.Exists(campaign));
            return;
        }
        using var world = ReadJson("object.json");
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(campaign, "campaign-data.json")));
        Assert.Equal("win95", data.RootElement.GetProperty("objectVariant").GetString());
        foreach (var rows in new[] { world.RootElement.GetProperty("records"), data.RootElement.GetProperty("objects") })
        {
            Assert.Equal("item", rows[1].GetProperty("view").GetString());
            Assert.Equal("magic", rows[2].GetProperty("view").GetString());
            Assert.Equal("enemy", rows[3].GetProperty("view").GetString());
        }
    }

    [Theory]
    [InlineData(3, "header is truncated")]
    [InlineData(23, "offset table extends beyond end of file")]
    [InlineData(-1, "chunk 4: offset exceeds end of file")]
    public async Task Campaign_refuses_preexisting_truncation_without_publishing(int length, string reason)
    {
        WriteWin95Campaign(7, 2);
        using (var sss = File.OpenWrite(Path.Combine(input, "SSS.MKF")))
            sss.SetLength(length < 0 ? sss.Length - 1 : length);
        var result = await CliProcess.Run(directory, "export-campaign-data", "--input", input, "--output", output);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("SSS.MKF: " + reason, result.Stderr);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task Extract_world_all_deduplicates_maps_sprites_and_palettes_and_exports_baseline_and_object_scripts()
    {
        var result = await CliProcess.Run(directory, "extract-world",
            "--input", input, "--output", output, "--scenes", "all", "--no-preview");
        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Empty(result.Stdout);
        Assert.Empty(result.Stderr);

        using var manifest = ReadJson("manifest.json");
        var root = manifest.RootElement;
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        Assert.Equal("extract-world", root.GetProperty("command").GetString());
        Assert.Equal("all", root.GetProperty("parameters").GetProperty("scenes").GetString());
        Assert.False(root.GetProperty("parameters").GetProperty("includePreview").GetBoolean());

        // Deduplication: 3 scenes share map 1 -> unique maps [1, 2];
        // sprites: roles 1..6 + scene objects 10,11,12 (10 deduplicated) + followers 20,21;
        // palettes: default 0 + 0x008B palette 1.
        var dedup = root.GetProperty("deduplication");
        Assert.Equal(3, dedup.GetProperty("sceneCount").GetInt32());
        Assert.Equal([1, 2], IntArray(dedup.GetProperty("uniqueMapIds")));
        Assert.Equal([1, 2, 3, 4, 5, 6, 10, 11, 12, 20, 21], IntArray(dedup.GetProperty("uniqueSpriteIds")));
        Assert.Equal([0, 1], IntArray(dedup.GetProperty("uniquePaletteIds")));

        // --no-preview: no preview.png files exist and map.json preview is null.
        Assert.DoesNotContain(Files(output), f => f.EndsWith("preview.png", StringComparison.Ordinal));
        using var map1 = ReadJson("maps/1/map.json");
        Assert.Equal(JsonValueKind.Null, map1.RootElement.GetProperty("preview").ValueKind);

        // world-scenes.json has all 3 scenes, 6 party roles, and 2 followers.
        using var worldScenes = ReadJson("world-scenes.json");
        Assert.Equal(3, worldScenes.RootElement.GetProperty("totalSceneCount").GetInt32());
        Assert.Equal([1, 2, 3], IntArray(worldScenes.RootElement.GetProperty("selectedSceneIds")));
        Assert.Equal(6, worldScenes.RootElement.GetProperty("partyRoleSprites").GetArrayLength());
        Assert.Equal([20, 21], worldScenes.RootElement.GetProperty("followerSprites").EnumerateArray().Select(f => f.GetProperty("wSpriteNum").GetInt32()).ToArray());

        // event-object.json has all 4 EVENTOBJECT records.
        using var eventObjects = ReadJson("event-object.json");
        Assert.Equal(4, eventObjects.RootElement.GetProperty("records").GetArrayLength());

        // object.json decodes poison view (object 4) from chunk 4 evidence.
        using var objectDoc = ReadJson("object.json");
        Assert.Equal("poison", objectDoc.RootElement.GetProperty("records")[4].GetProperty("view").GetString());

        // object-scripts.json exports all 14 script slots for player/item/magic/enemy/poison.
        using var objectScripts = ReadJson("object-scripts.json");
        Assert.Equal(14, objectScripts.RootElement.GetProperty("entries").GetArrayLength());

        // new-game-baseline.json reflects PAL_LoadDefaultGame initial state and 6 roles with 8 exp tracks.
        using var baseline = ReadJson("new-game-baseline.json");
        var initial = baseline.RootElement.GetProperty("initialState");
        Assert.Equal(1, initial.GetProperty("sceneId").GetInt32());
        Assert.True(initial.GetProperty("enteringScene").GetBoolean());
        Assert.Equal(160, initial.GetProperty("partyOffsetX").GetInt32());
        Assert.Equal(112, initial.GetProperty("partyOffsetY").GetInt32());
        Assert.Equal(1, initial.GetProperty("chaseRange").GetInt32());
        Assert.Equal(5, initial.GetProperty("trail").GetArrayLength());
        var roles = baseline.RootElement.GetProperty("roles");
        Assert.Equal(6, roles.GetArrayLength());
        Assert.Equal(4, roles[3].GetProperty("experienceTracks").GetProperty("primary").GetProperty("level").GetInt32());
        Assert.Equal(4, roles[3].GetProperty("experienceTracks").GetProperty("flee").GetProperty("level").GetInt32());

        AssertArtifactIdentities(root);
    }

    [Fact]
    public async Task Extract_world_scenes_subset_exports_only_selected_maps_and_sprites_while_keeping_full_tables()
    {
        var result = await CliProcess.Run(directory, "extract-world",
            "--input", input, "--output", output, "--scenes", "1,2", "--no-preview");
        Assert.True(result.ExitCode == 0, result.Stderr);

        using var manifest = ReadJson("manifest.json");
        var dedup = manifest.RootElement.GetProperty("deduplication");
        Assert.Equal(2, dedup.GetProperty("sceneCount").GetInt32());
        // Scene 1 and 2 both use map 1 -> only map 1 exported (not map 2).
        Assert.Equal([1], IntArray(dedup.GetProperty("uniqueMapIds")));
        // Scene 3's sprite 12 is excluded; party roles 1..6, scene 1/2 objects 10/11, and followers 20/21 are included.
        Assert.Equal([1, 2, 3, 4, 5, 6, 10, 11, 20, 21], IntArray(dedup.GetProperty("uniqueSpriteIds")));
        Assert.False(File.Exists(Path.Combine(output, "maps", "2", "map.json")));
        Assert.False(File.Exists(Path.Combine(output, "sprites", "12.json")));

        // world-scenes.json still holds all 3 scene records, marking scene 3 as selected=false.
        using var worldScenes = ReadJson("world-scenes.json");
        var scenes = worldScenes.RootElement.GetProperty("scenes");
        Assert.Equal(3, scenes.GetArrayLength());
        Assert.True(scenes[0].GetProperty("selected").GetBoolean());
        Assert.True(scenes[1].GetProperty("selected").GetBoolean());
        Assert.False(scenes[2].GetProperty("selected").GetBoolean());
    }

    [Theory]
    [InlineData(null, "scene 300 or its next object boundary is outside the table")]
    [InlineData(1, null)]
    [InlineData(2, "scene 300 object range is outside chunk 0")]
    public async Task Scene_300_requires_a_successor_row_and_a_window_within_the_object_pool(
        int? end, string? rejection)
    {
        // All 300 rows start at zero. Only a distinct successor can close the last window.
        byte[] scenes = Enumerable.Repeat(Words(1, 0, 0, 0), 300).SelectMany(row => row).ToArray();
        if (end.HasValue) scenes = [.. scenes, .. Words(0, 0, 0, end.Value)];
        WriteSceneArchive(EventObject(100, 200, 1, 0, 1, 10), scenes);

        var result = await CliProcess.Run(directory, "extract-world",
            "--input", input, "--output", output, "--scenes", "300", "--no-preview");
        if (rejection is not null)
        {
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(rejection, result.Stderr);
            Assert.False(Directory.Exists(output));
            return;
        }

        Assert.True(result.ExitCode == 0, result.Stderr);
        using var world = ReadJson("world-scenes.json");
        Assert.Equal(300, world.RootElement.GetProperty("totalSceneCount").GetInt32());
        Assert.Equal([300], IntArray(world.RootElement.GetProperty("selectedSceneIds")));
        var last = Assert.Single(world.RootElement.GetProperty("scenes").EnumerateArray(),
            scene => scene.GetProperty("selected").GetBoolean());
        Assert.Equal(300, last.GetProperty("sceneId").GetInt32());
        Assert.Equal(0, last.GetProperty("wEventObjectIndex").GetInt32());
        Assert.Equal(1, last.GetProperty("nextEventObjectIndex").GetInt32());
        using var objects = ReadJson("event-object.json");
        Assert.Equal(1, objects.RootElement.GetProperty("records").GetArrayLength());
    }

    [Theory]
    [InlineData(6, false, 0, 22)] // Script-only alias of frame 1.
    [InlineData(6, false, 1, 22)] // Also referenced by the initial direction.
    [InlineData(9, true, 0, 33)]  // Distinct image after the two nominal frames.
    [InlineData(0, false, 0, 0)]
    [InlineData(9, false, 0, 0)]  // End of buffer.
    public async Task Extract_world_exports_only_decodable_script_frame_slots_without_extending_the_cycle(
        int lastWord, bool thirdImage, int direction, int expectedPixel)
    {
        byte[] sprite = [3, 0, 6, 0, (byte)lastWord, 0, 1, 0, 1, 0, 1, 11, 1, 0, 1, 0, 1, 22];
        WriteOtherArchives(thirdImage ? [.. sprite, 1, 0, 1, 0, 1, 33] : sprite);
        WriteSceneArchive(Words(0, 144, 120, 0, 3, 0, 1, 1, 10, 2, direction, 0, 0, 0, 0, 0),
            Words(1, 0, 0, 0, 0, 0, 0, 1), gesture: 2);
        var result = await CliProcess.Run(directory, "extract-world",
            "--input", input, "--output", output, "--scenes", "1", "--no-preview");
        Assert.True(result.ExitCode == 0, result.Stderr);
        using var document = ReadJson("sprites/10.json");
        Assert.Equal(2, document.RootElement.GetProperty("frameCount").GetInt32());
        var frames = document.RootElement.GetProperty("frames").EnumerateArray().ToArray();
        Assert.Equal(expectedPixel == 0 ? new[] { 0, 1 } : [0, 1, 2], frames.Select(f => f.GetProperty("index").GetInt32()));
        Assert.Equal(expectedPixel != 0, File.Exists(Path.Combine(output, "sprites", "10", "2.png")));
        if (expectedPixel != 0)
            Assert.Equal((byte)expectedPixel, Assert.Single(frames[2].GetProperty("indices").GetBytesFromBase64()));
    }

    [Fact]
    public async Task Extract_world_without_no_preview_renders_preview_png_for_each_unique_map()
    {
        var result = await CliProcess.Run(directory, "extract-world",
            "--input", input, "--output", output, "--scenes", "1,2");
        Assert.True(result.ExitCode == 0, result.Stderr);

        Assert.True(File.Exists(Path.Combine(output, "maps", "1", "preview.png")));
        using var manifest = ReadJson("manifest.json");
        Assert.True(manifest.RootElement.GetProperty("parameters").GetProperty("includePreview").GetBoolean());
        Assert.Equal("maps/1/preview.png", manifest.RootElement.GetProperty("resources").GetProperty("maps")[0].GetProperty("preview").GetString());
    }

    [Fact]
    public async Task Extract_world_is_byte_deterministic_and_rejects_invalid_arguments_without_leaking_paths()
    {
        string first = Path.Combine(directory, "run1");
        string second = Path.Combine(directory, "run2");
        Assert.Equal(0, (await CliProcess.Run(directory, "extract-world", "--input", input, "--output", first, "--scenes", "1", "--no-preview")).ExitCode);
        Assert.Equal(0, (await CliProcess.Run(directory, "extract-world", "--input", input, "--output", second, "--scenes", "1", "--no-preview")).ExitCode);
        Assert.Equal(Files(first), Files(second));
        foreach (string file in Files(first))
            Assert.Equal(File.ReadAllBytes(Path.Combine(first, file)), File.ReadAllBytes(Path.Combine(second, file)));

        var badArgs = await CliProcess.Run(directory, "extract-world", "--input", input, "--output", output, "--scenes", "0");
        Assert.Equal(2, badArgs.ExitCode);
        Assert.DoesNotContain(directory, badArgs.Stderr);
        Assert.False(Directory.Exists(output));

        var outOfRange = await CliProcess.Run(directory, "extract-world", "--input", input, "--output", output, "--scenes", "99", "--no-preview");
        Assert.Equal(1, outOfRange.ExitCode);
        Assert.Contains("scene 99", outOfRange.Stderr);
        Assert.False(Directory.Exists(output));

        var help = await CliProcess.Run(directory, "--help");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("extract-world --input", help.Stdout);
        Assert.Contains("--no-preview", help.Stdout);
    }

    [Theory]
    [InlineData(0, 0, true)]   // No ending or script requires the empty splash palette.
    [InlineData(1, 0, false)]
    [InlineData(9, 0, false)]
    [InlineData(1, 767, false)]
    [InlineData(1, 768, true)]
    [InlineData(1, 769, false)]
    [InlineData(1, 1535, false)]
    public async Task Extract_world_requires_the_day_palette_referenced_by_setPalette(int paletteId, int splashBytes, bool accepted)
    {
        WriteSceneArchive(EventObject(100, 200, 1, 0, 1, 10), Words(1, 3, 0, 0, 0, 0, 0, 1), paletteId);
        MkfFixture.Write(input, "PAT.MKF", new byte[768], new byte[splashBytes], [], new byte[768], [], [], [], [], []);
        var result = await CliProcess.Run(directory, "extract-world",
            "--input", input, "--output", output, "--scenes", "all", "--no-preview");
        if (!accepted)
        {
            Assert.Equal(1, result.ExitCode);
            Assert.Contains($"pat.mkf: chunk {paletteId}", result.Stderr);
            Assert.False(Directory.Exists(output));
            return;
        }

        Assert.True(result.ExitCode == 0, result.Stderr);
        using var manifest = ReadJson("manifest.json");
        int[] palettes = IntArray(manifest.RootElement.GetProperty("deduplication").GetProperty("uniquePaletteIds"));
        Assert.Equal(paletteId == 0 ? new[] { 0, 3 } : new[] { 0, 1, 3 }, palettes);
    }

    [Fact]
    public async Task Extract_world_discovers_dynamic_0x0099_maps_and_win95_ending_palettes()
    {
        string dynamicInput = Path.Combine(directory, "dynamic-input");
        string dynamicAllOut = Path.Combine(directory, "dynamic-all");
        string dynamicSubOut = Path.Combine(directory, "dynamic-sub");
        Directory.CreateDirectory(dynamicInput);
        WriteDynamicAndEndingFixture(dynamicInput, includeMap4: true, includeAllEndingPalettes: true);

        var allResult = await CliProcess.Run(directory, "extract-world",
            "--input", dynamicInput, "--output", dynamicAllOut, "--scenes", "all", "--no-preview");
        Assert.True(allResult.ExitCode == 0, allResult.Stderr);
        using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(dynamicAllOut, "manifest.json"))))
        {
            var dedup = manifest.RootElement.GetProperty("deduplication");
            // Static maps 1, 2 + dynamic 0x0099 maps 3 (scene 0) and 4 (scene 3).
            Assert.Equal([1, 2, 3, 4], IntArray(dedup.GetProperty("uniqueMapIds")));
            // Default 0 + WIN95 intro palettes 1, 3 + WIN95 ending palettes 0, 4, 5, 8 (via 0x00A0).
            Assert.Equal([0, 1, 3, 4, 5, 8], IntArray(dedup.GetProperty("uniquePaletteIds")));
        }

        // Subset (--scenes 1): includes static map 1 + scene-0 dynamic map 3, excludes scene-3 dynamic map 4.
        var subResult = await CliProcess.Run(directory, "extract-world",
            "--input", dynamicInput, "--output", dynamicSubOut, "--scenes", "1", "--no-preview");
        Assert.True(subResult.ExitCode == 0, subResult.Stderr);
        using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(dynamicSubOut, "manifest.json"))))
        {
            var dedup = manifest.RootElement.GetProperty("deduplication");
            Assert.Equal([1, 3], IntArray(dedup.GetProperty("uniqueMapIds")));
            Assert.Equal([0, 1, 3, 4, 5, 8], IntArray(dedup.GetProperty("uniquePaletteIds")));
        }
    }

    [Theory]
    [InlineData("1", 0xFFFF, true)] // Only the hot swap references map 2 in this selection.
    [InlineData("all", 0xFFFF, true)]
    [InlineData("1,3", 0xFFFF, true)] // Scene 3 already uses map 2.
    [InlineData("1", 0, true)]
    [InlineData("1", 1, true)]
    [InlineData("1", 3, false)]
    public async Task Extract_world_includes_the_current_scene_reload_map_in_a_subset(string scenes, int target, bool included)
    {
        WriteDynamicAndEndingFixture(input, includeMap4: true, includeAllEndingPalettes: true, target);
        var result = await CliProcess.Run(directory, "extract-world",
            "--input", input, "--output", output, "--scenes", scenes, "--no-preview");
        Assert.True(result.ExitCode == 0, result.Stderr);
        using var manifest = ReadJson("manifest.json");
        var ids = IntArray(manifest.RootElement.GetProperty("deduplication").GetProperty("uniqueMapIds"));
        Assert.Equal(included ? 1 : 0, ids.Count(id => id == 2));
        Assert.Equal(included, File.Exists(Path.Combine(output, "maps", "2", "tiles.json")));
    }

    [Fact]
    public async Task Extract_world_reports_missing_dynamic_map_and_ending_palette_diagnostics()
    {
        string missingMapInput = Path.Combine(directory, "missing-map-input");
        string missingMapOut = Path.Combine(directory, "missing-map-out");
        Directory.CreateDirectory(missingMapInput);
        WriteDynamicAndEndingFixture(missingMapInput, includeMap4: false, includeAllEndingPalettes: true);

        var missingMap = await CliProcess.Run(directory, "extract-world",
            "--input", missingMapInput, "--output", missingMapOut, "--scenes", "all", "--no-preview");
        Assert.Equal(1, missingMap.ExitCode);
        Assert.Contains("map.mkf: chunk 4", missingMap.Stderr);
        Assert.False(Directory.Exists(missingMapOut));

        string missingPatInput = Path.Combine(directory, "missing-pat-input");
        string missingPatOut = Path.Combine(directory, "missing-pat-out");
        Directory.CreateDirectory(missingPatInput);
        WriteDynamicAndEndingFixture(missingPatInput, includeMap4: true, includeAllEndingPalettes: false);

        var missingPat = await CliProcess.Run(directory, "extract-world",
            "--input", missingPatInput, "--output", missingPatOut, "--scenes", "all", "--no-preview");
        Assert.Equal(1, missingPat.ExitCode);
        Assert.Contains("pat.mkf: chunk 8", missingPat.Stderr);
        Assert.False(Directory.Exists(missingPatOut));
    }

    private void WriteDynamicAndEndingFixture(string targetInput, bool includeMap4, bool includeAllEndingPalettes, int? reloadScene = null)
    {
        byte[] eventObjects =
        [
            .. EventObject(x: 100, y: 200, triggerScript: 1, autoScript: 0, state: 1, spriteNum: 10),
            .. EventObject(x: 140, y: 240, triggerScript: 1, autoScript: 0, state: 1, spriteNum: 10),
        ];
        byte[] scenes = Words(
            1, 1, 0, 0,    // scene 1: map 1
            1, 2, 0, 1,    // scene 2: map 1
            2, 0, 1, 1,    // scene 3: map 2
            0, 0, 0, 2);   // sentinel
        byte[] objectTable =
        [
            .. Words(0, 0, 1, 2, 0, 0, 0),
            .. Words(197, 150, 1, 2, 0, 3, 7),
            .. Words(47, 0, 2, 1, 3, 0, 18),
            .. Words(138, 5, 1, 2, 3, 0, 0),
            .. Words(2, 16, 1, 0, 2, 0, 0),
            .. Words(0, 0, 0, 0, 0, 0, 0),
            .. Words(0, 0, 0, 0, 0, 0, 0),
        ];
        byte[] script = Words(
            0x0000, 0, 0, 0,
            0x0029, 0, 4, 0,
            0x008B, 1, 0, 0,
            0x0099, reloadScene ?? 0, reloadScene.HasValue ? 2 : 3, 0,
            0x0099, 3, 4, 0,   // scene 3 -> dynamic map 4
            0x00A0, 0, 0, 0);  // WIN95 ending trigger -> requires palettes 0, 4, 5, 8
        var roleWords = new int[450];
        for (int role = 0; role < 6; role++)
        {
            roleWords[12 + role] = role + 1;
            roleWords[36 + role] = role + 1;
            roleWords[42 + role] = 100;
            roleWords[48 + role] = 50;
            roleWords[54 + role] = 100;
            roleWords[60 + role] = 50;
            roleWords[384 + role] = 3;
        }
        roleWords[192] = 2;

        MkfFixture.Write(targetInput, "SSS.MKF", eventObjects, scenes, objectTable, [], script);
        MkfFixture.Write(targetInput, "DATA.MKF", Words(1, 0, 0, 0, 0, 0, 0, 0, 0), new byte[70], Words(3, 0xFFFF, 0, 0, 0), Words(roleWords));

        byte[] compressedMap = Compress(map);
        if (includeMap4)
        {
            MkfFixture.Write(targetInput, "MAP.MKF", [], compressedMap, compressedMap, compressedMap, compressedMap);
            MkfFixture.Write(targetInput, "GOP.MKF", [], Sprite, Sprite, Sprite, Sprite);
        }
        else
        {
            MkfFixture.Write(targetInput, "MAP.MKF", [], compressedMap, compressedMap, compressedMap);
            MkfFixture.Write(targetInput, "GOP.MKF", [], Sprite, Sprite, Sprite);
        }

        byte[] compressedSprite = Compress(Sprite);
        var mgoChunks = new byte[11][];
        for (int i = 0; i < mgoChunks.Length; i++) mgoChunks[i] = [];
        foreach (int id in new[] { 1, 2, 3, 4, 5, 6, 10 }) mgoChunks[id] = compressedSprite;
        MkfFixture.Write(targetInput, "MGO.MKF", mgoChunks);

        int patCount = includeAllEndingPalettes ? 9 : 6;
        var patChunks = new byte[patCount][];
        for (int i = 0; i < patCount; i++)
        {
            var pat = new byte[768];
            pat[0] = (byte)(i + 1);
            patChunks[i] = pat;
        }
        MkfFixture.Write(targetInput, "PAT.MKF", patChunks);
    }

    private void AssertArtifactIdentities(JsonElement manifest)
    {
        var artifacts = manifest.GetProperty("artifacts").EnumerateArray().ToArray();
        Assert.Equal(Files(output).Where(p => p != "manifest.json"), artifacts.Select(a => a.GetProperty("path").GetString()));
        var identity = new StringBuilder();
        foreach (var artifact in artifacts)
        {
            string path = artifact.GetProperty("path").GetString()!;
            string file = Path.Combine(output, path);
            long length = new FileInfo(file).Length;
            string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
            Assert.Equal(length, artifact.GetProperty("byteLength").GetInt64());
            Assert.Equal(hash, artifact.GetProperty("sha256").GetString());
            identity.Append(FormattableString.Invariant($"{path}\t{length}\t{hash}\n"));
        }
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString()))), manifest.GetProperty("bundleSha256").GetString());
    }

    private static int[] IntArray(JsonElement element) => element.EnumerateArray().Select(e => e.GetInt32()).ToArray();
    private static string[] Files(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
    private JsonDocument ReadJson(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(output, name)));

    private static byte[] EventObject(int x, int y, int triggerScript, int autoScript, int state, int spriteNum) =>
        Words(0, x, y, 0, triggerScript, autoScript, state, 1, spriteNum, 1, 0, 0, 0, 0, 0, 0);

    private static byte[] Compress(byte[] bytes)
    {
        var encoder = new Yj2TestData(bytes.Length);
        foreach (byte value in bytes) encoder.Literal(value);
        return encoder.End();
    }

    private static byte[] Words(params int[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), unchecked((ushort)values[i]));
        return bytes;
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
}
