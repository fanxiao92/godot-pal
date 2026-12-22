using System;
using System.Collections.Generic;
using System.Linq;

namespace Pal.Core.Battle;

public enum MobileBattleHudMode
{
    Primary,
    MagicDrawer,
    ItemDrawer,
    TargetSelect,
    StatusOverlay,
}

public enum MobileBattleButtonId
{
    Attack,
    Magic,
    Cooperative,
    Item,
    Undo,
    Defend,
    Flee,
    Auto,
    Status,
    DrawerBack,
    DrawerPrevPage,
    DrawerNextPage,
    ItemTabUse,
    ItemTabThrow,
    ConfirmCast,
    CancelTarget,
    StatusClose,
}

public enum MobileBattleItemTab
{
    Use,
    Throw,
}

public enum MobileBattleHudActionKind
{
    None,
    SubmitAttack,
    SubmitMagic,
    SubmitCooperativeMagic,
    SubmitItem,
    SubmitDefend,
    SubmitFlee,
    SetAutoBattle,
    CancelSelection,
}

public readonly record struct MobileBattleHudAction(
    MobileBattleHudActionKind Kind,
    int ObjectId = 0,
    int TargetSlot = -1,
    bool IsThrow = false,
    bool AutoBattleEnabled = false)
{
    public static MobileBattleHudAction None => default;
}

public readonly record struct MobileBattleButton(
    MobileBattleButtonId Id,
    string Label,
    HudRect Bounds,
    bool Enabled,
    bool Active = false)
{
    public bool ContainsPoint(int x, int y) =>
        x >= Bounds.X && x < Bounds.Right && y >= Bounds.Y && y < Bounds.Bottom;
}

public sealed record MobileBattlePartyCard(
    int PartyIndex,
    int RoleId,
    string Name,
    int Hp,
    int MaxHp,
    int Mp,
    int MaxMp,
    bool IsSelecting,
    bool IsDefending,
    bool IsPoisoned,
    bool IsDead,
    IReadOnlyList<BattleStatus> ActiveStatuses)
{
    public HudRect Bounds { get; init; }
}

public readonly record struct MobileBattleActorHotzone(
    int Slot,
    HudRect Bounds,
    bool IsValid = true,
    bool IsSelected = false)
{
    public bool ContainsPoint(int x, int y) =>
        x >= Bounds.X && x < Bounds.Right && y >= Bounds.Y && y < Bounds.Bottom;
}

public sealed record MobileBattleDrawerRow(
    int ObjectId,
    string Name,
    string ScopeBadge,
    string ValueText,
    HudRect Bounds,
    bool Enabled,
    bool IsThrow)
{
    public bool ContainsPoint(int x, int y) =>
        x >= Bounds.X && x < Bounds.Right && y >= Bounds.Y && y < Bounds.Bottom;
}

public sealed record MobileBattleDrawerLayout(
    HudRect Bounds,
    string Title,
    int PageIndex,
    int TotalPages,
    IReadOnlyList<MobileBattleDrawerRow> Rows,
    MobileBattleButton BackButton,
    MobileBattleButton PrevPageButton,
    MobileBattleButton NextPageButton,
    MobileBattleItemTab? ActiveItemTab,
    MobileBattleButton? UseTabButton,
    MobileBattleButton? ThrowTabButton)
{
    public bool ContainsPoint(int x, int y) =>
        x >= Bounds.X && x < Bounds.Right && y >= Bounds.Y && y < Bounds.Bottom;
}

public sealed record MobileBattleTargetSelectionLayout(
    BattleCommandKind PendingKind,
    int PendingObjectId,
    string PendingLabel,
    BattleCommandTarget TargetKind,
    bool IsAllTargets,
    bool TargetsAlly,
    int SelectedTargetSlot,
    IReadOnlyList<MobileBattleActorHotzone> Hotzones,
    MobileBattleButton ConfirmButton,
    MobileBattleButton CancelButton);

public sealed record MobileBattleStatusOverlayLayout(
    HudRect Bounds,
    string Title,
    IReadOnlyList<MobileBattlePartyCard> PartyCards,
    MobileBattleButton CloseButton)
{
    public bool ContainsPoint(int x, int y) =>
        x >= Bounds.X && x < Bounds.Right && y >= Bounds.Y && y < Bounds.Bottom;
}

public sealed record MobileBattleHudSnapshot(
    MobileBattleHudMode Mode,
    bool IsInteractive,
    bool IsAutoBattle,
    int SelectingPartyIndex,
    IReadOnlyList<MobileBattlePartyCard> PartyCards,
    IReadOnlyList<MobileBattleButton> PrimaryButtons,
    IReadOnlyList<MobileBattleButton> AuxButtons,
    MobileBattleDrawerLayout? Drawer,
    MobileBattleTargetSelectionLayout? TargetSelection,
    MobileBattleStatusOverlayLayout? StatusOverlay);

/// <summary>Pure-.NET state machine and 320x200 pixel layout engine for the Android dual-mode battle HUD (#667).
/// Reserves top-right (x=303..318, y=2..17) for the persistent mobile settings gear button (#668).</summary>
public sealed class MobileBattleHudController
{
    public const int DrawerRowsPerPage = 6;
    public const int DrawerRowHeight = 20;
    public const int DrawerRowStride = 21;

    // Top compact party bar (y=2..24), strictly ending at x=294 (< 303 gear button).
    private const int PartyBarStartX = 2;
    private const int PartyBarY = 2;
    private const int PartyCardWidth = 96;
    private const int PartyCardHeight = 22;
    private const int PartyCardGap = 2;

    // Left-edge vertical 5 auxiliary buttons.
    private static readonly HudRect UndoRect = new(4, 30, 26, 26);
    private static readonly HudRect DefendRect = new(4, 60, 26, 26);
    private static readonly HudRect FleeRect = new(4, 90, 26, 26);
    private static readonly HudRect AutoRect = new(4, 120, 26, 26);
    private static readonly HudRect StatusRect = new(4, 150, 26, 26);

    // Bottom-right stepped fan 4 primary buttons.
    private static readonly HudRect AttackRect = new(276, 156, 40, 40);
    private static readonly HudRect MagicRect = new(280, 120, 34, 32);
    private static readonly HudRect CoopRect = new(238, 128, 34, 32);
    private static readonly HudRect ItemRect = new(238, 164, 34, 32);

    // Right-side full-height single-column drawer (below top bar & #668 gear).
    private static readonly HudRect DrawerBounds = new(146, 24, 172, 174);
    private static readonly HudRect DrawerBackRect = new(288, 25, 28, 18);
    private static readonly HudRect ItemTabUseRect = new(148, 25, 68, 18);
    private static readonly HudRect ItemTabThrowRect = new(218, 25, 68, 18);
    private static readonly HudRect DrawerPrevRect = new(148, 175, 44, 20);
    private static readonly HudRect DrawerNextRect = new(272, 175, 44, 20);

    // Target selection bottom-right Confirm / Cancel buttons.
    private static readonly HudRect ConfirmCastRect = new(238, 156, 78, 38);
    private static readonly HudRect CancelTargetRect = new(186, 164, 48, 30);

    // Read-only party status overlay.
    private static readonly HudRect StatusOverlayBounds = new(38, 32, 244, 142);
    private static readonly HudRect StatusCloseRect = new(244, 34, 34, 18);

    private int lastPartyIndex = -1;
    private int drawerPageIndex;
    private MobileBattleItemTab activeItemTab = MobileBattleItemTab.Use;
    private BattleCommandKind pendingKind = BattleCommandKind.Attack;
    private int pendingObjectId;
    private BattleCommandTarget pendingTargetKind = BattleCommandTarget.Enemy;
    private int selectedTargetSlot;
    private MobileBattleHudMode returnModeAfterTarget = MobileBattleHudMode.Primary;
    private MobileBattleHudMode returnModeAfterStatus = MobileBattleHudMode.Primary;

    public MobileBattleHudMode Mode { get; private set; } = MobileBattleHudMode.Primary;
    public MobileBattleItemTab ActiveItemTab => activeItemTab;
    public int SelectedTargetSlot => selectedTargetSlot;

    public void ResetToPrimary()
    {
        Mode = MobileBattleHudMode.Primary;
        drawerPageIndex = 0;
        pendingKind = BattleCommandKind.Attack;
        pendingObjectId = 0;
        pendingTargetKind = BattleCommandTarget.Enemy;
        selectedTargetSlot = 0;
        returnModeAfterTarget = MobileBattleHudMode.Primary;
        returnModeAfterStatus = MobileBattleHudMode.Primary;
    }

    public void SyncCatalog(BattleDirectIntentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (!catalog.IsSelecting)
        {
            if (Mode != MobileBattleHudMode.StatusOverlay)
                ResetToPrimary();
            lastPartyIndex = -1;
            return;
        }

        if (catalog.PartyIndex != lastPartyIndex)
        {
            ResetToPrimary();
            lastPartyIndex = catalog.PartyIndex;
        }
    }

    public MobileBattleHudSnapshot BuildSnapshot(
        BattleDirectIntentCatalog catalog,
        IReadOnlyList<MobileBattlePartyCard> partyCards,
        IReadOnlyList<MobileBattleActorHotzone> enemyHotzones,
        IReadOnlyList<MobileBattleActorHotzone> allyHotzones,
        Func<int, string> resolveWord)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(partyCards);
        ArgumentNullException.ThrowIfNull(enemyHotzones);
        ArgumentNullException.ThrowIfNull(allyHotzones);
        ArgumentNullException.ThrowIfNull(resolveWord);

        SyncCatalog(catalog);

        var positionedCards = BuildPartyCards(partyCards);
        bool isInteractive = catalog.IsSelecting && !catalog.IsAutoBattle;

        var auxButtons = BuildAuxButtons(catalog, isInteractive);
        var primaryButtons = isInteractive && Mode == MobileBattleHudMode.Primary
            ? BuildPrimaryButtons(catalog)
            : Array.Empty<MobileBattleButton>();

        MobileBattleDrawerLayout? drawer = null;
        if (isInteractive && Mode == MobileBattleHudMode.MagicDrawer)
            drawer = BuildMagicDrawer(catalog, resolveWord);
        else if (isInteractive && Mode == MobileBattleHudMode.ItemDrawer)
            drawer = BuildItemDrawer(catalog, resolveWord);

        MobileBattleTargetSelectionLayout? targetSelection = null;
        if (isInteractive && Mode == MobileBattleHudMode.TargetSelect)
            targetSelection = BuildTargetSelection(catalog, enemyHotzones, allyHotzones, resolveWord);

        MobileBattleStatusOverlayLayout? statusOverlay = Mode == MobileBattleHudMode.StatusOverlay
            ? new MobileBattleStatusOverlayLayout(
                Bounds: StatusOverlayBounds,
                Title: "全队状态",
                PartyCards: positionedCards,
                CloseButton: new MobileBattleButton(MobileBattleButtonId.StatusClose, "关闭", StatusCloseRect, Enabled: true))
            : null;

        return new MobileBattleHudSnapshot(
            Mode: Mode,
            IsInteractive: isInteractive,
            IsAutoBattle: catalog.IsAutoBattle,
            SelectingPartyIndex: catalog.PartyIndex,
            PartyCards: positionedCards,
            PrimaryButtons: primaryButtons,
            AuxButtons: auxButtons,
            Drawer: drawer,
            TargetSelection: targetSelection,
            StatusOverlay: statusOverlay);
    }

    public MobileBattleHudAction HandleTap(
        int x,
        int y,
        BattleDirectIntentCatalog catalog,
        IReadOnlyList<MobileBattlePartyCard> partyCards,
        IReadOnlyList<MobileBattleActorHotzone> enemyHotzones,
        IReadOnlyList<MobileBattleActorHotzone> allyHotzones,
        Func<int, string> resolveWord)
    {
        var snapshot = BuildSnapshot(catalog, partyCards, enemyHotzones, allyHotzones, resolveWord);

        // 1. Read-only Status Overlay takes modal priority.
        if (snapshot.StatusOverlay is { } overlay)
        {
            if (overlay.CloseButton.ContainsPoint(x, y)
                || HitAux(snapshot.AuxButtons, MobileBattleButtonId.Undo, x, y)
                || HitAux(snapshot.AuxButtons, MobileBattleButtonId.Status, x, y)
                || !overlay.ContainsPoint(x, y))
            {
                Mode = returnModeAfterStatus;
            }
            return MobileBattleHudAction.None;
        }

        // 2. Auto-battle cancellation or status inspection while not interactively selecting.
        if (!snapshot.IsInteractive)
        {
            if (HitAux(snapshot.AuxButtons, MobileBattleButtonId.Auto, x, y) && catalog.IsAutoBattle)
                return new MobileBattleHudAction(MobileBattleHudActionKind.SetAutoBattle, AutoBattleEnabled: false);
            if (HitAux(snapshot.AuxButtons, MobileBattleButtonId.Status, x, y))
            {
                returnModeAfterStatus = MobileBattleHudMode.Primary;
                Mode = MobileBattleHudMode.StatusOverlay;
            }
            return MobileBattleHudAction.None;
        }

        // 3. Left-edge auxiliary buttons.
        foreach (var aux in snapshot.AuxButtons)
        {
            if (!aux.ContainsPoint(x, y))
                continue;
            if (!aux.Enabled)
                return MobileBattleHudAction.None;

            switch (aux.Id)
            {
                case MobileBattleButtonId.Undo:
                    return HandleUndo(catalog);
                case MobileBattleButtonId.Defend:
                    ResetToPrimary();
                    return new MobileBattleHudAction(MobileBattleHudActionKind.SubmitDefend);
                case MobileBattleButtonId.Flee:
                    ResetToPrimary();
                    return new MobileBattleHudAction(MobileBattleHudActionKind.SubmitFlee);
                case MobileBattleButtonId.Auto:
                    ResetToPrimary();
                    return new MobileBattleHudAction(MobileBattleHudActionKind.SetAutoBattle, AutoBattleEnabled: !catalog.IsAutoBattle);
                case MobileBattleButtonId.Status:
                    returnModeAfterStatus = Mode;
                    Mode = MobileBattleHudMode.StatusOverlay;
                    return MobileBattleHudAction.None;
            }
        }

        // 4. Target selection mode.
        if (snapshot.TargetSelection is { } target)
        {
            if (target.ConfirmButton.Enabled && target.ConfirmButton.ContainsPoint(x, y))
                return CommitTargetSelection(target);

            if (target.CancelButton.ContainsPoint(x, y))
            {
                Mode = returnModeAfterTarget;
                return MobileBattleHudAction.None;
            }

            if (!target.IsAllTargets)
            {
                foreach (var hotzone in target.Hotzones)
                {
                    if (hotzone.IsValid && hotzone.ContainsPoint(x, y))
                    {
                        selectedTargetSlot = hotzone.Slot;
                        return MobileBattleHudAction.None;
                    }
                }
            }

            return MobileBattleHudAction.None;
        }

        // 5. Right-side drawer mode (Magic / Item).
        if (snapshot.Drawer is { } drawer)
        {
            if (drawer.BackButton.ContainsPoint(x, y))
            {
                Mode = MobileBattleHudMode.Primary;
                return MobileBattleHudAction.None;
            }
            if (drawer.PrevPageButton.Enabled && drawer.PrevPageButton.ContainsPoint(x, y))
            {
                drawerPageIndex = Math.Max(0, drawerPageIndex - 1);
                return MobileBattleHudAction.None;
            }
            if (drawer.NextPageButton.Enabled && drawer.NextPageButton.ContainsPoint(x, y))
            {
                drawerPageIndex = Math.Min(drawer.TotalPages - 1, drawerPageIndex + 1);
                return MobileBattleHudAction.None;
            }
            if (drawer.UseTabButton is { } useTab && useTab.ContainsPoint(x, y))
            {
                activeItemTab = MobileBattleItemTab.Use;
                drawerPageIndex = 0;
                return MobileBattleHudAction.None;
            }
            if (drawer.ThrowTabButton is { } throwTab && throwTab.ContainsPoint(x, y))
            {
                activeItemTab = MobileBattleItemTab.Throw;
                drawerPageIndex = 0;
                return MobileBattleHudAction.None;
            }

            foreach (var row in drawer.Rows)
            {
                if (!row.ContainsPoint(x, y))
                    continue;
                if (!row.Enabled)
                    return MobileBattleHudAction.None;

                if (Mode == MobileBattleHudMode.MagicDrawer)
                    BeginMagicTargetSelect(catalog, row.ObjectId);
                else
                    BeginItemTargetSelect(catalog, row.ObjectId, row.IsThrow);
                return MobileBattleHudAction.None;
            }

            // Tapping left battlefield blank area closes the drawer.
            if (!drawer.ContainsPoint(x, y))
            {
                Mode = MobileBattleHudMode.Primary;
            }
            return MobileBattleHudAction.None;
        }

        // 6. Primary 4 stepped-fan buttons.
        foreach (var primary in snapshot.PrimaryButtons)
        {
            if (!primary.ContainsPoint(x, y))
                continue;
            if (!primary.Enabled)
                return MobileBattleHudAction.None;

            switch (primary.Id)
            {
                case MobileBattleButtonId.Attack:
                    BeginAttackTargetSelect(catalog);
                    return MobileBattleHudAction.None;
                case MobileBattleButtonId.Magic:
                    drawerPageIndex = 0;
                    Mode = MobileBattleHudMode.MagicDrawer;
                    return MobileBattleHudAction.None;
                case MobileBattleButtonId.Cooperative:
                    BeginCooperativeTargetSelect(catalog);
                    return MobileBattleHudAction.None;
                case MobileBattleButtonId.Item:
                    drawerPageIndex = 0;
                    if (activeItemTab == MobileBattleItemTab.Use && catalog.UsableItems.Count == 0 && catalog.ThrowableItems.Count > 0)
                        activeItemTab = MobileBattleItemTab.Throw;
                    else if (activeItemTab == MobileBattleItemTab.Throw && catalog.ThrowableItems.Count == 0 && catalog.UsableItems.Count > 0)
                        activeItemTab = MobileBattleItemTab.Use;
                    Mode = MobileBattleHudMode.ItemDrawer;
                    return MobileBattleHudAction.None;
            }
        }

        return MobileBattleHudAction.None;
    }

    private MobileBattleHudAction HandleUndo(BattleDirectIntentCatalog catalog)
    {
        switch (Mode)
        {
            case MobileBattleHudMode.StatusOverlay:
                Mode = returnModeAfterStatus;
                return MobileBattleHudAction.None;
            case MobileBattleHudMode.TargetSelect:
                Mode = returnModeAfterTarget;
                return MobileBattleHudAction.None;
            case MobileBattleHudMode.MagicDrawer:
            case MobileBattleHudMode.ItemDrawer:
                Mode = MobileBattleHudMode.Primary;
                return MobileBattleHudAction.None;
            default:
                if (catalog.CanCancelSelection)
                {
                    ResetToPrimary();
                    return new MobileBattleHudAction(MobileBattleHudActionKind.CancelSelection);
                }
                return MobileBattleHudAction.None;
        }
    }

    private void BeginAttackTargetSelect(BattleDirectIntentCatalog catalog)
    {
        pendingKind = catalog.CanAttackAll ? BattleCommandKind.AttackAll : BattleCommandKind.Attack;
        pendingObjectId = 0;
        pendingTargetKind = catalog.AttackTarget;
        selectedTargetSlot = catalog.ValidAttackTargetSlots.Count > 0 ? catalog.ValidAttackTargetSlots[0] : -1;
        returnModeAfterTarget = MobileBattleHudMode.Primary;
        Mode = MobileBattleHudMode.TargetSelect;
    }

    private void BeginCooperativeTargetSelect(BattleDirectIntentCatalog catalog)
    {
        if (!catalog.CanCooperate || catalog.CooperativeMagic is not { } coop)
            return;
        pendingKind = BattleCommandKind.CooperativeMagic;
        pendingObjectId = coop.MagicObjectId;
        pendingTargetKind = coop.Target;
        selectedTargetSlot = ResolveDefaultTargetSlot(coop.Target, coop.ValidTargetSlots, catalog.PartyIndex);
        returnModeAfterTarget = MobileBattleHudMode.Primary;
        Mode = MobileBattleHudMode.TargetSelect;
    }

    private void BeginMagicTargetSelect(BattleDirectIntentCatalog catalog, int magicObjectId)
    {
        var magic = catalog.Magics.FirstOrDefault(m => m.MagicObjectId == magicObjectId);
        if (magic is null || !magic.IsUsable)
            return;
        pendingKind = BattleCommandKind.Magic;
        pendingObjectId = magic.MagicObjectId;
        pendingTargetKind = magic.Target;
        selectedTargetSlot = ResolveDefaultTargetSlot(magic.Target, magic.ValidTargetSlots, catalog.PartyIndex);
        returnModeAfterTarget = MobileBattleHudMode.MagicDrawer;
        Mode = MobileBattleHudMode.TargetSelect;
    }

    private void BeginItemTargetSelect(BattleDirectIntentCatalog catalog, int itemObjectId, bool isThrow)
    {
        var list = isThrow ? catalog.ThrowableItems : catalog.UsableItems;
        var item = list.FirstOrDefault(i => i.ItemObjectId == itemObjectId && i.AvailableAmount > 0);
        if (item is null)
            return;
        pendingKind = isThrow ? BattleCommandKind.ThrowItem : BattleCommandKind.UseItem;
        pendingObjectId = item.ItemObjectId;
        pendingTargetKind = item.Target;
        selectedTargetSlot = ResolveDefaultTargetSlot(item.Target, item.ValidTargetSlots, catalog.PartyIndex);
        returnModeAfterTarget = MobileBattleHudMode.ItemDrawer;
        Mode = MobileBattleHudMode.TargetSelect;
    }

    private MobileBattleHudAction CommitTargetSelection(MobileBattleTargetSelectionLayout target)
    {
        int slot = target.IsAllTargets ? -1 : target.SelectedTargetSlot;
        var action = target.PendingKind switch
        {
            BattleCommandKind.Attack or BattleCommandKind.AttackAll =>
                new MobileBattleHudAction(MobileBattleHudActionKind.SubmitAttack, TargetSlot: slot),
            BattleCommandKind.Magic =>
                new MobileBattleHudAction(MobileBattleHudActionKind.SubmitMagic, ObjectId: target.PendingObjectId, TargetSlot: slot),
            BattleCommandKind.CooperativeMagic =>
                new MobileBattleHudAction(MobileBattleHudActionKind.SubmitCooperativeMagic, ObjectId: target.PendingObjectId, TargetSlot: slot),
            BattleCommandKind.UseItem =>
                new MobileBattleHudAction(MobileBattleHudActionKind.SubmitItem, ObjectId: target.PendingObjectId, TargetSlot: slot, IsThrow: false),
            BattleCommandKind.ThrowItem =>
                new MobileBattleHudAction(MobileBattleHudActionKind.SubmitItem, ObjectId: target.PendingObjectId, TargetSlot: slot, IsThrow: true),
            _ => MobileBattleHudAction.None,
        };
        ResetToPrimary();
        return action;
    }

    private static IReadOnlyList<MobileBattlePartyCard> BuildPartyCards(IReadOnlyList<MobileBattlePartyCard> cards)
    {
        int count = Math.Min(3, cards.Count);
        var result = new MobileBattlePartyCard[count];
        for (int i = 0; i < count; i++)
        {
            var bounds = new HudRect(
                PartyBarStartX + i * (PartyCardWidth + PartyCardGap),
                PartyBarY,
                PartyCardWidth,
                PartyCardHeight);
            result[i] = cards[i] with { Bounds = bounds };
        }
        return result;
    }

    private MobileBattleButton[] BuildAuxButtons(BattleDirectIntentCatalog catalog, bool isInteractive)
    {
        bool undoEnabled = isInteractive && (Mode != MobileBattleHudMode.Primary || catalog.CanCancelSelection);
        bool autoEnabled = isInteractive || catalog.IsAutoBattle;
        return
        [
            new(MobileBattleButtonId.Undo, "撤", UndoRect, Enabled: undoEnabled),
            new(MobileBattleButtonId.Defend, "防", DefendRect, Enabled: isInteractive && catalog.CanDefend),
            new(MobileBattleButtonId.Flee, "逃", FleeRect, Enabled: isInteractive && catalog.CanFlee),
            new(MobileBattleButtonId.Auto, "自", AutoRect, Enabled: autoEnabled, Active: catalog.IsAutoBattle),
            new(MobileBattleButtonId.Status, "状", StatusRect, Enabled: true, Active: Mode == MobileBattleHudMode.StatusOverlay),
        ];
    }

    private static MobileBattleButton[] BuildPrimaryButtons(BattleDirectIntentCatalog catalog)
    {
        bool canAttack = catalog.CanAttackAll || catalog.ValidAttackTargetSlots.Count > 0;
        bool canMagic = catalog.CanCastMagic && catalog.Magics.Count > 0;
        bool canItem = catalog.UsableItems.Any(i => i.AvailableAmount > 0)
            || catalog.ThrowableItems.Any(i => i.AvailableAmount > 0);
        return
        [
            new(MobileBattleButtonId.Attack, "攻", AttackRect, Enabled: canAttack),
            new(MobileBattleButtonId.Magic, "仙", MagicRect, Enabled: canMagic),
            new(MobileBattleButtonId.Cooperative, "合", CoopRect, Enabled: catalog.CanCooperate),
            new(MobileBattleButtonId.Item, "物", ItemRect, Enabled: canItem),
        ];
    }

    private MobileBattleDrawerLayout BuildMagicDrawer(BattleDirectIntentCatalog catalog, Func<int, string> resolveWord)
    {
        int totalItems = catalog.Magics.Count;
        int totalPages = Math.Max(1, (totalItems + DrawerRowsPerPage - 1) / DrawerRowsPerPage);
        drawerPageIndex = Math.Clamp(drawerPageIndex, 0, totalPages - 1);

        int start = drawerPageIndex * DrawerRowsPerPage;
        int count = Math.Min(DrawerRowsPerPage, Math.Max(0, totalItems - start));
        var rows = new List<MobileBattleDrawerRow>(count);
        for (int i = 0; i < count; i++)
        {
            var magic = catalog.Magics[start + i];
            var rect = new HudRect(DrawerBounds.X + 2, 46 + i * DrawerRowStride, DrawerBounds.Width - 4, DrawerRowHeight);
            string name = resolveWord(magic.MagicObjectId);
            string scope = IsAllTarget(magic.Target) ? "群" : "单";
            rows.Add(new MobileBattleDrawerRow(
                ObjectId: magic.MagicObjectId,
                Name: name,
                ScopeBadge: scope,
                ValueText: $"{magic.CostMp}",
                Bounds: rect,
                Enabled: magic.IsUsable && magic.HasEnoughMp,
                IsThrow: false));
        }

        return new MobileBattleDrawerLayout(
            Bounds: DrawerBounds,
            Title: "仙术",
            PageIndex: drawerPageIndex,
            TotalPages: totalPages,
            Rows: rows,
            BackButton: new MobileBattleButton(MobileBattleButtonId.DrawerBack, "返", DrawerBackRect, Enabled: true),
            PrevPageButton: new MobileBattleButton(MobileBattleButtonId.DrawerPrevPage, "上页", DrawerPrevRect, Enabled: drawerPageIndex > 0),
            NextPageButton: new MobileBattleButton(MobileBattleButtonId.DrawerNextPage, "下页", DrawerNextRect, Enabled: drawerPageIndex + 1 < totalPages),
            ActiveItemTab: null,
            UseTabButton: null,
            ThrowTabButton: null);
    }

    private MobileBattleDrawerLayout BuildItemDrawer(BattleDirectIntentCatalog catalog, Func<int, string> resolveWord)
    {
        bool isThrow = activeItemTab == MobileBattleItemTab.Throw;
        var filtered = (isThrow ? catalog.ThrowableItems : catalog.UsableItems)
            .Where(item => item.AvailableAmount > 0)
            .ToArray();

        int totalItems = filtered.Length;
        int totalPages = Math.Max(1, (totalItems + DrawerRowsPerPage - 1) / DrawerRowsPerPage);
        drawerPageIndex = Math.Clamp(drawerPageIndex, 0, totalPages - 1);

        int start = drawerPageIndex * DrawerRowsPerPage;
        int count = Math.Min(DrawerRowsPerPage, Math.Max(0, totalItems - start));
        var rows = new List<MobileBattleDrawerRow>(count);
        for (int i = 0; i < count; i++)
        {
            var item = filtered[start + i];
            var rect = new HudRect(DrawerBounds.X + 2, 46 + i * DrawerRowStride, DrawerBounds.Width - 4, DrawerRowHeight);
            string name = resolveWord(item.ItemObjectId);
            string scope = IsAllTarget(item.Target) ? "群" : "单";
            rows.Add(new MobileBattleDrawerRow(
                ObjectId: item.ItemObjectId,
                Name: name,
                ScopeBadge: scope,
                ValueText: $"x{item.AvailableAmount}",
                Bounds: rect,
                Enabled: item.AvailableAmount > 0,
                IsThrow: isThrow));
        }

        return new MobileBattleDrawerLayout(
            Bounds: DrawerBounds,
            Title: isThrow ? "投掷暗器" : "使用道具",
            PageIndex: drawerPageIndex,
            TotalPages: totalPages,
            Rows: rows,
            BackButton: new MobileBattleButton(MobileBattleButtonId.DrawerBack, "返", DrawerBackRect, Enabled: true),
            PrevPageButton: new MobileBattleButton(MobileBattleButtonId.DrawerPrevPage, "上页", DrawerPrevRect, Enabled: drawerPageIndex > 0),
            NextPageButton: new MobileBattleButton(MobileBattleButtonId.DrawerNextPage, "下页", DrawerNextRect, Enabled: drawerPageIndex + 1 < totalPages),
            ActiveItemTab: activeItemTab,
            UseTabButton: new MobileBattleButton(MobileBattleButtonId.ItemTabUse, "使用道具", ItemTabUseRect, Enabled: true, Active: !isThrow),
            ThrowTabButton: new MobileBattleButton(MobileBattleButtonId.ItemTabThrow, "投掷暗器", ItemTabThrowRect, Enabled: true, Active: isThrow));
    }

    private MobileBattleTargetSelectionLayout BuildTargetSelection(
        BattleDirectIntentCatalog catalog,
        IReadOnlyList<MobileBattleActorHotzone> enemyHotzones,
        IReadOnlyList<MobileBattleActorHotzone> allyHotzones,
        Func<int, string> resolveWord)
    {
        IReadOnlyList<int> validSlots = ResolveCurrentValidSlots(catalog);
        bool isAll = IsAllTarget(pendingTargetKind);
        bool targetsAlly = pendingTargetKind is BattleCommandTarget.Ally or BattleCommandTarget.AllAllies;

        if (!isAll && validSlots.Count > 0 && !validSlots.Contains(selectedTargetSlot))
            selectedTargetSlot = ResolveDefaultTargetSlot(pendingTargetKind, validSlots, catalog.PartyIndex);

        var sourceHotzones = targetsAlly ? allyHotzones : enemyHotzones;
        var builtHotzones = new List<MobileBattleActorHotzone>(sourceHotzones.Count);
        foreach (var hz in sourceHotzones)
        {
            if (!validSlots.Contains(hz.Slot))
                continue;
            bool selected = isAll || hz.Slot == selectedTargetSlot;
            builtHotzones.Add(hz with { IsValid = true, IsSelected = selected });
        }

        string label = pendingKind switch
        {
            BattleCommandKind.Attack or BattleCommandKind.AttackAll => "攻击",
            BattleCommandKind.CooperativeMagic => pendingObjectId > 0 ? resolveWord(pendingObjectId) : "合击",
            _ => pendingObjectId > 0 ? resolveWord(pendingObjectId) : "施放",
        };

        bool canConfirm = isAll || validSlots.Contains(selectedTargetSlot);
        return new MobileBattleTargetSelectionLayout(
            PendingKind: pendingKind,
            PendingObjectId: pendingObjectId,
            PendingLabel: label,
            TargetKind: pendingTargetKind,
            IsAllTargets: isAll,
            TargetsAlly: targetsAlly,
            SelectedTargetSlot: isAll ? -1 : selectedTargetSlot,
            Hotzones: builtHotzones,
            ConfirmButton: new MobileBattleButton(MobileBattleButtonId.ConfirmCast, "确认施放", ConfirmCastRect, Enabled: canConfirm, Active: canConfirm),
            CancelButton: new MobileBattleButton(MobileBattleButtonId.CancelTarget, "取消", CancelTargetRect, Enabled: true));
    }

    private IReadOnlyList<int> ResolveCurrentValidSlots(BattleDirectIntentCatalog catalog) => pendingKind switch
    {
        BattleCommandKind.Attack or BattleCommandKind.AttackAll => catalog.ValidAttackTargetSlots,
        BattleCommandKind.Magic => catalog.Magics.FirstOrDefault(m => m.MagicObjectId == pendingObjectId)?.ValidTargetSlots ?? Array.Empty<int>(),
        BattleCommandKind.CooperativeMagic => catalog.CooperativeMagic?.ValidTargetSlots ?? Array.Empty<int>(),
        BattleCommandKind.UseItem => catalog.UsableItems.FirstOrDefault(i => i.ItemObjectId == pendingObjectId)?.ValidTargetSlots ?? Array.Empty<int>(),
        BattleCommandKind.ThrowItem => catalog.ThrowableItems.FirstOrDefault(i => i.ItemObjectId == pendingObjectId)?.ValidTargetSlots ?? Array.Empty<int>(),
        _ => Array.Empty<int>(),
    };

    private static int ResolveDefaultTargetSlot(BattleCommandTarget target, IReadOnlyList<int> validSlots, int casterPartyIndex)
    {
        if (validSlots.Count == 0)
            return -1;
        if (target == BattleCommandTarget.Ally && validSlots.Contains(casterPartyIndex))
            return casterPartyIndex;
        return validSlots[0];
    }

    private static bool IsAllTarget(BattleCommandTarget target) =>
        target is BattleCommandTarget.AllEnemies or BattleCommandTarget.AllAllies or BattleCommandTarget.None;

    private static bool HitAux(IReadOnlyList<MobileBattleButton> auxButtons, MobileBattleButtonId id, int x, int y)
    {
        for (int i = 0; i < auxButtons.Count; i++)
        {
            if (auxButtons[i].Id == id && auxButtons[i].ContainsPoint(x, y))
                return true;
        }
        return false;
    }
}
