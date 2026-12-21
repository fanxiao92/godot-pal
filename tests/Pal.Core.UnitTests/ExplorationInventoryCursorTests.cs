using Pal.Core.Battle;
using Pal.Core.Menu;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Menu.ExplorationMenuKey;

namespace Pal.Core.Tests;

public sealed class ExplorationInventoryCursorTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void Using_the_last_copy_returns_to_the_previous_real_slot_before_any_worn_rows(int worn)
    {
        var (menu, bag, _) = Open(worn);
        menu.Press(Right);
        menu.Press(Right);
        menu.Press(Confirm);
        menu.Press(Down);
        menu.Press(Confirm);
        var request = menu.PendingItemUse!;
        Assert.Equal((103, 1), (request.ObjectId, request.TargetRoleId));
        menu.CompleteItemUse(request.Id, true);
        Assert.Equal(new InventorySlot(102, 1, 0), bag.Slots[1]);
        Assert.Equal(new InventorySlot(103, 0, 0), bag.Slots[2]);
        Assert.Equal(0, menu.ItemTargetsView().Amount);
        menu.Press(Confirm);
        Assert.Null(menu.PendingItemUse);
        Assert.Equal(new InventorySlot(0, 0, 0), bag.Slots[2]);
        var rows = menu.ItemsView();
        Assert.Equal(worn == 0 ? 2 : 3, rows.Count);
        if (worn != 0) Assert.Equal((201, true), (rows[2].ObjectId, rows[2].Equipped));
        Assert.Equal((1, 102), (menu.SelectedEquipItem, rows[menu.SelectedEquipItem].ObjectId));
        menu.Press(Confirm);
        menu.Press(Confirm);
        Assert.Equal((102, 1), (menu.PendingItemUse!.ObjectId, menu.PendingItemUse.TargetRoleId));
    }

    [Theory]
    [InlineData(102, 1, 102)]
    [InlineData(201, 2, 103)]
    public void Equipping_then_swapping_back_distinguishes_removal_from_in_place_exchange(int worn, int index, int selected)
    {
        var (menu, bag, roles) = Open(worn, equip: true);
        menu.Press(End);
        Assert.Equal(2, menu.SelectedEquipItem);
        menu.Press(Confirm);
        menu.Press(Confirm);
        Assert.Equal(103, roles.Roles[0].Equipment[0]);
        Assert.Equal(worn, menu.EquipRolesView().ObjectId);
        Assert.Equal(new InventorySlot(102, worn == 102 ? 2 : 1, 0), bag.Slots[1]);
        Assert.Equal(worn == 102 ? new InventorySlot(103, 0, 0) : new InventorySlot(201, 1, 0), bag.Slots[2]);
        menu.Press(Confirm);
        Assert.Equal(worn, roles.Roles[0].Equipment[0]);
        Assert.Equal(new InventorySlot(102, 1, 0), bag.Slots[1]);
        Assert.Equal(new InventorySlot(103, 1, 0), bag.Slots[2]);
        menu.Press(Cancel);
        Assert.Equal((index, selected), (menu.SelectedEquipItem, menu.EquipItemsView()[menu.SelectedEquipItem].ObjectId));
        menu.Press(Confirm);
        Assert.Equal(selected, menu.EquipRolesView().ObjectId);
    }

    [Theory]
    [InlineData(2, 103, 2, -1)] // shortage
    [InlineData(1, 103, 1, 1)] // another slot
    [InlineData(1, 102, 1, 1)] // stocked successor
    public void Removing_without_an_exact_selected_tail_keeps_the_index(int selected, int item, int count, int result)
    {
        var (menu, bag, _) = Open(201);
        menu.Press(Right);
        if (selected == 2) menu.Press(Right);
        Assert.Equal(result, bag.RemoveItem(item, count));
        Assert.Equal(0, bag.GetAmount(item));
        Assert.Equal(selected, menu.SelectedEquipItem);
    }

    [Theory]
    [InlineData(254, 255, 201)]
    [InlineData(255, 256, 201)]
    [InlineData(256, 256, 556)]
    public void Worn_preview_and_confirmation_stay_within_capacity(int real, int total, int tail)
    {
        var stock = Enumerable.Range(301, real).Select(id => new InventorySlot(id, 1, 0)).ToArray();
        var (menu, bag, _) = Open(201, stock: stock);
        menu.Press(End);
        var rows = menu.ItemsView();
        Assert.Equal(total, rows.Count);
        Assert.Equal((tail, real < 256), (rows[menu.SelectedEquipItem].ObjectId, rows[menu.SelectedEquipItem].Equipped));
        menu.Press(Confirm);
        Assert.Equal(tail, menu.ItemTargetsView().ObjectId);
        menu.Press(Confirm);
        if (real < 256)
        {
            Assert.Null(menu.PendingItemUse);
            Assert.Equal(ExplorationMenuMode.Items, menu.Mode);
        }
        else
        {
            Assert.Equal(556, menu.PendingItemUse!.ObjectId);
            menu.CompleteItemUse(menu.PendingItemUse.Id, true);
            Assert.Equal(0, bag.GetAmount(556));
        }
        Assert.Equal(total - 1, menu.SelectedEquipItem); // slot 255 has no successor
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void Selling_the_last_copy_shares_focus_but_not_worn_rows_with_the_item_list(int worn)
    {
        var (menu, bag, roles) = Open(worn);
        menu.Press(Right);
        menu.Press(Right);
        menu.Press(Cancel);
        var shop = Shop(bag, roles);
        shop.OpenSell();
        Assert.Equal(3, shop.SellRowsView().Count);
        Assert.Equal(103, shop.SellStatusView().ObjectId);
        shop.Press(Confirm);
        Assert.Equal(0, shop.ConfirmIndex);
        shop.Press(Confirm);
        Assert.Equal((103, 100u), (shop.SellStatusView().ObjectId, shop.SellStatusView().Cash));
        shop.Press(Confirm);
        shop.Press(Right);
        shop.Press(Confirm);
        Assert.Equal(new InventorySlot(102, 1, 0), bag.Slots[1]);
        Assert.Equal(new InventorySlot(0, 0, 0), bag.Slots[2]);
        Assert.Equal((1, 102, 105u), (shop.SelectedSellItem, shop.SellStatusView().ObjectId, shop.SellStatusView().Cash));
        shop.Press(Confirm);
        Assert.Equal(102, shop.SellSelection);
        shop.Press(Cancel);
        shop.Press(Cancel);
        shop.OpenSell();
        Assert.Equal((102, 105u), (shop.SellStatusView().ObjectId, shop.SellStatusView().Cash));
        shop.Press(Cancel);
        Assert.Equal(0, Open(0).Menu.SelectedEquipItem);
        menu.Open();
        menu.Press(Confirm);
        Assert.Equal(1, menu.SelectedEquipItem);
        menu.Press(Confirm);
        Assert.Equal(102, menu.ItemTargetsView().ObjectId);
    }

    [Fact]
    public void Selling_from_a_full_bag_reclaims_the_slot_before_buying_another_object()
    {
        var stock = Enumerable.Range(101, 256).Select(id => new InventorySlot(id, 1, 0)).ToArray();
        var (menu, bag, roles) = Open(0, stock: stock);
        menu.Press(Cancel);
        var shop = Shop(bag, roles);
        shop.OpenSell();
        shop.Press(Confirm);
        shop.Press(Right);
        shop.Press(Confirm);
        Assert.Equal(102, shop.SellStatusView().ObjectId);
        shop.Press(Cancel);
        shop.OpenBuy(1);
        shop.Press(Confirm);
        shop.Press(Right);
        shop.Press(Confirm);
        Assert.Equal((95u, 1), (shop.BuyStatusView().Cash, shop.BuyStatusView().Owned));
        Assert.Equal(new InventorySlot(102, 1, 0), bag.Slots[0]);
        Assert.Equal(new InventorySlot(556, 1, 0), bag.Slots[255]);
    }

    private static ExplorationShopSession Shop(InventoryLiveState bag, RoleLiveState roles) => new(
        new Dictionary<int, BattleShopStoreBinding> { [1] = new(1, [556]) },
        new Dictionary<int, BattleShopObjectBinding>
        {
            [101] = new(101, 10, true, 0), [102] = new(102, 40, true, 0),
            [103] = new(103, 11, true, 0), [556] = new(556, 10, true, 0),
        }, new CashLiveState(100), bag, roles, [0, 1], Words());

    private static Dictionary<int, string> Words() =>
        Enumerable.Range(60000, 40).Concat(Enumerable.Range(101, 456)).ToDictionary(id => id, id => $"W{id}");

    private static (ExplorationMenuSession Menu, InventoryLiveState Bag, RoleLiveState Roles) Open(
        int worn, bool equip = false, InventorySlot[]? stock = null)
    {
        var bag = new InventoryLiveState(stock ?? [new(101, 1, 0), new(102, 1, 0), new(103, 1, 0)]);
        var grid = Enumerable.Range(0, 6).Select(_ => new int[6]).ToArray();
        grid[0][0] = worn;
        string[] stats = ["health", "magic", "attack", "magicPower", "defense", "dexterity", "flee"];
        BattleRoleSnapshot Role(int id) => new(id, 1, 50, 100, 20, 50, new(0, 1, 0),
            stats.ToDictionary(key => key, _ => new BattleExperienceSnapshot(0, 1, 0)),
            grid[id], new int[32], new int[9], 0, 0, 0, 0, 0, 0);
        var roles = new RoleLiveState([Role(0), Role(1)]);
        int[] items = [101, 102, 103, 201, 556];
        var gear = items.ToDictionary(id => id, id => new BattleEquipmentObject(id,
            Enumerable.Range(0, 6).Select(_ => new BattleEquipmentEffect(0, 0, 0, 0, new int[9])).ToArray()));
        var empty = Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray();
        var menu = new ExplorationMenuSession(
            [new(ExplorationMenuPage.Items, ExplorationMenuSession.ItemsEntryWord),
             new(ExplorationMenuPage.Equipment, ExplorationMenuSession.EquipmentEntryWord)],
            [new(0, 60038, false, 10, 5, 8, 6, 4), new(1, 60039, false, 12, 6, 9, 5, 3)],
            roles, BattleEquipmentState.Initialize(grid, gear),
            new Dictionary<int, ClassicBattleGrowthData> { [0] = new([50, 100], []), [1] = new([50, 100], []) },
            Words(), new PartyPoisonState([0, 1], [empty, empty], new Dictionary<int, int>()),
            items.Select(id => new BattleEquipMenuBinding(id, 0, 3)).ToArray(), gear, bag,
            items.Select(id => new BattleUseMenuBinding(id, true, false, 0)).ToArray());
        menu.Open();
        if (equip) menu.Press(Down);
        menu.Press(Confirm);
        return (menu, bag, roles);
    }
}
