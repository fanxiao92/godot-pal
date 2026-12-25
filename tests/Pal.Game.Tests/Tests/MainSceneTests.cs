using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Exploration")]
public class MainSceneTests
{
    [TestCase(Timeout = 20000)]
    public async Task ConfigurationIsRequiredAndCanOnlyBeProvidedOnceBeforeTree()
    {
        using (var missing = new EmbeddedScene(new Main()))
        {
            AssertThat(missing.Failures.Count).IsEqual(1);
            AssertThat(missing.Main.Failure!.Contains("Configure the scene before entering the tree.", StringComparison.Ordinal)).IsTrue();
            await missing.AssertStopped();
        }

        using var fixture = SyntheticCampaignFixture.Create().Build();
        var selection = fixture.CreateConfiguration();
        var main = new Main();
        try
        {
            main.Configure(selection);
            RejectConfigure(main, selection);
            using var scene = new EmbeddedScene(main);
            RejectConfigure(main, selection);
            var initial = main.Exploration;
            AssertThat(initial).IsNotNull();
            AssertThat((initial!.Leader.X, initial.Leader.Y)).IsEqual(((short)160, (short)112));
            await scene.WaitFor(() => scene.Updates.Count > 0, "actual initial update");
            var firstUpdate = main.Exploration;
            int initialCompletions = scene.Updates.Count;
            await scene.WaitFor(() => scene.Updates.Count > initialCompletions,
                "non-battle no-change callback completion");
            AssertThat(ReferenceEquals(main.Exploration, firstUpdate)).IsTrue();
            scene.AssertHealthy();
            AssertThat(main.GetChildren().OfType<Pal.Game.Resources.PalMapScene>().Count()).IsEqual(1);
        }
        finally { if (GodotObject.IsInstanceValid(main)) main.Free(); }
        AssertThat(GodotObject.IsInstanceValid(main)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task ResourceFailureReportsOnceAndStopsWithoutQuittingHost()
    {
        string missingRoot = "res://Assets/RuntimeTests/Missing-Embedded-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(assetRootUri: missingRoot, titleMenu: false);
        using (var scene = new EmbeddedScene(Configured(selection)))
        {
            AssertThat(scene.Failures.Count).IsEqual(1);
            AssertThat(scene.Main.Failure!.Contains(missingRoot + "/World/WorldManifest.res", StringComparison.Ordinal)).IsTrue();
            AssertThat(scene.Main.Exploration).IsNull();
            RejectConfigure(scene.Main, selection);
            await scene.AssertStopped();
        }
        AssertThat(Directory.Exists(ProjectSettings.GlobalizePath(missingRoot))).IsFalse();

        // Fail when required dialogue language resource is missing after partial initialization.
        using var broken = SyntheticCampaignFixture.Create().Build();
        File.Delete(ProjectSettings.GlobalizePath(broken.DialogueDirectoryUri + "/Language.zh-Hans.res"));
        Main failed;
        using (var scene = new EmbeddedScene(Configured(broken.CreateConfiguration(language: "zh-Hans"))))
        {
            failed = scene.Main;
            AssertThat(failed.Failure).IsNotNull();
            AssertThat(scene.Failures.Count).IsEqual(1);
            await scene.AssertStopped();
        }
        AssertThat(GodotObject.IsInstanceValid(failed)).IsFalse();
    }

    [TestCase("Palettes/Palette-0.res")]
    [TestCase("GlobalEventObjects.res")]
    [TestCase("EventArchive.res")]
    public async Task MissingInitialWorldResourceNamesUriAndRebuildCommand(string relative)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string uri = fixture.RootUri + "/World/" + relative;
        File.Delete(ProjectSettings.GlobalizePath(uri));
        using var scene = new EmbeddedScene(Configured(fixture.CreateConfiguration()));
        AssertThat(scene.Failures.Count).IsEqual(1);
        string failure = scene.Main.Failure!;
        AssertThat(failure).Contains("Startup failed");
        AssertThat(failure).Contains(uri);
        AssertThat(failure.Contains(fixture.DiskRoot, StringComparison.Ordinal)).IsFalse();
        AssertThat(failure.Split("make assets-pack").Length == 2)
            .OverrideFailureMessage("Expected one rebuild hint: " + relative).IsTrue();
        await scene.AssertStopped();
    }

    [TestCase]
    public async Task LegacyTextSpritesCannotSatisfyRequiredCampaignDomains()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string[] domains = ["UiSprite", "EffectSprite", "EnemySprites", "FighterSprites", "FireEffects", "ItemBitmaps"];
        foreach (string domain in domains)
        {
            string directory = Path.Combine(fixture.DiskRoot, domain, "Sprites");
            foreach (string file in Directory.GetFiles(directory, "*.res"))
            {
                File.Delete(file);
                File.WriteAllText(Path.ChangeExtension(file, ".tres"), "[gd_resource type=\"Resource\" format=3]\n[resource]\n");
            }
        }
        using var scene = new EmbeddedScene(Configured(fixture.CreateConfiguration()));
        AssertThat(scene.Failures.Count).IsEqual(1);
        AssertThat(scene.Main.Failure!).Contains("make assets-pack");
        foreach (string domain in domains)
            AssertThat(scene.Main.Failure!).Contains($"/{domain}/Sprites/");
        await scene.AssertStopped();
    }

    [TestCase(Timeout = 20000)]
    public async Task FailedInstanceFreesCleanlyAndFollowingSceneStartsWithIndependentInputAndResources()
    {
        using var broken = SyntheticCampaignFixture.Create().Build();
        File.Delete(ProjectSettings.GlobalizePath(broken.RootUri + "/World/GlobalEventObjects.res"));
        Main old;
        using (var scene = new EmbeddedScene(Configured(broken.CreateConfiguration())))
        {
            old = scene.Main;
            AssertThat(old.Failure).IsNotNull();
            AssertThat(scene.Failures.Count).IsEqual(1);
            AssertThat(old.Exploration).IsNull();
            scene.Press(Key.Down);
            await scene.AssertStopped();
        }
        AssertThat(GodotObject.IsInstanceValid(old)).IsFalse();
        AssertThat(Input.IsActionPressed("exploration_south")).IsFalse();

        using var next = SyntheticCampaignFixture.Create().Build();
        string manifestHash = Godot.FileAccess.GetSha256(next.WorldManifestUri);
        using (var scene = new EmbeddedScene(Configured(next.CreateConfiguration())))
        {
            scene.AssertHealthy();
            AssertThat((scene.Main.Exploration!.Leader.X, scene.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));
            var first = await scene.FirstEastStep();
            AssertThat((first.Leader.X, first.Leader.Y)).IsEqual(((short)176, (short)120));
            AssertThat(Godot.FileAccess.GetSha256(next.WorldManifestUri)).IsEqual(manifestHash);
        }
        // Same URI is intentionally reused to exercise independent multi-instance isolation over shared ResourceLoader cache.
        using (var scene = new EmbeddedScene(Configured(next.CreateConfiguration())))
        {
            scene.AssertHealthy();
            AssertThat((scene.Main.Exploration!.Leader.X, scene.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));
            var first = await scene.FirstEastStep();
            AssertThat((first.Leader.X, first.Leader.Y)).IsEqual(((short)176, (short)120));
            AssertThat(Godot.FileAccess.GetSha256(next.WorldManifestUri)).IsEqual(manifestHash);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task FirstEastStep_releases_after_the_moving_callback_and_before_the_next_update()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var scene = new EmbeddedScene(Configured(fixture.CreateConfiguration()));
        var samples = new List<(ExplorationState? State, bool Held, ulong Frame)>();
        void Sample() => samples.Add((scene.Main.Exploration, Input.IsKeyPressed(Key.Right), Engine.GetProcessFrames()));

        // Subscribe last so that a release from the step observer is visible to this sample.
        var moving = scene.FirstEastStep();
        scene.Main.UpdateCompleted += Sample;
        try
        {
            var first = await moving;
            int index = samples.FindIndex(s => ReferenceEquals(s.State, first));
            AssertThat(index).IsGreaterEqual(0);
            AssertThat(samples[index].Held).OverrideFailureMessage(
                "Right must remain pressed throughout the first moving UpdateCompleted callback.").IsTrue();
            AssertThat(Engine.GetProcessFrames() > samples[index].Frame).IsTrue();
            AssertThat(Input.IsKeyPressed(Key.Right)).IsFalse();
            await scene.WaitFor(() => samples.Count > index + 1, "update after releasing Right");
            AssertThat(samples[index + 1].Held).IsFalse();
            scene.AssertHealthy();
        }
        finally { scene.Main.UpdateCompleted -= Sample; }
    }

    private static Main Configured(GameSceneConfiguration selection)
    {
        var main = new Main();
        try
        {
            main.Configure(selection);
            return main;
        }
        catch { main.Free(); throw; }
    }

    private static void RejectConfigure(Main main, GameSceneConfiguration selection)
    {
        bool rejected = false;
        try { main.Configure(selection); }
        catch (InvalidOperationException) { rejected = true; }
        AssertThat(rejected).IsTrue();
    }

    private sealed class EmbeddedScene : IDisposable
    {
        private readonly StartupSceneHost host;
        private readonly Window window = ((SceneTree)Engine.GetMainLoop()).Root;
        private readonly Vector2I minSize;
        private readonly Vector2I size;
        private readonly double timeScale;
        private readonly int physicsTicks;
        private readonly Control? focus;
        public Main Main { get; }
        public IReadOnlyList<string> Failures => host.Failures;
        public List<ExplorationState> Updates { get; } = [];

        public EmbeddedScene(Main main)
        {
            Main = main;
            minSize = window.MinSize; size = window.Size;
            timeScale = Engine.TimeScale; physicsTicks = Engine.PhysicsTicksPerSecond;
            focus = window.GuiGetFocusOwner();
            main.UpdateCompleted += OnUpdated;
            try { host = new StartupSceneHost(main); }
            catch
            {
                main.UpdateCompleted -= OnUpdated;
                RestoreGlobals();
                throw;
            }
        }

        private void OnUpdated()
        {
            if (Main.Exploration is { } exploration)
                Updates.Add(exploration);
        }

        public void AssertHealthy()
        {
            AssertThat(Main.Failure).IsNull();
            AssertThat(Failures.Count).IsEqual(0);
        }

        public void Press(Key key) => host.Press(key);

        public WorldUpdateHost.UpdateWait WaitFor(Func<bool> predicate, string boundary) =>
            host.WaitFor(predicate, 5000, boundary);

        public async Task<ExplorationState> FirstEastStep()
        {
            int initial = Updates.Count;
            try
            {
                Press(Key.Right);
                await host.Wait(() => Updates.Count > initial && (Updates[^1].Leader.X != 160 || Updates[^1].Leader.Y != 112),
                    5000, "first actual east update");
                AssertHealthy();
                var first = Updates[^1];
                AssertThat(first).IsNotNull();
                return first;
            }
            finally { host.Release(Key.Right); }
        }

        public async Task AssertStopped()
        {
            AssertThat(Main.ProcessMode).IsEqual(Node.ProcessModeEnum.Disabled);
            AssertThat(Main.IsProcessing()).IsFalse();
            AssertThat(Main.IsProcessingInput()).IsFalse();
            if (Main.Display is not null) AssertThat(Main.Display.CanProcess()).IsFalse();
            int updates = Updates.Count, completions = host.UpdateCount, failures = Failures.Count;
            var state = Main.Exploration;
            // A disabled Main cannot signal. Bracket three full process passes, including when called mid-frame.
            var tree = Main.GetTree();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            for (int i = 0; i < 3; i++)
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                AssertThat(Main.IsProcessing()).IsFalse();
                AssertThat(host.UpdateCount).IsEqual(completions);
                AssertThat(Updates.Count).IsEqual(updates);
                AssertThat(Failures.Count).IsEqual(failures);
                AssertThat(ReferenceEquals(Main.Exploration, state)).IsTrue();
            }
        }

        public void Dispose()
        {
            try
            {
                Main.UpdateCompleted -= OnUpdated;
                host.Dispose();
                AssertThat(GodotObject.IsInstanceValid(Main)).IsFalse();
            }
            finally
            {
                try { if (GodotObject.IsInstanceValid(Main)) Main.Free(); }
                finally { RestoreGlobals(); }
            }
        }

        private void RestoreGlobals()
        {
            window.MinSize = minSize; window.Size = size;
            Engine.TimeScale = timeScale; Engine.PhysicsTicksPerSecond = physicsTicks;
            if (GodotObject.IsInstanceValid(focus)) focus!.GrabFocus();
        }
    }
}
