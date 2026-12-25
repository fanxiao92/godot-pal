using System;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core;
using Pal.Game.Resources;
using static GdUnit4.Assertions;
using Pal.Core.Exploration;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Smoke"), TestCategory("Map")]
public class PalMapSceneTests
{
    [TestCase(Timeout = 15000)]
    public async Task NegativeCameraPlanUsesTruncationTowardZeroAndRendersThroughScene()
    {
        using var fixture = new NativeMapFixture();
        var (scene, plan) = LoadPlan(fixture, 143, 103);
        var background = plan.Commands.Where(c => c.Source == SceneDrawSource.Background).ToArray();
        AssertThat(plan.CameraX).IsEqual(-17);
        AssertThat(plan.CameraY).IsEqual(-9);
        AssertThat(background.Length).IsEqual(338); // 336 bottom + 2 top, literal reference traversal.
        AssertThat((background[0].Left, background[0].Top)).IsEqual((-31, -15));
        AssertThat(background.Any(c => c.Left == 97 && c.Top == 33 && c.FrameIndex == 1)).IsTrue();
        using var drawn = CanvasDraw.Observe(scene);
        using var runner = ISceneRunner.Load(scene, true);
        AssertThat(scene.IsInsideTree() && scene.IsNodeReady()).IsTrue();
        await drawn.WaitAsync();
    }

    [TestCase(Timeout = 15000)]
    public async Task ByteWrappedCameraPlanKeepsLiteralScreenPositionsThroughScene()
    {
        using var fixture = new NativeMapFixture();
        var (scene, plan) = LoadPlan(fixture, 8352, 4208);
        // Reference BYTE conversion wraps grid (259,258,h0) to special cell (3,2,h0).
        var atCell = plan.Commands.Where(c => c.Source == SceneDrawSource.Background && c.Left == 80 && c.Top == 24).ToArray();
        AssertThat(atCell.Select(c => c.FrameIndex).ToArray()).IsEqual(new[] { 1, 2 });
        AssertThat(plan.CameraX).IsEqual(8192);
        AssertThat(plan.CameraY).IsEqual(4096);
        using var drawn = CanvasDraw.Observe(scene);
        using var runner = ISceneRunner.Load(scene, true);
        AssertThat(scene.IsInsideTree() && scene.IsNodeReady()).IsTrue();
        await drawn.WaitAsync();
    }

    [TestCase(Timeout = 15000)]
    public async Task NativePackedSceneConsumesCompleteTwoLayerPlanWithoutAnotherCamera()
    {
        using var fixture = new NativeMapFixture();
        var (scene, plan) = LoadPlan(fixture, 160, 112);
        var background = plan.Commands.Where(c => c.Source == SceneDrawSource.Background).ToArray();
        var atCell = background.Where(c => c.Left == 80 && c.Top == 24).ToArray();
        AssertThat(atCell.Select(c => c.FrameIndex).ToArray()).IsEqual(new[] { 1, 2 });
        int a = Array.IndexOf(background, atCell[0]);
        AssertThat((background[a + 1].Left, background[a + 1].Top, background[a + 1].FrameIndex)).IsEqual((112, 24, 3));
        var halfRow = background.Single(c => c.Left == 96 && c.Top == 32 && c.FrameIndex == 2);
        AssertThat(Array.IndexOf(background, halfRow)).IsGreater(a + 1);
        AssertThat(Array.IndexOf(background, atCell[1])).IsGreater(Array.IndexOf(background, halfRow));
        AssertThat(background.Single(c => c.Left == -48 && c.Top == -24).FrameIndex).IsEqual(0);
        using var drawn = CanvasDraw.Observe(scene);
        using var runner = ISceneRunner.Load(scene, true);
        AssertThat(scene.IsInsideTree() && scene.IsNodeReady()).IsTrue();
        await drawn.WaitAsync();
        AssertThat(scene.YSortEnabled).IsFalse();
        AssertThat(scene.Scale).IsEqual(Vector2.One);
        AssertThat(scene.TextureFilter).IsEqual(CanvasItem.TextureFilterEnum.Nearest);
    }

    [TestCase(Timeout = 15000)]
    public async Task Hidden_canvas_times_out_detaches_and_only_a_fresh_observer_receives_the_late_draw()
    {
        var item = new Node2D { Visible = false };
        using var runner = ISceneRunner.Load(item, true);
        var tree = item.GetTree();
        var initial = Connections(item);
        using var hidden = new CanvasDraw(100, item);
        AssertThat(hidden.IsFrameConnected).IsTrue();
        AssertThat(Connections(item)).IsEqual((initial.Draw + 1, initial.Exit + 1));
        var started = Time.GetTicksMsec();
        var pending = hidden.WaitAsync();
        bool expired = false;
        try { await pending; }
        catch (TimeoutException) { expired = true; }
        AssertThat(expired).IsTrue();
        AssertThat(Time.GetTicksMsec() - started < 5000).IsTrue();
        AssertThat(hidden.IsFrameConnected).IsFalse();
        AssertThat(Connections(item)).IsEqual(initial);

        bool delivered = false, handedOff = false;
        void AfterDrawSignal() => delivered = true;
        void BeforeHandoff() => handedOff = delivered;
        tree.ProcessFrame += BeforeHandoff;
        try
        {
            using var fresh = CanvasDraw.Observe(item);
            item.Draw += AfterDrawSignal;
            try
            {
                item.Show();
                item.QueueRedraw();
                await fresh.WaitAsync();
                AssertThat(delivered && handedOff).IsTrue();
                AssertThat(fresh.IsFrameConnected).IsFalse();
                AssertThat(pending.IsFaulted).IsTrue();
            }
            finally { item.Draw -= AfterDrawSignal; }
        }
        finally { tree.ProcessFrame -= BeforeHandoff; }
        AssertThat(Connections(item)).IsEqual(initial);
    }

    [TestCase(Timeout = 15000)]
    public async Task Canvas_group_releases_every_layer_on_abandoned_submission_and_tree_exit()
    {
        var root = new Node();
        var first = new Node2D { Visible = false };
        var second = new Node2D();
        root.AddChild(first);
        root.AddChild(second);
        using var runner = ISceneRunner.Load(root, true);
        var firstInitial = Connections(first);
        var secondInitial = Connections(second);
        var failure = new InvalidOperationException("Expected submission failure");
        Exception? observed = null;
        var abandoned = CanvasDraw.Observe(first, second);
        try
        {
            using (abandoned) throw failure;
        }
        catch (InvalidOperationException error) { observed = error; }
        AssertThat(ReferenceEquals(observed, failure)).IsTrue();
        AssertThat(abandoned.IsFrameConnected).IsFalse();
        AssertThat(Connections(first)).IsEqual(firstInitial);
        AssertThat(Connections(second)).IsEqual(secondInitial);

        using var pending = CanvasDraw.Observe(first, second);
        root.RemoveChild(second);
        try
        {
            bool stopped = false;
            try { await pending.WaitAsync(); }
            catch (InvalidOperationException error) when (error.Message == "Canvas item exited before draw handoff.") { stopped = true; }
            AssertThat(stopped).IsTrue();
            AssertThat(pending.IsFrameConnected).IsFalse();
            AssertThat(Connections(first)).IsEqual(firstInitial);
            AssertThat(Connections(second)).IsEqual(secondInitial);
        }
        finally { second.Free(); }
    }

    private static (int Draw, int Exit) Connections(CanvasItem item) =>
        (item.GetSignalConnectionList(CanvasItem.SignalName.Draw).Count,
         item.GetSignalConnectionList(Node.SignalName.TreeExiting).Count);

    [TestCase]
    public void UpdateRequiresInitializationAndInitializationCannotBeRepeated()
    {
        var scene = new PalMapScene();
        var image = Image.CreateEmpty(3, 5, false, Image.Format.Rgba8);
        var texture = ImageTexture.CreateFromImage(image);
        var plan = new StaticScenePlan(0, 0, 0, 0, []);
        try
        {
            string? diagnostic = null;
            try { scene.UpdateScene(plan); }
            catch (InvalidOperationException e) { diagnostic = e.Message; }
            AssertThat(diagnostic).IsEqual("InitializeScene is required before UpdateScene");
            scene.InitializeScene(plan, _ => texture);
            scene.UpdateScene(plan);
            diagnostic = null;
            try { scene.InitializeScene(plan, _ => texture); }
            catch (InvalidOperationException e) { diagnostic = e.Message; }
            AssertThat(diagnostic).IsEqual("Static scene already initialized");
        }
        finally { scene.Free(); }
    }

    [TestCase("throw")]
    [TestCase("null")]
    public void UpdateResolvesAllNativeTexturesAndPropagatesFailureBeforeAcceptingAnotherPlan(string failure)
    {
        var scene = new PalMapScene();
        var image = Image.CreateEmpty(3, 5, false, Image.Format.Rgba8);
        var texture = ImageTexture.CreateFromImage(image);
        var initial = new StaticScenePlan(0, 0, 0, 0,
            [new(SceneDrawSource.Leader, 17, 0, 5, 7, 0, 0)]);
        var next = initial with { Commands = [new(SceneDrawSource.Leader, 17, 0, 11, 13, 0, 0),
            new(SceneDrawSource.Object, 23, 99, 17, 19, 0, 0)] };
        Texture2D Resolve(SceneDrawCommand command) => command.FrameIndex == 0 ? texture
            : failure == "throw" ? throw new InvalidOperationException("native missing texture") : null!;
        try
        {
            scene.InitializeScene(initial, Resolve);
            string? diagnostic = null;
            try { scene.UpdateScene(next); }
            catch (InvalidOperationException e) { diagnostic = e.Message; }
            AssertThat(diagnostic).IsEqual(failure == "throw" ? "native missing texture" : "Scene texture resolver returned null");
            // Same saved resolver remains usable after rejection; GPU observer separately proves old pixels survive.
            scene.UpdateScene(initial);
        }
        finally { scene.Free(); }
    }

    // These arbitrary reference views are not legal spawn profiles. They use the public Core-plan
    // -> Godot draw seam, never a camera override or a map-only runtime fallback.
    internal static (PalMapScene Scene, StaticScenePlan Plan) LoadPlan(NativeMapFixture fixture, short leaderX, short leaderY)
    {
        var scene = ResourceLoader.Load<PackedScene>(fixture.Save(), cacheMode: ResourceLoader.CacheMode.IgnoreDeep).Instantiate<PalMapScene>();
        var map = scene.Data.Map;
        var rules = new StaticSceneRules(new SceneMap(scene.Data.MapId, map.RawCells.Select(c => (uint)c),
            map.Tiles.Frames.Select(f => new SceneFrame(f.Index, f.Width, f.Height))));
        var sprite = new SceneSprite(17, [new SceneFrame(0, 40, 24)]);
        var plan = rules.BuildPlan(new StaticLeader(leaderX, leaderY, 0, 0, 0, 0, sprite));
        var textures = map.Tiles.Frames.ToDictionary(f => f.Index, f => f.Texture);
        scene.InitializeScene(plan, c => textures[c.FrameIndex]);
        return (scene, plan);
    }
}
