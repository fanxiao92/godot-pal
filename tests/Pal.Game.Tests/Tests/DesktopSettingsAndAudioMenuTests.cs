using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using FileAccess = Godot.FileAccess;
using Pal.Core.Audio;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Game.Audio;
using Pal.Game.Cutscene;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-A11 (#339) integration tests verifying:
/// - Atomic DesktopSettingsStorage write/read-back, corrupt-file fallback, failed-write preservation,
///   fullscreen field round-trip (shared with M10-A12), and decoupling from user://saves/slot*.json
/// - PalAudioHost.ApplySettings driving AudioServer Master bus, BgmPlayer, and SfxPlayers,
///   and surviving PalAudioHost.Bind(...) across New Game / Load Save / Return to Title
/// - Live System Menu audio toggles/sliders, Return to Title, persistence across restart,
///   and QuitRequested event wiring (keeping Main free of direct GetTree().Quit()).</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class DesktopSettingsAndAudioMenuTests
{
    [TestCase]
    public void DesktopSettingsStorage_atomic_write_readback_corrupt_and_failed_write_fallback()
    {
        string dir = "user://m10-a11-settings-" + Guid.NewGuid().ToString("N");
        string path = dir + "/settings.json";
        var storage = new DesktopSettingsStorage(path);

        try
        {
            // Missing file returns safe defaults without throwing
            AssertThat(storage.Exists()).IsFalse();
            DesktopSettings initial = storage.Load();
            AssertThat(initial).IsEqual(DesktopSettings.Default);

            // Atomic write + JSON contract verification (including fullscreen hook for A12)
            var saved = new DesktopSettings(
                MasterVolume: 0.7,
                BgmVolume: 0.5,
                SfxVolume: 0.4,
                MusicMuted: true,
                SoundMuted: false,
                Fullscreen: true);
            DesktopSettingsWriteResult write = storage.Save(saved);
            AssertThat(write.Published).IsTrue();
            AssertThat(write.Reason).IsNull();
            AssertThat(storage.Exists()).IsTrue();
            AssertThat(FileAccess.FileExists(path + ".tmp")).IsFalse();
            AssertThat(FileAccess.FileExists(path + ".bak")).IsFalse();

            // Verify exact JSON field names on disk
            string rawJson = FileAccess.GetFileAsString(path);
            using (JsonDocument doc = JsonDocument.Parse(rawJson))
            {
                JsonElement root = doc.RootElement;
                AssertThat(root.GetProperty("masterVolume").GetDouble()).IsEqualApprox(0.7, 0.001);
                AssertThat(root.GetProperty("bgmVolume").GetDouble()).IsEqualApprox(0.5, 0.001);
                AssertThat(root.GetProperty("sfxVolume").GetDouble()).IsEqualApprox(0.4, 0.001);
                AssertThat(root.GetProperty("musicMuted").GetBoolean()).IsTrue();
                AssertThat(root.GetProperty("soundMuted").GetBoolean()).IsFalse();
                AssertThat(root.GetProperty("fullscreen").GetBoolean()).IsTrue();
            }

            // Round-trip load matches written values
            DesktopSettings reloaded = storage.Load();
            AssertThat(reloaded.MasterVolumePercent).IsEqual(70);
            AssertThat(reloaded.BgmVolumePercent).IsEqual(50);
            AssertThat(reloaded.SfxVolumePercent).IsEqual(40);
            AssertThat(reloaded.MusicMuted).IsTrue();
            AssertThat(reloaded.SoundMuted).IsFalse();
            AssertThat(reloaded.Fullscreen).IsTrue();

            // Failed write (directory blocking the temp file path) preserves previous valid settings
            string tempBlocker = path + ".tmp";
            AssertThat(DirAccess.MakeDirRecursiveAbsolute(tempBlocker)).IsEqual(Error.Ok);
            DesktopSettingsWriteResult failedWrite = storage.Save(new DesktopSettings(MasterVolume: 0.1));
            AssertThat(failedWrite.Published).IsFalse();
            AssertThat(failedWrite.Reason).IsNotNull();
            AssertThat(DirAccess.RemoveAbsolute(tempBlocker)).IsEqual(Error.Ok);

            DesktopSettings preserved = storage.Load();
            AssertThat(preserved.MasterVolumePercent).IsEqual(70);
            AssertThat(preserved.MusicMuted).IsTrue();
            AssertThat(preserved.Fullscreen).IsTrue();

            // Corrupt file falls back cleanly to caller-provided previous settings (or safe defaults)
            var corruptWriter = FileAccess.Open(path, FileAccess.ModeFlags.Write);
            AssertThat(corruptWriter).IsNotNull();
            try { corruptWriter!.StoreString("{not valid json!!!"); }
            finally { corruptWriter!.Close(); }

            AssertThat(storage.TryLoad(out _, out string? corruptReason)).IsFalse();
            AssertThat(corruptReason).IsEqual("invalid-json");
            AssertThat(storage.Load(preserved)).IsEqual(preserved);
            AssertThat(storage.Load()).IsEqual(DesktopSettings.Default);
        }
        finally
        {
            CleanupUserDirectory(dir);
        }
    }

    [TestCase]
    public void PalAudioHost_applies_master_bgm_sfx_mutes_and_survives_rebind()
    {
        var host = new PalAudioHost();
        try
        {
            var first = new AudioStateMachine();
            first.PlayMusic(4, loop: true, fadeSeconds: 0.0);
            host.Bind(first);

            var custom = new DesktopSettings(
                MasterVolume: 0.5,
                BgmVolume: 0.5,
                SfxVolume: 0.25,
                MusicMuted: true,
                SoundMuted: true,
                Fullscreen: false);
            host.ApplySettings(custom);

            AssertThat(host.MasterVolume).IsEqualApprox(0.5, 0.001);
            AssertThat(host.BgmVolume).IsEqualApprox(0.5, 0.001);
            AssertThat(host.SfxVolume).IsEqualApprox(0.25, 0.001);
            AssertThat(host.MusicMuted).IsTrue();
            AssertThat(host.SoundMuted).IsTrue();
            AssertThat(first.MusicEnabled).IsFalse();
            AssertThat(first.SoundEnabled).IsFalse();
            AssertThat(host.BgmPlayer.VolumeDb).IsEqualApprox(PalAudioHost.SilenceDb, 0.01f);
            AssertThat(host.SfxPlayers[0].VolumeDb).IsEqualApprox(PalAudioHost.SilenceDb, 0.01f);
            if (AudioServer.BusCount > 0)
            {
                AssertThat(AudioServer.IsBusMute(0)).IsFalse();
                AssertThat(AudioServer.GetBusVolumeDb(0)).IsEqualApprox(PalAudioHost.GainToDb(0.5), 0.1f);
            }

            // Rebinding a brand-new AudioStateMachine (New Game / Load Save / Return to Title) replays mutes & gains
            var second = new AudioStateMachine();
            second.PlayMusic(5, loop: true, fadeSeconds: 0.0);
            host.Bind(second);

            AssertThat(second.MusicEnabled).IsFalse();
            AssertThat(second.SoundEnabled).IsFalse();
            AssertThat(host.BgmPlayer.VolumeDb).IsEqualApprox(PalAudioHost.SilenceDb, 0.01f);

            // Unmuting music & sound applies BgmVolume and SfxVolume gains immediately
            host.ApplySettings(custom with { MusicMuted = false, SoundMuted = false, MasterVolume = 0.0 });
            AssertThat(second.MusicEnabled).IsTrue();
            AssertThat(second.SoundEnabled).IsTrue();
            AssertThat(host.BgmPlayer.VolumeDb).IsEqualApprox(PalAudioHost.GainToDb(0.5), 0.1f);
            AssertThat(host.SfxPlayers[0].VolumeDb).IsEqualApprox(PalAudioHost.GainToDb(0.25), 0.1f);
            if (AudioServer.BusCount > 0)
                AssertThat(AudioServer.IsBusMute(0)).IsTrue();
        }
        finally
        {
            // Restore Master bus to default unmuted 0dB for subsequent tests
            if (AudioServer.BusCount > 0)
            {
                AudioServer.SetBusMute(0, false);
                AudioServer.SetBusVolumeDb(0, 0.0f);
            }
            host.Free();
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task System_menu_audio_persists_across_return_to_title_and_restart_and_raises_quit_event()
    {
        const string minimalCmds = """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""";
        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(0, 0, 0, 0, 0, 0, 0, 0, minimalCmds);
        string runId = Guid.NewGuid().ToString("N");
        string saveRoot = "user://m10-a11-saves-" + runId;
        string settingsDir = "user://m10-a11-run-" + runId;
        string settingsPath = settingsDir + "/settings.json";

        try
        {
            var selection = GameSceneConfiguration.FromArguments(
                "--world-manifest", fixture.ManifestUri,
                "--story-language", "zh-Hans",
                "--save-directory", saveRoot,
                "--settings-path", settingsPath,
                "--battle-seed", "1");

            // Session 1: open System Menu, adjust audio settings, trigger Return to Title & QuitRequested
            using (var host = new MultiSceneWorldHostTests.WorldHost(selection))
            {
                await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

                int quitCount = 0;
                int returnTitleCount = 0;
                host.Main.QuitRequested += () => quitCount++;
                host.Main.ReturnToTitleRequested += () => returnTitleCount++;

                // Open Main Menu -> System -> SystemItems
                await OpenSystemItems(host);
                var menu = host.Main.Menu!;
                AssertThat(menu.SystemItemCount).IsEqual(9);

                // Toggle Music Mute (index 2)
                await BrowseSystemRow(host, 2);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.DesktopSettings.MusicMuted);
                AssertThat(host.Main.AudioHost!.MusicMuted).IsTrue();
                AssertThat(host.Main.AudioSnapshot!.MusicEnabled).IsFalse();

                // Lower Master Volume (index 4): 100% -> 80% via two Left presses
                await BrowseSystemRow(host, 4);
                host.Tap(Key.Left);
                await host.Wait(() => host.Main.DesktopSettings.MasterVolumePercent == 90);
                host.Tap(Key.Left);
                await host.Wait(() => host.Main.DesktopSettings.MasterVolumePercent == 80);
                AssertThat(host.Main.AudioHost!.MasterVolume).IsEqualApprox(0.8, 0.001);
                if (AudioServer.BusCount > 0)
                    AssertThat(AudioServer.GetBusVolumeDb(0)).IsEqualApprox(PalAudioHost.GainToDb(0.8), 0.1f);

                // Lower BGM Volume (index 5): 100% -> 70%
                await BrowseSystemRow(host, 5);
                for (int target = 90; target >= 70; target -= 10)
                {
                    host.Tap(Key.Left);
                    int expected = target;
                    await host.Wait(() => host.Main.DesktopSettings.BgmVolumePercent == expected);
                }

                // Trigger Quit Game (index 8) -> raises QuitRequested without crashing
                await BrowseSystemRow(host, 8);
                host.Tap(Key.Enter);
                await host.Wait(() => quitCount == 1);
                AssertThat(quitCount).IsEqual(1);

                // Trigger Return to Title (index 7) -> resets baseline and preserves audio settings across Bind
                await BrowseSystemRow(host, 7);
                host.Tap(Key.Enter);
                await host.Wait(() => returnTitleCount == 1 && host.Main.Menu!.Mode == ExplorationMenuMode.Closed);
                AssertThat(host.Main.AudioHost!.MusicMuted).IsTrue();
                AssertThat(host.Main.AudioSnapshot!.MusicEnabled).IsFalse();
                AssertThat(host.Main.AudioHost.MasterVolume).IsEqualApprox(0.8, 0.001);
                AssertThat(host.Main.AudioHost.BgmVolume).IsEqualApprox(0.7, 0.001);
            }

            // Session 2: fresh Main instance restores persisted settings from settingsPath automatically
            using (var restarted = new MultiSceneWorldHostTests.WorldHost(selection))
            {
                await restarted.Wait(() => restarted.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
                AssertThat(restarted.Main.DesktopSettings.MusicMuted).IsTrue();
                AssertThat(restarted.Main.DesktopSettings.MasterVolumePercent).IsEqual(80);
                AssertThat(restarted.Main.DesktopSettings.BgmVolumePercent).IsEqual(70);
                AssertThat(restarted.Main.AudioHost!.MusicMuted).IsTrue();
                AssertThat(restarted.Main.AudioSnapshot!.MusicEnabled).IsFalse();
                AssertThat(restarted.Main.AudioHost.MasterVolume).IsEqualApprox(0.8, 0.001);
                AssertThat(restarted.Main.AudioHost.BgmVolume).IsEqualApprox(0.7, 0.001);
                AssertThat(restarted.Main.Menu!.SystemAudioSettings.MusicMuted).IsTrue();
                AssertThat(restarted.Main.Menu.SystemAudioSettings.MasterVolumePercent).IsEqual(80);
                AssertThat(restarted.Main.Menu.SystemAudioSettings.BgmVolumePercent).IsEqual(70);
            }
        }
        finally
        {
            if (AudioServer.BusCount > 0)
            {
                AudioServer.SetBusMute(0, false);
                AudioServer.SetBusVolumeDb(0, 0.0f);
            }
            CleanupUserDirectory(settingsDir);
            CleanupUserDirectory(saveRoot);
        }
    }

    private static async Task OpenSystemItems(MultiSceneWorldHostTests.WorldHost host)
    {
        var menu = host.Main.Menu!;
        host.Tap(Key.Escape);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.MainMenu);
        int systemEntry = menu.Entries.Count - 1;
        for (int step = 0; step < menu.Entries.Count && menu.SelectedEntry != systemEntry; step++)
        {
            int prev = menu.SelectedEntry;
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedEntry != prev);
        }
        AssertThat(menu.SelectedEntry).IsEqual(systemEntry);
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemItems);
    }

    private static async Task BrowseSystemRow(MultiSceneWorldHostTests.WorldHost host, int targetRow)
    {
        var menu = host.Main.Menu!;
        for (int step = 0; step < menu.SystemItemCount && menu.SelectedSystemItem != targetRow; step++)
        {
            int prev = menu.SelectedSystemItem;
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedSystemItem != prev);
        }
        AssertThat(menu.SelectedSystemItem).IsEqual(targetRow);
    }

    private static void CleanupUserDirectory(string userDir)
    {
        string globalPath = ProjectSettings.GlobalizePath(userDir);
        if (Directory.Exists(globalPath))
            Directory.Delete(globalPath, recursive: true);
    }
}
