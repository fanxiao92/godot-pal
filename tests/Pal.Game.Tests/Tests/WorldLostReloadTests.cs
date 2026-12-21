using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldLostReloadTests
{
    [TestCase(false, Timeout = 25000)]
    [TestCase(true, Timeout = 25000)]
    public async Task Corrupt_recovery_slot_preserves_other_slot_count_and_playable_progress_on_title(bool coldStart)
    {
        using var fixture = ReloadCampaign();
        string root = $"user://lost-reload-{Guid.NewGuid():N}";
        var config = fixture.CreateConfiguration("en", root, titleMenu: true, settingsPath: root + "/settings.json");
        try
        {
            using (var host = new WorldBoundaryHost(config))
            {
                await EnterTitle(host);
                await Tap(host, Key.Enter);
                var main = host.Main;
                main.WorldCash!.Credit(11);
                await OpenSave(host);
                // Two digits distinguish the actual draw list from a default zero.
                for (int i = 0; i < 10; i++) await Tap(host, Key.Enter);
                var storage = main.SaveStorage!;
                AssertThat(PlayerSaveJson.Decode(storage.ReadSlot(1)!, main.SaveContentIdentity!).SavedTimes).IsEqual(10);
                main.WorldCash.Credit(11);
                await Tap(host, Key.Down, Key.Enter, Key.Escape, Key.Escape, Key.Escape);
                AssertThat(main.CurrentRecoverySlot).IsEqual(2);
                AssertThat(PlayerSaveJson.Decode(storage.ReadSlot(2)!, main.SaveContentIdentity!).Cash).IsEqual(22u);
                File.WriteAllText(ProjectSettings.GlobalizePath(storage.SlotPath(2)), "{");
                if (!coldStart)
                {
                    host.Tap(Key.Enter);
                    await host.WaitFor(() => main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu, "failed reload returns to title");
                    AssertThat(main.CurrentRecoverySlot).IsNull();
                    await ReselectAndWalk(host);
                }
            }
            if (coldStart)
            {
                using var cold = new WorldBoundaryHost(config);
                await EnterTitle(cold);
                await ReselectAndWalk(cold);
            }
        }
        finally
        {
            DeleteSaves(root);
        }
    }

    [TestCase(false, Timeout = 25000)]
    [TestCase(true, Timeout = 25000)]
    public async Task Each_search_at_the_same_reload_address_restores_once_and_returns_control(bool titleMenu)
    {
        using var fixture = ReloadCampaign();
        string root = $"user://repeat-reload-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
                "en", root, titleMenu, settingsPath: root + "/settings.json"));
            var main = host.Main;
            if (titleMenu)
            {
                await EnterTitle(host);
                await Tap(host, Key.Enter);
                // No current slot: the same event must still work after starting again.
                await AwaitExploration(host);
                host.Tap(Key.Enter);
                await host.WaitFor(() => main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu, "no slot returns to title");
                await Tap(host, Key.Enter);
                AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.Playing);
            }
            else await host.AwaitUpdates(1);

            main.WorldCash!.Credit(11);
            await OpenSave(host);
            await Tap(host, Key.Enter, Key.Escape, Key.Escape, Key.Escape);
            for (int request = 1; request <= 2; request++)
            {
                await AwaitExploration(host);
                main.WorldCash!.Credit(22);
                host.Tap(Key.Enter);
                await host.WaitFor(() => main.WorldLostReloadCompletions >= request || main.WorldLoadFailureTerminal
                    || main.TitleMenuSnapshot?.Phase == TitleMenuPhase.MainMenu, "reload from slot 1");
                await host.AwaitUpdates(4);
                AssertThat(main.WorldLostReloadDiagnostics).IsEqual(request);
                AssertThat(main.WorldLostReloadCompletions).IsEqual(request);
                AssertThat(main.WorldLostReloadFailure).IsNull();
                AssertThat(main.CurrentRecoverySlot).IsEqual(1);
                AssertThat(main.WorldCash!.Cash).IsEqual(11u);
            }
            await Walk(host);
        }
        finally
        {
            DeleteSaves(root);
        }
    }

    [TestCase(false, "valid", Timeout = 25000)]
    [TestCase(true, "valid", Timeout = 25000)]
    [TestCase(true, "none", Timeout = 25000)]
    [TestCase(true, "missing", Timeout = 25000)]
    [TestCase(true, "corrupt", Timeout = 25000)]
    public async Task Defeat_restores_saved_progress_or_allows_a_clean_new_game(bool titleMenu, string slot)
    {
        using var fixture = DefeatCampaign();
        string root = $"user://defeat-reload-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
                "en", root, titleMenu, settingsPath: root + "/settings.json"));
            var main = host.Main;
            if (titleMenu)
            {
                await EnterTitle(host);
                await Tap(host, Key.Enter);
            }
            else await host.AwaitUpdates(1);

            await PrepareSlot(host, slot);
            await LoseBattle(host);
            if (slot == "valid")
            {
                AssertThat(main.WorldLostReloadDiagnostics).IsEqual(1);
                AssertThat(main.WorldLostReloadCompletions).IsEqual(1);
                AssertThat(main.CurrentRecoverySlot).IsEqual(1);
                AssertThat(main.WorldCash!.Cash).IsEqual(11u);
            }
            else
            {
                AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
                AssertThat(main.CurrentRecoverySlot).IsNull();
                AssertThat(main.LastWorldBattleOutcome).IsNull();
                await Tap(host, Key.Enter);
                AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.Playing);
                AssertThat(main.WorldCash!.Cash).IsEqual(0u);
                AssertThat(main.WorldLostReloadDiagnostics).IsEqual(0);
            }
            AssertThat(main.RoleLiveState!.Roles[0].Hp).IsEqual(1);
            await Walk(host);
        }
        finally
        {
            DeleteSaves(root);
        }
    }

    [TestCase(false, Timeout = 25000)]
    [TestCase(true, Timeout = 25000)]
    public async Task Manual_rejection_keeps_the_world_and_the_next_script_reload_can_use_the_repaired_slot(bool confirm)
    {
        using var fixture = ReloadCampaign();
        string root = $"user://manual-reject-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", root, settingsPath: root + "/settings.json"));
            await host.AwaitUpdates(1);
            var main = host.Main;
            var original = main.Dynamic;
            main.WorldCash!.Credit(11);
            await OpenSave(host);
            await Tap(host, Key.Enter);
            var storage = main.SaveStorage!;
            byte[] good = storage.ReadSlot(1)!;
            File.WriteAllText(ProjectSettings.GlobalizePath(storage.SlotPath(1)), "{");
            main.WorldCash.Credit(22);
            await Tap(host, Key.Escape, Key.Down, Key.Enter, Key.Enter);
            AssertThat(main.WorldLoadFailureTerminal).IsTrue();
            AssertThat(main.WorldLoadFailure!.StartsWith("$ : the save is not well-formed JSON", StringComparison.Ordinal)).IsTrue();
            await Tap(host, confirm ? Key.Enter : Key.Escape);
            AssertThat(main.WorldLoadFailureTerminal).IsFalse();
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
            await Tap(host, Key.Escape, Key.Escape, Key.Escape);
            AssertThat(ReferenceEquals(original, main.Dynamic)).IsTrue();
            AssertThat(main.WorldLostReloadDiagnostics).IsEqual(0);
            AssertThat(main.WorldCash!.Cash).IsEqual(33u);
            AssertThat(main.CurrentRecoverySlot).IsEqual(1);
            AssertThat(storage.WriteSlot(1, good).Published).IsTrue();
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldLostReloadCompletions == 1 || main.WorldLoadFailureTerminal,
                "search after manual rejection");
            AssertThat(main.WorldLostReloadDiagnostics).IsEqual(1);
            AssertThat(main.WorldCash!.Cash).IsEqual(11u);
            await Walk(host);
        }
        finally
        {
            DeleteSaves(root);
        }
    }

    private static async Task PrepareSlot(WorldBoundaryHost host, string slot)
    {
        var main = host.Main;
        await AwaitExploration(host);
        main.WorldCash!.Credit(11);
        if (slot != "none")
        {
            await OpenSave(host);
            await Tap(host, Key.Enter, Key.Escape, Key.Escape, Key.Escape);
            AssertThat(main.CurrentRecoverySlot).IsEqual(1);
            string path = ProjectSettings.GlobalizePath(main.SaveStorage!.SlotPath(1));
            if (slot == "missing") File.Delete(path);
            if (slot == "corrupt") File.WriteAllText(path, "{");
            AssertThat(main.SaveStorage.SlotExists(1)).IsEqual(slot != "missing");
        }
        main.WorldCash.Credit(22);
    }

    private static async Task LoseBattle(WorldBoundaryHost host)
    {
        var main = host.Main;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleActive, "start scripted battle");
        var battle = main.WorldBattle!;
        ulong deadline = Time.GetTicksMsec() + 15000u;
        while (main.WorldBattleActive)
        {
            host.AssertHealthy();
            AssertThat(Time.GetTicksMsec() < deadline).IsTrue();
            if (main.WorldBattleMode == StoryBattlePresentation.AttackMenu) host.Tap(Key.D);
            await host.AwaitUpdates(1);
        }
        AssertThat(battle.Result!.Outcome).IsEqual(ClassicBattlePhase.Lost);
        await host.AwaitUpdates(4);
        host.AssertHealthy();
    }

    private static SyntheticCampaignFixture DefeatCampaign() => SyntheticCampaignFixture.Create()
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":"L0003","isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,3,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"requestReload","next":"L0004","source":{"index":3,"opcode":78,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .WithEventObject1Trigger(1)
        .WithRoles(roles =>
        {
            roles[0].Hp = 1;
            roles[0].MaxHp = 10;
            roles[0].AttackStrength = 1;
            roles[0].Defense = 0;
            roles[0].Dexterity = 1;
        })
        .WithEnemies(enemies =>
        {
            enemies[0].Health = 999;
            enemies[0].AttackStrength = 200;
            enemies[0].Dexterity = 200;
        })
        .Build();

    private static async Task ReselectAndWalk(WorldBoundaryHost host)
    {
        var main = host.Main;
        await Tap(host, Key.Down, Key.Enter);
        var title = main.TitleMenuSnapshot!;
        var overlay = main.WorldTitleMenuOverlay!;
        AssertThat(title.Phase).IsEqual(TitleMenuPhase.LoadSlotSelect);
        AssertThat(overlay.IsLoadSlotMenuVisible).IsTrue();
        AssertThat(title.SlotOccupied).ContainsExactly(true, true, false, false, false);
        AssertThat(overlay.LoadSlotOccupied.ToArray()).ContainsExactly(true, true, false, false, false);
        var counts = (title.SlotSavedTimes![0], overlay.LoadSlotSavedTimes[0], overlay.DigitSliceCount);
        AssertThat(overlay.LoadSlotSavedTimes[1]).IsEqual(0);
        await Tap(host, Key.Down, Key.Enter);
        AssertThat(main.TitleMenuSnapshot!.LastLoadError!.StartsWith("$ : the save is not well-formed JSON", StringComparison.Ordinal)).IsTrue();
        AssertThat(HasErrorInk(overlay)).IsTrue();
        await Tap(host, Key.Up);
        AssertThat(main.TitleMenuSnapshot!.LastLoadError).IsNull();
        AssertThat(HasErrorInk(overlay)).IsFalse();
        await Tap(host, Key.Enter);
        AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.Playing);
        AssertThat(main.CurrentRecoverySlot).IsEqual(1);
        AssertThat(main.WorldCash!.Cash).IsEqual(11u);
        await Walk(host);
        AssertThat(main.WorldLostReloadDiagnostics).IsEqual(0);
        AssertThat(counts).IsEqual((10, 10, 3));
    }

    private static bool HasErrorInk(PalTitleMenuOverlay overlay)
    {
        var text = overlay.TextBuffer;
        for (int y = 0; y < text.Height; y++)
            for (int x = 0; x < text.Width; x++)
                if (text.GetPixel(x, y) is { Index: PalTitleMenuOverlay.ErrorTextPaletteIndex, Alpha: > 0 }) return true;
        return false;
    }

    private static SyntheticCampaignFixture ReloadCampaign() => SyntheticCampaignFixture.Create()
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"requestReload","next":"L0002","source":{"index":1,"opcode":78,"operands":[0,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .WithEventObject1Trigger(1)
        .Build();

    private static async Task EnterTitle(WorldBoundaryHost host)
    {
        await host.AwaitUpdates(1);
        if (host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroLogo) await Tap(host, Key.Enter);
        if (host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash) await Tap(host, Key.Enter);
        AssertThat(host.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
    }

    private static Task AwaitExploration(WorldBoundaryHost host) =>
        host.WaitFor(() => host.Main.Dynamic is { BlocksSceneUpdates: false, World.EnteringScene: false }
            && host.Main.ActiveWorldTransition is null, "exploration accepts input");

    private static async Task OpenSave(WorldBoundaryHost host)
    {
        await AwaitExploration(host);
        await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Enter);
        AssertThat(host.Main.Menu!.SystemIntent).IsEqual(ExplorationSystemIntent.Save);
    }

    private static async Task Walk(WorldBoundaryHost host)
    {
        var main = host.Main;
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat(main.WorldBattle).IsNull();
        AssertThat(main.Dynamic!.Trigger).IsNull();
        AssertThat(main.Dynamic.PendingAutoLostReload).IsNull();
        AssertThat(main.WorldLoadFailureTerminal).IsFalse();
        host.Press(Key.Right);
        await host.WaitFor(() => main.Exploration!.Leader.X > 160, "walk after recovery");
        host.Release(Key.Right);
        host.AssertHealthy();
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

    private static void DeleteSaves(string root)
    {
        string disk = ProjectSettings.GlobalizePath(root);
        if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
    }
}
