using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Microsoft.Extensions.Logging;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M15-2 (#455): Formal World + SyntheticCampaignFixture coverage for Godot input
/// priority/alias/echo/focus boundaries, walk-frame toggle, collision facing without slide,
/// and bilingual dialogue load/switch + held-key handoff (migrated from legacy Exploration/Npc slices).</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldInputAndDialogueBoundaryTests
{
    private readonly record struct TapSample(int Update, ulong TimeMs, int Direction, int Phase, bool Stepping,
        bool Walking, int Frame, (int X, int Y) Position, (int X, int Y) Camera, (int Left, int Top) Anchor);

    private static TapSample CaptureTap(WorldBoundaryHost host)
    {
        var session = host.Main.Dynamic!;
        var world = session.World;
        var plan = host.Main.WorldRenderPlan!;
        var leader = plan.Commands.First(c => c.Source == SceneDrawSource.Leader);
        return new(host.UpdateCount, Time.GetTicksMsec(), world.Leader.Direction, world.Leader.StepPhase,
            session.IsStepping, world.IsPartyWalking, plan.LeaderFrameIndex, (world.Leader.X, world.Leader.Y),
            (plan.CameraX, plan.CameraY), (leader.Left, leader.Top));
    }

    [TestCase(Timeout = 20000)]
    public async Task Smooth_tap_between_updates_starts_on_the_next_frame_and_scrolls_once_under_the_leader()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        var initial = main.WorldRenderPlan!.Commands.First(c => c.Source == SceneDrawSource.Leader);
        uint startFrame = world.FrameNumber;
        int beforeTap = host.UpdateCount;
        var samples = new List<TapSample>();
        void Record() => samples.Add(CaptureTap(host));
        main.UpdateCompleted += Record;
        try
        {
            host.Tap(Key.Right);
            await host.WaitFor(() => world.FrameNumber - startFrame >= 3, "released tap has landed and stopped");
        }
        finally { main.UpdateCompleted -= Record; }
        host.AssertHealthy();
        GD.Print($"Right tap after update {beforeTap}: " + string.Join("; ", samples.Take(48).Select(s =>
            $"{s.Update}@{s.TimeMs} phase={s.Phase} frame={s.Frame} pos={s.Position} camera={s.Camera}")));
        AssertThat(samples.Count).IsGreater(0);
        AssertThat(samples[0].Update).IsEqual(beforeTap + 1);
        AssertThat(samples[0].Frame).IsEqual(10); // East, first walking pose
        AssertThat(samples[0].Position).IsEqual((160, 112));
        bool sawIntermediateCamera = false;
        bool landed = false;
        foreach (var sample in samples)
        {
            AssertThat(sample.Anchor).IsEqual((initial.Left, initial.Top));
            if (sample.Camera.X is > 0 and < 16 && sample.Camera.Y is > 0 and < 8)
            {
                sawIntermediateCamera = true;
                AssertThat(sample.Position).IsEqual((160, 112));
            }
            if (sample.Stepping)
            {
                AssertThat(landed).IsFalse();
                AssertThat(sample.Position).IsEqual((160, 112));
                continue;
            }
            landed = true;
            AssertThat(sample.Position).IsEqual((176, 120));
            AssertThat(sample.Camera).IsEqual((16, 8));
            AssertThat(sample.Frame).IsEqual(9);
        }
        AssertThat(sawIntermediateCamera).IsTrue();
        AssertThat(landed).IsTrue();
    }

    [TestCase(Timeout = 20000)]
    public async Task Smooth_second_tap_during_the_first_step_turns_at_landing_then_stops() =>
        await AssertSmoothTurn(held: false, camera: (32, 0),
            (160, 112, 3, true), (176, 120, 2, true), (192, 112, 2, false));

    [TestCase(Timeout = 20000)]
    public async Task Smooth_held_turn_uses_release_fallback_without_an_extra_step_from_echo() =>
        await AssertSmoothTurn(held: true, camera: (48, 8),
            (160, 112, 3, true), (176, 120, 2, true), (192, 112, 3, true), (208, 120, 3, false));

    private static async Task AssertSmoothTurn(bool held, (int X, int Y) camera,
        params (int X, int Y, int Direction, bool Stepping)[] expected)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        uint startFrame = world.FrameNumber;
        uint? released = null;
        var states = new List<(int X, int Y, int Direction, bool Stepping)>();
        (int, int, int, bool) afterTurnInput = default;
        (int, int, int, bool) Pose() => (world.Leader.X, world.Leader.Y, world.Leader.Direction, main.Dynamic.IsStepping);

        // A single runner poll can span a whole step. Send the next input at the production boundary.
        void Observe()
        {
            var pose = Pose();
            if (states.Count > 0 && states[^1] == pose) return;
            states.Add(pose);
            if (states.Count == 1)
            {
                if (held) host.Press(Key.Up);
                else host.Tap(Key.Up);
                host.SendRaw(Key.Right, pressed: true, echo: true);
                afterTurnInput = Pose();
            }
            else if (held && states.Count == 2) host.Release(Key.Up);
            else if (held && states.Count == 3)
            {
                host.SendRaw(Key.Right, pressed: true, echo: true);
                host.Release(Key.Right);
                released = world.FrameNumber;
            }
        }

        main.UpdateCompleted += Observe;
        try
        {
            if (held) host.Press(Key.Right);
            else host.Tap(Key.Right);
            await host.WaitFor(() => released is uint frame ? world.FrameNumber - frame >= 3 : world.FrameNumber - startFrame >= 4,
                "turn and movement settled");
        }
        finally { main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
        AssertThat(afterTurnInput).IsEqual((160, 112, 3, true));
        AssertThat(states.ToArray()).ContainsExactly(expected);
        AssertThat((main.WorldRenderPlan!.CameraX, main.WorldRenderPlan.CameraY)).IsEqual(camera);
        AssertThat(main.Dynamic.IsStepping).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task Direction_groups_use_latest_press_priority_and_release_fallback()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        // Start at (160, 112). Hold Right (East: +16, +8) -> then also press Up (North: +16, -8).
        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "initial east movement");
        short xBeforeNorth = host.Main.Exploration!.Leader.X;
        short yBeforeNorth = host.Main.Exploration!.Leader.Y;

        host.Press(Key.Up);
        await host.WaitFor(() => host.Main.Exploration!.Leader.Y < yBeforeNorth, "latest-press north priority");
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(2); // North

        // Release Up while Right is still held -> must fall back to East (+16, +8)
        short xAfterNorth = host.Main.Exploration!.Leader.X;
        short yAfterNorth = host.Main.Exploration!.Leader.Y;
        host.Release(Key.Up);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > xAfterNorth && host.Main.Exploration!.Leader.Y > yAfterNorth,
            "release fallback to east");
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(3); // East
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Arrow_and_WASD_aliases_keep_independent_held_keys()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        host.Press(Key.Right);
        host.Press(Key.D);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "alias east start");

        // Release Arrow Right while D is still held -> must continue walking East
        host.Release(Key.Right);
        short xMid = host.Main.Exploration!.Leader.X;
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > xMid, "D still drives east after Right release");

        // Release D -> must stop moving
        host.Release(Key.D);
        await host.AwaitUpdates(2);
        short xStopped = host.Main.Exploration!.Leader.X;
        await host.AwaitUpdates(2);
        AssertThat(host.Main.Exploration!.Leader.X).IsEqual(xStopped);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Key_echo_storm_does_not_reorder_or_corrupt_movement()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "initial east before echo storm");
        short yBefore = host.Main.Exploration!.Leader.Y;
        host.Press(Key.Up);
        // Send repeated echo events for Right while Up is active (must NOT steal priority from Up)
        for (int i = 0; i < 6; i++)
            host.SendRaw(Key.Right, pressed: true, echo: true);

        await host.WaitFor(() => host.Main.Exploration!.Leader.Y < yBefore, "north stays active during Right echo storm");
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(2);
        host.Release(Key.Up);
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Window_focus_signals_do_not_freeze_exploration_or_clear_held_input()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "move before focus out");
        short xBeforeFocusOut = host.Main.Exploration!.Leader.X;

        host.Main.Notification((int)Node.NotificationWMWindowFocusOut);
        host.Main.Notification((int)Node.NotificationApplicationFocusOut);

        await host.WaitFor(() => host.Main.Exploration!.Leader.X > xBeforeFocusOut, "movement continues after focus out");
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    internal static SceneDrawCommand Actor(StaticScenePlan plan, int id) => plan.Commands.Single(c =>
        c.Source == SceneDrawSource.Leader && c.ResourceId == id);

    internal static SyntheticCampaignBuilder WalkingParty(string fromEntry4) =>
        SyntheticCampaignFixture.Create().WithFollowerSprites(20)
            .WithScenes(scenes => scenes[0] = scenes[0] with { WScriptOnEnter = 1 })
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":3,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,3]}},
                  {"label":"L0002","op":"setFollower","spriteNum0":20,"spriteNum1":0,"next":"L0003","source":{"index":2,"opcode":152,"operands":[20,0,0]}},
                  {"label":"L0003","op":"setPartyPos","x":12,"y":16,"h":0,"next":"L0004","source":{"index":3,"opcode":70,"operands":[12,16,0]}},
                  {{{fromEntry4}}}
                ]
                """);

    [TestCase(Timeout = 20000)]
    public async Task Smooth_party_and_follower_scroll_on_their_own_paths_around_a_narrow_corner()
    {
        using var fixture = WalkingParty("""
            {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            """).WithBlockedCell(1, (16 * 64 + 11) * 2 + 1).Build(); // (368, 264), outside the turn
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "party ready");
        // Synthetic sprites are 16 x 24. Check screen coordinates, including the camera motion.
        var initial = main.WorldRenderPlan!;
        AssertThat((Actor(initial, 2).Left, Actor(initial, 3).Top, Actor(initial, 20).Top)).IsEqual((168, 76, 68));
        foreach (var key in new[] { Key.Left, Key.Down })
        {
            bool west = key == Key.Left;
            int startX = world.Leader.X;
            var trail = world.PartyTrail.ToArray();
            var samples = new List<(StaticScenePlan Plan, PartyTrailSlot[] Trail)>();
            void Record()
            {
                if (world.Leader.X == startX) samples.Add((main.WorldRenderPlan!, world.PartyTrail.ToArray()));
            }
            main.UpdateCompleted += Record;
            try
            {
                host.Tap(key);
                await host.WaitFor(() => world.Leader.X != startX, "party landed after the tap");
            }
            finally { main.UpdateCompleted -= Record; }

            bool sawIntermediate = false;
            foreach (var (plan, recordedTrail) in samples)
            {
                AssertThat(recordedTrail.SequenceEqual(trail)).IsTrue();
                int dx = startX - 160 - plan.CameraX;
                if (dx is <= 0 or >= 16) continue;
                sawIntermediate = true;
                var first = Actor(plan, 2);
                var second = Actor(plan, 3);
                var follower = Actor(plan, 20);
                AssertThat((first.Left, second.Left, follower.Left)).IsEqual(((west ? 168 : 184) + dx, 184, 200));
                // The follower moves south as the camera first moves north, then south with it.
                if (west)
                {
                    int dy = 144 - plan.CameraY;
                    AssertThat((first.Top, follower.Top)).IsEqual((84 + dy, 68 + 2 * dy));
                }
                else AssertThat((second.Top, follower.Top)).IsEqual((108 - 2 * (plan.CameraY - 136), 84));
                AssertThat((second.FrameIndex, follower.FrameIndex)).IsEqual(west ? (1, 2) : (0, 0));
            }
            AssertThat(sawIntermediate).IsTrue();
            var landed = main.WorldRenderPlan!;
            AssertThat((Actor(landed, 2).Left, Actor(landed, 3).Top, Actor(landed, 20).Top))
                .IsEqual(west ? (184, 108, 84) : (200, 92, 84));
            AssertThat((Actor(landed, 3).FrameIndex, Actor(landed, 20).FrameIndex)).IsEqual((0, 0));
            AssertThat(world.PartyTrail[0].X).IsEqual(startX);
            AssertThat(world.PartyTrail.Skip(1).SequenceEqual(trail.Take(4))).IsTrue();
        }
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Smooth_tap_against_a_wall_turns_immediately_without_scrolling_or_walking()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithBlockedCell(mapId: 1, cellIndex: (7 * 64 + 5) * 2 + 1).Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        uint startFrame = world.FrameNumber;
        int beforeTap = host.UpdateCount;
        var anchor = CaptureTap(host).Anchor;
        var samples = new List<TapSample>();
        void Record() => samples.Add(CaptureTap(host));
        main.UpdateCompleted += Record;
        try
        {
            host.Tap(Key.Right);
            await host.AwaitUpdates(1);
            AssertThat(world.Leader.Direction).IsEqual(3);
            await host.WaitFor(() =>
            {
                var plan = main.WorldRenderPlan!;
                AssertThat((plan.CameraX, plan.CameraY, plan.LeaderFrameIndex)).IsEqual((0, 0, 9));
                AssertThat((world.Leader.X, world.Leader.Y, world.Leader.StepPhase)).IsEqual(((short)160, (short)112, 0));
                return world.FrameNumber - startFrame >= 2;
            }, "stationary camera and standing frame at wall");
        }
        finally { main.UpdateCompleted -= Record; }
        host.AssertHealthy();
        AssertThat(samples.Count).IsGreater(0);
        AssertThat(samples[0].Update).IsEqual(beforeTap + 1);
        foreach (var sample in samples)
        {
            AssertThat((sample.Direction, sample.Phase, sample.Frame)).IsEqual((3, 0, 9));
            AssertThat((sample.Stepping, sample.Walking)).IsEqual((false, false));
            AssertThat(sample.Position).IsEqual((160, 112));
            AssertThat(sample.Camera).IsEqual((0, 0));
            AssertThat(sample.Anchor).IsEqual(anchor);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Blocked_neighbor_turns_leader_without_sliding_or_displacement()
    {
        // Leader starts at (160, 112). Event object 1 is at (144, 120) with State=1 (blocking South).
        // Also block East neighbor (176, 120) via map Blocked cell:
        // cell(x, y, h) for (176, 120): x = 176/32 = 5, y = 120/16 = 7, h = 1 (since 176%32=16, 120%16=8) -> index = (7*64 + 5)*2 + 1 = 907.
        using var fixture = SyntheticCampaignFixture.Create()
            .WithBlockedCell(mapId: 1, cellIndex: (7 * 64 + 5) * 2 + 1)
            .Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));

        // Hold Right against blocked map cell -> turns East (3) without displacement
        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.Direction == 3, "turn east against blocked map cell");
        await host.AwaitUpdates(2);
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(3);
        AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));
        host.Release(Key.Right);

        // Hold Down against blocking event object 1 -> turns South (0) without displacement
        host.Press(Key.Down);
        await host.WaitFor(() => host.Main.Exploration!.Leader.Direction == 0, "turn south against blocking event object");
        await host.AwaitUpdates(2);
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(0);
        AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));
        host.Release(Key.Down);
        host.AssertHealthy();
    }

    [TestCase(0, Timeout = 20000)]
    [TestCase(4, Timeout = 20000)]
    public async Task WalkFrames_baseline_selects_three_or_four_frame_stride(int walkFrames)
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithRoles(roles => roles[0].WalkFrames = walkFrames)
            .Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        var observedFrames = new HashSet<int>();
        void Capture()
        {
            if (host.Main.Exploration is { IsWalking: true } && host.Main.WorldRenderPlan is { } plan)
                observedFrames.Add(plan.LeaderFrameIndex);
        }
        host.Main.UpdateCompleted += Capture;
        try
        {
            host.Press(Key.Right);
            await host.WaitFor(() => host.Main.Exploration!.Leader.X >= 224, "walk several steps for frame stride");
            host.Release(Key.Right);
        }
        finally { host.Main.UpdateCompleted -= Capture; }

        int expectedStride = walkFrames == 4 ? 4 : 3;
        // East direction index = 3 -> base frame = 3 * stride
        int expectedBase = 3 * expectedStride;
        AssertThat(observedFrames.All(f => f >= expectedBase && f < expectedBase + expectedStride)).IsTrue();
        AssertThat(observedFrames.Count).IsGreaterEqual(2);
        host.AssertHealthy();
    }

    [TestCase("zh-Hans", "合成双语测试", Timeout = 20000)]
    [TestCase("en", "Synthetic bilingual", Timeout = 20000)]
    public async Task Bilingual_dialogue_loads_selected_language_and_preserves_held_direction_on_return(
        string language, string expectedText)
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObject1Trigger(1)
            .WithDialogueMessages("zh-Hans", list =>
            {
                list.Clear();
                list.Add(new PalDialogueMessageRange
                {
                    StartMessageId = 1,
                    EndMessageId = 1,
                    Entries = [new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "合成双语测试" }],
                });
            })
            .WithDialogueMessages("en", list =>
            {
                list.Clear();
                list.Add(new PalDialogueMessageRange
                {
                    StartMessageId = 1,
                    EndMessageId = 1,
                    Entries = [new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "Synthetic bilingual" }],
                });
            })
            .Build();

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: language));
        AssertThat(host.Main.SelectedLanguage).IsEqual(language);
        await host.AwaitUpdates(1);

        // Trigger event object 1 (facing South at (144,120))
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance,
            "dialogue waiting for advance");
        AssertThat(host.Main.Display!.Current!.VisibleText).IsEqual(expectedText);

        // Hold Right before advancing dialogue -> after dialogue completes, held Right moves leader East
        host.Press(Key.Right);
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Display?.Current?.Phase is null or DialogueDisplayPhase.Completed,
            "dialogue completed");
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160,
            "held Right moves leader after dialogue return");
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    [TestCase("upper", 5, Timeout = 20000)]
    [TestCase("lower", 5, Timeout = 20000)]
    [TestCase("upper", 0, Timeout = 20000)]
    [TestCase("lower", 6, Timeout = 20000)]
    public async Task First_dialogue_display_binds_the_requested_portrait_or_reports_its_id(string box, int portrait)
    {
        int opcode = box == "upper" ? 0x003C : 0x003D;
        using var fixture = SyntheticCampaignFixture.Create().WithPortraits(5).WithEventObject1Trigger(1)
            .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setDialog","box":"{{{box}}}","portraitId":{{{portrait}}},"color":0,"rngWord":0,"next":"L0002","source":{"index":1,"opcode":{{{opcode}}},"operands":[{{{portrait}}},0,0]}},
              {"label":"L0002","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0003","source":{"index":2,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://portrait-{fixture.Guid}"));
        await host.AwaitUpdates(1);
        host.AssertHealthy();
        var main = host.Main;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Failure is not null || main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance,
            "first bound dialogue or missing portrait diagnostic");
        if (portrait == 6)
        {
            AssertThat(main.Failure!).Contains("missing bound dialogue portrait 6.");
            return;
        }
        host.AssertHealthy();
        var display = main.Display!;
        AssertThat(display.Current!.VisibleText).IsEqual("Synthetic dialogue");
        AssertThat(display.LastPortraitPosition).IsEqual(portrait == 0 ? Vector2I.Zero :
            box == "upper" ? new Vector2I(24, 31) : new Vector2I(246, 120));
        AssertThat(display.LastTextOrigin.X).IsEqual(portrait == 0 ? 44 : box == "upper" ? 96 : 20);
        host.Tap(Key.Enter);
        await host.WaitFor(() => display.Current?.Phase is null or DialogueDisplayPhase.Completed, "dialogue returned");
        host.AssertHealthy();
    }

    internal sealed class WorldBoundaryHost : IDisposable
    {
        private readonly ISceneRunner runner;
        private readonly HashSet<Key> held = [];
        public Main Main { get; }
        public int UpdateCount { get; private set; }

        public WorldBoundaryHost(SyntheticCampaignFixture fixture, ExplorationMovementMode mode, ulong? battleSeed = null)
            : this(GameSceneConfiguration.Create(fixture.RootUri, titleMenu: false, settingsPath: fixture.SettingsPath,
                battleSeed: battleSeed, movementMode: mode), expectedMode: mode) { }

        public WorldBoundaryHost(GameSceneConfiguration config, ILoggerFactory? loggerFactory = null,
            ExplorationMovementMode? expectedMode = null)
        {
            Main = new Main();
            Main.Configure(config, loggerFactory);
            Main.UpdateCompleted += OnUpdated;
            try
            {
                runner = ISceneRunner.Load(Main, autoFree: true);
                AssertHealthy();
                if (expectedMode is { } mode && Main.Dynamic?.MovementMode != mode)
                    throw new InvalidOperationException($"Expected movement mode {mode}, got {Main.Dynamic?.MovementMode}.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void OnUpdated() => UpdateCount++;

        public void AssertHealthy() => AssertThat(Main.Failure).IsNull();

        public void Press(Key key)
        {
            held.Add(key);
            SceneRunnerInput.Send(runner, key, pressed: true);
        }

        public void Release(Key key)
        {
            SceneRunnerInput.Send(runner, key, pressed: false);
            held.Remove(key);
        }

        public void Tap(Key key)
        {
            Press(key);
            Release(key);
        }

        // WaitFor may span several updates. Release on the first movement, not on the next poll.
        public async Task<(bool Stepping, int X, int Y)> FirstRightStep(bool tap, Action? onFirst = null)
        {
            var session = Main.Dynamic!;
            var world = session.World;
            var start = (world.Leader.X, world.Leader.Y);
            (bool Stepping, int X, int Y)? first = null;
            void Observe()
            {
                if (first.HasValue || (!tap && !session.IsStepping && (world.Leader.X, world.Leader.Y) == start)) return;
                first = (session.IsStepping, world.Leader.X, world.Leader.Y);
                if (!tap) Release(Key.Right);
                onFirst?.Invoke();
            }
            Main.UpdateCompleted += Observe;
            try
            {
                if (tap) Tap(Key.Right);
                else Press(Key.Right);
                await WaitFor(() => first.HasValue, "first Right input update or movement");
                return first!.Value;
            }
            finally
            {
                Main.UpdateCompleted -= Observe;
                if (held.Contains(Key.Right)) Release(Key.Right);
            }
        }

        public void SendRaw(Key key, bool pressed, bool echo = false) =>
            SceneRunnerInput.Send(runner, key, pressed, echo);

        public async Task WaitFor(Func<bool> predicate, string reason, int timeoutMs = 10000)
        {
            ulong start = Time.GetTicksMsec();
            while (!predicate())
            {
                AssertHealthy();
                if (Time.GetTicksMsec() - start > (ulong)timeoutMs)
                    throw new TimeoutException($"Timed out waiting for: {reason}");
                await runner.SimulateFrames(1, 20);
            }
        }

        public async Task AwaitUpdates(int count, int timeoutMs = 10000)
        {
            int target = UpdateCount + count;
            await WaitFor(() => UpdateCount >= target, $"{count} production updates", timeoutMs);
        }

        public void Dispose()
        {
            foreach (Key key in held.ToArray())
                Release(key);
            Main.UpdateCompleted -= OnUpdated;
            runner?.Dispose(); // Load can throw before the constructor takes ownership.
        }
    }
}
