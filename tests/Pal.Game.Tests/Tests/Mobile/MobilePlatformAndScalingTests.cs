using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Settings;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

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
                var oldStretch = window.ContentScaleStretch;
                try
                {
                    AssertThat(window.ContentScaleMode).IsEqual(Window.ContentScaleModeEnum.Viewport);
                    AssertThat(window.ContentScaleAspect).IsEqual(Window.ContentScaleAspectEnum.Keep);
                    AssertThat(window.ContentScaleStretch).IsEqual(Window.ContentScaleStretchEnum.Fractional);

                    // Exact 16:10 non-integer size (3.5x): fills 100% with zero margins.
                    window.Size = new Vector2I(1120, 700);
                    await host.AwaitUpdates(3);
                    AssertThat(window.GetVisibleRect().Size).IsEqual(new Vector2(320, 200));
                    var fillTransform = window.GetFinalTransform();
                    AssertThat(fillTransform.X.X).IsEqualApprox(3.5f, 0.001f);
                    AssertThat(fillTransform.Y.Y).IsEqualApprox(3.5f, 0.001f);
                    AssertThat(fillTransform.Origin.X).IsEqualApprox(0f, 0.001f);
                    AssertThat(fillTransform.Origin.Y).IsEqualApprox(0f, 0.001f);

                    // Wider aspect ratio (1100x500): keeps 16:10 (2.5x -> 800x500) with symmetric pillarbox (150px each side).
                    window.Size = new Vector2I(1100, 500);
                    await host.AwaitUpdates(3);
                    var pillarboxTransform = window.GetFinalTransform();
                    AssertThat(pillarboxTransform.X.X).IsEqualApprox(2.5f, 0.001f);
                    AssertThat(pillarboxTransform.Y.Y).IsEqualApprox(2.5f, 0.001f);
                    AssertThat(pillarboxTransform.Origin.X).IsEqualApprox(150f, 0.001f);
                    AssertThat(pillarboxTransform.Origin.Y).IsEqualApprox(0f, 0.001f);

                    // Switch to integer scale mode at runtime and verify immediate viewport update + persistence.
                    var write = host.Main.UpdateMobileSettings(
                        host.Main.MobileSettings with { ScaleMode = MobileScaleMode.Integer, TouchHudOpacity = 60 });
                    AssertThat(write.Published).IsTrue();
                    await host.AwaitUpdates(3);
                    AssertThat(window.ContentScaleStretch).IsEqual(Window.ContentScaleStretchEnum.Integer);
                    var integerTransform = window.GetFinalTransform();
                    AssertThat(integerTransform.X).IsEqual(new Vector2(2, 0));
                    AssertThat(integerTransform.Y).IsEqual(new Vector2(0, 2));
                }
                finally
                {
                    window.Size = oldSize;
                    window.ContentScaleStretch = oldStretch;
                }
            }

            // Fresh Android session restores persisted integer scale mode and opacity.
            using (var restarted = new WorldBoundaryHost(config))
            {
                await restarted.WaitFor(() => restarted.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "android restart");
                AssertThat(restarted.Main.MobileSettings.ScaleMode).IsEqual(MobileScaleMode.Integer);
                AssertThat(restarted.Main.MobileSettings.TouchHudOpacity).IsEqual(60);
                AssertThat(restarted.Main.GetWindow().ContentScaleStretch).IsEqual(Window.ContentScaleStretchEnum.Integer);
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
            AssertThat(host.Main.GetWindow().ContentScaleStretch).IsEqual(Window.ContentScaleStretchEnum.Fractional);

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

    private static void CleanupUserDirectory(string userDir)
    {
        string globalPath = ProjectSettings.GlobalizePath(userDir);
        if (Directory.Exists(globalPath))
            Directory.Delete(globalPath, recursive: true);
    }
}
