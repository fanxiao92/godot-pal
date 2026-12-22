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

    internal static void SendTouch(Node target, Vector2 position, bool pressed = true, int index = 0, bool canceled = false) =>
        SendTouch(target.GetViewport(), index, position, pressed, canceled);

    internal static void TapTouch(Node target, Vector2 position, int index = 0)
    {
        SendTouch(target, position, pressed: true, index: index, canceled: false);
        SendTouch(target, position, pressed: false, index: index, canceled: false);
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
