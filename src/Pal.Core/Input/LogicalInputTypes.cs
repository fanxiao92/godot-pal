namespace Pal.Core.Input;

public enum LogicalInputSource
{
    Keyboard = 0,
    Touch = 1,
}

/// <summary>
/// Identifies an independent input slot within a source (e.g., Keyboard Primary/Alternate/Numpad,
/// or a specific Touch finger index). Each slot tracks its own held keys so releasing one source
/// or canceling one finger never drops another source's held state.
/// </summary>
public readonly record struct LogicalInputSlot(LogicalInputSource Source, int SlotId)
{
    public static LogicalInputSlot KeyboardPrimary => new(LogicalInputSource.Keyboard, 0);
    public static LogicalInputSlot KeyboardAlternate => new(LogicalInputSource.Keyboard, 1);
    public static LogicalInputSlot KeyboardNumpad => new(LogicalInputSource.Keyboard, 2);
    public static LogicalInputSlot Keyboard(int slotId) => new(LogicalInputSource.Keyboard, slotId);
    public static LogicalInputSlot Touch(int fingerIndex) => new(LogicalInputSource.Touch, fingerIndex);
}

/// <summary>Matches SDLPAL / ExplorationInput direction indices (South=0, West=1, North=2, East=3).</summary>
public enum LogicalDirection
{
    South = 0,
    West = 1,
    North = 2,
    East = 3,
}

public enum LogicalKey
{
    // Shared core 6 keys (Keyboard + Touch)
    Up = 0,
    Down = 1,
    Left = 2,
    Right = 3,
    Confirm = 4,
    Cancel = 5,

    // Menu / list grid navigation keys
    PageUp = 6,
    PageDown = 7,
    Home = 8,
    End = 9,

    // PC battle 8 shortcut actions
    BattleMagic = 10,
    BattleUseItem = 11,
    BattleThrowItem = 12,
    BattleCooperative = 13,
    BattleDefend = 14,
    BattleAuto = 15,
    BattleRepeat = 16,
    BattleFlee = 17,
}
