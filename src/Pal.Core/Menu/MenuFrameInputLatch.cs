using System;

namespace Pal.Core.Menu;

/// <summary>
/// Per-frame menu key latch faithfully matching SDLPAL's <c>g_InputState.dwKeyPress</c> bitmask
/// and <c>ui.c:PAL_ReadMenu</c> consumption loop:
/// multiple presses within the same frame are OR-merged into a bitmask, at most one mutually
/// exclusive action is consumed per frame (directions, grid navigation, Cancel, then Confirm),
/// and the entire frame latch is cleared immediately upon consumption (<c>PAL_ClearKeyState</c>).
/// </summary>
public struct MenuFrameInputLatch
{
    [Flags]
    private enum KeyBits : ushort
    {
        None = 0,
        Up = 1 << 0,
        Down = 1 << 1,
        Left = 1 << 2,
        Right = 1 << 3,
        Confirm = 1 << 4,
        Cancel = 1 << 5,
        PageUp = 1 << 6,
        PageDown = 1 << 7,
        Home = 1 << 8,
        End = 1 << 9,
    }

    private KeyBits pressed;

    public readonly bool HasAny => pressed != KeyBits.None;

    public void Record(ExplorationMenuKey key) => pressed |= ToBit(key);

    public ExplorationMenuKey? ConsumeNext()
    {
        KeyBits snapshot = pressed;
        pressed = KeyBits.None;
        if (snapshot == KeyBits.None) return null;

        // ui.c PAL_ReadMenu mutually exclusive priority:
        // (kKeyDown | kKeyRight) -> (kKeyUp | kKeyLeft) -> kKeyMenu (Cancel) -> kKeySearch (Confirm).
        if ((snapshot & KeyBits.Down) != 0) return ExplorationMenuKey.Down;
        if ((snapshot & KeyBits.Right) != 0) return ExplorationMenuKey.Right;
        if ((snapshot & KeyBits.Up) != 0) return ExplorationMenuKey.Up;
        if ((snapshot & KeyBits.Left) != 0) return ExplorationMenuKey.Left;
        // itemmenu.c / magicmenu.c check grid navigation after arrows, before cancel.
        if ((snapshot & KeyBits.PageUp) != 0) return ExplorationMenuKey.PageUp;
        if ((snapshot & KeyBits.PageDown) != 0) return ExplorationMenuKey.PageDown;
        if ((snapshot & KeyBits.Home) != 0) return ExplorationMenuKey.Home;
        if ((snapshot & KeyBits.End) != 0) return ExplorationMenuKey.End;
        if ((snapshot & KeyBits.Cancel) != 0) return ExplorationMenuKey.Cancel;
        if ((snapshot & KeyBits.Confirm) != 0) return ExplorationMenuKey.Confirm;
        return null;
    }

    public void Clear() => pressed = KeyBits.None;

    private static KeyBits ToBit(ExplorationMenuKey key) => key switch
    {
        ExplorationMenuKey.Up => KeyBits.Up,
        ExplorationMenuKey.Down => KeyBits.Down,
        ExplorationMenuKey.Left => KeyBits.Left,
        ExplorationMenuKey.Right => KeyBits.Right,
        ExplorationMenuKey.PageUp => KeyBits.PageUp,
        ExplorationMenuKey.PageDown => KeyBits.PageDown,
        ExplorationMenuKey.Home => KeyBits.Home,
        ExplorationMenuKey.End => KeyBits.End,
        ExplorationMenuKey.Confirm => KeyBits.Confirm,
        ExplorationMenuKey.Cancel => KeyBits.Cancel,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unsupported menu key."),
    };
}
