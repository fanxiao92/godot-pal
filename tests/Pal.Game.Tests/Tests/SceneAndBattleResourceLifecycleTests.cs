using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Game.Battle;
using Pal.Game.Profiles;
using Pal.Game.Rendering;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-B3 (#344 / #324 R3-R4 / #325) Game integration tests verifying:
/// - R3: Cross-scene reuse of resident player/follower RG8 indexed textures (build once, hit cache on every switch),
///   skipping legacy RGBA8 textures and hidden PalMapScene init on Route C, deterministic ActiveSceneScope disposal,
///   LastSceneSwitchMs observability, and zero leaked orphan nodes.
/// - R4: Skipping redundant RGBA8 textures in Route C battle, sharing the Route C PalOffscreenCompositor,
///   explicitly clearing battle sprites and resetting screen effects on battle exit, and cleanly restoring exploration.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class SceneAndBattleResourceLifecycleTests
{
    [TestCase(Timeout = 60000)]
    public async Task Repeated_scene_switches_reuse_resident_rg8_textures_skip_legacy_textures_dispose_scopes_and_leave_zero_orphans()
    {
        // L0000: end keep
        // Scene 1 Obj 1 trigger (L0001): changeScene 2 -> end
        // Scene 2 onEnter (L0003): changeScene 3 -> end
        // Scene 3 Obj 4 trigger (L0005): changeScene 1 -> end
        const string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeScene","sceneId":2,"next":"L0002","source":{"index":1,"opcode":89,"operands":[2,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"changeScene","sceneId":3,"next":"L0004","source":{"index":3,"opcode":89,"operands":[3,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeScene","sceneId":1,"next":"L0006","source":{"index":5,"opcode":89,"operands":[1,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(
            scene1OnEnter: 0, scene1OnTeleport: 0,
            scene2OnEnter: 3, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0,
            obj1Trigger: 1, obj4Trigger: 5,
            commandsJson: commandsJson);

        string saveRoot = "user://m10-b3-scene-reuse-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.FromArguments(
            "--world-manifest", fixture.ManifestUri,
            "--story-language", "en",
            "--save-directory", saveRoot,
            "--battle-seed", "1");

        double orphansBefore = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        Map.ActiveSceneScope? finalScope = null;
        GodotObject? finalMapNode = null;
        try
        {
            using (var host = new MultiSceneWorldHostTests.WorldHost(selection))
            {
                host.AssertHealthy();
                await host.Wait(() => host.Updates > 1 && !host.Main.Dynamic!.World.EnteringScene);

                var manifest = host.Main.WorldManifest!;
                int initialBuilds = manifest.ResidentIndexedTextureBuildCount;
                AssertThat(initialBuilds).IsGreater(0);
                AssertThat(manifest.ResidentIndexedTextureCacheHits).IsEqual(0);
                AssertThat(host.Main.ActiveSceneDisposedCount).IsEqual(0);

                var scene1Scope = host.Main.ActiveScene!;
                var scene1MapNode = scene1Scope.MapScene;
                AssertThat(scene1Scope.LegacyTextureCount).IsEqual(0);
                AssertThat(scene1Scope.IndexedTextureCount).IsGreater(0);

                var leaderCmd = host.Main.WorldRenderPlan!.Commands.First(c => c.Source == SceneDrawSource.Leader);
                var scene1LeaderTex = scene1Scope.IndexedTextureFor(leaderCmd);

                // Switch 1 & 2: Scene 1 -> Scene 2 -> Scene 3
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.Dynamic!.World.SceneId == 3
                    && host.Main.WorldSceneSwitches == 2
                    && !host.Main.Dynamic.World.EnteringScene);

                AssertThat(scene1Scope.IsDisposed).IsTrue();
                AssertThat(GodotObject.IsInstanceValid(scene1MapNode)).IsFalse();
                AssertThat(host.Main.ActiveSceneDisposedCount).IsEqual(2);
                AssertThat(host.Main.LastSceneSwitchMs).IsGreaterEqual(0.0);
                AssertThat(manifest.ResidentIndexedTextureBuildCount).IsEqual(initialBuilds);
                int hitsAfterTwoSwitches = manifest.ResidentIndexedTextureCacheHits;
                AssertThat(hitsAfterTwoSwitches).IsGreater(0);

                var scene3Scope = host.Main.ActiveScene!;
                var scene3MapNode = scene3Scope.MapScene;
                AssertThat(scene3Scope.LegacyTextureCount).IsEqual(0);
                var scene3LeaderCmd = host.Main.WorldRenderPlan!.Commands.First(c => c.Source == SceneDrawSource.Leader);
                var scene3LeaderTex = scene3Scope.IndexedTextureFor(scene3LeaderCmd);
                AssertThat(ReferenceEquals(scene1LeaderTex, scene3LeaderTex)).IsTrue();

                // Switch 3: Scene 3 -> Scene 1
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.Dynamic!.World.SceneId == 1
                    && host.Main.WorldSceneSwitches == 3
                    && !host.Main.Dynamic.World.EnteringScene);

                AssertThat(scene3Scope.IsDisposed).IsTrue();
                AssertThat(GodotObject.IsInstanceValid(scene3MapNode)).IsFalse();
                AssertThat(host.Main.ActiveSceneDisposedCount).IsEqual(3);
                AssertThat(host.Main.LastSceneSwitchMs).IsGreaterEqual(0.0);
                AssertThat(manifest.ResidentIndexedTextureBuildCount).IsEqual(initialBuilds);
                AssertThat(manifest.ResidentIndexedTextureCacheHits).IsGreater(hitsAfterTwoSwitches);
                AssertThat(host.Main.ActiveScene!.LegacyTextureCount).IsEqual(0);

                finalScope = host.Main.ActiveScene!;
                finalMapNode = finalScope.MapScene;
            }

            AssertThat(finalScope!.IsDisposed).IsTrue();
            AssertThat(GodotObject.IsInstanceValid(finalMapNode!)).IsFalse();
            double orphansAfter = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
            AssertThat(orphansAfter - orphansBefore).IsEqual(0.0);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 30000)]
    public async Task RouteC_battle_skips_redundant_rgba8_and_clears_shared_compositor_sprites_and_effects_on_exit()
    {
        using var fixture = new NativeBattleVisualProfileFixture();
        fixture.AddUiSprite();
        var checkedVisual = fixture.Load();
        int teamId = checkedVisual.Teams.Keys.First();

        var sharedCompositor = new PalOffscreenCompositor();
        using var runner = ISceneRunner.Load(sharedCompositor, autoFree: true);
        await runner.AwaitIdleFrame();

        var view = new PalStoryBattleView();
        try
        {
            view.AttachCompositor(sharedCompositor);
            view.Initialize(fixture.StoryPalette, SyntheticFont.Create(), new Dictionary<int, string>(), [100], checkedVisual, teamId, ["P1"]);

            // R4: Route C skips legacy RGBA8 background/player/enemy/attack-effect textures
            AssertThat(view.LegacyRgbaTextureCount).IsEqual(0);
            AssertThat(view.IndexedTextureCount).IsGreater(0);
            AssertThat(ReferenceEquals(view.Compositor, sharedCompositor)).IsTrue();

            var player = new ClassicBattlePlayer(0, 100, 100, 40, 20, 20);
            var enemy = new ClassicBattleEnemy(7, 2, 90, 15, 10, 12, 1) { ObjectId = 200, MaxHealth = 90 };
            var battle = ClassicBattleSession.CreateWithCombatScripts(new([player], [enemy]), new FixedBattleRandom());
            var idle = new[] { new StoryEnemyIdleState(0, 0) };

            Vector2[] playerPositions = [checkedVisual.Players[0].PlayerPosition];
            Vector2[] enemyPositions = [checkedVisual.Teams[teamId].EnemySlots[0].EnemyPosition];
            var spec = new BattleMagicVisualSpec(
                MagicObjectId: 300, MagicNumber: 30, Type: BattleMagicType.Normal, Effect: 3,
                XOffset: 0, YOffset: 0, LayerOffset: 0, SummonEffect: 0, Speed: 5,
                KeepEffect: 0, FireDelay: 0, EffectTimes: 0, Shake: 3, Wave: 5, SoundId: 0);
            var driver = new StoryBattleSpellPresentation(spec, true, 0, spriteFrameCount: 2, playerPositions, enemyPositions, startedAtMs: 1000u);

            view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: driver.Current, wavePhase: 9);
            sharedCompositor.SetBackgroundColorShift(4);
            sharedCompositor.SetShakeOffsetY(6);
            sharedCompositor.SetFadeStep(12);

            AssertThat(sharedCompositor.BattleSpriteCount).IsGreater(0);
            AssertThat(sharedCompositor.WaveLevel).IsEqual(5);
            AssertThat(sharedCompositor.WavePhase).IsEqual(9);
            AssertThat(sharedCompositor.BackgroundColorShift).IsEqual(4);
            AssertThat(sharedCompositor.ShakeOffsetY).IsEqual(6);
            AssertThat(sharedCompositor.FadeStep).IsEqual(12);
        }
        finally
        {
            view.ReleaseTextures();
            view.Free();
        }

        // Shared compositor remains valid, battle sprites cleared, and screen effects reset cleanly
        AssertThat(GodotObject.IsInstanceValid(sharedCompositor)).IsTrue();
        AssertThat(sharedCompositor.BattleSpriteCount).IsEqual(0);
        AssertThat(sharedCompositor.BackgroundColorShift).IsEqual(0);
        AssertThat(sharedCompositor.WaveLevel).IsEqual(0);
        AssertThat(sharedCompositor.WavePhase).IsEqual(0);
        AssertThat(sharedCompositor.ShakeOffsetY).IsEqual(0);
        AssertThat(sharedCompositor.FadeStep).IsEqual(-1);
        AssertThat(view.IndexedTextureCount).IsEqual(0);
        AssertThat(view.TextureReferenceCount).IsEqual(0);
    }

    [TestCase(Timeout = 60000)]
    public async Task World_host_battle_shares_routeC_compositor_and_restores_exploration_cleanly_on_exit()
    {
        const string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"setState","eventObjectId":2,"state":0,"next":"L0003","source":{"index":2,"opcode":73,"operands":[2,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new WorldCampaignHostTests.SyntheticWorldCampaignFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-b3-world-battle-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.FromArguments(
            "--world-manifest", fixture.ManifestUri,
            "--campaign-data", fixture.CampaignDataUri,
            "--story-language", "en",
            "--save-directory", saveRoot,
            "--battle-seed", "1");

        double orphansBefore = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        try
        {
            using (var host = new MultiSceneWorldHostTests.WorldHost(selection))
            {
                await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
                var worldCompositor = host.Main.WorldCompositor!;

                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

                var battleView = host.Main.WorldBattleView!;
                AssertThat(ReferenceEquals(battleView.Compositor, worldCompositor)).IsTrue();
                AssertThat(worldCompositor.Visible).IsTrue();
                AssertThat(worldCompositor.BattleSpriteCount).IsGreater(0);
                AssertThat(battleView.LegacyRgbaTextureCount).IsEqual(0);
                AssertThat(battleView.IndexedTextureCount).IsGreater(0);

                // Attack -> Target -> Confirm -> Settlement -> Confirm -> Exit battle
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement || !host.Main.WorldBattleActive, maxFrames: 600);
                if (host.Main.WorldBattleMode == StoryBattlePresentation.Settlement)
                {
                    host.Tap(Key.Enter);
                    await host.Wait(() => !host.Main.WorldBattleActive, maxFrames: 600);
                }

                await host.Wait(() => host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State == 0);
                AssertThat(host.Main.WorldBattleView).IsNull();
                AssertThat(worldCompositor.Visible).IsTrue();
                AssertThat(worldCompositor.BattleSpriteCount).IsEqual(0);
                AssertThat(worldCompositor.BackgroundColorShift).IsEqual(0);
                AssertThat(worldCompositor.WaveLevel).IsEqual(0);
                AssertThat(worldCompositor.ShakeOffsetY).IsEqual(0);
                AssertThat(worldCompositor.FadeStep).IsEqual(-1);
                AssertThat(worldCompositor.BackgroundCommandCount).IsGreater(0);
                AssertThat(worldCompositor.ForegroundCommandCount).IsGreater(0);
            }

            double orphansAfter = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
            AssertThat(orphansAfter - orphansBefore).IsEqual(0.0);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    private sealed class FixedBattleRandom : IBattleRandom
    {
        public int NextInclusive(int minInclusive, int maxInclusive) => minInclusive;
        public float NextInclusive(float minInclusive, float maxInclusive) => minInclusive;
    }

    private static void CleanupNamespace(string saveRoot)
    {
        string osPath = ProjectSettings.GlobalizePath(saveRoot);
        if (System.IO.Directory.Exists(osPath))
            System.IO.Directory.Delete(osPath, recursive: true);
    }
}
