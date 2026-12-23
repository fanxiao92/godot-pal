using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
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

        using var host = new WorldBoundaryHost(GameSceneConfiguration.Create(fixture.RootUri,
            titleMenu: false, movementMode: ExplorationMovementMode.Smooth));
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
            GD.Print($"Scroll: {key} " + string.Join("; ", step.Select(s =>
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
        using var host = new WorldBoundaryHost(GameSceneConfiguration.Create(fixture.RootUri,
            titleMenu: false, movementMode: ExplorationMovementMode.Smooth));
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
