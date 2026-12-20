using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using GdUnit4;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>Regression tests proving undetermined campaign objects referenced by scripts or role tables
/// are safely promoted into runtime Item/Magic views without loosening conflict checks.</summary>
[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Smoke")]
public class NativeCampaignObjectPromotionTests
{
    [TestCase(Timeout = 10000)]
    public void Script_and_levelup_references_promote_undetermined_items_and_magics()
    {
        var file = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["fileId"] = "promo",
            ["entries"] = JsonNode.Parse("""[{"id":"run","owner":{"type":"eventObject","id":1},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}]""")!,
            ["commands"] = new JsonArray(
                JsonNode.Parse("""{"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}}""")!,
                JsonNode.Parse("""{"label":"L0001","op":"addItem","itemId":272,"count":1,"next":"L0002","source":{"index":1,"opcode":31,"operands":[272,1,0]}}""")!,
                JsonNode.Parse("""{"label":"L0002","op":"addMagic","magicId":345,"roleOperand":0,"next":"L0003","source":{"index":2,"opcode":85,"operands":[345,0,0]}}""")!,
                JsonNode.Parse("""{"label":"L0003","op":"addItem","itemId":901,"count":1,"next":"L0004","source":{"index":3,"opcode":31,"operands":[901,1,0]}}""")!,
                JsonNode.Parse("""{"label":"L0004","op":"addMagic","magicId":901,"roleOperand":0,"next":"L0005","source":{"index":4,"opcode":85,"operands":[901,0,0]}}""")!,
                JsonNode.Parse("""{"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}""")!)
        };
        var index = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF",
                ["chunk"] = 4,
                ["byteOrder"] = "little",
                ["instructionCount"] = 6,
                ["byteLength"] = 48,
                ["sha256"] = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            ["files"] = new JsonArray("promo")
        };
        var events = TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["promo"] = file.ToJsonString() });

        var data = new PalCampaignData
        {
            Roles =
            {
                new PalCampaignRole
                {
                    RoleId = 0,
                    Level = 1,
                    MaxHp = 100,
                    Hp = 100,
                    MaxMp = 50,
                    Mp = 50,
                    LevelUpMagicLevels = [3],
                    LevelUpMagicIds = [346],
                }
            },
            Magics =
            {
                new PalCampaignMagic { MagicId = 10, CostMp = 7 },
                new PalCampaignMagic { MagicId = 11, CostMp = 12 },
            },
            Objects =
            {
                new PalCampaignObject { ObjectId = 272, View = "undetermined", RawWords = [110, 0, 39647, 0, 0, 40645, 17] },
                new PalCampaignObject { ObjectId = 345, View = "undetermined", RawWords = [10, 0, 0, 43234, 0, 0, 10] },
                new PalCampaignObject { ObjectId = 346, View = "undetermined", RawWords = [11, 0, 0, 0, 0, 0, 3] },
                new PalCampaignObject { ObjectId = 900, View = "undetermined", RawWords = [1, 2, 3, 4, 5, 6, 1] },
                new PalCampaignObject { ObjectId = 901, View = "undetermined", RawWords = [1, 2, 3, 4, 5, 6, 1] },
            }
        };

        var campaign = NativeCampaignData.FromResource(data, "test://campaign", "zh-Hans", events: events);

        AssertThat(campaign.ObjectTable![272].Kind).IsEqual(ObjectUnionKind.Item);
        AssertThat(campaign.ObjectTable![272].Item!.ScriptOnUse).IsEqual(39647);
        AssertThat(campaign.BattleContent.UseMenu.Any(u => u.ObjectId == 272 && u.ApplyToAll)).IsTrue();
        AssertThat(campaign.BattleContent.ShopObjects.ContainsKey(272)).IsTrue();

        AssertThat(campaign.ObjectTable![345].Kind).IsEqual(ObjectUnionKind.Magic);
        AssertThat(campaign.BattleContent.MagicMenu.Any(m => m.ObjectId == 345 && m.CostMp == 7)).IsTrue();
        AssertThat(campaign.ObjectTable![346].Kind).IsEqual(ObjectUnionKind.Magic);
        AssertThat(campaign.BattleContent.MagicMenu.Any(m => m.ObjectId == 346 && m.CostMp == 12 && m.UsableOutsideBattle)).IsTrue();

        AssertThat(campaign.ObjectTable![900].Kind).IsEqual(ObjectUnionKind.Undetermined);
        AssertThat(campaign.BattleContent.UseMenu.Any(u => u.ObjectId == 900)).IsFalse();
        AssertThat(campaign.ObjectTable![901].Kind).IsEqual(ObjectUnionKind.Undetermined);
        AssertThat(campaign.BattleContent.UseMenu.Any(u => u.ObjectId == 901)).IsFalse();
        AssertThat(campaign.BattleContent.MagicMenu.Any(m => m.ObjectId == 901)).IsFalse();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Exported_team_requires_the_enemy_object_even_with_a_live_same_number_template(bool removeMiddleRow)
    {
        var data = new PalCampaignData
        {
            Profile = "faithful-campaign",
            ObjectVariant = "win95",
            Roles = { new PalCampaignRole { RoleId = 0, Level = 1, Hp = 100, MaxHp = 100 } },
            Enemies =
            {
                new PalCampaignEnemy { EnemyId = 1, Health = 40 },
                new PalCampaignEnemy { EnemyId = 2, Health = 75 },
            },
            EnemyTeams = { new PalCampaignEnemyTeam { TeamId = 16, Enemies = [0, 1, 65535, 0, 0] } },
            Objects =
            {
                new PalCampaignObject { ObjectId = 0, RawWords = new int[7] },
                new PalCampaignObject { ObjectId = 2, RawWords = new int[7] },
                new PalCampaignObject { ObjectId = 1, View = "enemy", RawWords = [2, 0, 11, 12, 13, 0, 0] },
                new PalCampaignObject { ObjectId = 3, RawWords = new int[7] },
            },
        };
        if (removeMiddleRow) data.Objects.RemoveAt(2);

        string result;
        try
        {
            var campaign = NativeCampaignData.FromResource(data, "test://team", "zh-Hans");
            var enemy = campaign.BattleContent.EnemyTeams[16][1];
            result = $"{enemy.Id}:{enemy.Hp}:{enemy.TurnStartScript}/{enemy.BattleEndScript}/{enemy.ReadyScript}";
        }
        catch (System.IO.InvalidDataException error)
        {
            result = error.Message;
        }
        AssertThat(result).IsEqual(removeMiddleRow ? "Enemy team 16 slot 1 references missing object 1." : "2:75:11/12/13");
    }

    [TestCase(Timeout = 10000)]
    public void Signed_word_enemy_and_magic_fields_decode_twos_complement_negatives()
    {
        var data = new PalCampaignData
        {
            Roles =
            {
                new PalCampaignRole { RoleId = 0, Level = 2, MaxHp = 120, Hp = 120, MaxMp = 50, Mp = 50, AttackStrength = 20, Defense = 10, Dexterity = 15 }
            },
            Enemies =
            {
                new PalCampaignEnemy
                {
                    EnemyId = 100,
                    Level = 0,
                    Health = 40,
                    AttackStrength = 65534, // -2
                    Defense = 65530,        // -6
                    Dexterity = 65528,      // -8
                    MagicStrength = 65516,  // -20
                }
            },
            EnemyTeams =
            {
                new PalCampaignEnemyTeam { TeamId = 16, Enemies = [100, 65535, 65535, 65535, 65535] }
            }
        };

        var campaign = NativeCampaignData.FromResource(data, "test://signed-enemy", "zh-Hans");
        var enemy = campaign.BattleContent.EnemyTeams[16][0];
        AssertThat(enemy.Attack).IsEqual(-2);
        AssertThat(enemy.Defense).IsEqual(-6);
        AssertThat(enemy.Dexterity).IsEqual(-8);
        AssertThat(enemy.MagicStrength).IsEqual(-20);

        var session = ClassicBattleSession.CreateWithCombatScripts(
            new(campaign.BattleContent.Players.Take(1).ToArray(), campaign.BattleContent.EnemyTeams[16].ToArray()),
            new FixedBattleRandom());
        AssertThat(session.Current.Enemies[0].Hp).IsEqual(40);
    }

    private sealed class FixedBattleRandom : IBattleRandom
    {
        public int NextInclusive(int from, int to) => from;
        public float NextInclusive(float from, float to) => from;
    }
}
