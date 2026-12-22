using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Core.Settings;
using Pal.Game.Cutscene;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests.Mobile;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Mobile")]
public sealed class MobileDirectTouchUiTests
{
    private static Vector2 CenterOf(Rect2I rect) =>
        new(rect.Position.X + rect.Size.X / 2f, rect.Position.Y + rect.Size.Y / 2f);

    [TestCase(Timeout = 20000)]
    public async Task Desktop_platform_instantiates_zero_mobile_direct_touch_overlay()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en"));
        await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "desktop startup");

        AssertThat(host.Main.IsMobilePlatform).IsFalse();
        AssertThat(host.Main.MobileDirectTouchOverlay).IsNull();
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_dialogue_confirm_waitForAnyKey_and_ending_respond_to_direct_touch_and_ignore_emulated_mouse()
    {
        // Trigger script: Dialogue -> 0x000A confirm (Yes -> HP=77 -> waitForAnyKey; No -> HP=33) -> end
        const string dialogueConfirmAndWaitScript = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"confirmNoJump","to":"L0006","next":"L0003","source":{"index":2,"opcode":10,"operands":[6,0,0]}},
              {"label":"L0003","op":"changeHp","scope":1,"amount":-7,"next":"L0004","source":{"index":3,"opcode":27,"operands":[1,65529,0]}},
              {"label":"L0004","op":"waitForAnyKey","next":"L0005","source":{"index":4,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":"L0006","source":{"index":5,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0006","op":"changeHp","scope":1,"amount":-20,"next":"L0007","source":{"index":6,"opcode":27,"operands":[1,65516,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(dialogueConfirmAndWaitScript)
            .WithEventObject1Trigger(1)
            .Build();

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
            language: "en",
            platformOverride: RuntimePlatform.Android));
        await host.AwaitUpdates(1);
        await host.WaitFor(
            () => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring } && host.Main.ActiveWorldTransition is null,
            "android startup");

        AssertThat(host.Main.MobileDirectTouchOverlay).IsNotNull();
        AssertThat(host.Main.MobileDirectTouchOverlay!.Visible).IsFalse();

        // Trigger NPC directly in front of leader
        host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
        await host.WaitFor(() => host.Main.Display is { IsActive: true }, "dialogue started");
        await host.WaitFor(() => host.Main.Display!.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, "dialogue ready for advance");

        // Top-right button shows SKIP strictly to the left of reserved x=303..318 gear slot
        var overlay = host.Main.MobileDirectTouchOverlay!;
        AssertThat(overlay.HasTopActionButton).IsTrue();
        AssertThat(overlay.TopActionButtonLabel).IsEqual("SKIP");
        AssertThat(overlay.TopActionButtonRect.End.X <= 303).IsTrue();

        // Emulated mouse click and canceled touch MUST NOT advance dialogue
        SceneRunnerInput.SendEmulatedMouseClick(host.Main, new Vector2(160, 100));
        SceneRunnerInput.SendTouch(host.Main, new Vector2(160, 100), pressed: true, index: 0, canceled: true);
        await host.AwaitUpdates(3);
        AssertThat(host.Main.Display!.IsActive).IsTrue();

        // Native touch tap on screen advances dialogue -> enters 0x000A confirm dialog
        SceneRunnerInput.TapTouch(host.Main, new Vector2(160, 100));
        await host.WaitFor(() => host.Main.WorldConfirmDialogActive, "confirm dialog opened");

        // Direct tap on Yes box confirms Yes (sets HP=77) and enters waitForAnyKey
        Vector2 yesCenter = CenterOf(host.Main.WorldConfirmDialogView!.YesButtonRect);
        SceneRunnerInput.TapTouch(host.Main, yesCenter);
        await host.WaitFor(
            () => host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind == "waitForAnyKey",
            "waitForAnyKey reached after Yes");
        AssertThat(host.Main.RoleLiveState!.Roles[0].Hp).IsEqual(93);
        AssertThat(overlay.HasTopActionButton).IsTrue();

        // Tap top-right SKIP button clears waitForAnyKey and returns to exploration
        SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.TopActionButtonRect));
        await host.WaitFor(() => host.Main.Dynamic is { Trigger: null, Phase: DynamicEventPhase.Exploring }, "returned to exploration");

        // 0x00A0 Ending: advance timed fade steps until WaitingForEndingKey, then clear via direct touch
        AssertThat(host.Main.StartWorldEndingForHost()).IsTrue();
        await host.AwaitUpdates(2);
        AssertThat(host.Main.WorldEndingActive).IsTrue();
        AssertThat(overlay.HasTopActionButton).IsTrue();

        var cutscenePlayer = host.Main.WorldCutscenePlayer!;
        for (int i = 0; i < 128 && !cutscenePlayer.WaitingForEndingKey && host.Main.WorldEndingActive; i++)
            host.Main.StepWorldEndingForHost(1000);
        AssertThat(cutscenePlayer.WaitingForEndingKey).IsTrue();

        SceneRunnerInput.TapTouch(host.Main, new Vector2(160, 100));
        await host.WaitFor(() => !cutscenePlayer.WaitingForEndingKey, "direct touch cleared WaitingForEndingKey");

        for (int i = 0; i < 128 && host.Main.WorldEndingActive; i++)
            host.Main.StepWorldEndingForHost(1000);
        AssertThat(host.Main.WorldEndingCompleted).IsTrue();
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_title_screen_supports_direct_touch_for_new_game_and_load_slot()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string saveNs = $"user://mobile-665-title-{Guid.NewGuid():N}";
        string disk = ProjectSettings.GlobalizePath(saveNs);

        try
        {
            // First create a valid save in Slot 1 via a quick session
            using (var seedHost = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en",
                saveDirectory: saveNs,
                platformOverride: RuntimePlatform.Android)))
            {
                await seedHost.WaitFor(() => seedHost.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "seed startup");
                seedHost.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Cancel);
                await seedHost.WaitFor(() => seedHost.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "seed menu open");
                var sysRect = seedHost.Main.MenuView!.InteractiveItemRects
                    .First(r => seedHost.Main.Menu!.Entries[r.Index].Page == ExplorationMenuPage.System).Rect;
                SceneRunnerInput.TapTouch(seedHost.Main, CenterOf(sysRect));
                await seedHost.WaitFor(() => seedHost.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "seed system items");
                SceneRunnerInput.TapTouch(seedHost.Main, CenterOf(seedHost.Main.MenuView!.InteractiveItemRects[0].Rect));
                await seedHost.WaitFor(() => seedHost.Main.Menu?.Mode == ExplorationMenuMode.SystemMenu, "seed save slots");
                SceneRunnerInput.TapTouch(seedHost.Main, CenterOf(seedHost.Main.MenuView!.InteractiveItemRects[0].Rect));
                await seedHost.WaitFor(() => seedHost.Main.SaveStorage!.SlotExists(1), "slot 1 saved");
            }

            // 1. Title screen direct tap -> LoadGame -> Back -> LoadGame -> Slot 1
            using (var titleHost = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en",
                saveDirectory: saveNs,
                titleMenu: true,
                platformOverride: RuntimePlatform.Android)))
            {
                for (int i = 0; i < 10 && titleHost.Main.TitleMenuSnapshot?.Phase != TitleMenuPhase.MainMenu; i++)
                {
                    SceneRunnerInput.TapTouch(titleHost.Main, new Vector2(160, 100));
                    await titleHost.AwaitUpdates(2);
                }
                AssertThat(titleHost.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);

                Vector2 loadBtn = CenterOf(titleHost.Main.WorldTitleMenuOverlay!.GetMainMenuOptionRect(TitleMenuOption.LoadGame));
                SceneRunnerInput.TapTouch(titleHost.Main, loadBtn);
                await titleHost.WaitFor(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect, "entered LoadSlotSelect");

                // Verify BACK button does not overlap Slot 1
                var overlay = titleHost.Main.MobileDirectTouchOverlay!;
                AssertThat(overlay.HasTopActionButton).IsTrue();
                AssertThat(overlay.TopActionButtonRect.Intersects(titleHost.Main.WorldTitleMenuOverlay!.GetLoadSlotRect(1))).IsFalse();

                SceneRunnerInput.TapTouch(titleHost.Main, CenterOf(overlay.TopActionButtonRect));
                await titleHost.WaitFor(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu, "back to MainMenu");

                SceneRunnerInput.TapTouch(titleHost.Main, loadBtn);
                await titleHost.WaitFor(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect, "re-entered LoadSlotSelect");
                SceneRunnerInput.TapTouch(titleHost.Main, CenterOf(titleHost.Main.WorldTitleMenuOverlay!.GetLoadSlotRect(1)));
                await titleHost.WaitFor(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing, "loaded slot 1 into Playing");
                titleHost.AssertHealthy();
            }

            // 2. Title screen direct tap -> NewGame -> Playing
            using (var newGameHost = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en",
                saveDirectory: saveNs,
                titleMenu: true,
                platformOverride: RuntimePlatform.Android)))
            {
                for (int i = 0; i < 10 && newGameHost.Main.TitleMenuSnapshot?.Phase != TitleMenuPhase.MainMenu; i++)
                {
                    SceneRunnerInput.TapTouch(newGameHost.Main, new Vector2(160, 100));
                    await newGameHost.AwaitUpdates(2);
                }
                AssertThat(newGameHost.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);

                Vector2 newGameBtn = CenterOf(newGameHost.Main.WorldTitleMenuOverlay!.GetMainMenuOptionRect(TitleMenuOption.NewGame));
                SceneRunnerInput.TapTouch(newGameHost.Main, newGameBtn);
                await newGameHost.WaitFor(() => newGameHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing, "started new game by tap");
                newGameHost.AssertHealthy();
            }
        }
        finally
        {
            if (Directory.Exists(disk))
                Directory.Delete(disk, recursive: true);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_system_menu_supports_direct_touch_categories_pagination_and_back()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithObjects(objects =>
            {
                for (int i = 0; i < 25; i++)
                    objects.Add(new PalCampaignObject { ObjectId = 300 + i, View = "item", RawWords = [0, 10, 0, 0, 0, 0, 1] });
            })
            .WithWords("en", words =>
            {
                for (int i = 0; i < 25; i++)
                    words[300 + i] = $"Item{i:D2}";
            })
            .Build();

        string root = $"user://mobile-665-menu-{Guid.NewGuid():N}";
        string disk = ProjectSettings.GlobalizePath(root);
        Directory.CreateDirectory(disk);

        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en",
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android));
            await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "menu startup");

            for (int i = 0; i < 25; i++)
                host.Main.WorldInventory!.AddItem(300 + i, 1);

            host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Cancel);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "main menu opened");

            var overlay = host.Main.MobileDirectTouchOverlay!;
            AssertThat(overlay.HasTopActionButton).IsTrue();
            AssertThat(overlay.TopActionButtonLabel).IsEqual("BACK");
            AssertThat(overlay.TopActionButtonRect.End.X <= 303).IsTrue();

            // 1. Direct tap Status category -> tap BACK closes menu
            Rect2I statusRect = host.Main.MenuView!.InteractiveItemRects
                .First(r => host.Main.Menu!.Entries[r.Index].Page == ExplorationMenuPage.Status).Rect;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(statusRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Status, "status opened by tap");
            SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.TopActionButtonRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Closed, "status closed by BACK");

            // 2. Re-open -> direct tap Items category -> verify PG+ / PG- pagination works
            host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Cancel);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "re-opened main menu");
            Rect2I itemsRect = host.Main.MenuView!.InteractiveItemRects
                .First(r => host.Main.Menu!.Entries[r.Index].Page == ExplorationMenuPage.Items).Rect;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(itemsRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Items, "items opened by tap");
            AssertThat(overlay.ArePageButtonsVisible).IsTrue();

            int cursorBeforePageDown = host.Main.Menu!.SelectedEquipItem;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.PageNextButtonRect));
            await host.WaitFor(() => host.Main.Menu!.SelectedEquipItem > cursorBeforePageDown, "PG+ jumped bag page");
            int cursorAfterPageDown = host.Main.Menu!.SelectedEquipItem;

            SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.PagePrevButtonRect));
            await host.WaitFor(() => host.Main.Menu!.SelectedEquipItem < cursorAfterPageDown, "PG- returned bag page");

            SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.TopActionButtonRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Closed, "items closed by BACK");

            // 3. Re-open -> direct tap System -> toggle Music directly -> BACK -> BACK -> Closed
            host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Cancel);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "re-opened for system");
            Rect2I systemRect = host.Main.MenuView!.InteractiveItemRects
                .First(r => host.Main.Menu!.Entries[r.Index].Page == ExplorationMenuPage.System).Rect;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(systemRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "system items opened");

            bool mutedBefore = host.Main.DesktopSettings.MusicMuted;
            Rect2I musicRowRect = host.Main.MenuView!.InteractiveItemRects[(int)ExplorationSystemItemKind.MusicToggle].Rect;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(musicRowRect));
            await host.WaitFor(() => host.Main.DesktopSettings.MusicMuted != mutedBefore, "music toggled by direct tap");

            SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.TopActionButtonRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "back to main menu");
            SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.TopActionButtonRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Closed, "closed main menu");
            host.AssertHealthy();
        }
        finally
        {
            if (Directory.Exists(disk))
                Directory.Delete(disk, recursive: true);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_shop_supports_direct_touch_tabs_item_rows_confirm_and_back()
    {
        // Trigger script: 0x0026 showBuyMenu storeId=5 -> end
        const string shopScript = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showBuyMenu","storeId":5,"next":"L0002","source":{"index":1,"opcode":38,"operands":[5,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = SyntheticCampaignFixture.Create()
            .WithStores(stores => stores.Add(new PalCampaignStore { StoreId = 5, Items = [101, 201, 202] }))
            .WithCommandsJson(shopScript)
            .WithEventObject1Trigger(1)
            .Build();

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
            language: "en",
            platformOverride: RuntimePlatform.Android));
        await host.AwaitUpdates(1);
        await host.WaitFor(
            () => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring } && host.Main.ActiveWorldTransition is null,
            "shop startup");

        host.Main.WorldCash!.Credit(5000);
        uint cashStart = host.Main.WorldCash.Cash;

        host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
        await host.WaitFor(() => host.Main.Shop is { Mode: ExplorationShopMode.BuyList }, "shop opened in BuyList");

        var overlay = host.Main.MobileDirectTouchOverlay!;
        AssertThat(overlay.HasTopActionButton).IsTrue();
        AssertThat(overlay.TopActionButtonLabel).IsEqual("BACK");
        AssertThat(overlay.AreShopTabsVisible).IsTrue();
        AssertThat(overlay.IsShopBuyTabActive).IsTrue();

        var firstBuyRow = host.Main.Shop!.BuyRowsView()[0];
        Rect2I firstRowRect = host.Main.ShopView!.VisibleRowRects[0].Rect;

        // 1. Direct tap first item -> BuyConfirm -> direct tap No -> no deduction
        SceneRunnerInput.TapTouch(host.Main, CenterOf(firstRowRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.BuyConfirm, "BuyConfirm opened by tap");
        SceneRunnerInput.TapTouch(host.Main, CenterOf(host.Main.ShopView!.ConfirmNoRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.BuyList, "BuyConfirm cancelled by No tap");
        AssertThat(host.Main.WorldCash.Cash).IsEqual(cashStart);

        // 2. Direct tap first item -> BuyConfirm -> direct tap Yes -> item purchased
        SceneRunnerInput.TapTouch(host.Main, CenterOf(firstRowRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.BuyConfirm, "BuyConfirm re-opened");
        SceneRunnerInput.TapTouch(host.Main, CenterOf(host.Main.ShopView!.ConfirmYesRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.BuyList, "purchase completed by Yes tap");
        AssertThat(host.Main.WorldCash.Cash).IsEqual(cashStart - (uint)firstBuyRow.Price);
        AssertThat(host.Main.WorldInventory!.GetAmount(firstBuyRow.ObjectId)).IsGreaterEqual(1);

        // 3. Direct tap SELL tab -> SellList -> direct tap item -> Yes -> item sold
        SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.ShopSellTabRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.SellList, "switched to SellList by tab tap");
        AssertThat(overlay.IsShopBuyTabActive).IsFalse();

        uint cashBeforeSell = host.Main.WorldCash.Cash;
        int sellIdx = host.Main.ShopView!.VisibleRowRects
            .First(r => host.Main.Shop!.SellRowsView()[r.Index].ObjectId == firstBuyRow.ObjectId).Index;
        Rect2I sellRowRect = host.Main.ShopView!.VisibleRowRects.First(r => r.Index == sellIdx).Rect;
        SceneRunnerInput.TapTouch(host.Main, CenterOf(sellRowRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.SellConfirm, "SellConfirm opened by tap");
        SceneRunnerInput.TapTouch(host.Main, CenterOf(host.Main.ShopView!.ConfirmYesRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.SellList, "sale completed by Yes tap");
        AssertThat(host.Main.WorldCash.Cash).IsGreater(cashBeforeSell);

        // 4. Direct tap BUY tab -> switches back to BuyList
        SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.ShopBuyTabRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.BuyList, "switched back to BuyList");

        // 5. Direct tap top-right BACK -> closes shop
        SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.TopActionButtonRect));
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.Closed, "shop closed by BACK tap");
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_direct_touch_overlay_hides_virtual_buttons_when_hidden_while_preserving_direct_screen_tap()
    {
        const string dialogueScript = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(dialogueScript)
            .WithEventObject1Trigger(1)
            .Build();

        string root = $"user://mobile-665-hidden-{Guid.NewGuid():N}";
        string disk = ProjectSettings.GlobalizePath(root);
        Directory.CreateDirectory(disk);
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en",
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android));
            await host.AwaitUpdates(1);
            await host.WaitFor(
                () => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring } && host.Main.ActiveWorldTransition is null,
                "android startup");

            host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
            await host.WaitFor(() => host.Main.Display is { IsActive: true }
                && host.Main.Display.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, "dialogue ready");

            var overlay = host.Main.MobileDirectTouchOverlay!;
            AssertThat(overlay.Visible).IsTrue();
            AssertThat(overlay.HasTopActionButton).IsTrue();

            // Switching TouchHudVisibility -> Hidden must hide virtual button strip immediately
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudVisibility = TouchHudVisibility.Hidden });
            await host.AwaitUpdates(2);
            AssertThat(overlay.Visible).IsFalse();
            AssertThat(overlay.HasTopActionButton).IsFalse();

            // Direct screen tap must still advance and close dialogue
            SceneRunnerInput.TapTouch(host.Main, new Vector2(160, 100));
            await host.WaitFor(() => host.Main.Display is not { IsActive: true }, "dialogue advanced while overlay hidden");
            host.AssertHealthy();
        }
        finally
        {
            if (Directory.Exists(disk))
                Directory.Delete(disk, recursive: true);
        }
    }
}
