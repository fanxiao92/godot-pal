using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class MovementChaseSpatialOpcodesTests
{
    private sealed class FixedRandom(int value = 0) : IBattleRandom
    {
        public int NextInclusive(int from, int to) => Math.Clamp(value, from, to);
        public float NextInclusive(float from, float to) => from;
    }

    private static SceneSprite MinimalSprite(int spriteId = 1) =>
        new(spriteId, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));

    private static SceneMap MinimalMap(int mapId, params (int X, int Y, int H)[] blockedTiles)
    {
        var cells = new uint[64 * 128 * 2];
        foreach (var (x, y, h) in blockedTiles)
            cells[(y * 64 + x) * 2 + h] = 0x2000u;
        return new SceneMap(mapId, cells, [new SceneFrame(0, 32, 15)]);
    }

    private static DialogueLanguagePackage MinimalLanguage() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("Hi")])]);

    private static BattleRoleSnapshot MakeRole(int roleId) =>
        new(roleId, 1, 100, 100, 50, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal),
            [0, 0, 0, 0, 0, 0], [], [0, 0, 0, 0, 0, 0, 0, 0, 0], 0);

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
        var file = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["fileId"] = "scene",
            ["entries"] = new JsonArray(),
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

    private static NewGameWorldBundle MakeWorld(SceneObject[] objects, SceneMap? map = null, CampaignSceneDefinition[]? scenes = null)
    {
        var sprite = MinimalSprite(10);
        var m = map ?? MinimalMap(101);
        var s = scenes ??
        [
            new CampaignSceneDefinition(1, 101, 0, 0, 0, objects.Length)
        ];
        var scene1Objs = objects.Where(o => o.Id > s[0].EventObjectStartIndex && o.Id <= s[0].EventObjectEndIndex).ToArray();
        var rules = new StaticSceneRules(m, scene1Objs);
        var bundle = DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            s, objects, Enumerable.Range(0, 6).Select(MakeRole).ToArray(), sprite, rules));
        bundle.World.EnteringScene = false;
        return bundle;
    }

    private static DynamicEventSession StartSceneTransition(int opcode, string command)
    {
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, opcode, command, 6);
            SetCmd(cmds, 2, 0x0054, """{"op":"useNightPalette"}""", 6);
            SetCmd(cmds, 4, 0x007D, """{"op":"moveObject","eventObjectId":1,"xOffset":1,"yOffset":0}""", 6);
            SetCmd(cmds, 5, 0x0003, """{"op":"goto","to":"L0004","limit":0}""", 6);
        });
        var npc = new SceneObject(1, 224, 160, 1, 0, 0, 42, 3, 0, 0, MinimalSprite(42)) { AutoEntry = 4 };
        var session = new DynamicEventSession(new StaticSceneRules(MinimalMap(101), [npc]),
            new StaticLeader(320, 320, 0, 0, 0, 3, MinimalSprite()), events, MinimalLanguage(), 1, 1, 0);
        session.World.EnteringScene = true;
        Assert.True(session.Update(0));
        return session;
    }

    [Theory]
    [InlineData(0x0093, "{\"op\":\"sceneFade\",\"step\":16}", 4)]
    [InlineData(0x0093, "{\"op\":\"sceneFade\",\"step\":-24}", 3)]
    [InlineData(0x0080, "{\"op\":\"toggleDayNightPalette\",\"paletteOnly\":0}", 32)]
    public void Scene_fades_run_one_auto_instruction_per_frame_and_hold_the_last_frame(int opcode, string command, int frames)
    {
        var session = StartSceneTransition(opcode, command);
        var trigger = session.Trigger!;
        for (int i = 1; i <= frames; i++)
        {
            Assert.True(session.Update((uint)i * 100));
            Assert.Equal(224 + i, session.World.Objects[0].X);
            Assert.Equal((uint)i, session.World.FrameNumber);
            Assert.Equal(TriggerScriptPhase.WaitingForTransition, trigger.Phase);
        }
        Assert.True(session.Update((uint)(frames + 1) * 100));
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal((160, 112), (session.World.PartyOffsetX, session.World.PartyOffsetY));
    }

    [Fact]
    public void Search_faces_all_party_slots_toward_the_npc_without_turning_followers()
    {
        var events = BuildEvents(5, cmds =>
        {
            SetCmd(cmds, 1, 0x0075, """{"op":"setParty","roleId0":1,"roleId1":2,"roleId2":3}""", 5);
            SetCmd(cmds, 2, 0x0098, """{"op":"setFollower","spriteNum0":82,"spriteNum1":0}""", 5);
        });
        var npc = new SceneObject(1, 352, 304, 1, 0, 0, 42, 3, 1, 2, MinimalSprite(42))
            { TriggerMode = 1, TriggerEntry = 4 };
        var session = new DynamicEventSession(new StaticSceneRules(MinimalMap(101), [npc]),
            new StaticLeader(320, 320, 0, 0, 0, 4, MinimalSprite()), events, MinimalLanguage(), 1, 1, 0);
        var world = session.World;
        world.EnteringScene = true;
        session.Update(0);
        session.Press(ExplorationKey.NorthPrimary);
        session.PressSearch();
        Assert.True(session.Update(100));
        Assert.Equal(1, session.PendingTrigger!.Caller);
        Assert.Equal((0, 0), (world.Objects[0].Direction, world.Objects[0].CurrentFrame));
        Assert.Equal(6, world.ResolveLeaderFrame(4)); // PAL_Search uses direction * 3 even for four-frame roles.
        Assert.False(world.IsPartyWalking);
        Assert.Equal(6, world.ResolvePartyMemberFrame(1, 0));
        Assert.Equal(6, world.ResolvePartyMemberFrame(2, 0));
        Assert.Equal(2, world.ResolvePartyMemberFrame(3, 2));
    }

    [Theory]
    [InlineData(3, 0, 2)]
    [InlineData(0, 9, 0)]
    public void Touch_stands_before_presenting_a_directional_npc_only(int spriteFrames, int frame, int phase)
    {
        var events = BuildEvents(4, cmds =>
            SetCmd(cmds, 1, 0x0015, """{"op":"setPartyFacing","direction":0,"gesture":9,"memberIndex":0}""", 4));
        var npc = new SceneObject(1, 320, 320, 1, 0, 0, 42, (ushort)spriteFrames, 0, 0, MinimalSprite(42))
            { TriggerMode = 4, TriggerEntry = 3 };
        var session = new DynamicEventSession(new StaticSceneRules(MinimalMap(101), [npc]),
            new StaticLeader(320, 320, 0, 0, 0, 3, MinimalSprite()), events, MinimalLanguage(), 1, 1, 0);
        session.World.EnteringScene = true;
        Assert.True(session.Update(0));
        Assert.Equal(1, session.PendingTrigger!.Caller);
        Assert.Equal(frame, session.World.ResolveLeaderFrame(3));
        Assert.Equal(phase, session.Current.Leader.StepPhase);
    }

    [Fact]
    public void Battle_bound_redraw_does_not_reset_the_exploration_pose()
    {
        var events = BuildEvents(4, cmds =>
        {
            SetCmd(cmds, 1, 0x0015, """{"op":"setPartyFacing","direction":0,"gesture":9,"memberIndex":0}""", 4);
            SetCmd(cmds, 2, 0x0005, """{"op":"redraw","delayUnits":1,"updateGestures":1}""", 4);
        });
        var world = MakeWorld([]).World;
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), world);
        var player = new ClassicBattlePlayer(0, Hp: 100, MaxHp: 100, Attack: 30, Defense: 10, Dexterity: 20);
        var enemy = new ClassicBattleEnemy(1, Level: 1, Hp: 100, Attack: 10, Defense: 5, Dexterity: 10, PhysicalResistance: 1);
        trigger.BindBattle(new ClassicBattleSession(new ClassicBattleDefinition([player], [enemy]), new FixedRandom()));
        trigger.StartAtAddress(1, 1);
        Assert.Equal("redraw", trigger.PendingTransition!.Kind);
        Assert.Equal(9, world.ResolveLeaderFrame(3));
        Assert.Equal(0, world.Leader.StepPhase);
    }

    [Fact]
    public void Layer_only_move_keeps_the_current_gait_and_member_frames()
    {
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, 0x0075, """{"op":"setParty","roleId0":1,"roleId1":2,"roleId2":0}""", 6);
            SetCmd(cmds, 2, 0x006E, """{"op":"moveParty","xOffset":16,"yOffset":8,"layerUnits":0}""", 6);
            SetCmd(cmds, 3, 0x004D, """{"op":"waitForAnyKey"}""", 6);
            SetCmd(cmds, 4, 0x006E, """{"op":"moveParty","xOffset":0,"yOffset":0,"layerUnits":3}""", 6);
        });
        var world = MakeWorld([]).World;
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), world);
        trigger.StartAtAddress(1, 1);
        var partner = Assert.Single(world.PartyMemberPoses);
        Assert.True(world.IsPartyWalking);
        Assert.Equal(1, world.ResolveLeaderFrame(3));
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));
        Assert.Equal((176, 120, 24), (world.Leader.X, world.Leader.Y, world.Leader.Layer));
        Assert.True(world.IsPartyWalking);
        Assert.Equal(1, world.ResolveLeaderFrame(3));
        Assert.Equal(partner, Assert.Single(world.PartyMemberPoses));
    }

    [Theory]
    [InlineData(0x007A, "partyWalkTo")]
    [InlineData(0x0044, "rideEventObject")]
    public void Party_motion_runs_autos_on_each_step_including_arrival_before_the_next_opcode(int opcode, string op)
    {
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, opcode, $$"""{"op":"{{op}}","x":11,"y":21,"h":0}""", 6);
            SetCmd(cmds, 2, 0x0049, """{"op":"setState","eventObjectId":2,"state":0}""", 6);
            SetCmd(cmds, 4, 0x007D, """{"op":"moveObject","eventObjectId":2,"xOffset":1,"yOffset":0}""", 6);
            SetCmd(cmds, 5, 0x0003, """{"op":"goto","to":"L0004","limit":0}""", 6);
        });
        var mount = new SceneObject(1, 320, 320, 1, 0, 0, 42, 3, 0, 0, MinimalSprite(42))
            { TriggerEntry = 1, TriggerMode = 4 };
        var npc = new SceneObject(2, 224, 160, 1, 0, 0, 42, 3, 0, 0, MinimalSprite(42)) { AutoEntry = 4 };
        var session = new DynamicEventSession(new StaticSceneRules(MinimalMap(101), [mount, npc]),
            new StaticLeader(320, 320, 0, 0, 0, 3, MinimalSprite()), events, MinimalLanguage(), 1, 0, 0);
        Assert.True(session.Update(0));
        var trigger = session.StartTrigger(session.PendingTrigger!.Id);
        for (int i = 1; i <= 4; i++)
        {
            Assert.True(session.Update((uint)i * 100));
            Assert.Equal(224 + i, session.World.Objects[1].X);
            Assert.Equal((uint)i, session.World.FrameNumber);
            Assert.Equal(320 + 8 * i, session.World.Leader.X);
            Assert.Equal(opcode == 0x0044 ? 320 + 8 * i : 320, session.World.Objects[0].X);
        }
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(0, session.World.Objects[1].State);
    }

    [Fact]
    public void Menu_wait_continues_from_entry_to_touch_to_auto_without_restarting_the_frame()
    {
        var events = BuildEvents(19, cmds =>
        {
            SetCmd(cmds, 1, 0x0015, """{"op":"setPartyFacing","direction":0,"gesture":9,"memberIndex":0}""", 19);
            SetCmd(cmds, 2, 0x0009, """{"op":"waitUpdate","frames":2,"runTriggers":1,"updateGestures":1}""", 19);
            SetCmd(cmds, 4, 0x004D, """{"op":"waitForAnyKey"}""", 19);
            SetCmd(cmds, 5, 0x0015, """{"op":"setPartyFacing","direction":0,"gesture":7,"memberIndex":0}""", 19);
            SetCmd(cmds, 7, 0x004D, """{"op":"waitForAnyKey"}""", 19);
            SetCmd(cmds, 8, 0x0049, """{"op":"setState","eventObjectId":2,"state":0}""", 19);
            SetCmd(cmds, 9, 0x0015, """{"op":"setPartyFacing","direction":0,"gesture":6,"memberIndex":0}""", 19);
            SetCmd(cmds, 10, 0x0001, """{"op":"end","mode":"advance"}""", 19);
            SetCmd(cmds, 12, 0x0004, """{"op":"call","to":"L0014","eventObjectId":0}""", 19);
            SetCmd(cmds, 14, 0x004D, """{"op":"waitForAnyKey"}""", 19);
            SetCmd(cmds, 15, 0x0015, """{"op":"setPartyFacing","direction":0,"gesture":8,"memberIndex":0}""", 19);
            SetCmd(cmds, 17, 0x007D, """{"op":"moveObject","eventObjectId":5,"xOffset":1,"yOffset":0}""", 19);
        });
        var before = new SceneObject(1, 192, 160, 1, 4, 0, 0, 0, 0, 0);
        var touch = new SceneObject(2, 320, 320, 1, 0, 0, 0, 0, 0, 0) { TriggerMode = 4, TriggerEntry = 7 };
        var after = before with { Id = 3, VanishTime = -4 };
        var auto = before with { Id = 4, VanishTime = 0, AutoEntry = 12 };
        var last = auto with { Id = 5, AutoEntry = 17 };
        var session = new DynamicEventSession(new StaticSceneRules(MinimalMap(101), [before, touch, after, auto, last]),
            new StaticLeader(320, 320, 0, 0, 0, 3, MinimalSprite()), events, MinimalLanguage(), 1, 4, 0);
        var world = session.World;
        world.EnteringScene = true;
        var menu = session.CreateScriptSession();
        menu.StartAtAddress(1, 1);
        Assert.True(session.AdvanceMenuScriptTick(menu, 0));
        Assert.False(world.EnteringScene);
        Assert.Equal((0, 2), (world.ResolveLeaderFrame(3), world.Leader.StepPhase));
        Assert.Equal(4, world.Objects[0].VanishTime);
        void Resume(int address, uint time)
        {
            var child = Assert.IsType<TriggerScriptSession>(session.Trigger);
            Assert.Equal(address, child.PendingTransition!.Position.SourceAddress);
            Assert.Equal(2, menu.PendingSceneWait!.FramesRemaining);
            Assert.Equal(0u, world.FrameNumber);
            Assert.False(session.AdvanceMenuScriptTick(menu, time - 1));
            Assert.True(child.AcknowledgeTransition(child.PendingTransition.Id));
            Assert.True(session.AdvanceMenuScriptTick(menu, time));
        }
        Resume(4, 100);
        Assert.Equal((7, 3, -4), (world.ResolveLeaderFrame(3), world.Objects[0].VanishTime, world.Objects[2].VanishTime));
        Resume(7, 200);
        Assert.Equal(11, world.Objects[1].TriggerEntry);
        Assert.Equal((6, 3, -3), (world.ResolveLeaderFrame(3), world.Objects[0].VanishTime, world.Objects[2].VanishTime));
        Resume(14, 300);
        Assert.Equal((8, 193, 1u), (world.ResolveLeaderFrame(3), world.Objects[4].X, world.FrameNumber));
        Assert.Null(session.Trigger);
        Assert.True(session.AdvanceMenuScriptTick(menu, 400));
        Assert.Equal((0, 2, -2, 2u), (world.ResolveLeaderFrame(3), world.Objects[0].VanishTime, world.Objects[2].VanishTime, world.FrameNumber));
        Assert.Equal(TriggerScriptPhase.Completed, menu.Phase);
    }

    [Fact]
    public void Direct_auto_transition_suspends_wait_until_remaining_objects_finish()
    {
        var events = BuildEvents(9, cmds =>
        {
            SetCmd(cmds, 1, 0x0009, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":1}""", 9);
            SetCmd(cmds, 2, 0x0054, """{"op":"useNightPalette"}""", 9);
            SetCmd(cmds, 4, 0x004D, """{"op":"waitForAnyKey"}""", 9);
            SetCmd(cmds, 6, 0x007D, """{"op":"moveObject","eventObjectId":2,"xOffset":1,"yOffset":0}""", 9);
        });
        var first = new SceneObject(1, 192, 160, 1, 0, 0, 0, 0, 0, 0) { AutoEntry = 4 };
        var second = first with { Id = 2, AutoEntry = 6 };
        var session = new DynamicEventSession(new StaticSceneRules(MinimalMap(101), [first, second]),
            new StaticLeader(320, 320, 0, 0, 0, 3, MinimalSprite()), events, MinimalLanguage(), 1, 1, 0);
        var world = session.World;
        world.EnteringScene = true;
        Assert.True(session.Update(0));
        Assert.True(session.Update(100));
        var key = session.PendingAutoTransition!;
        Assert.False(world.NightPalette);
        Assert.Equal((2, 192, 0u), (world.Leader.StepPhase, world.Objects[1].X, world.FrameNumber));
        Assert.False(session.Update(200));
        Assert.True(session.AcknowledgeAutoTransition(key.Id));
        Assert.False(session.AcknowledgeAutoTransition(key.Id));
        Assert.True(world.NightPalette);
        Assert.Equal((2, 193, 1u), (world.Leader.StepPhase, world.Objects[1].X, world.FrameNumber));
    }

    [Fact]
    public void A_blocking_auto_call_resumes_the_same_party_frame_at_the_next_object()
    {
        var events = BuildEvents(9, cmds =>
        {
            SetCmd(cmds, 1, 0x007A, """{"op":"partyWalkTo","x":11,"y":21,"h":0}""", 9);
            SetCmd(cmds, 3, 0x0004, """{"op":"call","to":"L0007","eventObjectId":0}""", 9);
            SetCmd(cmds, 5, 0x007D, """{"op":"moveObject","eventObjectId":2,"xOffset":1,"yOffset":0}""", 9);
            SetCmd(cmds, 7, 0x004D, """{"op":"waitForAnyKey"}""", 9);
        });
        var first = new SceneObject(1, 192, 160, 1, 0, 0, 42, 3, 0, 0, MinimalSprite(42)) { AutoEntry = 3 };
        var second = first with { Id = 2, X = 224, AutoEntry = 5 };
        var session = new DynamicEventSession(new StaticSceneRules(MinimalMap(101), [first, second]),
            new StaticLeader(320, 320, 0, 0, 0, 3, MinimalSprite()), events, MinimalLanguage(), 1, 1, 0);
        var world = session.World;
        world.EnteringScene = true;
        Assert.True(session.Update(0));
        var outer = session.Trigger!;
        Assert.True(session.Update(100));
        var child = session.Trigger!;
        Assert.NotSame(outer, child);
        Assert.Equal((328, 224, 0u), (world.Leader.X, world.Objects[1].X, world.FrameNumber));
        Assert.False(session.Update(200));
        Assert.True(child.AcknowledgeTransition(child.PendingTransition!.Id));
        Assert.True(session.Update(300));
        Assert.Same(outer, session.Trigger);
        Assert.Equal((328, 225, 1u), (world.Leader.X, world.Objects[1].X, world.FrameNumber));
        Assert.True(session.Update(400));
        Assert.Equal((336, 225, 2u), (world.Leader.X, world.Objects[1].X, world.FrameNumber));
    }

    [Fact]
    public void Auto_scroll_advances_other_objects_without_reentering_the_scrolling_object()
    {
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, 0x007F, """{"op":"moveViewport","xOffset":-3,"yOffset":0,"frames":2}""", 6);
            SetCmd(cmds, 2, 0x0054, """{"op":"useNightPalette"}""", 6);
            SetCmd(cmds, 4, 0x007D, """{"op":"moveObject","eventObjectId":2,"xOffset":1,"yOffset":0}""", 6);
            SetCmd(cmds, 5, 0x0003, """{"op":"goto","to":"L0004","limit":0}""", 6);
        });
        var director = new SceneObject(1, 192, 160, 1, 0, 0, 42, 3, 0, 0, MinimalSprite(42)) { AutoEntry = 1 };
        var npc = director with { Id = 2, X = 224, AutoEntry = 4 };
        var session = new DynamicEventSession(new StaticSceneRules(MinimalMap(101), [director, npc]),
            new StaticLeader(320, 320, 0, 0, 0, 3, MinimalSprite()), events, MinimalLanguage(), 1, 0, 0);
        session.Update(0);
        Assert.Equal("moveViewport", session.PendingAutoTransition?.Kind);
        Assert.True(session.Update(100));
        Assert.Equal((163, 225), (session.World.PartyOffsetX, session.World.Objects[1].X));
        Assert.True(session.Update(200));
        Assert.Equal((166, 226), (session.World.PartyOffsetX, session.World.Objects[1].X));
        Assert.True(session.Update(300));
        Assert.Null(session.PendingAutoTransition);
        Assert.False(session.World.NightPalette);
        session.Update(400);
        Assert.True(session.World.NightPalette);
    }

    [Fact]
    public void MoveViewport_changes_collision_margins_on_each_scroll_step_but_not_unbounded_probes()
    {
        var session = StartSceneTransition(0x007F, """{"op":"moveViewport","xOffset":32,"yOffset":16,"frames":2}""");
        var world = session.World;
        Assert.True(world.ActiveRules!.IsBlocked(128, 96));
        Assert.False(world.ActiveRules.IsBlocked(128, 96, checkRange: false));
        Assert.True(session.Update(100));
        Assert.False(world.ActiveRules.IsBlocked(128, 96));
        Assert.True(world.ActiveRules.IsBlocked(96, 96));
        Assert.True(world.ActiveRules.IsBlocked(128, 80));
        Assert.True(world.ActiveRules.IsBlocked(59 * 32, 96));
        Assert.True(session.Update(200));
        Assert.False(world.ActiveRules.IsBlocked(96, 80));
        Assert.False(world.ActiveRules.IsBlocked(59 * 32, 96));
    }

    [Fact]
    public void MoveViewport_scrolls_one_frame_at_a_time_with_autos_and_keeps_the_leader_fixed()
    {
        var session = StartSceneTransition(0x007F, """{"op":"moveViewport","xOffset":4,"yOffset":-2,"frames":3}""");
        var world = session.World;
        var trigger = session.Trigger!;
        Assert.Equal((160, 112), (world.PartyOffsetX, world.PartyOffsetY));
        Assert.True(session.Update(100));
        Assert.Equal((156, 114, 225, 1u), (world.PartyOffsetX, world.PartyOffsetY, world.Objects[0].X, world.FrameNumber));
        Assert.False(session.Update(199));
        Assert.True(session.Update(200));
        Assert.Equal((152, 116, 226, 2u), (world.PartyOffsetX, world.PartyOffsetY, world.Objects[0].X, world.FrameNumber));
        Assert.True(session.Update(500)); // a late host update must not skip intermediate frames
        Assert.Equal((148, 118, 227, 3u), (world.PartyOffsetX, world.PartyOffsetY, world.Objects[0].X, world.FrameNumber));
        Assert.Equal((320, 320), (world.Leader.X, world.Leader.Y));
        Assert.False(world.NightPalette);
        Assert.False(session.Update(599));
        Assert.True(session.Update(600));
        Assert.True(world.NightPalette);
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(3u, world.FrameNumber);
    }

    [Theory]
    [InlineData(0x000B, 160, 112, 156, 114)]
    [InlineData(0x000B, 0, 112, 65532, 114)]
    [InlineData(0x000B, 4, 32767, 0, 32769)]
    [InlineData(0x0087, 32768, 65535, 32768, 65535)]
    public void Npc_step_keeps_both_event_coordinates_as_words_even_when_only_animating(
        int opcode, int x, int y, int expectedX, int expectedY)
    {
        var events = BuildEvents(3, cmds => SetCmd(cmds, 1, opcode, opcode == 0x000B
            ? """{"op":"walkStep","direction":0}"""
            : """{"op":"animateObject","eventObjectId":0}""", 3));
        var npc = new SceneObject(1, (ushort)x, (ushort)y, 1, 0, 0, 42, 3, 0, 0, MinimalSprite(42));
        var world = MakeWorld([npc]).World;
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), world);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        var moved = Assert.Single(world.Objects);
        Assert.Equal((expectedX, expectedY, 1), (moved.X, moved.Y, moved.CurrentFrame));
    }

    [Fact]
    public void WalkToSlow_0x0011_and_WalkToFast_0x007C_obey_dwFrameNum_parity_gate_while_WalkToFastest_0x0082_does_not()
    {
        // Obj 1 (odd ID) at (160, 112), target tile (6, 8, 0) = (192, 128) => dx=32, dy=16.
        // FrameNumber=0: (1 & 1) ^ (0 & 1) = 1 -> gate PASSES on frame 0, FAILS on frame 1!
        var events = BuildEvents(5, cmds =>
        {
            SetCmd(cmds, 1, 0x0011, """{"op":"walkToSlow","x":6,"y":8,"h":0}""", 5);
            SetCmd(cmds, 2, 0x007C, """{"op":"walkToFast","x":7,"y":9,"h":0}""", 5);
            SetCmd(cmds, 3, 0x0082, """{"op":"walkToFastest","x":8,"y":10,"h":0}""", 5);
        });
        var npc = new SceneObject(1, 160, 112, 1, 0, 0, 42, 3, 0, 0, MinimalSprite(42));
        var bundle = MakeWorld([npc]);
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.WaitingForMovement, trigger.Phase);
        Assert.True(trigger.PendingMovement!.UseFrameParity);
        Assert.Equal(2, trigger.PendingMovement.Speed);

        // Tick 0 (FrameNumber=0, odd^even=1): moves +4,+2 -> (164, 114)
        bundle.World.AdvanceTriggerTick(trigger);
        Assert.Equal(164, bundle.World.Objects[0].X);
        Assert.Equal(114, bundle.World.Objects[0].Y);
        Assert.Equal(1u, bundle.World.FrameNumber);

        // Tick 1 (FrameNumber=1, odd^odd=0): parity gate stalls -> no movement!
        bundle.World.AdvanceTriggerTick(trigger);
        Assert.Equal(164, bundle.World.Objects[0].X);
        Assert.Equal(114, bundle.World.Objects[0].Y);
        Assert.Equal(2u, bundle.World.FrameNumber);

        // Run until 0x0011 arrives -> transitions to 0x007C (speed 4, parity true)
        int guard = 0;
        while (trigger.PendingMovement?.Speed == 2 && guard++ < 50)
            bundle.World.AdvanceTriggerTick(trigger);
        Assert.Equal(192, bundle.World.Objects[0].X);
        Assert.Equal(128, bundle.World.Objects[0].Y);
        Assert.Equal(4, trigger.PendingMovement!.Speed);
        Assert.True(trigger.PendingMovement.UseFrameParity);

        // Run until 0x007C arrives -> transitions to 0x0082 (speed 8, parity false)
        guard = 0;
        while (trigger.PendingMovement?.Speed == 4 && guard++ < 50)
            bundle.World.AdvanceTriggerTick(trigger);
        Assert.Equal(224, bundle.World.Objects[0].X);
        Assert.Equal(144, bundle.World.Objects[0].Y);
        Assert.Equal(8, trigger.PendingMovement!.Speed);
        Assert.False(trigger.PendingMovement.UseFrameParity);

        // 0x0082 steps every tick without parity stall: (224,144) -> (256,160) in 2 ticks at speed 8 (+16,+8)
        bundle.World.AdvanceTriggerTick(trigger);
        Assert.Equal(240, bundle.World.Objects[0].X);
        Assert.Equal(152, bundle.World.Objects[0].Y);
        bundle.World.AdvanceTriggerTick(trigger);
        Assert.Equal(256, bundle.World.Objects[0].X);
        Assert.Equal(160, bundle.World.Objects[0].Y);
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
    }

    [Fact]
    public void Object_manipulation_opcodes_0x0012_0x0016_0x006C_0x007D_0x007E_0x0087_0x006F_0x004B_mutate_world_faithfully()
    {
        // Leader at (160, 112).
        // L0001: 0x0012 setObjectPositionRelativeToParty obj=1, xOffset=0xFF80 (-128 unsigned wrap -> 32), yOffset=16 (-> 128)
        // L0002: 0x0016 setObjectFacing obj=1, dir=2, frame=1
        // L0003: 0x0016 setObjectFacing obj=0, dir=3, frame=2 (gated on obj!=0 -> skipped!)
        // L0004: 0x006C walkNpcStep obj=1, xOffset=-4, yOffset=2 (pos=(28,130), frame 1->2)
        // L0005: 0x007D moveObject obj=1, xOffset=10, yOffset=-5 (pos=(38,125), frame stays 2)
        // L0006: 0x007E setObjectLayer obj=1, layer=-10
        // L0007: 0x0087 animateObject obj=1 (frame 2->3)
        // L0008: 0x006F syncState obj=2, state=5 (obj2.State==5 -> caller obj1.State=5)
        // L0009: 0x004B nullifyObject (caller obj1.VanishTime=-15)
        // L0010: end keep
        var events = BuildEvents(11, cmds =>
        {
            SetCmd(cmds, 1, 0x0012, """{"op":"setObjectPositionRelativeToParty","eventObjectId":1,"xOffset":65408,"yOffset":16}""", 11);
            SetCmd(cmds, 2, 0x0016, """{"op":"setObjectFacing","eventObjectId":1,"direction":2,"frame":1}""", 11);
            SetCmd(cmds, 3, 0x0016, """{"op":"setObjectFacing","eventObjectId":0,"direction":3,"frame":2}""", 11);
            SetCmd(cmds, 4, 0x006C, """{"op":"walkNpcStep","eventObjectId":1,"xOffset":-4,"yOffset":2}""", 11);
            SetCmd(cmds, 5, 0x007D, """{"op":"moveObject","eventObjectId":1,"xOffset":10,"yOffset":-5}""", 11);
            SetCmd(cmds, 6, 0x007E, """{"op":"setObjectLayer","eventObjectId":1,"layer":-10}""", 11);
            SetCmd(cmds, 7, 0x0087, """{"op":"animateObject","eventObjectId":1}""", 11);
            SetCmd(cmds, 8, 0x006F, """{"op":"syncState","eventObjectId":2,"state":5}""", 11);
            SetCmd(cmds, 9, 0x004B, """{"op":"nullifyObject"}""", 11);
        });
        var s = MinimalSprite(42);
        var bundle = MakeWorld([
            new SceneObject(1, 0, 0, 1, 0, 0, 42, 3, 0, 0, s),
            new SceneObject(2, 0, 0, 5, 0, 0, 42, 3, 0, 0, s)
        ]);
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        var o1 = bundle.World.Objects.Single(o => o.Id == 1);
        Assert.Equal(38, o1.X);
        Assert.Equal(125, o1.Y);
        Assert.Equal(2, o1.Direction);
        Assert.Equal(3, o1.CurrentFrame);
        Assert.Equal(-10, o1.Layer);
        Assert.Equal(5, o1.State);
        Assert.Equal(-15, o1.VanishTime);
    }

    [Fact]
    public void Party_move_walk_ride_gather_viewport_follower_and_playerSprite_opcodes_work_faithfully()
    {
        // L0001: 0x006E moveParty xOffset=16, yOffset=8, layerUnits=2 (Leader (160,112)->(176,120), Layer=16, Trail[0]=(160,112,0))
        // L0002: 0x007A partyWalkTo (6, 8, 0) = (192, 128) at speed 4 (dx=16, dy=8 -> 2 ticks at +8,+4)
        // L0003: 0x0044 rideEventObject (7, 9, 0) = (224, 144) at speed 4 (moves Leader AND caller obj 1 by +32,+16)
        // L0004: 0x00A1 gatherParty (all 5 trail slots == (224, 144, 3), StepPhase == 0)
        // L0005: 0x007F moveViewport xOffset=10, yOffset=5, frames=65535 (absolute snap to (10*32-160, 5*16-112)=(160,-32))
        // L0006: 0x007F moveViewport xOffset=0, yOffset=0, frames=65535 (reset PartyOffset to (160,112), no transition)
        // L0007: 0x0098 setFollower spriteNum0=82, spriteNum1=83
        // L0008: 0x0065 setPlayerSprite playerRole=0, spriteNum=55, reload=65535
        // L0009: end keep
        var events = BuildEvents(10, cmds =>
        {
            SetCmd(cmds, 1, 0x006E, """{"op":"moveParty","xOffset":16,"yOffset":8,"layerUnits":2}""", 10);
            SetCmd(cmds, 2, 0x007A, """{"op":"partyWalkTo","x":6,"y":8,"h":0}""", 10);
            SetCmd(cmds, 3, 0x0044, """{"op":"rideEventObject","x":7,"y":9,"h":0}""", 10);
            SetCmd(cmds, 4, 0x00A1, """{"op":"gatherParty"}""", 10);
            SetCmd(cmds, 5, 0x007F, """{"op":"moveViewport","xOffset":10,"yOffset":5,"frames":65535}""", 10);
            SetCmd(cmds, 6, 0x007F, """{"op":"moveViewport","xOffset":0,"yOffset":0,"frames":65535}""", 10);
            SetCmd(cmds, 7, 0x0098, """{"op":"setFollower","spriteNum0":82,"spriteNum1":83}""", 10);
            SetCmd(cmds, 8, 0x0065, """{"op":"setPlayerSprite","playerRole":0,"spriteNum":55,"reload":65535}""", 10);
        });
        var s = MinimalSprite(42);
        var bundle = MakeWorld([new SceneObject(1, 100, 100, 1, 0, 0, 42, 3, 0, 0, s)]);
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        // Parked on 0x007A partyWalkTo
        Assert.Equal(TriggerScriptPhase.WaitingForMovement, trigger.Phase);
        Assert.Equal(TriggerMovementKind.PartyWalk, trigger.PendingMovement!.Kind);
        Assert.Equal(16, bundle.World.Leader.Layer);
        Assert.Equal(new PartyTrailSlot(160, 112, 0), bundle.World.PartyTrail[0]);

        // Advance partyWalkTo (2 ticks) -> moves to 0x0044 rideEventObject
        bundle.World.AdvanceTriggerTick(trigger);
        bundle.World.AdvanceTriggerTick(trigger);
        Assert.Equal(192, bundle.World.Leader.X);
        Assert.Equal(128, bundle.World.Leader.Y);
        Assert.Equal(TriggerMovementKind.RideEventObject, trigger.PendingMovement!.Kind);

        // Advance rideEventObject (4 ticks of +8,+4) -> completes rest of script
        for (int i = 0; i < 4; i++) bundle.World.AdvanceTriggerTick(trigger);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(224, bundle.World.Leader.X);
        Assert.Equal(144, bundle.World.Leader.Y);
        Assert.Equal(132, bundle.World.Objects[0].X); // 100 + 32
        Assert.Equal(116, bundle.World.Objects[0].Y); // 100 + 16
        Assert.All(bundle.World.PartyTrail, slot => Assert.Equal(new PartyTrailSlot(224, 144, 3), slot));
        Assert.Equal(160, bundle.World.PartyOffsetX);
        Assert.Equal(112, bundle.World.PartyOffsetY);
        Assert.Equal([82, 83], bundle.World.Followers);
        Assert.Equal(55, bundle.World.PlayerSpriteNumbers[0]);
        Assert.True(bundle.World.PendingPlayerSpriteReload);
        Assert.True(bundle.World.AcknowledgePlayerSpriteReload());
    }

    [Fact]
    public void ChasePlayer_0x004C_and_Pause_SpeedUp_0x0062_0x0063_with_cycle_countdown()
    {
        // L0001: 0x0062 pauseEnemyChasing cycles=2 (ChaseRange=0)
        // L0002: 0x004C chasePlayer range=0(->8), speed=0(->4), floating=1
        // L0003: 0x0063 speedUpEnemyChasing cycles=3 (ChaseRange=3)
        // L0004: 0x004C chasePlayer range=8, speed=4, floating=1
        // L0005: end keep
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, 0x0062, """{"op":"pauseEnemyChasing","cycles":2}""", 6);
            SetCmd(cmds, 2, 0x004C, """{"op":"chasePlayer","chaseRange":0,"speed":0,"floating":1}""", 6);
            SetCmd(cmds, 3, 0x0063, """{"op":"speedUpEnemyChasing","cycles":3}""", 6);
            SetCmd(cmds, 4, 0x004C, """{"op":"chasePlayer","chaseRange":8,"speed":4,"floating":1}""", 6);
        });
        var s = MinimalSprite(42);
        var bundle = MakeWorld([new SceneObject(1, 100, 100, 1, 0, 0, 42, 3, 0, 0, s)]);
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World, random: new FixedRandom());
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(3, bundle.World.ChaseRange);
        Assert.Equal(3, bundle.World.ChaseSpeedChangeCycles);
        // Monster at (100,100) chasing leader at (160,112) at speed 4 -> direction 3 (SE: +2*4=+8, +1*4=+4) -> (108, 104)
        Assert.Equal(108, bundle.World.Objects[0].X);
        Assert.Equal(104, bundle.World.Objects[0].Y);
        Assert.Equal(3, bundle.World.Objects[0].Direction);
    }

    [Fact]
    public void Spatial_and_condition_jumps_0x0084_0x0081_0x0083_0x0094_0x0095_route_positive_and_negative_branches()
    {
        // Leader at (160, 112), Direction = 0 (South -> 1 step in front is (144, 120)).
        // Obj 1 at (144, 120), State=2 (in scene 1, directly in front of party).
        // Obj 2 at (144, 120), State=0 (in scene 1, hidden).
        // Obj 3 in scene 2 (out of scene 1).
        var events = BuildEvents(12, cmds =>
        {
            // L0001: 0x0081 notFacingObjectJump obj=1, zoneUnits=1, to=L0010 (PASSES, sets TriggerMode=6)
            SetCmd(cmds, 1, 0x0081, """{"op":"notFacingObjectJump","eventObjectId":1,"zoneUnits":1,"to":"L0010"}""", 12);
            // L0002: 0x0083 objectOutOfZoneJump obj=2, zoneUnits=1, to=L0010 (PASSES, obj1 & obj2 at same pos)
            SetCmd(cmds, 2, 0x0083, """{"op":"objectOutOfZoneJump","eventObjectId":2,"zoneUnits":1,"to":"L0010"}""", 12);
            // L0003: 0x0084 placeUsedItem obj=2, state=2, to=L0010 (PASSES, places obj2 at (144,120), State=2)
            SetCmd(cmds, 3, 0x0084, """{"op":"placeUsedItem","eventObjectId":2,"state":2,"to":"L0010"}""", 12);
            // L0004: 0x0094 stateMatchJump obj=2, state=2, to=L0006 (JUMPS to L0006!)
            SetCmd(cmds, 4, 0x0094, """{"op":"stateMatchJump","eventObjectId":2,"state":2,"to":"L0006"}""", 12);
            // L0005: setMusic 99 (skipped)
            SetCmd(cmds, 5, 0x0043, """{"op":"setMusic","musicId":99,"mode":0}""", 12);
            // L0006: 0x0095 sceneMatchJump sceneId=1, to=L0008 (JUMPS to L0008!)
            SetCmd(cmds, 6, 0x0095, """{"op":"sceneMatchJump","sceneId":1,"to":"L0008"}""", 12);
            // L0007: setMusic 88 (skipped)
            SetCmd(cmds, 7, 0x0043, """{"op":"setMusic","musicId":88,"mode":0}""", 12);
            // L0008: 0x0084 placeUsedItem obj=3 (out of scene 1 -> FAILS, marksFailed, jumps to L0010)
            SetCmd(cmds, 8, 0x0084, """{"op":"placeUsedItem","eventObjectId":3,"state":2,"to":"L0010"}""", 12);
            SetCmd(cmds, 9, 0x0000, """{"op":"end","mode":"keep"}""", 12);
            // L0010: setMusic 42
            SetCmd(cmds, 10, 0x0043, """{"op":"setMusic","musicId":42,"mode":0}""", 12);
            SetCmd(cmds, 11, 0x0000, """{"op":"end","mode":"keep"}""", 12);
        });
        var s = MinimalSprite(42);
        var scenes = new[]
        {
            new CampaignSceneDefinition(1, 101, 0, 0, 0, 2),
            new CampaignSceneDefinition(2, 102, 0, 0, 2, 3)
        };
        var bundle = MakeWorld([
            new SceneObject(1, 144, 120, 2, 0, 0, 42, 3, 0, 0, s),
            new SceneObject(2, 144, 120, 0, 0, 0, 42, 3, 0, 0, s),
            new SceneObject(3, 144, 120, 0, 0, 0, 42, 3, 0, 0, s)
        ], scenes: scenes);

        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.False(trigger.ScriptSuccess); // failed at L0008 (obj 3 out of scene 1)
        Assert.Equal(42, trigger.Music?.MusicId);
        Assert.Equal(6, bundle.World.Objects.Single(o => o.Id == 1).TriggerMode); // 5 + zoneUnits(1)
        Assert.Equal(2, bundle.World.Objects.Single(o => o.Id == 2).State);
        Assert.Equal(144, bundle.World.Objects.Single(o => o.Id == 2).X);
        Assert.Equal(120, bundle.World.Objects.Single(o => o.Id == 2).Y);
    }
}
