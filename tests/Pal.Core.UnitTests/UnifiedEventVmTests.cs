using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class UnifiedEventVmTests
{
    private sealed class SequenceRandom(params int[] values) : IBattleRandom
    {
        private int _index;
        public int Draws => _index;
        public int NextInclusive(int from, int to)
        {
            if (to <= from) return from;
            int value = values[_index++ % values.Length];
            return Math.Clamp(value, from, to);
        }
        public float NextInclusive(float from, float to) => from;
    }

    private static DialogueLanguagePackage Language() =>
        new("en", [
            new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("Yes")]),
            new DialogueMessageBlock(62, 62, [DialogueMessagePart.FromText("No")]),
            new DialogueMessageBlock(63, 63, [DialogueMessagePart.FromText("Branch")])
        ]);

    private static TriggerEventCollection BuildCollection(int count, Action<JsonArray> configure, JsonArray? extraEntries = null)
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
        var entries = extraEntries ?? JsonNode.Parse("""
            [{"id":"npc","owner":{"type":"eventObject","id":5},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}]
            """)!.AsArray();
        var file = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["fileId"] = "scene",
            ["entries"] = entries,
            ["commands"] = commands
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
                ["instructionCount"] = count,
                ["byteLength"] = count * 8,
                ["sha256"] = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            ["files"] = new JsonArray("scene")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["scene"] = file.ToJsonString() });
    }

    private static void SetCmd(JsonArray commands, int index, int opcode, string bodyJson, int totalCount)
    {
        var node = JsonNode.Parse(bodyJson)!.AsObject();
        node["label"] = $"L{index:D4}";
        node["next"] = index == totalCount - 1 ? null : $"L{index + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
        commands[index] = node;
    }

    [Fact]
    public void ConfirmNoJump_parks_in_WaitingForConfirm_and_routes_yes_vs_no()
    {
        // L0001: confirmNoJump -> L0004
        // L0002: setMusic 10 (yes branch)
        // L0003: end keep
        // L0004: setMusic 20 (no branch)
        // L0005: end keep
        var events = BuildCollection(6, cmds =>
        {
            SetCmd(cmds, 1, 0x000A, """{"op":"confirmNoJump","to":"L0004"}""", 6);
            SetCmd(cmds, 2, 0x0043, """{"op":"setMusic","musicId":10,"mode":0}""", 6);
            SetCmd(cmds, 3, 0x0000, """{"op":"end","mode":"keep"}""", 6);
            SetCmd(cmds, 4, 0x0043, """{"op":"setMusic","musicId":20,"mode":0}""", 6);
            SetCmd(cmds, 5, 0x0000, """{"op":"end","mode":"keep"}""", 6);
        });

        var yesSession = new TriggerScriptSession(events, Language());
        yesSession.Start("scene", "npc", 5);
        Assert.Equal(TriggerScriptPhase.WaitingForConfirm, yesSession.Phase);
        Assert.True(yesSession.BlocksSceneUpdates);
        var req = Assert.IsType<TriggerConfirmRequest>(yesSession.PendingConfirm);
        Assert.False(yesSession.AcknowledgeConfirm(Guid.NewGuid(), true));
        Assert.True(yesSession.AcknowledgeConfirm(req.Id, confirmed: true));
        Assert.Equal(TriggerScriptPhase.Completed, yesSession.Phase);
        Assert.Equal(10, yesSession.Music?.MusicId);

        var noSession = new TriggerScriptSession(events, Language());
        noSession.Start("scene", "npc", 5);
        var noReq = Assert.IsType<TriggerConfirmRequest>(noSession.PendingConfirm);
        Assert.True(noSession.AcknowledgeConfirm(noReq.Id, confirmed: false));
        Assert.Equal(TriggerScriptPhase.Completed, noSession.Phase);
        Assert.Equal(20, noSession.Music?.MusicId);
    }

    [Fact]
    public void ConfirmNoJump_closure_rejects_unsupported_no_branch_before_parking()
    {
        var events = BuildCollection(5, cmds =>
        {
            SetCmd(cmds, 1, 0x000A, """{"op":"confirmNoJump","to":"L0003"}""", 5);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 5);
            SetCmd(cmds, 3, 0x008B, """{"op":"raw"}""", 5); // unsupported raw
        });
        var session = new TriggerScriptSession(events, Language());
        Assert.Throws<InvalidDataException>(() => session.Start("scene", "npc", 5));
        Assert.Equal(TriggerScriptPhase.Ready, session.Phase);
    }

    [Fact]
    public void WaitForAnyKey_and_Delay_park_in_WaitingForTransition_with_exact_parameters()
    {
        var events = BuildCollection(5, cmds =>
        {
            SetCmd(cmds, 1, 0x004D, """{"op":"waitForAnyKey"}""", 5);
            SetCmd(cmds, 2, 0x0085, """{"op":"delay","delayUnits":5}""", 5);
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":7,"mode":0}""", 5);
        });
        var session = new TriggerScriptSession(events, Language());
        session.Start("scene", "npc", 5);
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        var waitKey = Assert.IsType<TriggerTransitionRequest>(session.PendingTransition);
        Assert.Equal("waitForAnyKey", waitKey.Kind);
        Assert.Equal(0, waitKey.Parameter);

        Assert.True(session.AcknowledgeTransition(waitKey.Id));
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        var delay = Assert.IsType<TriggerTransitionRequest>(session.PendingTransition);
        Assert.Equal("delay", delay.Kind);
        Assert.Equal(400, delay.Parameter); // 5 * 80 ms

        Assert.True(session.AcknowledgeTransition(delay.Id));
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        Assert.Equal(7, session.Music?.MusicId);
    }

    [Theory]
    [InlineData(101, 11)] // Never jumps, even at the maximum draw.
    [InlineData(21, 11)]  // Reachable target not selected by 20.
    [InlineData(20, 22)]  // Equality takes the jump.
    public void RandomJump_checks_both_targets_before_drawing_but_executes_only_the_selected_one(int rate, int expectedMusic)
    {
        TriggerEventCollection Branch(string target, bool unsupported = false) => BuildCollection(6, cmds =>
        {
            SetCmd(cmds, 1, 0x0006, $$$"""{"op":"randomJump","rate":{{{rate}}},"to":"{{{target}}}"}""", 6);
            SetCmd(cmds, 2, 0x0043, """{"op":"setMusic","musicId":11,"mode":0}""", 6);
            if (unsupported) SetCmd(cmds, 4, 0x0032, """{"op":"raw"}""", 6);
            else SetCmd(cmds, 4, 0x0043, """{"op":"setMusic","musicId":22,"mode":0}""", 6);
        });

        var missing = Assert.Throws<InvalidDataException>(() => Branch("L0099"));
        Assert.Contains("dangling reference 'L0099'", missing.Message);
        var random = new SequenceRandom(20);
        var invalid = new TriggerScriptSession(Branch("L0004", unsupported: true), Language(), random: random);
        var error = Assert.Throws<InvalidDataException>(() => invalid.Start("scene", "npc", 5));
        Assert.Contains("@0004", error.Message);
        Assert.Contains("raw", error.Message);
        Assert.Null(invalid.Music);
        Assert.Equal(0, random.Draws);

        var valid = new TriggerScriptSession(Branch("L0004"), Language(), random: random);
        valid.Start("scene", "npc", 5);
        Assert.Equal(TriggerScriptPhase.Completed, valid.Phase);
        Assert.Equal(expectedMusic, valid.Music?.MusicId);
        Assert.Equal(1, random.Draws);
    }

    [Fact]
    public void RandomBranch_draws_zero_to_count_minus_one_and_validates_all_branch_targets()
    {
        // L0001: randomBranch count=3 -> L0002 (draw=0), L0003 (draw=1), L0004 (draw=2)
        var events = BuildCollection(7, cmds =>
        {
            SetCmd(cmds, 1, 0x00A2, """{"op":"randomBranch","count":3}""", 7);
            SetCmd(cmds, 2, 0x0003, """{"op":"goto","to":"L0005","limit":0}""", 7);
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":22,"mode":0}""", 7);
            SetCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 5, 0x0043, """{"op":"setMusic","musicId":11,"mode":0}""", 7);
            SetCmd(cmds, 6, 0x0000, """{"op":"end","mode":"keep"}""", 7);
        });

        // draw=0 -> L0002 -> goto L0005 -> music 11
        var s0 = new TriggerScriptSession(events, Language(), random: new SequenceRandom(0));
        s0.Start("scene", "npc", 5);
        Assert.Equal(TriggerScriptPhase.Completed, s0.Phase);
        Assert.Equal(11, s0.Music?.MusicId);

        // draw=1 -> L0003 -> music 22 -> L0004 end
        var s1 = new TriggerScriptSession(events, Language(), random: new SequenceRandom(1));
        s1.Start("scene", "npc", 5);
        Assert.Equal(TriggerScriptPhase.Completed, s1.Phase);
        Assert.Equal(22, s1.Music?.MusicId);

        // draw=2 -> L0004 -> end immediately (no music)
        var s2 = new TriggerScriptSession(events, Language(), random: new SequenceRandom(2));
        s2.Start("scene", "npc", 5);
        Assert.Equal(TriggerScriptPhase.Completed, s2.Phase);
        Assert.Null(s2.Music);

        // Missing RNG rejects in closure validation before any side effect
        var noRng = new TriggerScriptSession(events, Language());
        Assert.Throws<InvalidDataException>(() => noRng.Start("scene", "npc", 5));

        // Out-of-bounds count rejects in closure validation
        var oob = BuildCollection(3, cmds =>
        {
            SetCmd(cmds, 1, 0x00A2, """{"op":"randomBranch","count":3}""", 3);
        });
        var oobSession = new TriggerScriptSession(oob, Language(), random: new SequenceRandom(0));
        Assert.Throws<InvalidDataException>(() => oobSession.Start("scene", "npc", 5));
    }

    [Fact]
    public void SetDialog_0x003E_centerWindow_is_Full_capability_without_RngWord_restriction()
    {
        var cap = TriggerScriptSession.SupportedOpcodes[0x003E];
        Assert.Equal(OpcodeSupportLevel.Full, cap.Level);
        Assert.Null(cap.Note);
    }

    private static StaticSceneRules MakeRules(params SceneObject[] objects) =>
        new(new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]), objects);

    private static SceneSprite TestSprite(int id = 42) =>
        new(id, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));

    private static StaticLeader TestLeader(int x = 320, int y = 320, int direction = 0) =>
        new((short)x, (short)y, direction, 0, 0, 3,
            new SceneSprite(41, Enumerable.Range(0, 16).Select(i => new SceneFrame(i, 20, 30))));

    [Fact]
    public void Auto_0x00A7_advances_autoEntry_and_rejects_0x0008_while_trigger_rejects_0x00A7()
    {
        var sprite = TestSprite();
        var eventsA7 = BuildCollection(4, cmds =>
        {
            SetCmd(cmds, 1, 0x00A7, """{"op":"advanceEntry"}""", 4);
            SetCmd(cmds, 2, 0x000F, """{"op":"face","direction":3,"frame":0}""", 4);
            SetCmd(cmds, 3, 0x0000, """{"op":"end","mode":"keep"}""", 4);
        });
        // Trigger MUST reject 0x00A7
        var trig = new TriggerScriptSession(eventsA7, Language());
        Assert.Throws<InvalidDataException>(() => trig.Start("scene", "npc", 5));

        // Auto accepts 0x00A7: tick 1 advances AutoEntry 1 -> 2; tick 2 faces East (3)
        var rules = MakeRules(new SceneObject(6, 352, 320, 1, 0, 0, 42, 3, 0, 0, sprite) { AutoEntry = 1 });
        var session = new DynamicEventSession(rules, TestLeader(), eventsA7, Language(), 1, 0, 0);
        var obj6 = session.World.Objects.Single(o => o.Id == 6);
        session.Update(100);
        Assert.Equal(2, obj6.AutoEntry);
        session.Update(200);
        Assert.Equal(3, obj6.Direction);
        Assert.Equal(3, obj6.AutoEntry);

        // Auto MUST reject 0x0008
        var events08 = BuildCollection(4, cmds =>
        {
            SetCmd(cmds, 1, 0x0008, """{"op":"advanceEntry"}""", 4);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 4);
        });
        Assert.Throws<InvalidDataException>(() => new DynamicEventSession(rules, TestLeader(), events08, Language(), 1, 0, 0));
    }

    [Fact]
    public void Auto_0x0004_call_executes_trigger_and_does_not_overwrite_object_triggerEntry()
    {
        var sprite = TestSprite();
        // Auto L0001: call L0004 (caller=0 -> obj6); L0002: end keep
        // Trigger L0004: setState obj6=2; L0005: end advance (returns 6, must NOT overwrite obj6.TriggerEntry!)
        var events = BuildCollection(7, cmds =>
        {
            SetCmd(cmds, 1, 0x0004, """{"op":"call","to":"L0004","eventObjectId":0}""", 7);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 4, 0x0049, """{"op":"setState","eventObjectId":65535,"state":2}""", 7);
            SetCmd(cmds, 5, 0x0001, """{"op":"end","mode":"advance"}""", 7);
        });
        var rules = MakeRules(new SceneObject(6, 352, 320, 1, 0, 0, 42, 3, 0, 0, sprite) { TriggerEntry = 99, AutoEntry = 1 });
        var session = new DynamicEventSession(rules, TestLeader(), events, Language(), 1, 0, 0);
        var obj6 = session.World.Objects.Single(o => o.Id == 6);

        session.Update(100);
        Assert.Equal(2, obj6.State);
        Assert.Equal(2, obj6.AutoEntry);
        Assert.Equal(99, obj6.TriggerEntry); // auto 0x0004 never clobbers TriggerEntry
    }

    [Fact]
    public void Auto_0x0006_randomJump_supports_same_tick_jump_and_target_zero_stay()
    {
        var sprite = TestSprite();
        // L0001: randomJump rate=50 to=L0000 (target 0 -> stay when draw >= 50, advance when draw < 50)
        // L0002: randomJump rate=50 to=L0004 (nonzero target -> same-tick jump to L0004 face East)
        // L0003: end keep
        // L0004: face direction=3 frame=0
        // L0005: end keep
        var events = BuildCollection(6, cmds =>
        {
            SetCmd(cmds, 1, 0x0006, """{"op":"randomJump","rate":50,"to":"L0000"}""", 6);
            SetCmd(cmds, 2, 0x0006, """{"op":"randomJump","rate":50,"to":"L0004"}""", 6);
            SetCmd(cmds, 3, 0x0000, """{"op":"end","mode":"keep"}""", 6);
            SetCmd(cmds, 4, 0x000F, """{"op":"face","direction":3,"frame":0}""", 6);
            SetCmd(cmds, 5, 0x0000, """{"op":"end","mode":"keep"}""", 6);
        });
        var rules = MakeRules(new SceneObject(6, 352, 320, 1, 0, 0, 42, 3, 0, 0, sprite) { AutoEntry = 1 });
        // Draw 1: 80 >= 50 with target 0 -> stays at 1!
        // Draw 2: 20 < 50 -> advances to 2!
        // Draw 3: 75 >= 50 with target 4 -> jumps to 4 AND executes face(3) in the SAME tick, ending at 5!
        var session = new DynamicEventSession(rules, TestLeader(), events, Language(), 1, 0, 0, random: new SequenceRandom(80, 20, 75));
        var obj6 = session.World.Objects.Single(o => o.Id == 6);

        session.Update(100);
        Assert.Equal(1, obj6.AutoEntry); // stayed on target 0
        session.Update(200);
        Assert.Equal(2, obj6.AutoEntry); // fell through
        session.Update(300);
        Assert.Equal(3, obj6.Direction); // jumped and ran L0004 in same tick
        Assert.Equal(5, obj6.AutoEntry);
    }

    [Fact]
    public void Auto_0xFFFF_DOS_skips_and_auto_reuses_shared_PAL_InterpretInstruction_opcodes()
    {
        var sprite = TestSprite();
        // L0001: 0xFFFF showDialog -> DOS skip to L0002
        // L0002: setObjectPosition obj6 -> (400, 300)
        // L0003: setMusic 9
        // L0004: setObjectScript (77, 12, slot 2)
        // L0005: addItem (50, 2)
        // L0006: end keep
        var events = BuildCollection(7, cmds =>
        {
            SetCmd(cmds, 1, 0xFFFF, """{"op":"showDialog","messageId":61,"descriptionLineWord":0}""", 7);
            SetCmd(cmds, 2, 0x0013, """{"op":"setObjectPosition","eventObjectId":0,"x":400,"y":300}""", 7);
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":9,"mode":0}""", 7);
            SetCmd(cmds, 4, 0x0090, """{"op":"setObjectScript","objectId":77,"value":12,"slotIndex":2}""", 7);
            SetCmd(cmds, 5, 0x001F, """{"op":"addItem","itemId":50,"count":2}""", 7);
            SetCmd(cmds, 6, 0x0000, """{"op":"end","mode":"keep"}""", 7);
        });
        var inventory = new InventoryLiveState([]);
        var rules = MakeRules(new SceneObject(6, 352, 320, 1, 0, 0, 42, 3, 0, 0, sprite) { AutoEntry = 1 });
        var session = new DynamicEventSession(rules, TestLeader(), events, Language(), 1, 0, 0, inventoryLiveState: inventory);
        var obj6 = session.World.Objects.Single(o => o.Id == 6);

        session.Update(100); Assert.Equal(2, obj6.AutoEntry); // 0xFFFF skipped
        session.Update(200); Assert.Equal((400, 300), (obj6.X, obj6.Y)); // 0x0013
        session.Update(300); Assert.Equal(9, session.Music?.MusicId); // 0x0043
        session.Update(400); Assert.Equal(12, session.World.ObjectScripts[(77, 2)]); // 0x0090
        session.Update(500); Assert.Equal(2, inventory.GetAmount(50)); // 0x001F
        Assert.Equal(6, obj6.AutoEntry);
    }

    [Fact]
    public void Full_scene_Search_triggers_any_scene_object_without_selectedEntry_and_reuses_updated_TriggerEntry()
    {
        var sprite = TestSprite();
        // L0001: setMusic 11; L0002: end advance (returns 3)
        // L0003: setMusic 22; L0004: end keep
        // L0005: setMusic 33; L0006: end keep
        var events = BuildCollection(7, cmds =>
        {
            SetCmd(cmds, 1, 0x0043, """{"op":"setMusic","musicId":11,"mode":0}""", 7);
            SetCmd(cmds, 2, 0x0001, """{"op":"end","mode":"advance"}""", 7);
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":22,"mode":0}""", 7);
            SetCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 5, 0x0043, """{"op":"setMusic","musicId":33,"mode":0}""", 7);
            SetCmd(cmds, 6, 0x0000, """{"op":"end","mode":"keep"}""", 7);
        });
        // Leader at (320, 320) facing South (0): sample 1 is (304, 328).
        // Obj 5 at (304, 328) with TriggerMode=1, TriggerEntry=1.
        // Obj 7 at (336, 312) (North sample 1 when facing North=2) with TriggerMode=1, TriggerEntry=5.
        var rules = MakeRules(
            new SceneObject(5, 304, 328, 1, 0, 0, 42, 3, 0, 0, sprite) { TriggerMode = 1, TriggerEntry = 1 },
            new SceneObject(7, 336, 312, 1, 0, 0, 42, 3, 0, 0, sprite) { TriggerMode = 1, TriggerEntry = 5 });
        var session = new DynamicEventSession(rules, TestLeader(320, 320, direction: 0), events, Language(), 1, 0, 0);

        // First search hits obj 5 @ 1 -> sets music 11, advances obj 5 TriggerEntry to 3
        session.PressSearch();
        Assert.True(session.Update(100));
        var req1 = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal(5, req1.Caller);
        Assert.Equal(1, req1.SourceAddress);
        var t1 = session.StartTrigger(req1.Id);
        Assert.Equal(TriggerScriptPhase.Completed, t1.Phase);
        Assert.True(session.Update(200)); // CompleteTrigger -> Returning
        Assert.Equal(11, session.Music?.MusicId);
        Assert.Equal(3, session.World.Objects.Single(o => o.Id == 5).TriggerEntry);

        // Second search on obj 5 after return cooldown runs its NEW TriggerEntry=3 -> music 22!
        Assert.True(session.Update(300)); // Returning -> Exploring
        session.PressSearch();
        Assert.True(session.Update(400));
        var req2 = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal(5, req2.Caller);
        Assert.Equal(3, req2.SourceAddress);
        var t2 = session.StartTrigger(req2.Id);
        Assert.Equal(TriggerScriptPhase.Completed, t2.Phase);
        Assert.True(session.Update(500));
        Assert.Equal(22, session.Music?.MusicId);
    }

    [Fact]
    public void Full_scene_Touch_uses_exact_play_c_distance_threshold_faces_party_and_skips_vanishing()
    {
        var sprite = TestSprite();
        var events = BuildCollection(4, cmds =>
        {
            SetCmd(cmds, 1, 0x0043, """{"op":"setMusic","musicId":44,"mode":0}""", 4);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 4);
        });
        // mode=4 threshold is (4-4)*32+16 = 16.
        // Boundary: |dx| + 2|dy| = 16 (NOT < 16) -> must NOT trigger.
        var exactBoundary = MakeRules(
            new SceneObject(8, 304, 320, 1, 0, 0, 42, 3, 0, 0, sprite) { TriggerMode = 4, TriggerEntry = 1 });
        var noHit = new DynamicEventSession(exactBoundary, TestLeader(320, 320), events, Language(), 1, 0, 0);
        noHit.Update(100);
        Assert.Null(noHit.PendingTrigger);

        // Vanishing object (VanishTime=5) inside touch range must NOT trigger Touch; counts down to 4.
        var vanishing = MakeRules(
            new SceneObject(8, 310, 318, 1, 0, 0, 42, 3, 0, 0, sprite) { VanishTime = 5, TriggerMode = 4, TriggerEntry = 1 });
        var vanishSession = new DynamicEventSession(vanishing, TestLeader(320, 320), events, Language(), 1, 0, 0);
        vanishSession.Update(100);
        Assert.Null(vanishSession.PendingTrigger);
        Assert.Equal(4, vanishSession.World.Objects.Single(o => o.Id == 8).VanishTime);

        // Inside range: mode=5 threshold is (5-4)*32+16 = 48.
        // Leader (320, 320), Obj 8 at (300, 312): xOffset=+20 (>0), yOffset=+8 (>0) => |20| + 2|8| = 36 < 48!
        // Facing: xOffset > 0 && yOffset > 0 => East (3).
        var inRange = MakeRules(
            new SceneObject(8, 300, 312, 1, 0, 0, 42, 3, 0, 0, sprite) { TriggerMode = 5, TriggerEntry = 1 });
        var hitSession = new DynamicEventSession(inRange, TestLeader(320, 320), events, Language(), 1, 0, 0);
        Assert.True(hitSession.Update(100));
        var req = Assert.IsType<DynamicEventTriggerRequest>(hitSession.PendingTrigger);
        Assert.Equal(8, req.Caller);
        Assert.Equal(1, req.SourceAddress);
        Assert.Equal(3, hitSession.World.Objects.Single(o => o.Id == 8).Direction);
        Assert.Equal(0, hitSession.World.Objects.Single(o => o.Id == 8).CurrentFrame);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    public void Touch_returns_resume_at_the_next_object_before_auto_and_movement(int entry, int nextEntry)
    {
        var events = BuildCollection(7, cmds =>
        {
            SetCmd(cmds, 2, 1, """{"op":"end","mode":"advance"}""", 7);
            SetCmd(cmds, 4, 15, """{"op":"face","direction":3,"frame":0}""", 7);
            SetCmd(cmds, 5, 15, """{"op":"face","direction":2,"frame":0}""", 7);
        });
        var before = new SceneObject(4, 288, 320, 1, 3, 0, 0, 0, 0, 0);
        var touch = before with { Id = 5, X = 320, VanishTime = 0, TriggerMode = 4, TriggerEntry = (ushort)entry };
        var rules = MakeRules(before, touch, touch with { Id = 6, TriggerEntry = (ushort)(entry == 0 ? 0 : 1) },
            before with { Id = 7, VanishTime = -3 }, before with { Id = 8, VanishTime = 0, AutoEntry = 4 });
        var session = new DynamicEventSession(rules, TestLeader(320, 320), events, Language(), 1, 0, 0);
        var objects = session.World.Objects;
        uint now = 0;
        for (int round = 1; round <= 2; round++)
        {
            if (round == 2) session.Press(ExplorationKey.EastPrimary);
            session.Update(now += 100);
            if (entry != 0)
            {
                foreach (int caller in new[] { 5, 6 })
                {
                    var request = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
                    Assert.Equal(caller, request.Caller);
                    Assert.Equal(caller == 6 ? 1 : round == 1 ? entry : nextEntry, request.SourceAddress);
                    Assert.Equal((3 - round, round - 4), (objects[0].VanishTime, objects[3].VanishTime));
                    Assert.Equal((uint)round - 1, session.World.FrameNumber);
                    session.StartTrigger(request.Id);
                    session.Update(now += 100);
                }
            }
            Assert.False(session.BlocksSceneUpdates);
            Assert.Equal(nextEntry, objects[1].TriggerEntry);
            Assert.Equal((3 - round, round - 3), (objects[0].VanishTime, objects[3].VanishTime));
            Assert.Equal((round == 1 ? 3 : 2, 4 + round), (objects[4].Direction, objects[4].AutoEntry));
            Assert.Equal((uint)round, session.World.FrameNumber);
        }
        Assert.Equal((336, 328), (session.World.Leader.X, session.World.Leader.Y));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnteringScene_without_onEnter_checks_Touch_then_Auto_on_the_first_tick(bool inTouchRange)
    {
        var sprite = TestSprite();
        var events = BuildCollection(4, cmds =>
        {
            SetCmd(cmds, 1, 0x000F, """{"op":"face","direction":3,"frame":0}""", 4);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 4);
        });
        var rules = MakeRules(
            new SceneObject(5, inTouchRange ? (ushort)310 : (ushort)288, 320, 1, 0, 0, 42, 3, 0, 0, sprite)
                { TriggerMode = 4, TriggerEntry = 1 },
            new SceneObject(6, 352, 320, 1, 0, 0, 42, 3, 0, 0, sprite) { AutoEntry = 1 });
        var session = new DynamicEventSession(rules, TestLeader(320, 320), events, Language(), 1, 0, 0);
        session.World.EnteringScene = true;
        session.PressSearch();

        session.Update(100);
        Assert.False(session.World.EnteringScene);
        var walker = session.World.Objects.Single(o => o.Id == 6);
        if (inTouchRange)
        {
            Assert.Equal(5, Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger).Caller);
            Assert.Equal((0, 1), (walker.Direction, walker.AutoEntry)); // Parked at Touch, before Auto.
        }
        else
        {
            Assert.Null(session.PendingTrigger);
            Assert.Equal((3, 2), (walker.Direction, walker.AutoEntry));
        }
    }
}
