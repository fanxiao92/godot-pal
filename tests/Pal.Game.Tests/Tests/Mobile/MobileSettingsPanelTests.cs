using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Core.Settings;
using Pal.Game.Cutscene;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using Pal.Game.UI;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;
using FileAccess = Godot.FileAccess;

namespace Pal.Game.Tests.Mobile;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Mobile")]
public sealed class MobileSettingsPanelTests
{
    [TestCase(Timeout = 20000)]
    public async Task Desktop_mode_never_instantiates_mobile_settings_panel()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-668-desktop-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Desktop);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "desktop startup");

            AssertThat(host.Main.IsMobilePlatform).IsFalse();
            AssertThat(host.Main.MobileSettingsPanel).IsNull();
            AssertThat(host.Main.IsMobileSettingsOpen).IsFalse();
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_gear_button_opens_and_closes_panel_via_close_button_and_backdrop_ignoring_emulated_mouse()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-668-open-close-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileSettingsPanel is not null, "mobile settings panel ready");

            var panel = host.Main.MobileSettingsPanel!;
            AssertThat(panel.Visible).IsTrue();
            AssertThat(panel.ZIndex).IsEqual(PalMobileSettingsPanel.PanelZIndex);
            AssertThat(panel.ZIndex).IsGreater(PalMobileExplorationHud.HudZIndex);
            AssertThat(panel.GearButtonRect.Position.X).IsGreaterEqual(303f);
            AssertThat(panel.GearButtonRect.End.X).IsLessEqual(320f);
            AssertThat(panel.IsGearButtonEnabled).IsTrue();
            AssertThat(panel.IsPanelOpen).IsFalse();
            AssertThat(host.Main.IsMobileSettingsOpen).IsFalse();
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();

            // Emulated mouse click on gear button MUST be ignored
            Vector2 gearCenter = panel.GearButtonRect.GetCenter();
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), gearCenter, pressed: true);
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), gearCenter, pressed: false);
            await host.AwaitUpdates(2);
            AssertThat(panel.IsPanelOpen).IsFalse();

            // Native touch on gear button opens centered 6-row panel rendered with bitmap font (ADR-0015)
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, gearCenter, pressed: true);
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, gearCenter, pressed: false);
            await host.WaitFor(() => panel.IsPanelOpen, "settings panel opened");

            AssertThat(host.Main.IsMobileSettingsOpen).IsTrue();
            AssertThat(host.Main.IsSimulationHardPaused).IsTrue();
            AssertThat(panel.TextBuffer.DrawnGlyphCount).IsGreaterEqual(30);

            // Tap close button ('×') closes panel and restores unpaused state
            Vector2 closeCenter = panel.CloseButtonRect.GetCenter();
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, closeCenter, pressed: true);
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, closeCenter, pressed: false);
            await host.WaitFor(() => !panel.IsPanelOpen, "settings panel closed via close button");
            AssertThat(host.Main.IsMobileSettingsOpen).IsFalse();
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();

            // Re-open and close via tapping dim backdrop outside panel rect
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, gearCenter, pressed: true);
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, gearCenter, pressed: false);
            await host.WaitFor(() => panel.IsPanelOpen, "settings panel reopened");

            var backdropPoint = new Vector2(4f, 100f);
            AssertThat(panel.PanelRect.HasPoint(backdropPoint)).IsFalse();
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, backdropPoint, pressed: true);
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, backdropPoint, pressed: false);
            await host.WaitFor(() => !panel.IsPanelOpen, "settings panel closed via backdrop");
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Settings_panel_opens_across_title_dialogue_menu_shop_and_battle_and_disables_during_scene_fade()
    {
        // Part A: Title screen
        using (var fixture = SyntheticCampaignFixture.Create().Build())
        {
            string root = $"user://mobile-668-title-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    titleMenu: true,
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.TitleMenuSnapshot is { Phase: not TitleMenuPhase.Playing }, "title screen active");
                await AssertOpenAndCloseFromGearAsync(host, "title");
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Part B: Exploration, System Menu, Dialogue, Shop, Battle, and Scene-Transition Fade disable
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

        // Dialogue + System Menu
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 3 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-668-menu-dlg-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "exploration ready");

                // Open System Menu via Cancel key and verify gear opens/closes while preserving menu mode
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu is { Mode: not ExplorationMenuMode.Closed }, "menu open");
                var menuModeBefore = host.Main.Menu!.Mode;
                await AssertOpenAndCloseFromGearAsync(host, "system-menu");
                AssertThat(host.Main.Menu!.Mode).IsEqual(menuModeBefore);

                // Close menu and trigger NPC dialogue
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu is { Mode: ExplorationMenuMode.Closed }, "menu closed");

                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.Display is { IsActive: true }, "dialogue active");
                await AssertOpenAndCloseFromGearAsync(host, "dialogue");
                AssertThat(host.Main.Display!.IsActive).IsTrue();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Shop
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 3, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-668-shop-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "shop exploration ready");
                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.Shop is { Mode: not ExplorationShopMode.Closed }, "shop open");
                await AssertOpenAndCloseFromGearAsync(host, "shop");
                AssertThat(host.Main.Shop!.Mode).IsNotEqual(ExplorationShopMode.Closed);
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Battle
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 5, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-668-battle-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "battle exploration ready");
                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.WorldBattleActive, "battle active");
                await AssertOpenAndCloseFromGearAsync(host, "battle");
                AssertThat(host.Main.WorldBattleActive).IsTrue();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Scene-transition fade frame disables gear button cleanly until fade completes
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 7, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-668-fade-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "fade exploration ready");
                var panel = host.Main.MobileSettingsPanel!;
                Vector2 gearCenter = panel.GearButtonRect.GetCenter();

                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.IsSceneTransitionFadeActive, "fadeOut active");
                AssertThat(panel.IsGearButtonEnabled).IsFalse();

                // Tap gear during fade -> MUST NOT open settings panel
                SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, gearCenter, pressed: true);
                SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, gearCenter, pressed: false);
                await host.AwaitUpdates(2);
                AssertThat(panel.IsPanelOpen).IsFalse();
                AssertThat(host.Main.IsMobileSettingsOpen).IsFalse();

                // Wait for fade to finish -> gear re-enables and opens normally
                await host.WaitFor(() => !host.Main.IsSceneTransitionFadeActive, "fadeOut completed", 10000);
                AssertThat(panel.IsGearButtonEnabled).IsTrue();
                await AssertOpenAndCloseFromGearAsync(host, "post-fade");
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Opening_panel_hard_pauses_simulation_releases_touch_keeps_audio_live_and_resumes_losslessly()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 512, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-668-pause-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "hud ready");

            var hud = host.Main.MobileExplorationHud!;
            var panel = host.Main.MobileSettingsPanel!;
            var startPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);

            // Start walking East with finger 0 on joystick
            var joyDown = new Vector2(60f, 150f);
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, joyDown, pressed: true);
            SceneRunnerInput.SendDrag(host.Main.GetViewport(), fingerIndex: 0, joyDown + new Vector2(20f, 0f));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X > startPos.X && host.Main.Exploration!.Leader.Y > startPos.Y,
                "leader walking East");
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // Tap gear with finger 1 while finger 0 is still holding joystick
            Vector2 gearCenter = panel.GearButtonRect.GetCenter();
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 1, gearCenter, pressed: true);
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 1, gearCenter, pressed: false);
            await host.WaitFor(() => panel.IsPanelOpen, "panel opened mid-walk");

            // Hard pause active + ReleaseSource(Touch) cleared held touch direction and joystick
            AssertThat(host.Main.IsSimulationHardPaused).IsTrue();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat(hud.Joystick.IsActive).IsFalse();

            var frozenPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            // Even keyboard input while paused must NOT advance simulation
            host.SendRaw(Key.Right, pressed: true);
            await host.AwaitUpdates(6);
            AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y)).IsEqual(frozenPos);
            host.SendRaw(Key.Right, pressed: false);

            // Audio remains live for real-time preview while paused: step Master Volume down & toggle Music
            TapPoint(host.Main.GetViewport(), panel.MasterVolumeDownRect.GetCenter());
            TapPoint(host.Main.GetViewport(), panel.MusicToggleRect.GetCenter());
            await host.AwaitUpdates(2);
            var audioSnap = host.Main.AudioSnapshot!;
            AssertThat(audioSnap.MasterVolume).IsEqualApprox(0.9, 0.001);
            AssertThat(audioSnap.MusicMuted).IsTrue();
            AssertThat(AudioServer.IsBusMute(0)).IsFalse();

            // Release finger 0 and close panel -> residual edges cleared, simulation resumes cleanly
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, joyDown + new Vector2(20f, 0f), pressed: false);
            TapPoint(host.Main.GetViewport(), panel.CloseButtonRect.GetCenter());
            await host.WaitFor(() => !panel.IsPanelOpen, "panel closed");
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
            AssertThat(host.Main.LogicalInput.HasEdge(LogicalKey.Confirm)).IsFalse();
            AssertThat(host.Main.LogicalInput.HasEdge(LogicalKey.Cancel)).IsFalse();
            AssertThat(hud.IsHudActive).IsTrue();

            // Verify leader can walk again immediately after resume
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, joyDown, pressed: true);
            SceneRunnerInput.SendDrag(host.Main.GetViewport(), fingerIndex: 0, joyDown + new Vector2(20f, 0f));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X > frozenPos.X,
                "leader resumes walking after panel close");
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, joyDown + new Vector2(20f, 0f), pressed: false);
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task All_six_settings_apply_immediately_sync_system_menu_and_persist_atomically_to_three_section_json()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-668-six-rows-{fixture.Guid}";
        string settingsPath = $"{root}/settings.json";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: settingsPath,
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileSettingsPanel is not null && host.Main.MobileExplorationHud is { IsHudActive: true }, "mobile ready");

            var panel = host.Main.MobileSettingsPanel!;
            var hud = host.Main.MobileExplorationHud!;
            var window = host.Main.GetWindow();

            // Open panel
            TapPoint(host.Main.GetViewport(), panel.GearButtonRect.GetCenter());
            await host.WaitFor(() => panel.IsPanelOpen, "panel open");

            // 1. 虚拟触控 -> 隐藏 (immediately hides exploration HUD)
            TapPoint(host.Main.GetViewport(), panel.TouchHiddenRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.MobileSettings.TouchHudVisibility).IsEqual(TouchHudVisibility.Hidden);
            AssertThat(hud.Visible).IsFalse();

            // 2. 按键透明度 -> 60%
            TapPoint(host.Main.GetViewport(), panel.OpacityRects[1].GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.MobileSettings.TouchHudOpacity).IsEqual(60);
            AssertThat(hud.AppliedOpacity).IsEqualApprox(0.60f, 0.01f);

            // 3. 触觉反馈 -> 关 (stops triggering haptics on subsequent taps)
            TapPoint(host.Main.GetViewport(), panel.HapticsOffRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.MobileSettings.HapticsEnabled).IsFalse();
            int countWhenOff = panel.HapticTriggerCount;

            // 4. 画面缩放 -> 整数像素 (immediately updates Window.ContentScaleStretch)
            TapPoint(host.Main.GetViewport(), panel.ScaleIntegerRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.MobileSettings.ScaleMode).IsEqual(MobileScaleMode.Integer);
            AssertThat(window.ContentScaleStretch).IsEqual(Window.ContentScaleStretchEnum.Integer);
            AssertThat(panel.HapticTriggerCount).IsEqual(countWhenOff);

            // 5. 声音开关 (merged single row): toggle Music off & SFX off -> synced with AudioHost & System Menu
            TapPoint(host.Main.GetViewport(), panel.MusicToggleRect.GetCenter());
            TapPoint(host.Main.GetViewport(), panel.SoundToggleRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.DesktopSettings.MusicMuted).IsTrue();
            AssertThat(host.Main.DesktopSettings.SoundMuted).IsTrue();
            AssertThat(host.Main.AudioSnapshot!.MusicMuted).IsTrue();
            AssertThat(host.Main.AudioSnapshot!.SoundMuted).IsTrue();
            AssertThat(host.Main.Menu!.SystemAudioSettings.MusicMuted).IsTrue();
            AssertThat(host.Main.Menu!.SystemAudioSettings.SoundMuted).IsTrue();

            // 6. 主音量: step down twice (100 -> 80) then up once (80 -> 90) -> synced with AudioHost & System Menu
            TapPoint(host.Main.GetViewport(), panel.MasterVolumeDownRect.GetCenter());
            TapPoint(host.Main.GetViewport(), panel.MasterVolumeDownRect.GetCenter());
            TapPoint(host.Main.GetViewport(), panel.MasterVolumeUpRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.DesktopSettings.MasterVolumePercent).IsEqual(90);
            AssertThat(host.Main.AudioSnapshot!.MasterVolume).IsEqualApprox(0.9, 0.001);
            AssertThat(host.Main.Menu!.SystemAudioSettings.MasterVolumePercent).IsEqual(90);

            // Verify atomic 3-section user://settings.json write on disk
            AssertThat(host.Main.LastMobileSettingsWriteResult).IsNotNull();
            AssertThat(host.Main.LastMobileSettingsWriteResult!.Published).IsTrue();
            AssertThat(FileAccess.FileExists(settingsPath)).IsTrue();
            AssertThat(FileAccess.FileExists(settingsPath + ".tmp")).IsFalse();
            AssertThat(FileAccess.FileExists(settingsPath + ".bak")).IsFalse();

            using (JsonDocument doc = JsonDocument.Parse(FileAccess.GetFileAsString(settingsPath)))
            {
                JsonElement rootEl = doc.RootElement;
                JsonElement common = rootEl.GetProperty("common");
                AssertThat(common.GetProperty("masterVolume").GetDouble()).IsEqualApprox(0.9, 0.001);
                AssertThat(common.GetProperty("musicMuted").GetBoolean()).IsTrue();
                AssertThat(common.GetProperty("soundMuted").GetBoolean()).IsTrue();

                JsonElement mobile = rootEl.GetProperty("mobile");
                AssertThat(mobile.GetProperty("touchHudVisibility").GetString()).IsEqual("hidden");
                AssertThat(mobile.GetProperty("touchHudOpacity").GetInt32()).IsEqual(60);
                AssertThat(mobile.GetProperty("hapticsEnabled").GetBoolean()).IsFalse();
                AssertThat(mobile.GetProperty("scaleMode").GetString()).IsEqual("integer");
            }

            // Switch back TouchHudVisibility -> Auto & ScaleMode -> Fractional and close panel
            TapPoint(host.Main.GetViewport(), panel.TouchAutoRect.GetCenter());
            TapPoint(host.Main.GetViewport(), panel.ScaleFractionalRect.GetCenter());
            TapPoint(host.Main.GetViewport(), panel.CloseButtonRect.GetCenter());
            await host.WaitFor(() => !panel.IsPanelOpen, "panel closed");
            AssertThat(window.ContentScaleStretch).IsEqual(Window.ContentScaleStretchEnum.Fractional);
            AssertThat(hud.Visible).IsTrue();
            AssertThat(hud.AppliedOpacity).IsEqualApprox(0.60f, 0.01f);
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Holding_keyboard_direction_opening_settings_or_exit_confirm_releasing_while_paused_does_not_stick_after_resume()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 512, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-668-kbd-antistuck-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "hud ready");

            var panel = host.Main.MobileSettingsPanel!;
            var exitDialog = host.Main.MobileExitConfirmDialog!;

            // 1. Settings panel: hold keyboard Right -> open settings -> release Right while paused -> close settings -> MUST NOT keep moving
            var startPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            host.SendRaw(Key.Right, pressed: true);
            await host.WaitFor(() => host.Main.Exploration!.Leader.X > startPos.X, "leader walks East via keyboard");

            TapPoint(host.Main.GetViewport(), panel.GearButtonRect.GetCenter());
            await host.WaitFor(() => panel.IsPanelOpen, "settings opened while keyboard held");
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();

            host.SendRaw(Key.Right, pressed: false);
            await host.AwaitUpdates(2);

            var posAfterSettings = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            TapPoint(host.Main.GetViewport(), panel.CloseButtonRect.GetCenter());
            await host.WaitFor(() => !panel.IsPanelOpen, "settings closed");
            await host.AwaitUpdates(6);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y)).IsEqual(posAfterSettings);

            // 2. Exit confirm: hold keyboard Right -> trigger Android back -> release Right while paused -> tap No -> MUST NOT keep moving
            host.SendRaw(Key.Right, pressed: true);
            await host.WaitFor(() => host.Main.Exploration!.Leader.X > posAfterSettings.X, "leader walks East again via keyboard");

            host.Main.Notification((int)Node.NotificationWMGoBackRequest);
            await host.WaitFor(() => exitDialog.IsOpen, "exit confirm opened while keyboard held");
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();

            host.SendRaw(Key.Right, pressed: false);
            await host.AwaitUpdates(2);

            var posAfterExitConfirm = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            TapPoint(host.Main.GetViewport(), exitDialog.NoButtonRect.GetCenter());
            await host.WaitFor(() => !exitDialog.IsOpen, "exit confirm closed");
            await host.AwaitUpdates(6);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y)).IsEqual(posAfterExitConfirm);
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    private static void TapPoint(Viewport viewport, Vector2 point)
    {
        SceneRunnerInput.SendTouch(viewport, fingerIndex: 0, point, pressed: true);
        SceneRunnerInput.SendTouch(viewport, fingerIndex: 0, point, pressed: false);
    }

    private static async Task AssertOpenAndCloseFromGearAsync(WorldBoundaryHost host, string context)
    {
        var panel = host.Main.MobileSettingsPanel!;
        AssertThat(panel.IsGearButtonEnabled).IsTrue();
        TapPoint(host.Main.GetViewport(), panel.GearButtonRect.GetCenter());
        await host.WaitFor(() => panel.IsPanelOpen, $"open settings panel during {context}");
        AssertThat(host.Main.IsSimulationHardPaused).IsTrue();

        TapPoint(host.Main.GetViewport(), panel.CloseButtonRect.GetCenter());
        await host.WaitFor(() => !panel.IsPanelOpen, $"close settings panel during {context}");
        AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
    }

    private static void CleanupUserDirectory(string userDir)
    {
        string physical = ProjectSettings.GlobalizePath(userDir);
        if (Directory.Exists(physical))
            Directory.Delete(physical, recursive: true);
    }
}
