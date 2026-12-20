using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Extract;
using Pal.Game.Resources;
using Pal.Game.UI;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldInventorySelectionTests
{
    [TestCase(Timeout = 25000)]
    public async Task Sell_page_keys_move_one_nine_item_window_and_only_the_confirmed_item_is_sold()
    {
        using var fixture = SellCampaign();
        using var host = Start(fixture);
        await host.AwaitUpdates(1);
        var bag = host.Main.WorldInventory!;
        foreach (int id in Enumerable.Range(301, 11)) bag.AddItem(id, 1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Shop?.Mode == ExplorationShopMode.SellList, "sell list");
        var shop = host.Main.Shop!;
        var request = host.Main.ActiveWorldTriggerScript!.PendingShopRequest!;
        AssertThat(shop.SellStatusView().ObjectId).IsEqual(301);
        await Tap(host, Key.Pagedown);
        AssertThat(shop.SelectedSellItem).IsEqual(9);
        AssertThat(host.Main.ShopView!.PresentedItemBitmap?.ObjectId).IsEqual(310);
        await Tap(host, Key.Kp9);
        AssertThat(shop.SelectedSellItem).IsEqual(0);
        host.Tap(Key.End);
        await Tap(host, Key.Down); // one latch: direction wins
        AssertThat(shop.SelectedSellItem).IsEqual(1);
        await Tap(host, Key.Kp3);
        AssertThat(shop.SelectedSellItem).IsEqual(10);
        await Tap(host, Key.Pagedown);
        AssertThat(shop.SelectedSellItem).IsEqual(10);
        await Tap(host, Key.Home);
        AssertThat(shop.SelectedSellItem).IsEqual(0);
        await Tap(host, Key.Kp1);
        await Tap(host, Key.Left);
        await Tap(host, Key.Left);
        await Tap(host, Key.Left);
        AssertThat(shop.SellStatusView().ObjectId).IsEqual(308);
        await Tap(host, Key.Enter);
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.SellList);
        await Tap(host, Key.Right);
        AssertThat(host.Main.ShopView.PresentedItemBitmap?.ObjectId).IsEqual(309);
        await Tap(host, Key.Enter);
        AssertThat(shop.SellSelection).IsEqual(309);
        AssertThat(shop.ConfirmIndex).IsEqual(0);
        await Tap(host, Key.Home);
        await Tap(host, Key.Enter);
        AssertThat(bag.GetAmount(309)).IsEqual(1);
        AssertThat(shop.SelectedSellItem).IsEqual(8);
        host.Tap(Key.Enter);
        await Tap(host, Key.End); // navigation wins over confirm
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.SellList);
        AssertThat(shop.SellStatusView().ObjectId).IsEqual(311);
        AssertThat(host.Main.ShopView.PresentedItemBitmap?.ObjectId).IsEqual(311);
        await Tap(host, Key.Enter);
        await Tap(host, Key.Right);
        await Tap(host, Key.Enter);
        AssertThat(bag.GetAmount(311)).IsEqual(0);
        AssertThat(bag.GetAmount(310)).IsEqual(1);
        AssertThat(shop.SellStatusView().Cash).IsEqual(5u);
        AssertThat(shop.SellStatusView().ObjectId).IsEqual(310);
        AssertThat(host.Main.ActiveWorldTriggerScript!.PendingShopRequest!.Id == request.Id).IsTrue();
        await Tap(host, Key.Escape);
        await host.WaitFor(() => host.Main.Shop?.Mode == ExplorationShopMode.SellList, "second sell list");
        AssertThat(host.Main.ActiveWorldTriggerScript!.PendingShopRequest!.Id == request.Id).IsFalse();
        AssertThat(host.Main.Shop!.SellStatusView().ObjectId).IsEqual(310);
        await Tap(host, Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.ShopView).IsNull();
        AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat(host.Main.WorldCash!.Cash).IsEqual(5u);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task Selling_the_only_item_clears_the_preview_and_cannot_credit_again_even_after_reopening()
    {
        using var fixture = SellCampaign();
        using var host = Start(fixture);
        await host.AwaitUpdates(1);
        host.Main.WorldInventory!.AddItem(203, 1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Shop?.Mode == ExplorationShopMode.SellList, "one sale");
        AssertThat(host.Main.ShopView!.PresentedItemBitmap?.ObjectId).IsEqual(203);
        await Tap(host, Key.Enter);
        await Tap(host, Key.Right);
        await Tap(host, Key.Enter);
        AssertThat(host.Main.WorldInventory.Slots[0].ItemId).IsEqual(0);
        await Tap(host, Key.End);
        await Tap(host, Key.Pagedown);
        await Tap(host, Key.Enter);
        AssertThat(host.Main.Shop!.SelectedSellItem).IsEqual(0);
        AssertThat(host.Main.Shop.SellStatusView().ObjectId).IsEqual(0);
        AssertThat(host.Main.ShopView.PresentedItemBitmap.HasValue).IsFalse();
        AssertThat(host.Main.WorldCash!.Cash).IsEqual(20u);
        await Tap(host, Key.Escape);
        await host.WaitFor(() => host.Main.Shop?.Mode == ExplorationShopMode.SellList, "empty sell list");
        await Tap(host, Key.Enter);
        AssertThat(host.Main.Shop!.Mode).IsEqual(ExplorationShopMode.SellList);
        AssertThat(host.Main.ShopView!.PresentedItemBitmap.HasValue).IsFalse();
        await Tap(host, Key.Escape);
        AssertThat(host.Main.ShopView).IsNull();
        AssertThat(host.Main.WorldCash.Cash).IsEqual(20u);
    }

    [TestCase(ExplorationMenuPage.Items, Timeout = 25000)]
    [TestCase(ExplorationMenuPage.Equipment, Timeout = 25000)]
    [TestCase(ExplorationMenuPage.Magic, Timeout = 25000)]
    public async Task Disabled_eighth_and_ninth_previews_stop_before_terminal_commands_then_the_last_row_acts_on_its_target(
        ExplorationMenuPage page)
    {
        using var fixture = GridCampaign();
        using var host = Start(fixture);
        await host.AwaitUpdates(1);
        var main = host.Main;
        var bag = main.WorldInventory!;
        foreach (int id in Enumerable.Range(301, 23)) bag.AddItem(id, 1);
        await OpenPage(host, page);
        var menu = main.Menu!;
        var view = main.MenuView!;
        bool spell = page == ExplorationMenuPage.Magic;
        if (spell) await Tap(host, Key.Enter);
        var mode = menu.Mode;
        await Tap(host, Key.Down, Key.Down, Key.Right);
        AssertThat(spell ? menu.SelectedMagic : view.PresentedItemBitmap?.ObjectId).IsEqual(spell ? 158 : 308);
        AssertThat(view.RenderedDescriptionLines).ContainsExactly("First");
        await Tap(host, Key.Enter);
        AssertThat(menu.Mode).IsEqual(mode);
        await Tap(host, Key.Right);
        AssertThat(spell ? menu.SelectedMagic : view.PresentedItemBitmap?.ObjectId).IsEqual(spell ? 159 : 309);
        AssertThat(view.RenderedDescriptionLines).ContainsExactly("Second");
        await Tap(host, Key.Enter);
        AssertThat(menu.Mode).IsEqual(mode);
        AssertThat(main.ActiveWorldTriggerScript).IsNull();
        AssertThat(main.WorldLostReloadDiagnostics).IsEqual(0);
        AssertThat(main.WorldEndingActive).IsFalse();
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        AssertThat(bag.GetAmount(309)).IsEqual(1);
        var roles = main.RoleLiveState!.Roles;
        AssertThat(roles[0].Mp).IsEqual(50);
        AssertThat(roles[1].Hp).IsEqual(60);
        await Tap(host, Key.Home, Key.Pagedown);
        AssertThat(spell ? menu.SelectedMagic : view.PresentedItemBitmap?.ObjectId).IsEqual(spell ? 166 : 322);
        await Tap(host, Key.Right);
        AssertThat(spell ? menu.SelectedMagic : view.PresentedItemBitmap?.ObjectId).IsEqual(spell ? 167 : 323);
        AssertThat(view.RenderedDescriptionLines).ContainsExactly("First", "Second");
        await Tap(host, Key.Enter);
        if (page == ExplorationMenuPage.Equipment)
        {
            AssertThat(menu.EquipRolesView().ObjectId).IsEqual(323);
            await Tap(host, Key.Down, Key.Enter);
            AssertThat(roles[1].Equipment[3]).IsEqual(0);
            AssertThat(bag.GetAmount(323)).IsEqual(1);
            await Tap(host, Key.Up, Key.Enter);
            AssertThat(roles[0].Equipment[3]).IsEqual(323);
            AssertThat(bag.GetAmount(323)).IsEqual(0);
            AssertThat(view.PresentedItemBitmap?.ObjectId).IsEqual(322);
        }
        else
        {
            AssertThat(spell ? menu.MagicTargetsView().ObjectId : menu.ItemTargetsView().ObjectId).IsEqual(spell ? 167 : 323);
            await Tap(host, Key.Down, Key.Enter);
            AssertThat(roles[0].Hp).IsEqual(100);
            AssertThat(roles[1].Hp).IsEqual(80);
            AssertThat(roles[0].Mp).IsEqual(spell ? 42 : 50);
            AssertThat(roles[1].Mp).IsEqual(50);
            AssertThat(bag.GetAmount(323)).IsEqual(spell ? 1 : 0);
            await Tap(host, Key.Escape);
            AssertThat(spell ? menu.SelectedMagic : view.PresentedItemBitmap?.ObjectId).IsEqual(spell ? 167 : 322);
        }
        AssertThat(bag.GetAmount(322)).IsEqual(1);
        host.AssertHealthy();
    }

    [TestCase(1, Timeout = 25000)]
    [TestCase(2, Timeout = 25000)]
    [TestCase(3, Timeout = 25000)]
    public async Task Empty_spell_list_has_no_phantom_caster_or_description_and_exits_without_charging(int members)
    {
        using var fixture = GridCampaign(members, learned: members > 1);
        using var host = Start(fixture);
        await host.AwaitUpdates(1);
        await OpenPage(host, ExplorationMenuPage.Magic);
        var menu = host.Main.Menu!;
        if (members > 1)
        {
            var names = menu.MagicCastersView().Select(row => row.Name).ToArray();
            if (members == 2) AssertThat(names).ContainsExactly("LongName", "B");
            else AssertThat(names).ContainsExactly("LongName", "B", "Third");
            await Tap(host, Key.Down, Key.Enter);
        }
        AssertThat(menu.MagicListView().Count).IsEqual(0);
        await Tap(host, Key.End, Key.Enter);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MagicList);
        AssertThat(host.Main.MenuView!.RenderedDescriptionLines.Count).IsEqual(0);
        AssertThat(menu.PendingMagicUse).IsNull();
        AssertThat(menu.CasterMp).IsEqual(50);
        await Tap(host, Key.Escape);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.Closed);
    }

    [TestCase(ExplorationMenuPage.Items, Timeout = 25000)]
    [TestCase(ExplorationMenuPage.Equipment, Timeout = 25000)]
    public async Task Empty_inventory_has_no_preview_or_confirmable_object(ExplorationMenuPage page)
    {
        using var fixture = GridCampaign(1);
        using var host = Start(fixture);
        await host.AwaitUpdates(1);
        await OpenPage(host, page);
        var menu = host.Main.Menu!;
        await Tap(host, Key.End, Key.Pagedown);
        AssertThat(menu.SelectedEquipItem).IsEqual(0);
        AssertThat(host.Main.MenuView!.PresentedItemBitmap.HasValue).IsFalse();
        AssertThat(host.Main.MenuView.RenderedDescriptionLines.Count).IsEqual(0);
        await Tap(host, Key.Enter);
        AssertThat(menu.PendingItemUse).IsNull();
        if (page == ExplorationMenuPage.Equipment)
        {
            AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
            await Tap(host, Key.Escape);
        }
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat(host.Main.WorldCash!.Cash).IsEqual(0u);
    }

    [TestCase(false, false, Timeout = 25000)]
    [TestCase(false, true, Timeout = 25000)]
    [TestCase(true, false, Timeout = 25000)]
    [TestCase(true, true, Timeout = 25000)]
    public async Task Depleting_103_reselects_102_for_the_next_use_with_or_without_a_worn_tail(bool sell, bool worn)
    {
        using var fixture = BagCampaign(worn);
        using var host = Start(fixture);
        await host.AwaitUpdates(1);
        var main = host.Main;
        var bag = main.WorldInventory!;
        foreach (int id in new[] { 101, 102, 103 }) bag.AddItem(id, 1);
        await OpenPage(host, ExplorationMenuPage.Items);
        var menu = main.Menu!;
        AssertThat(menu.ItemsView().Count).IsEqual(worn ? 4 : 3);
        await Tap(host, Key.Right, Key.Right);
        AssertThat(main.MenuView!.PresentedItemBitmap?.ObjectId).IsEqual(103);
        if (sell)
        {
            await Tap(host, Key.Escape);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.SellList, "sell at bag cursor");
            AssertThat(main.Shop!.SellRowsView().Count).IsEqual(3);
            AssertThat(main.ShopView!.PresentedItemBitmap?.ObjectId).IsEqual(103);
            await SellAndReopenItems(host);
        }
        else
        {
            await Tap(host, Key.Enter, Key.Down, Key.Enter);
            AssertThat(menu.ItemTargetsView().Targets[1].Hp).IsEqual(80);
            AssertThat(bag.Slots[2].ItemId).IsEqual(103);
            AssertThat(bag.Slots[2].Amount).IsEqual(0);
            await Tap(host, Key.Enter); // leave the depleted target page without a second use
        }
        AssertThat(bag.Slots[1].ItemId).IsEqual(102);
        AssertThat(bag.Slots[2].ItemId).IsEqual(0);
        AssertThat(menu.SelectedEquipItem).IsEqual(1);
        AssertThat(main.MenuView!.PresentedItemBitmap?.ObjectId).IsEqual(102);
        AssertThat(menu.ItemsView().Count).IsEqual(worn ? 3 : 2);
        if (worn) AssertThat(menu.ItemsView()[2].Equipped).IsTrue();
        await Tap(host, Key.Enter);
        AssertThat(menu.ItemTargetsView().ObjectId).IsEqual(102);
        if (sell) await Tap(host, Key.Down);
        await Tap(host, Key.Enter);
        AssertThat(main.RoleLiveState!.Roles[1].Hp).IsEqual(sell ? 80 : 100);
        AssertThat(main.RoleLiveState.Roles[0].Equipment[0]).IsEqual(worn ? 201 : 0);
        AssertThat(bag.GetAmount(102)).IsEqual(0);
        AssertThat(bag.GetAmount(101)).IsEqual(1);
        AssertThat(main.WorldCash!.Cash).IsEqual(sell ? 5u : 0u);
    }

    private readonly record struct SaleFrame(DynamicEventPhase Phase, TriggerScriptPhase? Script, bool PendingSale,
        ExplorationShopMode Shop, bool ShopVisible, ExplorationMenuMode Menu, bool MenuVisible, int Preview,
        uint Cash, int Remaining103, int Remaining102);

    private static async Task SellAndReopenItems(WorldBoundaryHost host)
    {
        var main = host.Main;
        var frames = new List<SaleFrame>();
        void Capture() => frames.Add(new(main.Dynamic!.Phase, main.ActiveWorldTriggerScript?.Phase,
            main.ActiveWorldTriggerScript?.PendingShopRequest is not null, main.Shop!.Mode, main.ShopView is not null,
            main.Menu!.Mode, main.MenuView is not null, main.MenuView?.PresentedItemBitmap?.ObjectId ?? 0,
            main.WorldCash!.Cash, main.WorldInventory!.GetAmount(103), main.WorldInventory.GetAmount(102)));

        async Task<SaleFrame> FirstUpdate(Key key)
        {
            int first = frames.Count;
            await Tap(host, key);
            return frames[first];
        }

        main.UpdateCompleted += Capture;
        try
        {
            var offer = await FirstUpdate(Key.Enter);
            AssertThat(offer.Shop).IsEqual(ExplorationShopMode.SellConfirm);
            AssertThat(main.Shop!.SellSelection).IsEqual(103);
            var yes = await FirstUpdate(Key.Right);
            AssertThat((yes.Cash, yes.Remaining103)).IsEqual((0u, 1));
            AssertThat(main.Shop.ConfirmIndex).IsEqual(1);
            int sale = frames.Count;
            var sold = await FirstUpdate(Key.Enter);
            AssertThat(sold.Shop).IsEqual(ExplorationShopMode.SellList);
            AssertThat(sold.PendingSale).IsTrue();
            AssertThat(main.Shop!.SellStatusView().ObjectId).IsEqual(102);
            AssertThat(main.ShopView!.PresentedItemBitmap?.ObjectId).IsEqual(102);
            var confirm = await FirstUpdate(Key.Enter);
            AssertThat(confirm.Shop).IsEqual(ExplorationShopMode.SellConfirm);
            AssertThat(main.Shop.SellSelection).IsEqual(102);
            var cancel = await FirstUpdate(Key.Escape);
            AssertThat(cancel.Shop).IsEqual(ExplorationShopMode.SellList);
            AssertThat(cancel.PendingSale).IsTrue();
            int close = frames.Count;
            var closed = await FirstUpdate(Key.Escape);
            AssertThat(closed.Shop).IsEqual(ExplorationShopMode.Closed);
            AssertThat(closed.ShopVisible || closed.PendingSale).IsFalse();
            AssertThat(closed.Script == TriggerScriptPhase.Completed).IsTrue();

            // Search clears Trigger on entry to Returning, before the world can accept a menu edge.
            await host.WaitFor(() => main.Dynamic is { BlocksSceneUpdates: false, Trigger: null, PendingTrigger: null,
                World.EnteringScene: false, World.PendingSceneChange: null, World.PendingMapReload: null },
                "search returned control to exploration");
            var phases = new List<DynamicEventPhase>();
            foreach (var frame in frames.Skip(close))
            {
                if (phases.Count == 0 || phases[^1] != frame.Phase) phases.Add(frame.Phase);
                AssertThat(frame.Menu).IsEqual(ExplorationMenuMode.Closed);
                AssertThat(frame.MenuVisible || frame.PendingSale).IsFalse();
                if (frame.Phase != DynamicEventPhase.Trigger) AssertThat(frame.Script.HasValue).IsFalse();
            }
            AssertThat(phases.ToArray()).ContainsExactly(
                DynamicEventPhase.Trigger, DynamicEventPhase.Returning, DynamicEventPhase.Exploring);
            var opened = await FirstUpdate(Key.Escape);
            AssertThat(opened.Menu).IsEqual(ExplorationMenuMode.MainMenu);
            AssertThat(opened.MenuVisible).IsTrue();
            var items = await FirstUpdate(Key.Enter);
            AssertThat(items.Menu).IsEqual(ExplorationMenuMode.Items);
            AssertThat(items.Preview).IsEqual(102);
            foreach (var frame in frames.Skip(sale))
                AssertThat((frame.Cash, frame.Remaining103, frame.Remaining102)).IsEqual((5u, 0, 1));
        }
        finally { main.UpdateCompleted -= Capture; }
    }

    [TestCase(254, Timeout = 25000)]
    [TestCase(255, Timeout = 25000)]
    [TestCase(256, Timeout = 25000)]
    public async Task Worn_tail_is_selectable_only_while_a_slot_remains(int count)
    {
        using var fixture = BagCampaign(worn: true, full: true);
        using var host = Start(fixture);
        await host.AwaitUpdates(1);
        var bag = host.Main.WorldInventory!;
        foreach (int id in Enumerable.Range(301, count)) bag.AddItem(id, 1);
        await OpenPage(host, ExplorationMenuPage.Items);
        await Tap(host, Key.End);
        var menu = host.Main.Menu!;
        AssertThat(menu.ItemsView().Count).IsEqual(count == 254 ? 255 : 256);
        int tail = count == 256 ? 556 : 201;
        AssertThat(host.Main.MenuView!.PresentedItemBitmap?.ObjectId).IsEqual(tail);
        var frames = new List<(ExplorationMenuMode Mode, int Preview, int Role, int Hp, int Stock, bool Pending)>();
        void Capture() => frames.Add((menu.Mode, host.Main.MenuView?.PresentedItemBitmap?.ObjectId ?? 0,
            menu.SelectedUseRole, host.Main.RoleLiveState!.Roles[1].Hp, bag.GetAmount(556), menu.PendingItemUse is not null));
        host.Main.UpdateCompleted += Capture;
        try
        {
            await Tap(host, Key.Enter);
            AssertThat(frames[0].Mode).IsEqual(ExplorationMenuMode.ItemTargets);
            AssertThat(menu.ItemTargetsView().ObjectId).IsEqual(tail);
            AssertThat(menu.ItemTargetsView().Amount).IsEqual(count == 256 ? 1 : 0);
            int down = frames.Count;
            await Tap(host, Key.Down);
            // A worn-only copy exits on the first key. Only the real 556 can move to role 1.
            AssertThat(frames[down].Mode).IsEqual(count == 256 ? ExplorationMenuMode.ItemTargets : ExplorationMenuMode.Items);
            AssertThat(frames[down].Role).IsEqual(count == 256 ? 1 : 0);
            if (count < 256) AssertThat(frames[down].Preview).IsEqual(201);
            int enter = frames.Count;
            await Tap(host, Key.Enter);
            AssertThat(frames[enter].Mode).IsEqual(ExplorationMenuMode.ItemTargets);
            AssertThat(menu.ItemTargetsView().ObjectId).IsEqual(tail);
            AssertThat(menu.ItemTargetsView().Amount).IsEqual(0);
            foreach (var frame in frames.Take(enter))
                AssertThat((frame.Hp, frame.Stock, frame.Pending)).IsEqual((60, count == 256 ? 1 : 0, false));
            foreach (var frame in frames.Skip(enter))
                AssertThat((frame.Hp, frame.Stock, frame.Pending)).IsEqual((count == 256 ? 80 : 60, 0, false));
            AssertThat(host.Main.RoleLiveState!.Roles[0].Equipment[0]).IsEqual(201);
            AssertThat(host.Main.RoleLiveState.Roles[1].Hp).IsEqual(count == 256 ? 80 : 60);
            AssertThat(bag.GetAmount(556)).IsEqual(0);
            AssertThat(bag.GetAmount(201)).IsEqual(0);
            AssertThat(bag.Slots[count - 1].ItemId).IsEqual(300 + count);
            AssertThat(bag.Slots[count - 1].Amount).IsEqual(count == 256 ? 0 : 1);
            AssertThat(host.Main.WorldCash!.Cash).IsEqual(0u);
        }
        finally { host.Main.UpdateCompleted -= Capture; }
    }

    [TestCase(0, "吉运", Timeout = 25000)]
    [TestCase(99, "吉运", Timeout = 25000)]
    [TestCase(60018, "身法", Timeout = 25000)]
    public async Task Menu_font_union_draws_status_then_the_selected_items_read_only_description(int suppliedWord, string label)
    {
        using var fixture = MenuFontCampaign(suppliedWord);
        var font = InstallMenuFont(fixture, suppliedWord);
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(saveDirectory: $"user://menu-font-{fixture.Guid}", battleSeed: 1));
        await host.AwaitUpdates(1);
        var main = host.Main;
        var bag = main.WorldInventory!;
        bag.AddItem(101, 1);
        bag.AddItem(201, 1);
        await OpenPage(host, ExplorationMenuPage.Status);
        var status = main.Menu!.StatusView();
        AssertThat(status.Name).IsEqual("甲");
        AssertThat(status.FleeRateLabel).IsEqual(label);
        AssertThat(main.MenuView!.RenderedPortraitCount).IsEqual(1);
        foreach (char ch in label)
            AssertThat(font.GetGlyph(ch).Width).IsEqual(16);
        var ink = (PalMenuView.NormalTextPaletteIndex, (byte)255);
        AssertThat(main.MenuView.TextBuffer.GetPixel(13, 170)).IsEqual(ink);
        AssertThat(main.MenuView.TextBuffer.GetPixel(29, 170)).IsEqual(ink);
        await Tap(host, Key.Escape);
        AssertThat(main.MenuView).IsNull();

        await OpenPage(host, ExplorationMenuPage.Items);
        var view = main.MenuView!;
        AssertThat(view.RenderedDescriptionLines).ContainsExactly(MenuDescription);
        AssertThat(font.GetGlyph('A').Width).IsEqual(8);
        AssertThat(font.GetGlyph('药').Width).IsEqual(16);
        // 75 + 30 * 8 = 315: only the first five columns of 药 fit on the last scanline segment.
        AssertThat(view.TextBuffer.GetPixel(319, 152)).IsEqual(ink);
        AssertThat(view.TextBuffer.GetPixel(0, 153).Alpha).IsEqual((byte)0);
        await Tap(host, Key.Right);
        AssertThat(main.Menu.SelectedEquipItem).IsEqual(1);
        AssertThat(view.RenderedDescriptionLines.Count).IsEqual(0);
        AssertThat(view.TextBuffer.GetPixel(319, 152).Alpha).IsEqual((byte)0);
        await Tap(host, Key.Escape);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat(main.MenuView).IsNull();
        AssertThat(bag.GetAmount(101)).IsEqual(1);
    }

    [TestCase]
    public void Missing_menu_font_file_rejects_the_campaign_before_opening_the_world()
    {
        using var fixture = MenuFontCampaign(0);
        string path = $"{fixture.DialogueDirectoryUri}/Font.tres";
        System.IO.File.Delete(ProjectSettings.GlobalizePath(path));
        var main = new Main();
        main.Configure(fixture.CreateConfiguration(saveDirectory: $"user://menu-font-{fixture.Guid}", battleSeed: 1));
        using var runner = ISceneRunner.Load(main, autoFree: true);
        AssertThat(main.Failure!).Contains($"but missing: {path}");
        AssertThat(main.Dynamic).IsNull();
        AssertThat(main.MenuView).IsNull();
    }

    [TestCase("missing", "Dialogue font has no glyph for U+5409.")]
    [TestCase("duplicate", "Dialogue font has duplicate glyphs for U+5409.")]
    [TestCase("truncated", "Dialogue glyph U+5409 has invalid bitmap dimensions.")]
    [TestCase("description", "Dialogue font has no glyph for U+836F.")]
    public async Task Damaged_menu_font_rejects_only_when_the_affected_page_is_confirmed(string fault, string diagnostic)
    {
        using var fixture = MenuFontCampaign(0, supplyOtherLabels: false);
        var font = InstallMenuFont(fixture, 0);
        var glyph = font.GetGlyph(fault == "description" ? '药' : '吉');
        if (fault == "duplicate") font.Glyphs.Add(SyntheticFont.CreateGlyph(glyph.Codepoint));
        else if (fault == "truncated") glyph.Bitmap = glyph.Bitmap[..^1];
        else font.Glyphs.Remove(glyph);
        string path = $"{fixture.DialogueDirectoryUri}/Font.tres";
        AssertThat(ResourceSaver.Save(font, path)).IsEqual(Error.Ok);

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(saveDirectory: $"user://menu-font-{fixture.Guid}", battleSeed: 1));
        await host.AwaitUpdates(1);
        var main = host.Main;
        main.WorldInventory!.AddItem(101, 1);
        if (fault == "description")
        {
            await OpenPage(host, ExplorationMenuPage.Status);
            AssertThat(main.Menu!.StatusView().FleeRateLabel).IsEqual("吉运");
            await Tap(host, Key.Escape);
        }
        await Tap(host, Key.Escape);
        if (fault == "description") await Tap(host, Key.Down);
        var menu = main.Menu!;
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        AssertThat(menu.Entries[menu.SelectedEntry].Page).IsEqual(fault == "description" ? ExplorationMenuPage.Items : ExplorationMenuPage.Status);
        int before = host.UpdateCount;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Failure is not null || host.UpdateCount > before, "menu confirmation");
        AssertThat(main.Failure!).IsEqual($"World menu failed: {path}: {diagnostic}");
        AssertThat(main.MenuView).IsNull();
    }

    private static readonly string MenuDescription = new string('A', 30) + "药";

    private static SyntheticCampaignFixture MenuFontCampaign(int suppliedWord, bool supplyOtherLabels = true) => SyntheticCampaignFixture.Create()
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .WithRoles(roles => roles[0].NameWord = 36)
        .WithPortraits(0)
        .WithObjects(objects => objects.Single(o => o.ObjectId == 101).RawWords = [1, 100, 0, 0, 0, 1, 33])
        .WithDialogueMessages("zh-Hans", messages => messages.Single().Entries.Single().Text = MenuDescription)
        .WithWords("zh-Hans", words =>
        {
            words[36] = "甲";
            if (supplyOtherLabels) words[37] = "状态装备物品仙术系统金钱等级体力真气经验武术灵力防御身法运";
            if (suppliedWord != 0) words[suppliedWord] = suppliedWord == 99 ? "吉" : "身法";
        }).Build();

    private static PalDialogueFont InstallMenuFont(SyntheticCampaignFixture fixture, int suppliedWord)
    {
        string Slf(string language)
        {
            var data = ResourceLoader.Load<PalDialogueLanguage>($"{fixture.DialogueDirectoryUri}/Language.{language}.tres",
                cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            var words = string.Join("\n", data.Words.Select(pair => $"{pair.Key}={pair.Value}"));
            string message = data.Messages.Single().Entries.Single().Text;
            return $"[BEGIN WORDS]\n{words}\n[END WORDS]\n[BEGIN MESSAGE] 1\n{message}\n[END MESSAGE] 1";
        }
        string zh = Slf("zh-Hans"), en = Slf("en");
        AssertThat((zh + en).Contains('吉')).IsEqual(suppliedWord == 99);
        AssertThat((zh + en).Contains("60018=")).IsEqual(suppliedWord == 60018);
        // SyntheticFont.Create already includes 吉. Only materialize codepoints selected by extraction.
        var font = new PalDialogueFont { SourceIdentity = fixture.SourceIdentity };
        foreach (int cp in DialogueLanguageExporter.CollectFourClassFontCodepoints(zh, en))
            font.Glyphs.Add(SyntheticFont.CreateGlyph(cp));
        AssertThat(ResourceSaver.Save(font, $"{fixture.DialogueDirectoryUri}/Font.tres")).IsEqual(Error.Ok);
        return font;
    }

    private static SyntheticCampaignFixture BagCampaign(bool worn, bool full = false) => GridCampaignBuilder(2, false)
        .WithEventObject1Trigger(20)
        .WithRoles(roles => roles[0].Equipment[0] = worn ? 201 : 0)
        .WithObjects(objects =>
        {
            objects.Single(o => o.ObjectId == 201).RawWords = [1, 20, 12, 0, 0, 0, 67];
            objects.Add(new() { ObjectId = 102, View = "item", RawWords = [1, 40, 12, 0, 0, 0, 41] });
            objects.Add(new() { ObjectId = 103, View = "item", RawWords = [1, 11, 12, 0, 0, 0, 41] });
            if (full)
                foreach (int id in Enumerable.Range(324, 233))
                    objects.Add(new() { ObjectId = id, View = "item", RawWords = [1, 10, 12, 0, 0, 0, 9] });
        })
        .WithWords("en", words =>
        {
            words[102] = "Leaf";
            words[103] = "Seed";
            if (full)
                foreach (int id in Enumerable.Range(324, 233)) words[id] = $"I{id}";
        }).Build();

    private static async Task OpenPage(WorldBoundaryHost host, ExplorationMenuPage page)
    {
        await Tap(host, Key.Escape);
        var menu = host.Main.Menu!;
        int index = menu.Entries.ToList().FindIndex(entry => entry.Page == page);
        AssertThat(index >= 0).IsTrue();
        for (int i = 0; i < index; i++) await Tap(host, Key.Down);
        AssertThat(menu.Entries[menu.SelectedEntry].Page).IsEqual(page);
        await Tap(host, Key.Enter);
    }

    private static SyntheticCampaignFixture GridCampaign(int members = 2, bool learned = true) =>
        GridCampaignBuilder(members, learned).Build();

    private static SyntheticCampaignBuilder GridCampaignBuilder(int members, bool learned) => SyntheticCampaignFixture.Create()
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"requestReload","next":"L0003","source":{"index":2,"opcode":78,"operands":[0,0,0]}},
              {"label":"L0003","op":"showDialog","messageId":2,"descriptionLineWord":0,"next":"L0004","source":{"index":3,"opcode":65535,"operands":[2,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"showDialog","messageId":2,"descriptionLineWord":0,"next":"L0006","source":{"index":5,"opcode":65535,"operands":[2,0,0]}},
              {"label":"L0006","op":"quitGame","next":"L0007","source":{"index":6,"opcode":160,"operands":[0,0,0]}},
              {"label":"L0007","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0008","source":{"index":7,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0010","source":{"index":9,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0010","op":"showDialog","messageId":2,"descriptionLineWord":0,"next":"L0011","source":{"index":10,"opcode":65535,"operands":[2,0,0]}},
              {"label":"L0011","op":"end","mode":"keep","next":"L0012","source":{"index":11,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0012","op":"changeHp","scope":0,"amount":20,"next":"L0013","source":{"index":12,"opcode":27,"operands":[0,20,0]}},
              {"label":"L0013","op":"end","mode":"keep","next":"L0014","source":{"index":13,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0014","op":"equipItem","equipPartWord":14,"itemId":323,"next":"L0015","source":{"index":14,"opcode":24,"operands":[14,323,0]}},
              {"label":"L0015","op":"end","mode":"keep","next":"L0016","source":{"index":15,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0016","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0017","source":{"index":16,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0017","op":"end","mode":"keep","next":"L0018","source":{"index":17,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0018","op":"setParty","roleId0":1,"roleId1":2,"roleId2":3,"next":"L0019","source":{"index":18,"opcode":117,"operands":[1,2,3]}},
              {"label":"L0019","op":"end","mode":"keep","next":"L0020","source":{"index":19,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0020","op":"showSellMenu","next":"L0021","source":{"index":20,"opcode":39,"operands":[0,0,0]}},
              {"label":"L0021","op":"end","mode":"keep","next":null,"source":{"index":21,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .WithScenes(scenes => scenes[0] = scenes[0] with { WScriptOnEnter = members switch { 1 => 0, 2 => 16, _ => 18 } })
        .WithRoles(roles =>
        {
            for (int i = 0; i < 3; i++) roles[i].NameWord = 36 + i;
            roles[1].Hp = 60;
            if (learned) Enumerable.Range(151, 17).Reverse().ToArray().CopyTo(roles[0].Magics, 0);
        })
        .WithMagics(magics => magics.Add(new() { MagicId = 30, CostMp = 8 }))
        .WithObjects(objects =>
        {
            foreach (int id in Enumerable.Range(301, 23))
                objects.Add(new() { ObjectId = id, View = "item", RawWords = id == 323
                    ? [1, 10, 12, 14, 0, 9, 75] : [1, 10, 0, 0, 0, id == 308 ? 1 : id == 309 ? 5 : 0, 4] });
            // WIN95 project binding reads magic word 4; word 5 deliberately points at different text.
            foreach (int id in Enumerable.Range(151, 17))
                objects.Add(new() { ObjectId = id, View = "magic", RawWords =
                    [30, 0, 13, 12, id switch { 158 => 1, 159 => 5, 167 => 9, _ => 0 }, 3, id is 158 or 159 ? 2 : 1] });
        })
        .WithDialogueMessages("en", messages =>
        {
            messages.Clear();
            foreach (int id in new[] { 1, 2 })
                messages.Add(new() { StartMessageId = id, EndMessageId = id, Entries =
                    [new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = id == 1 ? "First" : "Second" }] });
        })
        .WithWords("en", words =>
        {
            words[36] = "LongName";
            words[37] = "B";
            words[38] = "Third";
            foreach (int id in Enumerable.Range(301, 23)) words[id] = $"I{id}";
            foreach (int id in Enumerable.Range(151, 17)) words[id] = $"M{id}";
        });

    private static SyntheticCampaignFixture SellCampaign() => SyntheticCampaignFixture.Create()
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showSellMenu","next":"L0002","source":{"index":1,"opcode":39,"operands":[0,0,0]}},
              {"label":"L0002","op":"showSellMenu","next":"L0003","source":{"index":2,"opcode":39,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .WithEventObject1Trigger(1)
        .WithObjects(objects =>
        {
            objects.Single(o => o.ObjectId == 203).RawWords = [1, 40, 0, 0, 0, 0, 32];
            foreach (int id in Enumerable.Range(301, 11))
                objects.Add(new() { ObjectId = id, View = "item", RawWords = [1, id - 300, 0, 0, 0, 0, id == 308 ? 0 : 32] });
        })
        .WithWords("en", words =>
        {
            foreach (int id in Enumerable.Range(301, 11)) words[id] = $"I{id}";
        }).Build();

    private static WorldBoundaryHost Start(SyntheticCampaignFixture fixture) => new(fixture.CreateConfiguration(
        language: "en", saveDirectory: $"user://selection-{fixture.Guid}", battleSeed: 1));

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
