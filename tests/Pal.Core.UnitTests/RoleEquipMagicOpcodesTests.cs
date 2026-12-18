using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Pal.Core.Save;
using static Pal.Core.Tests.PlayerSaveWorldRestorePlanTests;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class RoleEquipMagicOpcodesTests
{
    private sealed class FixedRandom(int value = 0) : IBattleRandom
    {
        public int NextInclusive(int from, int to) => Math.Clamp(value, from, to);
        public float NextInclusive(float from, float to) => from;
    }

    private static DialogueLanguagePackage Language() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("OK")])]);

    private static BattleRoleSnapshot MakeRole(int roleId, int hp = 100, int maxHp = 100, int mp = 50, int maxMp = 50,
        int level = 1, int attack = 20, int magicPower = 10, int defense = 15, int dexterity = 12, int fleeRate = 5,
        int[]? equipment = null, int[]? magics = null, int[]? statuses = null, int nameWord = 36) =>
        new(roleId, level, hp, maxHp, mp, maxMp,
            new BattleExperienceSnapshot(10, level, 0),
            new Dictionary<string, BattleExperienceSnapshot>(),
            equipment ?? new int[6],
            magics ?? new int[32],
            statuses ?? new int[9],
            0, attack, magicPower, defense, dexterity, fleeRate)
        {
            NameWord = nameWord
        };

    private static TriggerEventCollection BuildEvents(int count, Action<JsonArray> configure)
    {
        var commands = new JsonArray();
        for (int i = 0; i < count; i++)
        {
            string? next = i == count - 1 ? null : $"L{i + 1:D4}";
            var cmd = i == 0
                ? JsonNode.Parse($$$"""{"label":"L0000","op":"raw","next":"{{{next}}}","source":{"index":0,"opcode":134,"operands":[0,65535,8]}}""")!
                : JsonNode.Parse($$$"""{"label":"L{{{i:D4}}}","op":"end","mode":"keep","next":{{{(next is null ? "null" : $"\"{next}\"")}}},"source":{"index":{{{i}}},"opcode":0,"operands":[0,0,0]}}""")!;
            commands.Add(cmd);
        }
        configure(commands);
        var entries = JsonNode.Parse("""
            [{"id":"run","owner":{"type":"eventObject","id":1},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}]
            """)!.AsArray();
        var file = new JsonObject
        {
            ["formatVersion"] = 1, ["profile"] = "faithful", ["fileId"] = "scene",
            ["entries"] = entries, ["commands"] = commands
        };
        var index = new JsonObject
        {
            ["formatVersion"] = 1, ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF", ["chunk"] = 4, ["byteOrder"] = "little",
                ["instructionCount"] = count, ["byteLength"] = count * 8,
                ["sha256"] = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            ["files"] = new JsonArray("scene")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["scene"] = file.ToJsonString() });
    }

    private static void SetCmd(JsonArray cmds, int index, int opcode, string bodyJson, int total)
    {
        var node = JsonNode.Parse(bodyJson)!.AsObject();
        node["label"] = $"L{index:D4}";
        node["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
        cmds[index] = node;
    }

    [Fact]
    public void EquipItem_0x0018_scopes_0x001A_to_equipment_register_and_resets_g_iCurEquipPart_on_exit()
    {
        // Script 1 (equip script at L0001):
        //   0x0018 equipItem part=0x0E (hand, slot 3), itemId=100
        //   0x001A setPlayerStat field=17 (Attack), value=35, roleOperand=0 (caller) -> MUST write equip register[3], NOT base Attack!
        //   0x0017 setExtraAttr part=0x0E (hand, slot 3), field=19 (Defense), value=10 -> writes equip register[3]
        //   0x0000 end keep (exits script -> g_iCurEquipPart MUST reset to -1!)
        // Script 2 (separate call at L0005):
        //   0x001A setPlayerStat field=17 (Attack), value=50, roleOperand=0 -> MUST write base Attack, NOT equip register!
        var events = BuildEvents(7, cmds =>
        {
            SetCmd(cmds, 1, 0x0018, """{"op":"equipItem","equipPartWord":14,"itemId":100}""", 7);
            SetCmd(cmds, 2, 0x001A, """{"op":"setPlayerStat","field":17,"value":35,"roleOperand":0}""", 7);
            SetCmd(cmds, 3, 0x0017, """{"op":"setExtraAttr","equipPartWord":14,"field":19,"value":10}""", 7);
            SetCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 5, 0x001A, """{"op":"setPlayerStat","field":17,"value":50,"roleOperand":0}""", 7);
            SetCmd(cmds, 6, 0x0000, """{"op":"end","mode":"keep"}""", 7);
        });

        var roles = new RoleLiveState([MakeRole(0, attack: 20, defense: 15, equipment: [0, 0, 0, 99, 0, 0])]);
        var equip = BattleEquipmentState.CreateEmpty();
        equip.SyncFromRoles(roles);
        var inv = new InventoryLiveState([new InventorySlot(100, 1, 0)]);
        var poisons = new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>());

        var session = new TriggerScriptSession(events, Language(),
            inventoryLiveState: inv, roleLiveState: roles, equipmentState: equip, partyPoisons: poisons);

        // Run equip script on role 0
        session.StartAtAddress(1, caller: 0);
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        Assert.Equal(100, roles.Roles[0].Equipment[3]);
        Assert.Equal(100, equip.Equipment(0)[3]);
        Assert.Equal(99, equip.LastUnequippedItem);
        Assert.Equal(0, inv.GetAmount(100));
        Assert.Equal(1, inv.GetAmount(99));
        // Base attack is untouched (20); equip register[3] has +35 -> effective 55
        Assert.Equal(20, roles.Roles[0].Attack);
        Assert.Equal(35, equip.AttackBonus(0));
        Assert.Equal(55, equip.EffectiveAttack(0, roles.Roles[0].Attack));
        Assert.Equal(10, equip.DefenseBonus(0));

        // Second invocation: g_iCurEquipPart MUST be -1, so 0x001A writes base Attack = 50!
        session.StartAtAddress(5, caller: 0);
        Assert.Equal(50, roles.Roles[0].Attack);
        Assert.Equal(35, equip.AttackBonus(0)); // equip register untouched!
        Assert.Equal(85, equip.EffectiveAttack(0, roles.Roles[0].Attack));
    }

    [Fact]
    public void IncPlayerAttr_0x0019_RemoveEquipment_0x0023_AddRemoveMagic_0x0055_0x0056_HalveKillLevel_0x005A_0x005F_0x008D()
    {
        var events = BuildEvents(10, cmds =>
        {
            // L0001: incPlayerAttr Attack += 5 on roleOperand=1 (role 0)
            SetCmd(cmds, 1, 0x0019, """{"op":"incPlayerAttr","field":17,"delta":5,"roleOperand":1}""", 10);
            // L0002: removeEquipment playerRole=0, partWord=4 (1-based -> slot 3 hand)
            SetCmd(cmds, 2, 0x0023, """{"op":"removeEquipment","playerRole":0,"partWord":4}""", 10);
            // L0003: addMagic magicId=301, roleOperand=0 (caller=0)
            SetCmd(cmds, 3, 0x0055, """{"op":"addMagic","magicId":301,"roleOperand":0}""", 10);
            // L0004: addMagic magicId=302, roleOperand=1 (role 0)
            SetCmd(cmds, 4, 0x0055, """{"op":"addMagic","magicId":302,"roleOperand":1}""", 10);
            // L0005: removeMagic magicId=301, roleOperand=0 (caller=0)
            SetCmd(cmds, 5, 0x0056, """{"op":"removeMagic","magicId":301,"roleOperand":0}""", 10);
            // L0006: increaseLevel levels=2 (caller=0)
            SetCmd(cmds, 6, 0x008D, """{"op":"increaseLevel","levels":2}""", 10);
            // L0007: halveHp (caller=0)
            SetCmd(cmds, 7, 0x005A, """{"op":"halveHp"}""", 10);
            // L0008: killPlayer (caller=0)
            SetCmd(cmds, 8, 0x005F, """{"op":"killPlayer"}""", 10);
            SetCmd(cmds, 9, 0x0000, """{"op":"end","mode":"keep"}""", 10);
        });

        var roles = new RoleLiveState([MakeRole(0, hp: 100, maxHp: 100, mp: 50, maxMp: 50, level: 1,
            attack: 20, magicPower: 10, defense: 15, dexterity: 12, fleeRate: 5,
            equipment: [0, 0, 0, 88, 0, 0])]);
        var equip = BattleEquipmentState.CreateEmpty();
        equip.SyncFromRoles(roles);
        equip.SetEffectRegisterField(0, 3, 17, 12);
        var inv = new InventoryLiveState([]);
        var poisons = new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>());

        var session = new TriggerScriptSession(events, Language(),
            inventoryLiveState: inv, random: new FixedRandom(0),
            roleLiveState: roles, equipmentState: equip, partyPoisons: poisons);

        session.StartAtAddress(1, caller: 0);
        var r = roles.Roles[0];
        // Attack: 20 + 5 (0x0019) + 2*(4+0) (0x008D) = 33
        Assert.Equal(33, r.Attack);
        // Equipment slot 3 removed and returned to inventory, bonus cleared
        Assert.Equal(0, r.Equipment[3]);
        Assert.Equal(0, equip.AttackBonus(0));
        Assert.Equal(1, inv.GetAmount(88));
        // Magic: 301 added then removed, 302 remains
        Assert.DoesNotContain(301, r.Magics);
        Assert.Contains(302, r.Magics);
        // Level: 1 + 2 = 3; PrimaryExperience reset to Value=0, Level=3; MaxHp = 100 + 2*10 = 120
        Assert.Equal(3, r.Level);
        Assert.Equal(0, r.PrimaryExperience.Value);
        Assert.Equal(3, r.PrimaryExperience.Level);
        Assert.Equal(120, r.MaxHp);
        // Killed at L0008
        Assert.Equal(0, r.Hp);
    }

    [Fact]
    public void Campaign_load_replays_equipment_for_the_roster_but_only_party_members_receive_wear_poison()
    {
        var events = BuildEvents(8, cmds =>
        {
            SetCmd(cmds, 1, 0x0018, """{"op":"equipItem","equipPartWord":16,"itemId":7}""", 8);
            SetCmd(cmds, 2, 0x001A, """{"op":"setPlayerStat","field":23,"value":35,"roleOperand":0}""", 8);
            SetCmd(cmds, 3, 0x002D, """{"op":"setStatusPlayer","status":7,"rounds":1200}""", 8);
            SetCmd(cmds, 4, 0x0029, """{"op":"applyPoisonToPlayer","scope":0,"objectId":8}""", 8);
            SetCmd(cmds, 6, 0x001B, """{"op":"changeHp","scope":0,"amount":5}""", 8);
        });
        var records = Enumerable.Range(0, 9).Select(id => new ObjectUnionRecord(id, ObjectUnionKind.Undetermined)).ToArray();
        records[7] = new(7, ObjectUnionKind.Item, Item: new(0, 0, 0, 1, 0, 0, 2));
        records[8] = new(8, ObjectUnionKind.Poison, Poison: new(99, 0, 6, 0));
        var objects = new RuntimeObjectUnionTable(records);
        var source = CampaignFixture.Save();
        var equipped = source.Roles.Select(r => r.RoleId is 0 or 5
            ? new PlayerSaveRole(r.RoleId, 3, 20, 44, 7, 20, r.PrimaryExperience, r.HiddenExperience,
                [0, 0, 0, 0, 0, 7], [], 0, 20, 19, 18, 17, 16, elementalResistance: [15, 0, 0, 0, 0])
            : r).ToArray();
        var save = new PlayerSaveV2(2, 1, 3, source.ContentIdentity, equipped, [0], [new(7, 2, 0)], 500, source.World);
        var effects = Enumerable.Repeat(new BattleEquipmentEffect(0, 0, 0, 0, new int[9]), 6).ToArray();
        var content = new PlayerSaveRestoreContent(new Dictionary<int, BattleEquipmentObject> { [7] = new(7, effects) },
            new HashSet<int>(), new HashSet<int> { 7 }, objects.ExtractPoisonLevels());
        var campaign = CampaignFixture.Definition();
        var roles = PlayerSaveRestorePlan.Build(save, content);
        var world = PlayerSaveWorldRestorePlan.BuildCampaignWorld(save, new PlayerSaveCampaignRestoreContent(
            campaign, new StaticSceneRules(CampaignFixture.Map(202), campaign.AllObjects.Skip(2).ToArray()),
            WorldFixture.LeaderIdentity(), new HashSet<int> { 101, 102, 202 }, new HashSet<int> { 12, 34 }), roles).World;
        TriggerScriptSession.UpdateAllEquipments(events, Language(), objects, roles.Roles, roles.Equipment,
            roles.Inventory, roles.Poisons, world, new FixedRandom(50));

        foreach (int id in new[] { 0, 5 })
        {
            Assert.Equal(50, roles.Equipment.EffectiveElementalResistance(id, 0, roles.Roles.Roles[id].ElementalResistance[0]));
            Assert.Equal(1200, roles.Roles.Roles[id].Statuses[7]);
            Assert.Equal(1200, roles.Equipment.StatusOverlay(id)[7]);
        }
        Assert.Equal(new PoisonSlot(8, 6), roles.Poisons.Slots(0)[0]);
        Assert.False(roles.Poisons.IsPoisonedByLevel(0, 0));
        Assert.Equal(25, roles.Roles.Roles[0].Hp);
        Assert.Equal(20, roles.Roles.Roles[5].Hp);
        Assert.Equal(2, roles.Inventory.GetAmount(7));
    }

    [Fact]
    public void UpdateAllEquipments_replays_equip_scripts_for_all_roles_and_does_not_stack_or_consume_stock()
    {
        // L0001: equipItem part=0x0E (hand, slot 3), itemId=100; setPlayerStat Attack=25; end keep
        var events = BuildEvents(4, cmds =>
        {
            SetCmd(cmds, 1, 0x0018, """{"op":"equipItem","equipPartWord":14,"itemId":100}""", 4);
            SetCmd(cmds, 2, 0x001A, """{"op":"setPlayerStat","field":17,"value":25,"roleOperand":0}""", 4);
            SetCmd(cmds, 3, 0x0000, """{"op":"end","mode":"keep"}""", 4);
        });
        var records = new ObjectUnionRecord[101];
        for (int i = 0; i < 100; i++) records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        records[100] = new ObjectUnionRecord(100, ObjectUnionKind.Item,
            Item: new ItemObjectInfo(0, 100, 0, ScriptOnEquip: 1, 0, 0, 0));
        var objTable = new RuntimeObjectUnionTable(records);

        var roles = new RoleLiveState([MakeRole(0, attack: 20, equipment: [0, 0, 0, 100, 0, 0])]);
        var equip = BattleEquipmentState.CreateEmpty();
        var inv = new InventoryLiveState([new InventorySlot(100, 2, 0)]);

        // Calling twice must NOT stack bonuses and must NOT consume inventory!
        TriggerScriptSession.UpdateAllEquipments(events, Language(), objTable, roles, equip, inv);
        TriggerScriptSession.UpdateAllEquipments(events, Language(), objTable, roles, equip, inv);

        Assert.Equal(25, equip.AttackBonus(0));
        Assert.Equal(45, equip.EffectiveAttack(0, roles.Roles[0].Attack));
        Assert.Equal(2, inv.GetAmount(100));
    }
}
