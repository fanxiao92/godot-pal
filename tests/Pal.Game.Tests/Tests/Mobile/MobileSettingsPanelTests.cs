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
            AssertThat(host.Main.MobileOuterHud).IsNull();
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
            await host.WaitFor(() => host.Main.MobileSettingsPanel is not null && host.Main.MobileOuterHud is not null, "mobile settings panel & outer hud ready");

            var outerHud = host.Main.MobileOuterHud!;
            var panel = host.Main.MobileSettingsPanel!;
            var layout = host.Main.MobileLayout!.Value;
            AssertThat(outerHud.IsGearButtonVisible).IsTrue();
            AssertThat(outerHud.IsGearButtonEnabled).IsTrue();
            AssertThat(outerHud.SettingsGearRect.Position.X).IsEqualApprox(layout.SettingsGearSlot.X, 0.5f);
            AssertThat(outerHud.SettingsGearRect.Position.Y).IsEqualApprox(layout.SettingsGearSlot.Y, 0.5f);
            AssertThat(outerHud.SettingsGearRect.Size.X).IsEqualApprox(layout.SettingsGearSlot.Width, 0.5f);
            AssertThat(outerHud.SettingsGearRect.Size.Y).IsEqualApprox(layout.SettingsGearSlot.Height, 0.5f);

            // Settings panel sits at root Main above MobileOuterHudRoot (not cropped inside SubViewport) and is hidden when closed
            AssertThat(panel.GetParent()).IsSame(host.Main);
            AssertThat(panel.Visible).IsFalse();
            AssertThat(panel.ZIndex).IsEqual(PalMobileSettingsPanel.PanelZIndex);
            AssertThat(panel.ZIndex).IsGreater(host.Main.MobileOuterHudRoot!.ZIndex);
            AssertThat(panel.IsPanelOpen).IsFalse();
            AssertThat(host.Main.IsMobileSettingsOpen).IsFalse();
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();

            // Under 19.5:9 pillarbox layout, the outer gear moves into the right pillarbox; tapping the old
            // 320x200 in-canvas 16x16 gear corner (311, 10) must NOT open settings (no duplicate gear).
            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1080));
            await host.AwaitUpdates(1);
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, new Vector2(311f, 10f), pressed: true);
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, new Vector2(311f, 10f), pressed: false);
            await host.AwaitUpdates(2);
            AssertThat(panel.IsPanelOpen).IsFalse();
            host.Main.ClearMobileViewportTestOverride();
            await host.AwaitUpdates(1);
            layout = host.Main.MobileLayout!.Value;

            // Emulated mouse click on outer gear button MUST be ignored
            Vector2 gearCenter = outerHud.SettingsGearRect.GetCenter();
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), gearCenter, pressed: true);
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), gearCenter, pressed: false);
            await host.AwaitUpdates(2);
            AssertThat(panel.IsPanelOpen).IsFalse();

            // Native outer screen touch on gear button opens centered 6-row panel rendered with bitmap font (ADR-0015)
            SceneRunnerInput.TapScreenTouch(host.Main, gearCenter, index: 0);
            await host.WaitFor(() => panel.IsPanelOpen, "settings panel opened");

            AssertThat(panel.Visible).IsTrue();
            AssertThat(host.Main.IsMobileSettingsOpen).IsTrue();
            AssertThat(host.Main.IsSimulationHardPaused).IsTrue();
            AssertThat(panel.TextBuffer.DrawnGlyphCount).IsGreaterEqual(30);
            AssertThat(panel.ScreenBackdropRect.Size.X).IsEqualApprox(layout.ScreenWidth, 0.5f);
            AssertThat(panel.ScreenBackdropRect.Size.Y).IsEqualApprox(layout.ScreenHeight, 0.5f);

            // Tap close button ('×') closes panel and restores unpaused state
            Vector2 closeCenter = panel.CloseButtonRect.GetCenter();
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, closeCenter, pressed: true);
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, closeCenter, pressed: false);
            await host.WaitFor(() => !panel.IsPanelOpen, "settings panel closed via close button");
            AssertThat(panel.Visible).IsFalse();
            AssertThat(host.Main.IsMobileSettingsOpen).IsFalse();
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();

            // Re-open and close via tapping dim backdrop outside panel rect
            SceneRunnerInput.TapScreenTouch(host.Main, gearCenter, index: 0);
            await host.WaitFor(() => panel.IsPanelOpen, "settings panel reopened");

            var backdropPoint = new Vector2(4f, 100f);
            AssertThat(panel.PanelRect.HasPoint(backdropPoint)).IsFalse();
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, backdropPoint, pressed: true);
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, backdropPoint, pressed: false);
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
                var outerHud = host.Main.MobileOuterHud!;
                var panel = host.Main.MobileSettingsPanel!;
                Vector2 gearCenter = outerHud.SettingsGearRect.GetCenter();

                host.Tap(Key.Space);
                await host.WaitFor(() => host.Main.IsSceneTransitionFadeActive, "fadeOut active");
                AssertThat(outerHud.IsGearButtonEnabled).IsFalse();

                // Tap outer gear during fade -> MUST NOT open settings panel
                SceneRunnerInput.TapScreenTouch(host.Main, gearCenter, index: 0);
                await host.AwaitUpdates(2);
                AssertThat(panel.IsPanelOpen).IsFalse();
                AssertThat(host.Main.IsMobileSettingsOpen).IsFalse();

                // Wait for fade to finish -> gear re-enables and opens normally
                await host.WaitFor(() => !host.Main.IsSceneTransitionFadeActive, "fadeOut completed", 10000);
                AssertThat(outerHud.IsGearButtonEnabled).IsTrue();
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
            var joyHud = host.Main.MobileOuterJoystickHud!;
            var panel = host.Main.MobileSettingsPanel!;
            var startPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);

            // Start walking East with finger 0 on outer joystick
            var joyDown = new Vector2(joyHud.Region.DefaultCenter.X, joyHud.Region.DefaultCenter.Y);
            float dragDist = joyHud.Region.OuterRadius * 0.9f;
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X > startPos.X && host.Main.Exploration!.Leader.Y > startPos.Y,
                "leader walking East");
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // Tap outer gear with finger 1 while finger 0 is still holding joystick
            Vector2 gearCenter = host.Main.MobileOuterHud!.SettingsGearRect.GetCenter();
            SceneRunnerInput.TapScreenTouch(host.Main, gearCenter, index: 1);
            await host.WaitFor(() => panel.IsPanelOpen, "panel opened mid-walk");

            // Hard pause active + ReleaseSource(Touch) cleared held touch direction and joystick
            AssertThat(host.Main.IsSimulationHardPaused).IsTrue();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat(joyHud.Joystick.IsActive).IsFalse();

            var frozenPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            // Even keyboard input while paused must NOT advance simulation
            host.SendRaw(Key.Right, pressed: true);
            await host.AwaitUpdates(6);
            AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y)).IsEqual(frozenPos);
            host.SendRaw(Key.Right, pressed: false);

            // Audio remains live for real-time preview while paused: step Master Volume down & toggle Music
            SceneRunnerInput.TapTouch(host.Main, panel.MasterVolumeDownRect.GetCenter());
            SceneRunnerInput.TapTouch(host.Main, panel.MusicToggleRect.GetCenter());
            await host.AwaitUpdates(2);
            var audioSnap = host.Main.AudioSnapshot!;
            AssertThat(audioSnap.MasterVolume).IsEqualApprox(0.9, 0.001);
            AssertThat(audioSnap.MusicMuted).IsTrue();
            AssertThat(AudioServer.IsBusMute(0)).IsFalse();

            // Release finger 0 and close panel -> residual edges cleared, simulation resumes cleanly
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown + new Vector2(dragDist, 0f), pressed: false, index: 0);
            SceneRunnerInput.TapTouch(host.Main, panel.CloseButtonRect.GetCenter());
            await host.WaitFor(() => !panel.IsPanelOpen, "panel closed");
            AssertThat(host.Main.IsSimulationHardPaused).IsFalse();
            AssertThat(host.Main.LogicalInput.HasEdge(LogicalKey.Confirm)).IsFalse();
            AssertThat(host.Main.LogicalInput.HasEdge(LogicalKey.Cancel)).IsFalse();
            AssertThat(hud.IsHudActive).IsTrue();
            AssertThat(joyHud.IsHudActive).IsTrue();

            // Verify leader can walk again immediately after resume
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X > frozenPos.X,
                "leader resumes walking after panel close");
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown + new Vector2(dragDist, 0f), pressed: false, index: 0);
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

            var outerHud = host.Main.MobileOuterHud!;
            var panel = host.Main.MobileSettingsPanel!;
            var hud = host.Main.MobileExplorationHud!;
            var window = host.Main.GetWindow();

            // Open panel via outer gear
            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.SettingsGearRect.GetCenter(), index: 0);
            await host.WaitFor(() => panel.IsPanelOpen, "panel open");

            // 1. 虚拟触控 -> 隐藏 (immediately hides exploration HUD, while outer gear remains visible so settings stays reachable)
            SceneRunnerInput.TapTouch(host.Main, panel.TouchHiddenRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.MobileSettings.TouchHudVisibility).IsEqual(TouchHudVisibility.Hidden);
            AssertThat(hud.Visible).IsFalse();
            AssertThat(outerHud.IsGearButtonVisible).IsTrue();

            // 2. 按键透明度 -> 60% (live sync to both exploration HUD and outer fullscreen HUD)
            SceneRunnerInput.TapTouch(host.Main, panel.OpacityRects[1].GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.MobileSettings.TouchHudOpacity).IsEqual(60);
            AssertThat(hud.AppliedOpacity).IsEqualApprox(0.60f, 0.01f);
            AssertThat(outerHud.AppliedOpacity).IsEqualApprox(0.60f, 0.01f);

            // 3. 触觉反馈 -> 关 (stops triggering haptics on subsequent taps)
            SceneRunnerInput.TapTouch(host.Main, panel.HapticsOffRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.MobileSettings.HapticsEnabled).IsFalse();
            int countWhenOff = panel.HapticTriggerCount;

            // 4. 画面缩放 -> 整数像素 (immediately updates Window.ContentScaleStretch)
            SceneRunnerInput.TapTouch(host.Main, panel.ScaleIntegerRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.MobileSettings.ScaleMode).IsEqual(MobileScaleMode.Integer);
            AssertThat(window.ContentScaleMode).IsEqual(Window.ContentScaleModeEnum.Disabled);
            AssertThat(host.Main.MobileLayout!.Value.ScaleMode).IsEqual(MobileScaleMode.Integer);
            AssertThat(panel.HapticTriggerCount).IsEqual(countWhenOff);

            // 5. 声音开关 (merged single row): toggle Music off & SFX off -> synced with AudioHost & System Menu
            SceneRunnerInput.TapTouch(host.Main, panel.MusicToggleRect.GetCenter());
            SceneRunnerInput.TapTouch(host.Main, panel.SoundToggleRect.GetCenter());
            await host.AwaitUpdates(1);
            AssertThat(host.Main.DesktopSettings.MusicMuted).IsTrue();
            AssertThat(host.Main.DesktopSettings.SoundMuted).IsTrue();
            AssertThat(host.Main.AudioSnapshot!.MusicMuted).IsTrue();
            AssertThat(host.Main.AudioSnapshot!.SoundMuted).IsTrue();
            AssertThat(host.Main.Menu!.SystemAudioSettings.MusicMuted).IsTrue();
            AssertThat(host.Main.Menu!.SystemAudioSettings.SoundMuted).IsTrue();

            // 6. 主音量: step down twice (100 -> 80) then up once (80 -> 90) -> synced with AudioHost & System Menu
            SceneRunnerInput.TapTouch(host.Main, panel.MasterVolumeDownRect.GetCenter());
            SceneRunnerInput.TapTouch(host.Main, panel.MasterVolumeDownRect.GetCenter());
            SceneRunnerInput.TapTouch(host.Main, panel.MasterVolumeUpRect.GetCenter());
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
            SceneRunnerInput.TapTouch(host.Main, panel.TouchAutoRect.GetCenter());
            SceneRunnerInput.TapTouch(host.Main, panel.ScaleFractionalRect.GetCenter());
            SceneRunnerInput.TapTouch(host.Main, panel.CloseButtonRect.GetCenter());
            await host.WaitFor(() => !panel.IsPanelOpen, "panel closed");
            AssertThat(window.ContentScaleMode).IsEqual(Window.ContentScaleModeEnum.Disabled);
            AssertThat(host.Main.MobileLayout!.Value.ScaleMode).IsEqual(MobileScaleMode.Fractional);
            AssertThat(host.Main.MobileOuterHud!.IsContextActionVisible).IsTrue();
            AssertThat(host.Main.MobileOuterHud!.AppliedOpacity).IsEqualApprox(0.60f, 0.01f);
            AssertThat(host.Main.MobileOuterJoystickHud!.Visible).IsTrue();
            AssertThat(host.Main.MobileOuterJoystickHud!.AppliedOpacity).IsEqualApprox(0.60f, 0.01f);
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

            SceneRunnerInput.TapScreenTouch(host.Main, host.Main.MobileOuterHud!.SettingsGearRect.GetCenter(), index: 0);
            await host.WaitFor(() => panel.IsPanelOpen, "settings opened while keyboard held");
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();

            host.SendRaw(Key.Right, pressed: false);
            await host.AwaitUpdates(2);

            var posAfterSettings = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            SceneRunnerInput.TapTouch(host.Main, panel.CloseButtonRect.GetCenter());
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
            SceneRunnerInput.TapTouch(host.Main, exitDialog.NoButtonRect.GetCenter());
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

    [TestCase(Timeout = 25000)]
    public async Task Ultrawide_19_5_9_and_tablet_4_3_place_outer_gear_in_right_safe_area_keep_modals_uncropped_and_avoid_battle_hud_overlap()
    {
        const string battleCommandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(battleCommandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-707-layouts-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileOuterHud is not null && host.Main.MobileExplorationHud is { IsHudActive: true }, "mobile ready");

            var outerHud = host.Main.MobileOuterHud!;
            var settingsPanel = host.Main.MobileSettingsPanel!;
            var exitDialog = host.Main.MobileExitConfirmDialog!;

            // 1. 19.5:9 ultrawide phone with left camera cutout (2340x1080, safeArea=(110, 0, 2230, 1080))
            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1080));
            await host.AwaitUpdates(1);

            var wideLayout = host.Main.MobileLayout!.Value;
            Rect2 wideGear = outerHud.SettingsGearRect;
            AssertThat(wideGear.Size.X).IsGreaterEqual(48f);
            AssertThat(wideGear.Size.Y).IsGreaterEqual(48f);
            // Gear sits inside right pillarbox (completely outside GameRect) and inside SafeArea
            AssertThat(wideGear.Position.X).IsGreaterEqual(wideLayout.GameRect.Right);
            AssertThat(wideGear.End.X).IsLessEqual(wideLayout.SafeArea.Right);
            AssertThat(wideGear.Position.Y).IsGreaterEqual(wideLayout.SafeArea.Y);
            AssertThat(wideGear.End.Y).IsLessEqual(wideLayout.SafeArea.Bottom);

            // Tapping outer gear in right pillarbox opens settings panel
            SceneRunnerInput.TapScreenTouch(host.Main, wideGear.GetCenter(), index: 0);
            await host.WaitFor(() => settingsPanel.IsPanelOpen, "settings opened on 19.5:9");
            AssertThat(settingsPanel.GetParent()).IsSame(host.Main);
            AssertThat(settingsPanel.ZIndex).IsGreater(host.Main.MobileOuterHudRoot!.ZIndex);
            AssertThat(settingsPanel.ScreenBackdropRect.Position).IsEqual(Vector2.Zero);
            AssertThat(settingsPanel.ScreenBackdropRect.Size).IsEqual(new Vector2(2340f, 1080f));

            // Switching to Integer scale mode live updates GameRect & modal viewport rect immediately
            SceneRunnerInput.TapTouch(host.Main, settingsPanel.ScaleIntegerRect.GetCenter());
            await host.AwaitUpdates(1);
            var integerWideLayout = host.Main.MobileLayout!.Value;
            AssertThat(integerWideLayout.ScaleMode).IsEqual(MobileScaleMode.Integer);
            AssertThat(settingsPanel.ModalViewportRect.Position.X).IsEqualApprox(integerWideLayout.GameRect.X, 0.5f);
            AssertThat(settingsPanel.ModalViewportRect.Size.X).IsEqualApprox(integerWideLayout.GameRect.Width, 0.5f);
            AssertThat(settingsPanel.ScreenBackdropRect.Size).IsEqual(new Vector2(2340f, 1080f));

            // Restore Fractional mode, then tap left pillarbox dim backdrop to close settings
            SceneRunnerInput.TapTouch(host.Main, settingsPanel.ScaleFractionalRect.GetCenter());
            await host.AwaitUpdates(1);
            SceneRunnerInput.TapScreenTouch(host.Main, new Vector2(50f, 540f), index: 0);
            await host.WaitFor(() => !settingsPanel.IsPanelOpen, "settings closed via pillarbox backdrop");

            // Exit confirm dialog also sits at root Main above settings panel and covers full 2340x1080 backdrop
            host.Main.Notification((int)Node.NotificationWMGoBackRequest);
            await host.WaitFor(() => exitDialog.IsOpen, "exit confirm opened on 19.5:9");
            AssertThat(exitDialog.GetParent()).IsSame(host.Main);
            AssertThat(exitDialog.ZIndex).IsGreater(settingsPanel.ZIndex);
            AssertThat(exitDialog.ScreenBackdropRect.Size).IsEqual(new Vector2(2340f, 1080f));
            SceneRunnerInput.TapTouch(host.Main, exitDialog.NoButtonRect.GetCenter());
            await host.WaitFor(() => !exitDialog.IsOpen, "exit confirm closed on 19.5:9");

            // 2. 4:3 non-pillarbox tablet (1024x768) -> outer gear docks cleanly inside right safe area top
            host.Main.SetMobileViewportTestOverride(new Vector2I(1024, 768), new Rect2I(0, 0, 1024, 768));
            await host.AwaitUpdates(1);
            var tabletLayout = host.Main.MobileLayout!.Value;
            Rect2 tabletGear = outerHud.SettingsGearRect;
            AssertThat(tabletGear.Size.X).IsGreaterEqual(36f);
            AssertThat(tabletGear.Position.X).IsGreaterEqual(tabletLayout.SafeArea.X);
            AssertThat(tabletGear.End.X).IsLessEqual(tabletLayout.SafeArea.Right);
            AssertThat(tabletGear.Position.Y).IsGreaterEqual(tabletLayout.SafeArea.Y);

            SceneRunnerInput.TapScreenTouch(host.Main, tabletGear.GetCenter(), index: 0);
            await host.WaitFor(() => settingsPanel.IsPanelOpen, "settings opened on 4:3 tablet");
            SceneRunnerInput.TapTouch(host.Main, settingsPanel.CloseButtonRect.GetCenter());
            await host.WaitFor(() => !settingsPanel.IsPanelOpen, "settings closed on 4:3 tablet");

            // 3. Enter battle on 19.5:9 -> outer gear stays in right pillarbox, zero overlap with battle HUD buttons, and opens settings cleanly
            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1080));
            await host.AwaitUpdates(1);
            host.Tap(Key.Space);
            await host.WaitFor(() => host.Main.WorldBattleActive && host.Main.MobileBattleHud is not null, "battle active");

            Rect2 battleGear = outerHud.SettingsGearRect;
            var battleLayout = host.Main.MobileLayout!.Value;
            var battleGameRect = new Rect2(battleLayout.GameRect.X, battleLayout.GameRect.Y, battleLayout.GameRect.Width, battleLayout.GameRect.Height);
            AssertThat(battleGear.Intersects(battleGameRect)).IsFalse();
            await AssertOpenAndCloseFromGearAsync(host, "19.5:9-battle");
            AssertThat(host.Main.WorldBattleActive).IsTrue();

            // 4. Active battle under 16:10 (1120x700) and 4:3 (1024x768) tablet layouts -> outer gear never overlaps PartyCard[2] or DrawerBackRect
            var partyCard2Logical = new Rect2(198f, 2f, 96f, 22f);
            var drawerBackLogical = new Rect2(288f, 25f, 28f, 18f);

            foreach (var (size, label) in new[]
            {
                (new Vector2I(1120, 700), "16:10-tablet-battle"),
                (new Vector2I(1024, 768), "4:3-tablet-battle"),
            })
            {
                host.Main.SetMobileViewportTestOverride(size, new Rect2I(0, 0, size.X, size.Y));
                await host.AwaitUpdates(1);
                var tabBattleLayout = host.Main.MobileLayout!.Value;
                Rect2 tabBattleGear = outerHud.SettingsGearRect;
                LayoutPoint tl = tabBattleLayout.MapScreenToGameCanvasUnclamped(tabBattleGear.Position.X, tabBattleGear.Position.Y);
                LayoutPoint br = tabBattleLayout.MapScreenToGameCanvasUnclamped(tabBattleGear.End.X, tabBattleGear.End.Y);
                var gearLogical = new Rect2(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
                AssertThat(gearLogical.Intersects(partyCard2Logical)).IsFalse();
                AssertThat(gearLogical.Intersects(drawerBackLogical)).IsFalse();
                await AssertOpenAndCloseFromGearAsync(host, label);
                AssertThat(host.Main.WorldBattleActive).IsTrue();
            }
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Touch_cancel_releases_all_touch_slots_atomically_with_zero_stuck_input()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 512, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-707-cancel-{fixture.Guid}";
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
            var joyDown = new Vector2(joyHud.Region.DefaultCenter.X, joyHud.Region.DefaultCenter.Y);
            float dragDist = joyHud.Region.OuterRadius * 0.9f;
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.AwaitUpdates(2);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // System touch cancel on finger 0 -> atomically clears touch slot and outer joystick
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown + new Vector2(dragDist, 0f), pressed: false, index: 0, canceled: true);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat(joyHud.Joystick.IsActive).IsFalse();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Hud_scale_presets_live_resize_outer_hud_and_joystick_persist_across_restart_and_leave_desktop_untouched()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-723-hud-scale-{fixture.Guid}";
        string settingsPath = $"{root}/settings.json";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var viewportSize = new Vector2I(2560, 1600);
            var safeArea = new Rect2I(0, 0, 2560, 1600);
            const int testDpi = 280;

            float btn130Width;
            float joy130Radius;

            // Part A: Live hot-apply via 7-row bitmap-font Mobile Settings Panel (85% / 100% / 115% / 130%)
            var androidConfig = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: settingsPath,
                platformOverride: RuntimePlatform.Android);

            using (var host = new WorldBoundaryHost(androidConfig))
            {
                await host.WaitFor(
                    () => host.Main.MobileSettingsPanel is not null
                        && host.Main.MobileOuterHud is not null
                        && host.Main.MobileOuterJoystickHud is not null
                        && host.Main.MobileExplorationHud is { IsHudActive: true },
                    "mobile hud and settings panel ready");

                host.Main.SetMobileViewportTestOverride(viewportSize, safeArea, dpi: testDpi);
                await host.AwaitUpdates(1);

                var panel = host.Main.MobileSettingsPanel!;
                var outerHud = host.Main.MobileOuterHud!;
                var joyHud = host.Main.MobileOuterJoystickHud!;

                // Verify 7-row panel geometry fits inside 320x200 with backdrop margin and non-overlapping HUD scale buttons
                AssertThat(panel.PanelRect.Position.X).IsGreater(0f);
                AssertThat(panel.PanelRect.Position.Y).IsGreater(0f);
                AssertThat(panel.PanelRect.End.X).IsLess(320f);
                AssertThat(panel.PanelRect.End.Y).IsLess(200f);
                AssertThat(panel.HudScaleRects.Length).IsEqual(4);
                foreach (Rect2 rect in panel.HudScaleRects)
                {
                    AssertThat(panel.PanelRect.Encloses(rect)).IsTrue();
                    AssertThat(rect.Position.Y).IsGreater(panel.OpacityRects[0].End.Y);
                    AssertThat(rect.End.Y).IsLess(panel.HapticsOnRect.Position.Y);
                }

                // Baseline 100%
                AssertThat(host.Main.MobileSettings.TouchHudScalePercent).IsEqual(100);
                LayoutRect gameRect100 = host.Main.MobileLayout!.Value.GameRect;
                float btn100Width = outerHud.ContextActionRect.Size.X;
                float interact100Width = outerHud.InteractActionRect.Size.X;
                float joy100Radius = joyHud.Region.OuterRadius;

                // Open settings panel via outer gear and verify ADR-0015 bitmap font glyph rendering
                SceneRunnerInput.TapScreenTouch(host.Main, outerHud.SettingsGearRect.GetCenter(), index: 0);
                await host.WaitFor(() => panel.IsPanelOpen, "settings panel opened");
                AssertThat(panel.TextBuffer.DrawnGlyphCount).IsGreaterEqual(40);

                // Tap 85% -> shrinks outer buttons & outer joystick immediately without restart
                SceneRunnerInput.TapTouch(host.Main, panel.HudScaleRects[0].GetCenter());
                await host.AwaitUpdates(1);
                AssertThat(host.Main.MobileSettings.TouchHudScalePercent).IsEqual(85);
                float btn85Width = outerHud.ContextActionRect.Size.X;
                float interact85Width = outerHud.InteractActionRect.Size.X;
                float joy85Radius = joyHud.Region.OuterRadius;
                AssertThat(btn85Width).IsLess(btn100Width);
                AssertThat(interact85Width).IsLess(interact100Width);
                AssertThat(joy85Radius).IsLess(joy100Radius);
                AssertThat(host.Main.MobileLayout!.Value.GameRect).IsEqual(gameRect100);

                // Tap 115% -> grows beyond 100%
                SceneRunnerInput.TapTouch(host.Main, panel.HudScaleRects[2].GetCenter());
                await host.AwaitUpdates(1);
                AssertThat(host.Main.MobileSettings.TouchHudScalePercent).IsEqual(115);
                float btn115Width = outerHud.ContextActionRect.Size.X;
                float interact115Width = outerHud.InteractActionRect.Size.X;
                float joy115Radius = joyHud.Region.OuterRadius;
                AssertThat(btn115Width).IsGreater(btn100Width);
                AssertThat(interact115Width).IsGreater(interact100Width);
                AssertThat(joy115Radius).IsGreater(joy100Radius);
                AssertThat(host.Main.MobileLayout!.Value.GameRect).IsEqual(gameRect100);

                // Tap 130% -> grows beyond 115% and persists immediately to settings.json
                SceneRunnerInput.TapTouch(host.Main, panel.HudScaleRects[3].GetCenter());
                await host.AwaitUpdates(1);
                AssertThat(host.Main.MobileSettings.TouchHudScalePercent).IsEqual(130);
                btn130Width = outerHud.ContextActionRect.Size.X;
                float interact130Width = outerHud.InteractActionRect.Size.X;
                joy130Radius = joyHud.Region.OuterRadius;
                AssertThat(btn130Width).IsGreater(btn115Width);
                AssertThat(interact130Width).IsGreater(interact115Width);
                AssertThat(joy130Radius).IsGreater(joy115Radius);
                AssertThat(joyHud.Region.Zone.Width).IsGreater(0f);
                AssertThat(host.Main.MobileLayout!.Value.GameRect).IsEqual(gameRect100);

                using (JsonDocument doc = JsonDocument.Parse(FileAccess.GetFileAsString(settingsPath)))
                {
                    AssertThat(doc.RootElement.GetProperty("mobile").GetProperty("touchHudScalePercent").GetInt32()).IsEqual(130);
                }

                // Also verify live strictly-monotonic resize on a mainstream 1080p phone viewport (2340x1080 @ 420 dpi)
                host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1040), dpi: 420);
                await host.AwaitUpdates(1);
                LayoutRect phoneGameRect = host.Main.MobileLayout!.Value.GameRect;

                SceneRunnerInput.TapTouch(host.Main, panel.HudScaleRects[0].GetCenter());
                await host.AwaitUpdates(1);
                float phoneBtn85 = outerHud.ContextActionRect.Size.X;
                float phoneJoy85 = joyHud.Region.OuterRadius;

                SceneRunnerInput.TapTouch(host.Main, panel.HudScaleRects[1].GetCenter());
                await host.AwaitUpdates(1);
                float phoneBtn100 = outerHud.ContextActionRect.Size.X;
                float phoneJoy100 = joyHud.Region.OuterRadius;

                SceneRunnerInput.TapTouch(host.Main, panel.HudScaleRects[2].GetCenter());
                await host.AwaitUpdates(1);
                float phoneBtn115 = outerHud.ContextActionRect.Size.X;
                float phoneJoy115 = joyHud.Region.OuterRadius;

                SceneRunnerInput.TapTouch(host.Main, panel.HudScaleRects[3].GetCenter());
                await host.AwaitUpdates(1);
                float phoneBtn130 = outerHud.ContextActionRect.Size.X;
                float phoneJoy130 = joyHud.Region.OuterRadius;

                AssertThat(phoneBtn85).IsLess(phoneBtn100);
                AssertThat(phoneBtn100).IsLess(phoneBtn115);
                AssertThat(phoneBtn115).IsLess(phoneBtn130);
                AssertThat(phoneJoy85).IsLess(phoneJoy100);
                AssertThat(phoneJoy100).IsLess(phoneJoy115);
                AssertThat(phoneJoy115).IsLess(phoneJoy130);
                AssertThat(host.Main.MobileLayout!.Value.GameRect).IsEqual(phoneGameRect);

                SceneRunnerInput.TapTouch(host.Main, panel.CloseButtonRect.GetCenter());
                await host.WaitFor(() => !panel.IsPanelOpen, "settings panel closed");
            }

            // Part B: Restart Android host -> persisted 130% HUD scale loads and applies automatically
            using (var restarted = new WorldBoundaryHost(androidConfig))
            {
                await restarted.WaitFor(
                    () => restarted.Main.MobileOuterHud is not null && restarted.Main.MobileOuterJoystickHud is not null,
                    "restarted mobile host ready");

                restarted.Main.SetMobileViewportTestOverride(viewportSize, safeArea, dpi: testDpi);
                await restarted.AwaitUpdates(1);

                AssertThat(restarted.Main.MobileSettings.TouchHudScalePercent).IsEqual(130);
                AssertThat(restarted.Main.MobileOuterHud!.ContextActionRect.Size.X).IsEqualApprox(btn130Width, 0.5f);
                AssertThat(restarted.Main.MobileOuterJoystickHud!.Region.OuterRadius).IsEqualApprox(joy130Radius, 0.5f);
            }

            // Part C: Desktop platform ignores mobile touchHudScalePercent and remains zero-change
            var desktopConfig = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: settingsPath,
                platformOverride: RuntimePlatform.Desktop);

            using (var desktop = new WorldBoundaryHost(desktopConfig))
            {
                await desktop.WaitFor(() => desktop.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "desktop ready");

                AssertThat(desktop.Main.IsMobilePlatform).IsFalse();
                AssertThat(desktop.Main.MobileLayout).IsNull();
                AssertThat(desktop.Main.MobileOuterHud).IsNull();
                AssertThat(desktop.Main.MobileOuterJoystickHud).IsNull();
                AssertThat(desktop.Main.MobileSettingsPanel).IsNull();
                AssertThat(desktop.Main.GetWindow().ContentScaleStretch).IsEqual(Window.ContentScaleStretchEnum.Integer);
            }

            // Part D: Legacy 3-section settings.json missing touchHudScalePercent falls back cleanly to 100%
            string legacySettingsPath = $"{root}/legacy-settings.json";
            File.WriteAllText(
                ProjectSettings.GlobalizePath(legacySettingsPath),
                """{"common":{"masterVolume":1.0},"pc":{"fullscreen":false},"mobile":{"touchHudVisibility":"auto","touchHudOpacity":80,"hapticsEnabled":true,"scaleMode":"fractional"}}""");
            var legacyConfig = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: legacySettingsPath,
                platformOverride: RuntimePlatform.Android);

            using (var legacyHost = new WorldBoundaryHost(legacyConfig))
            {
                await legacyHost.WaitFor(() => legacyHost.Main.MobileOuterHud is not null, "legacy mobile host ready");
                AssertThat(legacyHost.Main.MobileSettings.TouchHudScalePercent).IsEqual(100);
            }
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    private static async Task AssertOpenAndCloseFromGearAsync(WorldBoundaryHost host, string context)
    {
        var outerHud = host.Main.MobileOuterHud!;
        var panel = host.Main.MobileSettingsPanel!;
        AssertThat(outerHud.IsGearButtonEnabled).IsTrue();
        SceneRunnerInput.TapScreenTouch(host.Main, outerHud.SettingsGearRect.GetCenter(), index: 0);
        await host.WaitFor(() => panel.IsPanelOpen, $"open settings panel during {context}");
        AssertThat(host.Main.IsSimulationHardPaused).IsTrue();

        SceneRunnerInput.TapTouch(host.Main, panel.CloseButtonRect.GetCenter());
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
