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

    [Fact]
    public void Configurable_safe_area_region_supports_semi_floating_landing_clamping_and_snapback()
    {
        var layout = MobileViewportLayout.Compute(
            screenWidth: 2340,
            screenHeight: 1080,
            safeArea: new MobileSafeArea(120, 0, 2220, 1080),
            scaleMode: Pal.Core.Settings.MobileScaleMode.Fractional);
        MobileJoystickRegion region = layout.LeftJoystick;

        var input = new LogicalInputState();
        var joystick = new TouchJoystickController(region);

        Assert.Equal(region.DefaultCenter.X, joystick.CenterX, precision: 3);
        Assert.Equal(region.DefaultCenter.Y, joystick.CenterY, precision: 3);
        Assert.Equal(region.DefaultCenter.X, joystick.VisualKnobX, precision: 3);
        Assert.Equal(region.DefaultCenter.Y, joystick.VisualKnobY, precision: 3);

        // Touch outside left safe-area zone (in camera cutout x=50 or right side x=900) is ignored
        Assert.False(joystick.HandleTouchDown(0, 50f, region.DefaultCenter.Y, input));
        Assert.False(joystick.HandleTouchDown(0, 900f, region.DefaultCenter.Y, input));
        Assert.False(joystick.IsActive);

        // Touch near top-left edge of zone lands semi-floating with center clamped so outer ring stays inside zone
        float touchX = region.Zone.X + 4f;
        float touchY = region.Zone.Y + 4f;
        Assert.True(joystick.HandleTouchDown(0, touchX, touchY, input));
        Assert.True(joystick.IsActive);
        Assert.True(joystick.CenterX >= region.Zone.X + region.OuterRadius - 0.01f);
        Assert.True(joystick.CenterX <= region.Zone.Right - region.OuterRadius + 0.01f);
        Assert.True(joystick.CenterY >= region.Zone.Y + region.OuterRadius - 0.01f);
        Assert.True(joystick.CenterY <= region.Zone.Bottom - region.OuterRadius + 0.01f);

        // Release snaps back to region's default center
        Assert.True(joystick.HandleTouchUp(0, input));
        Assert.False(joystick.IsActive);
        Assert.Equal(region.DefaultCenter.X, joystick.CenterX, precision: 3);
        Assert.Equal(region.DefaultCenter.Y, joystick.CenterY, precision: 3);
        Assert.Equal(region.DefaultCenter.X, joystick.VisualKnobX, precision: 3);
        Assert.Equal(region.DefaultCenter.Y, joystick.VisualKnobY, precision: 3);
    }

    [Fact]
    public void Ten_degree_tangential_hysteresis_holds_south_past_45_degree_diagonal_until_55_degrees()
    {
        var region = new MobileJoystickRegion(
            Zone: new LayoutRect(0f, 0f, 400f, 400f),
            DefaultCenter: new LayoutPoint(200f, 200f),
            OuterRadius: 100f,
            KnobRadius: 36f,
            DeadzoneRadius: 24f);
        var input = new LogicalInputState();
        var joystick = new TouchJoystickController(region);

        Assert.True(joystick.HandleTouchDown(0, 200f, 200f, input));

        // 1. Push straight South -> locks South
        Assert.True(joystick.HandleTouchDrag(0, 200f, 280f, input));
        Assert.Equal(LogicalDirection.South, joystick.CurrentDirection);
        Assert.Equal(LogicalDirection.South, input.CurrentDirection);

        // 2. Drift 50° left of South (past 45° diagonal, inside 45° + 10° = 55° hysteresis band) -> MUST stay South
        float rad50 = 50f * MathF.PI / 180f;
        float x50 = 200f - MathF.Sin(rad50) * 80f;
        float y50 = 200f + MathF.Cos(rad50) * 80f;
        Assert.True(joystick.HandleTouchDrag(0, x50, y50, input));
        Assert.Equal(LogicalDirection.South, joystick.CurrentDirection);
        Assert.Equal(LogicalDirection.South, input.CurrentDirection);

        // 3. Push 56° left of South (past 55° threshold) -> switches cleanly to West
        float rad56 = 56f * MathF.PI / 180f;
        float x56 = 200f - MathF.Sin(rad56) * 80f;
        float y56 = 200f + MathF.Cos(rad56) * 80f;
        Assert.True(joystick.HandleTouchDrag(0, x56, y56, input));
        Assert.Equal(LogicalDirection.West, joystick.CurrentDirection);
        Assert.Equal(LogicalDirection.West, input.CurrentDirection);

        // 4. Return to deadzone then enter directly at 50° left of South -> no prior direction, resolves immediately to West
        Assert.True(joystick.HandleTouchDrag(0, 205f, 205f, input));
        Assert.Null(joystick.CurrentDirection);
        Assert.True(joystick.HandleTouchDrag(0, x50, y50, input));
        Assert.Equal(LogicalDirection.West, joystick.CurrentDirection);
    }

    [Fact]
    public void Visual_knob_applies_35_percent_orthogonal_magnetic_axis_bias_when_direction_locked()
    {
        var region = new MobileJoystickRegion(
            Zone: new LayoutRect(0f, 0f, 400f, 400f),
            DefaultCenter: new LayoutPoint(200f, 200f),
            OuterRadius: 100f,
            KnobRadius: 36f,
            DeadzoneRadius: 24f);
        var input = new LogicalInputState();
        var joystick = new TouchJoystickController(region);

        Assert.True(joystick.HandleTouchDown(0, 200f, 200f, input));

        // Inside deadzone -> visual knob tracks raw position without magnetic bias
        Assert.True(joystick.HandleTouchDrag(0, 210f, 210f, input));
        Assert.Null(joystick.CurrentDirection);
        Assert.Equal(210f, joystick.VisualKnobX, precision: 3);
        Assert.Equal(210f, joystick.VisualKnobY, precision: 3);

        // Drag 30° east of South at full outer radius (R=100):
        // raw clamped = (50, 86.6025), South axis projection = (0, 86.6025)
        // visual = 0.65 * raw + 0.35 * proj = (32.5, 86.6025)
        float rad30 = 30f * MathF.PI / 180f;
        float dragX = 200f + MathF.Sin(rad30) * 140f;
        float dragY = 200f + MathF.Cos(rad30) * 140f;
        Assert.True(joystick.HandleTouchDrag(0, dragX, dragY, input));
        Assert.Equal(LogicalDirection.South, joystick.CurrentDirection);

        float expectedRawDx = MathF.Sin(rad30) * 100f;
        float expectedRawDy = MathF.Cos(rad30) * 100f;
        Assert.Equal(200f + expectedRawDx, joystick.KnobX, precision: 2);
        Assert.Equal(200f + expectedRawDy, joystick.KnobY, precision: 2);
        Assert.Equal(200f + expectedRawDx * 0.65f, joystick.VisualKnobX, precision: 2);
        Assert.Equal(200f + expectedRawDy, joystick.VisualKnobY, precision: 2);
    }

    [Fact]
    public void Configure_region_updates_bounds_and_resting_center_dynamically()
    {
        var joystick = new TouchJoystickController();
        var newRegion = new MobileJoystickRegion(
            Zone: new LayoutRect(120f, 450f, 186f, 630f),
            DefaultCenter: new LayoutPoint(213f, 920f),
            OuterRadius: 85f,
            KnobRadius: 31f,
            DeadzoneRadius: 23f);

        joystick.ConfigureRegion(newRegion);

        Assert.Equal(newRegion, joystick.Region);
        Assert.Equal(213f, joystick.CenterX, precision: 3);
        Assert.Equal(920f, joystick.CenterY, precision: 3);
        Assert.Equal(213f, joystick.VisualKnobX, precision: 3);
        Assert.Equal(920f, joystick.VisualKnobY, precision: 3);
    }
}
