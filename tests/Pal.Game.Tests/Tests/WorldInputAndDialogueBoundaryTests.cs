using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Input;
using Pal.Game.Resources;
using Pal.Game.Tests.E2E;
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

        AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);
        AssertThat(host.Main.Exploration!.IsWalking).IsTrue();

        var world = host.Main.Dynamic!.World;
        host.Release(Key.D);
        var leaderAtRelease = host.Main.Exploration!.Leader;
        uint frameAtRelease = world.FrameNumber;
        // The second and fourth completions can fall on either side of the first exploration tick.
        var samples = new List<(uint Frame, short X, short Y, LogicalDirection? Direction, bool Walking)>();
        void Capture()
        {
            var state = host.Main.Exploration!;
            samples.Add((world.FrameNumber, state.Leader.X, state.Leader.Y,
                host.Main.LogicalInput.CurrentDirection, state.IsWalking));
        }
        host.Main.UpdateCompleted += Capture;
        try
        {
            await host.WaitFor(() => samples.Count >= 4 && samples[^1].Frame > frameAtRelease,
                "updates 2 and 4 and the first exploration tick after releasing D");
        }
        finally { host.Main.UpdateCompleted -= Capture; }
        AssertThat(samples[3].X).IsEqual(samples[1].X);
        AssertThat(samples.Any(s => s.X != leaderAtRelease.X || s.Y != leaderAtRelease.Y)).IsFalse();
        var stopped = samples.First(s => s.Frame > frameAtRelease);
        AssertThat(stopped.Frame).IsEqual(frameAtRelease + 1);
        AssertThat(stopped.Direction).IsNull();
        AssertThat((stopped.X, stopped.Y)).IsEqual((leaderAtRelease.X, leaderAtRelease.Y));
        AssertThat(stopped.Walking).IsFalse();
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
    public async Task First_dialogue_display_binds_the_requested_portrait_or_reports_its_id(string box, int portrait) =>
        await AssertFirstPortrait(box, portrait, mountAliases: false);

    [TestCase(Timeout = 20000)]
    public async Task MountedPortraitAliasesCannotSupplyOrReplaceCanonicalImages()
    {
        await AssertFirstPortrait("upper", 6, mountAliases: true);
        await AssertFirstPortrait("upper", 5, mountAliases: true);
        await AssertFirstPortrait("lower", 1005, mountAliases: true);
    }

    [TestCase(Timeout = 20000)]
    public async Task MountedInvalidPortraitFailsOnlyAtFirstUse()
    {
        try { await AssertFirstPortrait("upper", 999, mountAliases: false); }
        catch (System.InvalidOperationException error) when (error.Message.Contains("Startup failed (mode=campaign")
            && error.Message.Contains("Portrait-999.res:") && error.Message.Contains("RSCC"))
        {
            AssertThat(error.Message.Contains("Portrait-999.res:")).OverrideFailureMessage("Startup preloaded RSRC portrait 999").IsFalse();
            throw;
        }
    }

    private static async Task AssertFirstPortrait(string box, int portrait, bool mountAliases)
    {
        int opcode = box == "upper" ? 0x003C : 0x003D;
        using var fixture = SyntheticCampaignFixture.Create().WithPortraits(5, 1005).WithEventObject1Trigger(1)
            .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setDialog","box":"{{{box}}}","portraitId":{{{portrait}}},"color":0,"rngWord":0,"next":"L0002","source":{"index":1,"opcode":{{{opcode}}},"operands":[{{{portrait}}},0,0]}},
              {"label":"L0002","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0003","source":{"index":2,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        if (portrait == 999)
        {
            string dir = fixture.DialogueDirectoryUri;
            string uri = dir + "/Portrait-999.res";
            var image = ResourceLoader.Load<PalDialogueIndexedImage>(dir + "/Portrait-005.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            AssertThat(ResourceSaver.Save(image, uri)).IsEqual(Error.Ok);
            string path = System.IO.Path.Combine(fixture.DiskRoot, "invalid-portrait.pck");
            var pack = new PckPacker();
            AssertThat(pack.PckStart(path)).IsEqual(Error.Ok);
            AssertThat(pack.AddFile(uri, ProjectSettings.GlobalizePath(uri))).IsEqual(Error.Ok);
            AssertThat(pack.Flush()).IsEqual(Error.Ok);
            AssertThat(ProjectSettings.LoadResourcePack(path)).IsTrue();
            AssertThat(ResourceLoader.ListDirectory(dir).Contains("Portrait-999.res")).IsTrue();
        }
        if (mountAliases)
        {
            string dir = fixture.DialogueDirectoryUri;
            System.IO.File.Delete(ProjectSettings.GlobalizePath(dir + "/Portrait-1005.res"));
            string path = System.IO.Path.Combine(fixture.DiskRoot, "aliases.pck");
            var pack = new PckPacker();
            AssertThat(pack.PckStart(path)).IsEqual(Error.Ok);
            // Aliases are 16x16, canonical portraits are 48x48. The alias-only ID always fails
            // on the old loader, even if a canonical entry happens to enumerate last for ID 5.
            foreach (string name in new[] { "6", "0006", "5", "0005" })
                AssertThat(pack.AddFile($"{dir}/Portrait-{name}.res", ProjectSettings.GlobalizePath(dir + "/Prompt-00.res"))).IsEqual(Error.Ok);
            AssertThat(pack.AddFile(dir + "/Portrait-005.res", ProjectSettings.GlobalizePath(dir + "/Portrait-005.res"))).IsEqual(Error.Ok);
            string remap = $"[remap]\n\npath=\"{dir}/Portrait-005.res\"\n";
            AssertThat(pack.AddFileFromBuffer(dir + "/Portrait-1005.res.remap", System.Text.Encoding.UTF8.GetBytes(remap))).IsEqual(Error.Ok);
            AssertThat(pack.Flush()).IsEqual(Error.Ok);
            AssertThat(ProjectSettings.LoadResourcePack(path)).IsTrue();
            var names = ResourceLoader.ListDirectory(dir);
            foreach (string id in new[] { "6", "0006", "5", "0005", "005" })
                AssertThat(names.Contains($"Portrait-{id}.res")).IsTrue();
        }
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://portrait-{fixture.Guid}"));
        await host.AwaitUpdates(1);
        host.AssertHealthy();
        var main = host.Main;
        host.Tap(Key.Enter);
        const string boundary = "first bound dialogue or missing portrait diagnostic";
        try
        {
            await host.WaitFor(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance,
                boundary, expectFailure: portrait is 6 or 999);
        }
        catch (System.InvalidOperationException ex) when (mountAliases && portrait == 6 && ex.Message == "Expected Main.Failure before: " + boundary)
        {
            AssertThat(main.Failure is not null).OverrideFailureMessage("Alias supplied portrait 6").IsTrue();
            throw;
        }
        if (portrait == 999)
        {
            AssertThat(main.Failure!).Contains(fixture.DialogueDirectoryUri + "/Portrait-999.res:");
            AssertThat(main.Failure!).Contains("RSCC");
            AssertThat(main.Failure!.Split("make assets-pack").Length).IsEqual(2);
            return;
        }
        if (portrait == 6)
        {
            AssertThat(main.Failure!).Contains("missing bound dialogue portrait 6.");
            AssertThat(main.Failure!).Contains(fixture.DialogueDirectoryUri + "/Portrait-006.res");
            AssertThat(main.Failure!.Split("make assets-pack").Length).IsEqual(2);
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

    [TestCase(false, false, false, Timeout = 20000)]
    [TestCase(false, true, false, Timeout = 20000)]
    [TestCase(false, false, true, Timeout = 20000)]
    [TestCase(true, false, false, Timeout = 20000)]
    public async Task Walk_to_stops_on_the_requested_tile_before_returning_or_searching(bool classic, bool turn, bool search)
    {
        var action = new PlaytestAction
        {
            Kind = "walk_to", TargetX = turn || search ? 192 : 176, TargetY = turn || search ? 112 : 120,
            InteractOnArrival = search, Condition = search ? "party.cash == 1" : turn
                ? "leader.x == 192 && leader.y == 112" : "leader.x == 176 && leader.y == 120"
        };
        await AssertWalkToAsync(classic ? ExplorationMovementMode.Classic : ExplorationMovementMode.Smooth, turn, action,
            new PalGlobalEventObject { OwnerId = 1, X = 192, Y = 112, State = search ? 2 : 0, TriggerMode = 1, TriggerEntry = 1 });
    }

    [TestCase(177, 120, false, Timeout = 20000)]
    [TestCase(192, 113, true, Timeout = 20000)]
    public async Task Smooth_walk_to_searches_passable_off_grid_object_once_on_its_tile(int x, int y, bool turn)
    {
        var action = new PlaytestAction
        {
            Kind = "walk_to", TargetX = x, TargetY = y, ObjectId = 1,
            InteractOnArrival = true, Condition = "party.cash == 1"
        };
        await AssertWalkToAsync(ExplorationMovementMode.Smooth, turn, action,
            new PalGlobalEventObject { OwnerId = 1, X = x, Y = y, State = 1, TriggerMode = 1, TriggerEntry = 1 });
    }

    private static async Task AssertWalkToAsync(ExplorationMovementMode mode, bool turn, PlaytestAction action, PalGlobalEventObject target)
    {
        bool search = action.InteractOnArrival;
        using var fixture = SyntheticCampaignFixture.Create().WithEventObjects(target,
            new PalGlobalEventObject { OwnerId = 2, X = 336, Y = 160, State = 1 })
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"changeCash","amount":1,"to":"L0000","next":"L0002","source":{"index":1,"opcode":30,"operands":[1,0,0]}},
                  {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = new WorldBoundaryHost(fixture, mode);
        var session = host.Main.Dynamic!;
        var world = session.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !host.Main.IsSceneTransitionFadeActive, "free exploration");
        (int X, int Y)[] expectedRoute = turn ? [(160, 112), (176, 120), (192, 112)] : [(160, 112), (176, 120)];
        var landing = expectedRoute[^1];
        if (action.ObjectId is int id)
        {
            AssertThat((world.Leader.X, world.Leader.Y, world.Leader.Direction)).IsEqual(((short)160, (short)112, 0));
            var probe = ProbeSnapshot.Capture(host.Main, host.UpdateCount, 0).WorldObjects![id];
            AssertThat((probe.X, probe.Y, probe.State)).IsEqual((action.TargetX, action.TargetY, 1));
            foreach (var point in expectedRoute)
                AssertThat(world.ActiveRules!.IsBlocked(point.X, point.Y)).IsFalse();
            AssertThat(host.Main.WorldCash!.Cash).IsEqual(0u);
        }
        var route = new List<(int X, int Y)> { (160, 112) };
        var requests = new HashSet<DynamicEventTriggerRequest>();
        var searches = new List<(int X, int Y, bool Stepping, SceneSearchMatch? Match)>();
        bool steppedAfterLanding = false;
        var samples = new List<string>();
        bool reportedDeviation = false;
        var input = host.Main.LogicalInput;
        char Held(LogicalKey key, char label) => input.IsHeld(LogicalInputSlot.KeyboardPrimary, key) ? label : '-';
        void Observe(string marker)
        {
            if (samples.Count >= 512) return;
            var leader = world.Leader;
            samples.Add($"{marker} u{host.UpdateCount}/f{world.FrameNumber} {leader.X},{leader.Y} d{leader.Direction} " +
                $"step={session.IsStepping} {input.CurrentDirection}:{Held(LogicalKey.Right, 'R')}{Held(LogicalKey.Up, 'U')}" +
                $"{Held(LogicalKey.Left, 'L')}{Held(LogicalKey.Down, 'D')}{Held(LogicalKey.Confirm, 'E')} " +
                $"{session.Phase} pending={session.PendingTrigger?.Caller} trigger={session.Trigger is not null} cash={host.Main.WorldCash!.Cash}");
        }
        void Record()
        {
            var position = (world.Leader.X, world.Leader.Y);
            if (position != route[^1]) route.Add(position);
            if (position == landing && session.IsStepping) steppedAfterLanding = true;
            if (session.PendingTrigger is { } request) requests.Add(request);
            Observe("update");
        }
        void Send(Key key, bool down)
        {
            if (down && key == Key.Enter && action.ObjectId.HasValue)
                searches.Add((world.Leader.X, world.Leader.Y, session.IsStepping, world.ActiveRules!.FindSearchTarget(world.Leader)));
            if (down) host.Press(key); else host.Release(key);
            Observe($"{key}{(down ? '+' : '-')}");
        }
        var budget = new PlaytestRunBudget(Time.GetTicksMsec(), 15000, 0);
        void Healthy()
        {
            host.AssertHealthy();
            budget.Check(Time.GetTicksMsec());
        }
        async Task NextUpdate()
        {
            Healthy();
            Observe("await");
            await YamlE2ERunner.AwaitWorldFrameAsync(host.Main, async () => await host.AwaitUpdates(1));
            Observe("resume");
            Healthy();
            // A release in the driver's finally may wait again. Keep the original failure.
            if (action.ObjectId.HasValue && !reportedDeviation && !route.SequenceEqual(expectedRoute.Take(route.Count)))
            {
                reportedDeviation = true;
                AssertThat(route.ToArray()).IsEqual(expectedRoute);
            }
            if ((turn || search) && !reportedDeviation)
            {
                reportedDeviation = route.Contains((192, 128));
                AssertThat(reportedDeviation).IsFalse();
            }
        }
        async Task Tap(Key key)
        {
            Send(key, true);
            try { await NextUpdate(); }
            finally { Send(key, false); }
            await NextUpdate();
        }
        var driver = new GameplayDriver(host.Main, host.Runner, () => host.UpdateCount, () => 0, host.AssertHealthy,
            NextUpdate, Tap, Send,
            fixture.DiskRoot, fixture.DiskRoot, false, "synthetic", budget);
        var policy = new ReplayTracePolicy(new ReplayTraceDocument { Entries = [new() { Action = action }] });
        host.Main.UpdateCompleted += Record;
        try
        {
            await driver.RunPolicyAsync(policy, "walk", "synthetic", "land", budget.WallclockDeadline, maxSteps: 2);
            Observe("return");
            bool inFlight = session.IsStepping;
            uint frame = world.FrameNumber;
            await host.WaitFor(() => world.FrameNumber >= frame + 2, "two further world updates after walk_to");
            AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(turn ? ((short)192, (short)112) : ((short)176, (short)120));
            AssertThat(inFlight || session.IsStepping).IsFalse();
            AssertThat(route.ToArray()).IsEqual(expectedRoute);
            AssertThat(host.Main.WorldCash!.Cash).IsEqual(search ? 1u : 0u);
            if (action.ObjectId.HasValue)
            {
                AssertThat(steppedAfterLanding).IsFalse();
                AssertThat(searches.Count).IsEqual(1);
                AssertThat(searches[0]).IsEqual((landing.X, landing.Y, false, new SceneSearchMatch(1, 0)));
                AssertThat(requests.Count).IsEqual(1);
                AssertThat(requests.Single().Caller).IsEqual(1);
            }
            host.AssertHealthy();
        }
        finally
        {
            host.Main.UpdateCompleted -= Record;
            foreach (var batch in samples.Chunk(8))
                GD.Print($"WalkTo {session.MovementMode} turn={turn} search={search}: " + string.Join("; ", batch));
        }
    }
}
