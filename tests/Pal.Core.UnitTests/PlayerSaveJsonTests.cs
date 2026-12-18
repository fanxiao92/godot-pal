using System.Text;
using System.Text.Json.Nodes;
using Pal.Core;
using Xunit;
using Pal.Core.Save;

namespace Pal.Core.Tests;

/// <summary>M8-5 (#289; evolved from M6-C #223): the versioned, fail-closed v2 player-save JSON
/// codec and content-identity binding. Verifies hand-written literal V2 round-trip, first-priority
/// formatVersion == 2 gating (rejecting v1 immediately), strict key whitelist (explicitly excluding
/// Classic-excluded bBattleSpeed and transient sWaveProgression), and domain validation.</summary>
public sealed class PlayerSaveJsonTests
{
    [Fact]
    public void Round_trips_a_legal_v2_snapshot_field_by_field()
    {
        PlayerSaveV2 save = Fixture.Save();
        byte[] encoded = PlayerSaveJson.EncodeToUtf8(save);
        Assert.True(encoded.Length > 0);
        PlayerSaveV2 decoded = PlayerSaveJson.Decode(encoded, Fixture.Identity);

        Assert.Equal(2, decoded.FormatVersion);
        Assert.Equal(2, decoded.SaveSlot);
        Assert.Equal(9, decoded.SavedTimes);
        Assert.Equal(Fixture.Identity, decoded.ContentIdentity);

        Assert.Equal(6, decoded.Roles.Count);
        for (int i = 0; i < decoded.Roles.Count; i++)
        {
            PlayerSaveRole expected = save.Roles[i], actual = decoded.Roles[i];
            Assert.Equal(expected.RoleId, actual.RoleId);
            Assert.Equal(expected.Level, actual.Level);
            Assert.Equal(expected.Hp, actual.Hp);
            Assert.Equal(expected.MaxHp, actual.MaxHp);
            Assert.Equal(expected.Mp, actual.Mp);
            Assert.Equal(expected.MaxMp, actual.MaxMp);
            Assert.Equal(expected.PrimaryExperience, actual.PrimaryExperience);
            Assert.Equal(expected.HiddenExperience.Count, actual.HiddenExperience.Count);
            foreach (string track in expected.HiddenExperience.Keys)
                Assert.Equal(expected.HiddenExperience[track], actual.HiddenExperience[track]);
            Assert.Equal(expected.Equipment, actual.Equipment);
            Assert.Equal(expected.Magics, actual.Magics);
            Assert.Equal(expected.CoveredByRoleId, actual.CoveredByRoleId);
            Assert.Equal((expected.Attack, expected.MagicPower, expected.Defense, expected.Dexterity, expected.FleeRate),
                (actual.Attack, actual.MagicPower, actual.Defense, actual.Dexterity, actual.FleeRate));
        }
        Assert.Equal(new[] { 65, 0 }, decoded.Roles[5].Magics);
        Assert.Equal(new[] { 1, 0, 0, 0, 0, 0 }, decoded.Roles[5].Equipment);

        Assert.Equal(new[] { 2, 0, 5 }, decoded.PartyRoleIds);
        Assert.Equal(new[]
        {
            new PlayerSaveInventorySlot(7, 3, 2),
            new PlayerSaveInventorySlot(65535, 0, 65535),
        }, decoded.Inventory);
        Assert.Equal(123456789u, decoded.Cash);

        Assert.Equal(12, decoded.World.SceneId);
        Assert.Equal(new PlayerSaveLeader(-3192, 1032, 3, 1, 2), decoded.World.Leader);
        Assert.Equal(new[]
        {
            new PlayerSaveObject(60, 1450, 898, 2, 1, 1, 0, 1, 392, 0, 5, 11),
            new PlayerSaveObject(3, 1920, 1000, 3, 0, -2, 800, 0, 0, 77, 0, 0),
        }, decoded.World.Objects);
        Assert.Equal(new[]
        {
            new PlayerSaveSceneScript(12, 10, 4, 9),
            new PlayerSaveSceneScript(13, 14, 40, 0),
        }, decoded.World.SceneScripts);
        Assert.Equal(new[]
        {
            new PlayerSaveObjectScript(1, 0, 328),
            new PlayerSaveObjectScript(60, 1, 0),
        }, decoded.World.ObjectScripts);
        Assert.Equal(7, decoded.World.Battlefield);
        Assert.Equal(19, decoded.World.BattleMusic);
        Assert.Equal(45, decoded.World.CollectValue);
        Assert.Equal(4, decoded.World.ScreenWave);
        Assert.Equal(3, decoded.World.ChaseRange);
        Assert.Equal(25, decoded.World.ChaseSpeedChangeCycles);
        Assert.True(decoded.World.NightPalette);
        Assert.Equal(new[] { 12, 34 }, decoded.World.Followers);
        Assert.Equal(Fixture.DefaultTrail(), decoded.World.Trail);
        Assert.Equal(new PlayerSaveMusic(3, 1), decoded.World.Music);
    }

    [Fact]
    public void Decodes_the_hand_written_literal_v2_fixture_and_reencodes_it_byte_for_byte()
    {
        PlayerSaveV2 save = PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson), Fixture.Identity);
        Assert.Equal(2, save.FormatVersion);
        Assert.Equal(2, save.SaveSlot);
        Assert.Equal(9, save.SavedTimes);
        Assert.Equal(Fixture.Identity, save.ContentIdentity);
        Assert.Equal(6, save.Roles.Count);
        Assert.Equal(new PlayerSaveExperience(0, 1, 0), save.Roles[0].PrimaryExperience);
        Assert.Empty(save.Roles[0].HiddenExperience);
        Assert.Equal((0, 480, 0, 10), (save.Roles[3].Hp, save.Roles[3].MaxHp, save.Roles[3].Mp, save.Roles[3].MaxMp));
        Assert.Equal(new PlayerSaveExperience(41, 2, 3), save.Roles[4].HiddenExperience["health"]);
        Assert.Equal(new PlayerSaveExperience(39, 4, 4), save.Roles[5].PrimaryExperience);
        Assert.Equal(new PlayerSaveExperience(87, 3, 1), save.Roles[5].HiddenExperience["attack"]);
        Assert.Equal(new PlayerSaveExperience(0, 3, 0), save.Roles[5].HiddenExperience["flee"]);
        Assert.Equal(new[] { 1, 0, 0, 0, 0, 0 }, save.Roles[5].Equipment);
        Assert.Equal(new[] { 65, 0 }, save.Roles[5].Magics);
        Assert.Equal(4, save.Roles[5].CoveredByRoleId);
        Assert.Equal((210, 205, 200, 195, 190), (save.Roles[5].Attack, save.Roles[5].MagicPower,
            save.Roles[5].Defense, save.Roles[5].Dexterity, save.Roles[5].FleeRate));
        Assert.Equal(new[] { 2, 0, 5 }, save.PartyRoleIds);
        Assert.Equal(new[]
        {
            new PlayerSaveInventorySlot(7, 3, 2),
            new PlayerSaveInventorySlot(65535, 0, 65535),
        }, save.Inventory);
        Assert.Equal(123456789u, save.Cash);
        Assert.Equal(new PlayerSaveLeader(-3192, 1032, 3, 1, 2), save.World.Leader);
        Assert.Equal(new PlayerSaveObject(3, 1920, 1000, 3, 0, -2, 800, 0, 0, 77, 0, 0), save.World.Objects[1]);
        Assert.Equal(new PlayerSaveSceneScript(13, 14, 40, 0), save.World.SceneScripts[1]);
        Assert.Equal(new PlayerSaveObjectScript(1, 0, 328), save.World.ObjectScripts[0]);
        Assert.Equal(19, save.World.BattleMusic);
        Assert.Equal(45, save.World.CollectValue);
        Assert.Equal(4, save.World.ScreenWave);
        Assert.Equal(3, save.World.ChaseRange);
        Assert.Equal(25, save.World.ChaseSpeedChangeCycles);
        Assert.True(save.World.NightPalette);
        Assert.Equal(new[] { 12, 34 }, save.World.Followers);
        Assert.Equal(Fixture.DefaultTrail(), save.World.Trail);
        Assert.Equal(new PlayerSaveMusic(3, 1), save.World.Music);

        Assert.Equal(Fixture.LiteralJson, Encoding.UTF8.GetString(PlayerSaveJson.EncodeToUtf8(Fixture.Save())));
    }

    [Fact]
    public void Encoding_is_deterministic_with_a_frozen_field_and_track_order()
    {
        Assert.Equal(PlayerSaveJson.EncodeToUtf8(Fixture.Save()), PlayerSaveJson.EncodeToUtf8(Fixture.Save()));
        Assert.Equal(Bytes(Fixture.LiteralJson), PlayerSaveJson.EncodeToUtf8(Fixture.Save()));
    }

    [Fact]
    public void Encoded_output_is_bom_free_compact_utf8_and_omits_an_absent_music_word()
    {
        byte[] bytes = PlayerSaveJson.EncodeToUtf8(Fixture.Save(withMusic: false));
        Assert.Equal((byte)'{', bytes[0]);
        var world = JsonNode.Parse(Encoding.UTF8.GetString(bytes))!["world"]!.AsObject();
        Assert.False(world.ContainsKey("music"),
            "an independent context that never ran setMusic omits the music key instead of writing null");
        Assert.Null(PlayerSaveJson.Decode(bytes, Fixture.Identity).World.Music);
    }

    [Fact]
    public void Rejects_pre_decode_limits_length_utf8_depth_and_truncation()
    {
        InvalidDataException lengthError = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(new byte[PlayerSaveContract.MaxFileBytes + 1], Fixture.Identity));
        Assert.Contains($"over the frozen {PlayerSaveContract.MaxFileBytes}-byte pre-decode cap", lengthError.Message);

        InvalidDataException malformed = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(new byte[PlayerSaveContract.MaxFileBytes], Fixture.Identity));
        Assert.Contains("not well-formed JSON", malformed.Message);

        InvalidDataException encoding = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(new byte[] { 0x7B, 0x22, 0x61, 0x22, 0x3A, 0xFF, 0x7D }, Fixture.Identity));
        Assert.Contains("not valid UTF-8", encoding.Message);

        InvalidDataException truncated = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Encoding.UTF8.GetBytes(Fixture.LiteralJson)[..400], Fixture.Identity));
        Assert.Contains("not well-formed JSON", truncated.Message);

        InvalidDataException deep = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Encoding.UTF8.GetBytes("[[[[[[[[1]]]]]]]]"), Fixture.Identity));
        Assert.Contains($"depth {PlayerSaveJson.MaxJsonDepth}", deep.Message);
    }

    [Fact]
    public void Rejects_v1_and_non_2_formatVersion_first_before_any_other_field_check()
    {
        // A v1 payload lacking all v2 fields and carrying a mismatched contentIdentity MUST still
        // fail on $.formatVersion FIRST (no migration, no partial decode).
        string minimalV1Payload = """{"formatVersion":1,"contentIdentity":"wrong","legacyOnlyField":123}""";
        InvalidDataException v1Error = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(minimalV1Payload), Fixture.Identity));
        Assert.StartsWith("$.formatVersion", v1Error.Message);
        Assert.Contains("never migrates", v1Error.Message);

        InvalidDataException missing = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"formatVersion\":2,", "")), Fixture.Identity));
        Assert.StartsWith("$.formatVersion", missing.Message);

        InvalidDataException future = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"formatVersion\":2,", "\"formatVersion\":3,\"futureField\":1,")), Fixture.Identity));
        Assert.StartsWith("$.formatVersion", future.Message);
        Assert.Contains("never migrates", future.Message);

        InvalidDataException stringVersion = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"formatVersion\":2,", "\"formatVersion\":\"2\",")), Fixture.Identity));
        Assert.StartsWith("$.formatVersion", stringVersion.Message);

        InvalidDataException fractional = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"saveSlot\":2,", "\"saveSlot\":2.5,")), Fixture.Identity));
        Assert.StartsWith("$.saveSlot", fractional.Message);
        Assert.Contains("integer", fractional.Message);

        InvalidDataException mismatch = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson), "story/scene12@sha256:5e7f2c"));
        Assert.StartsWith("$.contentIdentity", mismatch.Message);
        Assert.Contains("modern-context/first-battle@sha256:9f2c", mismatch.Message);
        Assert.Contains("story/scene12@sha256:5e7f2c", mismatch.Message);
        Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson), "Modern-Context/First-Battle@sha256:9f2c"));

        InvalidDataException noExpected = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson), "  "));
        Assert.StartsWith("$.contentIdentity", noExpected.Message);
        Assert.Throws<InvalidDataException>(() => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson), null!));

        InvalidDataException blank = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(Fixture.Identity, "")), Fixture.Identity));
        Assert.StartsWith("$.contentIdentity", blank.Message);
    }

    [Fact]
    public void Rejects_duplicate_keys_unknown_fields_and_explicitly_excluded_fields()
    {
        InvalidDataException duplicateRoot = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"saveSlot\":2,", "\"saveSlot\":2,\"saveSlot\":3,")), Fixture.Identity));
        Assert.Contains("duplicate", duplicateRoot.Message);
        Assert.Contains("saveSlot", duplicateRoot.Message);

        InvalidDataException duplicateNested = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"value\":87,\"level\":3,\"count\":1}", "\"value\":87,\"level\":3,\"count\":1,\"count\":2}")), Fixture.Identity));
        Assert.Contains("duplicate", duplicateNested.Message);

        // Classic rules explicitly exclude bBattleSpeed; transient sWaveProgression is also excluded.
        InvalidDataException battleSpeedRoot = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"cash\":123456789", "\"cash\":123456789,\"bBattleSpeed\":2")), Fixture.Identity));
        Assert.Contains("unknown field 'bBattleSpeed'", battleSpeedRoot.Message);

        InvalidDataException battleSpeedWorld = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"battlefield\":7,", "\"battlefield\":7,\"bBattleSpeed\":2,")), Fixture.Identity));
        Assert.Contains("unknown field 'bBattleSpeed'", battleSpeedWorld.Message);

        InvalidDataException waveProgression = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"screenWave\":4,", "\"screenWave\":4,\"sWaveProgression\":1,")), Fixture.Identity));
        Assert.Contains("unknown field 'sWaveProgression'", waveProgression.Message);

        InvalidDataException unknownRole = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"coveredByRoleId\":4,", "\"coveredByRoleId\":4,\"bonus\":1,")), Fixture.Identity));
        Assert.Contains("unknown field 'bonus'", unknownRole.Message);

        InvalidDataException missingTriggerIdle = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(",\"triggerIdleCount\":11", "")), Fixture.Identity));
        Assert.Contains("triggerIdleCount", missingTriggerIdle.Message);

        InvalidDataException missingMapId = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"mapId\":10,", "")), Fixture.Identity));
        Assert.Contains("mapId", missingMapId.Message);
    }

    [Fact]
    public void Rejects_wrong_types_dimensions_and_collection_caps_at_decode_stage()
    {
        InvalidDataException wrongType = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"hp\":90,", "\"hp\":\"90\",")), Fixture.Identity));
        Assert.StartsWith("$.roles[0].hp", wrongType.Message);
        Assert.Contains("integer", wrongType.Message);

        InvalidDataException nightPaletteInt = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"nightPalette\":true,", "\"nightPalette\":1,")), Fixture.Identity));
        Assert.StartsWith("$.world.nightPalette", nightPaletteInt.Message);
        Assert.Contains("boolean", nightPaletteInt.Message);

        InvalidDataException tooManyFollowers = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"followers\":[12,34],", "\"followers\":[12,34,56],")), Fixture.Identity));
        Assert.StartsWith("$.world.followers", tooManyFollowers.Message);

        InvalidDataException shortTrail = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                ",{\"x\":-32,\"y\":64,\"direction\":0}", "")), Fixture.Identity));
        Assert.StartsWith("$.world.trail", shortTrail.Message);
        Assert.Contains("5", shortTrail.Message);

        InvalidDataException notArray = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"partyRoleIds\":[2,0,5]", "\"partyRoleIds\":7")), Fixture.Identity));
        Assert.StartsWith("$.partyRoleIds", notArray.Message);

        InvalidDataException fourMembers = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"partyRoleIds\":[2,0,5]", "\"partyRoleIds\":[2,0,5,1]")), Fixture.Identity));
        Assert.StartsWith("$.partyRoleIds", fourMembers.Message);

        InvalidDataException shortEquipment = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"equipment\":[0,0,0,0,0,0],\"magics\":[]", "\"equipment\":[0,0,0,0,0],\"magics\":[]")), Fixture.Identity));
        Assert.StartsWith("$.roles[0].equipment", shortEquipment.Message);

        InvalidDataException longMagics = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"magics\":[65,0]", "\"magics\":[" + string.Join(",", Enumerable.Repeat("65", 33)) + "]")), Fixture.Identity));
        Assert.StartsWith("$.roles[5].magics", longMagics.Message);
        Assert.Contains("32", longMagics.Message);

        InvalidDataException nullMusic = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"music\":{\"musicId\":3,\"mode\":1}", "\"music\":null")), Fixture.Identity));
        Assert.StartsWith("$.world.music", nullMusic.Message);
    }

    [Fact]
    public void Rejects_out_of_domain_values_fail_closed_with_locatable_diagnostics()
    {
        InvalidDataException amount = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"amount\":3,", "\"amount\":100,")), Fixture.Identity));
        Assert.StartsWith("$.inventory.amount", amount.Message);

        InvalidDataException direction = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "\"direction\":3,\"layer\":1", "\"direction\":4,\"layer\":1")), Fixture.Identity));
        Assert.StartsWith("$.world.leader.direction", direction.Message);

        InvalidDataException trailDir = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace(
                "{\"x\":-32,\"y\":64,\"direction\":0}", "{\"x\":-32,\"y\":64,\"direction\":4}")), Fixture.Identity));
        Assert.StartsWith("$.world.trail.direction", trailDir.Message);

        InvalidDataException zeroFollower = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"followers\":[12,34],", "\"followers\":[0],")), Fixture.Identity));
        Assert.StartsWith("$.world.followers", zeroFollower.Message);

        InvalidDataException badBattleMusic = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"battleMusic\":19,", "\"battleMusic\":65536,")), Fixture.Identity));
        Assert.StartsWith("$.world.battleMusic", badBattleMusic.Message);

        InvalidDataException badCollectValue = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"collectValue\":45,", "\"collectValue\":-1,")), Fixture.Identity));
        Assert.StartsWith("$.world.collectValue", badCollectValue.Message);

        InvalidDataException cash = Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"cash\":123456789", "\"cash\":4294967296")), Fixture.Identity));
        Assert.StartsWith("$.cash", cash.Message);
        Assert.Contains("4294967295", cash.Message);
    }

    [Fact]
    public void Sparse_role_sounds_keep_their_flat_v2_names_zero_and_word_limits()
    {
        var document = JsonNode.Parse(Fixture.LiteralJson)!;
        var role = document["roles"]![0]!.AsObject();
        role["dyingSound"] = 65535;
        role["weaponSound"] = 0;
        role["attackSound"] = 17;

        var save = PlayerSaveJson.Decode(Bytes(document.ToJsonString()), Fixture.Identity);
        Assert.Null(save.Roles[0].DeathSound);
        Assert.Equal(17, save.Roles[0].AttackSound);
        Assert.Equal(0, save.Roles[0].WeaponSound);
        Assert.Equal(65535, save.Roles[0].DyingSound);
        var encoded = JsonNode.Parse(PlayerSaveJson.EncodeToUtf8(save))!;
        Assert.True(JsonNode.DeepEquals(role, encoded["roles"]![0]));

        role["weaponSound"] = 65536;
        Assert.Contains("weaponSound", Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(document.ToJsonString()), Fixture.Identity)).Message);
    }

    [Fact]
    public void Round_trips_m10_optional_fields_and_keeps_legacy_v2_json_backward_compatible()
    {
        // 1. Legacy M7/M8/M9 V2 JSON omitting spriteNum, layer, partyOffsetX, partyOffsetY decodes cleanly.
        PlayerSaveV2 legacy = PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson), Fixture.Identity);
        Assert.Equal(2, legacy.FormatVersion);
        Assert.All(legacy.Roles, r => Assert.Null(r.SpriteNum));
        Assert.All(legacy.Roles, r => Assert.Null(r.BattleSprite));
        Assert.All(legacy.World.Objects, o => Assert.Null(o.Layer));
        Assert.Null(legacy.World.PartyOffsetX);
        Assert.Null(legacy.World.PartyOffsetY);

        // 2. Populated M10-A9 optional fields round-trip deterministically without changing formatVersion.
        var baseSave = Fixture.Save();
        var rolesWithSprites = baseSave.Roles.Select((r, idx) => new PlayerSaveRole(
            r.RoleId, r.Level, r.Hp, r.MaxHp, r.Mp, r.MaxMp, r.PrimaryExperience, r.HiddenExperience,
            r.Equipment, r.Magics, r.CoveredByRoleId, r.Attack, r.MagicPower, r.Defense, r.Dexterity, r.FleeRate,
            spriteNum: idx == 0 ? 21 : idx == 1 ? 0 : null,
            battleSprite: idx == 1 ? 1 : idx == 2 ? 2 : null)).ToArray();
        var objectsWithLayers = new[]
        {
            new PlayerSaveObject(60, 1450, 898, 2, 1, 1, 0, 1, 392, 0, 5, 11, layer: 16),
            new PlayerSaveObject(3, 1920, 1000, 3, 0, -2, 800, 0, 0, 77, 0, 0, layer: -4),
        };
        var worldWithOffsets = new PlayerSaveWorld(
            baseSave.World.SceneId, baseSave.World.Leader, objectsWithLayers,
            baseSave.World.SceneScripts, baseSave.World.ObjectScripts, baseSave.World.Battlefield,
            baseSave.World.Music, baseSave.World.BattleMusic, baseSave.World.CollectValue,
            baseSave.World.ScreenWave, baseSave.World.ChaseRange, baseSave.World.ChaseSpeedChangeCycles,
            baseSave.World.NightPalette, baseSave.World.Followers, baseSave.World.Trail,
            partyOffsetX: 128, partyOffsetY: -24);
        var save = new PlayerSaveV2(2, 2, 9, Fixture.Identity, rolesWithSprites, baseSave.PartyRoleIds,
            baseSave.Inventory, baseSave.Cash, worldWithOffsets);

        byte[] encoded = PlayerSaveJson.EncodeToUtf8(save);
        PlayerSaveV2 decoded = PlayerSaveJson.Decode(encoded, Fixture.Identity);
        Assert.Equal(2, decoded.FormatVersion);
        Assert.Equal(21, decoded.Roles[0].SpriteNum);
        Assert.Equal(0, decoded.Roles[1].SpriteNum);
        Assert.Null(decoded.Roles[2].SpriteNum);
        Assert.Null(decoded.Roles[0].BattleSprite);
        Assert.Equal(1, decoded.Roles[1].BattleSprite);
        Assert.Equal(2, decoded.Roles[2].BattleSprite);
        Assert.Equal(16, decoded.World.Objects[0].Layer);
        Assert.Equal(-4, decoded.World.Objects[1].Layer);
        Assert.Equal(128, decoded.World.PartyOffsetX);
        Assert.Equal(-24, decoded.World.PartyOffsetY);
        Assert.Equal(encoded, PlayerSaveJson.EncodeToUtf8(decoded));

        // 3. Invalid JSON types / null literals for optional fields reject fail-closed.
        Assert.StartsWith("$.roles[0].spriteNum", Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"fleeRate\":8}", "\"fleeRate\":8,\"spriteNum\":null}")), Fixture.Identity)).Message);
        Assert.StartsWith("$.world.objects[0].layer", Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"triggerIdleCount\":11}", "\"triggerIdleCount\":11,\"layer\":\"2\"}")), Fixture.Identity)).Message);
        Assert.StartsWith("$.world.partyOffsetX", Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"music\":{\"musicId\":3,\"mode\":1}}", "\"music\":{\"musicId\":3,\"mode\":1},\"partyOffsetX\":null}")), Fixture.Identity)).Message);
        Assert.StartsWith("$.world.partyOffsetY", Assert.Throws<InvalidDataException>(
            () => PlayerSaveJson.Decode(Bytes(Fixture.LiteralJson.Replace("\"music\":{\"musicId\":3,\"mode\":1}}", "\"music\":{\"musicId\":3,\"mode\":1},\"partyOffsetY\":40000}")), Fixture.Identity)).Message);
    }

    private static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);

    private static class Fixture
    {
        public const string Identity = "modern-context/first-battle@sha256:9f2c";

        public const string LiteralJson =
            """{"formatVersion":2,"saveSlot":2,"savedTimes":9,"contentIdentity":"modern-context/first-battle@sha256:9f2c","roles":[{"roleId":0,"level":1,"hp":90,"maxHp":90,"mp":12,"maxMp":30,"primaryExperience":{"value":0,"level":1,"count":0},"hiddenExperience":{},"equipment":[0,0,0,0,0,0],"magics":[],"coveredByRoleId":0,"attack":12,"magicPower":11,"defense":10,"dexterity":9,"fleeRate":8},{"roleId":1,"level":7,"hp":100,"maxHp":100,"mp":20,"maxMp":20,"primaryExperience":{"value":10,"level":2,"count":3},"hiddenExperience":{},"equipment":[0,0,0,0,0,0],"magics":[],"coveredByRoleId":0,"attack":22,"magicPower":21,"defense":20,"dexterity":19,"fleeRate":18},{"roleId":2,"level":33,"hp":110,"maxHp":120,"mp":5,"maxMp":5,"primaryExperience":{"value":20,"level":3,"count":4},"hiddenExperience":{},"equipment":[0,0,0,0,0,0],"magics":[65],"coveredByRoleId":0,"attack":32,"magicPower":31,"defense":30,"dexterity":29,"fleeRate":28},{"roleId":3,"level":40,"hp":0,"maxHp":480,"mp":0,"maxMp":10,"primaryExperience":{"value":30,"level":4,"count":5},"hiddenExperience":{},"equipment":[0,0,0,0,0,0],"magics":[],"coveredByRoleId":0,"attack":42,"magicPower":41,"defense":40,"dexterity":39,"fleeRate":38},{"roleId":4,"level":50,"hp":55,"maxHp":66,"mp":7,"maxMp":8,"primaryExperience":{"value":40,"level":5,"count":6},"hiddenExperience":{"health":{"value":41,"level":2,"count":3}},"equipment":[0,0,1,0,0,0],"magics":[],"coveredByRoleId":0,"attack":52,"magicPower":51,"defense":50,"dexterity":49,"fleeRate":48},{"roleId":5,"level":99,"hp":1,"maxHp":65535,"mp":0,"maxMp":65535,"primaryExperience":{"value":39,"level":4,"count":4},"hiddenExperience":{"attack":{"value":87,"level":3,"count":1},"flee":{"value":0,"level":3,"count":0}},"equipment":[1,0,0,0,0,0],"magics":[65,0],"coveredByRoleId":4,"attack":210,"magicPower":205,"defense":200,"dexterity":195,"fleeRate":190}],"partyRoleIds":[2,0,5],"inventory":[{"itemId":7,"amount":3,"amountInUse":2},{"itemId":65535,"amount":0,"amountInUse":65535}],"cash":123456789,"world":{"sceneId":12,"leader":{"x":-3192,"y":1032,"direction":3,"layer":1,"stepPhase":2},"objects":[{"objectId":60,"x":1450,"y":898,"direction":2,"currentFrame":1,"state":1,"vanishTime":0,"triggerMode":1,"triggerEntry":392,"autoEntry":0,"autoIdleCount":5,"triggerIdleCount":11},{"objectId":3,"x":1920,"y":1000,"direction":3,"currentFrame":0,"state":-2,"vanishTime":800,"triggerMode":0,"triggerEntry":0,"autoEntry":77,"autoIdleCount":0,"triggerIdleCount":0}],"sceneScripts":[{"sceneId":12,"mapId":10,"onEnterEntry":4,"onTeleportEntry":9},{"sceneId":13,"mapId":14,"onEnterEntry":40,"onTeleportEntry":0}],"objectScripts":[{"objectId":1,"slotIndex":0,"entry":328},{"objectId":60,"slotIndex":1,"entry":0}],"battlefield":7,"battleMusic":19,"collectValue":45,"screenWave":4,"chaseRange":3,"chaseSpeedChangeCycles":25,"nightPalette":true,"followers":[12,34],"trail":[{"x":160,"y":112,"direction":0},{"x":144,"y":104,"direction":1},{"x":128,"y":96,"direction":2},{"x":112,"y":88,"direction":3},{"x":-32,"y":64,"direction":0}],"music":{"musicId":3,"mode":1}}}""";

        public static IReadOnlyList<PlayerSaveTrailSlot> DefaultTrail() => new PlayerSaveTrailSlot[]
        {
            new(160, 112, 0), new(144, 104, 1), new(128, 96, 2), new(112, 88, 3), new(-32, 64, 0),
        };

        public static PlayerSaveV2 Save(bool withMusic = true)
        {
            var roles = new PlayerSaveRole[]
            {
                new(0, 1, 90, 90, 12, 30, new PlayerSaveExperience(0, 1, 0), Tracks(),
                    new[] { 0, 0, 0, 0, 0, 0 }, Array.Empty<int>(), 0, 12, 11, 10, 9, 8),
                new(1, 7, 100, 100, 20, 20, new PlayerSaveExperience(10, 2, 3), Tracks(),
                    new[] { 0, 0, 0, 0, 0, 0 }, Array.Empty<int>(), 0, 22, 21, 20, 19, 18),
                new(2, 33, 110, 120, 5, 5, new PlayerSaveExperience(20, 3, 4), Tracks(),
                    new[] { 0, 0, 0, 0, 0, 0 }, new[] { 65 }, 0, 32, 31, 30, 29, 28),
                new(3, 40, 0, 480, 0, 10, new PlayerSaveExperience(30, 4, 5), Tracks(),
                    new[] { 0, 0, 0, 0, 0, 0 }, Array.Empty<int>(), 0, 42, 41, 40, 39, 38),
                new(4, 50, 55, 66, 7, 8, new PlayerSaveExperience(40, 5, 6),
                    Tracks(("health", new PlayerSaveExperience(41, 2, 3))),
                    new[] { 0, 0, 1, 0, 0, 0 }, Array.Empty<int>(), 0, 52, 51, 50, 49, 48),
                new(5, 99, 1, 65535, 0, 65535, new PlayerSaveExperience(39, 4, 4),
                    Tracks(("flee", new PlayerSaveExperience(0, 3, 0)), ("attack", new PlayerSaveExperience(87, 3, 1))),
                    new[] { 1, 0, 0, 0, 0, 0 }, new[] { 65, 0 }, 4, 210, 205, 200, 195, 190),
            };
            var world = new PlayerSaveWorld(12, new PlayerSaveLeader(-3192, 1032, 3, 1, 2),
                new[]
                {
                    new PlayerSaveObject(60, 1450, 898, 2, 1, 1, 0, 1, 392, 0, 5, 11),
                    new PlayerSaveObject(3, 1920, 1000, 3, 0, -2, 800, 0, 0, 77, 0, 0),
                },
                new[] { new PlayerSaveSceneScript(12, 10, 4, 9), new PlayerSaveSceneScript(13, 14, 40, 0) },
                new[] { new PlayerSaveObjectScript(1, 0, 328), new PlayerSaveObjectScript(60, 1, 0) },
                7, withMusic ? new PlayerSaveMusic(3, 1) : null,
                battleMusic: 19, collectValue: 45, screenWave: 4, chaseRange: 3,
                chaseSpeedChangeCycles: 25, nightPalette: true, followers: new[] { 12, 34 },
                trail: DefaultTrail());
            return new PlayerSaveV2(2, 2, 9, Identity, roles, new[] { 2, 0, 5 },
                new[] { new PlayerSaveInventorySlot(7, 3, 2), new PlayerSaveInventorySlot(65535, 0, 65535) },
                123456789, world);
        }

        private static IReadOnlyDictionary<string, PlayerSaveExperience> Tracks(
            params (string Name, PlayerSaveExperience Experience)[] entries)
        {
            var tracks = new Dictionary<string, PlayerSaveExperience>(StringComparer.Ordinal);
            foreach ((string name, PlayerSaveExperience experience) in entries) tracks.Add(name, experience);
            return tracks;
        }
    }
}
