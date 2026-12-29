using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Settings;
using Pal.Game.Tests.Synthetic;
using Pal.Game.UI;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.Mobile;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Mobile")]
public sealed class MobilePlatformAndScalingTests
{
    [TestCase(Timeout = 20000)]
    public async Task Desktop_default_stays_desktop_with_integer_scaling_and_zero_touch_hud()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-663-desktop-{fixture.Guid}";
        string settingsPath = $"{root}/settings.json";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));

        try
        {
            var config = fixture.CreateConfiguration(
                language: "en",
                saveDirectory: $"{root}/saves",
                battleSeed: 1,
                settingsPath: settingsPath);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "desktop startup");

            AssertThat(host.Main.ActivePlatform).IsEqual(RuntimePlatform.Desktop);
            AssertThat(host.Main.IsMobilePlatform).IsFalse();
            AssertThat(host.Main.MobileGameSubViewport).IsNull();
            AssertThat(host.Main.MobileGameDisplayRect).IsNull();
            AssertThat(host.Main.MobileOuterHudRoot).IsNull();
            AssertThat(host.Main.MobileLayout).IsNull();

            var window = host.Main.GetWindow();
            var oldSize = window.Size;
            var oldStretch = window.ContentScaleStretch;
            try
            {
                window.Size = new Vector2I(901, 701);
                await host.AwaitUpdates(3);

                AssertThat(window.GetVisibleRect().Size).IsEqual(new Vector2(320, 200));
                AssertThat(window.ContentScaleMode).IsEqual(Window.ContentScaleModeEnum.Viewport);
                AssertThat(window.ContentScaleAspect).IsEqual(Window.ContentScaleAspectEnum.Keep);
                AssertThat(window.ContentScaleStretch).IsEqual(Window.ContentScaleStretchEnum.Integer);

                var transform = window.GetFinalTransform();
                AssertThat(transform.X).IsEqual(new Vector2(2, 0));
                AssertThat(transform.Y).IsEqual(new Vector2(0, 2));
                AssertThat(transform.Origin).IsEqual(new Vector2(131, 151));
            }
            finally
            {
                window.Size = oldSize;
                window.ContentScaleStretch = oldStretch;
            }
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_platform_defaults_to_fractional_16_10_scaling_and_persists_scale_mode_switch()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-663-android-{fixture.Guid}";
        string settingsPath = $"{root}/settings.json";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));

        try
        {
            var config = fixture.CreateConfiguration(
                language: "en",
                saveDirectory: $"{root}/saves",
                battleSeed: 1,
                settingsPath: settingsPath,
                platformOverride: RuntimePlatform.Android);

            using (var host = new WorldBoundaryHost(config))
            {
                await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "android startup");

                AssertThat(host.Main.ActivePlatform).IsEqual(RuntimePlatform.Android);
                AssertThat(host.Main.IsMobilePlatform).IsTrue();
                AssertThat(host.Main.MobileSettings).IsEqual(MobileSettings.Default);

                var window = host.Main.GetWindow();
                var oldSize = window.Size;
                try
                {
                    AssertThat(window.ContentScaleMode).IsEqual(Window.ContentScaleModeEnum.Disabled);
                    AssertThat(host.Main.MobileGameSubViewport).IsNotNull();
                    AssertThat(host.Main.MobileGameSubViewport!.Size).IsEqual(new Vector2I(320, 200));
                    AssertThat(host.Main.MobileGameSubViewport!.CanvasItemDefaultTextureFilter)
                        .IsEqual(Viewport.DefaultCanvasItemTextureFilter.Nearest);
                    AssertThat(host.Main.MobileGameSubViewport!.HandleInputLocally).IsFalse();
                    AssertThat(host.Main.MobileGameDisplayRect).IsNotNull();
                    AssertThat(host.Main.MobileGameDisplayRect!.TextureFilter).IsEqual(CanvasItem.TextureFilterEnum.Nearest);
                    AssertThat(host.Main.MobileOuterHudRoot).IsNotNull();

                    // Exact 16:10 non-integer size (3.5x): fills 100% with zero margins.
                    window.Size = new Vector2I(1120, 700);
                    await host.AwaitUpdates(3);
                    AssertThat(host.Main.MobileLayout).IsNotNull();
                    var fillLayout = host.Main.MobileLayout!.Value;
                    AssertThat(fillLayout.Scale).IsEqualApprox(3.5f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Position.X).IsEqualApprox(0f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Position.Y).IsEqualApprox(0f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Size.X).IsEqualApprox(1120f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Size.Y).IsEqualApprox(700f, 0.001f);

                    // Wider aspect ratio (1100x500): keeps 16:10 (2.5x -> 800x500) with symmetric pillarbox (150px each side).
                    window.Size = new Vector2I(1100, 500);
                    await host.AwaitUpdates(3);
                    var pillarboxLayout = host.Main.MobileLayout!.Value;
                    AssertThat(pillarboxLayout.Scale).IsEqualApprox(2.5f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Position.X).IsEqualApprox(150f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Position.Y).IsEqualApprox(0f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Size.X).IsEqualApprox(800f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Size.Y).IsEqualApprox(500f, 0.001f);

                    // Switch to integer scale mode at runtime and verify immediate display rect update + persistence.
                    var write = host.Main.UpdateMobileSettings(
                        host.Main.MobileSettings with { ScaleMode = MobileScaleMode.Integer, TouchHudOpacity = 60 });
                    AssertThat(write.Published).IsTrue();
                    await host.AwaitUpdates(3);
                    var integerLayout = host.Main.MobileLayout!.Value;
                    AssertThat(integerLayout.ScaleMode).IsEqual(MobileScaleMode.Integer);
                    AssertThat(integerLayout.Scale).IsEqualApprox(2f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Position.X).IsEqualApprox(230f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Position.Y).IsEqualApprox(50f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Size.X).IsEqualApprox(640f, 0.001f);
                    AssertThat(host.Main.MobileGameDisplayRect!.Size.Y).IsEqualApprox(400f, 0.001f);
                }
                finally
                {
                    window.Size = oldSize;
                }
            }

            // Fresh Android session restores persisted integer scale mode and opacity.
            using (var restarted = new WorldBoundaryHost(config))
            {
                await restarted.WaitFor(() => restarted.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "android restart");
                AssertThat(restarted.Main.MobileSettings.ScaleMode).IsEqual(MobileScaleMode.Integer);
                AssertThat(restarted.Main.MobileSettings.TouchHudOpacity).IsEqual(60);
                AssertThat(restarted.Main.GetWindow().ContentScaleMode).IsEqual(Window.ContentScaleModeEnum.Disabled);
                AssertThat(restarted.Main.MobileLayout!.Value.ScaleMode).IsEqual(MobileScaleMode.Integer);
            }
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Legacy_flat_settings_migrate_losslessly_on_load_and_write_three_section_schema()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-663-migrate-{fixture.Guid}";
        string settingsPath = $"{root}/settings.json";
        string diskPath = ProjectSettings.GlobalizePath(settingsPath);
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));

        try
        {
            const string legacyJson = """
                {
                  "masterVolume": 0.7,
                  "bgmVolume": 0.5,
                  "sfxVolume": 0.3,
                  "musicMuted": true,
                  "soundMuted": false,
                  "fullscreen": true
                }
                """;
            File.WriteAllText(diskPath, legacyJson);

            var config = fixture.CreateConfiguration(
                language: "en",
                saveDirectory: $"{root}/saves",
                battleSeed: 1,
                settingsPath: settingsPath,
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "migration startup");

            AssertThat(host.Main.DesktopSettings.MasterVolumePercent).IsEqual(70);
            AssertThat(host.Main.DesktopSettings.BgmVolumePercent).IsEqual(50);
            AssertThat(host.Main.DesktopSettings.SfxVolumePercent).IsEqual(30);
            AssertThat(host.Main.DesktopSettings.MusicMuted).IsTrue();
            AssertThat(host.Main.DesktopSettings.SoundMuted).IsFalse();
            AssertThat(host.Main.DesktopSettings.Fullscreen).IsTrue();
            AssertThat(host.Main.MobileSettings).IsEqual(MobileSettings.Default);
            AssertThat(host.Main.GetWindow().ContentScaleMode).IsEqual(Window.ContentScaleModeEnum.Disabled);
            AssertThat(host.Main.MobileLayout!.Value.ScaleMode).IsEqual(MobileScaleMode.Fractional);

            // Saving updates disk file to 3-section schema while keeping migrated common + pc values intact.
            var write = host.Main.UpdateMobileSettings(host.Main.MobileSettings with { HapticsEnabled = false });
            AssertThat(write.Published).IsTrue();

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(diskPath));
            JsonElement jsonRoot = doc.RootElement;
            AssertThat(jsonRoot.GetProperty("common").GetProperty("masterVolume").GetDouble()).IsEqualApprox(0.7, 0.001);
            AssertThat(jsonRoot.GetProperty("common").GetProperty("musicMuted").GetBoolean()).IsTrue();
            AssertThat(jsonRoot.GetProperty("pc").GetProperty("fullscreen").GetBoolean()).IsTrue();
            AssertThat(jsonRoot.GetProperty("mobile").GetProperty("hapticsEnabled").GetBoolean()).IsFalse();
            AssertThat(jsonRoot.GetProperty("mobile").GetProperty("scaleMode").GetString()).IsEqual("fractional");
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_dual_layer_layout_handles_19_5_by_9_cutout_and_4_3_tablet_via_test_seam()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var config = fixture.CreateConfiguration(
            language: "en",
            battleSeed: 1,
            platformOverride: RuntimePlatform.Android);

        using var host = new WorldBoundaryHost(config);
        await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "android startup");

        // Inject 19.5:9 cutout phone (2340x1080 with 110px left camera cutout & 40px bottom gesture bar)
        host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1040));

        var phoneLayout = host.Main.MobileLayout!.Value;
        AssertThat(phoneLayout.GameRect.X).IsEqualApprox(306f, 0.01f);
        AssertThat(phoneLayout.GameRect.Y).IsEqualApprox(0f, 0.01f);
        AssertThat(phoneLayout.GameRect.Width).IsEqualApprox(1728f, 0.01f);
        AssertThat(phoneLayout.GameRect.Height).IsEqualApprox(1080f, 0.01f);
        AssertThat(host.Main.MobileGameDisplayRect!.Position).IsEqual(new Vector2(306f, 0f));
        AssertThat(host.Main.MobileGameDisplayRect!.Size).IsEqual(new Vector2(1728f, 1080f));
        AssertThat(phoneLayout.LeftJoystick.DefaultCenter.X - phoneLayout.LeftJoystick.OuterRadius >= 110f).IsTrue();
        AssertThat(phoneLayout.LeftJoystick.DefaultCenter.X + phoneLayout.LeftJoystick.OuterRadius > 306f).IsTrue();
        AssertThat(phoneLayout.LeftJoystick.Zone.X >= 110f).IsTrue();
        AssertThat(phoneLayout.LeftJoystick.Zone.Bottom <= 1040f).IsTrue();
        AssertThat(phoneLayout.SettingsGearSlot.X >= phoneLayout.GameRect.Right).IsTrue();
        AssertThat(phoneLayout.InteractActionSlot.Bottom <= 1040f).IsTrue();

        // Inject 4:3 tablet (1024x768)
        host.Main.SetMobileViewportTestOverride(new Vector2I(1024, 768), new Rect2I(0, 24, 1024, 720));
        var tabletLayout = host.Main.MobileLayout!.Value;
        AssertThat(tabletLayout.GameRect.X).IsEqualApprox(0f, 0.01f);
        AssertThat(tabletLayout.GameRect.Y).IsEqualApprox(64f, 0.01f);
        AssertThat(tabletLayout.GameRect.Width).IsEqualApprox(1024f, 0.01f);
        AssertThat(tabletLayout.GameRect.Height).IsEqualApprox(640f, 0.01f);
        AssertThat(tabletLayout.HasSidePillarbox).IsFalse();
        AssertThat(tabletLayout.SettingsGearSlot.Right <= 1024f).IsTrue();
        AssertThat(tabletLayout.InteractActionSlot.Bottom <= 744f).IsTrue();

        host.Main.ClearMobileViewportTestOverride();
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_left_joystick_adapts_across_ample_pillarbox_deep_cutout_narrow_18_9_and_tablets()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var config = fixture.CreateConfiguration(
            language: "en",
            battleSeed: 1,
            platformOverride: RuntimePlatform.Android);

        using var host = new WorldBoundaryHost(config);
        await host.WaitFor(
            () => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring } && host.Main.ActiveWorldTransition is null,
            "android startup");

        var outerHud = host.Main.MobileOuterHud!;
        var joyHud = host.Main.MobileOuterJoystickHud!;

        static void AssertJoystickContainedAndDisjoint(
            MobileViewportLayoutResult layout,
            MobileJoystickRegion region,
            PalMobileOuterHud hud)
        {
            AssertThat(region.DefaultCenter.X - region.OuterRadius).IsGreaterEqual(layout.SafeArea.X - 0.01f);
            AssertThat(region.DefaultCenter.X + region.OuterRadius).IsLessEqual(layout.SafeArea.Right + 0.01f);
            AssertThat(region.DefaultCenter.Y - region.OuterRadius).IsGreaterEqual(layout.SafeArea.Y - 0.01f);
            AssertThat(region.DefaultCenter.Y + region.OuterRadius).IsLessEqual(layout.SafeArea.Bottom + 0.01f);
            AssertThat(region.Zone.X).IsGreaterEqual(layout.SafeArea.X - 0.01f);
            AssertThat(region.Zone.Y).IsGreaterEqual(layout.SafeArea.Y - 0.01f);
            AssertThat(region.Zone.Right).IsLessEqual(layout.SafeArea.Right + 0.01f);
            AssertThat(region.Zone.Bottom).IsLessEqual(layout.SafeArea.Bottom + 0.01f);

            var zoneRect = new Rect2(region.Zone.X, region.Zone.Y, region.Zone.Width, region.Zone.Height);
            AssertThat(zoneRect.Intersects(hud.SettingsGearRect)).IsFalse();
            AssertThat(zoneRect.Intersects(hud.ContextActionRect)).IsFalse();
            AssertThat(zoneRect.Intersects(hud.InteractActionRect)).IsFalse();
        }

        // 1. Ultrawide with ample left pillarbox (21:9 2520x1080 @ 420 dpi, 396px left pillarbox)
        // -> centered in left pillarbox with zero GameRect overlap
        host.Main.SetMobileViewportTestOverride(new Vector2I(2520, 1080), new Rect2I(0, 0, 2520, 1040), dpi: 420);
        await host.AwaitUpdates(1);
        var ultrawideLayout = host.Main.MobileLayout!.Value;
        MobileJoystickRegion ultrawideJoy = joyHud.Region;
        const float dp420 = 420f / 160f;
        AssertThat(ultrawideJoy.DefaultCenter.X).IsEqualApprox(ultrawideLayout.GameRect.X * 0.5f, 0.5f);
        AssertThat(ultrawideJoy.DefaultCenter.X + ultrawideJoy.OuterRadius).IsLessEqual(ultrawideLayout.GameRect.X);
        AssertThat(ultrawideJoy.Zone.Right).IsLessEqual(ultrawideLayout.GameRect.X + 0.01f);
        AssertThat(ultrawideJoy.OuterRadius / dp420).IsBetween(58f, 92f);
        AssertJoystickContainedAndDisjoint(ultrawideLayout, ultrawideJoy, outerHud);

        // 2. Deep cutout 19.5:9 phone (2340x1080, 110px left cutout -> 196px usable pillarbox @ 420 dpi)
        // -> keeps comfortable radius, overlays left edge of GameRect, strictly inside SafeArea
        host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1040), dpi: 420);
        await host.AwaitUpdates(1);
        var cutoutLayout = host.Main.MobileLayout!.Value;
        MobileJoystickRegion cutoutJoy = joyHud.Region;
        AssertThat(cutoutJoy.OuterRadius / dp420).IsBetween(58f, 92f);
        AssertThat(cutoutJoy.OuterRadius * 2f).IsGreater(196f);
        AssertThat(cutoutJoy.DefaultCenter.X + cutoutJoy.OuterRadius).IsGreater(cutoutLayout.GameRect.X);
        AssertJoystickContainedAndDisjoint(cutoutLayout, cutoutJoy, outerHud);

        // Live drag + spring-back on semi-overlaid joystick works cleanly while GameRect mapping stays exact
        var down = new Vector2(cutoutJoy.DefaultCenter.X, cutoutJoy.DefaultCenter.Y);
        SceneRunnerInput.SendScreenTouch(host.Main, down, pressed: true, index: 0);
        SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, down + new Vector2(cutoutJoy.OuterRadius * 0.85f, 0f));
        await host.AwaitUpdates(2);
        AssertThat(joyHud.Joystick.CurrentDirection).IsEqual(LogicalDirection.East);
        SceneRunnerInput.SendScreenTouch(host.Main, down, pressed: false, index: 0);
        await host.AwaitUpdates(1);
        AssertThat(joyHud.Joystick.IsActive).IsFalse();

        Vector2 mappedCenter = host.Main.MapGameCanvasToScreen(new Vector2(160f, 100f));
        AssertThat(host.Main.TryMapScreenToGameCanvas(mappedCenter, out Vector2 roundTripCutout)).IsTrue();
        AssertThat(roundTripCutout.X).IsEqualApprox(160f, 0.25f);
        AssertThat(roundTripCutout.Y).IsEqualApprox(100f, 0.25f);
        AssertThat(host.Main.TryMapScreenToGameCanvas(new Vector2(150f, 540f), out _)).IsFalse();

        // 3. Narrow pillarbox 18:9 phone (2160x1080 @ 420 dpi, 216px left pillarbox)
        host.Main.SetMobileViewportTestOverride(new Vector2I(2160, 1080), new Rect2I(0, 0, 2160, 1040), dpi: 420);
        await host.AwaitUpdates(1);
        var narrow189Layout = host.Main.MobileLayout!.Value;
        MobileJoystickRegion narrow189Joy = joyHud.Region;
        AssertThat(narrow189Joy.OuterRadius / dp420).IsBetween(58f, 92f);
        AssertThat(narrow189Joy.DefaultCenter.X + narrow189Joy.OuterRadius).IsGreater(narrow189Layout.GameRect.X);
        AssertJoystickContainedAndDisjoint(narrow189Layout, narrow189Joy, outerHud);

        // 4. No-pillarbox tablets: 16:10 (2560x1600 @ 280 dpi) and 4:3 (2048x1536 @ 264 dpi)
        (Vector2I size, Rect2I safe, int dpi)[] tablets =
        [
            (new Vector2I(2560, 1600), new Rect2I(0, 0, 2560, 1600), 280),
            (new Vector2I(2048, 1536), new Rect2I(0, 32, 2048, 1472), 264),
        ];

        foreach ((Vector2I size, Rect2I safe, int dpi) in tablets)
        {
            host.Main.SetMobileViewportTestOverride(size, safe, dpi: dpi);
            await host.AwaitUpdates(1);
            var tabLayout = host.Main.MobileLayout!.Value;
            MobileJoystickRegion tabJoy = joyHud.Region;
            float tabDpScale = dpi / 160f;

            AssertThat(tabLayout.HasSidePillarbox).IsFalse();
            AssertThat(tabJoy.OuterRadius / tabDpScale).IsBetween(58f, 92f);
            AssertJoystickContainedAndDisjoint(tabLayout, tabJoy, outerHud);

            Vector2 tabCenterScreen = host.Main.MapGameCanvasToScreen(new Vector2(160f, 100f));
            AssertThat(host.Main.TryMapScreenToGameCanvas(tabCenterScreen, out Vector2 tabRoundTrip)).IsTrue();
            AssertThat(tabRoundTrip.X).IsEqualApprox(160f, 0.25f);
            AssertThat(tabRoundTrip.Y).IsEqualApprox(100f, 0.25f);
        }

        host.Main.ClearMobileViewportTestOverride();
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_dpi_override_and_safe_area_changes_sync_outer_hud_and_joystick_and_desktop_stays_untouched()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();

        // 1. Android: DPI override, invalid DPI clamping, safe-area flip, and live window resize
        using (var host = new WorldBoundaryHost(fixture.CreateConfiguration(
            language: "en",
            battleSeed: 1,
            platformOverride: RuntimePlatform.Android)))
        {
            await host.WaitFor(
                () => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring } && host.Main.ActiveWorldTransition is null,
                "android startup");

            var outerHud = host.Main.MobileOuterHud!;
            var joystickHud = host.Main.MobileOuterJoystickHud!;

            // 2K high-DPI phone (3200x1440 @ 520 dpi)
            host.Main.SetMobileViewportTestOverride(new Vector2I(3200, 1440), new Rect2I(0, 0, 3200, 1400), dpi: 520);
            var layout2k = host.Main.MobileLayout!.Value;
            const float dpScale2k = 520f / 160f;

            AssertThat(outerHud.SettingsGearRect.Size.X).IsEqualApprox(layout2k.SettingsGearSlot.Width, 0.5f);
            AssertThat(outerHud.ContextActionRect.Size.X).IsEqualApprox(layout2k.ContextActionSlot.Width, 0.5f);
            AssertThat(outerHud.InteractActionRect.Size.X).IsEqualApprox(layout2k.InteractActionSlot.Width, 0.5f);
            AssertThat(outerHud.SettingsGearRect.Size.X).IsGreater(136f);
            AssertThat(outerHud.SettingsGearRect.Size.X / dpScale2k).IsBetween(48f, 68f);

            AssertThat(joystickHud.Region.OuterRadius).IsEqualApprox(layout2k.LeftJoystick.OuterRadius, 0.5f);
            AssertThat(joystickHud.Region.KnobRadius).IsEqualApprox(layout2k.LeftJoystick.KnobRadius, 0.5f);
            AssertThat(joystickHud.Region.DeadzoneRadius).IsEqualApprox(layout2k.LeftJoystick.DeadzoneRadius, 0.5f);
            AssertThat(joystickHud.Region.OuterRadius).IsGreater(108f);
            AssertThat(joystickHud.Region.OuterRadius / dpScale2k).IsBetween(58f, 92f);

            // 16:10 tablet (2560x1600 @ 280 dpi): immediate hit-rect & joystick sync + battle corner avoidance
            host.Main.SetMobileViewportTestOverride(new Vector2I(2560, 1600), new Rect2I(0, 0, 2560, 1600), dpi: 280);
            var tabletLayout = host.Main.MobileLayout!.Value;
            const float dpScaleTablet = 280f / 160f;
            AssertThat(outerHud.ContextActionRect.Size.X).IsEqualApprox(tabletLayout.ContextActionSlot.Width, 0.5f);
            AssertThat(outerHud.ContextActionRect.Size.X / dpScaleTablet).IsBetween(48f, 68f);
            AssertThat(joystickHud.Region.OuterRadius / dpScaleTablet).IsBetween(58f, 92f);
            AssertThat(outerHud.SettingsGearRect.Size.X).IsLess(layout2k.SettingsGearSlot.Width);

            var partyCard2 = new Rect2(198f, 2f, 96f, 22f);
            var drawerBack = new Rect2(288f, 25f, 28f, 18f);
            LayoutPoint gearTl = tabletLayout.MapScreenToGameCanvasUnclamped(outerHud.SettingsGearRect.Position.X, outerHud.SettingsGearRect.Position.Y);
            LayoutPoint gearBr = tabletLayout.MapScreenToGameCanvasUnclamped(outerHud.SettingsGearRect.End.X, outerHud.SettingsGearRect.End.Y);
            var gearLogical = new Rect2(gearTl.X, gearTl.Y, gearBr.X - gearTl.X, gearBr.Y - gearTl.Y);
            AssertThat(gearLogical.Intersects(partyCard2)).IsFalse();
            AssertThat(gearLogical.Intersects(drawerBack)).IsFalse();

            // Abnormal DPI values (0, negative, huge) fall back / clamp without exceptions or out-of-bounds controls
            foreach (int badDpi in new[] { 0, -240, 100000 })
            {
                host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1040), dpi: badDpi);
                var safeLayout = host.Main.MobileLayout!.Value;
                AssertThat(outerHud.SettingsGearRect.Position.X).IsGreaterEqual(safeLayout.SafeArea.X);
                AssertThat(outerHud.SettingsGearRect.End.X).IsLessEqual(safeLayout.SafeArea.Right);
                AssertThat(outerHud.InteractActionRect.End.Y).IsLessEqual(safeLayout.SafeArea.Bottom);
                AssertThat(joystickHud.Region.DefaultCenter.X - joystickHud.Region.OuterRadius).IsGreaterEqual(safeLayout.SafeArea.X);
                AssertThat(joystickHud.Region.DefaultCenter.Y + joystickHud.Region.OuterRadius).IsLessEqual(safeLayout.SafeArea.Bottom);
            }

            // Runtime safe-area change at constant resolution (e.g. 180-degree cutout flip) shifts controls cleanly
            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1040), dpi: 420);
            float gearRightBeforeFlip = outerHud.SettingsGearRect.End.X;
            float joyZoneLeftBeforeFlip = joystickHud.Region.Zone.X;
            AssertThat(joyZoneLeftBeforeFlip).IsGreaterEqual(110f);

            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(0, 0, 2230, 1040), dpi: 420);
            AssertThat(outerHud.SettingsGearRect.End.X).IsLessEqual(2230f);
            AssertThat(outerHud.SettingsGearRect.End.X).IsLess(gearRightBeforeFlip);
            AssertThat(joystickHud.Region.Zone.X).IsEqualApprox(0f, 0.5f);

            // Clearing override and resizing the live Godot window auto-refreshes outer HUD & joystick geometry
            var window = host.Main.GetWindow();
            Vector2I oldSize = window.Size;
            try
            {
                host.Main.ClearMobileViewportTestOverride();
                window.Size = new Vector2I(1100, 500);
                await host.AwaitUpdates(3);
                Rect2 smallGear = outerHud.SettingsGearRect;
                float smallJoyRadius = joystickHud.Region.OuterRadius;

                window.Size = new Vector2I(1600, 800);
                await host.AwaitUpdates(3);
                AssertThat(host.Main.MobileLayout!.Value.ScreenWidth).IsEqual(1600);
                AssertThat(outerHud.SettingsGearRect.Position.X).IsGreater(smallGear.Position.X);
                AssertThat(joystickHud.Region.OuterRadius).IsGreater(smallJoyRadius);
            }
            finally
            {
                window.Size = oldSize;
            }

            host.AssertHealthy();
        }

        // 2. Desktop: viewport DPI override stays completely inert with zero mobile HUD instantiation
        using (var desktopHost = new WorldBoundaryHost(fixture.CreateConfiguration(
            language: "en",
            battleSeed: 1,
            platformOverride: RuntimePlatform.Desktop)))
        {
            await desktopHost.WaitFor(() => desktopHost.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "desktop startup");

            desktopHost.Main.SetMobileViewportTestOverride(new Vector2I(3200, 1440), new Rect2I(0, 0, 3200, 1400), dpi: 520);
            await desktopHost.AwaitUpdates(2);

            AssertThat(desktopHost.Main.IsMobilePlatform).IsFalse();
            AssertThat(desktopHost.Main.MobileLayout).IsNull();
            AssertThat(desktopHost.Main.MobileOuterHud).IsNull();
            AssertThat(desktopHost.Main.MobileOuterJoystickHud).IsNull();
            AssertThat(desktopHost.Main.MobileGameSubViewport).IsNull();

            desktopHost.Main.ClearMobileViewportTestOverride();
            desktopHost.AssertHealthy();
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_19_5_by_9_screen_touch_maps_accurately_to_game_canvas_and_blocks_letterbox_penetration()
    {
        const string dialogueAndConfirmScript = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"confirmNoJump","to":"L0004","next":"L0003","source":{"index":2,"opcode":10,"operands":[4,0,0]}},
              {"label":"L0003","op":"changeHp","scope":1,"amount":-7,"next":"L0004","source":{"index":3,"opcode":27,"operands":[1,65529,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(dialogueAndConfirmScript)
            .WithEventObject1Trigger(1)
            .Build();

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
            language: "en",
            platformOverride: RuntimePlatform.Android));
        await host.AwaitUpdates(1);
        await host.WaitFor(
            () => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring } && host.Main.ActiveWorldTransition is null,
            "android startup");

        host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(110, 0, 2230, 1040));

        // Trigger NPC dialogue
        host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
        await host.WaitFor(() => host.Main.Display is { IsActive: true }, "dialogue started");
        await host.WaitFor(() => host.Main.Display!.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, "dialogue waiting");

        // Tapping left or right pillarbox black bars MUST NOT advance dialogue
        SceneRunnerInput.TapScreenTouch(host.Main, new Vector2(150f, 540f));
        SceneRunnerInput.TapScreenTouch(host.Main, new Vector2(2200f, 540f));
        await host.AwaitUpdates(3);
        AssertThat(host.Main.Display!.IsActive).IsTrue();
        AssertThat(host.Main.WorldConfirmDialogActive).IsFalse();

        // Tapping inside centered 16:10 GameRect advances dialogue -> opens confirm dialog
        Vector2 screenCenter = host.Main.MapGameCanvasToScreen(new Vector2(160f, 100f));
        AssertThat(screenCenter.X).IsEqualApprox(1170f, 0.5f);
        AssertThat(screenCenter.Y).IsEqualApprox(540f, 0.5f);
        SceneRunnerInput.TapScreenTouch(host.Main, screenCenter);
        await host.WaitFor(() => host.Main.WorldConfirmDialogActive, "confirm dialog opened");

        // Tapping left/right pillarbox during confirm dialog MUST NOT trigger Yes/No
        SceneRunnerInput.TapScreenTouch(host.Main, new Vector2(120f, 540f));
        SceneRunnerInput.TapScreenTouch(host.Main, new Vector2(2220f, 540f));
        await host.AwaitUpdates(3);
        AssertThat(host.Main.WorldConfirmDialogActive).IsTrue();

        // Tapping exact mapped screen coordinate of YesButtonRect accurately confirms Yes (HP: 100 -> 93)
        Rect2I yesRect = host.Main.WorldConfirmDialogView!.YesButtonRect;
        Vector2 yesCanvasCenter = new(yesRect.Position.X + yesRect.Size.X / 2f, yesRect.Position.Y + yesRect.Size.Y / 2f);
        Vector2 yesScreenPoint = host.Main.MapGameCanvasToScreen(yesCanvasCenter);
        SceneRunnerInput.TapScreenTouch(host.Main, yesScreenPoint);
        await host.WaitFor(() => !host.Main.WorldConfirmDialogActive, "confirm dialog resolved");
        AssertThat(host.Main.RoleLiveState!.Roles[0].Hp).IsEqual(93);

        host.AssertHealthy();
    }

    private static void CleanupUserDirectory(string userDir)
    {
        string globalPath = ProjectSettings.GlobalizePath(userDir);
        if (Directory.Exists(globalPath))
            Directory.Delete(globalPath, recursive: true);
    }
}
