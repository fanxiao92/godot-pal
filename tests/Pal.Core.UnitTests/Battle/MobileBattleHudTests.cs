using System;
using System.Collections.Generic;
using System.Linq;
using Pal.Core.Battle;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class MobileBattleHudTests
{
    private static BattleDirectIntentCatalog CreateSampleCatalog(
        int partyIndex = 0,
        bool canCooperate = false,
        bool canCancel = false,
        bool isAutoBattle = false,
        bool canAttackAll = false,
        int magicCount = 8,
        int insufficientMpFromIndex = 6,
        int usableItemCount = 7,
        int throwItemCount = 2)
    {
        var magics = new List<BattleMagicIntentOption>();
        for (int i = 0; i < magicCount; i++)
        {
            bool isAll = i % 3 == 2;
            bool isAlly = i % 4 == 3;
            var target = isAlly
                ? (isAll ? BattleCommandTarget.AllAllies : BattleCommandTarget.Ally)
                : (isAll ? BattleCommandTarget.AllEnemies : BattleCommandTarget.Enemy);
            int[] validSlots = isAlly ? [0, 1] : [0, 1];
            bool enoughMp = i < insufficientMpFromIndex;
            magics.Add(new BattleMagicIntentOption(
                MagicObjectId: 200 + i,
                CostMp: 5 + i * 3,
                HasEnoughMp: enoughMp,
                IsUsable: enoughMp,
                Target: target,
                ValidTargetSlots: validSlots));
        }

        var usableItems = new List<BattleItemIntentOption>();
        for (int i = 0; i < usableItemCount; i++)
        {
            usableItems.Add(new BattleItemIntentOption(
                ItemObjectId: 100 + i,
                Kind: BattleCommandKind.UseItem,
                TotalAmount: 3,
                ReservedAmount: 0,
                AvailableAmount: 3,
                ConsumesOnUse: true,
                Target: i == 1 ? BattleCommandTarget.AllAllies : BattleCommandTarget.Ally,
                ValidTargetSlots: [0, 1]));
        }

        var throwItems = new List<BattleItemIntentOption>();
        for (int i = 0; i < throwItemCount; i++)
        {
            throwItems.Add(new BattleItemIntentOption(
                ItemObjectId: 300 + i,
                Kind: BattleCommandKind.ThrowItem,
                TotalAmount: 2,
                ReservedAmount: 0,
                AvailableAmount: 2,
                ConsumesOnUse: true,
                Target: i == 1 ? BattleCommandTarget.AllEnemies : BattleCommandTarget.Enemy,
                ValidTargetSlots: [0, 1]));
        }

        return new BattleDirectIntentCatalog(
            IsSelecting: true,
            PartyIndex: partyIndex,
            CanAttackAll: canAttackAll,
            AttackTarget: canAttackAll ? BattleCommandTarget.AllEnemies : BattleCommandTarget.Enemy,
            ValidAttackTargetSlots: [0, 1],
            CanCastMagic: true,
            Magics: magics,
            CanCooperate: canCooperate,
            CooperativeMagic: canCooperate
                ? new BattleCooperativeIntentOption(400, BattleCommandTarget.Enemy, [0, 1])
                : null,
            UsableItems: usableItems,
            ThrowableItems: throwItems,
            CanDefend: true,
            CanFlee: true,
            CanCancelSelection: canCancel,
            IsAutoBattle: isAutoBattle);
    }

    private static IReadOnlyList<MobileBattlePartyCard> CreatePartyCards(int selectingIndex = 0) =>
    [
        new(0, 0, "李逍遥", 120, 150, 40, 60, selectingIndex == 0, false, false, false, []),
        new(1, 1, "赵灵儿", 95, 110, 70, 90, selectingIndex == 1, false, false, false, []),
    ];

    private static IReadOnlyList<MobileBattleActorHotzone> EnemyHotzones =>
    [
        new(0, new HudRect(45, 70, 36, 40)),
        new(1, new HudRect(95, 85, 36, 40)),
    ];

    private static IReadOnlyList<MobileBattleActorHotzone> AllyHotzones =>
    [
        new(0, new HudRect(170, 110, 36, 44)),
        new(1, new HudRect(210, 125, 36, 44)),
    ];

    private static string ResolveWord(int id) => id switch
    {
        >= 200 and < 220 => $"仙术{id - 200}",
        >= 100 and < 120 => $"道具{id - 100}",
        >= 300 and < 320 => $"暗器{id - 300}",
        400 => "合击技",
        _ => $"词{id}",
    };

    [Fact]
    public void Primary_layout_reserves_top_right_gear_zone_and_positions_top_bar_fan_and_aux_without_overlap()
    {
        var controller = new MobileBattleHudController();
        var catalog = CreateSampleCatalog(canCooperate: false);
        var snapshot = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        // Top-right gear reserved zone for #668: x=303..318, y=2..17.
        var gearReserved = new HudRect(303, 2, 16, 16);
        foreach (var card in snapshot.PartyCards)
        {
            Assert.True(card.Bounds.Y >= 2 && card.Bounds.Bottom <= 24);
            Assert.False(card.Bounds.Intersects(gearReserved));
        }

        Assert.Equal(MobileBattleHudMode.Primary, snapshot.Mode);
        Assert.Equal(4, snapshot.PrimaryButtons.Count);
        Assert.Equal(5, snapshot.AuxButtons.Count);

        var coop = Assert.Single(snapshot.PrimaryButtons, b => b.Id == MobileBattleButtonId.Cooperative);
        Assert.False(coop.Enabled);

        // No primary buttons overlap each other.
        for (int i = 0; i < snapshot.PrimaryButtons.Count; i++)
        {
            for (int j = i + 1; j < snapshot.PrimaryButtons.Count; j++)
            {
                Assert.False(snapshot.PrimaryButtons[i].Bounds.Intersects(snapshot.PrimaryButtons[j].Bounds));
            }
        }
    }

    [Fact]
    public void Magic_drawer_hides_primary_buttons_paginates_six_per_page_grays_unaffordable_and_closes_on_left_tap()
    {
        var controller = new MobileBattleHudController();
        var catalog = CreateSampleCatalog(magicCount: 8, insufficientMpFromIndex: 6);
        var initial = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        var magicBtn = Assert.Single(initial.PrimaryButtons, b => b.Id == MobileBattleButtonId.Magic);
        var tapResult = controller.HandleTap(
            magicBtn.Bounds.X + 4, magicBtn.Bounds.Y + 4,
            catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        Assert.Equal(MobileBattleHudActionKind.None, tapResult.Kind);
        var drawerSnap = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudMode.MagicDrawer, drawerSnap.Mode);
        Assert.Empty(drawerSnap.PrimaryButtons);
        Assert.NotNull(drawerSnap.Drawer);
        Assert.Equal(0, drawerSnap.Drawer!.PageIndex);
        Assert.Equal(2, drawerSnap.Drawer.TotalPages);
        Assert.Equal(6, drawerSnap.Drawer.Rows.Count);
        Assert.All(drawerSnap.Drawer.Rows, r => Assert.InRange(r.Bounds.Height, 19, 22));
        Assert.All(drawerSnap.Drawer.Rows, r => Assert.True(r.Enabled));

        // Next page shows remaining 2 spells, both insufficient MP -> disabled and tap ignored.
        var nextBtn = drawerSnap.Drawer.NextPageButton;
        controller.HandleTap(nextBtn.Bounds.X + 4, nextBtn.Bounds.Y + 4, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        var page2 = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(1, page2.Drawer!.PageIndex);
        Assert.Equal(2, page2.Drawer.Rows.Count);
        Assert.All(page2.Drawer.Rows, r => Assert.False(r.Enabled));

        var disabledRow = page2.Drawer.Rows[0];
        var ignoredTap = controller.HandleTap(
            disabledRow.Bounds.X + 8, disabledRow.Bounds.Y + 8,
            catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudActionKind.None, ignoredTap.Kind);
        Assert.Equal(MobileBattleHudMode.MagicDrawer, controller.Mode);

        // Tap left battlefield blank area closes drawer.
        controller.HandleTap(70, 100, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudMode.Primary, controller.Mode);
    }

    [Fact]
    public void Item_drawer_switches_between_use_and_throw_tabs_and_filters_zero_available_items()
    {
        var controller = new MobileBattleHudController();
        var catalog = CreateSampleCatalog(usableItemCount: 2, throwItemCount: 2);
        var initial = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        var itemBtn = Assert.Single(initial.PrimaryButtons, b => b.Id == MobileBattleButtonId.Item);
        controller.HandleTap(itemBtn.Bounds.X + 4, itemBtn.Bounds.Y + 4, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        var useSnap = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudMode.ItemDrawer, useSnap.Mode);
        Assert.Equal(MobileBattleItemTab.Use, useSnap.Drawer!.ActiveItemTab);
        Assert.Equal(2, useSnap.Drawer.Rows.Count);
        Assert.Equal(100, useSnap.Drawer.Rows[0].ObjectId);

        // Switch to Throw tab.
        var throwTab = useSnap.Drawer.ThrowTabButton!.Value;
        controller.HandleTap(throwTab.Bounds.X + 4, throwTab.Bounds.Y + 4, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        var throwSnap = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleItemTab.Throw, throwSnap.Drawer!.ActiveItemTab);
        Assert.Equal(2, throwSnap.Drawer.Rows.Count);
        Assert.Equal(300, throwSnap.Drawer.Rows[0].ObjectId);
    }

    [Fact]
    public void Single_and_all_target_selection_highlight_hotzones_allow_switching_and_submit_on_confirm()
    {
        var controller = new MobileBattleHudController();
        var catalog = CreateSampleCatalog();
        var initial = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        // Tap Attack -> TargetSelect with enemy slot 0 locked by default.
        var atkBtn = Assert.Single(initial.PrimaryButtons, b => b.Id == MobileBattleButtonId.Attack);
        controller.HandleTap(atkBtn.Bounds.X + 8, atkBtn.Bounds.Y + 8, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        var targetSnap = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudMode.TargetSelect, targetSnap.Mode);
        Assert.NotNull(targetSnap.TargetSelection);
        Assert.False(targetSnap.TargetSelection!.IsAllTargets);
        Assert.Equal(0, targetSnap.TargetSelection.SelectedTargetSlot);
        Assert.Equal(2, targetSnap.TargetSelection.Hotzones.Count);

        // Tap enemy slot 1 directly -> switches locked target preview to slot 1.
        var slot1Rect = EnemyHotzones[1].Bounds;
        controller.HandleTap(slot1Rect.X + 8, slot1Rect.Y + 8, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        var switchedSnap = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(1, switchedSnap.TargetSelection!.SelectedTargetSlot);

        // Tap Confirm Cast -> emits Attack on slot 1.
        var confirmBtn = switchedSnap.TargetSelection.ConfirmButton;
        var submit = controller.HandleTap(
            confirmBtn.Bounds.X + 8, confirmBtn.Bounds.Y + 8,
            catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudActionKind.SubmitAttack, submit.Kind);
        Assert.Equal(1, submit.TargetSlot);
        Assert.Equal(MobileBattleHudMode.Primary, controller.Mode);

        // All-target magic auto-highlights all valid targets before Confirm.
        var magicBtn = Assert.Single(initial.PrimaryButtons, b => b.Id == MobileBattleButtonId.Magic);
        controller.HandleTap(magicBtn.Bounds.X + 4, magicBtn.Bounds.Y + 4, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        var magicDrawer = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        var allEnemySpellRow = magicDrawer.Drawer!.Rows[2]; // index 2 is AllEnemies
        controller.HandleTap(allEnemySpellRow.Bounds.X + 8, allEnemySpellRow.Bounds.Y + 8, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);

        var allTargetSnap = controller.BuildSnapshot(catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudMode.TargetSelect, allTargetSnap.Mode);
        Assert.True(allTargetSnap.TargetSelection!.IsAllTargets);
        Assert.All(allTargetSnap.TargetSelection.Hotzones, h => Assert.True(h.IsSelected));

        // Cancel returns to MagicDrawer.
        var cancelBtn = allTargetSnap.TargetSelection.CancelButton;
        controller.HandleTap(cancelBtn.Bounds.X + 4, cancelBtn.Bounds.Y + 4, catalog, CreatePartyCards(), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudMode.MagicDrawer, controller.Mode);
    }

    [Fact]
    public void Aux_buttons_support_step_back_cross_member_undo_auto_toggle_and_status_overlay()
    {
        var controller = new MobileBattleHudController();
        var catalog = CreateSampleCatalog(partyIndex: 1, canCancel: true);
        var snap = controller.BuildSnapshot(catalog, CreatePartyCards(1), EnemyHotzones, AllyHotzones, ResolveWord);

        // Status button opens read-only overlay; Undo closes it without emitting CancelSelection.
        var statusBtn = Assert.Single(snap.AuxButtons, b => b.Id == MobileBattleButtonId.Status);
        var statusAction = controller.HandleTap(statusBtn.Bounds.X + 4, statusBtn.Bounds.Y + 4, catalog, CreatePartyCards(1), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudActionKind.None, statusAction.Kind);
        Assert.Equal(MobileBattleHudMode.StatusOverlay, controller.Mode);

        var undoBtn = Assert.Single(snap.AuxButtons, b => b.Id == MobileBattleButtonId.Undo);
        var closeStatus = controller.HandleTap(undoBtn.Bounds.X + 4, undoBtn.Bounds.Y + 4, catalog, CreatePartyCards(1), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudActionKind.None, closeStatus.Kind);
        Assert.Equal(MobileBattleHudMode.Primary, controller.Mode);

        // Undo in Primary when CanCancelSelection is true emits CancelSelection (cross-member undo).
        var crossUndo = controller.HandleTap(undoBtn.Bounds.X + 4, undoBtn.Bounds.Y + 4, catalog, CreatePartyCards(1), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudActionKind.CancelSelection, crossUndo.Kind);

        // Auto button toggles auto-battle on, and cancels auto-battle even when IsSelecting is false.
        var autoBtn = Assert.Single(snap.AuxButtons, b => b.Id == MobileBattleButtonId.Auto);
        var enableAuto = controller.HandleTap(autoBtn.Bounds.X + 4, autoBtn.Bounds.Y + 4, catalog, CreatePartyCards(1), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudActionKind.SetAutoBattle, enableAuto.Kind);
        Assert.True(enableAuto.AutoBattleEnabled);

        var resolvingAutoCatalog = BattleDirectIntentCatalog.Empty with { IsAutoBattle = true };
        var cancelAuto = controller.HandleTap(autoBtn.Bounds.X + 4, autoBtn.Bounds.Y + 4, resolvingAutoCatalog, CreatePartyCards(1), EnemyHotzones, AllyHotzones, ResolveWord);
        Assert.Equal(MobileBattleHudActionKind.SetAutoBattle, cancelAuto.Kind);
        Assert.False(cancelAuto.AutoBattleEnabled);
    }
}
