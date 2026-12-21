using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldEventOperandTests
{
    [TestCase(0x0010, "walkTo", 1, 176, 136, Timeout = 25000)]
    [TestCase(0x0010, "walkTo", 2, 192, 144, Timeout = 25000)]
    [TestCase(0x0046, "setPartyPos", 1, 176, 136, Timeout = 25000)]
    [TestCase(0x0046, "setPartyPos", 2, 192, 144, Timeout = 25000)]
    public async Task Movement_stays_dormant_until_search_then_hands_control_back_at_the_new_position(
        int opcode, string op, int h, int x, int y)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObject1Trigger(1)
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"{{{op}}}","x":5,"y":8,"h":{{{h}}},"next":"L0002","source":{"index":1,"opcode":{{{opcode}}},"operands":[5,8,{{{h}}}]}},
                  {"label":"L0002","op":"setStateRange","fromEventObjectId":2,"toEventObjectId":2,"state":0,"next":"L0003","source":{"index":2,"opcode":154,"operands":[2,2,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var main = host.Main;
            AssertThat(main.WorldManifest!.SaveContentIdentity).IsEqual(fixture.SourceIdentity);
            var world = main.Dynamic!.World;
            var npc = world.Objects[0];
            var marker = world.Objects[1];
            AssertThat((npc.X, npc.Y, marker.State)).IsEqual((144, 120, 2));
            AssertThat(((int)world.Leader.X, (int)world.Leader.Y)).IsEqual((160, 112));
            host.Tap(Key.Enter);
            await host.WaitFor(() => marker.State == 0 && !main.Dynamic.BlocksSceneUpdates, "movement and following range write");
            AssertThat((npc.X, npc.Y)).IsEqual(opcode == 0x0010 ? (x, y) : (144, 120));
            var leader = main.Exploration!.Leader;
            AssertThat(((int)leader.X, (int)leader.Y)).IsEqual(opcode == 0x0046 ? (x, y) : (160, 112));
            host.Press(Key.Right);
            await host.WaitFor(() => main.Exploration.Leader.X != leader.X, "first eastward step after the trigger");
            host.Release(Key.Right);
            AssertThat(((int)main.Exploration.Leader.X, (int)main.Exploration.Leader.Y)).IsEqual((leader.X + 16, leader.Y + 8));
        });
    }

    [TestCase(2, 2, 2, Timeout = 25000)]
    [TestCase(0x9002, 2, 2, Timeout = 25000)]
    [TestCase(0x9002, 0x9002, 1, Timeout = 25000)]
    public async Task Search_moves_object_two_and_retains_the_zone_branch_and_next_action_on_revisit(
        int operand, int zoneId, int expectedState)
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithAdditionalScene(new(2, 2, WEventObjectIndex: 2, NextEventObjectIndex: 3, SpriteIds: [10]))
            .WithEventObjects(
                new() { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 1 },
                new() { OwnerId = 2, X = 224, Y = 160, State = 1, SpriteId = 11, SpriteFrames = 1 },
                new() { OwnerId = 3, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 8, SpriteId = 10, SpriteFrames = 1 })
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setObjectPosition","eventObjectId":{{{operand}}},"x":128,"y":128,"next":"L0002","source":{"index":1,"opcode":19,"operands":[{{{operand}}},128,128]}},
                  {"label":"L0002","op":"objectOutOfZoneJump","eventObjectId":{{{zoneId}}},"zoneUnits":1,"to":"L0004","next":"L0003","source":{"index":2,"opcode":131,"operands":[{{{zoneId}}},1,4]}},
                  {"label":"L0003","op":"setState","eventObjectId":2,"state":2,"next":"L0004","source":{"index":3,"opcode":73,"operands":[2,2,0]}},
                  {"label":"L0004","op":"changeScene","sceneId":2,"next":"L0005","source":{"index":4,"opcode":89,"operands":[2,0,0]}},
                  {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0006","op":"moveObject","eventObjectId":2,"xOffset":16,"yOffset":8,"next":"L0007","source":{"index":6,"opcode":125,"operands":[2,16,8]}},
                  {"label":"L0007","op":"end","mode":"keep","next":"L0008","source":{"index":7,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0008","op":"changeScene","sceneId":1,"next":"L0009","source":{"index":8,"opcode":89,"operands":[1,0,0]}},
                  {"label":"L0009","op":"end","mode":"keep","next":null,"source":{"index":9,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var main = host.Main;
            AssertThat(main.WorldManifest!.SaveContentIdentity).IsEqual(fixture.SourceIdentity);
            var world = main.Dynamic!.World;
            foreach (int destination in new[] { 2, 1 })
            {
                host.Tap(Key.Enter);
                await host.WaitFor(() => main.Failure is not null || (main.ActiveScene?.MapId == destination
                    && !world.EnteringScene && !main.Dynamic.BlocksSceneUpdates && main.ActiveWorldTransition is null),
                    $"search enters scene {destination}");
                host.AssertHealthy();
                AssertThat(world.SceneId).IsEqual(destination);
            }
            var caller = world.Objects.Single(o => o.Id == 1);
            var target = world.Objects.Single(o => o.Id == 2);
            AssertThat((caller.X, caller.Y, caller.TriggerEntry)).IsEqual((144, 120, 6));
            AssertThat((target.X, target.Y, target.State)).IsEqual((128, 128, expectedState));
            host.Tap(Key.Enter);
            await host.WaitFor(() => target.X != 128 && !main.Dynamic.BlocksSceneUpdates, "next search moves the retained object");
            AssertThat((target.X, target.Y)).IsEqual((144, 136));
        });
    }
}
