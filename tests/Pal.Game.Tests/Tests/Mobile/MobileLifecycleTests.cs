using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Core.Settings;
using Pal.Game.Cutscene;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using Pal.Game.UI;
using static GdUnit4.Assertions;
using FileAccess = Godot.FileAccess;

namespace Pal.Game.Tests.Mobile;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Mobile")]
public sealed class MobileLifecycleTests
{
    [TestCase(Timeout = 20000)]
    public async Task Project_setting_disables_quit_on_go_back_and_desktop_mode_keeps_exit_confirm_and_lifecycle_isolated()
    {
        AssertThat(ProjectSettings.GetSetting("application/config/quit_on_go_back").AsBool()).IsFalse();
        string gameProjectPath = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "..", "src", "Pal.Game", "project.godot"));
        AssertThat(File.Exists(gameProjectPath)).IsTrue();
        AssertThat(File.ReadAllText(gameProjectPath)).Contains("config/quit_on_go_back=false");

        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-669-desktop-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Desktop);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "desktop startup");

            AssertThat(host.Main.GetTree().QuitOnGoBack).IsFalse();
            AssertThat(host.Main.IsMobilePlatform).IsFalse();
            AssertThat(host.Main.MobileExitConfirmDialog).IsNull();
            AssertThat(host.Main.IsExitConfirmOpen).IsFalse();
            AssertThat(host.Main.IsLifecycleSuspended).IsFalse();

            int quitCount = 0;
            host.Main.QuitRequested += () => quitCount++;

            // Desktop ignores Android back gesture and does not enter mobile lifecycle suspend on focus-out/pause
            host.Main.Notification((int)Node.NotificationWMGoBackRequest);
            host.Main.Notification((int)Node.NotificationApplicationFocusOut);
            host.Main.Notification((int)Node.NotificationApplicationPaused);
            await host.AwaitUpdates(3);

            AssertThat(host.Main.IsExitConfirmOpen).IsFalse();
            AssertThat(host.Main.IsLifecycleSuspended).IsFalse();
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
            AssertThat(host.Main.AudioHost!.IsLifecycleSuspended).IsFalse();
            AssertThat(AudioServer.IsBusMute(0)).IsFalse();
            AssertThat(quitCount).IsEqual(0);
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_back_gesture_opens_topmost_exit_confirm_hard_pauses_releases_touch_cancels_on_no_or_second_back_and_quits_on_yes()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 512, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-669-back-flow-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "hud ready");

            var joyHud = host.Main.MobileOuterJoystickHud!;
            var dialog = host.Main.MobileExitConfirmDialog!;
            AssertThat(dialog).IsNotNull();
            AssertThat(dialog.ZIndex).IsEqual(PalMobileExitConfirmDialog.DialogZIndex);
            AssertThat(dialog.ZIndex).IsGreater(PalMobileSettingsPanel.PanelZIndex);
            AssertThat(dialog.IsOpen).IsFalse();
            AssertThat(dialog.Visible).IsFalse();

            int quitCount = 0;
            host.Main.QuitRequested += () => quitCount++;

            // Start walking East with finger 0 on outer joystick
            var startPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            var joyDown = new Vector2(joyHud.Region.DefaultCenter.X, joyHud.Region.DefaultCenter.Y);
            float dragDist = joyHud.Region.OuterRadius * 0.9f;
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X > startPos.X && host.Main.Exploration!.Leader.Y > startPos.Y,
                "leader walking East");
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // System back gesture opens topmost exit confirm modal, hard-pauses simulation, releases touch source
            host.Main.Notification((int)Node.NotificationWMGoBackRequest);
            await host.WaitFor(() => dialog.IsOpen, "exit confirm opened");

            AssertThat(dialog.Visible).IsTrue();
            AssertThat(host.Main.IsExitConfirmOpen).IsTrue();
            AssertThat(host.Main.IsSimulationHardPaused).IsTrue();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat(joyHud.Joystick.IsActive).IsFalse();
            AssertThat(dialog.TextBuffer.DrawnGlyphCount).IsGreaterEqual(9); // "是否退出游戏？" + "是" + "否"

            // Emulated mouse clicks on "是" and "否" MUST be ignored
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), dialog.YesButtonRect.GetCenter(), pressed: true);
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), dialog.YesButtonRect.GetCenter(), pressed: false);
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), dialog.NoButtonRect.GetCenter(), pressed: true);
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), dialog.NoButtonRect.GetCenter(), pressed: false);
            await host.AwaitUpdates(2);
            AssertThat(dialog.IsOpen).IsTrue();
            AssertThat(quitCount).IsEqual(0);

            // Simulation stays frozen even if keyboard direction is held
            var frozenPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            host.SendRaw(Key.Right, pressed: true);
            await host.AwaitUpdates(5);
            AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y)).IsEqual(frozenPos);
            host.SendRaw(Key.Right, pressed: false);

            // Release finger 0 and tap "否" -> closes dialog, clears residual edges, resumes gameplay
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown + new Vector2(dragDist, 0f), pressed: false, index: 0);
            SceneRunnerInput.TapTouch(host.Main, dialog.NoButtonRect.GetCenter());
            await host.WaitFor(() => !dialog.IsOpen, "exit confirm closed via No");
            AssertThat(host.Main.IsExitConfirmOpen).IsFalse();
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
            AssertThat(host.Main.LogicalInput.HasEdge(LogicalKey.Confirm)).IsFalse();
            AssertThat(host.Main.LogicalInput.HasEdge(LogicalKey.Cancel)).IsFalse();
            AssertThat(quitCount).IsEqual(0);

            // Verify leader resumes walking immediately
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.WaitFor(() => host.Main.Exploration!.Leader.X > frozenPos.X, "leader walks again after No");
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown + new Vector2(dragDist, 0f), pressed: false, index: 0);

            // Second back gesture while exit confirm is already open cancels it (prevents accidental double-swipe quit)
            host.Main.Notification((int)Node.NotificationWMGoBackRequest);
            await host.WaitFor(() => dialog.IsOpen, "exit confirm reopened");
            host.Main.Notification((int)Node.NotificationWMGoBackRequest);
            await host.WaitFor(() => !dialog.IsOpen, "exit confirm dismissed by second back gesture");
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
            AssertThat(quitCount).IsEqual(0);

            // Re-open and tap "是" -> raises QuitRequested gracefully (PAL0009)
            host.Main.Notification((int)Node.NotificationWMGoBackRequest);
            await host.WaitFor(() => dialog.IsOpen, "exit confirm opened for quit");
            SceneRunnerInput.TapTouch(host.Main, dialog.YesButtonRect.GetCenter());
            await host.WaitFor(() => quitCount == 1, "QuitRequested raised on Yes");
            AssertThat(quitCount).IsEqual(1);
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_back_gesture_works_across_title_menu_dialogue_shop_battle_and_above_settings_panel_but_ignores_scene_fade()
    {
        // Part A: Title screen
        using (var fixture = SyntheticCampaignFixture.Create().Build())
        {
            string root = $"user://mobile-669-title-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    titleMenu: true,
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.TitleMenuSnapshot is { Phase: not TitleMenuPhase.Playing }, "title active");
                await AssertBackOpenAndDismissAsync(host, "title");
                AssertThat(host.Main.TitleMenuSnapshot is { Phase: not TitleMenuPhase.Playing }).IsTrue();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        const string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"showBuyMenu","storeId":0,"next":"L0004","source":{"index":3,"opcode":38,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0006","source":{"index":5,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0007","op":"fadeOut","delay":2,"next":"L0008","source":{"index":7,"opcode":80,"operands":[2,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":null,"source":{"index":8,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        // Part B: Settings Panel stacking + System Menu + Dialogue
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 3 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-669-settings-menu-dlg-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "exploration ready");

                var settingsPanel = host.Main.MobileSettingsPanel!;
                var exitDialog = host.Main.MobileExitConfirmDialog!;

                // Open Settings Panel first, then trigger Android back -> Exit Confirm stacks on top (ZIndex 250 > 240)
                SceneRunnerInput.TapScreenTouch(host.Main, host.Main.MobileOuterHud!.SettingsGearRect.GetCenter(), index: 0);
                await host.WaitFor(() => settingsPanel.IsPanelOpen, "settings panel opened");

                host.Main.Notification((int)Node.NotificationWMGoBackRequest);
                await host.WaitFor(() => exitDialog.IsOpen, "exit confirm opened above settings panel");
                AssertThat(settingsPanel.IsPanelOpen).IsTrue();
                AssertThat(exitDialog.ZIndex).IsGreater(settingsPanel.ZIndex);

                // Tapping "否" closes exit confirm while keeping settings panel open & paused
                SceneRunnerInput.TapTouch(host.Main, exitDialog.NoButtonRect.GetCenter());
                await host.WaitFor(() => !exitDialog.IsOpen, "exit confirm closed above settings panel");
                AssertThat(settingsPanel.IsPanelOpen).IsTrue();
                AssertThat(host.Main.IsMobileSettingsOpen).IsTrue();
                AssertThat(host.Main.IsSimulationHardPaused).IsTrue();

                // Close settings panel
                SceneRunnerInput.TapTouch(host.Main, settingsPanel.CloseButtonRect.GetCenter());
                await host.WaitFor(() => !settingsPanel.IsPanelOpen, "settings panel closed");

                // System Menu: back opens exit confirm without closing menu
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu is { Mode: not ExplorationMenuMode.Closed }, "menu open");
                var menuMode = host.Main.Menu!.Mode;
                await AssertBackOpenAndDismissAsync(host, "system-menu");
                AssertThat(host.Main.Menu!.Mode).IsEqual(menuMode);
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu is { Mode: ExplorationMenuMode.Closed }, "menu closed");

                // Dialogue: back opens exit confirm without closing dialogue
                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.Display is { IsActive: true }, "dialogue active");
                await AssertBackOpenAndDismissAsync(host, "dialogue");
                AssertThat(host.Main.Display!.IsActive).IsTrue();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Part C: Shop
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 3, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-669-shop-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "shop ready");
                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.Shop is { Mode: not ExplorationShopMode.Closed }, "shop open");
                await AssertBackOpenAndDismissAsync(host, "shop");
                AssertThat(host.Main.Shop!.Mode).IsNotEqual(ExplorationShopMode.Closed);
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Part D: Battle
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 5, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-669-battle-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "battle ready");
                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.WorldBattleActive, "battle active");
                await AssertBackOpenAndDismissAsync(host, "battle");
                AssertThat(host.Main.WorldBattleActive).IsTrue();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Part E: Scene-transition fade ignores back gesture until fade completes
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 7, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-669-fade-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "fade ready");

                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.IsSceneTransitionFadeActive, "fadeOut active");

                host.Main.Notification((int)Node.NotificationWMGoBackRequest);
                await host.AwaitUpdates(2);
                AssertThat(host.Main.IsExitConfirmOpen).IsFalse();
                AssertThat(host.Main.MobileExitConfirmDialog!.IsOpen).IsFalse();

                await host.WaitFor(() => !host.Main.IsSceneTransitionFadeActive, "fadeOut completed", 10000);
                await AssertBackOpenAndDismissAsync(host, "post-fade");
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_foreground_background_focus_lifecycle_is_idempotent_releases_all_pauses_audio_without_mutating_settings_and_preserves_modals()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 512, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-669-lifecycle-{fixture.Guid}";
        string settingsPath = $"{root}/settings.json";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: settingsPath,
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "hud ready");

            // Configure custom persisted audio settings (Master=0.7, Music/Sound unmuted) and start BGM playback
            var write = host.Main.UpdateDesktopSettings(host.Main.DesktopSettings with
            {
                MasterVolume = 0.7,
                MusicMuted = false,
                SoundMuted = false,
            });
            AssertThat(write.Published).IsTrue();
            host.Main.AudioHost!.StateMachine!.PlayMusic(1, loop: true, fadeSeconds: 0);
            await host.WaitFor(() => host.Main.AudioSnapshot is { BgmStreamLoaded: true }, "bgm stream loaded");
            AssertThat(AudioServer.IsBusMute(0)).IsFalse();
            AssertThat(host.Main.AudioHost.BgmPlayer.StreamPaused).IsFalse();

            string diskJsonBefore = ReadText(settingsPath);

            // Hold both keyboard direction and outer touch joystick simultaneously
            var joyHud = host.Main.MobileOuterJoystickHud!;
            var joyDown = new Vector2(joyHud.Region.DefaultCenter.X, joyHud.Region.DefaultCenter.Y);
            float dragDist = joyHud.Region.OuterRadius * 0.9f;
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            host.SendRaw(Key.Up, pressed: true);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNotNull();

            // 1. Enter background via NotificationApplicationPaused
            host.Main.Notification((int)Node.NotificationApplicationPaused);
            await host.AwaitUpdates(2);

            AssertThat(host.Main.IsAppPaused).IsTrue();
            AssertThat(host.Main.HasAppFocus).IsTrue();
            AssertThat(host.Main.IsLifecycleSuspended).IsTrue();
            AssertThat(host.Main.IsSimulationHardPaused).IsTrue();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull(); // ReleaseAll() cleared both touch and keyboard!
            AssertThat(joyHud.Joystick.IsActive).IsFalse();
            AssertThat(host.Main.AudioHost.IsLifecycleSuspended).IsTrue();
            AssertThat(AudioServer.IsBusMute(0)).IsTrue();
            AssertThat(host.Main.AudioHost.BgmPlayer.StreamPaused).IsTrue();
            AssertThat(host.Main.AudioSnapshot!.LifecycleSuspended).IsTrue();
            AssertThat(host.Main.AudioSnapshot.BgmStreamPaused).IsTrue();

            // Persisted user settings MUST remain completely untouched
            AssertThat(host.Main.DesktopSettings.MasterVolume).IsEqualApprox(0.7, 0.001);
            AssertThat(host.Main.DesktopSettings.MusicMuted).IsFalse();
            AssertThat(host.Main.DesktopSettings.SoundMuted).IsFalse();
            AssertThat(ReadText(settingsPath)).IsEqual(diskJsonBefore);

            // 2. Duplicate Paused + FocusOut are idempotent; simulation remains frozen
            var frozenPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            host.Main.Notification((int)Node.NotificationApplicationPaused);
            host.Main.Notification((int)Node.NotificationApplicationFocusOut);
            await host.AwaitUpdates(4);
            AssertThat(host.Main.IsAppPaused).IsTrue();
            AssertThat(host.Main.HasAppFocus).IsFalse();
            AssertThat(host.Main.IsLifecycleSuspended).IsTrue();
            AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y)).IsEqual(frozenPos);

            // 3. Partial resume (Resumed while still !HasAppFocus) MUST stay suspended
            host.Main.Notification((int)Node.NotificationApplicationResumed);
            await host.AwaitUpdates(3);
            AssertThat(host.Main.IsAppPaused).IsFalse();
            AssertThat(host.Main.HasAppFocus).IsFalse();
            AssertThat(host.Main.IsLifecycleSuspended).IsTrue();
            AssertThat(host.Main.IsSimulationHardPaused).IsTrue();
            AssertThat(AudioServer.IsBusMute(0)).IsTrue();
            AssertThat(host.Main.AudioHost.BgmPlayer.StreamPaused).IsTrue();

            // Release held inputs cleanly before full foreground resume
            host.SendRaw(Key.Up, pressed: false);
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown + new Vector2(dragDist, 0f), pressed: false, index: 0);

            // 4. Full resume (FocusIn while already Resumed) -> restores audio from breakpoint & resumes gameplay
            host.Main.Notification((int)Node.NotificationApplicationFocusIn);
            await host.AwaitUpdates(2);

            AssertThat(host.Main.IsAppPaused).IsFalse();
            AssertThat(host.Main.HasAppFocus).IsTrue();
            AssertThat(host.Main.IsLifecycleSuspended).IsFalse();
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
            AssertThat(host.Main.AudioHost.IsLifecycleSuspended).IsFalse();
            AssertThat(AudioServer.IsBusMute(0)).IsFalse();
            AssertThat(host.Main.AudioHost.BgmPlayer.StreamPaused).IsFalse();
            AssertThat(host.Main.AudioSnapshot!.MasterVolume).IsEqualApprox(0.7, 0.001);
            AssertThat(host.Main.AudioSnapshot.MusicMuted).IsFalse();
            AssertThat(host.Main.AudioSnapshot.SoundMuted).IsFalse();

            // 4b. Replaying the current track only changes Loop. Stop first so a real fade-in is in flight.
            var audio = host.Main.AudioHost.StateMachine!;
            audio.PlayMusic(0, loop: false, fadeSeconds: 0);
            audio.PlayMusic(1, loop: true, fadeSeconds: 2.0);
            await host.AwaitUpdates(1);
            AssertThat(host.Main.AudioSnapshot!.FadePhase).IsEqual(AudioFadePhase.FadingIn);
            double gainBeforeSuspend = host.Main.AudioSnapshot!.CurrentGain;
            uint frozenFrame = host.Main.Dynamic!.World.FrameNumber;
            void AssertFadeFrozen()
            {
                AssertThat(host.Main.IsAppPaused).IsTrue();
                AssertThat(host.Main.IsLifecycleSuspended).IsTrue();
                AssertThat(host.Main.IsSimulationHardPaused).IsTrue();
                AssertThat(host.Main.Dynamic!.World.FrameNumber).IsEqual(frozenFrame);
                AssertThat(AudioServer.IsBusMute(0)).IsTrue();
                var snapshot = host.Main.AudioSnapshot!;
                AssertThat(snapshot.LifecycleSuspended).IsTrue();
                AssertThat(snapshot.BgmStreamPaused).IsTrue();
                AssertThat(snapshot.FadePhase).IsEqual(AudioFadePhase.FadingIn);
                AssertThat(snapshot.CurrentGain).IsEqualApprox(gainBeforeSuspend, 0.001);
            }

            host.Main.Notification((int)Node.NotificationApplicationPaused);
            await host.AssertFor(250, AssertFadeFrozen);
            for (int i = 0; i < 2; i++)
            {
                await host.AwaitUpdates(1);
                AssertFadeFrozen();
            }
            host.Main.Notification((int)Node.NotificationApplicationResumed);
            await host.AwaitUpdates(1);
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
            AssertThat(host.Main.AudioSnapshot!.LifecycleSuspended).IsFalse();
            AssertThat(host.Main.AudioSnapshot!.BgmStreamPaused).IsFalse();
            AssertThat(host.Main.AudioSnapshot!.FadePhase).IsEqual(AudioFadePhase.FadingIn);
            AssertThat(host.Main.AudioSnapshot!.CurrentGain - gainBeforeSuspend).IsLess(0.10);
            await host.WaitFor(() => host.Main.AudioSnapshot!.CurrentGain > gainBeforeSuspend, "fade-in continues after resume");

            // Verify leader can move again after resume
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.WaitFor(() => host.Main.Exploration!.Leader.X > frozenPos.X, "leader walks after resume");
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown + new Vector2(dragDist, 0f), pressed: false, index: 0);

            // 5. Modal preservation across suspend/resume: open Settings Panel + Exit Confirm, suspend & resume
            var settingsPanel = host.Main.MobileSettingsPanel!;
            var exitDialog = host.Main.MobileExitConfirmDialog!;
            SceneRunnerInput.TapScreenTouch(host.Main, host.Main.MobileOuterHud!.SettingsGearRect.GetCenter(), index: 0);
            await host.WaitFor(() => settingsPanel.IsPanelOpen, "settings opened before suspend");
            host.Main.Notification((int)Node.NotificationWMGoBackRequest);
            await host.WaitFor(() => exitDialog.IsOpen, "exit confirm opened before suspend");

            host.Main.Notification((int)Node.NotificationApplicationFocusOut);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.IsLifecycleSuspended).IsTrue();
            AssertThat(AudioServer.IsBusMute(0)).IsTrue();

            host.Main.Notification((int)Node.NotificationApplicationFocusIn);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.IsLifecycleSuspended).IsFalse();
            AssertThat(AudioServer.IsBusMute(0)).IsFalse();
            // Modals that were open before suspend remain open (keeping simulation hard-paused)
            AssertThat(settingsPanel.IsPanelOpen).IsTrue();
            AssertThat(exitDialog.IsOpen).IsTrue();
            AssertThat(host.Main.IsMobileSettingsOpen).IsTrue();
            AssertThat(host.Main.IsExitConfirmOpen).IsTrue();
            AssertThat(host.Main.IsSimulationHardPaused).IsTrue();

            // Verify persisted JSON still matches original custom settings
            using var doc = JsonDocument.Parse(ReadText(settingsPath));
            AssertThat(doc.RootElement.GetProperty("common").GetProperty("masterVolume").GetDouble()).IsEqualApprox(0.7, 0.001);
            AssertThat(doc.RootElement.GetProperty("common").GetProperty("musicMuted").GetBoolean()).IsFalse();
            AssertThat(doc.RootElement.GetProperty("common").GetProperty("soundMuted").GetBoolean()).IsFalse();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Lifecycle_suspension_clears_queued_direct_touch_tap_and_outer_context_action_so_they_do_not_fire_on_resume()
    {
        const string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 3 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-703-lifecycle-clear-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "exploration ready");

            // 1. Queued outer context Back action in System Menu is cleared on background pause and does NOT close menu on resume
            host.Tap(Key.Escape);
            await host.WaitFor(() => host.Main.Menu is { Mode: not ExplorationMenuMode.Closed }, "system menu open");
            var outerHud = host.Main.MobileOuterHud!;
            await host.WaitFor(() => outerHud.ActiveContextAction == MobileContextActionKind.Back, "outer back icon active");

            // Queue pendingOuterContextAction = Back, then immediately suspend before next _Process frame
            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
            host.Main.Notification((int)Node.NotificationApplicationPaused);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.IsLifecycleSuspended).IsTrue();

            host.Main.Notification((int)Node.NotificationApplicationResumed);
            await host.AwaitUpdates(3);
            AssertThat(host.Main.IsLifecycleSuspended).IsFalse();
            AssertThat(host.Main.Menu!.Mode).IsNotEqual(ExplorationMenuMode.Closed);

            // Close system menu cleanly
            host.Tap(Key.Escape);
            await host.WaitFor(() => host.Main.Menu is { Mode: ExplorationMenuMode.Closed }, "system menu closed");

            // 2. Queued direct-touch tap in Dialogue is cleared on focus-out and does NOT advance/close dialogue on resume
            host.Tap(Key.Space);
            await host.WaitFor(() => host.Main.Display is { IsActive: true, AcceptsAdvance: true }, "dialogue waiting for advance");

            // Queue pendingDirectTouchTap, then immediately lose focus before next _Process frame
            SceneRunnerInput.TapTouch(host.Main, new Vector2(160f, 100f));
            host.Main.Notification((int)Node.NotificationApplicationFocusOut);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.IsLifecycleSuspended).IsTrue();

            host.Main.Notification((int)Node.NotificationApplicationFocusIn);
            await host.AwaitUpdates(3);
            AssertThat(host.Main.IsLifecycleSuspended).IsFalse();
            AssertThat(host.Main.Display!.IsActive).IsTrue();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    private static async Task AssertBackOpenAndDismissAsync(WorldBoundaryHost host, string context)
    {
        var dialog = host.Main.MobileExitConfirmDialog!;
        host.Main.Notification((int)Node.NotificationWMGoBackRequest);
        await host.WaitFor(() => dialog.IsOpen, $"exit confirm opened in {context}");
        AssertThat(host.Main.IsExitConfirmOpen).IsTrue();
        AssertThat(host.Main.IsSimulationHardPaused).IsTrue();

        SceneRunnerInput.TapTouch(host.Main, dialog.NoButtonRect.GetCenter());
        await host.WaitFor(() => !dialog.IsOpen, $"exit confirm closed in {context}");
        AssertThat(host.Main.IsExitConfirmOpen).IsFalse();
        AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
    }

    private static string ReadText(string userUri)
    {
        var file = FileAccess.Open(userUri, FileAccess.ModeFlags.Read);
        AssertThat(file).IsNotNull();
        try
        {
            return file!.GetAsText();
        }
        finally
        {
            file!.Close();
        }
    }

    private static void CleanupUserDirectory(string userUri)
    {
        string disk = ProjectSettings.GlobalizePath(userUri);
        if (Directory.Exists(disk))
            Directory.Delete(disk, recursive: true);
    }
}
