using Pal.Core.Menu;

namespace Pal.Core.Input;

/// <summary>
/// Pure-.NET unified logical input state machine shared across physical/Bluetooth keyboards and
/// mobile touch controls. Tracks per-source-slot held levels (aggregated into an MRU direction
/// stack) and per-source OR-merged single-frame edge latches with anti-stuck release primitives.
/// </summary>
public sealed class LogicalInputState
{
    private const uint DirectionKeyMask =
        (1u << (int)LogicalKey.Up)
        | (1u << (int)LogicalKey.Down)
        | (1u << (int)LogicalKey.Left)
        | (1u << (int)LogicalKey.Right);

    private static readonly LogicalKey[] MenuActionPriority =
    [
        LogicalKey.Down,
        LogicalKey.Right,
        LogicalKey.Up,
        LogicalKey.Left,
        LogicalKey.PageUp,
        LogicalKey.PageDown,
        LogicalKey.Home,
        LogicalKey.End,
        LogicalKey.Cancel,
        LogicalKey.Confirm,
    ];

    private static readonly LogicalKey[] BattleAttackMenuPriority =
    [
        LogicalKey.BattleFlee,
        LogicalKey.BattleDefend,
        LogicalKey.BattleAuto,
        LogicalKey.BattleRepeat,
        LogicalKey.BattleCooperative,
        LogicalKey.BattleMagic,
        LogicalKey.BattleUseItem,
        LogicalKey.BattleThrowItem,
        LogicalKey.Cancel,
        LogicalKey.Confirm,
        LogicalKey.Down,
        LogicalKey.Right,
        LogicalKey.Up,
        LogicalKey.Left,
    ];

    private static readonly LogicalKey[] BattleSubMenuPriority =
    [
        LogicalKey.Cancel,
        LogicalKey.Down,
        LogicalKey.Right,
        LogicalKey.Up,
        LogicalKey.Left,
        LogicalKey.Confirm,
    ];

    private readonly Dictionary<LogicalInputSlot, uint> heldBySlot = new();
    private readonly List<LogicalDirection> directionOrder = new(4);
    private readonly HashSet<(LogicalInputSlot Slot, LogicalKey Key)> suppressedDirections = [];
    private (LogicalInputSlot Slot, LogicalKey Key)? heldNavigation;
    private ulong? heldNavigationNextRepeatMs;
    private uint keyboardEdges;
    private uint touchEdges;
    private bool keyboardAnyKey;
    private bool touchAnyKey;

    public LogicalDirection? CurrentDirection => directionOrder.Count == 0 ? null : directionOrder[^1];

    public LogicalKey? HeldNavigation => heldNavigation?.Key;

    public bool HasAnyLogicalEdge => (keyboardEdges | touchEdges) != 0;

    public bool AnyKeyPressed => keyboardAnyKey || touchAnyKey;

    public bool HasEdge(LogicalKey key)
    {
        ValidateKey(key);
        return ((keyboardEdges | touchEdges) & Bit(key)) != 0;
    }

    public bool IsHeld(LogicalKey key)
    {
        ValidateKey(key);
        uint bit = Bit(key);
        foreach (uint mask in heldBySlot.Values)
        {
            if ((mask & bit) != 0)
                return true;
        }
        return false;
    }

    public bool IsHeld(LogicalInputSlot slot, LogicalKey key)
    {
        ValidateKey(key);
        return heldBySlot.TryGetValue(slot, out uint mask) && (mask & Bit(key)) != 0;
    }

    public void Press(LogicalInputSlot slot, LogicalKey key, bool repeat = false)
    {
        ValidateKey(key);
        if (repeat)
            return;

        uint bit = Bit(key);
        heldBySlot.TryGetValue(slot, out uint mask);
        if ((mask & bit) != 0)
            return;

        heldBySlot[slot] = mask | bit;
        RecordSourceEdge(slot.Source, bit);

        if (TryToDirection(key, out LogicalDirection direction))
        {
            directionOrder.Remove(direction);
            directionOrder.Add(direction);
        }

        if (IsMenuNavigationKey(key))
        {
            heldNavigation = (slot, key);
            heldNavigationNextRepeatMs = null;
        }
    }

    public void Release(LogicalInputSlot slot, LogicalKey key)
    {
        ValidateKey(key);
        if (!heldBySlot.TryGetValue(slot, out uint mask))
            return;

        uint bit = Bit(key);
        if ((mask & bit) == 0)
            return;

        suppressedDirections.Remove((slot, key));
        mask &= ~bit;
        if (mask == 0)
            heldBySlot.Remove(slot);
        else
            heldBySlot[slot] = mask;

        if (TryToDirection(key, out LogicalDirection direction) && !IsDirectionHeldByAnySlot(direction))
            directionOrder.Remove(direction);

        if (heldNavigation is { } nav && nav.Slot == slot && nav.Key == key)
        {
            heldNavigation = null;
            heldNavigationNextRepeatMs = null;
        }
    }

    /// <summary>
    /// Updates a single slot's held directional state (e.g. a virtual joystick finger).
    /// Releases any previously held direction on <paramref name="slot"/> that differs from
    /// <paramref name="direction"/> without disturbing other slots or sources.
    /// </summary>
    public void SetSlotDirection(LogicalInputSlot slot, LogicalDirection? direction)
    {
        LogicalKey? targetKey = direction is { } dir ? ToLogicalKey(dir) : null;
        if (heldBySlot.TryGetValue(slot, out uint mask))
        {
            uint heldDirs = mask & DirectionKeyMask;
            if (heldDirs != 0)
            {
                if ((heldDirs & Bit(LogicalKey.Up)) != 0 && targetKey != LogicalKey.Up)
                    Release(slot, LogicalKey.Up);
                if ((heldDirs & Bit(LogicalKey.Down)) != 0 && targetKey != LogicalKey.Down)
                    Release(slot, LogicalKey.Down);
                if ((heldDirs & Bit(LogicalKey.Left)) != 0 && targetKey != LogicalKey.Left)
                    Release(slot, LogicalKey.Left);
                if ((heldDirs & Bit(LogicalKey.Right)) != 0 && targetKey != LogicalKey.Right)
                    Release(slot, LogicalKey.Right);
            }
        }

        if (targetKey is { } key)
            Press(slot, key);
    }

    /// <summary>Records a transient single-frame edge without establishing a held level.</summary>
    public void RecordEdge(LogicalInputSource source, LogicalKey key)
    {
        ValidateKey(key);
        RecordSourceEdge(source, Bit(key));
    }

    /// <summary>Records an unmapped non-modifier key press into <see cref="AnyKeyPressed"/>.</summary>
    public void RecordUnmappedAnyKey(LogicalInputSource source = LogicalInputSource.Keyboard)
    {
        if (source == LogicalInputSource.Touch)
            touchAnyKey = true;
        else
            keyboardAnyKey = true;
    }

    /// <summary>Releases all held keys owned by a single touch finger slot (e.g. <c>Canceled</c>).</summary>
    public void ReleaseTouchSlot(int fingerIndex) => ReleaseSlot(LogicalInputSlot.Touch(fingerIndex));

    /// <summary>Releases all held keys owned by <paramref name="slot"/> without affecting other slots.</summary>
    public void ReleaseSlot(LogicalInputSlot slot)
    {
        if (!heldBySlot.Remove(slot))
            return;

        suppressedDirections.RemoveWhere(pair => pair.Slot == slot);
        PruneUnheldDirections();
        if (heldNavigation is { } nav && nav.Slot == slot)
        {
            heldNavigation = null;
            heldNavigationNextRepeatMs = null;
        }
    }

    /// <summary>
    /// Anti-stuck primitive: clears all held states and unconsumed edge bits belonging to
    /// <paramref name="source"/> while keeping other sources intact.
    /// </summary>
    public void ReleaseSource(LogicalInputSource source)
    {
        List<LogicalInputSlot>? toRemove = null;
        foreach (LogicalInputSlot slot in heldBySlot.Keys)
        {
            if (slot.Source != source)
                continue;
            toRemove ??= new List<LogicalInputSlot>();
            toRemove.Add(slot);
        }

        if (toRemove is not null)
        {
            for (int i = 0; i < toRemove.Count; i++)
                heldBySlot.Remove(toRemove[i]);
            suppressedDirections.RemoveWhere(pair => pair.Slot.Source == source);
            PruneUnheldDirections();
        }

        if (heldNavigation is { } nav && nav.Slot.Source == source)
        {
            heldNavigation = null;
            heldNavigationNextRepeatMs = null;
        }

        if (source == LogicalInputSource.Touch)
        {
            touchEdges = 0;
            touchAnyKey = false;
        }
        else
        {
            keyboardEdges = 0;
            keyboardAnyKey = false;
        }
    }

    /// <summary>Anti-stuck primitive: clears every source's held states and all unconsumed edge bits.</summary>
    public void ReleaseAll()
    {
        heldBySlot.Clear();
        suppressedDirections.Clear();
        directionOrder.Clear();
        heldNavigation = null;
        heldNavigationNextRepeatMs = null;
        ClearEdges();
    }

    /// <summary>Ignore current holds after a movement-mode change. Keep the physical levels until
    /// release so duplicate presses cannot start a step or repeat a menu adjustment.</summary>
    public void SuppressHeldDirectionsUntilRelease()
    {
        foreach (var direction in directionOrder)
        {
            var key = ToLogicalKey(direction);
            foreach (var (slot, mask) in heldBySlot)
                if ((mask & Bit(key)) != 0) suppressedDirections.Add((slot, key));
        }
        directionOrder.Clear();
        ClearHeldNavigation();
    }

    /// <summary>Clears held exploration directions across all slots (used on modal transitions).</summary>
    public void ClearHeldDirections()
    {
        if (directionOrder.Count == 0 && heldNavigation is null && suppressedDirections.Count == 0)
            return;
        suppressedDirections.Clear();

        List<LogicalInputSlot>? emptySlots = null;
        List<(LogicalInputSlot Slot, uint Mask)>? updatedSlots = null;
        foreach (KeyValuePair<LogicalInputSlot, uint> entry in heldBySlot)
        {
            uint remaining = entry.Value & ~DirectionKeyMask;
            if (remaining == entry.Value)
                continue;
            if (remaining == 0)
            {
                emptySlots ??= new List<LogicalInputSlot>();
                emptySlots.Add(entry.Key);
            }
            else
            {
                updatedSlots ??= new List<(LogicalInputSlot, uint)>();
                updatedSlots.Add((entry.Key, remaining));
            }
        }

        if (emptySlots is not null)
        {
            for (int i = 0; i < emptySlots.Count; i++)
                heldBySlot.Remove(emptySlots[i]);
        }

        if (updatedSlots is not null)
        {
            for (int i = 0; i < updatedSlots.Count; i++)
                heldBySlot[updatedSlots[i].Slot] = updatedSlots[i].Mask;
        }

        directionOrder.Clear();
        if (heldNavigation is { } nav && (Bit(nav.Key) & DirectionKeyMask) != 0)
        {
            heldNavigation = null;
            heldNavigationNextRepeatMs = null;
        }
    }

    public void ClearHeldNavigation()
    {
        heldNavigation = null;
        heldNavigationNextRepeatMs = null;
    }

    public void ClearEdges()
    {
        keyboardEdges = 0;
        touchEdges = 0;
        keyboardAnyKey = false;
        touchAnyKey = false;
    }

    /// <summary>
    /// Consumes at most one menu/navigation action in SDLPAL <see cref="MenuFrameInputLatch"/> priority
    /// order and clears all residual edges for the frame.
    /// </summary>
    public ExplorationMenuKey? ConsumeMenuAction() => ConsumeExplorationAction(out _);

    /// <summary>Return the winning menu edge and its direction, independent of the current held stack.</summary>
    public ExplorationMenuKey? ConsumeExplorationAction(out LogicalDirection? pressedDirection)
    {
        LogicalKey? winner = ConsumeFirstEdge(MenuActionPriority);
        pressedDirection = winner is { } key && TryToDirection(key, out var direction) ? direction : null;
        return ToMenuKey(winner);
    }

    /// <summary>
    /// Consumes at most one battle action for the current frame and clears all residual edges.
    /// </summary>
    public LogicalKey? ConsumeBattleAction(bool acceptShortcuts) =>
        ConsumeFirstEdge(acceptShortcuts ? BattleAttackMenuPriority : BattleSubMenuPriority);

    /// <summary>Consumes <see cref="AnyKeyPressed"/> and clears all residual edges for the frame.</summary>
    public bool ConsumeAnyKey()
    {
        bool pressed = AnyKeyPressed;
        ClearEdges();
        return pressed;
    }

    /// <summary>
    /// Consumes the first matching edge from <paramref name="priorityOrder"/> and clears all residual
    /// edges for the frame so at most one action fires per frame.
    /// </summary>
    public LogicalKey? ConsumeFirstEdge(ReadOnlySpan<LogicalKey> priorityOrder)
    {
        uint snapshot = keyboardEdges | touchEdges;
        ClearEdges();
        if (snapshot == 0)
            return null;

        for (int i = 0; i < priorityOrder.Length; i++)
        {
            LogicalKey candidate = priorityOrder[i];
            if ((snapshot & Bit(candidate)) != 0)
                return candidate;
        }
        return null;
    }

    /// <summary>
    /// Reserved hold-repeat extension point: callers that opt into held navigation repeat can poll
    /// this method with deterministic timestamps; menus/title/shop/battle remain pure edge-triggered
    /// unless they explicitly invoke this hook.
    /// </summary>
    public bool TryPollNavigationRepeat(ulong nowMs, uint initialDelayMs, uint repeatIntervalMs, out LogicalKey key)
    {
        if (heldNavigation is not { } nav || repeatIntervalMs == 0)
        {
            key = default;
            return false;
        }

        if (heldNavigationNextRepeatMs is not { } deadline)
        {
            heldNavigationNextRepeatMs = nowMs + initialDelayMs;
            key = default;
            return false;
        }

        if (nowMs < deadline)
        {
            key = default;
            return false;
        }

        heldNavigationNextRepeatMs = nowMs + repeatIntervalMs;
        key = nav.Key;
        return true;
    }

    public static ExplorationMenuKey? ToMenuKey(LogicalKey? key) => key switch
    {
        LogicalKey.Up => ExplorationMenuKey.Up,
        LogicalKey.Down => ExplorationMenuKey.Down,
        LogicalKey.Left => ExplorationMenuKey.Left,
        LogicalKey.Right => ExplorationMenuKey.Right,
        LogicalKey.PageUp => ExplorationMenuKey.PageUp,
        LogicalKey.PageDown => ExplorationMenuKey.PageDown,
        LogicalKey.Home => ExplorationMenuKey.Home,
        LogicalKey.End => ExplorationMenuKey.End,
        LogicalKey.Confirm => ExplorationMenuKey.Confirm,
        LogicalKey.Cancel => ExplorationMenuKey.Cancel,
        _ => null,
    };

    public static LogicalKey ToLogicalKey(LogicalDirection direction) => direction switch
    {
        LogicalDirection.South => LogicalKey.Down,
        LogicalDirection.West => LogicalKey.Left,
        LogicalDirection.North => LogicalKey.Up,
        LogicalDirection.East => LogicalKey.Right,
        _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Unsupported logical direction."),
    };

    private void RecordSourceEdge(LogicalInputSource source, uint bit)
    {
        if (source == LogicalInputSource.Touch)
        {
            touchEdges |= bit;
            touchAnyKey = true;
        }
        else
        {
            keyboardEdges |= bit;
            keyboardAnyKey = true;
        }
    }

    private void PruneUnheldDirections()
    {
        for (int i = directionOrder.Count - 1; i >= 0; i--)
        {
            if (!IsDirectionHeldByAnySlot(directionOrder[i]))
                directionOrder.RemoveAt(i);
        }
    }

    private bool IsDirectionHeldByAnySlot(LogicalDirection direction)
    {
        var key = ToLogicalKey(direction);
        uint bit = Bit(key);
        foreach (var (slot, mask) in heldBySlot)
        {
            if ((mask & bit) != 0 && !suppressedDirections.Contains((slot, key)))
                return true;
        }
        return false;
    }

    private static bool TryToDirection(LogicalKey key, out LogicalDirection direction)
    {
        switch (key)
        {
            case LogicalKey.Down:
                direction = LogicalDirection.South;
                return true;
            case LogicalKey.Left:
                direction = LogicalDirection.West;
                return true;
            case LogicalKey.Up:
                direction = LogicalDirection.North;
                return true;
            case LogicalKey.Right:
                direction = LogicalDirection.East;
                return true;
            default:
                direction = default;
                return false;
        }
    }

    private static bool IsMenuNavigationKey(LogicalKey key) => key is
        LogicalKey.Up or LogicalKey.Down or LogicalKey.Left or LogicalKey.Right
        or LogicalKey.PageUp or LogicalKey.PageDown or LogicalKey.Home or LogicalKey.End;

    private static uint Bit(LogicalKey key) => 1u << (int)key;

    private static void ValidateKey(LogicalKey key)
    {
        if (key is < LogicalKey.Up or > LogicalKey.BattleFlee)
            throw new ArgumentOutOfRangeException(nameof(key), key, "Unsupported logical key.");
    }
}
