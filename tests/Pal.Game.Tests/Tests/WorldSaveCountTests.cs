using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Game.Cutscene;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldSaveCountTests
{
    [TestCase(2, 9, Timeout = 25000)]
    [TestCase(9, 2, Timeout = 25000)]
    public async Task Saving_after_load_advances_the_highest_manual_count_on_both_lists_and_cold_title(
        int first, int fifth)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://save-count-601-{Guid.NewGuid():N}";
        GameSceneConfiguration Configuration(bool titleMenu = false) => fixture.CreateConfiguration(
            language: "en", saveDirectory: root, titleMenu: titleMenu, settingsPath: root + "/settings.json");
        try
        {
            using (var host = new WorldBoundaryHost(Configuration()))
            {
                await SeedAndLoadFirst(host, first, fifth);
                host.Main.WorldCash!.Credit(11);
                await OpenSave(host);
                AssertThat(host.Main.MenuView!.RenderedNumberDigitCount).IsEqual(5);
                await Tap(host, Key.Enter);
                AssertSlot(host, 1, 10, 11);
                AssertThat(host.Main.MenuView.RenderedNumberDigitCount).IsEqual(6);
                host.Main.WorldCash.Credit(11);
                await Tap(host, Key.Down, Key.Enter);
                AssertSlot(host, 2, 11, 22);
                AssertThat(host.Main.MenuView.RenderedNumberDigitCount).IsEqual(7);

                host.Main.WorldCash.Credit(11);
                await Tap(host, Key.Escape, Key.Down, Key.Enter);
                AssertThat(host.Main.Menu!.SystemIntent).IsEqual(ExplorationSystemIntent.Load);
                AssertThat(host.Main.Menu.SelectedSaveSlot).IsEqual(2);
                AssertThat(host.Main.MenuView.RenderedNumberDigitCount).IsEqual(7);
                await Tap(host, Key.Enter);
                AssertLoaded(host, 2, 22);
            }

            using var fresh = new WorldBoundaryHost(Configuration(titleMenu: true));
            await fresh.AwaitUpdates(1);
            if (fresh.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroLogo) await Tap(fresh, Key.Enter);
            if (fresh.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash) await Tap(fresh, Key.Enter);
            await Tap(fresh, Key.Down, Key.Enter, Key.Down);
            var title = fresh.Main.TitleMenuSnapshot!;
            AssertThat(title.Phase).IsEqual(TitleMenuPhase.LoadSlotSelect);
            AssertThat(title.SelectedLoadSlot).IsEqual(2);
            AssertThat(title.SlotSavedTimes!).ContainsExactly(10, 11, 0, 0, fifth);
            await Tap(fresh, Key.Enter);
            AssertThat(fresh.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.Playing);
            AssertLoaded(fresh, 2, 22);
            await OpenSave(fresh);
            await Tap(fresh, Key.Enter);
            AssertSlot(fresh, 1, 12, 22);
        }
        finally
        {
            string disk = ProjectSettings.GlobalizePath(root);
            if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Confirmation_reads_all_five_slots_even_when_the_list_is_already_open()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://save-refresh-601-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en", saveDirectory: root, settingsPath: root + "/settings.json"));
            await SeedAndLoadFirst(host, 2, 9);
            await OpenSave(host);
            AssertThat(host.Main.MenuView!.RenderedNumberDigitCount).IsEqual(5);
            SeedSlots(host, (2, 20), (3, 99), (4, 80));
            await Tap(host, Key.Enter);
            AssertSlot(host, 1, 100, 0);
            AssertThat(host.Main.MenuView.RenderedNumberDigitCount).IsEqual(10); // 100, 20, 99, 80, 9
            await Tap(host, Key.Enter);
            AssertSlot(host, 1, 101, 0);
        }
        finally
        {
            string disk = ProjectSettings.GlobalizePath(root);
            if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
        }
    }

    // Characterize the safety boundary while the visible WORD rollover policy is undecided.
    [TestCase(65535, 2, Timeout = 25000)]
    [TestCase(2, 65534, Timeout = 25000)]
    public async Task Full_current_count_keeps_the_original_and_world_playable_on_overwrite_and_save_as(
        int first, int fifth)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://save-limit-601-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en", saveDirectory: root, settingsPath: root + "/settings.json"));
            await SeedAndLoadFirst(host, first, fifth);
            await OpenSave(host);
            if (fifth == 65534) await Tap(host, Key.Enter);
            AssertSlot(host, 1, 65535, 0);
            var storage = host.Main.SaveStorage!;
            byte[] original = storage.ReadSlot(1)!;
            host.Main.WorldCash!.Credit(11);
            await Tap(host, Key.Enter);
            AssertThat(storage.ReadSlot(1)!.SequenceEqual(original)).IsTrue();
            await Tap(host, Key.Down, Key.Enter);
            AssertThat(host.Main.Menu!.SelectedSaveSlot).IsEqual(2);
            AssertThat(host.Main.Menu.PendingSave).IsNull();
            AssertThat(storage.SlotExists(2)).IsFalse();
            AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);
            AssertThat(host.Main.MenuView!.RenderedNumberDigitCount).IsEqual(fifth == 65534 ? 13 : 9);
            await Tap(host, Key.Escape, Key.Escape, Key.Escape);
            AssertThat(host.Main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
            AssertThat(host.Main.WorldCash.Cash).IsEqual(11u);
            host.Press(Key.Right);
            await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "walk after rejected save");
            host.Release(Key.Right);
            host.AssertHealthy();
        }
        finally
        {
            string disk = ProjectSettings.GlobalizePath(root);
            if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
        }
    }

    [TestCase(4, Timeout = 25000)]
    [TestCase(5, Timeout = 25000)]
    public async Task Another_full_slot_does_not_block_saving_after_cancel(int target)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://save-other-limit-601-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en", saveDirectory: root, settingsPath: root + "/settings.json"));
            await SeedAndLoadFirst(host, 2, 65535);
            var storage = host.Main.SaveStorage!;
            byte[] original = storage.ReadSlot(5)!;
            host.Main.WorldCash!.Credit(11);
            await OpenSave(host);
            await Tap(host, Key.Down, Key.Down, Key.Down, Key.Down);
            AssertThat(host.Main.Menu!.SelectedSaveSlot).IsEqual(5);
            await Tap(host, Key.Escape);
            AssertThat(host.Main.Menu.Mode).IsEqual(ExplorationMenuMode.SystemItems);
            AssertThat(storage.ReadSlot(5)!.SequenceEqual(original)).IsTrue();
            AssertSlot(host, 1, 2, 0);

            await Tap(host, Key.Enter);
            if (target == 4) await Tap(host, Key.Up);
            await Tap(host, Key.Enter);
            // Temporary compatibility: preserve the low-count session's existing sequence.
            AssertSlot(host, target, 3, 11);
            AssertThat(host.Main.MenuView!.RenderedNumberDigitCount).IsEqual(target == 4 ? 9 : 5);
            if (target == 4) AssertThat(storage.ReadSlot(5)!.SequenceEqual(original)).IsTrue();
            await Tap(host, Key.Enter);
            AssertSlot(host, target, 4, 11);
        }
        finally
        {
            string disk = ProjectSettings.GlobalizePath(root);
            if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
        }
    }

    private static async Task SeedAndLoadFirst(WorldBoundaryHost host, int first, int fifth)
    {
        await host.AwaitUpdates(1);
        await OpenSave(host);
        await Tap(host, Key.Enter, Key.Escape);
        SeedSlots(host, (1, first), (5, fifth));
        await Tap(host, Key.Down, Key.Enter, Key.Enter);
        AssertLoaded(host, 1, 0);
    }

    private static void SeedSlots(WorldBoundaryHost host, params (int Slot, int Times)[] slots)
    {
        var storage = host.Main.SaveStorage!;
        var original = PlayerSaveJson.Decode(storage.ReadSlot(1)!, host.Main.SaveContentIdentity!);
        foreach (var (slot, times) in slots)
        {
            var seed = new PlayerSaveV2(original.FormatVersion, slot, times, original.ContentIdentity,
                original.Roles, original.PartyRoleIds, original.Inventory, original.Cash, original.World);
            AssertThat(storage.WriteSlot(slot, PlayerSaveJson.EncodeToUtf8(seed)).Published).IsTrue();
        }
    }

    private static async Task OpenSave(WorldBoundaryHost host)
    {
        await host.WaitFor(() => host.Main.Dynamic is { BlocksSceneUpdates: false, World.EnteringScene: false }
            && host.Main.ActiveWorldTransition is null, "committed exploration before opening System");
        await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Enter);
        AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
        AssertThat(host.Main.Menu.SystemIntent).IsEqual(ExplorationSystemIntent.Save);
    }

    private static void AssertSlot(WorldBoundaryHost host, int slot, int times, uint cash)
    {
        var saved = PlayerSaveJson.Decode(host.Main.SaveStorage!.ReadSlot(slot)!, host.Main.SaveContentIdentity!);
        AssertThat(saved.SavedTimes).IsEqual(times);
        AssertThat(saved.SaveSlot).IsEqual(slot);
        AssertThat(saved.World.SceneId).IsEqual(1);
        AssertThat(saved.Cash).IsEqual(cash);
        AssertThat(host.Main.CurrentRecoverySlot).IsEqual(slot);
    }

    private static void AssertLoaded(WorldBoundaryHost host, int slot, uint cash)
    {
        AssertThat(host.Main.WorldLoadFailure).IsNull();
        AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat(host.Main.CurrentRecoverySlot).IsEqual(slot);
        AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(1);
        AssertThat(host.Main.WorldCash!.Cash).IsEqual(cash);
    }

    private static async Task Tap(WorldBoundaryHost host, params Key[] keys)
    {
        foreach (var key in keys)
        {
            host.Tap(key);
            await host.AwaitUpdates(1);
            host.AssertHealthy();
        }
    }
}
