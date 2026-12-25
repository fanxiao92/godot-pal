namespace Pal.Core.Exploration;

// Adjacent aliases share a reference direction: south=0, west=1, north=2, east=3.
public enum ExplorationKey
{
    SouthPrimary, SouthAlternate,
    WestPrimary, WestAlternate,
    NorthPrimary, NorthAlternate,
    EastPrimary, EastAlternate
}

// Owns advancement of the supplied session; callers must not update it separately.
public sealed class ExplorationInput
{
    private readonly ExplorationSession session;
    // Oldest to newest direction groups, not individual keys; at most four entries.
    private readonly List<int> directionOrder = new(4);
    private int heldKeys;
    private int? pressedDirection;
    public ExplorationState Current => session.Current;

    public ExplorationInput(ExplorationSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        this.session = session;
    }

    public void Press(ExplorationKey key, bool repeat = false)
    {
        ValidateKey(key);
        int keyMask = 1 << (int)key;
        if (repeat || (heldKeys & keyMask) != 0) return;
        heldKeys |= keyMask;
        int direction = (int)key / 2;
        pressedDirection = direction;
        directionOrder.Remove(direction);
        directionOrder.Add(direction);
    }

    public void Release(ExplorationKey key)
    {
        ValidateKey(key);
        heldKeys &= ~(1 << (int)key);
        int direction = (int)key / 2;
        if ((heldKeys & (3 << (direction * 2))) == 0) directionOrder.Remove(direction);
    }

    public void ClearHeldDirections()
    {
        pressedDirection = null;
        heldKeys = 0;
        directionOrder.Clear();
    }

    public void SetDirection(int? direction) => SetDirection(direction, pressed: null);

    public void SetDirection(int? direction, int? pressed)
    {
        if (direction is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(direction));
        if (pressed is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(pressed));
        // A new held snapshot is not a modal reset: keep the latest tap until a step can consume it.
        pressedDirection = pressed ?? pressedDirection;
        heldKeys = 0;
        directionOrder.Clear();
        if (direction is int dir)
        {
            heldKeys = 1 << (dir * 2);
            directionOrder.Add(dir);
        }
    }

    /// <summary>Pure deadline preflight; does not advance the exploration session.</summary>
    public bool IsUpdateDue(uint ticksMilliseconds) => session.IsUpdateDue(ticksMilliseconds);

    private int? Direction => directionOrder.Count == 0 ? null : directionOrder[^1];

    // At rest or landing, prefer the current held group (including release fallback) to a released tap.
    internal int? TakeSmoothDirection()
    {
        int? sampled = Direction ?? pressedDirection;
        pressedDirection = null;
        return sampled;
    }

    public bool Update(uint ticksMilliseconds) => session.Update(ticksMilliseconds, Direction);

    private static void ValidateKey(ExplorationKey key)
    {
        if (key is < ExplorationKey.SouthPrimary or > ExplorationKey.EastAlternate)
            throw new ArgumentOutOfRangeException(nameof(key));
    }
}
