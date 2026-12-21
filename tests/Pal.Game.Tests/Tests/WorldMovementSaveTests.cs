using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using Pal.Core.Save;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;
using static Pal.Game.Tests.WorldScriptWordSaveTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldMovementSaveTests
{
    [TestCase(224, 112, false, 220, 114, 216, 116, Timeout = 25000)]
    [TestCase(0, 112, false, 65532, 114, 65528, 116, Timeout = 25000)]
    [TestCase(32768, 65535, true, 32768, 65535, 32764, 1, Timeout = 25000)]
    public async Task Npc_auto_step_survives_menu_save_title_load_and_next_step_after_revisit(
        int x, int y, bool animateOnly, int savedX, int savedY, int nextX, int nextY)
    {
        using var fixture = NpcCampaign(x, y, animateOnly);
        string saves = $"user://npc-step-{Guid.NewGuid():N}";
        try
        {
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves)))
            {
                await host.AwaitUpdates(1);
                var npc = host.Main.Dynamic!.World.Objects.Single(o => o.Id == 2);
                await host.WaitFor(() => npc.AutoEntry == 2, "one NPC auto step");
                await SelectFirstSaveSlot(host);
                var storage = host.Main.SaveStorage!;
                AssertThat(storage.SlotExists(1)).IsFalse();
                var before = (npc.X, npc.Y, npc.CurrentFrame);
                int updates = host.UpdateCount;
                host.Tap(Key.Enter);
                await host.WaitFor(() => host.Main.Failure is not null || host.UpdateCount > updates, "save decision");
                AssertThat((before, host.Main.Failure, storage.SlotExists(1))).IsEqual(((savedX, savedY, 1), (string?)null, true));
                var save = PlayerSaveJson.Decode(storage.ReadSlot(1)!, fixture.SourceIdentity);
                var row = save.World.Objects.Single(o => o.ObjectId == 2);
                AssertThat((row.X, row.Y, row.CurrentFrame, row.AutoEntry)).IsEqual((savedX, savedY, 1, 2));
            }

            using var cold = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: true));
            await LoadFromTitle(cold);
            var world = cold.Main.Dynamic!.World;
            var loaded = world.Objects.Single(o => o.Id == 2);
            AssertThat((loaded.X, loaded.Y, loaded.CurrentFrame, loaded.AutoEntry)).IsEqual((savedX, savedY, 1, 2));
            await ChangeScene(cold, 2);
            await ChangeScene(cold, 1);
            var revisited = world.Objects.Single(o => o.Id == 2);
            AssertThat((revisited.X, revisited.Y, revisited.CurrentFrame)).IsEqual((savedX, savedY, 1));
            AssertThat(world.Objects[0].TriggerEntry).IsEqual(5);
            cold.Tap(Key.Enter);
            await cold.WaitFor(() => revisited.CurrentFrame != 1, "next NPC step");
            AssertThat((revisited.X, revisited.Y, revisited.CurrentFrame)).IsEqual((nextX, nextY, 2));
            cold.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase(true, 0, 22, Timeout = 25000)]
    [TestCase(true, 23, 0, Timeout = 25000)]
    [TestCase(true, 23, 22, Timeout = 25000)]
    [TestCase(true, 0, 0, Timeout = 25000)]
    [TestCase(false, 0, 22, Timeout = 25000)]
    public async Task Follower_slots_and_walking_formation_survive_title_load_scene_change_and_next_step(
        bool originalPair, int first, int second)
    {
        int[] expected = (originalPair, first, second) switch
        {
            (true, 0, 22) => [20, 22],
            (true, 23, 0) => [23],
            (true, 23, 22) => [23, 22],
            (true, 0, 0) => [],
            (false, 0, 22) => [0, 22],
            _ => throw new ArgumentException("Unknown follower case")
        };
        using var fixture = FollowerCampaign(originalPair, first, second);
        string saves = $"user://followers-{Guid.NewGuid():N}";
        try
        {
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves)))
            {
                await UpdateFollowers(host, originalPair);
                // 0x0046 places A at trail 1. Only slots written by 0x0098 move to trail 3/4.
                AssertFormation(host, expected, originalPair && first == 0 ? (176, 104) : (208, 88), (224, 80));
                await WalkEast(host, 176, 120);
                AssertFormation(host, expected, (192, 96), (208, 88));
                var save = await Save(host, fixture);
                AssertThat(save.World.Followers.ToArray()).ContainsExactly(expected);
                AssertThat(((int)save.World.Leader.X, (int)save.World.Leader.Y, save.World.Leader.Direction)).IsEqual((176, 120, 3));
                AssertThat(save.World.Trail.Select(t => ((int)t.X, (int)t.Y, t.Direction)).ToArray())
                    .ContainsExactly((160, 112, 3), (160, 112, 0), (176, 104, 0), (192, 96, 0), (208, 88, 0));
            }

            using var cold = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: true));
            await LoadFromTitle(cold);
            AssertFormation(cold, expected, (192, 96), (208, 88));
            await ChangeScene(cold, 2);
            var leader = cold.Main.Dynamic!.World.Leader;
            AssertThat(((int)leader.X, (int)leader.Y, leader.Direction)).IsEqual((176, 120, 3));
            AssertFormation(cold, expected, (192, 96), (208, 88));
            await WalkEast(cold, 192, 128);
            AssertFormation(cold, expected, (176, 104), (192, 96));
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static async Task UpdateFollowers(WorldBoundaryHost host, bool originalPair)
    {
        await host.AwaitUpdates(1);
        var world = host.Main.Dynamic!.World;
        await host.WaitFor(() => !world.EnteringScene && !host.Main.Dynamic.BlocksSceneUpdates
            && world.FrameNumber != 0, "initial party placement");
        AssertThat((world.PartyTrail[1].X, world.PartyTrail[3].X, world.PartyTrail[4].X)).IsEqual((176, 208, 224));
        AssertFormation(host, originalPair ? [20, 21] : [], (176, 104), (192, 96));
        host.Tap(Key.Enter);
        await host.WaitFor(() => world.Objects[0].TriggerEntry == 6 && !host.Main.Dynamic.BlocksSceneUpdates,
            "search updated follower slots");
        host.AssertHealthy();
    }

    private static void AssertFormation(WorldBoundaryHost host, int[] expected, (int X, int Y) first, (int X, int Y) second)
    {
        var world = host.Main.Dynamic!.World;
        AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0);
        AssertThat(world.Followers.ToArray()).ContainsExactly(expected);
        var poses = world.PartyMemberPoses;
        AssertThat(poses.Count).IsEqual(expected.Length);
        var plan = host.Main.WorldRenderPlan!;
        var drawn = plan.Commands.Where(c => c.Source == SceneDrawSource.Leader && c.ResourceId != 1).ToArray();
        AssertThat(drawn.Length).IsEqual(expected.Count(id => id != 0));
        for (int i = 0; i < expected.Length; i++)
        {
            var pose = poses[i];
            var position = i == 0 ? first : second;
            AssertThat((pose.IsFollower, pose.PartyIndex, pose.RoleOrSpriteId, pose.Direction)).IsEqual((true, i + 1, expected[i], 0));
            AssertThat((pose.X, pose.Y)).IsEqual(position);
            if (expected[i] == 0) continue;
            var actor = drawn.Single(c => c.ResourceId == expected[i]);
            // Synthetic sprites are 16 px wide; the party baseline sorts 10 px below the anchor.
            AssertThat((actor.Left + plan.CameraX + 8, actor.SortY + plan.CameraY - 10)).IsEqual(position);
            AssertThat(actor.FrameIndex).IsEqual(pose.StepFrame3);
        }
    }

    private static async Task WalkEast(WorldBoundaryHost host, int x, int y)
    {
        var world = host.Main.Dynamic!.World;
        int before = world.Leader.X;
        host.Press(Key.Right);
        await host.WaitFor(() => world.Leader.X != before, "one eastward step");
        host.Release(Key.Right);
        AssertThat(((int)world.Leader.X, (int)world.Leader.Y, world.Leader.Direction)).IsEqual((x, y, 3));
        host.AssertHealthy();
    }

    private static SyntheticCampaignFixture FollowerCampaign(bool originalPair, int first, int second) =>
        SyntheticCampaignFixture.Create()
            .WithFollowerSprites(20, 21, 22, 23)
            .WithScenes(scenes => scenes[0] = scenes[0] with { WScriptOnEnter = originalPair ? 1 : 2 })
            .WithAdditionalScene(new(2, 2, WEventObjectIndex: 2, NextEventObjectIndex: 3, SpriteIds: [10]))
            .WithEventObjects(
                new() { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 4, SpriteId = 10, SpriteFrames = 1 },
                new() { OwnerId = 2, X = 192, Y = 128, State = 1, TriggerMode = 1, TriggerEntry = 7, SpriteId = 11, SpriteFrames = 1 },
                new() { OwnerId = 3, X = 224, Y = 160, State = 1, SpriteId = 10, SpriteFrames = 1 })
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setFollower","spriteNum0":20,"spriteNum1":21,"next":"L0002","source":{"index":1,"opcode":152,"operands":[20,21,0]}},
                  {"label":"L0002","op":"setPartyPos","x":5,"y":7,"h":0,"next":"L0003","source":{"index":2,"opcode":70,"operands":[5,7,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0004","op":"setFollower","spriteNum0":{{{first}}},"spriteNum1":{{{second}}},"next":"L0005","source":{"index":4,"opcode":152,"operands":[{{{first}}},{{{second}}},0]}},
                  {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0007","op":"changeScene","sceneId":2,"next":"L0008","source":{"index":7,"opcode":89,"operands":[2,0,0]}},
                  {"label":"L0008","op":"end","mode":"keep","next":null,"source":{"index":8,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();

    private static async Task ChangeScene(WorldBoundaryHost host, int destination)
    {
        var main = host.Main;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.ActiveScene!.MapId == destination && !main.Dynamic!.World.EnteringScene
            && !main.Dynamic.BlocksSceneUpdates && main.ActiveWorldTransition is null, $"enter scene {destination}");
        AssertThat(main.Dynamic!.World.SceneId).IsEqual(destination);
        host.AssertHealthy();
    }

    private static SyntheticCampaignFixture NpcCampaign(int x, int y, bool animateOnly)
    {
        string step = animateOnly ? "\"op\":\"animateObject\",\"eventObjectId\":0" : "\"op\":\"walkStep\",\"direction\":0";
        return SyntheticCampaignFixture.Create()
            .WithAdditionalScene(new(2, 2, WEventObjectIndex: 2, NextEventObjectIndex: 3, SpriteIds: [10]))
            .WithEventObjects(
                new() { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 3, SpriteId = 10, SpriteFrames = 1 },
                new() { OwnerId = 2, X = x, Y = y, State = 1, AutoEntry = 1, SpriteId = 11, SpriteFrames = 3 },
                new() { OwnerId = 3, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 7, SpriteId = 10, SpriteFrames = 1 })
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001",{{{step}}},"next":"L0002","source":{"index":1,"opcode":{{{(animateOnly ? 135 : 11)}}},"operands":[0,0,0]}},
                  {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0003","op":"changeScene","sceneId":2,"next":"L0004","source":{"index":3,"opcode":89,"operands":[2,0,0]}},
                  {"label":"L0004","op":"end","mode":"advance","next":"L0005","source":{"index":4,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0005","op":"call","to":"L0009","eventObjectId":2,"next":"L0006","source":{"index":5,"opcode":4,"operands":[9,2,0]}},
                  {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0007","op":"changeScene","sceneId":1,"next":"L0008","source":{"index":7,"opcode":89,"operands":[1,0,0]}},
                  {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0009","op":"walkStep","direction":0,"next":"L000A","source":{"index":9,"opcode":11,"operands":[0,0,0]}},
                  {"label":"L000A","op":"end","mode":"keep","next":null,"source":{"index":10,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
    }
}
