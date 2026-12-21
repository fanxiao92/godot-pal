using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class WorldSceneEntryTests
{
    [TestCase(2, 2, false, Timeout = 25000)]
    [TestCase(2, 3, true, Timeout = 25000)]
    [TestCase(1, 2, true, Timeout = 25000)]
    [TestCase(1, 3, false, Timeout = 25000)]
    public async Task Placement_uses_the_logical_window_then_entry_faces_the_last_search_caller(
        int destination, int target, bool placed)
    {
        using var fixture = WindowCampaign(destination, target);
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            var world = session.World;
            var caller = world.AllObjects[0];
            var oldLast = world.AllObjects[1];
            var newFirst = world.AllObjects[2];
            var back = world.AllObjects[3];
            void CheckPlacement()
            {
                AssertThat((oldLast.X, oldLast.Y, oldLast.State)).IsEqual(
                    placed && target == 2 ? (144, 120, 1) : (224, 160, 0));
                AssertThat((newFirst.X, newFirst.Y, newFirst.State)).IsEqual(
                    placed && target == 3 ? (144, 120, 1) : (256, 176, 0));
            }

            var calls = new List<TriggerScriptSession>();
            session.ScriptSessionCreated += calls.Add;
            try
            {
                host.Tap(Key.Enter);
                await host.WaitFor(() => session.Trigger?.PendingTransition?.Kind == "waitForAnyKey", "placement before commit");
                await host.AwaitUpdates(1); // Let the host arm the key receipt after the search redraw.
                AssertThat((world.SceneId, main.ActiveScene!.MapId, main.WorldSceneSwitches)).IsEqual((1, 1, 0));
                AssertThat(world.Objects.Select(o => o.Id).ToArray()).ContainsExactly(1, 2);
                AssertThat(world.EffectiveSceneId).IsEqual(destination);
                AssertThat((calls.Single().ScriptSuccess, calls[0].ReturnEntry)).IsEqual((placed, placed ? 4 : 1));
                CheckPlacement();

                host.Tap(Key.Enter);
                await host.WaitFor(() => session.Trigger is null, "search return");
                AssertThat(caller.TriggerEntry).IsEqual(6);
                if (destination == 2)
                {
                    AssertThat((world.SceneId, main.ActiveScene!.MapId, main.WorldSceneSwitches)).IsEqual((2, 2, 1));
                    AssertThat(world.Objects.Select(o => o.Id).ToArray()).ContainsExactly(3, 4);
                    CheckPlacement();
                    await host.WaitFor(() => !world.EnteringScene, "first destination update");
                    AssertThat(calls.Select(c => c.Caller).ToArray()).ContainsExactly(1, 1);
                    AssertThat((caller.Direction, caller.CurrentFrame, caller.TriggerIdleCount)).IsEqual((3, 1, 1));
                    AssertThat((newFirst.Direction, newFirst.CurrentFrame, newFirst.TriggerIdleCount)).IsEqual((0, 0, 0));
                    AssertThat((caller.TriggerEntry, world.Scenes[2].OnEnter, main.WorldCash!.Cash)).IsEqual((6, 13, 7u));
                    await host.WaitFor(() => main.ActiveWorldTransition is null, "destination fade");
                    host.Tap(Key.Enter);
                    await host.WaitFor(() => world.SceneId == 1 && !world.EnteringScene, "return to scene 1");
                    AssertThat((main.ActiveScene!.MapId, main.WorldSceneSwitches, back.TriggerEntry)).IsEqual((1, 2, 16));
                    AssertThat((caller.Direction, caller.CurrentFrame, caller.TriggerIdleCount)).IsEqual((3, 1, 1));
                    AssertThat(world.Objects.Select(o => o.Id).ToArray()).ContainsExactly(1, 2);
                }
                else
                {
                    AssertThat(main.WorldSceneSwitches).IsEqual(0);
                    AssertThat((caller.TriggerIdleCount, world.Scenes[2].OnEnter)).IsEqual((0, 9));
                }

                CheckPlacement();
                await host.WaitFor(() => !session.BlocksSceneUpdates && main.ActiveWorldTransition is null, "next investigation");
                uint before = world.FrameNumber;
                host.Tap(Key.Enter);
                await host.WaitFor(() => world.FrameNumber > before && !session.BlocksSceneUpdates, "counted continuation");
                AssertThat((caller.TriggerEntry, caller.TriggerIdleCount)).IsEqual(destination == 2 ? (8, 0) : (7, 1));
                AssertThat(main.WorldCash!.Cash).IsEqual(destination == 2 ? 7u : 0u);
                AssertThat(calls.Select(c => c.Caller).ToArray()).ContainsExactly(
                    destination == 2 ? new[] { 1, 1, 4, 1 } : new[] { 1, 1 });
                CheckPlacement();
            }
            finally { session.ScriptSessionCreated -= calls.Add; }
        });
    }

    [TestCase(2, 4, 0, Timeout = 25000)]
    [TestCase(3, 6, 7, Timeout = 25000)]
    public async Task First_entry_without_a_predecessor_does_not_spend_the_search_objects_count(
        int opcode, int next, int grant)
    {
        // The initial FFFF has no owner. 0002 returns the target; 0003 executes it now.
        string gate = opcode == 2 ? "\"op\":\"end\",\"mode\":\"redirect\"" : "\"op\":\"goto\"";
        using var fixture = SyntheticCampaignFixture.Create()
            .WithScenes(scenes => scenes[0] = scenes[0] with { WScriptOnEnter = 1 })
            .WithEventObject1Trigger(2)
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"waitForAnyKey","next":"L0002","source":{"index":1,"opcode":77,"operands":[0,0,0]}},
                  {"label":"L0002",{{{gate}}},"to":"L0004","limit":2,"next":"L0003","source":{"index":2,"opcode":{{{opcode}}},"operands":[4,2,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0004","op":"changeCash","amount":7,"to":"L0000","next":"L0005","source":{"index":4,"opcode":30,"operands":[7,0,0]}},
                  {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var session = host.Main.Dynamic!;
            var world = session.World;
            var npc = world.Objects[0];
            await host.WaitFor(() => session.Trigger?.PendingTransition?.Kind == "waitForAnyKey", "first entry");
            AssertThat(session.Trigger!.Caller).IsEqual(0);
            host.Tap(Key.Enter);
            await host.WaitFor(() => !session.BlocksSceneUpdates && host.Main.ActiveWorldTransition is null, "entry return");
            AssertThat(world.Scenes[1].OnEnter).IsEqual(next);
            AssertThat((npc.TriggerEntry, npc.TriggerIdleCount, world.Objects[1].TriggerIdleCount)).IsEqual((2, 0, 0));
            AssertThat(host.Main.WorldCash!.Cash).IsEqual((uint)grant);

            uint before = world.FrameNumber;
            host.Tap(Key.Enter);
            await host.WaitFor(() => world.FrameNumber > before && !session.BlocksSceneUpdates, "bound search through the same gate");
            AssertThat((npc.TriggerEntry, npc.TriggerIdleCount, world.Scenes[1].OnEnter)).IsEqual((next, 1, next));
            AssertThat(host.Main.WorldCash.Cash).IsEqual((uint)(grant * 2));
        });
    }

    private static SyntheticCampaignFixture WindowCampaign(int destination, int target) =>
        SyntheticCampaignFixture.Create()
            .WithAdditionalScene(new(2, 2, WScriptOnEnter: 9, WEventObjectIndex: 2, NextEventObjectIndex: 4, SpriteIds: [10, 11]))
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 3 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, SpriteId = 11, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 3, X = 256, Y = 176, SpriteId = 11, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 4, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 14, SpriteId = 10, SpriteFrames = 3 })
            // L1: both maps are open. Only successful placement reaches advanceEntry before the key wait.
            // L6: a second search reaches the limit only if scene 2's L9 entry used object 1's counter.
            // L14: object 4 returns without modifying either placement target.
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"changeScene","sceneId":{{{destination}}},"next":"L0002","source":{"index":1,"opcode":89,"operands":[{{{destination}}},0,0]}},
                  {"label":"L0002","op":"placeUsedItem","eventObjectId":{{{target}}},"state":1,"to":"L0004","next":"L0003","source":{"index":2,"opcode":132,"operands":[{{{target}}},1,4]}},
                  {"label":"L0003","op":"advanceEntry","next":"L0004","source":{"index":3,"opcode":8,"operands":[0,0,0]}},
                  {"label":"L0004","op":"waitForAnyKey","next":"L0005","source":{"index":4,"opcode":77,"operands":[0,0,0]}},
                  {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0006","op":"end","mode":"redirect","to":"L0007","limit":2,"next":"L0007","source":{"index":6,"opcode":2,"operands":[7,2,0]}},
                  {"label":"L0007","op":"end","mode":"advance","next":"L0008","source":{"index":7,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0009","op":"face","direction":3,"frame":1,"next":"L0010","source":{"index":9,"opcode":15,"operands":[3,1,0]}},
                  {"label":"L0010","op":"changeCash","amount":7,"to":"L0000","next":"L0011","source":{"index":10,"opcode":30,"operands":[7,0,0]}},
                  {"label":"L0011","op":"end","mode":"redirect","to":"L0013","limit":2,"next":"L0012","source":{"index":11,"opcode":2,"operands":[13,2,0]}},
                  {"label":"L0012","op":"end","mode":"keep","next":"L0013","source":{"index":12,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0013","op":"end","mode":"keep","next":"L0014","source":{"index":13,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0014","op":"changeScene","sceneId":1,"next":"L0015","source":{"index":14,"opcode":89,"operands":[1,0,0]}},
                  {"label":"L0015","op":"end","mode":"advance","next":"L0016","source":{"index":15,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0016","op":"end","mode":"keep","next":null,"source":{"index":16,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
}
