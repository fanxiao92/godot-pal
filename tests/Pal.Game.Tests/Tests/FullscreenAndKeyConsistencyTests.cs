using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using FileAccess = Godot.FileAccess;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Cutscene;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-A12 (#340) integration tests verifying F11 borderless fullscreen toggle/persistence,
/// headless window-manager guard, Alt kKeyMenu preservation, and all-flow key consistency:
/// - ItemScript dialogue confirm is not swallowed by Main._Input
/// - 0x0037 in-game RNG cutscene intercepts gameplay keys and skips cleanly on confirm/cancel
/// - WorldLoadFailureTerminal dismisses on LeftCtrl (and ignores RightCtrl)
/// - Mode switches clear held exploration directional keys (zero sticky walk)
/// - Title Menu, Exploration Menu, and Battle Target/Magic Selection respond consistently to Arrows + WASD.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class FullscreenAndKeyConsistencyTests
{
    [TestCase(Timeout = 60000)]
    public async Task F11_toggles_fullscreen_persists_across_restart_and_Alt_preserves_menu_key()
    {
        const string minimalCmds = """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""";
        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(0, 0, 0, 0, 0, 0, 0, 0, minimalCmds);
        string runId = Guid.NewGuid().ToString("N");
        string saveRoot = "user://m10-a12-f11-saves-" + runId;
        string settingsDir = "user://m10-a12-f11-settings-" + runId;
        string settingsPath = settingsDir + "/settings.json";

        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            settingsPath: settingsPath,
            battleSeed: 1);

        try
        {
            // Session 1: F11 toggles fullscreen on, persists to settings.json, and Alt still opens/cancels Menu
            using (var host = new MultiSceneWorldHostTests.WorldHost(selection))
            {
                await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }
                && !host.Main.Dynamic.World.EnteringScene);
                AssertThat(host.Main.Fullscreen).IsFalse();
                AssertThat(host.Main.DesktopSettings.Fullscreen).IsFalse();

                // F11 toggles fullscreen on (safe headless no-op on DisplayServer)
                host.Tap(Key.F11);
                await host.Wait(() => host.Main.Fullscreen);
                AssertThat(host.Main.DesktopSettings.Fullscreen).IsTrue();
                host.AssertHealthy();

                var storage = new DesktopSettingsStorage(settingsPath);
                AssertThat(storage.Load().Fullscreen).IsTrue();

                // Key.Alt must remain original kKeyMenu (opens and cancels menu)
                host.Tap(Key.Alt);
                await host.Wait(() => host.Main.Menu is { Mode: ExplorationMenuMode.MainMenu });
                host.Tap(Key.Alt);
                await host.Wait(() => host.Main.Menu is { Mode: ExplorationMenuMode.Closed });
                host.AssertHealthy();
            }

            // Session 2: fresh Main restores persisted Fullscreen=true on startup, and F11 toggles it back off
            using (var restarted = new MultiSceneWorldHostTests.WorldHost(selection))
            {
                await restarted.Wait(() => restarted.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
                AssertThat(restarted.Main.Fullscreen).IsTrue();
                AssertThat(restarted.Main.DesktopSettings.Fullscreen).IsTrue();

                restarted.Tap(Key.F11);
                await restarted.Wait(() => !restarted.Main.Fullscreen);
                AssertThat(restarted.Main.DesktopSettings.Fullscreen).IsFalse();
                restarted.AssertHealthy();

                var storage = new DesktopSettingsStorage(settingsPath);
                AssertThat(storage.Load().Fullscreen).IsFalse();
            }
        }
        finally
        {
            CleanupUserDirectory(settingsDir);
            CleanupUserDirectory(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task ItemScript_dialogue_confirm_reaches_PalDialogueDisplay_without_being_swallowed()
    {
        // L0001: addItem(151, 2) -> L0002: end (triggered by obj1 search to seed bag)
        // L0003: showMessage(1) -> L0004: end (item 151 onUse script)
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":151,"count":2,"next":"L0002","source":{"index":1,"opcode":31,"operands":[151,2,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0004","source":{"index":3,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new SyntheticKeyConsistencyFixture(obj1Trigger: 0, commandsJson: commandsJson, item151OnUseEntry: 3, scene1OnEnter: 1);
        string saveRoot = "user://m10-a12-item-dlg-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring, Trigger: null, PendingTrigger: null }
                && !host.Main.Dynamic.World.EnteringScene);

            // Open Menu -> Items -> select item 151 -> confirm target -> enters ItemScript with dialogue
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu is { Mode: ExplorationMenuMode.MainMenu });
            int itemsEntry = host.Main.Menu!.Entries.ToList().FindIndex(e => e.Page == ExplorationMenuPage.Items);
            AssertThat(itemsEntry).IsGreaterEqual(0);
            while (host.Main.Menu!.SelectedEntry != itemsEntry)
            {
                int prev = host.Main.Menu.SelectedEntry;
                host.Tap(Key.Down);
                await host.Wait(() => host.Main.Menu.SelectedEntry != prev);
            }
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Items);
            AssertThat(host.Main.Menu!.ItemsView().Any(r => r.ObjectId == 151)).IsTrue();
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.ItemTargets);
            host.Tap(Key.Enter);

            // Wait until ItemScript dialogue reaches WaitingForAdvance
            await host.Wait(() =>
                host.Main.Menu!.Mode == ExplorationMenuMode.ItemScript
                && host.Main.Display?.Current is { Phase: DialogueDisplayPhase.WaitingForAdvance },
                maxFrames: 600);

            // Confirm key must NOT be swallowed by Main._Input; PalDialogueDisplay must receive it and finish
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.ItemTargets, maxFrames: 300);
            host.AssertHealthy();
        }
        finally
        {
            CleanupUserDirectory(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Rng_0x0037_cutscene_intercepts_gameplay_keys_and_skips_cleanly_on_confirm_or_cancel()
    {
        // L0001: setPlayingRng(1) -> playRng(start=0, end=0, speed=1) -> setState(obj=2, state=9) -> end
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setPlayingRng","rngId":1,"next":"L0002","source":{"index":1,"opcode":54,"operands":[1,0,0]}},
              {"label":"L0002","op":"playRng","startFrame":0,"endFrame":0,"speed":1,"next":"L0003","source":{"index":2,"opcode":55,"operands":[0,0,1]}},
              {"label":"L0003","op":"setState","eventObjectId":2,"state":9,"next":"L0004","source":{"index":3,"opcode":73,"operands":[2,9,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new SyntheticKeyConsistencyFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a12-rng-skip-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }
                && !host.Main.Dynamic.World.EnteringScene);
            short startX = host.Main.Exploration!.Leader.X;
            short startY = host.Main.Exploration.Leader.Y;

            // Trigger Object 1 -> enters slow 10-frame 0x0037 RNG cutscene
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldCutscenePlayer is { IsRngPlaying: true });

            // Gameplay direction key during RNG must be intercepted and must not move leader or open menu
            host.Hold(Key.Right);
            int beforeUpdates = host.Updates;
            await host.Wait(() => host.Updates >= beforeUpdates + 6);
            host.Release(Key.Right);
            AssertThat(host.Main.WorldCutscenePlayer!.IsRngPlaying).IsTrue();
            AssertThat(host.Main.Exploration.Leader.X).IsEqual(startX);
            AssertThat(host.Main.Exploration.Leader.Y).IsEqual(startY);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);

            // Pressing Cancel (Escape) skips the RNG cutscene cleanly and resumes post-RNG script -> exploration
            host.Tap(Key.Escape);
            await host.Wait(() =>
                !host.Main.WorldCutscenePlayer.IsRngPlaying
                && host.Main.Dynamic!.Trigger is null
                && host.Main.Dynamic.World.AllObjects.Single(o => o.Id == 2).State == 9);
            AssertThat(host.Main.WorldCutscenePlayer.IsOverlayVisible).IsFalse();
            AssertThat(host.Main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
            host.AssertHealthy();
        }
        finally
        {
            CleanupUserDirectory(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Load_failure_terminal_dismisses_on_LeftCtrl_and_ignores_RightCtrl()
    {
        const string minimalCmds = """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""";
        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(0, 0, 0, 0, 0, 0, 0, 0, minimalCmds);
        string saveRoot = "user://m10-a12-load-fail-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        // Seed corrupt save file in slot 1 to trigger WorldLoadFailureTerminal
        string slotPath = ProjectSettings.GlobalizePath(saveRoot + "/slot1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(slotPath)!);
        File.WriteAllText(slotPath, """{"schemaVersion":1,"legacy":true}""");

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }
                && !host.Main.Dynamic.World.EnteringScene);

            // Open Menu -> System (last entry) -> Load (index 1) -> Slot 1 -> Enter
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu is { Mode: ExplorationMenuMode.MainMenu });
            int sysEntry = host.Main.Menu!.Entries.Count - 1;
            while (host.Main.Menu.SelectedEntry != sysEntry)
            {
                int prev = host.Main.Menu.SelectedEntry;
                host.Tap(Key.Down);
                await host.Wait(() => host.Main.Menu.SelectedEntry != prev);
            }
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu.Mode == ExplorationMenuMode.SystemItems);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu.SelectedSystemItem == 1);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu.Mode == ExplorationMenuMode.SystemMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldLoadFailureTerminal);

            // RightCtrl must NOT dismiss the load-failure terminal
            PushKey(host.Main, Key.Ctrl, pressed: true, location: KeyLocation.Right);
            PushKey(host.Main, Key.Ctrl, pressed: false, location: KeyLocation.Right);
            int u = host.Updates;
            await host.Wait(() => host.Updates >= u + 5);
            AssertThat(host.Main.WorldLoadFailureTerminal).IsTrue();

            // LeftCtrl MUST dismiss the load-failure terminal cleanly
            PushKey(host.Main, Key.Ctrl, pressed: true, location: KeyLocation.Left);
            PushKey(host.Main, Key.Ctrl, pressed: false, location: KeyLocation.Left);
            await host.Wait(() => !host.Main.WorldLoadFailureTerminal);
            AssertThat(host.Main.WorldLoadFailure).IsNull();
            host.AssertHealthy();
        }
        finally
        {
            CleanupUserDirectory(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Mode_switch_releases_held_exploration_directions_preventing_sticky_walk()
    {
        const string minimalCmds = """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""";
        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(0, 0, 0, 0, 0, 0, 0, 0, minimalCmds);
        string saveRoot = "user://m10-a12-sticky-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }
                && !host.Main.Dynamic.World.EnteringScene);
            int initialX = host.Main.Exploration!.Leader.X;

            // Hold East (Right) until the leader actually moves
            host.Hold(Key.Right);
            await host.Wait(() => host.Main.Exploration!.Leader.X > initialX);

            // Switch mode to Menu WITHOUT releasing Key.Right
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu is { Mode: ExplorationMenuMode.MainMenu });

            // Close Menu back to exploration (still never having released Key.Right!)
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu is { Mode: ExplorationMenuMode.Closed });

            short xAfterClose = host.Main.Exploration!.Leader.X;
            short yAfterClose = host.Main.Exploration.Leader.Y;

            // Wait across several exploration ticks: leader must NOT keep walking (zero sticky walk)
            int u = host.Updates;
            await host.Wait(() => host.Updates >= u + 20);
            AssertThat(host.Main.Exploration.Leader.X).IsEqual(xAfterClose);
            AssertThat(host.Main.Exploration.Leader.Y).IsEqual(yAfterClose);
            host.Release(Key.Right);
            host.AssertHealthy();
        }
        finally
        {
            CleanupUserDirectory(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Title_menu_exploration_menu_and_battle_target_selection_support_arrows_and_WASD()
    {
        // L0001: startBattle team=1 (2 enemies!) -> end
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new SyntheticKeyConsistencyFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a12-wasd-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: true,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            // 1. Title Menu: advance intro -> MainMenu, verify Arrows + WASD all navigate consistently
            await host.Wait(() => host.Main.WorldTitleMenu is not null);
            while (host.Main.WorldTitleMenu!.Phase != TitleMenuPhase.MainMenu)
            {
                host.Tap(Key.Enter);
                int u = host.Updates;
                await host.Wait(() => host.Updates > u);
            }
            AssertThat(host.Main.WorldTitleMenu.SelectedOption).IsEqual(TitleMenuOption.NewGame);

            foreach (Key navKey in new[] { Key.Down, Key.Up, Key.S, Key.W, Key.Right, Key.Left, Key.D, Key.A })
            {
                TitleMenuOption before = host.Main.WorldTitleMenu.SelectedOption;
                host.Tap(navKey);
                await host.Wait(() => host.Main.WorldTitleMenu.SelectedOption != before);
            }
            AssertThat(host.Main.WorldTitleMenu.SelectedOption).IsEqual(TitleMenuOption.NewGame);

            // Start New Game into exploration
            host.Tap(Key.Enter);
            await host.Wait(() =>
                host.Main.WorldTitleMenu.Phase == TitleMenuPhase.Playing
                && host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

            // 2. Exploration Menu: verify Arrows + WASD all navigate MainMenu entries consistently
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu is { Mode: ExplorationMenuMode.MainMenu });
            AssertThat(host.Main.Menu!.SelectedEntry).IsEqual(0);

            host.Tap(Key.S);
            await host.Wait(() => host.Main.Menu.SelectedEntry == 1);
            host.Tap(Key.D);
            await host.Wait(() => host.Main.Menu.SelectedEntry == 2);
            host.Tap(Key.A);
            await host.Wait(() => host.Main.Menu.SelectedEntry == 1);
            host.Tap(Key.W);
            await host.Wait(() => host.Main.Menu.SelectedEntry == 0);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu.SelectedEntry == 1);
            host.Tap(Key.Right);
            await host.Wait(() => host.Main.Menu.SelectedEntry == 2);
            host.Tap(Key.Left);
            await host.Wait(() => host.Main.Menu.SelectedEntry == 1);
            host.Tap(Key.Up);
            await host.Wait(() => host.Main.Menu.SelectedEntry == 0);

            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu.Mode == ExplorationMenuMode.Closed);

            // 3. Battle TargetMenu & MagicMenu (#666): arrows (↑↓←→) cycle targets/spells; WASD does not navigate in battle.
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            // Attack -> TargetMenu (2 alive enemies: slots 0 and 1)
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            AssertThat(host.Main.WorldBattleSelectedTargetSlot).IsEqual(0);
            AssertThat(host.Main.WorldBattleView!.HudLayer!.TextBuffer.DrawnGlyphCount).IsEqual("目标:1/2".Length);

            foreach (Key navKey in new[] { Key.Right, Key.Left, Key.Down, Key.Up })
            {
                int before = host.Main.WorldBattleSelectedTargetSlot;
                host.Tap(navKey);
                await host.Wait(() => host.Main.WorldBattleSelectedTargetSlot != before);
            }
            AssertThat(host.Main.WorldBattleSelectedTargetSlot).IsEqual(0);
            foreach (Key nonNavKey in new[] { Key.W, Key.A, Key.S, Key.D })
            {
                int beforeUpdates = host.Updates;
                host.Tap(nonNavKey);
                await host.Wait(() => host.Updates > beforeUpdates);
                AssertThat(host.Main.WorldBattleSelectedTargetSlot).IsEqual(0);
            }

            // Cancel back to AttackMenu -> M -> MagicMenu (2 spells: indices 0 and 1)
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.M);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            AssertThat(host.Main.WorldBattleMagicChoices.Count).IsEqual(2);
            AssertThat(host.Main.WorldBattleSelectedMagicIndex).IsEqual(0);

            foreach (Key navKey in new[] { Key.Down, Key.Up, Key.Right, Key.Left })
            {
                int before = host.Main.WorldBattleSelectedMagicIndex;
                host.Tap(navKey);
                await host.Wait(() => host.Main.WorldBattleSelectedMagicIndex != before);
            }
            AssertThat(host.Main.WorldBattleSelectedMagicIndex).IsEqual(0);
            foreach (Key nonNavKey in new[] { Key.W, Key.A, Key.S, Key.D })
            {
                int beforeUpdates = host.Updates;
                host.Tap(nonNavKey);
                await host.Wait(() => host.Updates > beforeUpdates);
                AssertThat(host.Main.WorldBattleSelectedMagicIndex).IsEqual(0);
            }
            host.AssertHealthy();
        }
        finally
        {
            CleanupUserDirectory(saveRoot);
        }
    }

    private static void PushKey(Main main, Key key, bool pressed, bool echo = false, KeyLocation location = KeyLocation.Unspecified)
    {
        var input = new InputEventKey
        {
            Keycode = key,
            Pressed = pressed,
            Echo = echo,
            Location = location,
        };
        main.GetViewport().PushInput(input);
    }

    private static void CleanupUserDirectory(string userDir)
    {
        string globalPath = ProjectSettings.GlobalizePath(userDir);
        if (Directory.Exists(globalPath))
            Directory.Delete(globalPath, recursive: true);
    }

    private sealed class SyntheticKeyConsistencyFixture : IDisposable
    {
        private const string FakeSha = "4444444444444444444444444444444444444444444444444444444444444444";
        public string RootUri { get; } = "res://Assets/RuntimeTests/KeyConsistency-" + Guid.NewGuid().ToString("N");
        public string ManifestUri => RootUri + "/World/WorldManifest.tres";
        public string CampaignDataUri => RootUri + "/CampaignData/PalCampaignData.tres";
        public string DialogueDirUri => RootUri + "/Dialogue/Dialogue";
        public string CutsceneManifestUri => RootUri + "/Cutscenes/PalCutsceneManifest.tres";

        public SyntheticKeyConsistencyFixture(int obj1Trigger, string commandsJson, int item151OnUseEntry = 1, int scene1OnEnter = 0)
        {
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));

            byte[] dayRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)((i * 3) & 255), (byte)40, (byte)80 }).ToArray();
            var palDay = Save(new PalPalette { PaletteId = 0, Lighting = "day", SelectedLighting = "day", Rgb = dayRgb }, "Palettes/Palette-0.tres");
            Save(new PalPalette { PaletteId = 0, Lighting = "night", SelectedLighting = "night", Rgb = dayRgb }, "Palettes/Palette-0-night.tres");

            var map1 = SaveMap(1);
            int[] allSpriteIds = [1, 2, 3, 4, 5, 6, 10, 11];
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in allSpriteIds)
            {
                string rel = $"Sprites/Sprite-{sid}.tres";
                sprites[sid] = SaveSprite(sid, rel);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            var globalObjs = new[]
            {
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 2, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 },
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.tres");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive { FormatVersion = 1, SourceIdentity = FakeSha, InstructionCount = instructionCount, IndexText = indexText };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.tres");

            var scene1Data = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 2, BundleSha256 = FakeSha,
                SpriteIds = [10, 11], Map = map1, Palette = palDay,
            };
            scene1Data.Sprites.Add(sprites[10]);
            scene1Data.Sprites.Add(sprites[11]);
            Save(scene1Data, "Scenes/Scene-1.tres");

            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1, SceneId = 1, EnteringScene = true,
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = [0],
            };
            for (int r = 0; r < 6; r++)
            {
                int[] learned = new int[32];
                learned[0] = 201;
                learned[1] = 202;
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, SpriteNum = r + 1, Level = 1,
                    MaxHp = 150, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6],
                    AttackStrength = 100, MagicStrength = 60, Defense = 50, Dexterity = 80, FleeRate = 99,
                    WalkFrames = 3, Magic = learned,
                });
            }

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1, BundleSha256 = FakeSha, ScenesSelection = "1",
                TotalSceneCount = 1, SelectedSceneIds = [1], DefaultPaletteId = 0, DefaultLighting = "day",
                SpriteUris = spriteUris, PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3], PartyRoleNameWords = [36, 36, 36, 36, 36, 36],
                FollowerSpriteIds = [],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.tres",
                EventArchiveUri = RootUri + "/EventArchive.tres",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.tres";
            manifest.NightPaletteUris[0] = RootUri + "/Palettes/Palette-0-night.tres";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.tres", TilesResourceUri = RootUri + "/Tiles/Tiles-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 2, Selected = true, SpriteIds = [10, 11], SceneResourceUri = RootUri + "/Scenes/Scene-1.tres" });
            Save(manifest, "World/WorldManifest.tres");

            // Campaign data: 2-enemy team 1, 2 offensive spells (201, 202), and item 151 (onUse = L0001)
            var campaign = new PalCampaignData
            {
                FormatVersion = 1, Profile = "faithful", ObjectVariant = "win95", SourceSha256 = FakeSha,
                LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
                EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
            };
            for (int r = 0; r < 6; r++)
            {
                int[] learned = new int[32];
                learned[0] = 201;
                learned[1] = 202;
                campaign.Roles.Add(new PalCampaignRole
                {
                    RoleId = r, BattleSprite = r, SpriteNum = r + 1, Level = 1,
                    MaxHp = 150, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], Magics = learned, ElementalResistance = [0, 0, 0, 0, 0],
                    PoisonResistance = 0,
                    AttackStrength = 100, MagicStrength = 60, Defense = 50, Dexterity = 80, FleeRate = 99,
                    WalkFrames = 3,
                });
            }
            campaign.Enemies.Add(new PalCampaignEnemy
            {
                EnemyId = 1, IdleFrames = 1, MagicFrames = 1, AttackFrames = 1,
                IdleAnimSpeed = 1, ActWaitFrames = 1, YPosOffset = 0,
                Health = 200, Exp = 10, Cash = 5, Level = 1,
                AttackStrength = 10, MagicStrength = 0, Defense = 10, Dexterity = 10, FleeRate = 0,
                ElementalResistance = [0, 0, 0, 0, 0], PhysicalResistance = 0, PoisonResistance = 0,
            });
            campaign.EnemyTeams.Add(new PalCampaignEnemyTeam
            {
                TeamId = 1,
                Enemies = [1, 1, -1, -1, -1],
            });
            campaign.Magics.Add(new PalCampaignMagic { MagicId = 1, CostMp = 10, BaseDamage = 50, Type = (int)BattleMagicType.Normal });
            campaign.Magics.Add(new PalCampaignMagic { MagicId = 2, CostMp = 12, BaseDamage = 60, Type = (int)BattleMagicType.Normal });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 151, View = "item", RawWords = [0, 10, item151OnUseEntry, 0, 0, 0, 0x0001] });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 201, View = "magic", RawWords = [1, 0, 0, 0, 0, 0, 0x0002 | 0x0008] });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 202, View = "magic", RawWords = [2, 0, 0, 0, 0, 0, 0x0002 | 0x0008] });
            campaign.WordsZhHans[36] = "李逍遥";
            campaign.WordsZhHans[151] = "止血草";
            campaign.WordsZhHans[201] = "御剑术";
            campaign.WordsZhHans[202] = "天剑";
            Save(campaign, "CampaignData/PalCampaignData.tres");

            // Synthetic dialogue directory (for ItemScript showMessage 1)
            string glyphSource = string.Concat(
                "0123456789:/ *X",
                "状态装备物品仙术系统进度读取等级体力真气经验武术灵力防御身法吉运金钱一二三四五",
                "头戴身穿披挂手持脚穿佩戴是否持有价格使用止血草李逍遥御剑术天剑测试对话目标",
                "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
            var font = new PalDialogueFont { SourceIdentity = "m10-a12-synthetic-font" };
            var seenRunes = new HashSet<int>();
            foreach (Rune rune in glyphSource.EnumerateRunes())
            {
                if (!seenRunes.Add(rune.Value)) continue;
                font.Glyphs.Add(new PalDialogueGlyph { Codepoint = rune.Value, Width = 8, Height = 15, RowBytes = 1, Bitmap = new byte[15] });
            }
            Save(font, "Dialogue/Dialogue/Font.tres");

            var lang = new PalDialogueLanguage { Language = "zh-Hans", SourceIdentity = FakeSha };
            var msgRange = new PalDialogueMessageRange { StartMessageId = 1, EndMessageId = 1 };
            msgRange.Entries.Add(new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "测试对话" });
            lang.Messages.Add(msgRange);
            Save(lang, "Dialogue/Dialogue/Language.zh-Hans.tres");

            for (int i = 0; i < 3; i++)
            {
                Save(new PalDialogueIndexedImage
                {
                    Width = 8, Height = 8,
                    PaletteIndices = new byte[64],
                    Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
                }, $"Dialogue/Dialogue/Prompt-{i:D2}.tres");
            }

            var rixTrack = new PalRixTrack
            {
                TrackId = 1,
                SampleRate = 44100,
                RixBytes = [0x55, 0xAA, 0x00, 0x01],
                SourceArchive = "mus.mkf",
                SourceSha256 = FakeSha,
            };
            Save(rixTrack, "Audio/Bgm/bgm_0001.res");
            var audioManifest = new PalAudioManifest
            {
                FormatVersion = 2,
                BundleSha256 = FakeSha,
            };
            audioManifest.BgmTracks.Add(new PalAudioTrackRecord
            {
                TrackId = 1,
                StreamUri = RootUri + "/Audio/Bgm/bgm_0001.res",
                SampleRate = 44100,
                LoopEnabled = true,
                SourceArchive = "mus.mkf",
                SourceSha256 = FakeSha,
                WavSha256 = FakeSha,
                Format = "rix",
            });
            audioManifest.BgmStreamUris[1] = RootUri + "/Audio/Bgm/bgm_0001.res";
            Save(audioManifest, "Audio/PalAudioManifest.tres");

            // Synthetic cutscene manifest: 10-frame slow RNG 1 (1 byte 0x00 per frame) + FBP 2 for Title Menu
            const int rngFrames = 10;
            var rng1 = new PalRngMovie
            {
                MovieId = 1,
                Width = 320,
                Height = 200,
                FrameCount = rngFrames,
                FrameOffsets = Enumerable.Range(0, rngFrames + 1).ToArray(),
                FrameBytecodeBlob = new byte[rngFrames],
                SourceSha256 = FakeSha,
                BinarySha256 = FakeSha,
            };
            Save(rng1, "Cutscenes/Rng-1.res");
            var fbp0 = new PalFbpImage
            {
                FbpId = 0,
                Width = 320,
                Height = 200,
                Indices = new byte[PalFbpImage.ExpectedByteLength],
            };
            Save(fbp0, "Cutscenes/Fbp-0.res");

            var fbp2 = new PalFbpImage
            {
                FbpId = 2,
                Width = 320,
                Height = 200,
                Indices = new byte[PalFbpImage.ExpectedByteLength],
            };
            Save(fbp2, "Cutscenes/Fbp-2.res");

            var cutsceneManifest = new PalCutsceneManifest
            {
                FormatVersion = 1,
                BundleSha256 = FakeSha,
            };
            cutsceneManifest.RngMovieUris[1] = RootUri + "/Cutscenes/Rng-1.res";
            cutsceneManifest.RngFrameCounts[1] = rngFrames;
            cutsceneManifest.FbpImageUris[0] = RootUri + "/Cutscenes/Fbp-0.res";
            cutsceneManifest.FbpImageUris[2] = RootUri + "/Cutscenes/Fbp-2.res";
            Save(cutsceneManifest, "Cutscenes/PalCutsceneManifest.tres");
            Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.EnsureMissingDomains(RootUri);
        }

        private PalMap SaveMap(int mapId)
        {
            var tiles = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
            {
                var img = Image.CreateEmpty(32, 15, false, Image.Format.Rgba8);
                img.Fill(new Color(0.2f, 0.3f, 0.4f, 1f));
                tiles.Frames.Add(new PalFrame { Index = f, Width = 32, Height = 15, Indices = new byte[32 * 15], Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(), Texture = ImageTexture.CreateFromImage(img) });
            }
            Save(tiles, $"Tiles/Tiles-{mapId}.tres");
            const int cells = 16384;
            var topFrames = new int[cells];
            Array.Fill(topFrames, -1);
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2, DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                Tiles = tiles, RawCells = new long[cells], BottomFrames = new int[cells], TopFrames = topFrames,
                BottomHeights = new int[cells], TopHeights = new int[cells], Blocked = new byte[cells],
            };
            return Save(map, $"Maps/Map-{mapId}.tres");
        }

        private PalSprite SaveSprite(int spriteId, string rel)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color((spriteId * 17 % 255) / 255f, 0.5f, 0.5f, 1f));
                sprite.Frames.Add(new PalFrame { Index = f, SourceOffset = f * 16, Width = 16, Height = 24, Indices = new byte[16 * 24], Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(), Texture = ImageTexture.CreateFromImage(img) });
            }
            return Save(sprite, rel);
        }

        private T Save<T>(T resource, string rel) where T : Resource
        {
            string uri = RootUri + "/" + rel;
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var err = ResourceSaver.Save(resource, uri);
            if (err != Error.Ok) throw new InvalidOperationException($"Failed to save {uri}: {err}");
            resource.SetPathCache(uri);
            return resource;
        }

        public void Dispose()
        {
            string full = ProjectSettings.GlobalizePath(RootUri);
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
