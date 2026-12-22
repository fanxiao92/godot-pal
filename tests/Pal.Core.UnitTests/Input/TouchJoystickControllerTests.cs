using Pal.Core.Input;
using Xunit;

namespace Pal.Core.UnitTests.Input;

public sealed class TouchJoystickControllerTests
{
    [Fact]
    public void Initial_state_rests_at_default_bottom_left_center_with_no_direction()
    {
        var joystick = new TouchJoystickController();

        Assert.False(joystick.IsActive);
        Assert.Null(joystick.ActiveFingerIndex);
        Assert.Equal(TouchJoystickController.DefaultCenterX, joystick.CenterX);
        Assert.Equal(TouchJoystickController.DefaultCenterY, joystick.CenterY);
        Assert.Equal(TouchJoystickController.DefaultCenterX, joystick.KnobX);
        Assert.Equal(TouchJoystickController.DefaultCenterY, joystick.KnobY);
        Assert.Null(joystick.CurrentDirection);
    }

    [Fact]
    public void Touch_down_in_bottom_left_zone_relocates_center_and_ignores_outside_zone()
    {
        var input = new LogicalInputState();
        var joystick = new TouchJoystickController();

        // Outside the 110x95 bottom-left zone (x > 110 or y < 105)
        Assert.False(joystick.HandleTouchDown(0, 150f, 150f, input));
        Assert.False(joystick.HandleTouchDown(0, 50f, 80f, input));
        Assert.False(joystick.IsActive);

        // Inside the bottom-left zone: center relocates to touch point
        Assert.True(joystick.HandleTouchDown(0, 64f, 148f, input));
        Assert.True(joystick.IsActive);
        Assert.Equal(0, joystick.ActiveFingerIndex);
        Assert.Equal(64f, joystick.CenterX);
        Assert.Equal(148f, joystick.CenterY);
        Assert.Equal(64f, joystick.KnobX);
        Assert.Equal(148f, joystick.KnobY);
        Assert.Null(joystick.CurrentDirection);
        Assert.Null(input.CurrentDirection);

        // Second finger while already active is not captured by joystick
        Assert.False(joystick.HandleTouchDown(1, 40f, 160f, input));
        Assert.Equal(0, joystick.ActiveFingerIndex);
    }

    [Fact]
    public void Deadzone_of_6px_suppresses_direction_and_continuous_drag_switches_four_ways_without_stickiness()
    {
        var input = new LogicalInputState();
        var joystick = new TouchJoystickController();
        Assert.True(joystick.HandleTouchDown(0, 50f, 150f, input));

        // Inside 6px deadzone (distance 5.0 < 6.0)
        Assert.True(joystick.HandleTouchDrag(0, 55f, 150f, input));
        Assert.Null(joystick.CurrentDirection);
        Assert.Null(input.CurrentDirection);

        // Drag right beyond deadzone -> East, knob clamped to OuterRadius (22px)
        Assert.True(joystick.HandleTouchDrag(0, 90f, 150f, input));
        Assert.Equal(LogicalDirection.East, joystick.CurrentDirection);
        Assert.Equal(LogicalDirection.East, input.CurrentDirection);
        Assert.Equal(50f + TouchJoystickController.OuterRadius, joystick.KnobX, precision: 3);
        Assert.Equal(150f, joystick.KnobY, precision: 3);

        // Continuous slide to North (dy = -15, dx = 2) -> seamlessly switches without release
        Assert.True(joystick.HandleTouchDrag(0, 52f, 135f, input));
        Assert.Equal(LogicalDirection.North, joystick.CurrentDirection);
        Assert.Equal(LogicalDirection.North, input.CurrentDirection);
        Assert.False(input.IsHeld(LogicalInputSlot.Touch(0), LogicalKey.Right));
        Assert.True(input.IsHeld(LogicalInputSlot.Touch(0), LogicalKey.Up));

        // Continuous slide to West -> seamlessly switches
        Assert.True(joystick.HandleTouchDrag(0, 32f, 148f, input));
        Assert.Equal(LogicalDirection.West, joystick.CurrentDirection);
        Assert.Equal(LogicalDirection.West, input.CurrentDirection);

        // Continuous slide to South -> seamlessly switches
        Assert.True(joystick.HandleTouchDrag(0, 51f, 170f, input));
        Assert.Equal(LogicalDirection.South, joystick.CurrentDirection);
        Assert.Equal(LogicalDirection.South, input.CurrentDirection);

        // Slide back inside deadzone -> direction clears to null while finger remains active
        Assert.True(joystick.HandleTouchDrag(0, 52f, 152f, input));
        Assert.True(joystick.IsActive);
        Assert.Null(joystick.CurrentDirection);
        Assert.Null(input.CurrentDirection);
    }

    [Fact]
    public void Release_springs_back_to_default_center_and_clears_slot()
    {
        var input = new LogicalInputState();
        var joystick = new TouchJoystickController();
        joystick.HandleTouchDown(2, 70f, 140f, input);
        joystick.HandleTouchDrag(2, 90f, 140f, input);
        Assert.Equal(LogicalDirection.East, input.CurrentDirection);

        // Releasing a different finger does not affect joystick
        Assert.False(joystick.HandleTouchUp(1, input));
        Assert.True(joystick.IsActive);

        // Releasing owning finger springs back and clears LogicalInputState slot
        Assert.True(joystick.HandleTouchUp(2, input));
        Assert.False(joystick.IsActive);
        Assert.Null(joystick.ActiveFingerIndex);
        Assert.Equal(TouchJoystickController.DefaultCenterX, joystick.CenterX);
        Assert.Equal(TouchJoystickController.DefaultCenterY, joystick.CenterY);
        Assert.Equal(TouchJoystickController.DefaultCenterX, joystick.KnobX);
        Assert.Equal(TouchJoystickController.DefaultCenterY, joystick.KnobY);
        Assert.Null(joystick.CurrentDirection);
        Assert.Null(input.CurrentDirection);
    }

    [Fact]
    public void Single_finger_canceled_releases_only_that_finger_without_disturbing_other_slots()
    {
        var input = new LogicalInputState();
        var joystick = new TouchJoystickController();

        // Finger 0 holds joystick East; finger 1 holds Confirm; keyboard holds North
        joystick.HandleTouchDown(0, 50f, 150f, input);
        joystick.HandleTouchDrag(0, 75f, 150f, input);
        input.Press(LogicalInputSlot.Touch(1), LogicalKey.Confirm);
        input.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.Up);

        // Cancel finger 0 -> joystick resets & East released, finger 1 and keyboard Up untouched
        Assert.True(joystick.HandleTouchCanceled(0, input));
        Assert.False(joystick.IsActive);
        Assert.False(input.IsHeld(LogicalInputSlot.Touch(0), LogicalKey.Right));
        Assert.True(input.IsHeld(LogicalInputSlot.Touch(1), LogicalKey.Confirm));
        Assert.True(input.IsHeld(LogicalInputSlot.KeyboardPrimary, LogicalKey.Up));
        Assert.Equal(LogicalDirection.North, input.CurrentDirection);
    }
}
