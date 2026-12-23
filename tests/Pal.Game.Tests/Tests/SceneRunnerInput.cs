using Godot;
using GdUnit4;

namespace Pal.Game.Tests;

internal static class SceneRunnerInput
{
    internal static void Send(ISceneRunner runner, Key key, bool pressed, bool echo = false, KeyLocation location = KeyLocation.Unspecified)
    {
        if (!echo && location == KeyLocation.Unspecified)
        {
            if (pressed) runner.SimulateKeyPress(key);
            else runner.SimulateKeyRelease(key);
            return;
        }
        var input = new InputEventKey { Keycode = key, Pressed = pressed, Echo = echo, Location = location };
        runner.Scene()?.GetViewport().PushInput(input);
    }

    internal static void SendTouch(Node target, Vector2 position, bool pressed = true, int index = 0, bool canceled = false)
    {
        Vector2 screenPos = target is Main main && main.IsMobilePlatform
            ? main.MapGameCanvasToScreen(position)
            : position;
        SendTouch(target.GetViewport(), index, screenPos, pressed, canceled);
    }

    internal static void TapTouch(Node target, Vector2 position, int index = 0)
    {
        SendTouch(target, position, pressed: true, index: index, canceled: false);
        SendTouch(target, position, pressed: false, index: index, canceled: false);
    }

    /// <summary>Sends a raw outer physical screen touch event directly to <paramref name="main"/>'s root viewport (no 320x200 mapping).</summary>
    internal static void SendScreenTouch(Main main, Vector2 screenPosition, bool pressed = true, int index = 0, bool canceled = false) =>
        SendTouch(main.GetViewport(), index, screenPosition, pressed, canceled);

    /// <summary>Taps a raw outer physical screen position on <paramref name="main"/>'s root viewport (no 320x200 mapping).</summary>
    internal static void TapScreenTouch(Main main, Vector2 screenPosition, int index = 0)
    {
        SendScreenTouch(main, screenPosition, pressed: true, index: index, canceled: false);
        SendScreenTouch(main, screenPosition, pressed: false, index: index, canceled: false);
    }

    /// <summary>Sends a raw outer physical screen drag event directly to <paramref name="main"/>'s root viewport (no 320x200 mapping).</summary>
    internal static void SendScreenDrag(Main main, int fingerIndex, Vector2 screenPosition, Vector2? relative = null) =>
        SendDrag(main.GetViewport(), fingerIndex, screenPosition, relative);

    /// <summary>Maps a 320x200 logical canvas coordinate to outer screen pixels and sends a touch event to <paramref name="main"/>.</summary>
    internal static void SendCanvasTouch(Main main, int fingerIndex, Vector2 canvasPosition, bool pressed, bool canceled = false) =>
        SendTouch(main.GetViewport(), fingerIndex, main.MapGameCanvasToScreen(canvasPosition), pressed, canceled);

    /// <summary>Maps a 320x200 logical canvas drag coordinate to outer screen pixels and sends a drag event to <paramref name="main"/>.</summary>
    internal static void SendCanvasDrag(Main main, int fingerIndex, Vector2 canvasPosition, Vector2? canvasRelative = null)
    {
        Vector2 screenPos = main.MapGameCanvasToScreen(canvasPosition);
        Vector2? screenRelative = null;
        if (canvasRelative is { } rel && main.MobileLayout is { GameRect: { Width: > 0f, Height: > 0f } gameRect })
            screenRelative = new Vector2(rel.X * gameRect.Width / 320f, rel.Y * gameRect.Height / 200f);
        SendDrag(main.GetViewport(), fingerIndex, screenPos, screenRelative);
    }

    internal static void SendEmulatedMouseClick(Node target, Vector2 position) =>
        SendEmulatedMouseButton(target.GetViewport(), position, pressed: true, MouseButton.Left);

    internal static void SendTouch(ISceneRunner runner, int fingerIndex, Vector2 position, bool pressed, bool canceled = false) =>
        SendTouch(runner.Scene()?.GetViewport(), fingerIndex, position, pressed, canceled);

    internal static void SendTouch(Viewport? viewport, int fingerIndex, Vector2 position, bool pressed, bool canceled = false)
    {
        var input = new InputEventScreenTouch
        {
            Index = fingerIndex,
            Position = position,
            Pressed = pressed,
            Canceled = canceled,
            Device = 0,
        };
        viewport?.PushInput(input);
    }

    internal static void SendDrag(ISceneRunner runner, int fingerIndex, Vector2 position, Vector2? relative = null) =>
        SendDrag(runner.Scene()?.GetViewport(), fingerIndex, position, relative);

    internal static void SendDrag(Viewport? viewport, int fingerIndex, Vector2 position, Vector2? relative = null)
    {
        var input = new InputEventScreenDrag
        {
            Index = fingerIndex,
            Position = position,
            Relative = relative ?? Vector2.Zero,
            Device = 0,
        };
        viewport?.PushInput(input);
    }

    internal static void SendEmulatedMouseButton(ISceneRunner runner, Vector2 position, bool pressed, MouseButton button = MouseButton.Left) =>
        SendEmulatedMouseButton(runner.Scene()?.GetViewport(), position, pressed, button);

    internal static void SendEmulatedMouseButton(Viewport? viewport, Vector2 position, bool pressed, MouseButton button = MouseButton.Left)
    {
        var input = new InputEventMouseButton
        {
            Position = position,
            GlobalPosition = position,
            Pressed = pressed,
            ButtonIndex = button,
            Device = (int)InputEvent.DeviceIdEmulation,
        };
        viewport?.PushInput(input);
    }
}
