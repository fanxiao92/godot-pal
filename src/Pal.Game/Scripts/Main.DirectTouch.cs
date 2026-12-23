using System;
using Godot;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Core.Settings;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Mobile;

namespace Pal.Game;

/// <summary>Android direct-touch interaction pipeline (#665, #709) for dialogue, cutscenes, title screen,
/// confirm dialogs, exploration system menu, and shop. Strictly inactive on Desktop.</summary>
public partial class Main
{
    private MobileDirectTouchOverlay? mobileDirectTouchOverlay;
    private (int FingerIndex, Vector2 Position)? pendingDirectTouchTap;
    private MobileContextActionKind? pendingOuterContextAction;
    private bool? pendingDirectConfirmDecision;

    /// <summary>Active Android direct-touch overlay (null on Desktop).</summary>
    public MobileDirectTouchOverlay? MobileDirectTouchOverlay => mobileDirectTouchOverlay;

    private void InitializeMobileDirectTouchOverlay()
    {
        if (!IsMobilePlatform || worldUiLutContext is null)
            return;

        var overlay = new MobileDirectTouchOverlay(worldUiLutContext);
        overlay.BindFont(dynamicFont);
        overlay.SetOpacityPercent(desktopSettings.Mobile.TouchHudOpacity);
        AddGameCanvasChild(overlay);
        mobileDirectTouchOverlay = overlay;
    }

    private void FreeMobileDirectTouchOverlay()
    {
        ClearPendingDirectTouchActions();
        pendingDirectConfirmDecision = null;
        if (mobileDirectTouchOverlay is not null && GodotObject.IsInstanceValid(mobileDirectTouchOverlay))
        {
            mobileDirectTouchOverlay.GetParent()?.RemoveChild(mobileDirectTouchOverlay);
            mobileDirectTouchOverlay.Free();
        }
        mobileDirectTouchOverlay = null;
    }

    private void ClearPendingDirectTouchActions()
    {
        pendingDirectTouchTap = null;
        pendingOuterContextAction = null;
    }

    private void OnMobileOuterContextActionTriggered(MobileContextActionKind kind)
    {
        if (!IsMobilePlatform || IsSimulationHardPaused)
            return;

        if (kind is MobileContextActionKind.Back or MobileContextActionKind.Skip)
            pendingOuterContextAction = kind;
    }

    private bool ConsumePendingOuterContextAction(MobileContextActionKind expected)
    {
        if (pendingOuterContextAction != expected)
            return false;

        pendingOuterContextAction = null;
        return true;
    }

    private bool ConsumePendingDirectTouchOrSkip() =>
        ConsumePendingOuterContextAction(MobileContextActionKind.Skip)
        || ConsumePendingDirectTouchTap() is not null;

    private bool HandleMobileDirectTouchEvent(InputEvent @event, bool insideGameRect)
    {
        if (!IsMobilePlatform)
            return false;

        if (@event is InputEventScreenTouch { Canceled: true } canceled)
        {
            if (pendingDirectTouchTap is { } queued && queued.FingerIndex == canceled.Index)
                pendingDirectTouchTap = null;
            if (IsDirectTouchModalActive())
            {
                logicalInput.ReleaseTouchSlot(canceled.Index);
                return true;
            }
            return false;
        }

        if (@event is not InputEventScreenTouch { Pressed: true, Canceled: false } press)
            return false;

        if (!IsDirectTouchModalActive())
            return false;

        // Letterbox / pillarbox out-of-bounds blocking (#705, #709): tapping black bars outside GameRect
        // must never penetrate to dialogue advance, confirm boxes, menus, or shop rows.
        if (!insideGameRect)
        {
            GetViewport().SetInputAsHandled();
            return true;
        }

        pendingDirectTouchTap = (press.Index, press.Position);
        GetViewport().SetInputAsHandled();
        return true;
    }

    private bool IsBattleDirectTouchInteractive() =>
        WorldBattleActive && (
            WorldBattleMode == StoryBattlePresentation.Settlement
            || (WorldBattleMode == StoryBattlePresentation.HookDialogue && worldBattleCursor is { } cursor && (
                cursor.ChoicePending
                || cursor.Display is not null
                || cursor.Transition is { Kind: "waitForAnyKey" or "showCollectedItem" }
                || cursor.Transition?.RngPlayback is not null)));

    private bool IsBattleSkippableDirectTouch() =>
        WorldBattleActive && (
            WorldBattleMode == StoryBattlePresentation.Settlement
            || (WorldBattleMode == StoryBattlePresentation.HookDialogue && worldBattleCursor is { } cursor && (
                cursor.Transition is { Kind: "waitForAnyKey" or "showCollectedItem" }
                || cursor.Transition?.RngPlayback is not null)));

    private bool IsDirectTouchModalActive() =>
        WorldLoadFailureTerminal
        || worldTitleMenu is { Phase: not TitleMenuPhase.Playing }
        || WorldEndingActive
        || WorldEndingStopped
        || IsShopOpen
        || WorldConfirmDialogActive
        || Display is { IsActive: true }
        || IsWorldRngPlaying
        || IsWaitingForWorldAnyKey()
        || IsBattleDirectTouchInteractive()
        || IsMenuInteractive;

    private Vector2? ConsumePendingDirectTouchTap()
    {
        if (pendingDirectTouchTap is not { } tap)
            return null;
        pendingDirectTouchTap = null;
        return tap.Position;
    }

    private void ApplyDirectTouchToLoadFailure()
    {
        if (!IsMobilePlatform || !WorldLoadFailureTerminal)
            return;
        if (ConsumePendingOuterContextAction(MobileContextActionKind.Back) || ConsumePendingDirectTouchTap() is not null)
            logicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Cancel);
    }

    private void ApplyDirectTouchToTitleMenu(PalTitleMenuController title)
    {
        if (!IsMobilePlatform)
            return;

        if (title.IsPlayingVideo || title.Phase is TitleMenuPhase.IntroLogo or TitleMenuPhase.IntroTitleSplash or TitleMenuPhase.NewGameIntro)
        {
            if (ConsumePendingDirectTouchOrSkip())
                logicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
            return;
        }

        if (title.Phase == TitleMenuPhase.LoadSlotSelect && ConsumePendingOuterContextAction(MobileContextActionKind.Back))
        {
            title.PressCancel();
            return;
        }

        if (ConsumePendingDirectTouchTap() is not { } point)
            return;

        if (title.Phase == TitleMenuPhase.MainMenu && worldTitleMenuOverlay is not null)
        {
            if (worldTitleMenuOverlay.TryHitTestMainOption(point, out TitleMenuOption option))
                _ = title.SelectAndConfirmMainOption(option);
            return;
        }

        if (title.Phase == TitleMenuPhase.LoadSlotSelect && worldTitleMenuOverlay is not null)
        {
            if (worldTitleMenuOverlay.TryHitTestLoadSlot(point, out int slot))
                _ = title.SelectAndConfirmLoadSlot(slot);
        }
    }

    private void ApplyDirectTouchToEnding()
    {
        if (!IsMobilePlatform || !ConsumePendingDirectTouchOrSkip())
            return;
        logicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
    }

    private void ApplyDirectTouchToShop()
    {
        if (!IsMobilePlatform || shop is not { Mode: not ExplorationShopMode.Closed })
            return;

        if (ConsumePendingOuterContextAction(MobileContextActionKind.Back))
        {
            shop.Press(ExplorationMenuKey.Cancel);
            return;
        }

        if (ConsumePendingDirectTouchTap() is not { } point)
            return;

        if (shop.Mode is ExplorationShopMode.BuyConfirm or ExplorationShopMode.SellConfirm)
        {
            if (shopView is not null)
            {
                var pt = new Vector2I((int)point.X, (int)point.Y);
                if (shopView.ConfirmYesRect.HasPoint(pt))
                {
                    _ = shop.ConfirmTransaction(confirm: true);
                    return;
                }
                if (shopView.ConfirmNoRect.HasPoint(pt))
                {
                    _ = shop.ConfirmTransaction(confirm: false);
                    return;
                }
            }
            return;
        }

        if (mobileDirectTouchOverlay?.HitTestShopBuyTab(point) == true)
        {
            _ = shop.SwitchToBuy();
            return;
        }

        if (mobileDirectTouchOverlay?.HitTestShopSellTab(point) == true)
        {
            _ = shop.SwitchToSell();
            return;
        }

        if (mobileDirectTouchOverlay?.HitTestPagePrev(point) == true)
        {
            if (shop.Mode == ExplorationShopMode.SellList)
                shop.Press(ExplorationMenuKey.PageUp);
            else if (shop.Mode == ExplorationShopMode.BuyList)
                _ = shop.SelectBuyItem(Math.Max(0, shop.SelectedBuyItem - 9), confirm: false);
            return;
        }

        if (mobileDirectTouchOverlay?.HitTestPageNext(point) == true)
        {
            if (shop.Mode == ExplorationShopMode.SellList)
                shop.Press(ExplorationMenuKey.PageDown);
            else if (shop.Mode == ExplorationShopMode.BuyList)
            {
                int count = shop.BuyRowsView().Count;
                if (count > 0)
                    _ = shop.SelectBuyItem(Math.Min(count - 1, shop.SelectedBuyItem + 9), confirm: false);
            }
            return;
        }

        if (shopView is not null && shopView.TryHitTestVisibleRow(point, out int rowIndex))
        {
            if (shop.Mode == ExplorationShopMode.BuyList)
                _ = shop.SelectBuyItem(rowIndex, confirm: true);
            else if (shop.Mode == ExplorationShopMode.SellList)
                _ = shop.SelectSellItem(rowIndex, confirm: true);
        }
    }

    private void ApplyDirectTouchToDialogueOrCutscene()
    {
        if (!IsMobilePlatform)
            return;

        if (WorldConfirmDialogActive)
        {
            if (ConsumePendingOuterContextAction(MobileContextActionKind.Back))
            {
                WorldConfirmSelectionIsYes = false;
                pendingDirectConfirmDecision = false;
                return;
            }

            if (ConsumePendingDirectTouchTap() is not { } point)
                return;

            if (worldConfirmDialogView is not null)
            {
                var pt = new Vector2I((int)point.X, (int)point.Y);
                if (worldConfirmDialogView.YesButtonRect.HasPoint(pt))
                {
                    WorldConfirmSelectionIsYes = true;
                    pendingDirectConfirmDecision = true;
                    return;
                }
                if (worldConfirmDialogView.NoButtonRect.HasPoint(pt))
                {
                    WorldConfirmSelectionIsYes = false;
                    pendingDirectConfirmDecision = false;
                    return;
                }
            }
            return;
        }

        if (IsWorldRngPlaying || IsWaitingForWorldAnyKey())
        {
            if (ConsumePendingDirectTouchOrSkip())
                logicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
            return;
        }

        // Plain dialogue (no overlaid skippable cutscene): tap inside 320x200 game canvas advances dialogue;
        // no skip icon is shown and black-bar taps are blocked before reaching pendingDirectTouchTap.
        if (Display is { IsActive: true })
        {
            if (ConsumePendingDirectTouchTap() is not null)
                logicalInput.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
        }
    }

    private bool ApplyDirectTouchToMenu()
    {
        if (!IsMobilePlatform || menu is null || !IsMenuInteractive)
            return false;
        if (menu.PendingSave is not null || menu.PendingLoad is not null)
            return false;

        if (ConsumePendingOuterContextAction(MobileContextActionKind.Back))
        {
            menu.Press(ExplorationMenuKey.Cancel);
            return true;
        }

        if (ConsumePendingDirectTouchTap() is not { } point)
            return false;

        if (menu.Mode == ExplorationMenuMode.Status)
        {
            menu.Press(ExplorationMenuKey.Right);
            return true;
        }

        if (menu.Mode is ExplorationMenuMode.Items or ExplorationMenuMode.EquipItems or ExplorationMenuMode.MagicList)
        {
            if (mobileDirectTouchOverlay?.HitTestPagePrev(point) == true)
            {
                menu.Press(ExplorationMenuKey.PageUp);
                return true;
            }
            if (mobileDirectTouchOverlay?.HitTestPageNext(point) == true)
            {
                menu.Press(ExplorationMenuKey.PageDown);
                return true;
            }
        }

        if (menuView is null || !menuView.TryHitTestInteractiveItem(point, out int index))
            return false;

        return menu.Mode switch
        {
            ExplorationMenuMode.MainMenu => menu.SelectMainEntry(index, confirm: true),
            ExplorationMenuMode.Items => menu.SelectItem(index, confirm: true),
            ExplorationMenuMode.ItemTargets => menu.SelectItemTarget(index, confirm: true),
            ExplorationMenuMode.EquipItems => menu.SelectEquipItem(index, confirm: true),
            ExplorationMenuMode.EquipRoles => menu.SelectEquipRole(index, confirm: true),
            ExplorationMenuMode.MagicCasters => menu.SelectMagicCaster(index, confirm: true),
            ExplorationMenuMode.MagicList => menu.SelectMagic(index, confirm: true),
            ExplorationMenuMode.MagicTargets => menu.SelectMagicTarget(index, confirm: true),
            ExplorationMenuMode.SystemItems => menu.SelectSystemItem(index, confirm: true),
            ExplorationMenuMode.SystemMenu => menu.SelectSaveSlot(index, confirm: true),
            _ => false,
        };
    }

    private void SyncMobileOuterHudContext()
    {
        if (mobileOuterHud is null || !GodotObject.IsInstanceValid(mobileOuterHud))
            return;

        bool pureExploration = IsPureExplorationMode();
        ExplorationInteractKind? searchInteractKind = pureExploration
            ? dynamicSession?.PeekSearchTarget()?.InteractKind
            : null;

        bool titleActive = worldTitleMenu is { Phase: not TitleMenuPhase.Playing };
        bool titleSkippable = titleActive && worldTitleMenu is { } title && (
            title.IsPlayingVideo
            || title.Phase is TitleMenuPhase.IntroLogo or TitleMenuPhase.IntroTitleSplash or TitleMenuPhase.NewGameIntro);
        bool titleLoadSlotSelect = titleActive && worldTitleMenu is { Phase: TitleMenuPhase.LoadSlotSelect };

        var resolved = MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
        {
            HudVisibility = desktopSettings.Mobile.TouchHudVisibility,
            IsLoadFailureTerminal = WorldLoadFailureTerminal,
            IsTitleMenuActive = titleActive,
            IsTitleSkippable = titleSkippable,
            IsTitleLoadSlotSelect = titleLoadSlotSelect,
            IsWorldEndingActive = WorldEndingActive,
            IsShopOpen = IsShopOpen,
            IsConfirmDialogActive = WorldConfirmDialogActive,
            IsWorldRngPlaying = IsWorldRngPlaying,
            IsWaitingForWorldAnyKey = IsWaitingForWorldAnyKey(),
            IsBattleSkippableDirectTouch = IsBattleSkippableDirectTouch(),
            IsDialogueActive = Display is { IsActive: true },
            IsMenuInteractive = IsMenuInteractive,
            IsPureExploration = pureExploration,
            SearchTargetInteractKind = searchInteractKind,
        });

        mobileOuterHud.SyncContext(resolved);
    }

    private void SyncMobileDirectTouchOverlay()
    {
        SyncMobileOuterHudContext();

        if (mobileDirectTouchOverlay is null || !GodotObject.IsInstanceValid(mobileDirectTouchOverlay))
            return;

        if (desktopSettings.Mobile.TouchHudVisibility == TouchHudVisibility.Hidden)
        {
            mobileDirectTouchOverlay.HideOverlay();
            return;
        }

        mobileDirectTouchOverlay.SetOpacityPercent(desktopSettings.Mobile.TouchHudOpacity);

        bool english = string.Equals(SelectedLanguage, "en", StringComparison.OrdinalIgnoreCase);
        string pgPrevLabel = english ? "PG-" : "上页";
        string pgNextLabel = english ? "PG+" : "下页";
        string buyLabel = english ? "BUY" : "买";
        string sellLabel = english ? "SELL" : "卖";

        if (IsShopOpen && shop is not null)
        {
            bool inList = shop.Mode is ExplorationShopMode.BuyList or ExplorationShopMode.SellList;
            bool showPages = inList && (shopView?.LastTotalRowCount ?? 0) > 9;
            mobileDirectTouchOverlay.Present(
                showPageButtons: showPages,
                pagePrevLabel: pgPrevLabel,
                pageNextLabel: pgNextLabel,
                showShopTabs: inList,
                shopBuyActive: shop.Mode == ExplorationShopMode.BuyList,
                shopBuyEnabled: shop.CanSwitchToBuy,
                shopBuyLabel: buyLabel,
                shopSellLabel: sellLabel);
            return;
        }

        if (IsMenuInteractive && menu is not null)
        {
            bool showPages = menu.Mode switch
            {
                ExplorationMenuMode.Items or ExplorationMenuMode.EquipItems =>
                    (menuView?.LastTotalItemCount ?? 0) > ExplorationMenuSession.GridColumns * ExplorationMenuSession.ItemRowsPerPage,
                ExplorationMenuMode.MagicList =>
                    (menuView?.LastTotalItemCount ?? 0) > ExplorationMenuSession.GridColumns * ExplorationMenuSession.MagicRowsPerPage,
                _ => false,
            };
            mobileDirectTouchOverlay.Present(
                showPageButtons: showPages,
                pagePrevLabel: pgPrevLabel,
                pageNextLabel: pgNextLabel);
            return;
        }

        mobileDirectTouchOverlay.HideOverlay();
    }
}
