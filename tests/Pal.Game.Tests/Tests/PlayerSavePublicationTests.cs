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
using Pal.Tests.Fixtures;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class PlayerSavePublicationTests
{
    [TestCase("", "", 3, 22, Timeout = 25000)]
    [TestCase(".tmp", "temp-open", 1, 11, Timeout = 25000)]
    [TestCase(".bak", "backup-rename", 1, 11, Timeout = 25000)]
    public async Task Overwrite_only_advances_verified_progress_in_menu_and_fresh_title(
        string blocker, string reason, int expectedTimes, int expectedCash)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://save-publication-603-{Guid.NewGuid():N}";
        string disk = ProjectSettings.GlobalizePath(root);
        GameSceneConfiguration Configuration(bool titleMenu = false) => fixture.CreateConfiguration(
            language: "en", saveDirectory: root, titleMenu: titleMenu, settingsPath: root + "/settings.json");
        try
        {
            using var logs = new FakeLoggerFactory();
            using (var host = new WorldBoundaryHost(Configuration(), logs))
            {
                await host.AwaitUpdates(1);
                await host.WaitFor(() => host.Main.Dynamic is { BlocksSceneUpdates: false, World.EnteringScene: false }
                    && host.Main.ActiveWorldTransition is null, "committed exploration before opening System");
                var storage = host.Main.SaveStorage!;
                string path = ProjectSettings.GlobalizePath(storage.SlotPath(1));
                var menu = host.Main.Menu!;
                host.Main.WorldCash!.Credit(11);
                await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Enter);
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
                AssertThat(menu.SystemIntent).IsEqual(ExplorationSystemIntent.Save);
                await Tap(host, Key.Enter);
                byte[] original = storage.ReadSlot(1)!;
                AssertThat(PlayerSaveJson.Decode(original, fixture.SourceIdentity).SavedTimes).IsEqual(1);

                // Make the current recovery slot different from the overwrite target.
                await Tap(host, Key.Down, Key.Enter, Key.Up);
                AssertThat(host.Main.CurrentRecoverySlot).IsEqual(2);
                AssertThat(menu.SelectedSaveSlot).IsEqual(1);
                host.Main.WorldCash.Credit(11);
                bool blocked = blocker.Length != 0;
                if (blocked)
                {
                    Directory.CreateDirectory(path + blocker);
                    File.WriteAllText(Path.Combine(path + blocker, "marker"), "keep");
                }
                logs.Clear();
                await Tap(host, Key.Enter);
                AssertThat(menu.PendingSave).IsNull();
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
                var receipt = logs.Events.Single(e => e.EventId.Name is "WorldSaveCompleted" or "WorldSaveFailed" or "WorldSaveRejected");
                AssertThat(receipt.Properties["Slot"]).IsEqual(1);
                AssertThat(host.Main.CurrentRecoverySlot).IsEqual(blocked ? 2 : 1);
                byte[] current = storage.ReadSlot(1)!;
                if (blocked)
                {
                    AssertThat(receipt.EventId.Name).IsEqual("WorldSaveFailed");
                    AssertThat(receipt.Properties["Reason"]).IsEqual(reason);
                    AssertThat(current.SequenceEqual(original)).IsTrue();
                    AssertThat(File.ReadAllText(Path.Combine(path + blocker, "marker"))).IsEqual("keep");
                }
                else
                {
                    AssertThat(receipt.EventId.Name).IsEqual("WorldSaveCompleted");
                    AssertThat(receipt.Properties["SavedTimes"]).IsEqual(3);
                }
                AssertThat(File.Exists(path + ".tmp")).IsFalse();
                AssertThat(File.Exists(path + ".bak")).IsFalse();
                var saved = PlayerSaveJson.Decode(current, fixture.SourceIdentity);
                AssertThat(saved.SavedTimes).IsEqual(expectedTimes);
                AssertThat(saved.Cash).IsEqual((uint)expectedCash);

                // The next successful save exposes any hidden increment on the failed attempt.
                host.Main.WorldCash.Credit(11);
                await Tap(host, Key.Down, Key.Enter, Key.Up);
                var next = PlayerSaveJson.Decode(storage.ReadSlot(2)!, fixture.SourceIdentity);
                AssertThat(next.SavedTimes).IsEqual(blocked ? 3 : 4);
                AssertThat(next.Cash).IsEqual(33u);
                await Tap(host, Key.Escape, Key.Down, Key.Enter);
                AssertThat(menu.SystemIntent).IsEqual(ExplorationSystemIntent.Load);
                AssertThat(menu.SelectedSaveSlot).IsEqual(1);
                await Tap(host, Key.Enter);
                AssertThat(host.Main.WorldLoadFailure).IsNull();
                AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
                AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);
                AssertThat(host.Main.WorldCash!.Cash).IsEqual((uint)expectedCash);
            }

            using var fresh = new WorldBoundaryHost(Configuration(titleMenu: true));
            await fresh.AwaitUpdates(1);
            if (fresh.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroLogo) await Tap(fresh, Key.Enter);
            if (fresh.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash) await Tap(fresh, Key.Enter);
            AssertThat(fresh.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
            await Tap(fresh, Key.Down, Key.Enter);
            var title = fresh.Main.TitleMenuSnapshot!;
            AssertThat(title.Phase).IsEqual(TitleMenuPhase.LoadSlotSelect);
            AssertThat(title.SelectedLoadSlot).IsEqual(1);
            AssertThat(title.SlotSavedTimes![0]).IsEqual(expectedTimes);
            await Tap(fresh, Key.Enter);
            AssertThat(fresh.Main.TitleMenuSnapshot!.LastLoadError).IsNull();
            AssertThat(fresh.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.Playing);
            AssertThat(fresh.Main.CurrentRecoverySlot).IsEqual(1);
            AssertThat(fresh.Main.WorldCash!.Cash).IsEqual((uint)expectedCash);
        }
        finally
        {
            if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
        }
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
