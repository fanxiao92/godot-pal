using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class CampaignDataExporterTests
{
    [Fact]
    public void BuildFromChunks_exports_all_six_roles_with_role5_nonzero_equipment_alchemy_and_words()
    {
        // 25 WIN95 object records (25 * 14 = 350 bytes; 350 % 14 == 0, 350 % 12 != 0 -> Win95)
        byte[] objects = new byte[25 * 14];
        // Player objects 1..6 (role 0..5 nameWord)
        for (int r = 0; r < 6; r++)
        {
            WriteWord(objects, (r + 1) * 7 + 2, (ushort)(100 + r)); // scriptOnFriendDeath
            WriteWord(objects, (r + 1) * 7 + 3, (ushort)(200 + r)); // scriptOnDying
        }
        // Item objects 10..12
        WriteWord(objects, 10 * 7 + 0, 51);  // bitmap
        WriteWord(objects, 10 * 7 + 1, 250); // price
        WriteWord(objects, 10 * 7 + 3, 310); // scriptOnEquip
        WriteWord(objects, 10 * 7 + 6, 0x0013); // flags
        WriteWord(objects, 11 * 7 + 0, 52);
        WriteWord(objects, 11 * 7 + 1, 500);
        WriteWord(objects, 12 * 7 + 0, 53);
        WriteWord(objects, 12 * 7 + 1, 800);
        // Magic objects 15..16
        WriteWord(objects, 15 * 7 + 0, 0);   // magicId 0
        WriteWord(objects, 15 * 7 + 6, 0x0007);
        WriteWord(objects, 16 * 7 + 0, 1);   // magicId 1 (summon)
        WriteWord(objects, 16 * 7 + 6, 0x001F);
        // Enemy objects 18..19
        WriteWord(objects, 18 * 7 + 0, 0);   // enemyId 0
        WriteWord(objects, 18 * 7 + 1, 25);  // resistanceToSorcery
        WriteWord(objects, 19 * 7 + 0, 1);   // enemyId 1
        // Poison object 20 (referenced by script opcode 0x0028)
        WriteWord(objects, 20 * 7 + 0, 3);   // poisonLevel
        WriteWord(objects, 20 * 7 + 1, 4);   // color
        WriteWord(objects, 20 * 7 + 2, 701); // playerScript
        WriteWord(objects, 20 * 7 + 4, 702); // enemyScript
        // Undetermined object 24 (still preserves all 7 raw words!)
        WriteWord(objects, 24 * 7 + 0, 0x1234);
        WriteWord(objects, 24 * 7 + 6, 0x5678);

        // Script chunk referencing poison object 20 via opcode 0x0028
        byte[] scripts = new byte[8];
        WriteWord(scripts, 0, 0x0028);
        WriteWord(scripts, 2, 20);

        // Stores: store 0 (0x0034 alchemy output table) + store 1 (shop)
        byte[] stores = new byte[2 * 18];
        WriteWord(stores, 0, 10);
        WriteWord(stores, 1, 11);
        WriteWord(stores, 8, 12); // boundary 9th alchemy slot
        WriteWord(stores, 9, 11); // store 1 slot 0

        // Enemies: 2 records (70 bytes each = 35 WORDs)
        byte[] enemies = new byte[2 * 70];
        // Enemy 0: normal + collectValue + steal + negative deathSound
        WriteWord(enemies, 6, unchecked((ushort)(short)-1)); // attackSound = -1
        WriteWord(enemies, 9, unchecked((ushort)(short)-2)); // deathSound = -2
        WriteWord(enemies, 11, 320); // health
        WriteWord(enemies, 12, 45);  // exp
        WriteWord(enemies, 13, 80);  // cash
        WriteWord(enemies, 14, 7);   // level
        WriteWord(enemies, 15, 0xFFFF); // magicId = no magic
        WriteWord(enemies, 19, 10);  // stealItemId
        WriteWord(enemies, 20, 2);   // stealItemCount
        WriteWord(enemies, 33, 1);   // dualMove
        WriteWord(enemies, 34, 6);   // collectValue
        // Enemy 1: attackEquivItemId + magicId
        WriteWord(enemies, 35 + 11, 999);
        WriteWord(enemies, 35 + 15, 15); // magicId = object 15
        WriteWord(enemies, 35 + 16, 40); // magicRate
        WriteWord(enemies, 35 + 17, 12); // attackEquivItemId
        WriteWord(enemies, 35 + 18, 30); // attackEquivItemRate
        WriteWord(enemies, 35 + 34, 9);  // collectValue

        // Enemy teams: 2 teams (10 bytes each = 5 WORDs)
        byte[] teams = new byte[2 * 10];
        WriteWord(teams, 0, 18);
        WriteWord(teams, 1, 0);      // empty slot kept
        WriteWord(teams, 2, 0xFFFF); // skip
        WriteWord(teams, 3, 19);
        WriteWord(teams, 4, 0xFFFF);
        WriteWord(teams, 5, 19);

        // PlayerRoles: 900 bytes (450 WORDs), all 6 roles 0..5 including role 5 (盖罗娇/巫后) + non-zero equipment
        byte[] roles = new byte[900];
        for (int r = 0; r < 6; r++)
        {
            WriteWord(roles, 0 + r, (ushort)(r + 1));       // avatar
            WriteWord(roles, 6 + r, (ushort)(r + 10));      // battleSprite
            WriteWord(roles, 12 + r, (ushort)(r + 20));     // spriteNum
            WriteWord(roles, 18 + r, (ushort)(r + 1));      // name (player object 1..6)
            WriteWord(roles, 36 + r, (ushort)(r + 1));      // level
            WriteWord(roles, 42 + r, (ushort)(100 + r * 50)); // maxHp
            WriteWord(roles, 48 + r, (ushort)(40 + r * 20));  // maxMp
            WriteWord(roles, 54 + r, (ushort)(100 + r * 50)); // hp
            WriteWord(roles, 60 + r, (ushort)(40 + r * 20));  // mp
            // Non-zero initial equipment on slot 0 (head/body) and slot 2 (weapon), especially on role 5!
            WriteWord(roles, 66 + 0 * 6 + r, 10);
            WriteWord(roles, 66 + 2 * 6 + r, 11);
            WriteWord(roles, 192 + 0 * 6 + r, 15);          // learned magic slot 0
            WriteWord(roles, 384 + r, 3);                   // walkFrames
            WriteWord(roles, 390 + r, 16);                  // cooperativeMagic
        }
        // Role 5 specific stats
        WriteWord(roles, 102 + 5, 222); // attackStrength[5]
        WriteWord(roles, 108 + 5, 333); // magicStrength[5]
        WriteWord(roles, 408 + 5, 44);  // deathSound[5]

        // Magics: 2 records (32 bytes each = 16 WORDs)
        byte[] magics = new byte[2 * 32];
        // Magic 0: normal offensive (type 0 -> layerOffset = -5, speed = -2, sound = -1)
        WriteWord(magics, 0, 12); // effect
        WriteWord(magics, 1, 0);  // type
        WriteWord(magics, 4, unchecked((ushort)(short)-5)); // layerOffset
        WriteWord(magics, 5, unchecked((ushort)(short)-2)); // speed
        WriteWord(magics, 12, 8);   // costMp
        WriteWord(magics, 13, 120); // baseDamage
        WriteWord(magics, 15, unchecked((ushort)(short)-1)); // sound
        // Magic 1: summon (type 9 -> summonEffect = 7)
        WriteWord(magics, 16 + 0, 22);
        WriteWord(magics, 16 + 1, 9);
        WriteWord(magics, 16 + 4, 7); // summonEffect
        WriteWord(magics, 16 + 12, 35);
        WriteWord(magics, 16 + 13, 400);

        // BattleFields: 2 records (12 bytes each = 6 WORDs)
        byte[] battleFields = new byte[2 * 12];
        WriteWord(battleFields, 0, 3); // screenWave
        WriteWord(battleFields, 1, unchecked((ushort)(short)-4)); // magicEffect[0]
        WriteWord(battleFields, 5, 6); // magicEffect[4]

        // LevelUpMagic: 2 rows (20 bytes each = 10 WORDs, 5 role columns)
        byte[] levelUpMagic = new byte[2 * 20];
        WriteWord(levelUpMagic, 0, 3);  // row 0, role 0 level
        WriteWord(levelUpMagic, 1, 15); // row 0, role 0 magicId
        WriteWord(levelUpMagic, 8, 12); // row 0, role 4 level
        WriteWord(levelUpMagic, 9, 16); // row 0, role 4 magicId

        // BattleEffectIndex: 40 bytes (10 * 2 WORDs)
        byte[] battleEffectIndex = new byte[40];
        WriteWord(battleEffectIndex, 0, 1);
        WriteWord(battleEffectIndex, 1, 2);
        WriteWord(battleEffectIndex, 18, 9);
        WriteWord(battleEffectIndex, 19, 10);

        // EnemyPos: 100 bytes (5 * 5 * 2 WORDs)
        byte[] enemyPos = new byte[100];
        WriteWord(enemyPos, 0, 160); // [0][0].x
        WriteWord(enemyPos, 1, 100); // [0][0].y
        WriteWord(enemyPos, 48, 280); // [4][4].x
        WriteWord(enemyPos, 49, 150); // [4][4].y

        // LevelUpExp: 200 bytes (100 WORDs)
        byte[] levelUpExp = new byte[200];
        WriteWord(levelUpExp, 1, 25);
        WriteWord(levelUpExp, 99, 32000);

        byte[] chsSlf = Encoding.UTF8.GetBytes("""
            [BEGIN WORDS]
            # comment line
            1=李逍遥
            6=巫后
            42=获得
            [END WORDS]
            [BEGIN MESSAGE] 61
            hello
            [END MESSAGE] 62
            """);
        byte[] engSlf = Encoding.UTF8.GetBytes("""
            [BEGIN WORDS]
            1=Li Xiaoyao
            6=Empress
            42=Obtained
            [END WORDS]
            """);
        // WORD.DAT: 2 records (20 bytes): record 0 valid ASCII padded with spaces, record 1 raw non-UTF-8 GBK bytes
        byte[] wordDat = new byte[20];
        Encoding.ASCII.GetBytes("Sword     ").CopyTo(wordDat, 0);
        byte[] gbkSample = [0xC0, 0xEE, 0xE5, 0xD0, 0xD2, 0xA3, 0x20, 0x20, 0x20, 0x20];
        gbkSample.CopyTo(wordDat, 10);

        JsonObject doc = CampaignDataExporter.BuildFromChunks(
            objects, scripts, stores, enemies, teams, roles, magics, battleFields,
            levelUpMagic, battleEffectIndex, enemyPos, levelUpExp,
            [new CampaignSourceFile("SSS.MKF", new string('a', 64)), new CampaignSourceFile("DATA.MKF", new string('b', 64))],
            chsSlf, engSlf, wordDat);

        CampaignDataExporter.ValidateDocument(doc);

        Assert.Equal("win95", doc["objectVariant"]!.GetValue<string>());
        JsonArray outRoles = doc["roles"]!.AsArray();
        Assert.Equal(6, outRoles.Count);
        // Verify role 5 (index 5) and non-zero initial equipment
        JsonObject role5 = outRoles[5]!.AsObject();
        Assert.Equal(5, role5["roleId"]!.GetValue<int>());
        Assert.Equal(6, role5["nameWord"]!.GetValue<int>());
        Assert.Equal(222, role5["attackStrength"]!.GetValue<int>());
        Assert.Equal(333, role5["magicStrength"]!.GetValue<int>());
        Assert.Equal(44, role5["deathSound"]!.GetValue<int>());
        Assert.Equal(10, role5["equipment"]![0]!.GetValue<int>());
        Assert.Equal(11, role5["equipment"]![2]!.GetValue<int>());
        Assert.Empty(role5["levelUpMagics"]!.AsArray());
        // Role 0 & role 4 have level-up magics
        Assert.Equal(2, outRoles[0]!["levelUpMagics"]!.AsArray().Count);
        Assert.Equal(15, outRoles[0]!["levelUpMagics"]![0]!["magicId"]!.GetValue<int>());
        Assert.Equal(16, outRoles[4]!["levelUpMagics"]![0]!["magicId"]!.GetValue<int>());

        // Store 0 alchemy table
        Assert.Equal(10, doc["stores"]![0]!["items"]![0]!.GetValue<int>());
        Assert.Equal(12, doc["stores"]![0]!["items"]![8]!.GetValue<int>());

        // Enemies
        Assert.Equal(-1, doc["enemies"]![0]!["attackSound"]!.GetValue<int>());
        Assert.Equal(0xFFFF, doc["enemies"]![0]!["magicId"]!.GetValue<int>());
        Assert.Equal(1, doc["enemies"]![0]!["dualMove"]!.GetValue<int>());
        Assert.Equal(6, doc["enemies"]![0]!["collectValue"]!.GetValue<int>());
        Assert.Equal(12, doc["enemies"]![1]!["attackEquivItemId"]!.GetValue<int>());

        // Magics
        Assert.Equal(-5, doc["magics"]![0]!["layerOffset"]!.GetValue<int>());
        Assert.Equal(0, doc["magics"]![0]!["summonEffect"]!.GetValue<int>());
        Assert.Equal(7, doc["magics"]![1]!["summonEffect"]!.GetValue<int>());
        Assert.Equal(0, doc["magics"]![1]!["layerOffset"]!.GetValue<int>());

        // BattleField negative elemental modifier
        Assert.Equal(-4, doc["battleFields"]![0]!["magicEffect"]![0]!.GetValue<int>());

        // Objects preserve views + lossless rawWords (including undetermined)
        Assert.Equal("poison", doc["objects"]![20]!["view"]!.GetValue<string>());
        Assert.Equal("undetermined", doc["objects"]![24]!["view"]!.GetValue<string>());
        Assert.Equal(0x1234, doc["objects"]![24]!["rawWords"]![0]!.GetValue<int>());
        Assert.Equal(0x5678, doc["objects"]![24]!["rawWords"]![6]!.GetValue<int>());

        // Words
        Assert.Equal("巫后", doc["words"]!["zhHans"]![1]!["text"]!.GetValue<string>());
        Assert.Equal("Empress", doc["words"]!["en"]![1]!["text"]!.GetValue<string>());
        Assert.Equal("Sword", doc["words"]!["wordDat"]![0]!["text"]!.GetValue<string>());
        Assert.Equal("", doc["words"]!["wordDat"]![1]!["text"]!.GetValue<string>());
        Assert.Equal(Convert.ToHexStringLower(gbkSample), doc["words"]!["wordDat"]![1]!["rawHex"]!.GetValue<string>());
    }

    [Fact]
    public void ParseSlfWords_rejects_unterminated_section_and_invalid_id()
    {
        Assert.Throws<InvalidDataException>(() =>
            CampaignDataExporter.ParseSlfWords("[BEGIN WORDS]\n1=abc\n", "m_chs.slf"));
        Assert.Throws<InvalidDataException>(() =>
            CampaignDataExporter.ParseSlfWords("[BEGIN WORDS]\n70000=overflow\n[END WORDS]\n", "m_chs.slf"));
    }

    private static void WriteWord(byte[] buffer, int wordIndex, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(wordIndex * 2), value);
}
