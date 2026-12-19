using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Tests.DynamicEventSessionTests;

namespace Pal.Core.UnitTests;

public sealed class SceneEntryTimingTests
{
    [Theory]
    [InlineData(0x63, 2, 1, 3, 0, 1, 200, 192)]
    [InlineData(0x63, 1, 0, 1, 65535, 1, 200, 200)]
    [InlineData(0x63, 0, 65535, 3, 65534, 3, 200, 192)]
    [InlineData(0x62, 0, 65535, 0, 65534, 0, 208, 208)]
    public void Chase_reads_the_entry_multiplier_before_the_frame_decrements_the_word(
        int opcode, int cycles, int firstCycles, int firstRange, int secondCycles, int secondRange, int firstX, int secondX)
    {
        var script = new DynamicFixture();
        string op = opcode == 0x63 ? "speedUpEnemyChasing" : "pauseEnemyChasing";
        Set(script, 1, opcode, $$$"""{"op":"{{{op}}}","cycles":{{{cycles}}}}""");
        Set(script, 2, 1, """{"op":"end","mode":"advance"}""");
        // Distance 80 is inside 3 x 32, but outside 1 x 32 even after the first step.
        for (int i = 15; i <= 16; i++)
            Set(script, i, 0x4C, """{"op":"chasePlayer","chaseRange":1,"speed":4,"floating":1}""");
        Set(script, 17, 0, """{"op":"end","mode":"keep"}""");
        var session = Start(script, 1, new SceneObject(1, 208, 128, 1, 0, 0, 0, 0, 0, 0) { AutoEntry = 15 });
        var world = session.World;
        var npc = world.Objects[0];
        Assert.Equal((0u, 0, 1), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.ChaseRange));
        session.Update(100);
        Assert.Equal((1u, 3, 16, firstX), (world.FrameNumber, world.Scenes[1].OnEnter, npc.AutoEntry, npc.X));
        Assert.Equal((firstCycles, firstRange), (world.ChaseSpeedChangeCycles, world.ChaseRange));
        Assert.False(session.Update(101));
        Assert.Equal((1u, firstCycles), (world.FrameNumber, world.ChaseSpeedChangeCycles));
        session.Update(200);
        Assert.Equal((2u, 3, 17, secondX), (world.FrameNumber, world.Scenes[1].OnEnter, npc.AutoEntry, npc.X));
        Assert.Equal((secondCycles, secondRange), (world.ChaseSpeedChangeCycles, world.ChaseRange));
    }

    [Theory]
    [InlineData(0, 0, 0, 1)]
    [InlineData(2, 0, 3, 1)]
    [InlineData(1, 1, 3, 2)]
    [InlineData(1, 65535, 3, 2)]
    public void Entry_clears_search_but_keeps_both_auto_steps_and_held_east(
        int entry, int scene, int returned, int tableMap)
    {
        var script = new DynamicFixture();
        Set(script, 1, 0x99, $$"""{"op":"changeSceneMap","sceneId":{{scene}},"mapNum":2}""");
        Set(script, 2, 1, """{"op":"end","mode":"advance"}""");
        Set(script, 15, 0x6C, """{"op":"walkNpcStep","eventObjectId":1,"xOffset":16,"yOffset":8}""");
        Set(script, 16, 0x6C, """{"op":"walkNpcStep","eventObjectId":1,"xOffset":16,"yOffset":8}""");
        Set(script, 17, 0, """{"op":"end","mode":"keep"}""");
        var session = Start(script, entry, new SceneObject(1, 176, 120, 1, -1, 0, 0, 0, 0, 0)
            { AutoEntry = 15, TriggerMode = 1, TriggerEntry = 9 });
        var world = session.World;
        var npc = world.Objects[0];
        int receipts = 0;
        void CommitCurrentMap()
        {
            if (world.PendingMapReload is null) return;
            receipts++;
            Assert.True(session.CommitMapReload(new StaticSceneRules(new SceneMap(2, new uint[16384], [new SceneFrame(0, 32, 15)]), [])));
        }
        // Supply the same synchronous receipt as the campaign host, not a second Update.
        world.WorldChanged += CommitCurrentMap;
        try
        {
            session.PressSearch();
            session.Press(ExplorationKey.EastPrimary);
            session.Update(100);
            Assert.False(world.EnteringScene);
            Assert.Null(world.PendingMapReload);
            Assert.Null(session.PendingTrigger);
            Assert.Equal((returned, tableMap, scene == 65535 ? 2 : 1),
                (world.Scenes[1].OnEnter, world.Scenes[1].MapId, world.ActiveRules!.MapId));
            Assert.Equal((1u, 0, 16, 192, 128, 176, 120), (world.FrameNumber, npc.VanishTime, npc.AutoEntry,
                npc.X, npc.Y, (int)world.Leader.X, (int)world.Leader.Y));
            session.Update(200);
            Assert.Equal((2u, 17, 208, 136, 192, 128), (world.FrameNumber, npc.AutoEntry,
                npc.X, npc.Y, (int)world.Leader.X, (int)world.Leader.Y));
            session.Release(ExplorationKey.EastPrimary);
            session.PressSearch();
            session.Update(300);
            Assert.Equal((1, 9), (session.PendingTrigger!.Caller, session.PendingTrigger.SourceAddress));
            Assert.Equal(scene == 65535 ? 1 : 0, receipts);
        }
        finally { world.WorldChanged -= CommitCurrentMap; }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(-1, 0)]
    [InlineData(2, 1)]
    [InlineData(-2, -1)]
    public void Vanish_skips_touch_but_allows_auto_on_the_tick_that_reaches_zero(short initial, int remaining)
    {
        var script = new DynamicFixture();
        Set(script, 1, 1, """{"op":"end","mode":"advance"}""");
        Set(script, 15, 0x7D, """{"op":"moveObject","eventObjectId":1,"xOffset":4,"yOffset":2}""");
        Set(script, 16, 0, """{"op":"end","mode":"keep"}""");
        var session = Start(script, 0, new SceneObject(1, 160, 112, 1, initial, 0, 0, 0, 0, 0)
            { TriggerMode = 4, TriggerEntry = 1, AutoEntry = 15 });
        var world = session.World;
        var obj = world.Objects[0];
        session.Update(100);
        Assert.Null(session.PendingTrigger);
        Assert.Equal(remaining, obj.VanishTime);
        Assert.Equal(remaining == 0 ? (16, 164, 114) : (15, 160, 112), (obj.AutoEntry, obj.X, obj.Y));
        session.Update(200);
        if (remaining == 0)
        {
            Assert.Equal((1u, 65535), (world.FrameNumber, world.ChaseSpeedChangeCycles));
            var request = session.PendingTrigger!;
            Assert.Equal((1, 1), (request.Caller, request.SourceAddress));
            session.StartTrigger(request.Id);
            session.Update(300);
            Assert.Equal(2, obj.TriggerEntry);
        }
        else Assert.Equal(1, obj.TriggerEntry);
        Assert.Null(session.PendingTrigger);
        Assert.Equal((2u, 65534, 0, 16, 164, 114),
            (world.FrameNumber, world.ChaseSpeedChangeCycles, obj.VanishTime, obj.AutoEntry, obj.X, obj.Y));
    }

    private static DynamicEventSession Start(DynamicFixture script, int entry, params SceneObject[] objects)
    {
        var role = new BattleRoleSnapshot(0, 1, 100, 100, 50, 50, new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal),
            [0, 0, 0, 0, 0, 0], [], [0, 0, 0, 0, 0, 0, 0, 0, 0], 0);
        var rules = new StaticSceneRules(new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]), objects);
        var bundle = DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            [new CampaignSceneDefinition(1, 1, entry, 0, 0, objects.Length)], objects, [role], DynamicFixture.Leader().Sprite, rules));
        return new DynamicEventSession(bundle.World, rules, script.Load(),
            new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]));
    }

    private static void Set(DynamicFixture script, int index, int opcode, string body)
    {
        var command = JsonNode.Parse(body)!.AsObject();
        command["label"] = $"L{index:D4}";
        command["next"] = $"L{index + 1:D4}";
        command["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""");
        script.Commands[index] = command;
    }
}
