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
        var touch = new InputEventScreenTouch
        {
            Index = index,
            Position = position,
            Pressed = pressed,
            Canceled = canceled,
        };
        target.GetViewport().PushInput(touch);
    }

    internal static void TapTouch(Node target, Vector2 position, int index = 0)
    {
        SendTouch(target, position, pressed: true, index: index, canceled: false);
        SendTouch(target, position, pressed: false, index: index, canceled: false);
    }

    internal static void SendEmulatedMouseClick(Node target, Vector2 position)
    {
        var mouse = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left,
            Pressed = true,
            Position = position,
            GlobalPosition = position,
            Device = (int)InputEvent.DeviceIdEmulation,
        };
        target.GetViewport().PushInput(mouse);
    }
}
