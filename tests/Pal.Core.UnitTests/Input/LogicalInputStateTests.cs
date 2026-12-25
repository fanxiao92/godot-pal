using Pal.Core.Input;
using Pal.Core.Menu;
using Xunit;

namespace Pal.Core.Tests.Input;

public sealed class LogicalInputStateTests
{
    [Fact]
    public void Multi_source_held_directions_track_mru_stack_without_cross_source_cancellation()
    {
        var input = new LogicalInputState();

        // Keyboard primary holds Right (East), then Touch finger 0 holds Up (North)
        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Right);
        Assert.Equal(LogicalDirection.East, input.CurrentDirection);

        input.Press(LogicalInputSlot.Touch(0), LogicalKey.Up);
        Assert.Equal(LogicalDirection.North, input.CurrentDirection);

        // Releasing Touch finger 0 falls back to Keyboard's held East
        input.Release(LogicalInputSlot.Touch(0), LogicalKey.Up);
        Assert.Equal(LogicalDirection.East, input.CurrentDirection);

        // Touch finger 1 also holds East; releasing Keyboard primary must NOT drop East
        input.Press(LogicalInputSlot.Touch(1), LogicalKey.Right);
        input.Release(LogicalInputSlot.KeyboardPrimary, LogicalKey.Right);
        Assert.Equal(LogicalDirection.East, input.CurrentDirection);

        // Releasing Touch finger 1 finally clears direction
        input.Release(LogicalInputSlot.Touch(1), LogicalKey.Right);
        Assert.Null(input.CurrentDirection);
    }

    [Fact]
    public void Single_touch_slot_cancel_only_releases_that_finger()
    {
        var input = new LogicalInputState();

        input.Press(LogicalInputSlot.Touch(0), LogicalKey.Left);
        input.Press(LogicalInputSlot.Touch(1), LogicalKey.Confirm);
        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Down);

        // Finger 0 gets Canceled: only finger 0 is released; finger 1 and keyboard stay held
        input.ReleaseTouchSlot(0);

        Assert.False(input.IsHeld(LogicalInputSlot.Touch(0), LogicalKey.Left));
        Assert.True(input.IsHeld(LogicalInputSlot.Touch(1), LogicalKey.Confirm));
        Assert.True(input.IsHeld(LogicalInputSlot.KeyboardPrimary, LogicalKey.Down));
        Assert.Equal(LogicalDirection.South, input.CurrentDirection);
    }

    [Fact]
    public void ReleaseSource_touch_clears_touch_holds_and_touch_edges_while_preserving_keyboard()
    {
        var input = new LogicalInputState();

        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Right);
        input.Press(LogicalInputSlot.Touch(0), LogicalKey.Up);
        input.Press(LogicalInputSlot.Touch(1), LogicalKey.Confirm);

        input.ReleaseSource(LogicalInputSource.Touch);

        Assert.Equal(LogicalDirection.East, input.CurrentDirection);
        Assert.False(input.IsHeld(LogicalKey.Up));
        Assert.False(input.IsHeld(LogicalKey.Confirm));
        Assert.False(input.HasEdge(LogicalKey.Up));
        Assert.False(input.HasEdge(LogicalKey.Confirm));
        Assert.True(input.HasEdge(LogicalKey.Right));
        Assert.True(input.AnyKeyPressed);
    }

    [Fact]
    public void ReleaseAll_clears_all_sources_held_states_and_unconsumed_edges()
    {
        var input = new LogicalInputState();

        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Down);
        input.Press(LogicalInputSlot.Touch(0), LogicalKey.Left);
        input.RecordUnmappedAnyKey();

        input.ReleaseAll();

        Assert.Null(input.CurrentDirection);
        Assert.False(input.IsHeld(LogicalKey.Down));
        Assert.False(input.IsHeld(LogicalKey.Left));
        Assert.False(input.HasAnyLogicalEdge);
        Assert.False(input.AnyKeyPressed);
        Assert.Null(input.HeldNavigation);
    }

    [Fact]
    public void ConsumeMenuAction_merges_sources_by_priority_and_clears_residual_edges()
    {
        var input = new LogicalInputState();

        // Confirm from Touch + Cancel from Keyboard in same frame: Cancel beats Confirm
        input.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Cancel);
        Assert.Equal(ExplorationMenuKey.Cancel, input.ConsumeMenuAction());
        Assert.False(input.HasAnyLogicalEdge);
        Assert.False(input.AnyKeyPressed);
        Assert.Null(input.ConsumeMenuAction());

        // Down beats Up/Left/PageUp/Cancel/Confirm
        input.Press(LogicalInputSlot.Touch(0), LogicalKey.Confirm);
        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Down);
        Assert.Equal(ExplorationMenuKey.Down, input.ConsumeMenuAction());
        Assert.False(input.HasAnyLogicalEdge);
    }

    [Theory]
    [InlineData(LogicalKey.Down, ExplorationMenuKey.Down, LogicalDirection.South)]
    [InlineData(LogicalKey.Right, ExplorationMenuKey.Right, LogicalDirection.East)]
    [InlineData(LogicalKey.Up, ExplorationMenuKey.Up, LogicalDirection.North)]
    [InlineData(LogicalKey.Left, ExplorationMenuKey.Left, LogicalDirection.West)]
    public void Exploration_distinguishes_the_winning_direction_tap_from_a_held_fallback(
        LogicalKey tap, ExplorationMenuKey action, LogicalDirection direction)
    {
        var input = new LogicalInputState();
        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Right);
        input.ClearEdges();
        input.Press(LogicalInputSlot.Touch(0), tap);
        input.Release(LogicalInputSlot.Touch(0), tap);
        input.RecordEdge(LogicalInputSource.Keyboard, LogicalKey.Cancel);
        input.RecordEdge(LogicalInputSource.Touch, LogicalKey.Confirm);
        Assert.Equal(action, input.ConsumeExplorationAction(out var pressed));
        Assert.Equal(direction, pressed);
        Assert.False(input.HasAnyLogicalEdge);
        Assert.Equal(LogicalDirection.East, input.CurrentDirection);
        input.RecordEdge(LogicalInputSource.Keyboard, LogicalKey.Cancel);
        Assert.Equal(ExplorationMenuKey.Cancel, input.ConsumeExplorationAction(out pressed));
        Assert.Null(pressed);
    }

    [Fact]
    public void ConsumeBattleAction_prioritizes_all_eight_shortcuts_in_attack_menu_and_ignores_them_in_submenus()
    {
        LogicalKey[] allShortcuts =
        [
            LogicalKey.BattleMagic,
            LogicalKey.BattleUseItem,
            LogicalKey.BattleThrowItem,
            LogicalKey.BattleCooperative,
            LogicalKey.BattleDefend,
            LogicalKey.BattleAuto,
            LogicalKey.BattleRepeat,
            LogicalKey.BattleFlee,
        ];

        var input = new LogicalInputState();
        foreach (LogicalKey shortcut in allShortcuts)
        {
            input.RecordEdge(LogicalInputSource.Keyboard, shortcut);
            Assert.Equal(shortcut, input.ConsumeBattleAction(acceptShortcuts: true));
            Assert.False(input.HasAnyLogicalEdge);
        }

        // Key.A presses Left + BattleAuto simultaneously: AttackMenu picks BattleAuto, sub-menu picks Left
        input.Press(LogicalInputSlot.KeyboardAlternate, LogicalKey.Left);
        input.RecordEdge(LogicalInputSource.Keyboard, LogicalKey.BattleAuto);
        Assert.Equal(LogicalKey.BattleAuto, input.ConsumeBattleAction(acceptShortcuts: true));
        Assert.False(input.HasAnyLogicalEdge);

        input.Release(LogicalInputSlot.KeyboardAlternate, LogicalKey.Left);
        input.Press(LogicalInputSlot.KeyboardAlternate, LogicalKey.Left);
        input.RecordEdge(LogicalInputSource.Keyboard, LogicalKey.BattleAuto);
        Assert.Equal(LogicalKey.Left, input.ConsumeBattleAction(acceptShortcuts: false));
        Assert.False(input.HasAnyLogicalEdge);
    }

    [Fact]
    public void Repeat_and_duplicate_presses_do_not_generate_edges_or_any_key()
    {
        var input = new LogicalInputState();

        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Confirm, repeat: true);
        Assert.False(input.HasEdge(LogicalKey.Confirm));
        Assert.False(input.AnyKeyPressed);

        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Confirm);
        Assert.True(input.ConsumeAnyKey());
        Assert.False(input.AnyKeyPressed);

        // Pressing again while still held on same slot does not re-trigger edge
        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Confirm);
        Assert.False(input.HasEdge(LogicalKey.Confirm));
        Assert.False(input.AnyKeyPressed);

        // Unmapped non-modifier key sets AnyKeyPressed without setting logical edges
        input.RecordUnmappedAnyKey();
        Assert.False(input.HasAnyLogicalEdge);
        Assert.True(input.AnyKeyPressed);
        Assert.True(input.ConsumeAnyKey());
        Assert.False(input.AnyKeyPressed);
    }

    [Fact]
    public void SetSlotDirection_switches_joystick_sectors_cleanly_without_disturbing_keyboard()
    {
        var input = new LogicalInputState();
        var joystick = LogicalInputSlot.Touch(0);

        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Down);
        input.SetSlotDirection(joystick, LogicalDirection.East);
        Assert.Equal(LogicalDirection.East, input.CurrentDirection);

        input.SetSlotDirection(joystick, LogicalDirection.North);
        Assert.Equal(LogicalDirection.North, input.CurrentDirection);
        Assert.False(input.IsHeld(joystick, LogicalKey.Right));
        Assert.True(input.IsHeld(joystick, LogicalKey.Up));

        input.SetSlotDirection(joystick, null);
        Assert.Equal(LogicalDirection.South, input.CurrentDirection);
    }

    [Fact]
    public void ClearHeldDirections_drops_walk_holds_without_clearing_unconsumed_edges()
    {
        var input = new LogicalInputState();

        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Right);
        input.Press(LogicalInputSlot.Touch(0), LogicalKey.Down);
        input.RecordEdge(LogicalInputSource.Keyboard, LogicalKey.Cancel);

        input.ClearHeldDirections();

        Assert.Null(input.CurrentDirection);
        Assert.False(input.IsHeld(LogicalKey.Right));
        Assert.False(input.IsHeld(LogicalKey.Down));
        Assert.True(input.HasEdge(LogicalKey.Cancel));
    }

    [Fact]
    public void Navigation_repeat_extension_point_fires_only_when_polled_after_delay_and_interval()
    {
        var input = new LogicalInputState();

        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Down);
        Assert.Equal(LogicalKey.Down, input.HeldNavigation);

        // First poll arms initial delay
        Assert.False(input.TryPollNavigationRepeat(1000, 200, 75, out _));
        Assert.False(input.TryPollNavigationRepeat(1199, 200, 75, out _));

        // Fires at initialDelayMs
        Assert.True(input.TryPollNavigationRepeat(1200, 200, 75, out LogicalKey first));
        Assert.Equal(LogicalKey.Down, first);

        // Next fires after repeatIntervalMs
        Assert.False(input.TryPollNavigationRepeat(1274, 200, 75, out _));
        Assert.True(input.TryPollNavigationRepeat(1275, 200, 75, out LogicalKey second));
        Assert.Equal(LogicalKey.Down, second);

        // Clearing held navigation stops repeat
        input.ClearHeldNavigation();
        Assert.Null(input.HeldNavigation);
        Assert.False(input.TryPollNavigationRepeat(2000, 200, 75, out _));
    }
}

