using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Exploration;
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

    [TestCase]
    public async Task Smooth_auto_shop_uses_the_committed_background_through_cancel_to_menu()
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObjects(
            new PalGlobalEventObject { OwnerId = 1, X = 224, Y = 160, State = 1, AutoEntry = 1 })
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"waitUpdate","frames":3,"runTriggers":0,"updateGestures":0,"next":"L0002","source":{"index":1,"opcode":9,"operands":[3,0,0]}},
                  {"label":"L0002","op":"showBuyMenu","storeId":1,"next":"L0003","source":{"index":2,"opcode":38,"operands":[1,0,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var session = main.Dynamic!;
        var world = session.World;
        bool sent = false, sawIntermediate = false;
        void Observe()
        {
            if (!sent && world.Objects[0].AutoEntry == 2 && !main.IsSceneTransitionFadeActive)
            {
                sent = true;
                host.Tap(Key.Right);
            }
            sawIntermediate |= session.IsStepping && main.WorldRenderPlan!.CameraX is > 0 and < 16;
        }
        main.UpdateCompleted += Observe;
        try { await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "automatic shop took control"); }
        finally { main.UpdateCompleted -= Observe; }
        AssertThat(sawIntermediate).IsTrue();
        void AssertBackground()
        {
            var plan = main.WorldRenderPlan!;
            AssertThat((world.Leader.X, world.Leader.Y, session.IsStepping)).IsEqual(((short)160, (short)112, false));
            AssertThat((plan.CameraX, plan.CameraY, plan.LeaderFrameIndex)).IsEqual((0, 0, 9));
        }
        AssertBackground();
        await host.AwaitUpdates(1);
        AssertThat(main.Shop!.Mode).IsEqual(ExplorationShopMode.BuyList);
        AssertBackground();
        await TapFrame(host, Key.Escape);
        AssertThat(main.Shop.Mode).IsEqual(ExplorationShopMode.Closed);
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        AssertBackground();
        host.AssertHealthy();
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

    private sealed record ShopCall(int Caller, Guid CallId, Guid? Source, TriggerScriptPhase Phase, TriggerShopRequest? Request)
    {
        public static ShopCall? Snapshot(TriggerScriptSession? script) => script is null ? null :
            new(script.Caller, script.CallId, script.SourceRequestId, script.Phase, script.PendingShopRequest);
    }

    private sealed record BuyUpdate(uint WorldFrame, ShopCall? Original, ShopCall? Current, bool AutoPending,
        ExplorationShopMode Shop, ExplorationMenuMode Menu, bool ShopView, bool MenuView, int Amount, uint Cash)
    {
        public bool Pending => AutoPending || Current?.Request is not null;
    }

    internal static async Task CancelBuyList(WorldBoundaryHost host, bool auto, int item, int amount, uint cash)
    {
        var main = host.Main;
        var trigger = main.Dynamic!.Trigger;
        var original = ShopCall.Snapshot(trigger);
        uint shopFrame = main.Dynamic.World.FrameNumber;
        int start = host.UpdateCount;
        var frames = new List<BuyUpdate>();
        int? boundary = null;
        bool held = false;
        void Release()
        {
            if (!held) return;
            held = false;
            host.Release(Key.Escape);
        }
        void Capture()
        {
            var session = main.Dynamic!;
            var frame = new BuyUpdate(session.World.FrameNumber, ShopCall.Snapshot(trigger), ShopCall.Snapshot(session.Trigger),
                session.PendingAutoShopRequest is not null, main.Shop!.Mode, main.Menu!.Mode,
                main.ShopView is not null, main.MenuView is not null, main.WorldInventory!.GetAmount(item), main.WorldCash!.Cash);
            if (frame.Pending || frame.Original?.Request is not null || frame.Shop != ExplorationShopMode.Closed
                || frame.WorldFrame > shopFrame + 1)
                boundary ??= frames.Count;
            frames.Add(frame);
            // AwaitUpdates(1) can span many updates. Release only after recording the press update.
            Release();
        }

        main.UpdateCompleted += Capture;
        try
        {
            held = true;
            host.Press(Key.Escape);
            // Exercise a late observer without delaying either input edge or missing intervening updates.
            await host.WaitFor(() => frames.Count >= 2 && (auto || frames.Count >= boundary + 2),
                "press, release and (for touch) the update after the first request, reopen or next completed scan");
        }
        finally
        {
            main.UpdateCompleted -= Capture;
            Release();
        }

        host.AssertHealthy();
        AssertThat(frames.Count).IsEqual(host.UpdateCount - start);
        int nextTouch = auto ? frames.Count : boundary!.Value;
        AssertThat(nextTouch).IsGreaterEqual(2); // Both press and release belong to the cancellation.
        if (!auto) AssertNextTouch(frames, nextTouch, shopFrame, original!);

        var menu = auto ? ExplorationMenuMode.MainMenu : ExplorationMenuMode.Closed;
        for (int i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            bool reopened = i > nextTouch;
            var shop = reopened ? ExplorationShopMode.BuyList : ExplorationShopMode.Closed;
            AssertThat((frame.Shop, frame.Menu, frame.Pending, frame.Amount, frame.Cash))
                .IsEqual((shop, menu, i >= nextTouch, amount, cash));
            AssertThat((frame.ShopView, frame.MenuView)).IsEqual((reopened, auto));
        }
    }

    private static void AssertNextTouch(List<BuyUpdate> frames, int nextTouch, uint shopFrame, ShopCall original)
    {
        // The retained entry can fire again only after a separate update finishes the interrupted pass.
        int resumed = frames.FindIndex(frame => frame.WorldFrame != shopFrame);
        AssertThat(resumed > 0 && resumed < nextTouch).IsTrue();
        AssertThat(frames.Count).IsGreaterEqual(nextTouch + 2); // Request, then visible buy list.
        var next = frames[nextTouch].Current;
        AssertThat(next is { Phase: TriggerScriptPhase.WaitingForShop, Source: not null, Request: not null }).IsTrue();
        AssertThat(next!.Caller).IsEqual(original.Caller);
        AssertThat(next.CallId != original.CallId && next.Source != original.Source).IsTrue();
        var request = next.Request!;
        AssertThat(request.Id != original.Request!.Id).IsTrue();
        AssertThat((request.IsBuy, request.StoreId, request.Position.SourceAddress))
            .IsEqual((true, original.Request.StoreId, original.Request.Position.SourceAddress));

        var completed = original with { Phase = TriggerScriptPhase.Completed, Request = null };
        for (int i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            var current = i < resumed ? completed : i < nextTouch ? null : next;
            uint worldFrame = i < resumed ? shopFrame : shopFrame + 1;
            AssertThat((frame.WorldFrame, frame.AutoPending))
                .OverrideFailureMessage($"Sample {i}: expected ({worldFrame}, False), got ({frame.WorldFrame}, {frame.AutoPending})")
                .IsEqual((worldFrame, false));
            AssertThat(frame.Original == completed)
                .OverrideFailureMessage($"Sample {i}: expected original {completed}, got {frame.Original?.ToString() ?? "null"}")
                .IsTrue();
            AssertThat(frame.Current == current)
                .OverrideFailureMessage($"Sample {i}: expected current {current?.ToString() ?? "null"}, got {frame.Current?.ToString() ?? "null"}")
                .IsTrue();
        }
    }
}
