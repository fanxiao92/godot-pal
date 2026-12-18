using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class PoisonStatusJumpOpcodesTests
{
    private sealed class FixedRandom(int value = 50) : IBattleRandom
    {
        public int NextInclusive(int from, int to) => Math.Clamp(value, from, to);
        public float NextInclusive(float from, float to) => from;
    }

    private static DialogueLanguagePackage Language() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("OK")])]);

    private static BattleRoleSnapshot MakeRole(int roleId, int hp = 100, int maxHp = 100, int mp = 50, int maxMp = 50,
        int poisonRes = 0, int nameWord = 36, int[]? equipment = null, int[]? statuses = null) =>
        new(roleId, 1, hp, maxHp, mp, maxMp,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(),
            equipment ?? new int[6],
            new int[32],
            statuses ?? new int[9],
            0, 20, 10, 15, 12, 5)
        {
            NameWord = nameWord,
            PoisonResistance = poisonRes
        };

    private static DynamicEventWorld MakeWorld(RoleLiveState roles, IReadOnlyList<int> party) =>
        DynamicEventWorld.ForHost(
            new StaticSceneRules(new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]), []),
            new StaticLeader(320, 320, 0, 0, 0, 3,
                new SceneSprite(17, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 20, 30)))),
            1, 0, 0, roles, party);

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

    private static RuntimeObjectUnionTable MakePoisonObjectTable()
    {
        var records = new ObjectUnionRecord[30];
        for (int i = 0; i < 30; i++) records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        // Poison 10: level 1, playerScript = 0
        records[10] = new ObjectUnionRecord(10, ObjectUnionKind.Poison, Poison: new PoisonObjectInfo(1, 0, 0, 0));
        // Poison 11: level 3, playerScript = 0
        records[11] = new ObjectUnionRecord(11, ObjectUnionKind.Poison, Poison: new PoisonObjectInfo(3, 0, 0, 0));
        // Poison 12: level 99 (equipment poison), playerScript = 0
        records[12] = new ObjectUnionRecord(12, ObjectUnionKind.Poison, Poison: new PoisonObjectInfo(99, 0, 0, 0));
        return new RuntimeObjectUnionTable(records);
    }

    [Fact]
    public void Poison_opcodes_0x0029_0x002B_0x002C_0x005D_0x0061_respect_resistance_levels_and_equipment_poisons()
    {
        // L0001: applyPoisonToPlayer scope=0 objectId=10 (lvl 1)
        // L0002: applyPoisonToPlayer scope=0 objectId=11 (lvl 3)
        // L0003: applyPoisonToPlayer scope=0 objectId=12 (lvl 99 equip poison)
        // L0004: playerLacksPoisonJump objectId=10 -> L0009 (should NOT jump)
        // L0005: curePoisonByObjectIdForPlayer scope=0 objectId=10
        // L0006: curePoisonsByLevel scope=0 maxLevel=3 (cures 11, keeps 12!)
        // L0007: notPoisonedJump -> L0010 (ONLY lvl 99 remains -> MUST jump to L0010!)
        // L0008: setMusic 99 (should be skipped)
        // L0009: setMusic 88 (failure marker)
        // L0010: setMusic 42 (success marker)
        var events = BuildEvents(12, cmds =>
        {
            SetCmd(cmds, 1, 0x0029, """{"op":"applyPoisonToPlayer","scope":0,"objectId":10}""", 12);
            SetCmd(cmds, 2, 0x0029, """{"op":"applyPoisonToPlayer","scope":0,"objectId":11}""", 12);
            SetCmd(cmds, 3, 0x0029, """{"op":"applyPoisonToPlayer","scope":0,"objectId":12}""", 12);
            SetCmd(cmds, 4, 0x005D, """{"op":"playerLacksPoisonJump","objectId":10,"to":"L0009"}""", 12);
            SetCmd(cmds, 5, 0x002B, """{"op":"curePoisonByObjectIdForPlayer","scope":0,"objectId":10}""", 12);
            SetCmd(cmds, 6, 0x002C, """{"op":"curePoisonsByLevel","scope":0,"maxLevel":3}""", 12);
            SetCmd(cmds, 7, 0x0061, """{"op":"notPoisonedJump","to":"L0010"}""", 12);
            SetCmd(cmds, 8, 0x0043, """{"op":"setMusic","musicId":99,"mode":0}""", 12);
            SetCmd(cmds, 9, 0x0043, """{"op":"setMusic","musicId":88,"mode":0}""", 12);
            SetCmd(cmds, 10, 0x0043, """{"op":"setMusic","musicId":42,"mode":0}""", 12);
            SetCmd(cmds, 11, 0x0000, """{"op":"end","mode":"keep"}""", 12);
        });

        var objTable = MakePoisonObjectTable();
        var roles = new RoleLiveState([MakeRole(0, poisonRes: 20)]);
        var poisons = new PartyPoisonState([0],
            [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()],
            objTable.ExtractPoisonLevels());

        // Random draw = 50 > poisonRes (20) -> poisons apply
        var session = new TriggerScriptSession(events, Language(),
            random: new FixedRandom(50), roleLiveState: roles, partyPoisons: poisons, objectTable: objTable);
        session.StartAtAddress(1, caller: 0);

        Assert.Equal(42, session.Music?.MusicId);
        Assert.False(poisons.IsPoisonedByKind(0, 10));
        Assert.False(poisons.IsPoisonedByKind(0, 11));
        Assert.True(poisons.IsPoisonedByKind(0, 12)); // lvl 99 survived maxLevel=3 cure
        Assert.False(poisons.IsPoisonedByLevel(0, 0, objTable)); // lvl 99 ignored by notPoisonedJump

        // High poison resistance (100) blocks 0x0029
        var immuneRoles = new RoleLiveState([MakeRole(0, poisonRes: 100)]);
        var immunePoisons = new PartyPoisonState([0],
            [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()],
            objTable.ExtractPoisonLevels());
        var immuneEvents = BuildEvents(3, cmds =>
        {
            SetCmd(cmds, 1, 0x0029, """{"op":"applyPoisonToPlayer","scope":0,"objectId":10}""", 3);
        });
        new TriggerScriptSession(immuneEvents, Language(),
            random: new FixedRandom(100), roleLiveState: immuneRoles, partyPoisons: immunePoisons, objectTable: objTable)
            .StartAtAddress(1, caller: 0);
        Assert.False(immunePoisons.IsPoisonedByKind(0, 10));
    }

    [Fact]
    public void Status_opcodes_0x002D_and_0x002F_protect_equipment_persistent_statuses_ge_1000_and_set_ScriptSuccess()
    {
        // L0001: setStatusPlayer status=5 (Bravery) rounds=1000 (persistent equipment status)
        // L0002: setStatusPlayer status=6 (Protect) rounds=5 (temporary status)
        // L0003: clearPlayerStatus status=5 -> MUST keep 1000!
        // L0004: clearPlayerStatus status=6 -> MUST clear to 0!
        // L0005: setStatusPlayer status=4 (Puppet) rounds=3 on ALIVE role -> MUST set ScriptSuccess=false!
        var events = BuildEvents(7, cmds =>
        {
            SetCmd(cmds, 1, 0x002D, """{"op":"setStatusPlayer","status":5,"rounds":1000}""", 7);
            SetCmd(cmds, 2, 0x002D, """{"op":"setStatusPlayer","status":6,"rounds":5}""", 7);
            SetCmd(cmds, 3, 0x002F, """{"op":"clearPlayerStatus","status":5}""", 7);
            SetCmd(cmds, 4, 0x002F, """{"op":"clearPlayerStatus","status":6}""", 7);
            SetCmd(cmds, 5, 0x002D, """{"op":"setStatusPlayer","status":4,"rounds":3}""", 7);
        });

        var roles = new RoleLiveState([MakeRole(0, hp: 100, maxHp: 100)]);
        var session = new TriggerScriptSession(events, Language(), roleLiveState: roles);
        session.StartAtAddress(1, caller: 0);

        Assert.Equal(1000, roles.Roles[0].Statuses[5]); // >= 1000 protected!
        Assert.Equal(0, roles.Roles[0].Statuses[6]);    // <= 999 cleared!
        Assert.Equal(0, roles.Roles[0].Statuses[4]);    // Puppet rejected on living role
        Assert.False(session.ScriptSuccess);            // 0x002D failure sets ScriptSuccess = false
    }

    [Fact]
    public void Party_and_collect_jumps_0x0074_0x0079_0x0086_and_0x0034_transformCollectedEnemies()
    {
        var events = BuildEvents(11, cmds =>
        {
            // L0001: partyHpNotFullJump -> L0003 (role 0 is 80/100 -> jumps!)
            SetCmd(cmds, 1, 0x0074, """{"op":"partyHpNotFullJump","to":"L0003"}""", 11);
            SetCmd(cmds, 2, 0x0041, """{"op":"markFailed"}""", 11);
            // L0003: roleInPartyJump roleNameWord=37 (role 1) -> L0005 (role 1 is in party -> jumps!)
            SetCmd(cmds, 3, 0x0079, """{"op":"roleInPartyJump","roleNameWord":37,"to":"L0005"}""", 11);
            SetCmd(cmds, 4, 0x0041, """{"op":"markFailed"}""", 11);
            // L0005: itemNotEquippedJump itemId=55 count=2 -> L0007 (only 1 equipped -> jumps!)
            SetCmd(cmds, 5, 0x0086, """{"op":"itemNotEquippedJump","itemId":55,"count":2,"to":"L0007"}""", 11);
            SetCmd(cmds, 6, 0x0041, """{"op":"markFailed"}""", 11);
            // L0007: transformCollectedEnemies -> L0009 (CollectValue=5, draw=3 -> grants store0[2]=703, CollectValue becomes 2)
            SetCmd(cmds, 7, 0x0034, """{"op":"transformCollectedEnemies","to":"L0009"}""", 11);
            SetCmd(cmds, 8, 0x0000, """{"op":"end","mode":"keep"}""", 11);
            SetCmd(cmds, 9, 0x0041, """{"op":"markFailed"}""", 11);
        });

        var roles = new RoleLiveState([
            MakeRole(0, hp: 80, maxHp: 100, nameWord: 36, equipment: [55, 0, 0, 0, 0, 0]),
            MakeRole(1, hp: 100, maxHp: 100, nameWord: 37)
        ]);
        var world = MakeWorld(roles, [0, 1]);
        world.CollectValue = 5;
        var inv = new InventoryLiveState([]);
        int[] storeZero = [701, 702, 703, 704, 705, 706, 707, 708, 709];

        var session = new TriggerScriptSession(events, Language(), world,
            inventoryLiveState: inv, random: new FixedRandom(3), storeZeroItems: storeZero);
        session.StartAtAddress(1, caller: 0);

        Assert.True(session.ScriptSuccess);
        Assert.Equal(2, world.CollectValue);
        Assert.Equal(703, session.LastTransformedItemId);
        Assert.Equal(1, inv.GetAmount(703));
        var popup = Assert.IsType<TriggerTransitionRequest>(session.PendingTransition);
        Assert.Equal(("showCollectedItem", 703), (popup.Kind, popup.Parameter));
        Assert.True(session.AcknowledgeTransition(popup.Id));

        // When CollectValue == 0, 0x0034 jumps to L0009 (markFailed)
        world.CollectValue = 0;
        session.StartAtAddress(7, caller: 0);
        Assert.False(session.ScriptSuccess);
        Assert.Null(session.PendingTransition);
        Assert.Equal(1, inv.GetAmount(703));
    }

    [Fact]
    public void Upgraded_0x001B_0x001C_0x0022_and_exploration_item_use_ScriptSuccess_consumption_loop()
    {
        // L0001: changeHp scope=0 amount=+50 (HP potion)
        // L0002: end keep
        // L0003: changeMp scope=1 amount=+20 (party MP)
        // L0004: end keep
        // L0005: revivePlayer scope=0 healthTenths=5 (revives dead role, cures poison<=3, clears status<1000, keeps >=1000)
        // L0006: end keep
        var events = BuildEvents(7, cmds =>
        {
            SetCmd(cmds, 1, 0x001B, """{"op":"changeHp","scope":0,"amount":50}""", 7);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 3, 0x001C, """{"op":"changeMp","scope":1,"amount":20}""", 7);
            SetCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 5, 0x0022, """{"op":"revivePlayer","scope":0,"healthTenths":5}""", 7);
            SetCmd(cmds, 6, 0x0000, """{"op":"end","mode":"keep"}""", 7);
        });

        var records = new ObjectUnionRecord[105];
        for (int i = 0; i < 105; i++) records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        records[10] = new ObjectUnionRecord(10, ObjectUnionKind.Poison, Poison: new PoisonObjectInfo(2, 0, 0, 0));
        records[12] = new ObjectUnionRecord(12, ObjectUnionKind.Poison, Poison: new PoisonObjectInfo(99, 0, 0, 0));
        records[101] = new ObjectUnionRecord(101, ObjectUnionKind.Item,
            Item: new ItemObjectInfo(0, 50, ScriptOnUse: 1, 0, 0, 0, Flags: 1 | 8)); // Usable + Consuming
        var objTable = new RuntimeObjectUnionTable(records);

        var roles = new RoleLiveState([
            MakeRole(0, hp: 100, maxHp: 100, mp: 10, maxMp: 50),
            MakeRole(1, hp: 0, maxHp: 120, mp: 10, maxMp: 50, statuses: [2, 0, 0, 0, 0, 1000, 3, 0, 0])
        ]);
        var world = MakeWorld(roles, [0, 1]);
        var equip = BattleEquipmentState.CreateEmpty();
        var inv = new InventoryLiveState([new InventorySlot(101, 2, 0)]);
        var poisons = new PartyPoisonState([0, 1],
            [
                Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray(),
                [new PoisonSlot(10, 0), new PoisonSlot(12, 0), ..Enumerable.Repeat(new PoisonSlot(0, 0), 14)]
            ],
            objTable.ExtractPoisonLevels());

        var trigger = new TriggerScriptSession(events, Language(), world,
            inventoryLiveState: inv, equipmentState: equip, partyPoisons: poisons, objectTable: objTable);

        // 1. Exploration item use on full-HP role 0: 0x001B returns ScriptSuccess=false -> item NOT consumed!
        var words = new Dictionary<int, string>
        {
            [ExplorationMenuSession.ItemsEntryWord] = "Items",
            [ExplorationMenuSession.RoleNameWordBase + 0] = "Li",
            [ExplorationMenuSession.RoleNameWordBase + 1] = "Zhao",
            [ExplorationMenuSession.HpWord] = "HP",
            [ExplorationMenuSession.MpWord] = "MP",
            [101] = "Herb"
        };
        var growth = new Dictionary<int, ClassicBattleGrowthData>
        {
            [0] = new([100, 200], []),
            [1] = new([100, 200], [])
        };
        var menu = new ExplorationMenuSession(
            [new ExplorationMenuEntry(ExplorationMenuPage.Items, ExplorationMenuSession.ItemsEntryWord)],
            [
                new ExplorationMenuMember(0, ExplorationMenuSession.RoleNameWordBase + 0, true, 0, 0, 0, 0, 0),
                new ExplorationMenuMember(1, ExplorationMenuSession.RoleNameWordBase + 1, true, 0, 0, 0, 0, 0)
            ],
            roles, equip, growth, words, poisons, inventory: inv,
            useMenu: [new BattleUseMenuBinding(101, Consuming: true, ApplyToAll: false, Bitmap: 0)]);
        menu.Open();
        menu.Press(ExplorationMenuKey.Confirm); // open Items
        menu.Press(ExplorationMenuKey.Confirm); // pick Herb -> ItemTargets (role 0)
        menu.Press(ExplorationMenuKey.Confirm); // use on role 0 (full HP 100/100)
        var useReq = Assert.IsType<ExplorationMenuItemUseRequest>(menu.PendingItemUse);
        Assert.True(trigger.StartItemUse(useReq.ObjectId, useReq.TargetRoleId, useReq.Id));
        Assert.False(trigger.ScriptSuccess);
        menu.CompleteItemUse(useReq.Id, trigger.ScriptSuccess);
        Assert.Equal(2, inv.GetAmount(101)); // NOT consumed because ScriptSuccess == false!

        // Now injure role 0 to 60/100 -> ScriptSuccess == true -> 1 herb consumed, HP becomes 100!
        roles.IncreaseHpMp(0, -40, 0);
        menu.Press(ExplorationMenuKey.Confirm);
        var useReq2 = Assert.IsType<ExplorationMenuItemUseRequest>(menu.PendingItemUse);
        Assert.True(trigger.StartItemUse(useReq2.ObjectId, useReq2.TargetRoleId, useReq2.Id));
        Assert.True(trigger.ScriptSuccess);
        menu.CompleteItemUse(useReq2.Id, trigger.ScriptSuccess);
        Assert.Equal(1, inv.GetAmount(101)); // consumed!
        Assert.Equal(100, roles.Roles[0].Hp);

        // 2. Party-wide 0x001C changeMp in Event context
        trigger.StartAtAddress(3, caller: 0);
        Assert.Equal(30, roles.Roles[0].Mp); // alive -> +20
        Assert.Equal(10, roles.Roles[1].Mp); // dead -> untouched

        // 3. Revive 0x0022 on dead role 1: HP=60, poison 10 cured, poison 12 kept, status 0 & 6 cleared, status 5 (1000) kept, ScriptSuccess=true
        trigger.StartAtAddress(5, caller: 1);
        Assert.True(trigger.ScriptSuccess);
        Assert.Equal(60, roles.Roles[1].Hp);
        Assert.False(poisons.IsPoisonedByKind(1, 10));
        Assert.True(poisons.IsPoisonedByKind(1, 12));
        Assert.Equal(0, roles.Roles[1].Statuses[0]);
        Assert.Equal(1000, roles.Roles[1].Statuses[5]); // >= 1000 protected!
        Assert.Equal(0, roles.Roles[1].Statuses[6]);

        // 4. Revive 0x0022 on now-alive role 1 -> ScriptSuccess = false!
        trigger.StartAtAddress(5, caller: 1);
        Assert.False(trigger.ScriptSuccess);
    }
}
