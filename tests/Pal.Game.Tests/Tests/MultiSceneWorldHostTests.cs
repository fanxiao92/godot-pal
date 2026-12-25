using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Cutscene;
using Pal.Game.Map;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M8-7 (#291) T1 multi-scene runtime host integration tests using a public, copyright-free
/// 3-scene interconnected synthetic native world fixture (zero MKF, zero offline JSON).
/// Verifies: normal New Game, two-phase atomic scene switch, chained onEnter, 0x0038 onTeleport,
/// 0x0099 hot map reload, 0x000A confirm dialog, multi-party &amp; follower rendering, cross-scene object
/// persistence, deterministic ActiveSceneScope unload without leak, and PlayerSaveV2 cross-scene
/// save/load + v1 fail-closed closable failure terminal — all asserted at UpdateCompleted boundaries.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class MultiSceneWorldHostTests
{
    [TestCase]
    public void Native_world_authoring_preserves_external_resource_paths_without_cache_registration()
    {
        var saved = new List<(Resource Resource, string Uri)>();
        using var fixture = new SyntheticNativeWorldFixture(
            scene1OnEnter: 1, scene1OnTeleport: 0,
            scene2OnEnter: 9, scene2OnTeleport: 0,
            scene3OnEnter: 12, scene3OnTeleport: 14,
            obj1Trigger: 4, obj4Trigger: 16,
            commandsJson: BuildFullLoopCommandsJson(),
            onSaved: (resource, uri) => saved.Add((resource, uri)));
        AssertThat(saved.Count).IsGreater(0);
        foreach (var (resource, uri) in saved)
        {
            AssertThat(resource.ResourcePath).IsEqual(uri);
            AssertThat(ResourceLoader.HasCached(uri)).OverrideFailureMessage(
                "Native world authoring must preserve external paths without registering ResourceCache entries.").IsFalse();
        }
        string sceneUri = fixture.RootUri + "/Scenes/Scene-1.res";
        var dependencies = NativeContentDependencies.Dependencies(sceneUri).ToArray();
        foreach (string relative in new[] { "Maps/Map-1.res", "Palettes/Palette-0.res", "Sprites/Sprite-10.res", "Sprites/Sprite-11.res" })
            AssertThat(dependencies.Contains(fixture.RootUri + "/" + relative)).IsTrue();
        AssertThat(NativeContentDependencies.Dependencies(fixture.RootUri + "/Maps/Map-1.res")
            .Contains(fixture.RootUri + "/Tiles/Tiles-1.res")).IsTrue();
        var scene = ResourceLoader.Load<PalSceneData>(sceneUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        AssertThat((scene.SceneId, scene.MapId, scene.WEventObjectIndex, scene.NextEventObjectIndex)).IsEqual((1, 1, 0, 2));
        AssertThat((scene.Map.MapId, scene.Map.Width, scene.Map.Height, scene.Map.RawCells.Length)).IsEqual((1, 64, 128, 16384));
        AssertThat(scene.Map.Tiles.ResourcePath).IsEqual(fixture.RootUri + "/Tiles/Tiles-1.res");
        AssertThat(scene.Map.Tiles.Frames.Count).IsEqual(2);
        AssertThat(scene.Sprites.Select(sprite => sprite.SpriteId).ToArray()).ContainsExactly(10, 11);
        AssertThat((scene.Sprites[0].Frames[0].Width, scene.Sprites[0].Frames[0].Height)).IsEqual((16, 24));
        AssertThat((scene.Palette.Rgb[1], scene.Palette.Rgb[2])).IsEqual(((byte)40, (byte)80));
        AssertThat(saved.All(item => !ResourceLoader.HasCached(item.Uri))).IsTrue();
    }

    [TestCase("Palettes/Palette-0", "Scenes/Scene-1", 0)]
    [TestCase("Tiles/Tiles-1", "Maps/Map-1", 0)]
    [TestCase("Tiles/Tiles-2", "Maps/Map-2", 2)]
    public void LegacyWorldDependencyIsRejectedBeforeSceneLoad(string target, string owner, int overrideMap)
    {
        // Reproduce a partial overlay: keep both files and the new manifest, but serialize
        // the actual scene/map reference to the legacy file under the same bundle identity.
        using var fixture = new SyntheticNativeWorldFixture(1, 0, 9, 0, 12, 14, 4, 16, BuildFullLoopCommandsJson(),
            onSaved: (resource, uri) =>
            {
                if (!uri.EndsWith("/" + target + ".res", StringComparison.Ordinal)) return;
                string legacy = uri[..^4] + ".tres";
                AssertThat(ResourceSaver.Save(resource, legacy)).IsEqual(Error.Ok);
                resource.SetPathCache(legacy);
            });
        string legacyUri = fixture.RootUri + "/" + target + ".tres";
        AssertThat(ResourceLoader.Exists(fixture.RootUri + "/" + target + ".res")).IsTrue();
        AssertThat(NativeContentDependencies.Dependencies(fixture.RootUri + "/" + owner + ".res").Contains(legacyUri)).IsTrue();
        string? failure = null;
        if (overrideMap == 0)
        {
            using var host = new WorldHost(GameSceneConfiguration.Create(assetRootUri: fixture.AssetRootUri, titleMenu: false));
            failure = host.Main.Failure;
        }
        else
        {
            var manifest = Profiles.NativeWorldManifest.Load(fixture.ManifestUri);
            using var initial = ActiveSceneScope.Load(manifest, 1, null);
            AssertThat(initial.MapId).IsEqual(1);
            try { using var replacement = ActiveSceneScope.Load(manifest, 1, overrideMap); }
            catch (InvalidDataException error) { failure = error.Message; }
        }
        AssertThat(failure != null).OverrideFailureMessage("Accepted legacy dependency: " + target).IsTrue();
        if (overrideMap == 0) AssertThat(failure!).Contains("Startup failed");
        AssertThat(failure!).Contains(legacyUri);
        AssertThat(failure!.Split("make assets-pack").Length).IsEqual(2);
    }

    [TestCase("Maps/Map-2")]
    [TestCase("Tiles/Tiles-2")]
    public void MissingOverrideMapResourceReportsRebuildBeforeSwap(string target)
    {
        using var fixture = new SyntheticNativeWorldFixture(1, 0, 9, 0, 12, 14, 4, 16, BuildFullLoopCommandsJson());
        var manifest = Profiles.NativeWorldManifest.Load(fixture.ManifestUri);
        using var initial = ActiveSceneScope.Load(manifest, 1, null);
        string uri = fixture.RootUri + "/" + target + ".res";
        File.Delete(ProjectSettings.GlobalizePath(uri));
        string? failure = null;
        try { using var replacement = ActiveSceneScope.Load(manifest, 1, 2); }
        catch (InvalidDataException error) { failure = error.Message; }
        AssertThat(initial.MapId).IsEqual(1);
        AssertThat(initial.IsDisposed).IsFalse();
        AssertThat(failure!).Contains(uri);
        AssertThat(failure!.Split("make assets-pack").Length == 2)
            .OverrideFailureMessage("Missing override rebuild hint: " + target).IsTrue();
    }

    [TestCase(false, "Scenes/Scene-3", Timeout = 25000)]
    [TestCase(false, "Maps/Map-2", Timeout = 25000)]
    [TestCase(false, "Tiles/Tiles-2", Timeout = 25000)]
    [TestCase(true, "Maps/Map-2", Timeout = 25000)]
    [TestCase(true, "Tiles/Tiles-2", Timeout = 25000)]
    public async Task LiveTransitionRejectsMissingResourceBeforeSwap(bool reload, string target)
    {
        const string reloadCommands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeSceneMap","sceneId":65535,"mapNum":2,"next":"L0002","source":{"index":1,"opcode":153,"operands":[65535,2,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticNativeWorldFixture(0, 0, 0, 0, 0, 0, 1, 0,
            reload ? reloadCommands : BuildSaveLoadCommandsJson());
        string saveRoot = "user://missing-transition-" + Guid.NewGuid().ToString("N");
        try
        {
            using var host = new WorldBoundaryHost(GameSceneConfiguration.Create(assetRootUri: fixture.AssetRootUri,
                titleMenu: false, language: "en", saveDirectory: saveRoot, battleSeed: 1));
            var main = host.Main;
            await host.WaitFor(() => host.UpdateCount > 1 && !main.Dynamic!.World.EnteringScene, "scene 1 ready");
            var initial = main.ActiveScene!;
            AssertThat(initial.MapId).IsEqual(1);
            string uri = fixture.RootUri + "/" + target + ".res";
            File.Delete(ProjectSettings.GlobalizePath(uri));
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.ActiveScene?.MapId == 2, "map 2 committed", expectFailure: true);
            AssertThat(main.Failure!).Contains(uri);
            AssertThat(main.Failure!.Split("make assets-pack").Length).IsEqual(2);
            AssertThat(main.WorldMapReloads).IsEqual(0);
            AssertThat(main.WorldSceneSwitches).IsEqual(0);
            AssertThat(main.ActiveScene).IsNull();
            AssertThat(initial.IsDisposed).IsTrue();
        }
        finally { CleanupNamespace(saveRoot); }
    }

    [TestCase("Maps/Map-2", Timeout = 60000)]
    [TestCase("Tiles/Tiles-2", Timeout = 60000)]
    public async Task MissingLoadCandidateKeepsLiveScopeAndClosableTerminal(string target)
    {
        using var fixture = new SyntheticNativeWorldFixture(0, 0, 0, 0, 0, 0, 1, 5, BuildSaveLoadCommandsJson());
        string saveRoot = "user://missing-load-" + Guid.NewGuid().ToString("N");
        try
        {
            using var host = new WorldHost(GameSceneConfiguration.Create(assetRootUri: fixture.AssetRootUri,
                titleMenu: false, language: "en", saveDirectory: saveRoot, battleSeed: 1));
            var main = host.Main;
            await host.Wait(() => host.Updates > 1 && !main.Dynamic!.World.EnteringScene);
            host.Tap(Key.Enter);
            await host.Wait(() => main.ActiveScene!.MapId == 2 && !main.Dynamic!.World.EnteringScene);
            await SaveSlotViaMenu(host, slot: 1);
            host.Tap(Key.Enter);
            await host.Wait(() => main.ActiveScene!.MapId == 1 && !main.Dynamic!.World.EnteringScene);
            var current = main.ActiveScene!;
            var session = main.Dynamic;
            string uri = fixture.RootUri + "/" + target + ".res";
            File.Delete(ProjectSettings.GlobalizePath(uri));
            await LoadSlotViaMenu(host, slot: 1);
            await host.Wait(() => main.WorldLoadFailureTerminal);
            AssertThat(main.WorldLoadFailure!).Contains(uri);
            AssertThat(main.WorldLoadFailure!.Split("make assets-pack").Length).IsEqual(2);
            AssertThat(ReferenceEquals(main.ActiveScene, current)).IsTrue();
            AssertThat(ReferenceEquals(main.Dynamic, session)).IsTrue();
            AssertThat(current.IsDisposed).IsFalse();
            AssertThat(main.CurrentRecoverySlot).IsEqual(1);
            host.Tap(Key.Escape);
            await host.Wait(() => !main.WorldLoadFailureTerminal);
            AssertThat(main.WorldLoadFailure).IsNull();
            host.AssertHealthy();
        }
        finally { CleanupNamespace(saveRoot); }
    }

    [TestCase]
    public void Game_scene_configuration_validates_root_and_rejects_invalid_options()
    {
        var valid = GameSceneConfiguration.Create(
            assetRootUri: "res://Assets/TestWorld",
            titleMenu: false,
            language: "en",
            saveDirectory: "user://m8-saves",
            battleSeed: 42);
        AssertThat(valid.AssetRootUri).IsEqual("res://Assets/TestWorld");
        AssertThat(valid.WorldManifest).IsEqual("res://Assets/TestWorld/World/WorldManifest.res");
        AssertThat(valid.Language).IsEqual("en");
        AssertThat(valid.BattleSeed).IsEqual(42UL);

        AssertThrown(() => GameSceneConfiguration.Create(assetRootUri: ""))
            .IsInstanceOf<InvalidDataException>();
        AssertThrown(() => GameSceneConfiguration.Create(assetRootUri: "user://Outside"))
            .IsInstanceOf<InvalidDataException>();
        AssertThrown(() => GameSceneConfiguration.Create(assetRootUri: "res://Assets/TestWorld", language: "fr"))
            .IsInstanceOf<InvalidDataException>();
        AssertThrown(() => GameSceneConfiguration.Create(assetRootUri: "res://Assets/TestWorld", saveDirectory: "res://bad"))
            .IsInstanceOf<InvalidDataException>();
    }

    [TestCase(Timeout = 60000)]
    public async Task Normal_new_game_confirm_chained_scene_switch_hot_map_reload_teleport_and_deterministic_unload()
    {
        // Script program (indices 0..14):
        // L0000: end keep
        // Scene 1 onEnter (L0001):
        //   L0001: setParty [1, 2] -> party roles [0, 1] (0x0075)
        //   L0002: setFollowers 20, 0 (0x0098)
        //   L0003: end keep
        // Object 1 Search trigger (L0004):
        //   L0004: confirmNoJump -> L0007 (0x000A: Yes -> L0005, No -> L0007)
        //   L0005: changeScene 2 (0x0059)
        //   L0006: end keep
        //   L0007: setObjectState obj=2, state=0 (0x0049)
        //   L0008: end keep
        // Scene 2 onEnter (L0009):
        //   L0009: moveObject obj=1, dx=16, dy=0 (0x007D: mutates Scene 1 object from Scene 2!)
        //   L0010: changeScene 3 (0x0059: chained scene change!)
        //   L0011: end keep
        // Scene 3 onEnter (L0012):
        //   L0012: changeSceneMap sceneId=0xFFFF, mapId=1 (0x0099: hot map reload!)
        //   L0013: end keep
        // Scene 3 onTeleport (L0014):
        //   L0014: changeScene 1 (0x0059)
        //   L0015: end keep
        // Object 4 Search trigger in Scene 3 (L0016):
        //   L0016: teleportParty -> L0017 (0x0038 -> calls Scene 3 onTeleport L0014!)
        //   L0017: end keep
        using var fixture = new SyntheticNativeWorldFixture(
            scene1OnEnter: 1, scene1OnTeleport: 0,
            scene2OnEnter: 9, scene2OnTeleport: 0,
            scene3OnEnter: 12, scene3OnTeleport: 14,
            obj1Trigger: 4, obj4Trigger: 16,
            commandsJson: BuildFullLoopCommandsJson());

        string saveRoot = "user://m8-world-loop-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 7);

        using var host = new WorldHost(selection);
        try
        {
            host.AssertHealthy();
            // Wait for Scene 1 onEnter to run (sets party [0, 1] and follower 20)
            await host.Wait(() => host.Main.Dynamic!.World.PartyRoles.Count == 2
                && host.Main.Dynamic.World.Followers.Count == 1);

            var world = host.Main.Dynamic!.World;
            AssertThat(world.SceneId).IsEqual(1);
            AssertThat(host.Main.ActiveScene!.MapId).IsEqual(1);
            AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0, 1);
            AssertThat(world.Followers.ToArray()).ContainsExactly(20);

            // Multi-party & follower rendering: leader (sprite 1), partner (sprite 2), follower (sprite 20)
            var renderedActors = host.Main.WorldRenderPlan!.Commands
                .Where(c => c.Source == SceneDrawSource.Leader)
                .Select(c => c.ResourceId)
                .ToArray();
            AssertThat(renderedActors).Contains(1, 2, 20);

            // Capture Scene 1 scope & map node to verify deterministic unload after switch
            var scene1Scope = host.Main.ActiveScene!;
            var scene1MapNode = scene1Scope.MapScene;

            // Search Object 1 (standing directly in front of leader at (144, 120), south-west of (160, 112))
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.PendingWorldConfirm is not null);
            AssertThat(host.Main.WorldConfirmSelectionIsYes).IsFalse();

            // Explicitly choose Yes to follow the chained scene change.
            host.Tap(Key.Right);
            await host.Wait(() => host.Main.WorldConfirmSelectionIsYes);
            host.Tap(Key.Enter);

            // Chained scene change: Scene 1 -> Scene 2 (onEnter mutates Obj 1 & chains) -> Scene 3 (onEnter hot-reloads map 2 -> 1)
            await host.Wait(() => host.Main.Dynamic!.World.SceneId == 3
                && host.Main.WorldSceneSwitches == 2
                && host.Main.WorldMapReloads == 1
                && host.Main.ActiveScene!.MapId == 1);

            // Deterministic unload: Scene 1's ActiveSceneScope is disposed and PalMapScene freed without leak
            AssertThat(scene1Scope.IsDisposed).IsTrue();
            AssertThat(GodotObject.IsInstanceValid(scene1MapNode)).IsFalse();

            var scene3Scope = host.Main.ActiveScene!;
            var scene3MapNode = scene3Scope.MapScene;

            // Search Object 4 in Scene 3 -> runs 0x0038 teleportParty -> onTeleport switches back to Scene 1!
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dynamic!.World.SceneId == 1 && host.Main.WorldSceneSwitches == 3);

            AssertThat(scene3Scope.IsDisposed).IsTrue();
            AssertThat(GodotObject.IsInstanceValid(scene3MapNode)).IsFalse();

            // Cross-scene object state persistence: Scene 1's Object 1 still has X = 144 + 16 = 160!
            var obj1 = host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 1);
            AssertThat(obj1.X).IsEqual(160);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task PlayerSaveV2_cross_scene_save_load_rebuilds_ActiveSceneScope_and_v1_enters_closable_failure_terminal()
    {
        // Script program:
        // L0000: end keep
        // L0001: moveObject obj=1, dx=32, dy=0 (mutates Scene 1 obj 1 to X=176)
        // L0002..4: set just the second follower and switch to Scene 3 on map 2.
        // L0005..7: clear followers and return to Scene 1 on map 1.
        using var fixture = new SyntheticNativeWorldFixture(
            scene1OnEnter: 0, scene1OnTeleport: 0,
            scene2OnEnter: 0, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0,
            obj1Trigger: 1, obj4Trigger: 5,
            commandsJson: BuildSaveLoadCommandsJson());

        string saveRoot = "user://m8-world-saveload-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "en",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new WorldHost(selection);
        try
        {
            host.AssertHealthy();
            await host.Wait(() => host.Updates > 1 && !host.Main.Dynamic!.World.EnteringScene);
            AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(1);
            AssertThat(host.Main.ActiveScene!.MapId).IsEqual(1);

            // Search Object 1 -> mutates Obj 1 (X=176) and switches to Scene 3 (map 2)
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dynamic!.World.SceneId == 3
                && host.Main.ActiveScene!.MapId == 2
                && !host.Main.Dynamic.World.EnteringScene);

            // Save to Slot 1 via formal menu (Escape -> Down (System) -> Enter -> Enter (Save) -> Enter (Slot 1))
            await SaveSlotViaMenu(host, slot: 1);
            AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);

            // Search Object 4 in Scene 3 -> switches back to Scene 1 (map 1)
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dynamic!.World.SceneId == 1
                && host.Main.ActiveScene!.MapId == 1
                && !host.Main.Dynamic.World.EnteringScene);

            AssertThat(host.Main.Dynamic!.World.Followers.Count).IsEqual(0);
            var scene1ScopeBeforeLoad = host.Main.ActiveScene!;
            var scene1MapBeforeLoad = scene1ScopeBeforeLoad.MapScene;

            // Load Slot 1 via formal menu -> rebuilds Scene 3 ActiveSceneScope (map 2) atomically!
            await LoadSlotViaMenu(host, slot: 1);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed
                && host.Main.Dynamic!.World.SceneId == 3
                && host.Main.ActiveScene!.MapId == 2);

            AssertThat(scene1ScopeBeforeLoad.IsDisposed).IsTrue();
            AssertThat(GodotObject.IsInstanceValid(scene1MapBeforeLoad)).IsFalse();
            AssertThat(host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 1).X).IsEqual(176);
            AssertThat(host.Main.Dynamic.World.Followers.ToArray()).ContainsExactly(0, 21);
            AssertThat(DrawnParty(host)).Contains(21);
            AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);

            // Write a v1 save ("formatVersion": 1) into Slot 2 and try to load it -> fail-closed closable terminal!
            var storage = host.Main.SaveStorage!;
            string v1Json = """{"formatVersion":1,"saveSlot":2,"savedTimes":1,"contentIdentity":"0000000000000000000000000000000000000000000000000000000000000000"}""";
            var file = Godot.FileAccess.Open(storage.SlotPath(2), Godot.FileAccess.ModeFlags.Write);
            try { file!.StoreBuffer(Encoding.UTF8.GetBytes(v1Json)); }
            finally { file?.Close(); }

            var scene3ScopeBeforeV1 = host.Main.ActiveScene!;
            await LoadSlotViaMenu(host, slot: 2);
            await host.Wait(() => host.Main.WorldLoadFailureTerminal);

            AssertThat(host.Main.WorldLoadFailure).IsNotNull();
            AssertThat(host.Main.WorldLoadFailure!).Contains("formatVersion");
            // Original session, ActiveSceneScope, and recovery slot stay completely untouched
            AssertThat(ReferenceEquals(host.Main.ActiveScene, scene3ScopeBeforeV1)).IsTrue();
            AssertThat(scene3ScopeBeforeV1.IsDisposed).IsFalse();
            AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(3);
            AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);

            // Pressing Escape dismisses the closable failure terminal and resumes gameplay cleanly
            host.Tap(Key.Escape);
            await host.Wait(() => !host.Main.WorldLoadFailureTerminal);
            AssertThat(host.Main.WorldLoadFailure).IsNull();
            AssertThat(host.Main.Failure).IsNull();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Rejected_same_scene_load_keeps_deferred_leader_drawable_after_confirm() =>
        await ContinueAfterSameSceneLoad(SpriteLoadCase.DeferredLeader, Key.Enter);

    [TestCase(Timeout = 60000)]
    public async Task Rejected_same_scene_load_keeps_deferred_leader_drawable_after_cancel() =>
        await ContinueAfterSameSceneLoad(SpriteLoadCase.DeferredLeader, Key.Escape);

    [TestCase(Timeout = 60000)]
    public async Task Rejected_same_scene_load_warms_a_non_party_sprite_without_changing_the_leader() =>
        await ContinueAfterSameSceneLoad(SpriteLoadCase.NonParty);

    [TestCase(Timeout = 60000)]
    public async Task Rejected_same_scene_load_does_not_apply_a_preregistered_deferred_sprite() =>
        await ContinueAfterSameSceneLoad(SpriteLoadCase.Preregistered);

    [TestCase(Timeout = 60000)]
    public async Task Rejected_same_scene_load_keeps_an_explicitly_reloaded_sprite() =>
        await ContinueAfterSameSceneLoad(SpriteLoadCase.Reloaded);

    [TestCase(Timeout = 60000)]
    public async Task Rejected_same_scene_load_of_an_unsupported_version_never_warms_the_sprite() =>
        await ContinueAfterSameSceneLoad(SpriteLoadCase.UnsupportedVersion);

    [TestCase(Timeout = 60000)]
    public async Task Successful_same_scene_load_swaps_scopes_and_displays_the_deferred_sprite() =>
        await ContinueAfterSameSceneLoad(SpriteLoadCase.SafeReplay);

    private enum SpriteLoadCase { DeferredLeader, NonParty, Preregistered, Reloaded, UnsupportedVersion, SafeReplay }

    private static async Task ContinueAfterSameSceneLoad(SpriteLoadCase scenario, Key dismiss = Key.Enter)
    {
        int role = scenario == SpriteLoadCase.NonParty ? 1 : 0;
        bool preregistered = scenario == SpriteLoadCase.Preregistered;
        bool reload = scenario == SpriteLoadCase.Reloaded;
        int oldSprite = reload ? 6 : 1;
        int replayEntry = scenario == SpriteLoadCase.SafeReplay ? 6 : 7;
        using var fixture = DeferredSpriteCampaign(role, preregistered, reload ? 1 : 0, replayEntry);
        string saveRoot = $"user://same-scene-{fixture.Guid}";
        try
        {
            using (var host = new WorldHost(fixture.CreateConfiguration(language: "en", saveDirectory: saveRoot)))
            {
                await SaveSpriteChange(host, fixture, role, preregistered, oldSprite, replayEntry);
                if (scenario == SpriteLoadCase.SafeReplay)
                    await LoadIntoNewScope(host);
                else
                    await RejectAndResume(host, dismiss, oldSprite, preregistered || reload, scenario == SpriteLoadCase.UnsupportedVersion);
                int resumedSprite = scenario == SpriteLoadCase.SafeReplay ? 6 : oldSprite;
                await InvestigateAndSaveAgain(host, fixture, resumedSprite, role, replayEntry);
            }
            using var reopened = new WorldHost(fixture.CreateConfiguration(language: "en", saveDirectory: saveRoot, titleMenu: true));
            await ReopenSecondSlot(reopened);
            AssertResumedProgress(reopened, role);
        }
        finally { CleanupNamespace(saveRoot); }
    }

    private static async Task SaveSpriteChange(WorldHost host, SyntheticCampaignFixture fixture,
        int role, bool preregistered, int oldSprite, int replayEntry)
    {
        await host.Wait(() => host.Updates > 1 && !host.Main.Dynamic!.World.EnteringScene);
        var main = host.Main;
        var world = main.Dynamic!.World;
        var manifest = main.WorldManifest!;
        AssertThat(manifest.SaveContentIdentity).IsEqual(fixture.SourceIdentity);
        AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0);
        AssertThat(main.ActiveScene!.SceneSprites.ContainsKey(6)).IsFalse();
        AssertThat(manifest.ResidentSceneSprites.ContainsKey(6)).IsEqual(preregistered);
        AssertReplacementRegistration(main, preregistered);

        host.Tap(Key.Enter);
        await host.Wait(() => world.ObjectScripts.GetValueOrDefault((160, 1)) == replayEntry
            && main.Dynamic is { Trigger: null, BlocksSceneUpdates: false });
        AssertThat(world.PlayerSpriteNumbers[role]).IsEqual(6);
        AssertThat(world.PendingPlayerSpriteReload).IsFalse();
        AssertThat(DrawnParty(host)).ContainsExactly(oldSprite);
        await SaveSlotViaMenu(host, 1);
        var save = PlayerSaveJson.Decode(main.SaveStorage!.ReadSlot(1)!, fixture.SourceIdentity);
        AssertThat(save.World.SceneId).IsEqual(1);
        AssertThat(save.Roles.Single(r => r.RoleId == role).SpriteNum).IsEqual(6);
        AssertThat(save.World.ObjectScripts.Single(s => s.ObjectId == 160 && s.SlotIndex == 1).Entry).IsEqual(replayEntry);
        AssertThat(manifest.ResidentSceneSprites.ContainsKey(6)).IsEqual(preregistered || oldSprite == 6);
        AssertReplacementRegistration(main, preregistered || oldSprite == 6);
    }

    private static void AssertReplacementRegistration(Main main, bool registered)
    {
        // Manifest residency alone does not prove this scope can serve the replacement's standing frame.
        var replacement = main.WorldRenderPlan!.Commands.Single(c => c.Source == SceneDrawSource.Leader)
            with { ResourceId = 6, FrameIndex = 0 };
        if (registered) AssertThat(main.ActiveScene!.IndexedTextureFor(replacement)).IsNotNull();
        else AssertThrown(() => main.ActiveScene!.IndexedTextureFor(replacement)).IsInstanceOf<InvalidDataException>();
    }

    private static async Task LoadIntoNewScope(WorldHost host)
    {
        var main = host.Main;
        var scope = main.ActiveScene!;
        var world = main.Dynamic!.World;
        await LoadSlotViaMenu(host, 1);
        await host.Wait(() => main.WorldLoadFailureTerminal || main.Menu!.Mode == ExplorationMenuMode.Closed);
        AssertThat(main.WorldLoadFailure).IsNull();
        AssertThat(scope.IsDisposed).IsTrue();
        AssertThat(ReferenceEquals(main.ActiveScene, scope)).IsFalse();
        AssertThat(ReferenceEquals(main.Dynamic!.World, world)).IsFalse();
        AssertThat((main.Dynamic.World.SceneId, main.ActiveScene!.MapId)).IsEqual((1, 1));
        AssertThat(main.CurrentRecoverySlot).IsEqual(1);
        AssertThat(main.WorldManifest!.ResidentSceneSprites.ContainsKey(6)).IsTrue();
        AssertReplacementRegistration(main, registered: true);
        AssertThat(DrawnParty(host)).ContainsExactly(6);
    }

    private static async Task RejectAndResume(WorldHost host, Key dismiss, int oldSprite, bool registered, bool earlyRejection)
    {
        var main = host.Main;
        var world = main.Dynamic!.World;
        var scope = main.ActiveScene!;
        int textures = scope.IndexedTextureCount;
        if (earlyRejection)
        {
            // Change only the version of the published slot; keep the same source and valid sprite.
            var storage = main.SaveStorage!;
            var payload = JsonNode.Parse(storage.ReadSlot(1)!)!;
            payload["formatVersion"] = 1;
            var file = Godot.FileAccess.Open(storage.SlotPath(1), Godot.FileAccess.ModeFlags.Write);
            try { file!.StoreBuffer(JsonSerializer.SerializeToUtf8Bytes(payload)); }
            finally { file?.Close(); }
        }
        await LoadSlotViaMenu(host, 1);
        await host.Wait(() => main.WorldLoadFailureTerminal || main.Menu!.Mode == ExplorationMenuMode.Closed);
        AssertThat(main.WorldLoadFailureTerminal).IsTrue();
        AssertThat(main.WorldLoadFailure!).Contains(earlyRejection ? "$.formatVersion" : "showBuyMenu store 0 is not authored");
        AssertThat(main.WorldManifest!.ResidentSceneSprites.ContainsKey(6)).IsEqual(!earlyRejection);
        AssertThat(ReferenceEquals(main.ActiveScene, scope)).IsTrue();
        AssertThat(scope.IsDisposed).IsFalse();
        AssertThat(scope.IndexedTextureCount).IsEqual(textures);
        AssertThat(ReferenceEquals(main.Dynamic!.World, world)).IsTrue();
        AssertThat(world.Objects.Single(o => o.Id == 1).AutoEntry).IsEqual(0);
        AssertThat(world.PendingPlayerSpriteReload).IsFalse();
        AssertThat(main.CurrentRecoverySlot).IsEqual(1);
        AssertReplacementRegistration(main, registered);

        host.Tap(dismiss);
        await host.Wait(() => !main.WorldLoadFailureTerminal);
        AssertThat(main.WorldLoadFailure).IsNull();
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
        foreach (var mode in new[] { ExplorationMenuMode.SystemItems, ExplorationMenuMode.MainMenu, ExplorationMenuMode.Closed })
        {
            host.Tap(Key.Escape);
            await host.Wait(() => main.Menu.Mode == mode);
        }
        uint frame = world.FrameNumber;
        var previous = main.WorldRenderPlan;
        StaticScenePlan? first = null;
        await host.Wait(() => !ReferenceEquals(previous, main.WorldRenderPlan) && (first ??= main.WorldRenderPlan) is not null);
        AssertThat(world.FrameNumber).IsNotEqual(frame);
        AssertThat(ReferenceEquals(main.ActiveScene, scope)).IsTrue();
        var leader = first!.Commands.Single(c => c.Source == SceneDrawSource.Leader);
        AssertThat((leader.ResourceId, leader.FrameIndex)).IsEqual((oldSprite, 0));
        AssertThat(scope.IndexedTextureFor(leader)).IsNotNull();
        host.AssertHealthy();
    }

    private static async Task InvestigateAndSaveAgain(WorldHost host, SyntheticCampaignFixture fixture,
        int resumedSprite, int role, int replayEntry)
    {
        var main = host.Main;
        var world = main.Dynamic!.World;
        var scope = main.ActiveScene!;
        AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0);
        AssertThat(world.PlayerSpriteNumbers[role]).IsEqual(6);
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)160, (short)112));
        host.Hold(Key.Right);
        try { await host.Wait(() => world.Leader.X != 160); }
        finally { host.Release(Key.Right); }
        await host.Wait(() => !world.IsPartyWalking);
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)176, (short)120));
        AssertThat(DrawnParty(host)).ContainsExactly(resumedSprite);

        // Object 2 blocks the next step. Searching it hides it and restores the safe equipment entry.
        var target = world.Objects.Single(o => o.Id == 2);
        AssertThat(target.State).IsEqual(2);
        AssertThat(world.ObjectScripts[(160, 1)]).IsEqual(replayEntry);
        host.Tap(Key.Enter);
        await host.Wait(() => target.State == 0 && main.Dynamic is { Trigger: null, BlocksSceneUpdates: false });
        AssertThat(world.ObjectScripts[(160, 1)]).IsEqual(3);
        AssertThat(DrawnParty(host)).ContainsExactly(resumedSprite);
        await SaveSlotViaMenu(host, 2);
        var save = PlayerSaveJson.Decode(main.SaveStorage!.ReadSlot(2)!, fixture.SourceIdentity);
        AssertThat(save.World.ObjectScripts.Single(s => s.ObjectId == 160 && s.SlotIndex == 1).Entry).IsEqual(3);
        AssertThat(save.World.Objects.Single(o => o.ObjectId == 2).State).IsEqual(0);
        await LoadSlotViaMenu(host, 2);
        await host.Wait(() => main.WorldLoadFailureTerminal || main.Menu!.Mode == ExplorationMenuMode.Closed);
        AssertThat(main.WorldLoadFailure).IsNull();
        AssertThat(scope.IsDisposed).IsTrue();
        AssertResumedProgress(host, role);
    }

    private static async Task ReopenSecondSlot(WorldHost host)
    {
        var main = host.Main;
        while (main.TitleMenuSnapshot!.Phase != TitleMenuPhase.MainMenu)
        {
            var phase = main.TitleMenuSnapshot.Phase;
            host.Tap(Key.Enter);
            await host.Wait(() => main.TitleMenuSnapshot!.Phase != phase);
        }
        host.Tap(Key.Down);
        await host.Wait(() => main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.LoadGame);
        host.Tap(Key.Enter);
        await host.Wait(() => main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect);
        AssertThat(main.TitleMenuSnapshot.SlotOccupied[1]).IsTrue();
        host.Tap(Key.Down);
        await host.Wait(() => main.TitleMenuSnapshot!.SelectedLoadSlot == 2);
        host.Tap(Key.Enter);
        await host.Wait(() => main.TitleMenuSnapshot is { Phase: TitleMenuPhase.Playing } or { LastLoadError: not null });
        AssertThat(main.TitleMenuSnapshot.LastLoadError).IsNull();
        AssertThat(main.TitleMenuSnapshot.Phase).IsEqual(TitleMenuPhase.Playing);
    }

    private static void AssertResumedProgress(WorldHost host, int role)
    {
        var main = host.Main;
        var world = main.Dynamic!.World;
        AssertThat(main.CurrentRecoverySlot).IsEqual(2);
        AssertThat((world.SceneId, main.ActiveScene!.MapId)).IsEqual((1, 1));
        AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0);
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)176, (short)120));
        AssertThat(world.Objects.Single(o => o.Id == 2).State).IsEqual(0);
        AssertThat(world.ObjectScripts[(160, 1)]).IsEqual(3);
        AssertThat(world.PlayerSpriteNumbers[role]).IsEqual(6);
        AssertThat(DrawnParty(host)).ContainsExactly(role == 0 ? 6 : 1);
        host.AssertHealthy();
    }

    private static SyntheticCampaignFixture DeferredSpriteCampaign(int role, bool preregistered, int reload, int replayEntry) =>
        SyntheticCampaignFixture.Create()
        .WithStores(stores => { if (replayEntry == 7) stores.RemoveAll(row => row.StoreId == 0); })
        .WithRoles(roles =>
        {
            // Leave sprite 6 authored, but cold unless a default wearer registers it at startup.
            if (!preregistered) roles[5].SpriteNum = 5;
            roles[0].Equipment[5] = 160;
        })
        .WithObjects(items => items.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 3, 0, 0, 2114] }))
        .WithWords("en", words => words[160] = "Charm")
        .WithEventObjects(
            new() { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 1 },
            new() { OwnerId = 2, X = 192, Y = 128, State = 2, TriggerMode = 1, TriggerEntry = 4, SpriteId = 11, SpriteFrames = 1 })
        // The first search redirects the equipped item's replay entry: L0006 ends safely, whereas
        // L0007 installs an auto call whose shop is rejected during candidate session validation.
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setPlayerSprite","playerRole":{{{role}}},"spriteNum":6,"reload":{{{reload}}},"next":"L0002","source":{"index":1,"opcode":101,"operands":[{{{role}}},6,{{{reload}}}]}},
              {"label":"L0002","op":"setObjectScript","objectId":160,"slotIndex":1,"value":{{{replayEntry}}},"next":"L0003","source":{"index":2,"opcode":144,"operands":[160,{{{replayEntry}}},1]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"setObjectScript","objectId":160,"slotIndex":1,"value":3,"next":"L0005","source":{"index":4,"opcode":144,"operands":[160,3,1]}},
              {"label":"L0005","op":"setState","eventObjectId":2,"state":0,"next":"L0006","source":{"index":5,"opcode":73,"operands":[2,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0007","op":"setAutoEntry","eventObjectId":1,"entry":9,"next":"L0008","source":{"index":7,"opcode":36,"operands":[1,9,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"call","to":"L0011","eventObjectId":0,"next":"L0010","source":{"index":9,"opcode":4,"operands":[11,0,0]}},
              {"label":"L0010","op":"end","mode":"keep","next":"L0011","source":{"index":10,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0011","op":"showBuyMenu","storeId":0,"next":"L0012","source":{"index":11,"opcode":38,"operands":[0,0,0]}},
              {"label":"L0012","op":"end","mode":"keep","next":null,"source":{"index":12,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();

    [TestCase(Timeout = 60000)]
    public async Task Non_equipable_starting_equipment_initializes_and_waitForAnyKey_blocks_until_key_press()
    {
        // Script program:
        // L0000: end keep
        // L0001: waitForAnyKey (0x004D) -> only search/menu keys release the pause
        // L0002: delay delayUnits=1 (0x0085 -> 80ms)
        // L0003: setState obj=2, state=0 (0x0049)
        // L0004: end keep
        var cmds = new JsonArray();
        void Add(int index, int opcode, string body, int total)
        {
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{index:D4}";
            node["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
            cmds.Add(node);
        }
        Add(0, 0x0000, """{"op":"end","mode":"keep"}""", 5);
        Add(1, 0x004D, """{"op":"waitForAnyKey"}""", 5);
        Add(2, 0x0085, """{"op":"delay","delayUnits":1}""", 5);
        Add(3, 0x0049, """{"op":"setState","eventObjectId":2,"state":0}""", 5);
        Add(4, 0x0000, """{"op":"end","mode":"keep"}""", 5);

        // Role 0 starts with equipment ID 99 which is NOT marked IsEquipable in ObjectTable.
        using var fixture = new SyntheticNativeWorldFixture(
            scene1OnEnter: 0, scene1OnTeleport: 0,
            scene2OnEnter: 0, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0,
            obj1Trigger: 1, obj4Trigger: 0,
            commandsJson: cmds.ToJsonString(),
            role0StartingEquipment: [99, 0, 0, 0, 0, 0]);

        string saveRoot = "user://m8-world-equip-waitkey-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "en",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new WorldHost(selection);
        try
        {
            host.AssertHealthy();
            await host.Wait(() => host.Updates > 1 && !host.Main.Dynamic!.World.EnteringScene);
            // Trigger Object 1 -> parks on 0x004D waitForAnyKey
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dynamic?.Trigger?.PendingTransition?.Kind == "waitForAnyKey");

            // Advance several UpdateCompleted boundaries without pressing any key: must remain parked!
            int updatesAtPark = host.Updates;
            await host.Wait(() => host.Updates >= updatesAtPark + 6);
            AssertThat(host.Main.Dynamic!.Trigger?.PendingTransition?.Kind).IsEqual("waitForAnyKey");
            AssertThat(host.Main.Dynamic.World.AllObjects.Single(o => o.Id == 2).State).IsEqual(2);

            host.Tap(Key.Up);
            host.Tap(Key.H);
            int afterIgnoredKeys = host.Updates;
            await host.Wait(() => host.Updates >= afterIgnoredKeys + 4);
            AssertThat(host.Main.Dynamic!.Trigger?.PendingTransition?.Kind).IsEqual("waitForAnyKey");

            // Confirm, then complete the 0x0085 delay (80ms) and set Obj 2 state=0.
            host.Tap(Key.Space);
            await host.Wait(() => host.Main.Dynamic!.Trigger is null
                && host.Main.Dynamic.World.AllObjects.Single(o => o.Id == 2).State == 0);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task PlayerSaveV2_round_trips_music_role_sprite_object_layer_and_party_offset_on_real_world_entry()
    {
        // Script program (indices 0..10):
        // L0000: end keep
        // Scene 1 onEnter (L0001..L0005):
        //   L0001: setMusic musicId=7, mode=0 (0x0043)
        //   L0002: setPlayerSprite playerRole=0, spriteNum=21, reload=1 (0x0065)
        //   L0003: setObjectLayer eventObjectId=2, layer=16 (0x007E)
        //   L0004: moveViewport xOffset=6, yOffset=8, frames=65535 (0x007F -> PartyOffset=(128,96), Camera=(32,16))
        //   L0005: end keep
        // Obj 1 Search trigger (L0006..L0010): resets all four domains to distinct values before reload
        //   L0006: setMusic musicId=2, mode=0 (0x0043)
        //   L0007: setPlayerSprite playerRole=0, spriteNum=1, reload=1 (0x0065)
        //   L0008: setObjectLayer eventObjectId=2, layer=0 (0x007E)
        //   L0009: moveViewport xOffset=0, yOffset=0, frames=65535 (0x007F -> PartyOffset=(160,112), Camera=(0,0))
        //   L0010: end keep
        var cmds = new JsonArray();
        void Add(int index, int opcode, string body, int total)
        {
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{index:D4}";
            node["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
            cmds.Add(node);
        }
        const int total = 11;
        Add(0, 0x0000, """{"op":"end","mode":"keep"}""", total);
        Add(1, 0x0043, """{"op":"setMusic","musicId":7,"mode":0}""", total);
        Add(2, 0x0065, """{"op":"setPlayerSprite","playerRole":0,"spriteNum":21,"reload":1}""", total);
        Add(3, 0x007E, """{"op":"setObjectLayer","eventObjectId":2,"layer":16}""", total);
        Add(4, 0x007F, """{"op":"moveViewport","xOffset":6,"yOffset":8,"frames":65535}""", total);
        Add(5, 0x0000, """{"op":"end","mode":"keep"}""", total);
        Add(6, 0x0043, """{"op":"setMusic","musicId":2,"mode":0}""", total);
        Add(7, 0x0065, """{"op":"setPlayerSprite","playerRole":0,"spriteNum":1,"reload":1}""", total);
        Add(8, 0x007E, """{"op":"setObjectLayer","eventObjectId":2,"layer":0}""", total);
        Add(9, 0x007F, """{"op":"moveViewport","xOffset":0,"yOffset":0,"frames":65535}""", total);
        Add(10, 0x0000, """{"op":"end","mode":"keep"}""", total);

        using var fixture = new SyntheticNativeWorldFixture(
            scene1OnEnter: 1, scene1OnTeleport: 0,
            scene2OnEnter: 0, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0,
            obj1Trigger: 6, obj4Trigger: 0,
            commandsJson: cmds.ToJsonString());

        string saveRoot = "user://m10-a9-saveload-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "en",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new WorldHost(selection);
        try
        {
            host.AssertHealthy();
            await host.Wait(() => !host.Main.Dynamic!.World.EnteringScene
                && host.Main.Dynamic.Trigger is null
                && host.Main.Dynamic.World.PartyOffsetX == 128
                && !host.Main.Dynamic.World.PendingPlayerSpriteReload);

            var liveWorld = host.Main.Dynamic!.World;
            AssertThat(liveWorld.Audio.PersistedMusic).IsEqual(new TriggerMusicState(7, 0));
            AssertThat(liveWorld.Audio.MusicId).IsEqual(7);
            AssertThat(liveWorld.PlayerSpriteNumbers[0]).IsEqual(21);
            AssertThat(liveWorld.AllObjects.Single(o => o.Id == 2).Layer).IsEqual(16);
            AssertThat(liveWorld.PartyOffsetX).IsEqual(128);
            AssertThat(liveWorld.PartyOffsetY).IsEqual(96);
            AssertThat(liveWorld.ActiveRules!.IsBlocked(128, 96, checkObjects: false)).IsFalse();
            AssertThat(host.Main.WorldRenderPlan!.Commands
                .Where(c => c.Source == SceneDrawSource.Leader)
                .Select(c => c.ResourceId)
                .ToArray()).Contains(21);
            AssertThat(host.Main.WorldRenderPlan.CameraX).IsEqual(32);
            AssertThat(host.Main.WorldRenderPlan.CameraY).IsEqual(16);

            // Save to Slot 1 during stable exploration (Trigger == null).
            await SaveSlotViaMenu(host, slot: 1);
            AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);

            // Trigger Object 1 to mutate all four domains back to baseline/alternate values.
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dynamic!.Phase == DynamicEventPhase.Exploring
                && host.Main.Dynamic.Trigger is null
                && host.Main.Dynamic.World.PartyOffsetX == 160
                && host.Main.Dynamic.World.Audio.MusicId == 2
                && !host.Main.Dynamic.World.PendingPlayerSpriteReload);

            AssertThat(host.Main.Dynamic!.World.PlayerSpriteNumbers[0]).IsEqual(1);
            AssertThat(host.Main.Dynamic.World.ActiveRules!.IsBlocked(128, 96, checkObjects: false)).IsTrue();
            AssertThat(host.Main.Dynamic.World.AllObjects.Single(o => o.Id == 2).Layer).IsEqual(0);
            AssertThat(host.Main.WorldRenderPlan!.CameraX).IsEqual(0);
            AssertThat(host.Main.WorldRenderPlan.CameraY).IsEqual(0);

            // Load Slot 1 via formal menu and assert all four domains are restored in live world + render plan.
            await LoadSlotViaMenu(host, slot: 1);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed
                && host.Main.Dynamic!.World.PartyOffsetX == 128
                && host.Main.Dynamic.World.Audio.MusicId == 7
                && !host.Main.Dynamic.World.PendingPlayerSpriteReload);

            var restoredWorld = host.Main.Dynamic!.World;
            AssertThat(restoredWorld.Audio.PersistedMusic).IsEqual(new TriggerMusicState(7, 0));
            AssertThat(restoredWorld.Audio.MusicId).IsEqual(7);
            AssertThat(restoredWorld.Audio.Loop).IsTrue();
            AssertThat(restoredWorld.PlayerSpriteNumbers[0]).IsEqual(21);
            AssertThat(restoredWorld.AllObjects.Single(o => o.Id == 2).Layer).IsEqual(16);
            AssertThat(DynamicEventSession.ObjectView(restoredWorld.Objects.Single(o => o.Id == 2)).Layer).IsEqual((short)16);
            AssertThat(restoredWorld.PartyOffsetX).IsEqual(128);
            AssertThat(restoredWorld.PartyOffsetY).IsEqual(96);
            AssertThat(restoredWorld.ActiveRules!.IsBlocked(128, 96, checkObjects: false)).IsFalse();
            AssertThat(host.Main.WorldRenderPlan!.Commands
                .Where(c => c.Source == SceneDrawSource.Leader)
                .Select(c => c.ResourceId)
                .ToArray()).Contains(21);
            AssertThat(host.Main.WorldRenderPlan.CameraX).IsEqual(32);
            AssertThat(host.Main.WorldRenderPlan.CameraY).IsEqual(16);
            AssertThat(host.Main.Failure).IsNull();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_map_reload_draws_new_terrain_before_script_returns()
    {
        await RunVisualTrigger(async host =>
        {
            await host.Wait(() => host.Main.Dynamic!.Trigger?.PendingTransition?.Kind == "waitForAnyKey");
            AssertThat(host.Main.ActiveScene!.MapId).IsEqual(2);
            AssertThat(host.Main.WorldMapReloads).IsEqual(1);
            AssertThat(host.Main.WorldRenderPlan!.Commands.Where(c => c.Source == SceneDrawSource.Background)
                .Select(c => c.ResourceId).Distinct().Single()).IsEqual(2);
        }, (0x0099, """{"op":"changeSceneMap","sceneId":65535,"mapNum":2}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_deferred_sprite_preserves_last_reload_until_party_reloads()
    {
        await RunVisualTrigger(async host =>
        {
            await host.Wait(() => host.Main.Dynamic!.Trigger?.PendingTransition?.Kind == "waitForAnyKey");
            var world = host.Main.Dynamic!.World;
            AssertThat(world.PlayerSpriteNumbers[0]).IsEqual(1);
            AssertThat(DrawnParty(host).Single()).IsEqual(21);

            // The first host update of 0x004D clears input left over from starting the trigger.
            int parkedAt = host.Updates;
            await host.Wait(() => host.Updates > parkedAt);
            AssertThat(DrawnParty(host).Single()).IsEqual(21);
            int version = world.PartyCompositionVersion;
            host.Tap(Key.Space);
            await host.Wait(() => world.PartyCompositionVersion != version);
            AssertThat(DrawnParty(host).Single()).IsEqual(1);
        }, (0x0065, """{"op":"setPlayerSprite","playerRole":0,"spriteNum":21,"reload":1}"""),
           (0x0065, """{"op":"setPlayerSprite","playerRole":0,"spriteNum":1,"reload":0}"""),
           (0x004D, """{"op":"waitForAnyKey"}"""),
           (0x0075, """{"op":"setParty","roleId0":1,"roleId1":0,"roleId2":0}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_sprite_changes_draw_the_reloaded_party_on_first_redraw_and_fade_in()
    {
        const string redraw = """{"op":"redraw","delayUnits":1,"updateGestures":0}""";
        await RunVisualTrigger(async host =>
        {
            var world = host.Main.Dynamic!.World;
            await host.Wait(() => host.Main.Dynamic!.Trigger?.PendingTransition?.Kind == "redraw");
            AssertThat(DrawnParty(host).Single()).IsEqual(22);

            await host.Wait(() => world.PartyRoles.Count == 2);
            AssertThat(DrawnParty(host)).Contains(22, 23);
            await host.Wait(() => world.Followers.Count == 1);
            AssertThat(DrawnParty(host)).Contains(22, 23, 20);

            await host.Wait(() => host.Main.ActiveWorldTransition is not null);
            AssertThat(host.Main.Dynamic!.Trigger!.PendingTransition!.Kind).IsEqual("fadeIn");
            AssertThat(world.Followers.Count).IsEqual(0);
            var actors = DrawnParty(host);
            AssertThat(actors.Length).IsEqual(2);
            AssertThat(actors).Contains(22, 23);
        }, (0x0065, """{"op":"setPlayerSprite","playerRole":0,"spriteNum":22,"reload":1}"""),
           (0x0005, redraw),
           (0x0065, """{"op":"setPlayerSprite","playerRole":1,"spriteNum":23,"reload":0}"""),
           (0x0075, """{"op":"setParty","roleId0":1,"roleId1":2,"roleId2":0}"""),
           (0x0005, redraw),
           (0x0098, """{"op":"setFollower","spriteNum0":20,"spriteNum1":0}"""),
           (0x0005, redraw),
           (0x0098, """{"op":"setFollower","spriteNum0":0,"spriteNum1":0}"""),
           (0x0051, """{"op":"fadeIn","delay":1}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_palette_flags_do_not_repaint_before_an_explicit_fade()
    {
        await RunVisualTrigger(async host =>
        {
            var world = host.Main.Dynamic!.World;
            var palette = host.Main.WorldCompositor!.Palette;
            int writes = palette.LutUpdateCount;
            await host.Wait(() => world.NightPalette);
            AssertThat(host.Main.WorldAppliedNightPalette).IsFalse();
            AssertThat(palette.LutUpdateCount).IsEqual(writes);
            AssertThat((int)palette.ActivePalette[0].G).IsEqual(40);

            // The fade uses the night flag; the following day flag must leave that LUT intact.
            await host.Wait(() => !world.NightPalette);
            AssertThat(host.Main.WorldAppliedNightPalette).IsTrue();
            AssertThat((int)palette.ActivePalette[0].G).IsEqual(15);
        }, (0x0054, """{"op":"useNightPalette"}"""),
           (0x0005, """{"op":"redraw","delayUnits":1,"updateGestures":0}"""),
           (0x0051, """{"op":"fadeIn","delay":1}"""),
           (0x0053, """{"op":"useDayPalette"}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Ride_moves_the_mount_and_camera_but_keeps_the_party_seated_through_a_layer_change()
    {
        await RunVisualTrigger(async host =>
        {
            var world = host.Main.Dynamic!.World;
            await host.Wait(() => host.Main.ActiveWorldTriggerScript?.PendingMovement is not null);
            var frames = new List<(int Camera, bool Walking, int Leader, int Partner, int RelativeX)>();
            void Sample()
            {
                var plan = host.Main.WorldRenderPlan!;
                if (plan.CameraX <= frames.Count * 8) return;
                var partner = plan.Commands.Single(c => c.Source == SceneDrawSource.Leader && c.ResourceId == 2);
                frames.Add((plan.CameraX, world.IsPartyWalking, plan.LeaderFrameIndex, partner.FrameIndex,
                    world.PartyMemberPoses[0].X - world.Leader.X));
            }
            host.Main.UpdateCompleted += Sample;
            try { await host.Wait(() => host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind == "waitForAnyKey"); }
            finally { host.Main.UpdateCompleted -= Sample; }
            AssertThat(frames.ToArray()).ContainsExactly((8, false, 9, 7, 16), (16, false, 9, 7, 16),
                (24, false, 9, 7, 16), (32, false, 9, 7, 16));
            AssertThat(world.Objects[0].X).IsEqual(176);
            AssertThat((int)world.Leader.Layer).IsEqual(16);
        }, (0x0075, """{"op":"setParty","roleId0":1,"roleId1":2,"roleId2":0}"""),
           (0x0046, """{"op":"setPartyPos","x":5,"y":7,"h":0}"""),
           (0x0015, """{"op":"setPartyFacing","direction":0,"gesture":9,"memberIndex":0}"""),
           (0x0015, """{"op":"setPartyFacing","direction":1,"gesture":4,"memberIndex":1}"""),
           (0x0044, """{"op":"rideEventObject","x":6,"y":8,"h":0}"""),
           (0x006E, """{"op":"moveParty","xOffset":0,"yOffset":0,"layerUnits":2}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Deferred_scene_fade_reveals_the_new_scene_through_intermediate_night_colors()
    {
        await RunVisualTrigger(async host =>
        {
            var screen = host.Main.WorldCompositor!;
            var world = host.Main.Dynamic!.World;
            bool sawBlack = false, sawIntermediate = false;
            void Sample()
            {
                if (host.Main.WorldSceneSwitches != 1) return;
                byte green = screen.Palette.ActivePalette[0].G;
                sawBlack |= green == 0;
                sawIntermediate |= sawBlack && green is > 0 and < 15;
            }
            host.Main.UpdateCompleted += Sample;
            try { await host.Wait(() => host.Main.WorldSceneSwitches == 1 && screen.Palette.ActivePalette[0].G == 15, 600); }
            finally { host.Main.UpdateCompleted -= Sample; }
            AssertThat(sawIntermediate).IsTrue();
            AssertThat(world.NeedToFadeIn).IsFalse();
            AssertThat(host.Main.WorldAppliedNightPalette).IsTrue();
        }, (0x0050, """{"op":"fadeOut","delay":1}"""),
           (0x0054, """{"op":"useNightPalette"}"""),
           (0x0059, """{"op":"changeScene","sceneId":3}"""),
           (0, """{"op":"end","mode":"keep"}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_shake_holds_each_offset_for_a_refresh_instead_of_consuming_render_frames()
    {
        await RunVisualTrigger(async host =>
        {
            var world = host.Main.Dynamic!.World;
            var screen = host.Main.WorldCompositor!;
            ulong before = Time.GetTicksMsec();
            await host.Wait(() => screen.ShakeOffsetY != 0);
            AssertThat((screen.ShakeOffsetY, world.ShakeTime)).IsEqual((-6, 3));
            await host.Wait(() => screen.ShakeOffsetY == 0);
            AssertThat(world.ShakeTime).IsEqual(0);
            AssertThat((int)(Time.GetTicksMsec() - before)).IsGreaterEqual(300);
        }, (0x0035, """{"op":"shakeScreen","times":3,"level":6}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_scroll_and_scene_fade_present_each_auto_step_on_the_same_update()
    {
        await RunVisualTrigger(async host =>
        {
            var world = host.Main.Dynamic!.World;
            var npc = world.Objects.Single(o => o.Id == 2);
            int Left() => host.Main.WorldRenderPlan!.Commands.Single(c => c.Source == SceneDrawSource.Object && c.ObjectId == 2).Left;
            int initial = Left();
            var frames = new List<(int Camera, int Npc, int PaletteStep)>();
            void Sample()
            {
                if (npc.X > 224 + frames.Count)
                    frames.Add((host.Main.WorldRenderPlan!.CameraX, Left() - initial, host.Main.ActiveWorldTransition?.CurrentStep ?? 0));
            }
            host.Main.UpdateCompleted += Sample;
            try { await host.Wait(() => host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind == "waitForAnyKey"); }
            finally { host.Main.UpdateCompleted -= Sample; }
            AssertThat(frames.ToArray()).ContainsExactly((4, -3, 0), (8, -6, 0), (12, -9, 0),
                (12, -8, 1), (12, -7, 2), (12, -6, 3), (12, -5, 4));
            AssertThat(npc.X).IsEqual(231);
            AssertThat((int)host.Main.WorldCompositor!.Palette.ActivePalette[0].G).IsEqual(30);
        }, (0x0024, """{"op":"setAutoEntry","eventObjectId":2,"entry":5}"""),
           (0x007F, """{"op":"moveViewport","xOffset":4,"yOffset":0,"frames":3}"""),
           (0x0093, """{"op":"sceneFade","step":16}"""),
           (0x004D, """{"op":"waitForAnyKey"}"""),
           (0x007D, """{"op":"moveObject","eventObjectId":2,"xOffset":1,"yOffset":0}"""),
           (0x0003, """{"op":"goto","to":"L0005","limit":0}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_fade_to_red_finishes_once_before_the_next_instruction()
    {
        await RunVisualTrigger(async host =>
        {
            var world = host.Main.Dynamic!.World;
            var canvas = world.CutsceneCanvas;
            canvas.Clear(0x4F);
            canvas.Backup();
            var screen = host.Main.WorldCompositor!;
            var textWhite = screen.Palette.ActivePalette[0x4F];
            await host.Wait(() => host.Main.ActiveWorldTransition is { CurrentStep: > 0 });
            AssertThat((int)canvas.Pixels[0]).IsEqual(0x4E);
            AssertThat((int)canvas.Pixels[^1]).IsEqual(0x4E);
            AssertThat((int)canvas.BackupPixels[0]).IsEqual(0x4F);
            var red = host.Main.ActiveWorldTransition!;
            AssertThat(red.IsCompleted).IsFalse();
            AssertThat(host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind).IsEqual("fadeToRed");
            AssertThat(world.NightPalette).IsFalse();
            await host.Wait(() => red.CurrentStep >= 16);
            AssertThat(world.NightPalette).IsFalse();
            AssertThat(host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind).IsEqual("fadeToRed");
            await host.Wait(() => world.NightPalette);
            AssertThat(red.CurrentStep).IsEqual(32);
            AssertThat(screen.Palette.ActivePalette[0x4F]).IsEqual(textWhite);
            AssertThat((int)screen.Palette.ActivePalette[0x4E].G).IsEqual(0);
            AssertThat(ReferenceEquals(red, host.Main.ActiveWorldTransition)).IsTrue();
            AssertThat(host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind).IsEqual("waitForAnyKey");
        }, (0x004F, """{"op":"fadeToRed"}"""),
           (0x0054, """{"op":"useNightPalette"}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_fade_to_scene_replaces_an_older_backup_once_before_fading()
    {
        const string redraw = """{"op":"redraw","delayUnits":1,"updateGestures":0}""";
        await RunVisualTrigger(async host =>
        {
            var compositor = host.Main.WorldCompositor!;
            int initial = compositor.BackupCount;
            await host.Wait(() => compositor.BackupCount > initial);
            AssertThat(DrawnParty(host).Single()).IsEqual(1);
            await host.Wait(() => DrawnParty(host).Single() == 22);
            AssertThat(compositor.BackupCount).IsEqual(initial + 1);

            await host.Wait(() => host.Main.ActiveWorldTransition is not null);
            AssertThat(host.Main.Dynamic!.Trigger!.PendingTransition!.Kind).IsEqual("fadeToScene");
            AssertThat(compositor.BackupCount).IsEqual(initial + 2);
            await host.Wait(() => compositor.FadeStep > 0);
            AssertThat(compositor.BackupCount).IsEqual(initial + 2);
        }, (0x00A6, """{"op":"backupScreen"}"""),
           (0x0005, redraw),
           (0x0065, """{"op":"setPlayerSprite","playerRole":0,"spriteNum":22,"reload":1}"""),
           (0x0005, redraw),
           (0x009B, """{"op":"fadeToScene"}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_enabled_wait_reveals_the_new_scene_before_the_player_advances()
    {
        await RunVisualTrigger(async host =>
        {
            await host.Wait(() => host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind == "waitForAnyKey");
            AssertThat(host.Main.ActiveScene!.SceneId).IsEqual(3);
            AssertThat(host.Main.Dynamic!.World.NeedToFadeIn).IsFalse();
            AssertThat(host.Main.ActiveWorldTransition is { Spec.Kind: ScreenTransitionKind.FadeIn }).IsTrue();
            await host.Wait(() => host.Main.ActiveWorldTransition is null, 600);
            AssertThat((int)host.Main.WorldCompositor!.Palette.ActivePalette[0].G).IsEqual(40);
            AssertThat(host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind).IsEqual("waitForAnyKey");
        }, (0x0050, """{"op":"fadeOut","delay":1}"""),
           (0x0059, """{"op":"changeScene","sceneId":3}"""),
           (0x0009, """{"op":"waitUpdate","frames":1,"runTriggers":1,"updateGestures":0}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_enabled_wait_enters_the_new_scene_then_runs_touch_and_auto_before_resuming()
    {
        await RunVisualTrigger(async host =>
        {
            await host.Wait(() => host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind == "waitForAnyKey");
            var world = host.Main.Dynamic!.World;
            AssertThat(host.Main.ActiveScene!.SceneId).IsEqual(3);
            AssertThat(world.EnteringScene).IsFalse();
            AssertThat(world.CurrentScene!.OnEnter).IsEqual(10);
            var npc = world.Objects.Single();
            AssertThat((npc.Id, npc.TriggerEntry, npc.AutoEntry, npc.X)).IsEqual((4, 14, 15, 145));
            AssertThat(host.Main.WorldRenderPlan!.LeaderFrameIndex).IsEqual(7);
            AssertThat(host.Main.ActiveWorldTriggerScript!.Caller).IsEqual(1);
        }, (0x006D, """{"op":"setSceneScripts","sceneId":3,"onEnter":7,"onTeleport":0}"""),
           (0x0059, """{"op":"changeScene","sceneId":3}"""),
           (0x0015, """{"op":"setPartyFacing","direction":0,"gesture":9,"memberIndex":0}"""),
           (0x0009, """{"op":"waitUpdate","frames":1,"runTriggers":1,"updateGestures":1}"""),
           (0x004D, """{"op":"waitForAnyKey"}"""),
           (0, """{"op":"end","mode":"keep"}"""),
           (0x0040, """{"op":"setTriggerMode","eventObjectId":4,"mode":6}"""),
           (0x0025, """{"op":"setTriggerEntry","eventObjectId":4,"entry":11}"""),
           (1, """{"op":"end","mode":"advance"}"""),
           (0, """{"op":"end","mode":"keep"}"""),
           (0x0015, """{"op":"setPartyFacing","direction":0,"gesture":7,"memberIndex":0}"""),
           (0x0024, """{"op":"setAutoEntry","eventObjectId":4,"entry":14}"""),
           (1, """{"op":"end","mode":"advance"}"""),
           (0x007D, """{"op":"moveObject","eventObjectId":4,"xOffset":1,"yOffset":0}"""),
           (0, """{"op":"end","mode":"keep"}"""));
    }

    [TestCase(Timeout = 60000)]
    public async Task Trigger_change_scene_checks_the_new_object_window_before_the_host_switches()
    {
        await RunVisualTrigger(async host =>
        {
            await host.Wait(() => host.Main.Dynamic!.Trigger?.PendingTransition?.Kind == "waitForAnyKey");
            var world = host.Main.Dynamic!.World;
            AssertThat(host.Main.ActiveScene!.SceneId).IsEqual(1);
            AssertThat(world.EffectiveSceneId).IsEqual(3);
            // Both objects are directly in front of the leader. Only scene 3's object can match.
            AssertThat(world.AllObjects.Single(o => o.Id == 1).TriggerMode).IsEqual(1);
            AssertThat(world.AllObjects.Single(o => o.Id == 4).TriggerMode).IsEqual(6);
            AssertThat(world.AllObjects.Single(o => o.Id == 2).State).IsEqual(2);
            AssertThat(world.AllObjects.Single(o => o.Id == 3).State).IsEqual(0);
        }, (0x0059, """{"op":"changeScene","sceneId":3}"""),
           (0x0081, """{"op":"notFacingObjectJump","eventObjectId":1,"zoneUnits":1,"to":"L0004"}"""),
           (0x0049, """{"op":"setState","eventObjectId":2,"state":0}"""),
           (0x0081, """{"op":"notFacingObjectJump","eventObjectId":4,"zoneUnits":1,"to":"L0006"}"""),
           (0x0049, """{"op":"setState","eventObjectId":3,"state":0}"""));
    }

    private static int[] DrawnParty(WorldHost host) => host.Main.WorldRenderPlan!.Commands
        .Where(c => c.Source == SceneDrawSource.Leader).Select(c => c.ResourceId).ToArray();

    private static async Task RunVisualTrigger(Func<WorldHost, Task> verify, params (int Opcode, string Body)[] script)
    {
        var commands = new JsonArray();
        void Add(int opcode, string body, bool last = false)
        {
            int index = commands.Count;
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{index:D4}";
            node["next"] = last ? null : $"L{index + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""");
            commands.Add(node);
        }
        Add(0, """{"op":"end","mode":"keep"}""");
        foreach (var (opcode, body) in script) Add(opcode, body);
        Add(0x004D, """{"op":"waitForAnyKey"}""");
        Add(0, """{"op":"end","mode":"keep"}""", last: true);

        using var fixture = new SyntheticNativeWorldFixture(
            scene1OnEnter: 0, scene1OnTeleport: 0, scene2OnEnter: 0, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0, obj1Trigger: 1, obj4Trigger: 0,
            commandsJson: commands.ToJsonString());
        string saveRoot = "user://world-visual-trigger-" + Guid.NewGuid().ToString("N");
        try
        {
            using var host = new WorldHost(GameSceneConfiguration.Create(assetRootUri: fixture.AssetRootUri,
                titleMenu: false, language: "en", saveDirectory: saveRoot, battleSeed: 1));
            await host.Wait(() => host.Updates > 1 && !host.Main.Dynamic!.World.EnteringScene);
            host.Tap(Key.Enter);
            await verify(host);
            host.AssertHealthy();
        }
        finally { CleanupNamespace(saveRoot); }
    }

    private static async Task SaveSlotViaMenu(WorldHost host, int slot)
    {
        var menu = host.Main.Menu!;
        host.Tap(Key.Escape);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.MainMenu);
        await OpenSystemItems(host, menu);
        // SystemItems: 0=Save, 1=Load
        if (menu.SelectedSystemItem != 0)
        {
            host.Tap(Key.Up);
            await host.Wait(() => menu.SelectedSystemItem == 0);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemMenu && menu.SystemIntent == ExplorationSystemIntent.Save);
        while (menu.SelectedSaveSlot < slot)
        {
            int cur = menu.SelectedSaveSlot;
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedSaveSlot > cur);
        }
        while (menu.SelectedSaveSlot > slot)
        {
            int cur = menu.SelectedSaveSlot;
            host.Tap(Key.Up);
            await host.Wait(() => menu.SelectedSaveSlot < cur);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.CurrentRecoverySlot == slot && menu.PendingSave is null);
        // CompleteSave returns to slot browsing; cancel back to Closed exploration.
        while (menu.Mode != ExplorationMenuMode.Closed)
        {
            var prev = menu.Mode;
            host.Tap(Key.Escape);
            await host.Wait(() => menu.Mode != prev);
        }
    }

    private static async Task OpenSystemItems(WorldHost host, ExplorationMenuSession menu)
    {
        // System follows the optional equipment, items and magic entries. Up wraps from Status.
        if (menu.Entries[menu.SelectedEntry].Page != ExplorationMenuPage.System)
        {
            host.Tap(Key.Up);
            await host.Wait(() => menu.Entries[menu.SelectedEntry].Page == ExplorationMenuPage.System);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemItems);
    }

    private static async Task LoadSlotViaMenu(WorldHost host, int slot)
    {
        var menu = host.Main.Menu!;
        host.Tap(Key.Escape);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.MainMenu);
        await OpenSystemItems(host, menu);
        if (menu.SelectedSystemItem != 1)
        {
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedSystemItem == 1);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemMenu && menu.SystemIntent == ExplorationSystemIntent.Load);
        while (menu.SelectedSaveSlot < slot)
        {
            int cur = menu.SelectedSaveSlot;
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedSaveSlot > cur);
        }
        while (menu.SelectedSaveSlot > slot)
        {
            int cur = menu.SelectedSaveSlot;
            host.Tap(Key.Up);
            await host.Wait(() => menu.SelectedSaveSlot < cur);
        }
        host.Tap(Key.Enter);
    }

    private static string BuildFullLoopCommandsJson()
    {
        var cmds = new JsonArray();
        void Add(int index, int opcode, string body, int total)
        {
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{index:D4}";
            node["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
            cmds.Add(node);
        }
        const int total = 18;
        Add(0, 0x0000, """{"op":"end","mode":"keep"}""", total);
        // Scene 1 onEnter (L0001..L0003)
        Add(1, 0x0075, """{"op":"setParty","roleId0":1,"roleId1":2,"roleId2":0}""", total);
        Add(2, 0x0098, """{"op":"setFollower","spriteNum0":20,"spriteNum1":0}""", total);
        Add(3, 0x0000, """{"op":"end","mode":"keep"}""", total);
        // Obj 1 trigger (L0004..L0008): 0x000A confirm -> Yes: changeScene 2, No: hide obj 2
        Add(4, 0x000A, """{"op":"confirmNoJump","to":"L0007"}""", total);
        Add(5, 0x0059, """{"op":"changeScene","sceneId":2}""", total);
        Add(6, 0x0000, """{"op":"end","mode":"keep"}""", total);
        Add(7, 0x0049, """{"op":"setState","eventObjectId":2,"state":0}""", total);
        Add(8, 0x0000, """{"op":"end","mode":"keep"}""", total);
        // Scene 2 onEnter (L0009..L0011): cross-scene mutate Obj 1 + chained changeScene 3
        Add(9, 0x007D, """{"op":"moveObject","eventObjectId":1,"xOffset":16,"yOffset":0}""", total);
        Add(10, 0x0059, """{"op":"changeScene","sceneId":3}""", total);
        Add(11, 0x0000, """{"op":"end","mode":"keep"}""", total);
        // Scene 3 onEnter (L0012..L0013): 0x0099 hot map reload -> map 1
        Add(12, 0x0099, """{"op":"changeSceneMap","sceneId":65535,"mapNum":1}""", total);
        Add(13, 0x0000, """{"op":"end","mode":"keep"}""", total);
        // Scene 3 onTeleport (L0014..L0015): changeScene 1
        Add(14, 0x0059, """{"op":"changeScene","sceneId":1}""", total);
        Add(15, 0x0000, """{"op":"end","mode":"keep"}""", total);
        // Obj 4 trigger in Scene 3 (L0016..L0017): 0x0038 teleportParty
        Add(16, 0x0038, """{"op":"teleportParty","to":"L0017"}""", total);
        Add(17, 0x0000, """{"op":"end","mode":"keep"}""", total);
        return cmds.ToJsonString();
    }

    private static string BuildSaveLoadCommandsJson()
    {
        var cmds = new JsonArray();
        void Add(int index, int opcode, string body, int total)
        {
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{index:D4}";
            node["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
            cmds.Add(node);
        }
        const int total = 8;
        Add(0, 0x0000, """{"op":"end","mode":"keep"}""", total);
        Add(1, 0x007D, """{"op":"moveObject","eventObjectId":1,"xOffset":32,"yOffset":0}""", total);
        Add(2, 0x0098, """{"op":"setFollower","spriteNum0":0,"spriteNum1":21}""", total);
        Add(3, 0x0059, """{"op":"changeScene","sceneId":3}""", total);
        Add(4, 0x0000, """{"op":"end","mode":"keep"}""", total);
        Add(5, 0x0098, """{"op":"setFollower","spriteNum0":0,"spriteNum1":0}""", total);
        Add(6, 0x0059, """{"op":"changeScene","sceneId":1}""", total);
        Add(7, 0x0000, """{"op":"end","mode":"keep"}""", total);
        return cmds.ToJsonString();
    }

    private static void CleanupNamespace(string saveRoot)
    {
        string path = ProjectSettings.GlobalizePath(saveRoot);
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    internal sealed class WorldHost : IDisposable
    {
        internal Main Main { get; } = new();
        private readonly ISceneRunner runner;
        internal int Updates { get; private set; }
        private string? failure;

        internal WorldHost(GameSceneConfiguration selection)
        {
            Main.Configure(selection);
            Main.Failed += OnFailed;
            Main.UpdateCompleted += OnUpdateCompleted;
            var container = new Node();
            container.AddChild(Main);
            runner = ISceneRunner.Load(container, autoFree: true);
        }

        private void OnFailed(string msg) => failure ??= msg;
        private void OnUpdateCompleted() => Updates++;

        internal void AssertHealthy()
        {
            if (failure is not null || Main.Failure is not null)
                throw new InvalidOperationException($"Unexpected Main failure: {failure ?? Main.Failure}");
        }

        internal void Tap(Key key)
        {
            runner.SimulateKeyPress(key);
            runner.SimulateKeyRelease(key);
        }

        internal void Hold(Key key) => runner.SimulateKeyPress(key);
        internal void Release(Key key) => runner.SimulateKeyRelease(key);

        internal async Task Wait(Func<bool> condition, int maxFrames = 240)
        {
            int observed = Updates;
            bool matched = false;
            void Sample()
            {
                if (condition()) matched = true;
            }
            Main.UpdateCompleted += Sample;
            try
            {
                for (int i = 0; i < maxFrames; i++)
                {
                    AssertHealthy();
                    if (matched || (Updates > observed && condition())) return;
                    await runner.AwaitIdleFrame();
                }
                AssertHealthy();
                if (matched || (Updates > observed && condition())) return;
            }
            finally
            {
                Main.UpdateCompleted -= Sample;
            }
            throw new TimeoutException($"Condition was not reached within {maxFrames} frames (scene={Main.Dynamic?.World.SceneId}, updates={Updates}).");
        }

        public void Dispose()
        {
            Main.Failed -= OnFailed;
            Main.UpdateCompleted -= OnUpdateCompleted;
            runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(Main)).IsFalse();
        }
    }

    /// <summary>Creates a GUID-isolated synthetic 3-scene native world under res://Assets/RuntimeTests/
    /// matching PrepareWorld's exact PalWorldManifest.res schema (zero MKF, zero offline JSON).</summary>
    internal sealed class SyntheticNativeWorldFixture : IDisposable
    {
        private const string FakeSha = "1111111111111111111111111111111111111111111111111111111111111111";
        public string AssetRootUri { get; } = "res://Assets/RuntimeTests/World-" + Guid.NewGuid().ToString("N");
        public string RootUri => AssetRootUri + "/World";
        public string ManifestUri => RootUri + "/WorldManifest.res";
        private readonly Action<Resource, string>? onSaved;

        public SyntheticNativeWorldFixture(
            int scene1OnEnter, int scene1OnTeleport,
            int scene2OnEnter, int scene2OnTeleport,
            int scene3OnEnter, int scene3OnTeleport,
            int obj1Trigger, int obj4Trigger,
            string commandsJson,
            int[]? role0StartingEquipment = null,
            Action<Resource, string>? onSaved = null)
        {
            this.onSaved = onSaved;
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));

            // 1. Palettes (day + night)
            byte[] dayRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)((i * 3) & 255), (byte)40, (byte)80 }).ToArray();
            byte[] nightRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)((i * 2) & 255), (byte)15, (byte)40 }).ToArray();
            var palDay = Save(new PalPalette { PaletteId = 0, Lighting = "day", SelectedLighting = "day", Rgb = dayRgb }, "Palettes/Palette-0.res");
            Save(new PalPalette { PaletteId = 0, Lighting = "night", SelectedLighting = "night", Rgb = nightRgb }, "Palettes/Palette-0-night.res");

            // 2. Maps 1 and 2
            var map1 = SaveMap(1);
            var map2 = SaveMap(2);

            // 3. Party 1..6, NPCs 10..12, followers 20..21; overrides 22..23 are not initially resident.
            int[] allSpriteIds = [1, 2, 3, 4, 5, 6, 10, 11, 12, 20, 21, 22, 23];
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in allSpriteIds)
            {
                string rel = $"Sprites/Sprite-{sid}.res";
                sprites[sid] = SaveSprite(sid, rel);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            // 4. GlobalEventObjects (4 objects across 3 scenes)
            // Obj 1 (Scene 1): at (144, 120) — directly in front of leader (160, 112) facing South (dir=0), TriggerMode=1 (Search)
            // Obj 2 (Scene 1): at (224, 160), State=2
            // Obj 3 (Scene 2): at (192, 144), State=1
            // Obj 4 (Scene 3): at (144, 120) — directly in front of leader (160, 112) facing South (dir=0), TriggerMode=1 (Search)
            var globalObjs = new[]
            {
                MakeGlobalObj(1, 144, 120, state: 1, triggerMode: 1, triggerEntry: obj1Trigger, spriteId: 10),
                MakeGlobalObj(2, 224, 160, state: 2, triggerMode: 1, triggerEntry: 0, spriteId: 11),
                MakeGlobalObj(3, 192, 144, state: 1, triggerMode: 1, triggerEntry: 0, spriteId: 10),
                MakeGlobalObj(4, 144, 120, state: 1, triggerMode: 1, triggerEntry: obj4Trigger, spriteId: 12),
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.res");

            // 5. EventArchive.res (native events, ZERO offline JSON)
            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive
            {
                FormatVersion = 1,
                SourceIdentity = FakeSha,
                InstructionCount = instructionCount,
                IndexText = indexText,
            };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.res");

            // 6. Scene-1.res, Scene-2.res, Scene-3.res
            SaveScene(1, map1, palDay, scene1OnEnter, scene1OnTeleport, 0, 2, [10, 11], sprites);
            SaveScene(2, map1, palDay, scene2OnEnter, scene2OnTeleport, 2, 3, [10], sprites);
            SaveScene(3, map2, palDay, scene3OnEnter, scene3OnTeleport, 3, 4, [12], sprites);

            // 7. WorldManifest.res
            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1,
                SceneId = 1,
                EnteringScene = true,
                PartyOffsetX = 160,
                PartyOffsetY = 112,
                PartyRoleIds = [0],
            };
            for (int r = 0; r < 6; r++)
            {
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r,
                    SpriteNum = r + 1,
                    Level = r + 1,
                    MaxHp = 100 + r * 10,
                    Hp = 100 + r * 10,
                    MaxMp = 50 + r * 5,
                    Mp = 50 + r * 5,
                    Equipment = r == 0 && role0StartingEquipment is not null ? role0StartingEquipment : new int[6],
                    AttackStrength = 20 + r,
                    MagicStrength = 15 + r,
                    Defense = 10 + r,
                    Dexterity = 12 + r,
                    FleeRate = 10,
                    WalkFrames = 3,
                    Magic = [],
                });
            }

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1,
                BundleSha256 = FakeSha,
                ScenesSelection = "1,2,3",
                TotalSceneCount = 3,
                SelectedSceneIds = [1, 2, 3],
                DefaultPaletteId = 0,
                DefaultLighting = "day",
                SpriteUris = spriteUris,
                PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3],
                PartyRoleNameWords = [0, 0, 0, 0, 0, 0],
                FollowerSpriteIds = [20, 21],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.res",
                EventArchiveUri = RootUri + "/EventArchive.res",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.res";
            manifest.NightPaletteUris[0] = RootUri + "/Palettes/Palette-0-night.res";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.res", TilesResourceUri = RootUri + "/Tiles/Tiles-1.res" });
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 2, MapResourceUri = RootUri + "/Maps/Map-2.res", TilesResourceUri = RootUri + "/Tiles/Tiles-2.res" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = scene1OnTeleport, WEventObjectIndex = 0, NextEventObjectIndex = 2, Selected = true, SpriteIds = [10, 11], SceneResourceUri = RootUri + "/Scenes/Scene-1.res" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 2, MapId = 1, WScriptOnEnter = scene2OnEnter, WScriptOnTeleport = scene2OnTeleport, WEventObjectIndex = 2, NextEventObjectIndex = 3, Selected = true, SpriteIds = [10], SceneResourceUri = RootUri + "/Scenes/Scene-2.res" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 3, MapId = 2, WScriptOnEnter = scene3OnEnter, WScriptOnTeleport = scene3OnTeleport, WEventObjectIndex = 3, NextEventObjectIndex = 4, Selected = true, SpriteIds = [12], SceneResourceUri = RootUri + "/Scenes/Scene-3.res" });
            Save(manifest, "WorldManifest.res");
            Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.EnsureMissingDomains(AssetRootUri);
        }

        private PalMap SaveMap(int mapId)
        {
            var tiles = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
            {
                var img = Image.CreateEmpty(32, 15, false, Image.Format.Rgba8);
                img.Fill(new Color(mapId == 1 ? 0.2f : 0.6f, 0.3f, 0.4f, 1f));
                tiles.Frames.Add(new PalFrame
                {
                    Index = f, Width = 32, Height = 15,
                    Indices = new byte[32 * 15], Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            Save(tiles, $"Tiles/Tiles-{mapId}.res");
            const int cells = 16384;
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2,
                DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                Tiles = tiles,
                RawCells = new int[cells],
            };
            return Save(map, $"Maps/Map-{mapId}.res");
        }

        private PalSprite SaveSprite(int spriteId, string rel)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color((spriteId * 17 % 255) / 255f, 0.5f, 0.5f, 1f));
                sprite.Frames.Add(new PalFrame
                {
                    Index = f, SourceOffset = f * 16, Width = 16, Height = 24,
                    Indices = new byte[16 * 24], Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            return Save(sprite, rel);
        }

        private void SaveScene(int sceneId, PalMap map, PalPalette palette, int onEnter, int onTeleport,
            int start, int end, int[] spriteIds, Dictionary<int, PalSprite> sprites)
        {
            var data = new PalSceneData
            {
                SceneId = sceneId, MapId = map.MapId,
                WScriptOnEnter = onEnter, WScriptOnTeleport = onTeleport,
                WEventObjectIndex = start, NextEventObjectIndex = end,
                BundleSha256 = FakeSha, SpriteIds = spriteIds,
                Map = map, Palette = palette,
            };
            foreach (int sid in spriteIds) data.Sprites.Add(sprites[sid]);
            Save(data, $"Scenes/Scene-{sceneId}.res");
        }

        private static PalGlobalEventObject MakeGlobalObj(int id, int x, int y, int state, int triggerMode, int triggerEntry, int spriteId) =>
            new()
            {
                OwnerId = id, X = x, Y = y, State = state, TriggerMode = triggerMode,
                TriggerEntry = triggerEntry, SpriteId = spriteId, SpriteFrames = 1, Direction = 0, CurrentFrame = 0,
            };

        private T Save<T>(T resource, string rel) where T : Resource
        {
            string uri = RootUri + "/" + rel;
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var err = ResourceSaver.Save(resource, uri, ResourceSaver.SaverFlags.Compress);
            if (err != Error.Ok) throw new InvalidOperationException($"Failed to save {uri}: {err}");
            resource.SetPathCache(uri);
            onSaved?.Invoke(resource, uri);
            return resource;
        }

        public void Dispose()
        {
            string full = ProjectSettings.GlobalizePath(AssetRootUri);
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
