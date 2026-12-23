using Godot;
using Pal.Core.Input;

namespace Pal.Game;

/// <summary>
/// Explicit physical/Bluetooth keyboard adapter into <see cref="LogicalInputState"/>.
/// Never synthesizes Godot input events; engine shell hotkeys (such as <see cref="Key.F11"/>)
/// remain in <see cref="Main"/> outside the logical input layer.
/// </summary>
internal static class KeyboardLogicalInputAdapter
{
    public static void Apply(LogicalInputState state, InputEventKey key, bool battleMode = false)
    {
        if (battleMode && key.Keycode is Key.W or Key.S or Key.A or Key.D)
        {
            ApplyBattleWasdKey(state, key);
            return;
        }

        if (TryMapKey(key, out LogicalInputSlot slot, out LogicalKey logicalKey, out LogicalKey? secondaryBattleShortcut))
        {
            if (key.Pressed)
            {
                bool wasHeld = state.IsHeld(slot, logicalKey);
                state.Press(slot, logicalKey, key.Echo);
                if (secondaryBattleShortcut is { } shortcut && !key.Echo && !wasHeld)
                    state.RecordEdge(LogicalInputSource.Keyboard, shortcut);
            }
            else
            {
                state.Release(slot, logicalKey);
            }
            return;
        }

        if (key.Pressed && !key.Echo && !IsModifierOrIgnoredKey(key))
            state.RecordUnmappedAnyKey(LogicalInputSource.Keyboard);
    }

    private static void ApplyBattleWasdKey(LogicalInputState state, InputEventKey key)
    {
        // In battle, directional navigation responds only to arrow keys (↑↓←→ / numpad).
        // W and S are never mapped to battle navigation; A and D map solely to their battle shortcuts
        // so they never collide with West/East navigation.
        if (!key.Pressed)
        {
            switch (key.Keycode)
            {
                case Key.W:
                    state.Release(LogicalInputSlot.KeyboardAlternate, LogicalKey.Up);
                    break;
                case Key.S:
                    state.Release(LogicalInputSlot.KeyboardAlternate, LogicalKey.Down);
                    break;
                case Key.A:
                    state.Release(LogicalInputSlot.KeyboardAlternate, LogicalKey.Left);
                    state.Release(LogicalInputSlot.KeyboardPrimary, LogicalKey.BattleAuto);
                    break;
                case Key.D:
                    state.Release(LogicalInputSlot.KeyboardAlternate, LogicalKey.Right);
                    state.Release(LogicalInputSlot.KeyboardPrimary, LogicalKey.BattleDefend);
                    break;
            }
            return;
        }

        switch (key.Keycode)
        {
            case Key.A:
                state.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.BattleAuto, key.Echo);
                break;
            case Key.D:
                state.Press(LogicalInputSlot.KeyboardPrimary, LogicalKey.BattleDefend, key.Echo);
                break;
            case Key.W:
            case Key.S:
                if (!key.Echo)
                    state.RecordUnmappedAnyKey(LogicalInputSource.Keyboard);
                break;
        }
    }

    private static bool TryMapKey(
        InputEventKey key,
        out LogicalInputSlot slot,
        out LogicalKey logicalKey,
        out LogicalKey? secondaryBattleShortcut)
    {
        secondaryBattleShortcut = null;
        switch (key.Keycode)
        {
            case Key.Down:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.Down;
                return true;
            case Key.S:
                slot = LogicalInputSlot.KeyboardAlternate;
                logicalKey = LogicalKey.Down;
                return true;
            case Key.Left:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.Left;
                return true;
            case Key.A:
                slot = LogicalInputSlot.KeyboardAlternate;
                logicalKey = LogicalKey.Left;
                secondaryBattleShortcut = LogicalKey.BattleAuto;
                return true;
            case Key.Up:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.Up;
                return true;
            case Key.W:
                slot = LogicalInputSlot.KeyboardAlternate;
                logicalKey = LogicalKey.Up;
                return true;
            case Key.Right:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.Right;
                return true;
            case Key.D:
                slot = LogicalInputSlot.KeyboardAlternate;
                logicalKey = LogicalKey.Right;
                secondaryBattleShortcut = LogicalKey.BattleDefend;
                return true;
            case Key.Kp8:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.Up;
                return true;
            case Key.Kp2:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.Down;
                return true;
            case Key.Kp4:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.Left;
                return true;
            case Key.Kp6:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.Right;
                return true;
            case Key.Pageup:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.PageUp;
                return true;
            case Key.Kp9:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.PageUp;
                return true;
            case Key.Pagedown:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.PageDown;
                return true;
            case Key.Kp3:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.PageDown;
                return true;
            case Key.Home:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.Home;
                return true;
            case Key.Kp7:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.Home;
                return true;
            case Key.End:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.End;
                return true;
            case Key.Kp1:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.End;
                return true;
            case Key.Enter:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.Confirm;
                return true;
            case Key.Space:
                slot = LogicalInputSlot.KeyboardAlternate;
                logicalKey = LogicalKey.Confirm;
                return true;
            case Key.KpEnter:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.Confirm;
                return true;
            case Key.Ctrl when key.Location != KeyLocation.Right:
                slot = LogicalInputSlot.Keyboard(3);
                logicalKey = LogicalKey.Confirm;
                return true;
            case Key.Escape:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.Cancel;
                return true;
            case Key.Insert:
                slot = LogicalInputSlot.KeyboardAlternate;
                logicalKey = LogicalKey.Cancel;
                return true;
            case Key.Alt:
                slot = LogicalInputSlot.KeyboardNumpad;
                logicalKey = LogicalKey.Cancel;
                return true;
            case Key.Kp0:
                slot = LogicalInputSlot.Keyboard(3);
                logicalKey = LogicalKey.Cancel;
                return true;
            case Key.M:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.BattleMagic;
                return true;
            case Key.I:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.BattleUseItem;
                return true;
            case Key.T:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.BattleThrowItem;
                return true;
            case Key.C:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.BattleCooperative;
                return true;
            case Key.R:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.BattleRepeat;
                return true;
            case Key.Q:
                slot = LogicalInputSlot.KeyboardPrimary;
                logicalKey = LogicalKey.BattleFlee;
                return true;
            default:
                slot = default;
                logicalKey = default;
                return false;
        }
    }

    private static bool IsModifierOrIgnoredKey(InputEventKey key) => key.Keycode is
        Key.None or Key.Unknown or Key.Shift or Key.Ctrl or Key.Meta
        or Key.Capslock or Key.Numlock or Key.Scrolllock or Key.F11;
}
