using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Game.Cutscene;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using Pal.Tests.Fixtures;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldMenuInputOwnershipTests
{
    [TestCase(Timeout = 20000)]
    public async Task Slot_cancel_beats_confirm_and_duplicate_confirms_publish_and_load_once()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string saves = $"user://slot-input-{fixture.Guid}";
        string path = ProjectSettings.GlobalizePath(saves);
        try
        {
            using var logs = new FakeLoggerFactory();
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves), logs);
            var main = host.Main;
            var original = main.Dynamic!;
            var menu = main.Menu!;
            var storage = main.SaveStorage!;
            await host.WaitFor(() => original.World.FrameNumber > 0, "first exploration update");
            host.Press(Key.Escape);
            await host.AwaitUpdates(1);
            AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
            host.Release(Key.Escape);
            await host.AwaitUpdates(1);
            AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
            await TapFrame(host, Key.Up);
            await TapFrame(host, Key.Enter);
            AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemItems);

            string[] Receipts() => logs.Events.Select(e => e.EventId.Name)
                .Where(name => name is "WorldSaveCompleted" or "WorldSaveFailed" or "WorldSaveRejected"
                    or "WorldLoadCompleted" or "WorldLoadFailed").Cast<string>().ToArray();
            foreach (var intent in new[] { ExplorationSystemIntent.Save, ExplorationSystemIntent.Load })
            {
                if (intent == ExplorationSystemIntent.Load)
                {
                    await TapFrame(host, Key.Escape);
                    await TapFrame(host, Key.Down);
                }
                await TapFrame(host, Key.Enter);
                AssertThat((menu.Mode, menu.SystemIntent, menu.SelectedSaveSlot)).IsEqual((ExplorationMenuMode.SystemMenu, intent, 1));
                logs.Clear();
                await TapFrame(host, Key.Enter, Key.Escape);
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemItems);
                AssertThat(Receipts().Length).IsEqual(0);
                AssertThat(storage.SlotExists(1)).IsEqual(intent == ExplorationSystemIntent.Load);
                AssertThat(ReferenceEquals(main.Dynamic, original)).IsTrue();

                await TapFrame(host, Key.Enter);
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
                host.Tap(Key.Enter);
                host.Press(Key.Enter);
                await host.AwaitUpdates(1);
                AssertThat(menu.PendingSave).IsNull();
                AssertThat(menu.PendingLoad).IsNull();
                string receipt = intent == ExplorationSystemIntent.Save ? "WorldSaveCompleted" : "WorldLoadCompleted";
                AssertThat(Receipts()).ContainsExactly(receipt);
                host.Release(Key.Enter);
                await host.AwaitUpdates(1);
                AssertThat(Receipts()).ContainsExactly(receipt);
                AssertThat(PlayerSaveJson.Decode(storage.ReadSlot(1)!, fixture.SourceIdentity).SavedTimes).IsEqual(1);
                AssertThat(main.CurrentRecoverySlot).IsEqual(1);
                AssertThat(ReferenceEquals(main.Dynamic, original)).IsEqual(intent == ExplorationSystemIntent.Save);
                AssertThat(main.Menu!.Mode).IsEqual(intent == ExplorationSystemIntent.Save
                    ? ExplorationMenuMode.SystemMenu : ExplorationMenuMode.Closed);
            }
            host.AssertHealthy();
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
    }

    [TestCase(0, TitleMenuPhase.IntroTitleSplash, Timeout = 20000)]
    [TestCase(1, TitleMenuPhase.MainMenu, Timeout = 20000)]
    [TestCase(2, TitleMenuPhase.MainMenu, Timeout = 20000)]
    public async Task Title_splash_consumes_at_most_one_confirm_across_two_updates(int taps, TitleMenuPhase expected)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://splash-input-{fixture.Guid}", titleMenu: true));
        (int Update, TitleMenuPhase Phase) Sample() => (host.UpdateCount, host.Main.TitleMenuSnapshot!.Phase);
        // The one-frame synthetic RNG 6 finishes in StartRngPlayback's initial Advance(0).
        var initial = Sample();
        AssertThat(initial).IsEqual((0, TitleMenuPhase.IntroTitleSplash));
        var frames = new List<(int Update, TitleMenuPhase Phase)>();
        void Capture() => frames.Add(Sample());
        host.Main.UpdateCompleted += Capture;
        try
        {
            for (int i = 0; i < taps; i++)
            {
                AssertThat(Sample()).IsEqual(initial);
                host.Tap(Key.Enter);
            }
            AssertThat(Sample()).IsEqual(initial);
            await host.AwaitUpdates(2);
        }
        finally { host.Main.UpdateCompleted -= Capture; }

        AssertThat(frames.Count).IsGreaterEqual(2);
        for (int i = 0; i < frames.Count; i++)
            AssertThat(frames[i]).IsEqual((i + 1, expected));
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Title_slots_receive_only_the_winning_edge_and_require_a_fresh_load_confirm()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var logs = new FakeLoggerFactory();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://title-input-{fixture.Guid}", titleMenu: true), logs);
        TitleMenuSnapshot Title() => host.Main.TitleMenuSnapshot!;
        int Loads() => logs.Events.Count(e => e.EventId.Name is "TitleLoadStarted" or "TitleLoadFailed");
        AssertThat((host.UpdateCount, Title().Phase)).IsEqual((0, TitleMenuPhase.IntroTitleSplash));
        await TapFrame(host, Key.Enter, Key.Enter);
        AssertThat(Title().Phase).IsEqual(TitleMenuPhase.MainMenu);
        await TapFrame(host, Key.Down);
        AssertThat(Title().SelectedOption).IsEqual(TitleMenuOption.LoadGame);
        await TapFrame(host, Key.Enter, Key.Enter);
        AssertThat(Title().Phase).IsEqual(TitleMenuPhase.LoadSlotSelect);
        host.Tap(Key.Escape);
        host.Press(Key.Down);
        await host.AwaitUpdates(1);
        AssertThat((Title().Phase, Title().SelectedLoadSlot)).IsEqual((TitleMenuPhase.LoadSlotSelect, 2));
        host.Release(Key.Down);
        await host.AwaitUpdates(1);
        AssertThat((Title().Phase, Title().SelectedLoadSlot)).IsEqual((TitleMenuPhase.LoadSlotSelect, 2));
        await TapFrame(host, Key.Enter, Key.Escape);
        AssertThat(Title().Phase).IsEqual(TitleMenuPhase.MainMenu);
        await TapFrame(host, Key.Enter);
        AssertThat(Title().Phase).IsEqual(TitleMenuPhase.LoadSlotSelect);
        AssertThat(Loads()).IsEqual(0);
        await TapFrame(host, Key.Enter, Key.Enter);
        AssertThat(Title().LastLoadError).IsEqual("slot-missing");
        AssertThat(Loads()).IsEqual(1);
        await TapFrame(host, Key.Escape, Key.Escape);
        AssertThat(Title().Phase).IsEqual(TitleMenuPhase.MainMenu);
        AssertThat(Title().LastLoadError).IsNull();
        host.AssertHealthy();
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task Search_shop_closes_once_and_only_a_fresh_cancel_opens_the_menu(bool doubleCancel)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObject1Trigger(1).WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeCash","amount":300,"to":"L0000","next":"L0002","source":{"index":1,"opcode":30,"operands":[300,0,0]}},
              {"label":"L0002","op":"showBuyMenu","storeId":0,"next":"L0003","source":{"index":2,"opcode":38,"operands":[0,0,0]}},
              {"label":"L0003","op":"changeCash","amount":1,"to":"L0000","next":"L0004","source":{"index":3,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        using var logs = new FakeLoggerFactory();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://shop-input-{fixture.Guid}"), logs);
        var main = host.Main;
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "search buy list");
        var shop = main.Shop!;
        var trigger = main.Dynamic!.Trigger!;
        var request = trigger.PendingShopRequest!;
        await TapFrame(host, Key.Escape, Key.Down);
        AssertThat((shop.Mode, shop.SelectedBuyItem)).IsEqual((ExplorationShopMode.BuyList, 1));
        await TapFrame(host, Key.Enter);
        AssertThat((shop.Mode, shop.BuySelection, shop.ConfirmIndex)).IsEqual((ExplorationShopMode.BuyConfirm, 202, 0));
        await TapFrame(host, Key.Escape, Key.Escape);
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.BuyList);
        AssertThat(trigger.PendingShopRequest!.Id).IsEqual(request.Id);
        host.Tap(doubleCancel ? Key.Escape : Key.Enter);
        host.Press(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.Closed);
        AssertThat(trigger.PendingShopRequest).IsNull();
        AssertThat(trigger.AcknowledgeShop(request.Id)).IsFalse();
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        host.Release(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        await host.WaitFor(() => !main.Dynamic.BlocksSceneUpdates, "return from search");
        AssertThat(main.WorldCash!.Cash).IsEqual(301u);
        AssertThat(main.WorldInventory!.GetAmount(202)).IsEqual(0);
        AssertThat(logs.Events.Count(e => e.EventId.Name == "WorldShopClosed")).IsEqual(1);
        await TapFrame(host, Key.Escape);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        await TapFrame(host, Key.Escape, Key.Escape);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Direct_auto_sell_cancel_does_not_open_the_buy_return_menu()
    {
        using var fixture = SyntheticCampaignFixture.Create().WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showSellMenu","next":"L0002","source":{"index":1,"opcode":39,"operands":[0,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """).WithScenes(scenes => scenes[0] = scenes[0] with { NextEventObjectIndex = 1 })
            .WithEventObjects(new PalGlobalEventObject { OwnerId = 1, X = 160, Y = 112, State = 1, AutoEntry = 1 }).Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://sell-return-{fixture.Guid}"));
        var main = host.Main;
        await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.SellList, "automatic sell list");
        AssertThat(main.Dynamic!.PendingAutoShopRequest!.IsBuy).IsFalse();
        await TapFrame(host, Key.Escape);
        AssertThat(main.Dynamic.PendingAutoShopRequest).IsNull();
        AssertThat(main.Shop!.Mode).IsEqual(ExplorationShopMode.Closed);
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        await host.AwaitUpdates(1);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        host.AssertHealthy();
    }

    private static async Task TapFrame(WorldBoundaryHost host, params Key[] keys)
    {
        foreach (Key key in keys) host.Tap(key);
        await host.AwaitUpdates(1);
    }

    [TestCase(false, false, Timeout = 20000)]
    [TestCase(true, false, Timeout = 20000)]
    [TestCase(true, true, Timeout = 20000)]
    public async Task Single_buy_list_cancel_opens_the_frame_end_menu_only_for_direct_auto(bool auto, bool earlierAuto)
    {
        var owner = new PalGlobalEventObject
        {
            OwnerId = earlierAuto ? 2 : 1, X = 160, Y = 112, State = 1,
            TriggerMode = auto ? 0 : 4, TriggerEntry = auto ? 0 : 1, AutoEntry = auto ? 1 : 0
        };
        PalGlobalEventObject[] objects = earlierAuto
            ? [new PalGlobalEventObject { OwnerId = 1, X = 224, Y = 160, State = 1, AutoEntry = 2 }, owner]
            : [owner];
        using var fixture = SyntheticCampaignFixture.Create().WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showBuyMenu","storeId":1,"next":"L0002","source":{"index":1,"opcode":38,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """).WithScenes(scenes => scenes[0] = scenes[0] with { NextEventObjectIndex = objects.Length })
            .WithEventObjects(objects).Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://buy-return-{fixture.Guid}"));
        var main = host.Main;
        var session = main.Dynamic!;
        await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "automatic or touch buy list");
        var trigger = session.Trigger;
        var request = (auto ? session.PendingAutoShopRequest : trigger?.PendingShopRequest)!;
        AssertThat((request.IsBuy, request.StoreId, request.Position.SourceAddress)).IsEqual((true, 1, 1));
        AssertThat(main.Shop!.BuyRowsView()[0].ObjectId).IsEqual(101);
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);

        await CancelBuyList(host, auto, 101, 0, 0);
        AssertThat(auto ? session.AcknowledgeAutoShop(request.Id) : trigger!.AcknowledgeShop(request.Id)).IsFalse();
        if (auto)
        {
            host.Tap(Key.Escape);
            await host.AwaitUpdates(1);
            AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        }
        await host.WaitFor(() => session.World.FrameNumber > 0, "exploration resumes after the shop");
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        host.AssertHealthy();
    }

    internal static async Task CancelBuyList(WorldBoundaryHost host, bool auto, int item, int amount, uint cash)
    {
        var main = host.Main;
        var frames = new List<(ExplorationShopMode Shop, ExplorationMenuMode Menu, bool Pending, int Amount, uint Cash)>();
        void Capture() => frames.Add((main.Shop!.Mode, main.Menu!.Mode,
            main.Dynamic!.PendingAutoShopRequest is not null || main.Dynamic.Trigger?.PendingShopRequest is not null,
            main.WorldInventory!.GetAmount(item), main.WorldCash!.Cash));

        main.UpdateCompleted += Capture;
        try
        {
            host.Press(Key.Escape);
            await host.AwaitUpdates(1);
            host.Release(Key.Escape);
            await host.AwaitUpdates(1);
        }
        finally { main.UpdateCompleted -= Capture; }

        var menu = auto ? ExplorationMenuMode.MainMenu : ExplorationMenuMode.Closed;
        AssertThat((frames[0].Menu, frames[1].Menu)).IsEqual((menu, menu));
        foreach (var frame in frames)
            AssertThat(frame).IsEqual((ExplorationShopMode.Closed, menu, false, amount, cash));
        AssertThat(main.ShopView).IsNull();
        AssertThat(main.MenuView is not null).IsEqual(auto);
        host.AssertHealthy();
    }
}
