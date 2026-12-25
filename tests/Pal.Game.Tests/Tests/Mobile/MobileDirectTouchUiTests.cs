using System;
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

namespace Pal.Game.Tests.Mobile;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Mobile")]
public sealed class MobileDirectTouchUiTests
{
    private static Vector2 CenterOf(Rect2I rect) =>
        new(rect.Position.X + rect.Size.X / 2f, rect.Position.Y + rect.Size.Y / 2f);

    private static Rect2 MapCanvasRectToScreen(Main main, Rect2I rect)
    {
        Vector2 topLeft = main.MapGameCanvasToScreen(new Vector2(rect.Position.X, rect.Position.Y));
        Vector2 bottomRight = main.MapGameCanvasToScreen(new Vector2(rect.End.X, rect.End.Y));
        return new Rect2(topLeft, bottomRight - topLeft);
    }

    [TestCase(Timeout = 20000)]
    public async Task Desktop_platform_instantiates_zero_mobile_direct_touch_overlay()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en"));
        await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "desktop startup");

        AssertThat(host.Main.IsMobilePlatform).IsFalse();
        AssertThat(host.Main.MobileDirectTouchOverlay).IsNull();
        AssertThat(host.Main.MobileOuterHud).IsNull();
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_19_5_by_9_dialogue_has_no_skip_button_blocks_pillarbox_taps_and_cutscenes_use_outer_skip_and_back_icons()
    {
        // Trigger script: Dialogue -> 0x000A confirm (Yes -> HP=93 -> waitForAnyKey; No -> HP=80) -> end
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

        // Configure 19.5:9 widescreen with left cutout safe area
        host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1080));
        await host.AwaitUpdates(1);

        var outerHud = host.Main.MobileOuterHud!;
        var overlay = host.Main.MobileDirectTouchOverlay!;
        var layout = host.Main.MobileLayout!.Value;
        AssertThat(overlay.Visible).IsFalse();

        // Trigger NPC directly in front of leader
        host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
        await host.WaitFor(() => host.Main.Display is { IsActive: true }, "dialogue started");
        await host.WaitFor(() => host.Main.Display!.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, "dialogue ready for advance");

        // Plain dialogue (no overlaid skippable cutscene):
        // - NO skip button (neither outer nor in-canvas), NO menu icon, NO joystick, ONLY ⚙ gear remains
        AssertThat(outerHud.IsGearButtonVisible).IsTrue();
        AssertThat(outerHud.IsContextActionVisible).IsFalse();
        AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.None);
        AssertThat(outerHud.IsInteractActionVisible).IsFalse();
        AssertThat(host.Main.MobileOuterJoystickHud!.Visible).IsFalse();
        AssertThat(overlay.Visible).IsFalse();

        // Emulated mouse click, canceled touch, and pillarbox blank-bar taps MUST NOT advance dialogue
        SceneRunnerInput.SendEmulatedMouseClick(host.Main, new Vector2(160, 100));
        SceneRunnerInput.SendTouch(host.Main, new Vector2(160, 100), pressed: true, index: 0, canceled: true);
        var leftPillarPoint = new Vector2(layout.GameRect.X * 0.5f, layout.ScreenHeight * 0.5f);
        var rightPillarBlank = outerHud.ContextActionRect.GetCenter();
        AssertThat(layout.IsInsideGameRect(leftPillarPoint.X, leftPillarPoint.Y)).IsFalse();
        AssertThat(layout.IsInsideGameRect(rightPillarBlank.X, rightPillarBlank.Y)).IsFalse();
        SceneRunnerInput.TapScreenTouch(host.Main, leftPillarPoint, index: 0);
        SceneRunnerInput.TapScreenTouch(host.Main, rightPillarBlank, index: 0);
        await host.AwaitUpdates(3);
        AssertThat(host.Main.Display!.IsActive).IsTrue();

        // Native touch tap inside middle 320x200 game canvas advances dialogue -> enters 0x000A confirm dialog
        // The dialogue child can park the script after Main has already published its HUD.
        (Guid Id, int Update)? firstConfirm = null;
        void ObserveConfirm()
        {
            if (firstConfirm is null && host.Main.PendingWorldConfirm is { } request)
                firstConfirm = (request.Id, host.UpdateCount);
        }

        host.Main.UpdateCompleted += ObserveConfirm;
        try
        {
            SceneRunnerInput.TapTouch(host.Main, new Vector2(160, 100));
            ulong deadline = Time.GetTicksMsec() + 10000;
            await host.WaitFor(() => host.Main.WorldConfirmDialogActive, "confirm dialog requested");
            var requestId = host.Main.PendingWorldConfirm!.Id;
            ulong now = Time.GetTicksMsec();
            if (now > deadline) throw new TimeoutException("Timed out waiting for Main to publish the confirm request.");
            await host.WaitFor(() => firstConfirm.HasValue, "Main published the confirm request", (int)(deadline - now));
            var published = firstConfirm!.Value;
            AssertThat(published.Update).IsEqual(host.UpdateCount);
            AssertThat(published.Id).IsEqual(requestId);
            AssertThat(host.Main.PendingWorldConfirm!.Id).IsEqual(requestId);
            AssertThat(host.Main.WorldConfirmDialogActive).IsTrue();
        }
        finally { host.Main.UpdateCompleted -= ObserveConfirm; }

        // Confirm dialog shows outer ↩ Back icon below ⚙
        AssertThat(host.Main.WorldConfirmDialogView!.IsShown).IsTrue();
        AssertThat(outerHud.IsContextActionVisible).IsTrue();
        AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.Back);

        // Direct tap on Yes box confirms Yes (sets HP=93) and enters waitForAnyKey
        Vector2 yesCenter = CenterOf(host.Main.WorldConfirmDialogView!.YesButtonRect);
        SceneRunnerInput.TapTouch(host.Main, yesCenter);
        await host.WaitFor(
            () => host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind == "waitForAnyKey",
            "waitForAnyKey reached after Yes");
        AssertThat(host.Main.RoleLiveState!.Roles[0].Hp).IsEqual(93);

        // Skippable waitForAnyKey shows outer ⏭ Skip icon; tapping it clears waitForAnyKey and returns to exploration
        AssertThat(outerHud.IsContextActionVisible).IsTrue();
        AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.Skip);
        SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
        await host.WaitFor(() => host.Main.Dynamic is { Trigger: null, Phase: DynamicEventPhase.Exploring }, "returned to exploration");

        // 0x00A0 Ending: shows outer ⏭ Skip icon; tapping outer Skip clears WaitingForEndingKey
        AssertThat(host.Main.StartWorldEndingForHost()).IsTrue();
        await host.AwaitUpdates(2);
        AssertThat(host.Main.WorldEndingActive).IsTrue();
        AssertThat(outerHud.IsContextActionVisible).IsTrue();
        AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.Skip);

        var cutscenePlayer = host.Main.WorldCutscenePlayer!;
        for (int i = 0; i < 128 && !cutscenePlayer.WaitingForEndingKey && host.Main.WorldEndingActive; i++)
            host.Main.StepWorldEndingForHost(1000);
        AssertThat(cutscenePlayer.WaitingForEndingKey).IsTrue();

        SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
        await host.WaitFor(() => !cutscenePlayer.WaitingForEndingKey, "outer Skip icon cleared WaitingForEndingKey");

        for (int i = 0; i < 128 && host.Main.WorldEndingActive; i++)
            host.Main.StepWorldEndingForHost(1000);
        AssertThat(host.Main.WorldEndingCompleted).IsTrue();
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task Android_title_screen_supports_direct_touch_for_new_game_and_load_slot_with_outer_back_icon()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string saveNs = $"user://mobile-709-title-{Guid.NewGuid():N}";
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

            // 1. Title screen direct tap -> LoadGame -> Outer ↩ Back -> LoadGame -> Slot 1
            using (var titleHost = new WorldBoundaryHost(fixture.CreateConfiguration(
                language: "en",
                saveDirectory: saveNs,
                titleMenu: true,
                platformOverride: RuntimePlatform.Android)))
            {
                titleHost.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1080));
                await titleHost.AwaitUpdates(1);

                var outerHud = titleHost.Main.MobileOuterHud!;
                for (int i = 0; i < 10 && titleHost.Main.TitleMenuSnapshot?.Phase != TitleMenuPhase.MainMenu; i++)
                {
                    if (outerHud.ActiveContextAction == MobileContextActionKind.Skip)
                        SceneRunnerInput.TapScreenTouch(titleHost.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
                    else
                        SceneRunnerInput.TapTouch(titleHost.Main, new Vector2(160, 100));
                    await titleHost.AwaitUpdates(2);
                }
                AssertThat(titleHost.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
                AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.None);

                Vector2 loadBtn = CenterOf(titleHost.Main.WorldTitleMenuOverlay!.GetMainMenuOptionRect(TitleMenuOption.LoadGame));
                SceneRunnerInput.TapTouch(titleHost.Main, loadBtn);
                await titleHost.WaitFor(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect, "entered LoadSlotSelect");

                // Outer ↩ Back icon sits in right safe area, never overlapping Slot 1
                AssertThat(outerHud.IsContextActionVisible).IsTrue();
                AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.Back);
                Rect2 slot1Screen = MapCanvasRectToScreen(titleHost.Main, titleHost.Main.WorldTitleMenuOverlay!.GetLoadSlotRect(1));
                AssertThat(outerHud.ContextActionRect.Intersects(slot1Screen)).IsFalse();

                SceneRunnerInput.TapScreenTouch(titleHost.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
                await titleHost.WaitFor(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu, "back to MainMenu via outer Back icon");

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
    public async Task Android_system_menu_supports_outer_back_icon_and_non_overlapping_pagination()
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

        string root = $"user://mobile-709-menu-{Guid.NewGuid():N}";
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

            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1080));
            await host.AwaitUpdates(1);

            for (int i = 0; i < 25; i++)
                host.Main.WorldInventory!.AddItem(300 + i, 1);

            var outerHud = host.Main.MobileOuterHud!;
            var overlay = host.Main.MobileDirectTouchOverlay!;

            // Open system menu via outer 📜 icon
            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "main menu opened");

            AssertThat(outerHud.IsContextActionVisible).IsTrue();
            AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.Back);
            AssertThat(overlay.Visible).IsFalse();

            // 1. Direct tap Status category -> tap outer ↩ Back closes menu
            Rect2I statusRect = host.Main.MenuView!.InteractiveItemRects
                .First(r => host.Main.Menu!.Entries[r.Index].Page == ExplorationMenuPage.Status).Rect;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(statusRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Status, "status opened by tap");
            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Closed, "status closed by outer Back icon");

            // 2. Re-open -> direct tap Items category -> verify PG+ / PG- pagination works and never overlaps ⚙ or ↩
            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "re-opened main menu");
            Rect2I itemsRect = host.Main.MenuView!.InteractiveItemRects
                .First(r => host.Main.Menu!.Entries[r.Index].Page == ExplorationMenuPage.Items).Rect;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(itemsRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Items, "items opened by tap");
            AssertThat(overlay.ArePageButtonsVisible).IsTrue();

            Rect2 pgPrevScreen = MapCanvasRectToScreen(host.Main, overlay.PagePrevButtonRect);
            Rect2 pgNextScreen = MapCanvasRectToScreen(host.Main, overlay.PageNextButtonRect);
            AssertThat(pgPrevScreen.Intersects(outerHud.SettingsGearRect)).IsFalse();
            AssertThat(pgNextScreen.Intersects(outerHud.SettingsGearRect)).IsFalse();
            AssertThat(pgNextScreen.Intersects(outerHud.ContextActionRect)).IsFalse();

            int cursorBeforePageDown = host.Main.Menu!.SelectedEquipItem;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.PageNextButtonRect));
            await host.WaitFor(() => host.Main.Menu!.SelectedEquipItem > cursorBeforePageDown, "PG+ jumped bag page");
            int cursorAfterPageDown = host.Main.Menu!.SelectedEquipItem;

            SceneRunnerInput.TapTouch(host.Main, CenterOf(overlay.PagePrevButtonRect));
            await host.WaitFor(() => host.Main.Menu!.SelectedEquipItem < cursorAfterPageDown, "PG- returned bag page");

            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Closed, "items closed by outer Back icon");

            // 3. Re-open -> direct tap System -> toggle Music directly -> outer ↩ Back -> outer ↩ Back -> Closed
            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "re-opened for system");
            Rect2I systemRect = host.Main.MenuView!.InteractiveItemRects
                .First(r => host.Main.Menu!.Entries[r.Index].Page == ExplorationMenuPage.System).Rect;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(systemRect));
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "system items opened");

            bool mutedBefore = host.Main.DesktopSettings.MusicMuted;
            Rect2I musicRowRect = host.Main.MenuView!.InteractiveItemRects[(int)ExplorationSystemItemKind.MusicToggle].Rect;
            SceneRunnerInput.TapTouch(host.Main, CenterOf(musicRowRect));
            await host.WaitFor(() => host.Main.DesktopSettings.MusicMuted != mutedBefore, "music toggled by direct tap");

            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
            await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "back to main menu");
            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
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
    public async Task Android_shop_supports_non_overlapping_tabs_item_rows_confirm_and_outer_back_icon()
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

        host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1080));
        await host.AwaitUpdates(1);

        host.Main.WorldCash!.Credit(5000);
        uint cashStart = host.Main.WorldCash.Cash;

        host.Main.LogicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
        await host.WaitFor(() => host.Main.Shop is { Mode: ExplorationShopMode.BuyList }, "shop opened in BuyList");

        var outerHud = host.Main.MobileOuterHud!;
        var overlay = host.Main.MobileDirectTouchOverlay!;
        AssertThat(outerHud.IsContextActionVisible).IsTrue();
        AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.Back);
        AssertThat(overlay.AreShopTabsVisible).IsTrue();
        AssertThat(overlay.IsShopBuyTabActive).IsTrue();

        Rect2 buyTabScreen = MapCanvasRectToScreen(host.Main, overlay.ShopBuyTabRect);
        Rect2 sellTabScreen = MapCanvasRectToScreen(host.Main, overlay.ShopSellTabRect);
        AssertThat(buyTabScreen.Intersects(outerHud.SettingsGearRect)).IsFalse();
        AssertThat(sellTabScreen.Intersects(outerHud.SettingsGearRect)).IsFalse();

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

        // 5. Direct tap outer ↩ Back icon -> closes shop
        SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
        await host.WaitFor(() => host.Main.Shop!.Mode == ExplorationShopMode.Closed, "shop closed by outer Back icon");
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_dialogue_advances_on_canvas_tap_even_when_touch_hud_visibility_is_hidden()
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

        string root = $"user://mobile-709-hidden-{Guid.NewGuid():N}";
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

            var outerHud = host.Main.MobileOuterHud!;
            var overlay = host.Main.MobileDirectTouchOverlay!;
            AssertThat(overlay.Visible).IsFalse();
            AssertThat(outerHud.IsContextActionVisible).IsFalse();

            // Switching TouchHudVisibility -> Hidden keeps overlay hidden and allows direct canvas tap to advance dialogue
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudVisibility = TouchHudVisibility.Hidden });
            await host.AwaitUpdates(2);
            AssertThat(overlay.Visible).IsFalse();
            AssertThat(outerHud.IsContextActionVisible).IsFalse();

            SceneRunnerInput.TapTouch(host.Main, new Vector2(160, 100));
            await host.WaitFor(() => host.Main.Display is not { IsActive: true }, "dialogue advanced while HUD hidden");
            host.AssertHealthy();
        }
        finally
        {
            if (Directory.Exists(disk))
                Directory.Delete(disk, recursive: true);
        }
    }
}
