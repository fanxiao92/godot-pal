using Godot;

namespace Pal.Game.Mobile;

/// <summary>Shared anti-double-trigger guard for mobile touch overlays (#664/#665/#667/#668/#669).
/// Godot keeps <c>emulate_mouse_from_touch=true</c> for standard controls; custom touch overlays
/// strictly consume native <see cref="InputEventScreenTouch"/> / <see cref="InputEventScreenDrag"/>
/// and ignore emulated mouse events (<c>Device == InputEvent.DeviceIdEmulation</c>).</summary>
public static class TouchInputGuard
{
    /// <summary>True when <paramref name="event"/> is a mouse event synthesized from touch input.</summary>
    public static bool IsEmulatedMouse(InputEvent @event) =>
        @event is InputEventMouse && @event.Device == InputEvent.DeviceIdEmulation;

    /// <summary>True when <paramref name="event"/> is a non-canceled native screen touch press.</summary>
    public static bool TryGetTouchPress(InputEvent @event, out InputEventScreenTouch touch)
    {
        if (@event is InputEventScreenTouch { Pressed: true, Canceled: false } pressed)
        {
            touch = pressed;
            return true;
        }
        touch = null!;
        return false;
    }

    /// <summary>True when <paramref name="event"/> is a canceled native screen touch event.</summary>
    public static bool TryGetTouchCancel(InputEvent @event, out InputEventScreenTouch touch)
    {
        if (@event is InputEventScreenTouch { Canceled: true } canceled)
        {
            touch = canceled;
            return true;
        }
        touch = null!;
        return false;
    }
}
