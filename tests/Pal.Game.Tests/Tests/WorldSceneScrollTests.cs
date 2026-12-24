using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using WorldBoundaryHost = Pal.Game.Tests.WorldInputAndDialogueBoundaryTests.WorldBoundaryHost;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldSceneScrollTests
{
    [TestCase(Timeout = 20000)]
    public async Task Smooth_turn_at_map_edge_scrolls_both_tiles_and_object_and_crosses_cover_in_both_directions()
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObjects(
            new() { OwnerId = 1, X = 144, Y = 120, State = 1, SpriteId = 10, SpriteFrames = 1 },
            new() { OwnerId = 2, X = 336, Y = 160, State = 1, SpriteId = 11, SpriteFrames = 1 }).Build();
        string uri = fixture.RootUri + "/World/Maps/Map-1.tres";
        var map = ResourceLoader.Load<PalMap>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        // Raised roof at (5,7,0): world top-left (144,104), cover baseline 128.
        const int roof = (7 * 64 + 5) * 2;
        map.RawCells[roof] = 0x01020000;
        map.TopFrames[roof] = 1;
        map.TopHeights[roof] = 1;
        AssertThat(ResourceSaver.Save(map, uri)).IsEqual(Error.Ok);

        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        var initial = main.WorldRenderPlan!;
        var samples = new List<(ulong Time, StaticLeader Leader, bool Stepping, StaticScenePlan Plan)>();
        void Record() => samples.Add((Time.GetTicksMsec(), world.Leader, main.Dynamic.IsStepping, main.WorldRenderPlan!));
        int upStart;
        main.UpdateCompleted += Record;
        try
        {
            host.Tap(Key.Right);
            await host.WaitFor(() => world.Leader.X == 176 && world.Leader.Y == 120 && !main.Dynamic.IsStepping,
                "east tap landed at the roof");
            upStart = samples.Count;
            host.Tap(Key.Up);
            await host.WaitFor(() => world.Leader.X == 192 && world.Leader.Y == 112 && !main.Dynamic.IsStepping,
                "north tap landed across the roof");
        }
        finally { main.UpdateCompleted -= Record; }
        host.AssertHealthy();

        // The plans are immutable. Keep layer checks and logging out of both input windows.
        CheckLayers(initial);
        CheckStep(Key.Right, 0, upStart, (160, 112), (176, 120), (16, 8));
        CheckStep(Key.Up, upStart, samples.Count, (176, 120), (192, 112), (32, 0));

        void CheckStep(Key key, int from, int end, (int X, int Y) start, (int X, int Y) target, (int X, int Y) camera)
        {
            var step = samples.GetRange(from, end - from);
            const int sampleLimit = 24;
            var diagnostic = step.Take(sampleLimit).Concat(step.Skip(sampleLimit).TakeLast(sampleLimit));
            GD.Print($"Scroll: {key} count={step.Count} " + string.Join("; ", diagnostic.Select(s =>
                $"{s.Time}:{s.Leader.X},{s.Leader.Y} dir={s.Leader.Direction} camera={s.Plan.CameraX},{s.Plan.CameraY}")));
            bool landed = false, sawIntermediate = false;
            foreach (var (_, leader, stepping, plan) in step)
            {
                CheckLayers(plan);
                if (!landed && (leader.X, leader.Y) == start)
                {
                    if (stepping && plan.CameraY is > 0 and < 8 && plan.CameraX > camera.X - 16 && plan.CameraX < camera.X)
                        sawIntermediate = true;
                    continue;
                }
                landed = true;
                AssertThat(((int)leader.X, (int)leader.Y)).IsEqual(target);
                AssertThat((plan.CameraX, plan.CameraY)).IsEqual(camera);
                AssertThat(stepping).IsFalse();
            }
            AssertThat(landed).IsTrue();
            AssertThat(sawIntermediate).IsTrue();
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Smooth_samples_reuse_the_tile_window_until_a_new_row_is_visible()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        var compositor = main.WorldCompositor!;
        int submissions = compositor.SceneSubmissionCount, builds = compositor.SceneBackgroundBuildCount;
        host.Tap(Key.Right);
        await host.WaitFor(() => world.Leader.X == 176, "land at the new tile row");
        int samples = compositor.SceneSubmissionCount - submissions;
        int rebuilds = compositor.SceneBackgroundBuildCount - builds;
        GD.Print($"Scroll: {samples} scene submissions, {rebuilds} background builds");
        AssertThat(samples).IsGreater(1);
        AssertThat(rebuilds <= 1).IsTrue(); // Only y=8 reaches a new row (200+8=208).
        AssertThat(compositor.BackgroundCommandCount).IsEqual(416);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Smooth_scene_skips_foreground_submission_across_an_auto_script_only_tick()
    {
        using var fixture = SyntheticCampaignFixture.Create().WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"face","direction":0,"frame":0,"next":"L0002","source":{"index":1,"opcode":15,"operands":[0,0,0]}},
              {"label":"L0002","op":"face","direction":0,"frame":0,"next":"L0003","source":{"index":2,"opcode":15,"operands":[0,0,0]}},
              {"label":"L0003","op":"face","direction":0,"frame":1,"next":"L0004","source":{"index":3,"opcode":15,"operands":[0,1,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        var scope = main.ActiveScene!;
        var screen = main.WorldCompositor!;

        // Sample an independent Core session so the host clock need not hit either exact millisecond.
        var active = world.ActiveRules!;
        var rules = active.WithObjects([active.Objects[0] with { AutoEntry = 1 }]);
        var session = new DynamicEventSession(rules, world.Leader, main.WorldManifest!.Events, new("en", []), 1, 0, 0)
            { MovementMode = ExplorationMovementMode.Smooth };
        session.Update(0);
        session.Press(ExplorationKey.EastPrimary);
        session.Update(50);

        StaticScenePlan Sample(uint now, StaticScenePlan? previous)
        {
            session.Update(now);
            AssertThat(session.IsStepping).IsTrue();
            var pose = session.SampleLeader(now);
            AssertThat((pose.X, pose.Y)).IsEqual(((short)168, (short)116));
            return session.World.ActiveRules!.BuildPlan(pose, pose.GestureFrame(3, walking: true), [], previousPlan: previous);
        }

        var first = Sample(97, null);
        AssertThat((session.World.FrameNumber, session.World.Objects[0].AutoEntry)).IsEqual((1u, 2));
        screen.SubmitScenePlan(first, scope.IndexedTextureFor);
        AssertThat(screen.ForegroundCommandCount).IsEqual(2);
        int submissions = screen.SceneSubmissionCount;
        var second = Sample(101, first);
        AssertThat((session.World.FrameNumber, session.World.Objects[0].AutoEntry)).IsEqual((2u, 3));
        AssertThat(ReferenceEquals(first, second)).IsFalse();
        AssertThat(first.Commands.SequenceEqual(second.Commands)).IsTrue();
        screen.SubmitScenePlan(second, scope.IndexedTextureFor);
        AssertThat(screen.SceneSubmissionCount).IsEqual(submissions);

        var current = session.World.ActiveRules!;
        var animated = current.WithObjects([current.Objects[0] with { CurrentFrame = 1 }]);
        var changed = animated.BuildPlan(session.SampleLeader(101), second.LeaderFrameIndex, [], previousPlan: second);
        AssertThat(changed.Commands.Single(c => c.ObjectId == 1).FrameIndex).IsEqual(1);
        screen.SubmitScenePlan(changed, scope.IndexedTextureFor);
        AssertThat(screen.SceneSubmissionCount).IsEqual(submissions + 1);
        host.AssertHealthy();
    }

    [TestCase(6, 5, 4, Timeout = 20000)]
    [TestCase(2, 1, 0, Timeout = 20000)]
    public async Task Smooth_hidden_countdown_submits_only_when_the_object_reappears(int initial, int before, int after)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        var scope = main.ActiveScene!;
        var screen = main.WorldCompositor!;
        var active = world.ActiveRules!;
        var rules = active.WithObjects([active.Objects[0] with { VanishTime = (short)initial }]);
        // Explicit Core time, real host textures and compositor; no display-clock assumptions.
        var session = new DynamicEventSession(rules, world.Leader, main.WorldManifest!.Events, new("en", []), 1, 0, 0)
            { MovementMode = ExplorationMovementMode.Smooth };
        session.Update(0);
        session.Press(ExplorationKey.EastPrimary);
        session.Update(50);

        StaticScenePlan Sample(uint now, StaticScenePlan? previous)
        {
            session.Update(now);
            AssertThat(session.IsStepping).IsTrue();
            var pose = session.SampleLeader(now);
            AssertThat((pose.X, pose.Y)).IsEqual(((short)168, (short)116));
            return session.World.ActiveRules!.BuildPlan(pose, pose.GestureFrame(3, walking: true), [], previousPlan: previous);
        }

        var first = Sample(97, null);
        AssertThat((session.World.FrameNumber, session.World.Objects[0].VanishTime)).IsEqual((1u, before));
        screen.SubmitScenePlan(first, scope.IndexedTextureFor);
        AssertThat(screen.ForegroundCommandCount).IsEqual(1);
        int submissions = screen.SceneSubmissionCount;
        var second = Sample(101, first);
        AssertThat((session.World.FrameNumber, session.World.Objects[0].VanishTime)).IsEqual((2u, after));
        screen.SubmitScenePlan(second, scope.IndexedTextureFor);
        if (after == 0)
        {
            AssertThat(second.Commands.Single(c => c.ObjectId == 1).FrameIndex).IsEqual(0);
            AssertThat(screen.ForegroundCommandCount).IsEqual(2);
            AssertThat(screen.SceneSubmissionCount).IsEqual(submissions + 1);
        }
        else
        {
            AssertThat(first.Commands.SequenceEqual(second.Commands)).IsTrue();
            AssertThat(screen.ForegroundCommandCount).IsEqual(1);
            AssertThat(screen.SceneSubmissionCount).IsEqual(submissions);
        }
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Smooth_scene_keeps_the_current_foreground_but_restores_it_after_battle_clears_it()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        await host.WaitFor(() => main.Dynamic!.World.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        var plan = main.WorldRenderPlan!;
        var scope = main.ActiveScene!;
        var screen = main.WorldCompositor!;
        int submissions = screen.SceneSubmissionCount;
        AssertThat(screen.ForegroundCommandCount).IsEqual(3); // Leader and two visible objects.
        screen.SubmitScenePlan(plan, scope.IndexedTextureFor);
        AssertThat(screen.SceneSubmissionCount).IsEqual(submissions);

        screen.SubmitBattleLayers(scope.IndexedTextureFor(plan.Commands[0]), 4, []);
        AssertThat(screen.ForegroundCommandCount).IsEqual(0);
        screen.SubmitScenePlan(plan, scope.IndexedTextureFor);
        AssertThat(screen.SceneSubmissionCount).IsEqual(submissions + 1);
        AssertThat(screen.ForegroundCommandCount).IsEqual(3);
        AssertThat(screen.BackgroundColorShift).IsEqual(0);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Smooth_scene_refreshes_a_rebound_texture_under_the_same_id_but_keeps_palette_updates_independent()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        await host.WaitFor(() => main.Dynamic!.World.FrameNumber > 0 && !main.IsSceneTransitionFadeActive, "free exploration");
        var plan = main.WorldRenderPlan!;
        var scope = main.ActiveScene!;
        var screen = main.WorldCompositor!;
        var binding = scope.IndexedTextureFor(plan.Commands.Single(c => c.ObjectId == 2));
        Texture2D Resolve(SceneDrawCommand command) => command.ObjectId == 2 ? binding : scope.IndexedTextureFor(command);
        screen.SubmitScenePlan(plan, Resolve);
        int submissions = screen.SceneSubmissionCount;
        int updates = screen.Palette.LutUpdateCount;
        var palette = screen.Palette.CopyActivePalette();
        palette[42] = new(17, 23, 42);
        screen.Palette.SetPalette(palette);
        screen.SubmitScenePlan(plan, Resolve);
        AssertThat(screen.Palette.LutUpdateCount).IsEqual(updates + 1);
        AssertThat(screen.Palette.ActivePalette[42]).IsEqual(palette[42]);
        AssertThat(screen.SceneSubmissionCount).IsEqual(submissions);

        binding = scope.IndexedTextureFor(plan.Commands.Single(c => c.ObjectId == 1));
        screen.SubmitScenePlan(plan, Resolve);
        AssertThat(screen.SceneSubmissionCount).IsEqual(submissions + 1);
        AssertThat(screen.ForegroundCommandCount).IsEqual(3);
        screen.SubmitScenePlan(plan, Resolve);
        AssertThat(screen.SceneSubmissionCount).IsEqual(submissions + 1);
        host.AssertHealthy();
    }

    private static void CheckLayers(StaticScenePlan plan)
    {
        int x = plan.CameraX, y = plan.CameraY;
        var commands = plan.Commands.ToArray();
        int leader = Array.FindIndex(commands, c => c.Source == SceneDrawSource.Leader);
        AssertThat((commands[leader].Left, commands[leader].Top)).IsEqual((152, 92));
        var npc = commands.Single(c => c.ObjectId == 1);
        AssertThat((npc.Left + x, npc.Top + y)).IsEqual((136, 103));
        var entering = commands.SingleOrDefault(c => c.ObjectId == 2);
        // The second sprite enters from the right before the tile window changes.
        AssertThat(entering is not null).IsEqual(x > 8);
        if (entering is not null) AssertThat((entering.Left + x, entering.Top + y)).IsEqual((328, 143));
        var tiles = commands.Where(c => c.Source == SceneDrawSource.Background && c.Left + x == 144 && c.Top + y == 104);
        AssertThat(tiles.Select(c => c.FrameIndex).ToArray()).IsEqual(new[] { 0, 1 });
        int cover = Array.FindIndex(commands, c => c.Source == SceneDrawSource.Cover);
        AssertThat((commands[cover].Left + x, commands[cover].Top + y)).IsEqual((144, 104));
        // Leader's world baseline starts at 122. Equal depth retains the original painter order.
        AssertThat(cover > leader).IsEqual(y <= 6);
    }
}
