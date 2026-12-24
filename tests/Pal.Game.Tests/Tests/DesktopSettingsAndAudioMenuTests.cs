using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using FileAccess = Godot.FileAccess;
using Pal.Core.Audio;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Game.Audio;
using Pal.Game.Rendering;
using Pal.Game.Resources;
using Pal.Game.UI;
using Pal.Game.Cutscene;
using Pal.Game.Tests.Synthetic;
using Pal.Tests.Fixtures;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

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

            // Verify exact three-section JSON field names on disk
            string rawJson = FileAccess.GetFileAsString(path);
            using (JsonDocument doc = JsonDocument.Parse(rawJson))
            {
                JsonElement root = doc.RootElement;
                JsonElement common = root.GetProperty("common");
                AssertThat(common.GetProperty("masterVolume").GetDouble()).IsEqualApprox(0.7, 0.001);
                AssertThat(common.GetProperty("bgmVolume").GetDouble()).IsEqualApprox(0.5, 0.001);
                AssertThat(common.GetProperty("sfxVolume").GetDouble()).IsEqualApprox(0.4, 0.001);
                AssertThat(common.GetProperty("musicMuted").GetBoolean()).IsTrue();
                AssertThat(common.GetProperty("soundMuted").GetBoolean()).IsFalse();

                JsonElement pc = root.GetProperty("pc");
                AssertThat(pc.GetProperty("fullscreen").GetBoolean()).IsTrue();

                JsonElement mobile = root.GetProperty("mobile");
                AssertThat(mobile.GetProperty("touchHudVisibility").GetString()).IsEqual("auto");
                AssertThat(mobile.GetProperty("touchHudOpacity").GetInt32()).IsEqual(80);
                AssertThat(mobile.GetProperty("hapticsEnabled").GetBoolean()).IsTrue();
                AssertThat(mobile.GetProperty("scaleMode").GetString()).IsEqual("fractional");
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
            var selection = GameSceneConfiguration.Create(
                assetRootUri: fixture.AssetRootUri,
                titleMenu: false,
                language: "zh-Hans",
                saveDirectory: saveRoot,
                settingsPath: settingsPath,
                battleSeed: 1);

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
                AssertThat(menu.SystemItemCount).IsEqual(10);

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

    [TestCase]
    public void World_boundary_host_releases_the_loaded_scene_when_the_saved_mode_disagrees()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var storage = new DesktopSettingsStorage(fixture.SettingsPath);
        AssertThat(storage.Save(DesktopSettings.Default with { MovementMode = ExplorationMovementMode.Classic }).Published).IsTrue();
        var tree = (SceneTree)Engine.GetMainLoop();
        Main? loaded = null;
        void Capture(Node node) { if (node is Main main) loaded = main; }
        tree.NodeAdded += Capture;
        try
        {
            AssertThrown(() => { using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth); })
                .IsInstanceOf<InvalidOperationException>();
        }
        finally { tree.NodeAdded -= Capture; }
        AssertThat(loaded is not null && !GodotObject.IsInstanceValid(loaded)).IsTrue();
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Synthetic_campaign_cleanup_attempts_both_owned_directories_and_reports_each_failure(
        bool failCampaign, bool failSettings)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var attempted = new System.Collections.Generic.List<string>();
        var failures = new System.Collections.Generic.List<Exception>();
        Exception? reported = null;
        try
        {
            fixture.DeleteOwnedDirectories(path =>
            {
                attempted.Add(path);
                if (path == fixture.DiskRoot ? failCampaign : failSettings)
                {
                    var failure = new IOException("Simulated fixture cleanup failure");
                    failures.Add(failure);
                    throw failure;
                }
            });
        }
        catch (Exception error) { reported = error; }
        AssertThat(attempted.SequenceEqual([fixture.DiskRoot,
            ProjectSettings.GlobalizePath($"user://synthetic-{fixture.Guid}")])).IsTrue();
        AssertThat(reported is AggregateException aggregate && aggregate.InnerExceptions.SequenceEqual(failures)).IsTrue();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Movement_settings_do_not_cross_synthetic_campaigns(bool smooth)
    {
        using var first = SyntheticCampaignFixture.Create().Build();
        using var second = SyntheticCampaignFixture.Create().Build();
        var previous = first.CreateConfiguration();
        var config = second.CreateConfiguration();
        AssertThat(previous.SettingsPath == config.SettingsPath).IsFalse();
        if (previous.SettingsPath == DesktopSettingsStorage.DefaultPath || config.SettingsPath == DesktopSettingsStorage.DefaultPath)
            throw new InvalidOperationException("Synthetic campaigns must not access the shared desktop settings.");
        var selected = smooth ? ExplorationMovementMode.Smooth : ExplorationMovementMode.Classic;
        var opposite = smooth ? ExplorationMovementMode.Classic : ExplorationMovementMode.Smooth;
        var storage = new DesktopSettingsStorage(previous.SettingsPath);
        AssertThat(storage.Save(DesktopSettings.Default with { MovementMode = opposite }).Published).IsTrue();
        using var host = new WorldBoundaryHost(smooth
            ? GameSceneConfiguration.Create(second.RootUri, titleMenu: false, settingsPath: config.SettingsPath)
            : config);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.Dynamic!.MovementMode).IsEqual(selected);
        AssertThat(storage.Load().MovementMode).IsEqual(opposite);
    }

    private const string SettingsWithoutMovementPreference =
        """{"pc":{"fullscreen":false},"common":{"masterVolume":0.625},"mobile":{"touchHudOpacity":60}}""";

    [TestCase]
    public void Movement_preference_storage_rejects_unpaired_surrogate_without_overwriting_settings()
    {
        using var run = new SettingsRun();
        var fallback = new DesktopSettings(MasterVolume: 0.5, MovementMode: ExplorationMovementMode.Classic);
        File.WriteAllText(run.Path, """{"pc":{"movementMode":"\uD800"}}""");
        byte[] damaged = File.ReadAllBytes(run.Path);
        AssertThat(damaged.AsSpan().IndexOf("\\uD800"u8) >= 0).IsTrue();
        AssertThat(run.Storage.Load(fallback)).IsEqual(fallback);
        AssertThat(run.Storage.TryLoad(out var settings, out var reason)).IsFalse();
        AssertThat(reason).IsEqual("invalid-movementMode");
        AssertThat(settings).IsEqual(DesktopSettings.Default);
        AssertThat(File.ReadAllBytes(run.Path).SequenceEqual(damaged)).IsTrue();

        File.WriteAllText(run.Path, """{"pc":{"movementMode":"\u0073mooth"},"备注":"平滑"}""");
        AssertThat(run.Storage.Load(fallback).MovementMode).IsEqual(ExplorationMovementMode.Smooth);
        AssertThat(run.Storage.Save(fallback).Published).IsTrue();
        AssertThat(run.Storage.Load()).IsEqual(fallback);
        File.WriteAllText(run.Path, """{"masterVolume":0.25,"fullscreen":true}""");
        AssertThat(run.Storage.Load(fallback)).IsEqual(new DesktopSettings(MasterVolume: 0.25, Fullscreen: true));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task First_launch_and_settings_without_a_movement_preference_start_a_smooth_step(bool upgrading)
    {
        using var run = new SettingsRun();
        if (upgrading)
            File.WriteAllText(run.Path, SettingsWithoutMovementPreference);
        using var host = new WorldBoundaryHost(GameSceneConfiguration.Create(run.Config.AssetRootUri,
            titleMenu: false, saveDirectory: run.Config.SaveDirectory, settingsPath: run.Storage.SettingsPath));
        var session = host.Main.Dynamic!;
        await host.WaitFor(() => session.World.FrameNumber > 0, "free exploration");
        AssertThat(session.MovementMode).IsEqual(ExplorationMovementMode.Smooth);
        if (upgrading)
        {
            AssertThat(host.Main.DesktopSettings.MasterVolume).IsEqual(0.625);
            AssertThat(host.Main.DesktopSettings.Mobile.TouchHudOpacity).IsEqual(60);
        }
        AssertThat(await FirstRightStepAndWaitForStop(host, tap: true)).IsEqual((true, 160, 112));
        AssertThat((session.World.Leader.X, session.World.Leader.Y)).IsEqual(((short)176, (short)120));
    }

    [TestCase]
    public async Task Smooth_switch_stands_on_the_last_classic_step_as_the_menu_closes()
    {
        using var run = new SettingsRun();
        using var host = new WorldBoundaryHost(run.Config);
        var main = host.Main;
        var session = main.Dynamic!;
        var world = session.World;
        AssertThat(session.MovementMode).IsEqual(ExplorationMovementMode.Classic);
        AssertThat(await host.FirstRightStep(tap: false, () => host.Tap(Key.Escape))).IsEqual((false, 176, 120));
        await host.WaitFor(() => main.Menu!.Mode == ExplorationMenuMode.MainMenu, "menu immediately after stepping");
        AssertThat(world.IsPartyWalking).IsTrue();
        var leader = world.Leader;
        var trail = world.PartyTrail.ToArray();
        await Tap(host, Key.Up, Key.Enter, Key.Up, Key.Enter, Key.Escape);
        (bool Walking, int Frame)? closed = null;
        void Observe()
        {
            if (main.Menu!.Mode == ExplorationMenuMode.Closed)
                closed ??= (world.IsPartyWalking, main.WorldRenderPlan!.LeaderFrameIndex);
        }
        main.UpdateCompleted += Observe;
        try { await Tap(host, Key.Escape); }
        finally { main.UpdateCompleted -= Observe; }
        AssertThat(session.MovementMode).IsEqual(ExplorationMovementMode.Smooth);
        AssertThat(closed!.Value).IsEqual((false, 9));
        AssertThat(world.Leader).IsEqual(leader);
        AssertThat(world.PartyTrail.SequenceEqual(trail)).IsTrue();
    }

    [TestCase]
    public async Task Movement_switch_keeps_the_party_in_place_and_changes_the_next_step_in_both_directions()
    {
        using var run = new SettingsRun();
        using var host = new WorldBoundaryHost(run.Config);
        var session = host.Main.Dynamic!;
        var world = session.World;
        await host.WaitFor(() => world.FrameNumber > 0, "free exploration");
        AssertThat(session.MovementMode).IsEqual(ExplorationMovementMode.Classic);
        await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Up);
        async Task Switch(ExplorationMovementMode mode)
        {
            var leader = world.Leader;
            var trail = world.PartyTrail.ToArray();
            var poses = world.PartyMemberPoses.ToArray();
            await Tap(host, Key.Enter, Key.Escape, Key.Escape);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            AssertThat(ReferenceEquals(host.Main.Dynamic, session)).IsTrue();
            AssertThat(session.MovementMode).IsEqual(mode);
            AssertThat((world.Leader.X, world.Leader.Y, world.Leader.Direction)).IsEqual((leader.X, leader.Y, leader.Direction));
            AssertThat(world.PartyTrail.SequenceEqual(trail)).IsTrue();
            AssertThat(world.PartyMemberPoses.SequenceEqual(poses)).IsTrue();
        }
        await Switch(ExplorationMovementMode.Smooth);
        AssertThat(await FirstRightStepAndWaitForStop(host, tap: true)).IsEqual((true, 160, 112));
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)176, (short)120));
        await Tap(host, Key.Escape, Key.Enter);
        await Switch(ExplorationMovementMode.Classic);
        AssertThat(await FirstRightStepAndWaitForStop(host, tap: false)).IsEqual((false, 192, 128));
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)192, (short)128));
    }

    [TestCase]
    public async Task Audio_adjustment_does_not_suppress_a_held_direction_when_the_menu_closes()
    {
        using var run = new SettingsRun();
        using var host = new WorldBoundaryHost(run.Config);
        var world = host.Main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0, "free exploration");
        await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Down, Key.Down);
        uint frame = world.FrameNumber;
        host.Press(Key.Right);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.DesktopSettings.MusicMuted).IsTrue();
        await Tap(host, Key.Escape, Key.Escape);
        await host.WaitFor(() => world.FrameNumber > frame, "first classic tick after closing the menu");
        host.Release(Key.Right);
        AssertThat(world.Leader.X).IsGreater((short)160);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Direction_held_while_switching_requires_release_even_after_echo(bool switchBack)
    {
        using var run = new SettingsRun();
        using var host = new WorldBoundaryHost(run.Config);
        var session = host.Main.Dynamic!;
        var world = session.World;
        await host.WaitFor(() => world.FrameNumber > 0, "free exploration");
        await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Up);
        if (switchBack) await Tap(host, Key.Enter);
        host.Press(Key.Right);
        await host.AwaitUpdates(1);
        await Tap(host, Key.Escape, Key.Escape);
        AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat(session.MovementMode).IsEqual(switchBack ? ExplorationMovementMode.Classic : ExplorationMovementMode.Smooth);
        uint frame = world.FrameNumber;
        host.SendRaw(Key.Right, pressed: true, echo: true);
        host.SendRaw(Key.Right, pressed: true);
        await host.WaitFor(() => world.FrameNumber - frame >= 3, "held key across world ticks");
        AssertThat(session.IsStepping).IsFalse();
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)160, (short)112));
        host.Release(Key.Right);
        AssertThat(await FirstRightStepAndWaitForStop(host, tap: false)).IsEqual(switchBack ? (false, 176, 120) : (true, 160, 112));
        AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)176, (short)120));
    }

    private static async Task<(bool Stepping, int X, int Y)> FirstRightStepAndWaitForStop(WorldBoundaryHost host, bool tap)
    {
        var session = host.Main.Dynamic!;
        uint frame = session.World.FrameNumber;
        var first = await host.FirstRightStep(tap);
        await host.WaitFor(() => session.World.FrameNumber - frame >= 3, "one step and stop");
        AssertThat(session.IsStepping).IsFalse();
        return first;
    }

    [TestCase]
    public async Task Movement_preference_survives_two_older_slots_restart_and_new_game()
    {
        using var run = new SettingsRun();
        File.WriteAllText(run.Path, SettingsWithoutMovementPreference);
        using (var host = new WorldBoundaryHost(run.Config))
        {
            var main = host.Main;
            await host.WaitFor(() => main.Dynamic!.World.FrameNumber > 0, "first exploration update");
            AssertThat(main.Dynamic!.MovementMode).IsEqual(ExplorationMovementMode.Classic);
            await WorldScriptWordSaveTests.SelectFirstSaveSlot(host);
            await Tap(host, Key.Enter, Key.Down, Key.Enter);
            AssertThat(main.SaveStorage!.SlotExists(1) && main.SaveStorage.SlotExists(2)).IsTrue();
            await Tap(host, Key.Escape, Key.Up, Key.Enter);
            AssertThat(main.MenuView!.SystemItemLines[9]).IsEqual("MOVEMENT: SMOOTH");
            await Tap(host, Key.Down, Key.Down, Key.Enter, Key.Enter); // Load slot 2
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            AssertThat(main.CurrentRecoverySlot).IsEqual(2);
            AssertThat(main.Dynamic!.MovementMode).IsEqual(ExplorationMovementMode.Smooth);
            await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Down, Key.Enter, Key.Enter); // Load slot 1
            AssertThat(main.CurrentRecoverySlot).IsEqual(1);
            AssertThat(main.Dynamic!.MovementMode).IsEqual(ExplorationMovementMode.Smooth);
            AssertThat(main.Menu!.SystemItemLabel(9)).IsEqual("MOVEMENT: SMOOTH");
        }
        using (var restarted = new WorldBoundaryHost(GameSceneConfiguration.Create(run.Config.AssetRootUri,
            titleMenu: true, language: "zh-Hans", saveDirectory: run.Config.SaveDirectory, settingsPath: run.Storage.SettingsPath,
            movementMode: ExplorationMovementMode.Classic)))
        {
            var main = restarted.Main;
            await WorldScriptWordSaveTests.OpenTitleMenu(restarted);
            restarted.Tap(Key.Enter);
            await restarted.WaitFor(() => main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing && main.Dynamic!.World.FrameNumber > 0, "new game");
            AssertThat(main.Dynamic!.MovementMode).IsEqual(ExplorationMovementMode.Smooth);
            AssertThat(main.DesktopSettings.MasterVolume).IsEqual(0.625);
            AssertThat(main.DesktopSettings.Mobile.TouchHudOpacity).IsEqual(60);
            await Tap(restarted, Key.Escape, Key.Up, Key.Enter, Key.Up);
            AssertThat(main.MenuView!.SystemItemLines[9]).IsEqual("移动模式: 平滑");
            await Tap(restarted, Key.Enter);
            AssertThat(main.MenuView.SystemItemLines[9]).IsEqual("移动模式: 经典");
        }
        using var classic = new WorldBoundaryHost(GameSceneConfiguration.Create(run.Config.AssetRootUri,
            titleMenu: false, saveDirectory: run.Config.SaveDirectory, settingsPath: run.Storage.SettingsPath));
        var newGame = classic.Main.Dynamic!;
        AssertThat(newGame.MovementMode).IsEqual(ExplorationMovementMode.Classic);
        await classic.WaitFor(() => newGame.World.FrameNumber > 0, "new game with classic preference");
        await Tap(classic, Key.Escape, Key.Up, Key.Enter, Key.Down, Key.Enter, Key.Enter);
        AssertThat(ReferenceEquals(newGame, classic.Main.Dynamic)).IsFalse();
        AssertThat(classic.Main.CurrentRecoverySlot).IsEqual(1);
        AssertThat(classic.Main.Dynamic!.MovementMode).IsEqual(ExplorationMovementMode.Classic);
        AssertThat(await FirstRightStepAndWaitForStop(classic, tap: false)).IsEqual((false, 176, 120));
    }

    [TestCase]
    public async Task System_rows_and_selected_bitmap_labels_fit_the_logical_viewport()
    {
        using var run = new SettingsRun();
        using var host = new WorldBoundaryHost(run.Config);
        await host.WaitFor(() => host.Main.Dynamic!.World.FrameNumber > 0, "first exploration update");
        await Tap(host, Key.Escape, Key.Up, Key.Enter);
        var view = host.Main.MenuView!;
        var screen = new Rect2I(0, 0, 320, 200);
        AssertThat(screen.Encloses(view.ActiveBoxPlans.Single().TotalRect)).IsTrue();
        AssertThat(view.InteractiveItemRects.Count).IsEqual(10);
        AssertThat(view.SystemItemLines[9]).IsEqual("MOVEMENT: CLASSIC");
        var font = ResourceLoader.Load<PalDialogueFont>($"{run.Config.AssetRootUri}/Dialogue/Dialogue/Font.tres",
            cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        int InkColumns(char character)
        {
            var glyph = font.GetGlyph(character);
            return Enumerable.Range(0, glyph.Width).Count(x => Enumerable.Range(0, glyph.Height).Any(y => glyph.IsSet(x, y)));
        }
        for (int i = 0; i < 10; i++)
        {
            if (i > 0) await Tap(host, Key.Down);
            var row = view.InteractiveItemRects[i].Rect;
            AssertThat(view.ActiveBoxPlans.Single().BodyRect.Encloses(row)).IsTrue();
            if (i > 0) AssertThat(view.InteractiveItemRects[i - 1].Rect.Intersects(row)).IsFalse();
            AssertThat(host.Main.Menu!.SelectedSystemItem).IsEqual(i);
            AssertThat(view.RenderedCursorFrame).IsEqual(PalUiSpriteSheet.CursorActive);
            int highlightedColumns = Enumerable.Range(row.Position.X, row.Size.X).Count(x =>
                Enumerable.Range(row.Position.Y, row.Size.Y).Any(y =>
                    view.TextBuffer.GetPixel(x, y).Index == PalMenuView.HighlightTextPaletteIndex));
            // Count every inked column of the uncropped fixture glyphs, including the final label.
            AssertThat(highlightedColumns).IsEqual(view.SystemItemLines[i].Sum(InkColumns));
        }
    }

    [TestCase(false, 2, "", "", Timeout = 20000)]
    [TestCase(true, 2, "", "", Timeout = 20000)]
    [TestCase(false, 3, ".tmp", "temp-open", Timeout = 20000)]
    [TestCase(true, 3, ".tmp", "temp-open", Timeout = 20000)]
    [TestCase(false, 5, ".bak", "backup-rename", Timeout = 20000)]
    [TestCase(true, 5, ".bak", "backup-rename", Timeout = 20000)]
    [TestCase(true, 3, "", "", Timeout = 20000)]
    [TestCase(true, 5, "", "", Timeout = 20000)]
    [TestCase(true, 2, ".tmp", "temp-open", Timeout = 20000)]
    [TestCase(true, 4, "", "", Timeout = 20000)]
    [TestCase(true, 6, "", "", Timeout = 20000)]
    public async Task System_audio_edit_changes_only_its_row_and_cancel_neither_retries_nor_reverts(
        bool fractional, int row, string blocker, string reason)
    {
        using var run = new SettingsRun();
        var original = fractional ? new DesktopSettings(0.625, 0.375, 0.125) : new DesktopSettings(0.63, 0.38, 0.13);
        var (key, edited, label) = row switch
        {
            2 => (Key.Enter, original with { MusicMuted = true }, "MUSIC: OFF"),
            3 => (Key.Enter, original with { SoundMuted = true }, "SOUND: OFF"),
            4 => (Key.Right, original with { MasterVolume = 0.73 }, "MASTER: 73%"),
            5 => (Key.Right, original with { BgmVolume = 0.48 }, "BGM: 48%"),
            6 => (Key.Right, original with { SfxVolume = 0.23 }, "SFX: 23%"),
            _ => throw new ArgumentOutOfRangeException(nameof(row)),
        };
        AssertThat(run.Storage.Save(original)).IsEqual(new DesktopSettingsWriteResult(true, null));
        byte[] before = File.ReadAllBytes(run.Path);
        bool blocked = blocker.Length != 0;
        if (blocked)
        {
            Directory.CreateDirectory(run.Path + blocker);
            File.WriteAllText(run.Path + blocker + "/marker", "keep");
        }

        using var logs = new FakeLoggerFactory();
        using (var host = new WorldBoundaryHost(run.Config, logs))
        {
            var main = host.Main;
            await host.WaitFor(() => main.Dynamic!.World.FrameNumber > 0, "first exploration update");
            await Tap(host, Key.Escape, Key.Up, Key.Enter);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.SystemItems);
            AssertApplied(main, original);
            AssertThat(main.MenuView!.SystemItemLines.Skip(4).Take(3).ToArray())
                .ContainsExactly("MASTER: 63%", "BGM: 38%", "SFX: 13%");
            await Tap(host, Key.Escape);
            AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
            AssertThat(logs.Events.Any(e => e.EventId.Name is "DesktopSettingsSaved" or "DesktopSettingsSaveFailed")).IsFalse();
            AssertThat(File.ReadAllBytes(run.Path).SequenceEqual(before)).IsTrue();

            await Tap(host, Key.Enter);
            for (int i = 0; i < row; ++i) await Tap(host, Key.Down);
            AssertThat(main.Menu.SelectedSystemItem).IsEqual(row);
            await Tap(host, key);
            AssertApplied(main, edited);
            AssertThat(main.MenuView.SystemItemLines[row]).IsEqual(label);
            var receipt = logs.Events.Single(e => e.EventId.Name is "DesktopSettingsSaved" or "DesktopSettingsSaveFailed");
            AssertThat(receipt.EventId.Name).IsEqual(blocked ? "DesktopSettingsSaveFailed" : "DesktopSettingsSaved");
            if (blocked)
            {
                AssertThat(receipt.Properties["Reason"]).IsEqual(reason);
                AssertThat(File.ReadAllBytes(run.Path).SequenceEqual(before)).IsTrue();
                AssertThat(File.ReadAllText(run.Path + blocker + "/marker")).IsEqual("keep");
                Directory.Delete(run.Path + blocker, recursive: true);
            }
            AssertThat(run.Storage.Load()).IsEqual(blocked ? original : edited);
            AssertThat(File.Exists(run.Path + ".tmp") || File.Exists(run.Path + ".bak")).IsFalse();

            // The directory is writable again: Escape must not retry a failed edit.
            logs.Clear();
            await Tap(host, Key.Escape);
            AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
            await Tap(host, Key.Enter);
            AssertThat(main.MenuView.SystemItemLines[row]).IsEqual(label);
            for (int i = row; i < 8; ++i) await Tap(host, Key.Down);
            await AssertQuitRequest(host, logs);
            AssertApplied(main, edited);
            var previousAudio = main.AudioHost!.StateMachine;
            await Tap(host, Key.Up, Key.Enter);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            AssertThat(ReferenceEquals(previousAudio, main.AudioHost.StateMachine)).IsFalse();
            AssertApplied(main, edited);
            AssertThat(logs.Events.Any(e => e.EventId.Name is "DesktopSettingsSaved" or "DesktopSettingsSaveFailed")).IsFalse();
            AssertThat(main.SaveStorage!.SlotExists(1)).IsFalse();
        }

        using var restarted = new WorldBoundaryHost(run.Config, logs);
        await restarted.WaitFor(() => restarted.Main.Dynamic!.World.FrameNumber > 0, "restart exploration");
        AssertApplied(restarted.Main, blocked ? original : edited);
        logs.Clear();
        await Tap(restarted, Key.Escape, Key.Up, Key.Enter, Key.Up, Key.Up);
        await AssertQuitRequest(restarted, logs);
    }

    private static async Task AssertQuitRequest(WorldBoundaryHost host, FakeLoggerFactory logs)
    {
        int quits = 0;
        void Quit() => quits++;
        host.Main.QuitRequested += Quit;
        try { await Tap(host, Key.Enter); }
        finally { host.Main.QuitRequested -= Quit; }
        AssertThat(quits).IsEqual(1);
        AssertThat(logs.Events.Single(e => e.EventId.Name == "QuitRequestedFromMenu").Properties["Source"]).IsEqual("system-menu");
        AssertThat(logs.Events.Any(e => e.EventId.Name is "DesktopSettingsSaved" or "DesktopSettingsSaveFailed")).IsFalse();
    }

    [TestCase("valid", "")]
    [TestCase("missing-key", "")]
    [TestCase("wrong-type", "invalid-bgmVolume")]
    [TestCase("clamped", "")]
    [TestCase("no-trailing-space", "")]
    [TestCase("inside-value", "invalid-json")]
    [TestCase("empty", "empty-file")]
    public void Startup_applies_only_complete_settings_objects_from_disk(string input, string reason)
    {
        using var run = new SettingsRun();
        // These are actual file lengths, not a simulated short return from GetBuffer.
        const string valid = """{"musicMuted":true,"masterVolume":0.6,"bgmVolume":0.4,"sfxVolume":0.25}""";
        string json = input switch
        {
            "valid" => valid + " \r\n",
            "no-trailing-space" => valid,
            "inside-value" => valid[..^2],
            "missing-key" => """{"musicMuted":true,"masterVolume":0.6,"sfxVolume":0.25}""",
            "wrong-type" => """{"musicMuted":true,"masterVolume":0.6,"bgmVolume":"0.4","sfxVolume":0.25}""",
            "clamped" => """{"musicMuted":true,"masterVolume":1.2,"bgmVolume":-0.1,"sfxVolume":0.25}""",
            "empty" => "",
            _ => throw new ArgumentOutOfRangeException(nameof(input)),
        };
        var expected = input switch
        {
            "valid" or "no-trailing-space" => new DesktopSettings(0.6, 0.4, 0.25, MusicMuted: true),
            "missing-key" => new DesktopSettings(0.6, 1, 0.25, MusicMuted: true),
            "clamped" => new DesktopSettings(1, 0, 0.25, MusicMuted: true),
            _ => new DesktopSettings(1, 1, 1),
        };
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        File.WriteAllBytes(run.Path, bytes);
        AssertThat(run.Storage.TryLoad(out var loaded, out var failure)).IsEqual(reason.Length == 0);
        AssertThat(failure ?? "").IsEqual(reason);
        AssertThat(loaded).IsEqual(expected);
        using var host = new WorldBoundaryHost(run.Config);
        AssertApplied(host.Main, expected);
        AssertThat(File.ReadAllBytes(run.Path).SequenceEqual(bytes)).IsTrue();
    }

    [TestCase(",\"sfxVolume\":0.5", "", 0.5)]
    [TestCase("", "", 1.0)]
    [TestCase(",\"sfxVolume\":2", "", 1.0)]
    [TestCase(",\"sfxVolume\":0.5x", "invalid-json", 1.0)]
    [TestCase(",\"sfxVolume\":\"0.5\"", "invalid-sfxVolume", 1.0)]
    public void Zero_music_gain_survives_missing_or_clamped_sound_but_not_document_rejection(
        string soundField, string reason, double sound)
    {
        using var run = new SettingsRun();
        File.WriteAllText(run.Path, "{\"bgmVolume\":0" + soundField + "}");
        bool valid = reason.Length == 0;
        var expected = new DesktopSettings(1, valid ? 0 : 1, sound);
        AssertThat(run.Storage.TryLoad(out var loaded, out var failure)).IsEqual(valid);
        AssertThat(failure ?? "").IsEqual(reason);
        AssertThat(loaded).IsEqual(expected);
        using var host = new WorldBoundaryHost(run.Config);
        AssertApplied(host.Main, expected);
    }

    [TestCase]
    public void Exclusive_reader_denial_falls_back_without_overwriting_the_next_startup_source()
    {
        using var run = new SettingsRun();
        var original = new DesktopSettings(0.5, SoundMuted: true);
        AssertThat(run.Storage.Save(original).Published).IsTrue();
        byte[] before = File.ReadAllBytes(run.Path);
        using (File.Open(run.Path, FileMode.Open, System.IO.FileAccess.Read, FileShare.None))
        {
            // Native readers need not participate in advisory locks on Unix.
            bool read = run.Storage.TryLoad(out var loaded, out var reason);
            if (OperatingSystem.IsWindows())
            {
                AssertThat(read).IsFalse();
                AssertThat(reason).IsEqual("open-failed");
            }
            else if (!read) AssertThat(reason is "open-failed" or "missing").IsTrue();
            GD.Print($"Exclusive settings read: loaded={read}, reason={reason}");
            var expected = read ? original : DesktopSettings.Default;
            AssertThat(loaded).IsEqual(expected);
            using var host = new WorldBoundaryHost(run.Config);
            AssertApplied(host.Main, expected);
        }
        AssertThat(File.ReadAllBytes(run.Path).SequenceEqual(before)).IsTrue();
        using var restarted = new WorldBoundaryHost(run.Config);
        AssertApplied(restarted.Main, original);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Restart_reads_only_the_primary_even_with_valid_pending_and_backup_files(bool published)
    {
        using var run = new SettingsRun();
        var previous = new DesktopSettings(0.25, MusicMuted: true);
        var next = new DesktopSettings(0.75, SoundMuted: true);
        AssertThat(run.Storage.Save(previous).Published).IsTrue();
        var oldBytes = File.ReadAllBytes(run.Path);
        var newBytes = DesktopSettingsStorage.EncodeToUtf8(next);
        File.WriteAllBytes(run.Path + ".tmp", newBytes);
        File.Move(run.Path, run.Path + ".bak");
        if (published) File.Move(run.Path + ".tmp", run.Path);

        AssertThat(run.Storage.TryLoad(out var settings, out var reason)).IsEqual(published);
        AssertThat(reason ?? "").IsEqual(published ? "" : "missing");
        var expected = published ? next : new DesktopSettings(1, 1, 1);
        AssertThat(settings).IsEqual(expected);
        using var host = new WorldBoundaryHost(run.Config);
        AssertApplied(host.Main, expected);
        AssertThat(File.Exists(run.Path)).IsEqual(published);
        AssertThat(File.Exists(run.Path + ".tmp")).IsEqual(!published);
        AssertThat(File.ReadAllBytes(published ? run.Path : run.Path + ".tmp").SequenceEqual(newBytes)).IsTrue();
        AssertThat(File.ReadAllBytes(run.Path + ".bak").SequenceEqual(oldBytes)).IsTrue();
    }

    [TestCase(Timeout = 20000)]
    public async Task Read_only_primary_can_start_and_edit_receipt_matches_replacement_on_this_filesystem()
    {
        using var run = new SettingsRun();
        var original = new DesktopSettings(0.5, MusicMuted: true);
        var edited = original with { MusicMuted = false };
        AssertThat(run.Storage.Save(original).Published).IsTrue();
        byte[] before = File.ReadAllBytes(run.Path);
        using var logs = new FakeLoggerFactory();
        try
        {
            new FileInfo(run.Path).IsReadOnly = true;
            using (var host = new WorldBoundaryHost(run.Config, logs))
            {
                await host.WaitFor(() => host.Main.Dynamic!.World.FrameNumber > 0, "read-only startup");
                AssertApplied(host.Main, original);
                await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Down, Key.Down, Key.Escape);
                AssertThat(new FileInfo(run.Path).IsReadOnly).IsTrue();
                AssertThat(File.ReadAllBytes(run.Path).SequenceEqual(before)).IsTrue();
                await Tap(host, Key.Enter, Key.Enter);
                AssertApplied(host.Main, edited);
            }
            // Read-only file attributes are not a directory ACL: replacement may still succeed.
            bool replaced = !File.ReadAllBytes(run.Path).SequenceEqual(before);
            var receipt = logs.Events.Single(e => e.EventId.Name is "DesktopSettingsSaved" or "DesktopSettingsSaveFailed");
            AssertThat(receipt.EventId.Name).IsEqual(replaced ? "DesktopSettingsSaved" : "DesktopSettingsSaveFailed");
            if (!replaced) AssertThat(receipt.Properties["Reason"]).IsEqual("backup-rename");
            AssertThat(File.Exists(run.Path + ".tmp")).IsFalse();
            bool backup = File.Exists(run.Path + ".bak");
            if (backup) AssertThat(File.ReadAllBytes(run.Path + ".bak").SequenceEqual(before)).IsTrue();
            GD.Print($"Read-only primary: receipt={receipt.EventId.Name}, replaced={replaced}, backup={backup}");
            var current = replaced ? edited : original;
            using (var restarted = new WorldBoundaryHost(run.Config))
                AssertApplied(restarted.Main, current);

            // Isolate a subsequent overwrite with a read-only backup, not a read-only primary.
            new FileInfo(run.Path).IsReadOnly = false;
            string backupPath = run.Path + ".bak";
            if (!backup) File.WriteAllBytes(backupPath, before);
            new FileInfo(backupPath).IsReadOnly = true;
            byte[] prior = File.ReadAllBytes(run.Path);
            var next = current with { SfxVolume = 0.25 };
            var write = run.Storage.Save(next);
            GD.Print($"Read-only backup: published={write.Published}, reason={write.Reason}, backup={File.Exists(backupPath)}");
            AssertThat(File.Exists(run.Path + ".tmp")).IsFalse();
            if (write.Published)
            {
                AssertThat(write.Reason).IsNull();
                AssertThat(File.Exists(backupPath)).IsFalse();
                AssertThat(File.ReadAllBytes(run.Path).SequenceEqual(DesktopSettingsStorage.EncodeToUtf8(next))).IsTrue();
            }
            else
            {
                AssertThat(write.Reason).IsEqual("backup-rename");
                AssertThat(File.ReadAllBytes(run.Path).SequenceEqual(prior)).IsTrue();
                AssertThat(File.ReadAllBytes(backupPath).SequenceEqual(before)).IsTrue();
            }
            using var final = new WorldBoundaryHost(run.Config);
            AssertApplied(final.Main, write.Published ? next : current);
        }
        finally
        {
            foreach (string path in new[] { run.Path, run.Path + ".bak" })
                if (File.Exists(path)) new FileInfo(path).IsReadOnly = false;
        }
    }

    private static void AssertApplied(Main main, DesktopSettings expected)
    {
        AssertThat(main.DesktopSettings).IsEqual(expected);
        var audio = main.AudioHost!;
        AssertThat((audio.MasterVolume, audio.BgmVolume, audio.SfxVolume)).IsEqual((expected.MasterVolume, expected.BgmVolume, expected.SfxVolume));
        AssertThat((audio.MusicMuted, audio.SoundMuted)).IsEqual((expected.MusicMuted, expected.SoundMuted));
        var snapshot = main.AudioSnapshot!;
        AssertThat((snapshot.MusicEnabled, snapshot.SoundEnabled)).IsEqual((!expected.MusicMuted, !expected.SoundMuted));
        AssertThat(main.Menu!.SystemAudioSettings).IsEqual(new ExplorationSystemAudioSettings(
            expected.MusicMuted, expected.SoundMuted, expected.MasterVolumePercent, expected.BgmVolumePercent, expected.SfxVolumePercent));
    }

    private static async Task Tap(WorldBoundaryHost host, params Key[] keys)
    {
        foreach (Key key in keys)
        {
            host.Tap(key);
            await host.AwaitUpdates(1);
            host.AssertHealthy();
        }
    }

    private sealed class SettingsRun : IDisposable
    {
        private readonly SyntheticCampaignFixture fixture = SyntheticCampaignFixture.Create().Build();
        private readonly string root;
        private readonly float busDb = AudioServer.BusCount > 0 ? AudioServer.GetBusVolumeDb(0) : 0;
        private readonly bool muted = AudioServer.BusCount > 0 && AudioServer.IsBusMute(0);
        public DesktopSettingsStorage Storage { get; }
        public string Path => ProjectSettings.GlobalizePath(Storage.SettingsPath);
        public GameSceneConfiguration Config { get; }

        public SettingsRun()
        {
            root = $"user://settings-641-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            Storage = new DesktopSettingsStorage(root + "/settings.json");
            Config = fixture.CreateConfiguration("en", root + "/saves", battleSeed: 1, settingsPath: Storage.SettingsPath);
        }

        public void Dispose()
        {
            if (AudioServer.BusCount > 0)
            {
                AudioServer.SetBusMute(0, muted);
                AudioServer.SetBusVolumeDb(0, busDb);
            }
            var errors = new System.Collections.Generic.List<Exception>();
            try { CleanupUserDirectory(root); }
            catch (Exception error) { errors.Add(error); }
            try { fixture.Dispose(); }
            catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0) throw new AggregateException(errors);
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
