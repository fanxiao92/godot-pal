using System;
using Godot;

namespace Pal.Game.Mobile;

/// <summary>
/// Shared anti-double-trigger guard and tap haptics helper for Android touch overlays
/// (#664/#665/#667/#668/#669). All custom mobile touch controls handle native
/// <see cref="InputEventScreenTouch"/> / <see cref="InputEventScreenDrag"/> directly and explicitly
/// ignore Godot's emulated mouse events (<see cref="InputEvent.DeviceIdEmulation"/>).
/// </summary>
public static class TouchInputGuard
{
    public const int DefaultTapHapticsDurationMs = 15;

    public static bool IsEmulatedMouse(InputEvent @event) =>
        @event is InputEventMouse && @event.Device == InputEvent.DeviceIdEmulation;

    public static bool TryVibrateTap(bool hapticsEnabled, int durationMs = DefaultTapHapticsDurationMs)
    {
        if (!hapticsEnabled)
            return false;
        if (OS.HasFeature("android") && !DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase))
            Input.VibrateHandheld(durationMs);
        return true;
    }
}
