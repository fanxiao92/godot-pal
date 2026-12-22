using Pal.Core.Battle;
using Pal.Core.Menu;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed class ExplorationDirectTouchSelectionTests
{
    [Fact]
    public void Menu_direct_selection_navigates_categories_items_equip_magic_and_system_without_arrow_keys()
    {
        var (menu, roles, bag) = CreateFullMenuSession();
        menu.Open();
        Assert.Equal(ExplorationMenuMode.MainMenu, menu.Mode);

        // 1. Direct tap on Status entry (index 0) -> opens Status directly
        Assert.True(menu.SelectMainEntry(0, confirm: true));
        Assert.Equal(ExplorationMenuMode.Status, menu.Mode);
        Assert.Equal(0, menu.StatusMemberIndex);
        Assert.True(menu.SelectStatusMember(1));
        Assert.Equal(1, menu.StatusMemberIndex);
        menu.Press(ExplorationMenuKey.Cancel);
        Assert.Equal(ExplorationMenuMode.Closed, menu.Mode);

        // 2. Direct tap on Items entry (index 2) -> opens Items; direct tap on usable item opens ItemTargets
        menu.Open();
        Assert.True(menu.SelectMainEntry(2, confirm: true));
        Assert.Equal(ExplorationMenuMode.Items, menu.Mode);
        // Item 0 is disabled (non-usable), tapping it moves cursor without entering ItemTargets
        Assert.True(menu.SelectItem(0, confirm: true));
        Assert.Equal(0, menu.SelectedEquipItem);
        Assert.Equal(ExplorationMenuMode.Items, menu.Mode);
        // Item 1 is usable (index 1, itemId 200), tapping it selects and enters ItemTargets
        Assert.True(menu.SelectItem(1, confirm: true));
        Assert.Equal(ExplorationMenuMode.ItemTargets, menu.Mode);
        Assert.Equal(200, menu.ItemSelection);
        // Direct tap on party member 1 commits pending item use
        Assert.True(menu.SelectItemTarget(1, confirm: true));
        Assert.Equal(ExplorationMenuMode.ItemScript, menu.Mode);
        Assert.NotNull(menu.PendingItemUse);
        Assert.Equal(1, menu.PendingItemUse!.TargetRoleId);
        menu.CompleteItemUse(menu.PendingItemUse.Id, scriptSucceeded: true);
        menu.Press(ExplorationMenuKey.Cancel);
        menu.Press(ExplorationMenuKey.Cancel);
        Assert.Equal(ExplorationMenuMode.Closed, menu.Mode);

        // 3. Direct tap on Equipment entry (index 3) -> selects equipable item -> selects eligible role
        menu.Open();
        Assert.True(menu.SelectMainEntry(3, confirm: true));
        Assert.Equal(ExplorationMenuMode.EquipItems, menu.Mode);
        // Index 0 is equipable sword (id 171)
        Assert.True(menu.SelectEquipItem(0, confirm: true));
        Assert.Equal(ExplorationMenuMode.EquipRoles, menu.Mode);
        Assert.Equal(171, menu.EquipSelection);
        Assert.True(menu.SelectEquipRole(0, confirm: true));
        Assert.Equal(171, roles.Roles[0].Equipment[3]);
        Assert.Equal(ExplorationMenuMode.EquipItems, menu.Mode);
        menu.Press(ExplorationMenuKey.Cancel);
        Assert.Equal(ExplorationMenuMode.MainMenu, menu.Mode);

        // 4. Direct tap on Magic entry (index 1) -> selects caster -> selects magic -> selects target
        Assert.True(menu.SelectMainEntry(1, confirm: true));
        Assert.Equal(ExplorationMenuMode.MagicCasters, menu.Mode);
        Assert.True(menu.SelectMagicCaster(0, confirm: true));
        Assert.Equal(ExplorationMenuMode.MagicList, menu.Mode);
        Assert.True(menu.SelectMagic(0, confirm: true));
        Assert.Equal(ExplorationMenuMode.MagicTargets, menu.Mode);
        Assert.True(menu.SelectMagicTarget(1, confirm: true));
        Assert.Equal(ExplorationMenuMode.MagicOnUse, menu.Mode);
        Assert.NotNull(menu.PendingMagicUse);
        Assert.Equal(1, menu.PendingMagicUse!.TargetRoleId);
        menu.CompleteMagicUse(menu.PendingMagicUse.Id, onUseSucceeded: false);
        Assert.Equal(ExplorationMenuMode.MagicTargets, menu.Mode);
        menu.Press(ExplorationMenuKey.Cancel);
        Assert.Equal(ExplorationMenuMode.MagicList, menu.Mode);
        menu.Press(ExplorationMenuKey.Cancel);
        Assert.Equal(ExplorationMenuMode.Closed, menu.Mode);

        // 5. Direct tap on System entry (index 4) -> direct tap on Save / Load / Audio toggle / Save slot
        menu.Open();
        Assert.True(menu.SelectMainEntry(4, confirm: true));
        Assert.Equal(ExplorationMenuMode.SystemItems, menu.Mode);
        int revBefore = menu.SystemSettingsRevision;
        Assert.True(menu.SelectSystemItem((int)ExplorationSystemItemKind.MusicToggle, confirm: true));
        Assert.True(menu.SystemAudioSettings.MusicMuted);
        Assert.Equal(revBefore + 1, menu.SystemSettingsRevision);
        Assert.True(menu.SelectSystemItem((int)ExplorationSystemItemKind.Save, confirm: true));
        Assert.Equal(ExplorationMenuMode.SystemMenu, menu.Mode);
        Assert.Equal(ExplorationSystemIntent.Save, menu.SystemIntent);
        Assert.True(menu.SelectSaveSlot(3, confirm: true));
        Assert.NotNull(menu.PendingSave);
        Assert.Equal(3, menu.PendingSave!.Slot);
        menu.CompleteSave(menu.PendingSave.Id, succeeded: true);
        Assert.Null(menu.PendingSave);
        Assert.Equal(0, bag.GetAmount(171));
    }

    [Fact]
    public void Menu_direct_selection_rejects_out_of_range_indices_safely()
    {
        var (menu, _, _) = CreateFullMenuSession();
        menu.Open();

        Assert.False(menu.SelectMainEntry(-1, confirm: true));
        Assert.False(menu.SelectMainEntry(99, confirm: true));
        Assert.Equal(ExplorationMenuMode.MainMenu, menu.Mode);

        Assert.False(menu.SelectSaveSlot(0, confirm: true));
        Assert.False(menu.SelectSaveSlot(6, confirm: true));
    }

    [Fact]
    public void Shop_direct_selection_buys_sells_switches_tabs_and_confirms_yes_no()
    {
        var (shop, cash, bag) = CreateShopSession();
        shop.OpenBuy(5);
        Assert.Equal(ExplorationShopMode.BuyList, shop.Mode);
        Assert.True(shop.CanSwitchToBuy);

        // Direct tap on unaffordable row (index 2, price 999 > cash 600) selects it without opening confirm
        Assert.True(shop.SelectBuyItem(2, confirm: true));
        Assert.Equal(2, shop.SelectedBuyItem);
        Assert.Equal(ExplorationShopMode.BuyList, shop.Mode);

        // Direct tap on affordable row (index 0, price 120) enters BuyConfirm
        Assert.True(shop.SelectBuyItem(0, confirm: true));
        Assert.Equal(0, shop.SelectedBuyItem);
        Assert.Equal(ExplorationShopMode.BuyConfirm, shop.Mode);

        // Direct tap No cancels purchase without debiting
        Assert.True(shop.ConfirmTransaction(confirm: false));
        Assert.Equal(ExplorationShopMode.BuyList, shop.Mode);
        Assert.Equal(600u, cash.Cash);
        Assert.Equal(0, bag.GetAmount(300));

        // Direct tap affordable row -> direct tap Yes completes purchase
        Assert.True(shop.SelectBuyItem(0, confirm: true));
        Assert.Equal(ExplorationShopMode.BuyConfirm, shop.Mode);
        Assert.True(shop.ConfirmTransaction(confirm: true));
        Assert.Equal(ExplorationShopMode.BuyList, shop.Mode);
        Assert.Equal(480u, cash.Cash);
        Assert.Equal(1, bag.GetAmount(300));

        // Direct switch to Sell tab -> select item -> confirm Yes -> credits half price (60)
        Assert.True(shop.SwitchToSell());
        Assert.Equal(ExplorationShopMode.SellList, shop.Mode);
        Assert.True(shop.SelectSellItem(0, confirm: true));
        Assert.Equal(ExplorationShopMode.SellConfirm, shop.Mode);
        Assert.True(shop.ConfirmTransaction(confirm: true));
        Assert.Equal(ExplorationShopMode.SellList, shop.Mode);
        Assert.Equal(540u, cash.Cash);
        Assert.Equal(0, bag.GetAmount(300));

        // Switch back to Buy tab succeeds because store 5 was opened
        Assert.True(shop.SwitchToBuy());
        Assert.Equal(ExplorationShopMode.BuyList, shop.Mode);

        shop.Press(ExplorationMenuKey.Cancel);
        Assert.Equal(ExplorationShopMode.Closed, shop.Mode);

        // Sell-only open cannot switch to Buy tab
        shop.OpenSell();
        Assert.False(shop.CanSwitchToBuy);
        Assert.False(shop.SwitchToBuy());
        Assert.Equal(ExplorationShopMode.SellList, shop.Mode);
    }

    private static (ExplorationMenuSession Menu, RoleLiveState Roles, InventoryLiveState Bag) CreateFullMenuSession()
    {
        int[] role0Magics = new int[32];
        role0Magics[0] = 310;
        var roles = new RoleLiveState([
            Role(0, level: 3, hp: 120, mp: 50, attack: 40, magicPower: 10, defense: 20, dexterity: 30, fleeRate: 10, magics: role0Magics),
            Role(1, level: 2, hp: 100, mp: 40, attack: 30, magicPower: 15, defense: 18, dexterity: 25, fleeRate: 12),
        ]);
        BattleEquipmentEffect Zero() => new(0, 0, 0, 0, new int[9]);
        var equipObjects = new Dictionary<int, BattleEquipmentObject>
        {
            [171] = new BattleEquipmentObject(171, [Zero(), Zero(), Zero(), new(10, 0, 0, 0, new int[9]), Zero(), Zero()]),
        };
        var equipment = BattleEquipmentState.Initialize([
            roles.Roles[0].Equipment, roles.Roles[1].Equipment,
            new int[6], new int[6], new int[6], new int[6],
        ], equipObjects);
        var growth = new Dictionary<int, ClassicBattleGrowthData>
        {
            [0] = new ClassicBattleGrowthData([0, 50, 100, 200, 400], []),
            [1] = new ClassicBattleGrowthData([0, 50, 100, 200, 400], []),
        };
        PoisonSlot[] emptyPoisons = Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray();
        var poisons = new PartyPoisonState([0, 1], [emptyPoisons, emptyPoisons], new Dictionary<int, int>());
        var bag = new InventoryLiveState([
            new InventorySlot(171, 1, 0), // equipable, not usable
            new InventorySlot(200, 2, 0), // usable consuming single-target
        ]);
        var words = new Dictionary<int, string>
        {
            [ExplorationMenuSession.StatusEntryWord] = "状态",
            [ExplorationMenuSession.MagicEntryWord] = "仙术",
            [ExplorationMenuSession.ItemsEntryWord] = "物品",
            [ExplorationMenuSession.EquipmentEntryWord] = "装备",
            [ExplorationMenuSession.SystemEntryWord] = "系统",
            [ExplorationMenuSession.SaveItemWord] = "保存",
            [ExplorationMenuSession.LoadItemWord] = "读取",
            [ExplorationMenuSession.LevelWord] = "等级",
            [ExplorationMenuSession.HpWord] = "体力",
            [ExplorationMenuSession.MpWord] = "真气",
            [ExplorationMenuSession.ExperienceWord] = "经验",
            [ExplorationMenuSession.AttackPowerWord] = "武术",
            [ExplorationMenuSession.MagicPowerWord] = "灵力",
            [ExplorationMenuSession.DefenseWord] = "防御",
            [ExplorationMenuSession.DexterityWord] = "身法",
            [ExplorationMenuSession.FleeRateWord] = "吉运",
            [ExplorationMenuSession.RoleNameWordBase + 0] = "李逍遥",
            [ExplorationMenuSession.RoleNameWordBase + 1] = "赵灵儿",
            [ExplorationMenuSession.PartWordBase + 3] = "手持",
            [171] = "木剑",
            [200] = "止血草",
            [310] = "气疗术",
        };
        var entries = new[]
        {
            new ExplorationMenuEntry(ExplorationMenuPage.Status, ExplorationMenuSession.StatusEntryWord),
            new ExplorationMenuEntry(ExplorationMenuPage.Magic, ExplorationMenuSession.MagicEntryWord),
            new ExplorationMenuEntry(ExplorationMenuPage.Items, ExplorationMenuSession.ItemsEntryWord),
            new ExplorationMenuEntry(ExplorationMenuPage.Equipment, ExplorationMenuSession.EquipmentEntryWord),
            new ExplorationMenuEntry(ExplorationMenuPage.System, ExplorationMenuSession.SystemEntryWord),
        };
        var party = new[]
        {
            new ExplorationMenuMember(0, ExplorationMenuSession.RoleNameWordBase + 0, true, 0, 0, 0, 0, 0),
            new ExplorationMenuMember(1, ExplorationMenuSession.RoleNameWordBase + 1, true, 0, 0, 0, 0, 0),
        };
        var equipMenu = new[] { new BattleEquipMenuBinding(171, 3, 0b000001) };
        var useMenu = new[] { new BattleUseMenuBinding(200, Consuming: true, ApplyToAll: false, Bitmap: 0) };
        var magicMenu = new[] { new BattleMagicMenuBinding(310, CostMp: 5, UsableOutsideBattle: true, ApplyToAll: false) };

        var menu = new ExplorationMenuSession(
            entries, party, roles, equipment, growth, words, poisons,
            equipMenu: equipMenu, equipmentObjects: equipObjects,
            inventory: bag, useMenu: useMenu, magicMenu: magicMenu,
            systemSettings: new ExplorationSystemAudioSettings());
        return (menu, roles, bag);
    }

    private static (ExplorationShopSession Shop, CashLiveState Cash, InventoryLiveState Bag) CreateShopSession()
    {
        var stores = new Dictionary<int, BattleShopStoreBinding>
        {
            [5] = new BattleShopStoreBinding(5, [300, 301, 302]),
        };
        var shopObjects = new Dictionary<int, BattleShopObjectBinding>
        {
            [300] = new BattleShopObjectBinding(300, Price: 120, Bitmap: 0, Sellable: true),
            [301] = new BattleShopObjectBinding(301, Price: 250, Bitmap: 0, Sellable: false),
            [302] = new BattleShopObjectBinding(302, Price: 999, Bitmap: 0, Sellable: true),
        };
        var cash = new CashLiveState(600);
        var bag = new InventoryLiveState([]);
        var roles = new RoleLiveState([Role(0, level: 1, hp: 100, mp: 50)]);
        var words = new Dictionary<int, string>
        {
            [300] = "止血草",
            [301] = "鼠儿果",
            [302] = "天仙玉露",
            [ExplorationShopSession.ConfirmNoWord] = "否",
            [ExplorationShopSession.ConfirmYesWord] = "是",
            [ExplorationShopSession.ShopOwnedWord] = "持有",
            [ExplorationShopSession.ShopPriceWord] = "价格",
            [ExplorationShopSession.CashWord] = "金钱",
        };
        var shop = new ExplorationShopSession(stores, shopObjects, cash, bag, roles, [0], words);
        return (shop, cash, bag);
    }

    private static BattleRoleSnapshot Role(int roleId, int level = 2, int hp = 100, int mp = 20,
        int attack = 10, int magicPower = 10, int defense = 10, int dexterity = 10, int fleeRate = 10,
        int[]? magics = null) => new(
            roleId, level, hp, 150, mp, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>
            {
                ["health"] = new(0, 1, 0), ["magic"] = new(0, 1, 0), ["attack"] = new(0, 1, 0),
                ["magicPower"] = new(0, 1, 0), ["defense"] = new(0, 1, 0), ["dexterity"] = new(0, 1, 0),
                ["flee"] = new(0, 1, 0),
            },
            new int[6], magics ?? new int[32], new int[9], 0,
            attack, magicPower, defense, dexterity, fleeRate);
}
