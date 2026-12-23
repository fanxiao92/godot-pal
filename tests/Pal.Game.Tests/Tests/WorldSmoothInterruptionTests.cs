using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldSmoothInterruptionTests
{
    [TestCase(Timeout = 20000)]
    public async Task Smooth_party_and_camera_return_together_then_a_fresh_tap_can_reach_the_touch_event()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithFollowerSprites(20)
            .WithScenes(s => s[0] = s[0] with { WScriptOnEnter = 1 })
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 368, Y = 248, State = 1, AutoEntry = 5 },
                new PalGlobalEventObject { OwnerId = 2, X = 368, Y = 248, State = 1, TriggerMode = 4, TriggerEntry = 9 })
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":3,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,3]}},
                  {"label":"L0002","op":"setFollower","spriteNum0":20,"spriteNum1":0,"next":"L0003","source":{"index":2,"opcode":152,"operands":[20,0,0]}},
                  {"label":"L0003","op":"setPartyPos","x":12,"y":16,"h":0,"next":"L0004","source":{"index":3,"opcode":70,"operands":[12,16,0]}},
                  {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0005","op":"waitUpdate","frames":3,"runTriggers":0,"updateGestures":0,"next":"L0006","source":{"index":5,"opcode":9,"operands":[3,0,0]}},
                  {"label":"L0006","op":"setState","eventObjectId":1,"state":2,"next":"L0007","source":{"index":6,"opcode":73,"operands":[1,2,0]}},
                  {"label":"L0007","op":"setState","eventObjectId":1,"state":1,"next":"L0008","source":{"index":7,"opcode":73,"operands":[1,1,0]}},
                  {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0009","op":"changeCash","amount":1,"to":"L0000","next":"L000A","source":{"index":9,"opcode":30,"operands":[1,0,0]}},
                  {"label":"L000A","op":"setState","eventObjectId":2,"state":0,"next":"L000B","source":{"index":10,"opcode":73,"operands":[2,0,0]}},
                  {"label":"L000B","op":"end","mode":"keep","next":null,"source":{"index":11,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = new WorldBoundaryHost(GameSceneConfiguration.Create(fixture.RootUri,
            titleMenu: false, movementMode: ExplorationMovementMode.Smooth));
        var main = host.Main;
        var session = main.Dynamic!;
        var world = session.World;
        uint cash = main.WorldCash!.Cash;
        PartyTrailSlot[]? trail = null;
        var samples = new List<(int State, bool Moving, bool Uncommitted, StaticScenePlan Plan)>();
        void Capture()
        {
            if (trail is null)
            {
                if (world.Objects[0].AutoEntry != 6 || main.IsSceneTransitionFadeActive) return;
                trail = world.PartyTrail.ToArray();
                host.Tap(Key.Left);
            }
            samples.Add((world.Objects[0].State, session.IsStepping,
                world.Leader is { X: 384, Y: 256, StepPhase: 0 } && world.PartyTrail.SequenceEqual(trail), main.WorldRenderPlan!));
        }
        main.UpdateCompleted += Capture;
        try { await host.WaitFor(() => world.FrameNumber >= 6, "gate closed during the step and reopened"); }
        finally { main.UpdateCompleted -= Capture; }
        host.AssertHealthy();
        AssertThat(samples.Any(s => s.State == 1 && s.Moving)).IsTrue();
        AssertThat(samples.Any(s => s.State == 2 && s.Moving)).IsTrue();
        AssertThat(samples.All(s => s.Uncommitted)).IsTrue();
        AssertThat(main.WorldCash.Cash).IsEqual(cash);
        static SceneDrawCommand Actor(StaticScenePlan plan, int id) => plan.Commands.Single(c =>
            c.Source == SceneDrawSource.Leader && c.ResourceId == id);
        bool sawReturn = false;
        int previousX = 224;
        foreach (var (_, moving, _, plan) in samples)
        {
            if (moving && plan.CameraX > previousX && plan.CameraX < 224) sawReturn = true;
            previousX = plan.CameraX;
            int dx = 224 - plan.CameraX, dy = 144 - plan.CameraY;
            AssertThat((Actor(plan, 2).Left, Actor(plan, 3).Left, Actor(plan, 20).Left)).IsEqual((168 + dx, 184, 200));
            AssertThat((Actor(plan, 2).Top, Actor(plan, 20).Top)).IsEqual((84 + dy, 68 + 2 * dy));
        }
        AssertThat(sawReturn).IsTrue();
        var returned = samples[^1];
        AssertThat((returned.Moving, returned.Plan.CameraX, returned.Plan.CameraY, Actor(returned.Plan, 3).Top))
            .IsEqual((false, 224, 144, 76));

        uint frame = world.FrameNumber;
        host.Tap(Key.Left);
        await host.WaitFor(() => world.FrameNumber >= frame + 3, "second tap settled on the open tile");
        host.AssertHealthy();
        AssertThat((world.Leader.X, world.Leader.Y, world.Leader.StepPhase)).IsEqual(((short)368, (short)248, 1));
        AssertThat((main.WorldRenderPlan!.CameraX, main.WorldRenderPlan.CameraY)).IsEqual((208, 136));
        AssertThat(world.PartyTrail[0]).IsEqual(new PartyTrailSlot(384, 256, 1));
        AssertThat(world.PartyTrail.Skip(1).SequenceEqual(trail!.Take(4))).IsTrue();
        AssertThat(main.WorldCash.Cash).IsEqual(cash + 1);
    }

    [TestCase("partyWalkTo", 122, 144, Timeout = 20000)]
    [TestCase("rideEventObject", 68, 176, Timeout = 20000)]
    public async Task Auto_movement_owns_each_script_step_and_the_display_frames_between_them(
        string command, int opcode, int finalObjectX)
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, AutoEntry = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 1 })
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setPartyPos","x":6,"y":8,"h":0,"next":"L0002","source":{"index":1,"opcode":70,"operands":[6,8,0]}},
                  {"label":"L0002","op":"{{{command}}}","x":7,"y":9,"h":0,"next":"L0003","source":{"index":2,"opcode":{{{opcode}}},"operands":[7,9,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = new WorldBoundaryHost(GameSceneConfiguration.Create(fixture.RootUri,
            titleMenu: false, movementMode: ExplorationMovementMode.Smooth));
        var session = host.Main.Dynamic!;
        var world = session.World;
        var samples = new List<(uint Frame, int Auto, int Cycles, int ObjectX, int X, int Y, int CameraX, int CameraY, bool Stepping)>();
        bool sentLeft = false, sentUp = false;
        void Capture()
        {
            var plan = host.Main.WorldRenderPlan!;
            samples.Add((world.FrameNumber, world.Objects[0].AutoEntry, world.ChaseSpeedChangeCycles, world.Objects[0].X,
                world.Leader.X, world.Leader.Y, plan.CameraX, plan.CameraY, session.IsStepping));
            if (!sentLeft && world.FrameNumber == 1 && world.Objects[0].AutoEntry == 2
                && !session.BlocksSceneUpdates && !host.Main.IsSceneTransitionFadeActive && !world.ActiveRules!.IsBlocked(176, 120))
            {
                sentLeft = true;
                host.Tap(Key.Left);
            }
            if (!sentUp && world.FrameNumber == 2 && world.Objects[0].AutoEntry == 2
                && world.Leader is { X: 200, Y: 132 } && !world.ActiveRules!.IsBlocked(216, 124))
            {
                sentUp = true;
                host.Tap(Key.Up);
            }
        }
        host.Main.UpdateCompleted += Capture;
        try { await host.WaitFor(() => world.FrameNumber >= 6, "script completed and control restored"); }
        finally { host.Main.UpdateCompleted -= Capture; }
        AssertThat(sentLeft && sentUp).IsTrue();
        AssertThat(samples.Any(s => s.Frame == 1 && s.Stepping && s.X == 192 && s.Y == 128)).IsTrue();
        var first = samples.First(s => s.Frame == 2);
        AssertThat((first.X, first.Y, first.Stepping)).IsEqual((200, 132, false));
        foreach (var sample in samples.Where(s => s.Frame >= 2))
        {
            AssertThat(sample.Stepping).IsFalse();
            AssertThat((sample.CameraX, sample.CameraY)).IsEqual((sample.X - 160, sample.Y - 112));
        }
        var last = samples.First(s => s.Frame == 5);
        AssertThat((last.X, last.Y, last.Cycles, last.Auto, last.ObjectX)).IsEqual((224, 144, 65531, 3, finalObjectX));
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)224, (short)144));
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task Teleport_story_discards_the_second_tap_and_load_restores_the_destination_camera()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithScenes(s => s[0] = s[0] with { WScriptOnTeleport = 4 })
            .WithAdditionalScene(new(2, 2, WEventObjectIndex: 2, NextEventObjectIndex: 3, SpriteIds: [10, 11]))
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, AutoEntry = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 1 },
                new PalGlobalEventObject { OwnerId = 3, X = 256, Y = 160, State = 1 })
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"end","mode":"advance","next":"L0002","source":{"index":1,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0002","op":"teleportParty","to":"L0003","next":"L0003","source":{"index":2,"opcode":56,"operands":[3,0,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0004","op":"waitForAnyKey","next":"L0005","source":{"index":4,"opcode":77,"operands":[0,0,0]}},
                  {"label":"L0005","op":"setPartyPos","x":7,"y":9,"h":0,"next":"L0006","source":{"index":5,"opcode":70,"operands":[7,9,0]}},
                  {"label":"L0006","op":"changeScene","sceneId":2,"next":"L0007","source":{"index":6,"opcode":89,"operands":[2,0,0]}},
                  {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        string saves = $"user://smooth-{fixture.Guid}";
        GameSceneConfiguration Config(bool title) => GameSceneConfiguration.Create(fixture.RootUri,
            titleMenu: title, language: "en", saveDirectory: saves, movementMode: ExplorationMovementMode.Smooth);
        try
        {
            using (var host = new WorldBoundaryHost(Config(false)))
            {
                var main = host.Main;
                var session = main.Dynamic!;
                var world = session.World;
                bool queued = false;
                void TapAgain()
                {
                    if (queued || !session.IsStepping) return;
                    queued = true;
                    host.Tap(Key.Right);
                }
                main.UpdateCompleted += TapAgain;
                try
                {
                    host.Tap(Key.Right);
                    await host.WaitFor(() => session.Trigger?.PendingTransition?.Kind == "waitForAnyKey", "teleport story");
                }
                finally { main.UpdateCompleted -= TapAgain; }
                AssertThat(queued).IsTrue();
                AssertThat((world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[0].AutoEntry)).IsEqual((1u, 65535, 3));
                AssertThat((session.IsStepping, session.BlocksSceneUpdates)).IsEqual((false, true));
                AssertThat((main.WorldRenderPlan!.CameraX, main.WorldRenderPlan.CameraY)).IsEqual((0, 0));
                host.Tap(Key.Space);
                await host.WaitFor(() => world.SceneId == 2, "teleport commit");
                AssertThat((main.WorldRenderPlan!.CameraX, main.WorldRenderPlan.CameraY)).IsEqual((64, 32));
                await host.WaitFor(() => world.FrameNumber >= 3, "free exploration after teleport");
                AssertThat((session.IsStepping, session.BlocksSceneUpdates)).IsEqual((false, false));
                AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)224, (short)144));
                var save = await WorldScriptWordSaveTests.Save(host, fixture);
                AssertThat((save.FormatVersion, save.World.SceneId)).IsEqual((2, 2));
            }
            using var cold = new WorldBoundaryHost(Config(true));
            await WorldScriptWordSaveTests.LoadFromTitle(cold);
            var restored = cold.Main.Dynamic!;
            AssertThat(restored.MovementMode).IsEqual(ExplorationMovementMode.Smooth);
            AssertThat((restored.World.Leader.X, restored.World.Leader.Y)).IsEqual(((short)224, (short)144));
            AssertThat((cold.Main.WorldRenderPlan!.CameraX, cold.Main.WorldRenderPlan.CameraY)).IsEqual((64, 32));
            AssertThat(restored.IsStepping).IsFalse();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Battle_on_the_landing_tick_freezes_the_committed_scene_not_the_last_sample()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, AutoEntry = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 1 })
            .WithEnemyTeams(teams => teams[0].Enemies = [301])
            .WithObjects(objects => objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, 0, 0, 0, 0, 0] }))
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"end","mode":"advance","next":"L0002","source":{"index":1,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0002","op":"call","to":"L0004","eventObjectId":0,"next":"L0003","source":{"index":2,"opcode":4,"operands":[4,0,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0004","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0005","source":{"index":4,"opcode":7,"operands":[1,0,0]}},
                  {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = new WorldBoundaryHost(GameSceneConfiguration.Create(fixture.RootUri,
            titleMenu: false, battleSeed: 1, movementMode: ExplorationMovementMode.Smooth));
        var main = host.Main;
        var session = main.Dynamic!;
        var world = session.World;
        (uint Frame, int Cycles, int Auto, bool Stepping)? first = null;
        void Capture() => first ??= (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[0].AutoEntry, session.IsStepping);
        main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.Right);
            await host.WaitFor(() => main.WorldBattleActive, "automatic encounter");
        }
        finally { main.UpdateCompleted -= Capture; }
        AssertThat(first!.Value).IsEqual((1u, 65535, 2, true));
        AssertThat(session.Trigger!.Phase).IsEqual(TriggerScriptPhase.WaitingForBattle);
        AssertThat(session.IsStepping).IsFalse();
        AssertThat((world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[0].AutoEntry)).IsEqual((1u, 65535, 3));
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)160, (short)112));
        var plan = main.WorldRenderPlan!;
        AssertThat((plan.CameraX, plan.CameraY, plan.LeaderFrameIndex)).IsEqual((0, 0, 9));
        host.AssertHealthy();
    }
}
