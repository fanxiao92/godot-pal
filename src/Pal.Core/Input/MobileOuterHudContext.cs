using Pal.Core.Events;
using Pal.Core.Settings;

namespace Pal.Core.Input;

/// <summary>Contextual pure-graphic HD icon shown in <see cref="MobileViewportLayoutResult.ContextActionSlot"/> below ⚙ (#709).</summary>
public enum MobileContextActionKind
{
    /// <summary>No context icon displayed (e.g. plain dialogue without RNG cutscene, normal battle turn, title main menu, or hidden HUD).</summary>
    None = 0,

    /// <summary>Scroll/Bag icon (📜) shown during exploration to open the original game system menu.</summary>
    SystemMenu = 1,

    /// <summary>Return arrow icon (↩) shown during original system menu, shop, confirm dialog, title load slots, or load failure.</summary>
    Back = 2,

    /// <summary>Skip icon (⏭) shown only during truly skippable cutscenes, RNG animations, intro, ending, or waitForAnyKey.</summary>
    Skip = 3,
}

/// <summary>Resolved right safe-area outer HUD context state (#709).</summary>
public readonly record struct MobileOuterHudContextState(
    MobileContextActionKind ContextAction,
    ExplorationInteractKind? InteractKind);

/// <summary>Engine-agnostic game phase snapshot fed into <see cref="MobileOuterHudContextResolver"/>.</summary>
public readonly record struct MobileOuterHudPhaseInput
{
    public TouchHudVisibility HudVisibility { get; init; }
    public bool IsLoadFailureTerminal { get; init; }
    public bool IsTitleMenuActive { get; init; }
    public bool IsTitleSkippable { get; init; }
    public bool IsTitleLoadSlotSelect { get; init; }
    public bool IsWorldEndingActive { get; init; }
    public bool IsShopOpen { get; init; }
    public bool IsConfirmDialogActive { get; init; }
    public bool IsWorldRngPlaying { get; init; }
    public bool IsWaitingForWorldAnyKey { get; init; }
    public bool IsBattleSkippableDirectTouch { get; init; }
    public bool IsDialogueActive { get; init; }
    public bool IsMenuInteractive { get; init; }
    public bool IsPureExploration { get; init; }
    public ExplorationInteractKind? SearchTargetInteractKind { get; init; }
}

/// <summary>
/// Pure .NET context visibility matrix for Android right safe-area pure-graphic HD icons (#709).
/// Single source of truth ensuring plain dialogue never displays a redundant skip icon while
/// exploration, menus, shops, confirm dialogs, and truly skippable cutscenes display exact icons.
/// </summary>
public static class MobileOuterHudContextResolver
{
    public static MobileOuterHudContextState Resolve(in MobileOuterHudPhaseInput input)
    {
        if (input.HudVisibility == TouchHudVisibility.Hidden)
            return new MobileOuterHudContextState(MobileContextActionKind.None, null);

        if (input.IsLoadFailureTerminal)
            return new MobileOuterHudContextState(MobileContextActionKind.Back, null);

        if (input.IsTitleMenuActive)
        {
            if (input.IsTitleSkippable)
                return new MobileOuterHudContextState(MobileContextActionKind.Skip, null);
            if (input.IsTitleLoadSlotSelect)
                return new MobileOuterHudContextState(MobileContextActionKind.Back, null);
            return new MobileOuterHudContextState(MobileContextActionKind.None, null);
        }

        if (input.IsWorldEndingActive)
            return new MobileOuterHudContextState(MobileContextActionKind.Skip, null);

        if (input.IsShopOpen || input.IsConfirmDialogActive)
            return new MobileOuterHudContextState(MobileContextActionKind.Back, null);

        if (input.IsWorldRngPlaying || input.IsWaitingForWorldAnyKey || input.IsBattleSkippableDirectTouch)
            return new MobileOuterHudContextState(MobileContextActionKind.Skip, null);

        // Plain dialogue (without overlaid skippable RNG cutscene): NO skip button, NO menu icon, NO interact icon.
        if (input.IsDialogueActive)
            return new MobileOuterHudContextState(MobileContextActionKind.None, null);

        if (input.IsMenuInteractive)
            return new MobileOuterHudContextState(MobileContextActionKind.Back, null);

        if (input.IsPureExploration)
            return new MobileOuterHudContextState(MobileContextActionKind.SystemMenu, input.SearchTargetInteractKind);

        return new MobileOuterHudContextState(MobileContextActionKind.None, null);
    }
}
