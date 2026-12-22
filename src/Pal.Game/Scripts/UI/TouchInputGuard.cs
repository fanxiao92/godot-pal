using Godot;

namespace Pal.Game.UI;

/// <summary>
/// Shared anti-double-trigger guard for Android touch overlays (#664/#665/#667/#668/#669).
/// All custom mobile touch controls handle native <see cref="InputEventScreenTouch"/> /
/// <see cref="InputEventScreenDrag"/> directly and explicitly ignore Godot's emulated mouse
/// events (<see cref="InputEvent.DeviceIdEmulation"/>) to prevent double triggers.
/// </summary>
public static class TouchInputGuard
{
    public static bool IsEmulatedMouse(InputEvent @event) =>
        @event is InputEventMouse && @event.Device == InputEvent.DeviceIdEmulation;
}
