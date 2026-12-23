using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Settings;
using Xunit;

namespace Pal.Core.UnitTests.Input;

public sealed class MobileOuterHudContextTests
{
    [Fact]
    public void Exploration_idle_shows_system_menu_and_hides_interact()
    {
        var state = MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
        {
            HudVisibility = TouchHudVisibility.Auto,
            IsPureExploration = true,
            SearchTargetInteractKind = null,
        });

        Assert.Equal(MobileContextActionKind.SystemMenu, state.ContextAction);
        Assert.Null(state.InteractKind);
    }

    [Theory]
    [InlineData(ExplorationInteractKind.Talk)]
    [InlineData(ExplorationInteractKind.Open)]
    [InlineData(ExplorationInteractKind.Investigate)]
    public void Exploration_near_searchable_target_shows_system_menu_and_matching_interact_icon(
        ExplorationInteractKind kind)
    {
        var state = MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
        {
            HudVisibility = TouchHudVisibility.Auto,
            IsPureExploration = true,
            SearchTargetInteractKind = kind,
        });

        Assert.Equal(MobileContextActionKind.SystemMenu, state.ContextAction);
        Assert.Equal(kind, state.InteractKind);
    }

    [Fact]
    public void Plain_dialogue_without_skippable_cutscene_shows_no_skip_no_menu_and_no_interact()
    {
        var state = MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
        {
            HudVisibility = TouchHudVisibility.Auto,
            IsDialogueActive = true,
            IsWorldRngPlaying = false,
            IsPureExploration = false,
            SearchTargetInteractKind = ExplorationInteractKind.Talk,
        });

        Assert.Equal(MobileContextActionKind.None, state.ContextAction);
        Assert.Null(state.InteractKind);
    }

    [Fact]
    public void Dialogue_overlaid_with_world_rng_cutscene_shows_skip()
    {
        var state = MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
        {
            HudVisibility = TouchHudVisibility.Auto,
            IsDialogueActive = true,
            IsWorldRngPlaying = true,
        });

        Assert.Equal(MobileContextActionKind.Skip, state.ContextAction);
        Assert.Null(state.InteractKind);
    }

    [Fact]
    public void Skippable_cutscenes_intro_ending_and_waitForAnyKey_show_skip()
    {
        Assert.Equal(
            MobileContextActionKind.Skip,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsTitleMenuActive = true,
                IsTitleSkippable = true,
            }).ContextAction);

        Assert.Equal(
            MobileContextActionKind.Skip,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsWorldEndingActive = true,
            }).ContextAction);

        Assert.Equal(
            MobileContextActionKind.Skip,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsWaitingForWorldAnyKey = true,
            }).ContextAction);

        Assert.Equal(
            MobileContextActionKind.Skip,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsBattleSkippableDirectTouch = true,
            }).ContextAction);
    }

    [Fact]
    public void System_menu_shop_confirm_dialog_title_load_slot_and_load_failure_show_back()
    {
        Assert.Equal(
            MobileContextActionKind.Back,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsMenuInteractive = true,
            }).ContextAction);

        Assert.Equal(
            MobileContextActionKind.Back,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsShopOpen = true,
            }).ContextAction);

        Assert.Equal(
            MobileContextActionKind.Back,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsConfirmDialogActive = true,
                IsDialogueActive = true,
            }).ContextAction);

        Assert.Equal(
            MobileContextActionKind.Back,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsTitleMenuActive = true,
                IsTitleLoadSlotSelect = true,
            }).ContextAction);

        Assert.Equal(
            MobileContextActionKind.Back,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsLoadFailureTerminal = true,
            }).ContextAction);
    }

    [Fact]
    public void Title_main_menu_and_normal_battle_turn_show_no_context_icon()
    {
        Assert.Equal(
            MobileContextActionKind.None,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
                IsTitleMenuActive = true,
            }).ContextAction);

        Assert.Equal(
            MobileContextActionKind.None,
            MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
            {
                HudVisibility = TouchHudVisibility.Auto,
            }).ContextAction);
    }

    [Fact]
    public void Hidden_touch_hud_visibility_suppresses_context_and_interact_icons()
    {
        var exploration = MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
        {
            HudVisibility = TouchHudVisibility.Hidden,
            IsPureExploration = true,
            SearchTargetInteractKind = ExplorationInteractKind.Open,
        });

        Assert.Equal(MobileContextActionKind.None, exploration.ContextAction);
        Assert.Null(exploration.InteractKind);

        var menu = MobileOuterHudContextResolver.Resolve(new MobileOuterHudPhaseInput
        {
            HudVisibility = TouchHudVisibility.Hidden,
            IsMenuInteractive = true,
        });

        Assert.Equal(MobileContextActionKind.None, menu.ContextAction);
    }
}
