using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Game.Tests.Synthetic;
using Step = (int X, int Y, int Direction, bool Walking);
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldWindowRecoveryTests
{
    private static GameSceneConfiguration Configuration(SyntheticCampaignFixture fixture) =>
        fixture.CreateConfiguration(saveDirectory: $"user://window-{fixture.Guid}/saves", battleSeed: 1,
            settingsPath: $"user://window-{fixture.Guid}/settings.json");

    [TestCase("window", false, Timeout = 20000)]
    [TestCase("window", true, Timeout = 20000)]
    [TestCase("application", false, Timeout = 20000)]
    [TestCase("application", true, Timeout = 20000)]
    [TestCase("pause", true, Timeout = 20000)]
    public async Task Delivered_release_between_notifications_stops_the_next_two_world_steps(string signal, bool release)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(Configuration(fixture));
        var (leave, enter) = signal switch
        {
            "window" => (Node.NotificationWMWindowFocusOut, Node.NotificationWMWindowFocusIn),
            "application" => (Node.NotificationApplicationFocusOut, Node.NotificationApplicationFocusIn),
            _ => (Node.NotificationApplicationPaused, Node.NotificationApplicationResumed),
        };

        // Only the delivered edges are known here. Notifications do not suspend the OS or sample a device.
        var steps = await ObserveSteps(host, 6, frame =>
        {
            switch (frame)
            {
                case 1: host.Press(Key.Right); break;
                case 2:
                    host.Main.Notification((int)leave);
                    if (release) host.Release(Key.Right);
                    host.Tap(Key.Left); // a complete pulse between samples must not replace the held direction
                    host.Main.Notification((int)enter);
                    break;
                case 4:
                    if (!release) host.Release(Key.Right);
                    host.Press(Key.Up);
                    break;
                case 5: host.Release(Key.Up); break;
            }
        });

        AssertThat(steps[0].Walking).IsFalse();
        AssertThat(steps[1]).IsEqual((176, 120, 3, true));
        AssertThat(steps[2]).IsEqual(release ? (176, 120, 3, false) : (192, 128, 3, true));
        AssertThat(steps[3]).IsEqual(release ? (176, 120, 3, false) : (208, 136, 3, true));
        AssertThat(steps[4]).IsEqual(release ? (192, 112, 2, true) : (224, 128, 2, true));
        AssertThat(steps[5]).IsEqual((steps[4].X, steps[4].Y, steps[4].Direction, false));
    }

    [TestCase("none", Timeout = 20000)]
    [TestCase("window", Timeout = 20000)]
    [TestCase("application", Timeout = 20000)]
    public async Task Focus_loss_cancels_menu_repeat_but_keeps_selection_and_accepts_the_next_edge(string signal)
    {
        // Make the repeat land on a third entry rather than wrapping back to Status.
        using var fixture = SyntheticCampaignFixture.Create()
            .WithObjects(objects => objects.Single(o => o.ObjectId == 202).RawWords[6] |= 1)
            .Build();
        using var host = new WorldBoundaryHost(Configuration(fixture));
        var main = host.Main;
        var menu = main.Menu!;
        var changes = new List<int>();
        (int Update, ulong Ms)? firstEdge = null;
        bool pastDeadline = false;
        int? doneAt = null;
        void ObserveMenu()
        {
            if (doneAt.HasValue || menu.Mode != ExplorationMenuMode.MainMenu) return;
            if (changes.Count == 0 || changes[^1] != menu.SelectedEntry) changes.Add(menu.SelectedEntry);
            if (changes.Count == 1) return;
            ulong now = Time.GetTicksMsec();
            if (firstEdge is not { } edge)
            {
                firstEdge = (host.UpdateCount, now);
                return;
            }
            // Capture even a transient repeat. Otherwise require a completion strictly beyond
            // 200 ms from the edge and one more update after that completion.
            if (changes.Count > 2 || pastDeadline) doneAt = host.UpdateCount;
            pastDeadline = now - edge.Ms > 200;
        }
        main.UpdateCompleted += ObserveMenu;
        try
        {
            await host.WaitFor(() => main.Dynamic!.World.FrameNumber > 0, "exploration ready");
            host.Tap(Key.Escape);
            await host.WaitFor(() => changes.Count > 0, "menu opened");
            AssertThat(menu.Entries.Select(e => e.Page).ToArray()).ContainsExactly(
                ExplorationMenuPage.Status, ExplorationMenuPage.Items, ExplorationMenuPage.System);
            host.Press(Key.Down);
            ulong deadline = Time.GetTicksMsec() + 10000;
            try
            {
                await host.WaitUntil(() => firstEdge.HasValue, "first menu edge", deadline);
                AssertThat(host.UpdateCount).IsEqual(firstEdge!.Value.Update);
                AssertThat(main.LogicalInput.HeldNavigation == LogicalKey.Down).IsTrue();
                if (signal == "window")
                {
                    main.Notification((int)Node.NotificationWMWindowFocusOut);
                    main.Notification((int)Node.NotificationWMWindowFocusIn);
                }
                if (signal == "application")
                {
                    main.Notification((int)Node.NotificationApplicationFocusOut);
                    main.Notification((int)Node.NotificationApplicationFocusIn);
                }
                AssertThat(main.LogicalInput.HeldNavigation.HasValue).IsEqual(signal == "none");
                await host.WaitUntil(() => doneAt.HasValue, "first menu repeat or an update beyond its deadline", deadline);
                AssertThat(host.UpdateCount).IsEqual(doneAt!.Value);
                AssertThat(Input.IsKeyPressed(Key.Down)).IsTrue();
            }
            finally { host.Release(Key.Down); }
        }
        finally { main.UpdateCompleted -= ObserveMenu; }
        AssertThat(changes.ToArray()).ContainsExactly(signal == "none" ? new[] { 0, 1, 2 } : new[] { 0, 1 });
        host.Tap(Key.Up);
        await host.AwaitUpdates(1);
        AssertThat(menu.SelectedEntry).IsEqual(signal == "none" ? 1 : 0);
        host.Tap(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Resized_menu_keeps_its_selection_then_quits_once_and_a_fresh_host_starts_idle()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var config = Configuration(fixture);
        int quits = 0;
        void OnQuit() => quits++;
        Main main;
        Map.ActiveSceneScope scene;
        Node[] nodes;
        using (var host = new WorldBoundaryHost(config))
        {
            main = host.Main;
            scene = main.ActiveScene!;
            var steps = await ObserveSteps(host, 3, frame =>
            {
                if (frame == 1) host.Press(Key.Right);
                if (frame == 2) host.Release(Key.Right);
            });
            AssertThat(steps[1]).IsEqual((176, 120, 3, true));
            AssertThat(steps[2]).IsEqual((176, 120, 3, false));
            var menu = main.Menu!;
            var window = main.GetWindow();
            var originalSize = window.Size;
            var selections = new List<(ExplorationMenuMode Mode, int Index)>();
            void ObserveSelection() => selections.Add((menu.Mode, menu.SelectedEntry));
            main.QuitRequested += OnQuit;
            try
            {
                host.Tap(Key.Alt);
                await host.AwaitUpdates(1);
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
                AssertThat(menu.Entries.Select(e => e.Page).ToArray()).ContainsExactly(
                    ExplorationMenuPage.Status, ExplorationMenuPage.System);
                host.Tap(Key.Up);
                await host.AwaitUpdates(1);
                AssertThat(menu.Entries[menu.SelectedEntry].Page).IsEqual(ExplorationMenuPage.System);
                nodes = [scene.MapScene, main.WorldCompositor!, main.MenuView!, main.AudioHost!];
                foreach (var node in nodes) AssertThat(node.IsInsideTree()).IsTrue();

                // Headless viewport geometry and logical selection, not a driver texture rebuild.
                main.UpdateCompleted += ObserveSelection;
                try
                {
                    window.Size = new Vector2I(901, 701);
                    await host.AwaitUpdates(3);
                }
                finally { main.UpdateCompleted -= ObserveSelection; }
                AssertThat(selections.Count).IsGreaterEqual(3);
                foreach (var selection in selections)
                    AssertThat(selection).IsEqual((ExplorationMenuMode.MainMenu, 1));
                AssertThat(window.GetVisibleRect().Size).IsEqual(new Vector2(320, 200));
                AssertThat(window.GetFinalTransform().Origin).IsEqual(new Vector2(131, 151));
                host.Tap(Key.Enter);
                await host.AwaitUpdates(1);
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemItems);
                host.Tap(Key.Up);
                await host.AwaitUpdates(1);
                AssertThat(menu.SystemItemKind(menu.SelectedSystemItem)).IsEqual(ExplorationSystemItemKind.MovementMode);
                host.Tap(Key.Up);
                await host.AwaitUpdates(1);
                AssertThat(menu.SystemItemKind(menu.SelectedSystemItem)).IsEqual(ExplorationSystemItemKind.QuitGame);
                AssertThat(quits).IsEqual(0);
                host.Tap(Key.Enter);
                await host.AwaitUpdates(2);
                AssertThat(quits).IsEqual(1);
                AssertThat(menu.PendingQuitGame).IsFalse();
                host.AssertHealthy();
            }
            finally
            {
                main.QuitRequested -= OnQuit;
                window.Size = originalSize;
            }
        }
        AssertThat(scene.IsDisposed).IsTrue();
        AssertThat(main.ActiveSceneDisposedCount).IsEqual(1);
        AssertThat(main.WorldRenderPlan).IsNull();
        foreach (var node in nodes) AssertThat(GodotObject.IsInstanceValid(node)).IsFalse();

        using var restarted = new WorldBoundaryHost(config);
        var fresh = await ObserveSteps(restarted, 4, frame =>
        {
            if (frame == 2) restarted.Press(Key.D);
            if (frame == 3) restarted.Release(Key.D);
        });
        AssertThat(restarted.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat((fresh[0].X, fresh[0].Y, fresh[0].Walking)).IsEqual((160, 112, false));
        AssertThat(fresh[1]).IsEqual(fresh[0]);
        AssertThat(fresh[2]).IsEqual((176, 120, 3, true));
        AssertThat(fresh[3]).IsEqual((176, 120, 3, false));
    }

    private static async Task<Step[]> ObserveSteps(WorldBoundaryHost host, int count, Action<int> afterStep)
    {
        var main = host.Main;
        var world = main.Dynamic!.World;
        AssertThat(world.FrameNumber).IsEqual(0u);
        var samples = new List<(uint Frame, Step Step, StaticScenePlan Plan, int Update, ulong ProcessFrame)>();
        void Capture()
        {
            if (samples.Count == count || world.FrameNumber == 0 ||
                (samples.Count > 0 && samples[^1].Frame == world.FrameNumber)) return;
            var leader = world.Leader;
            samples.Add((world.FrameNumber, (leader.X, leader.Y, leader.Direction, main.Exploration!.IsWalking),
                main.WorldRenderPlan!, host.UpdateCount, Engine.GetProcessFrames()));
        }
        main.UpdateCompleted += Capture;
        try
        {
            ulong deadline = Time.GetTicksMsec() + 10000;
            for (int step = 1; step <= count; step++)
            {
                await host.WaitUntil(() => samples.Count >= step, "continuous world steps and draw plans", deadline);
                var sample = samples[step - 1];
                AssertThat(host.UpdateCount).IsEqual(sample.Update);
                AssertThat(Engine.GetProcessFrames() > sample.ProcessFrame).IsTrue();
                afterStep(step);
            }
        }
        finally { main.UpdateCompleted -= Capture; }
        host.AssertHealthy();
        for (int i = 0; i < samples.Count; i++)
        {
            var (frame, step, plan, _, _) = samples[i];
            AssertThat(frame).IsEqual((uint)i + 1);
            AssertThat((plan.CameraX + 160, plan.CameraY + 112)).IsEqual((step.X, step.Y));
            AssertThat(plan.Commands.Any(c => c.Source == SceneDrawSource.Leader)).IsTrue();
        }
        return samples.Select(s => s.Step).ToArray();
    }
}
