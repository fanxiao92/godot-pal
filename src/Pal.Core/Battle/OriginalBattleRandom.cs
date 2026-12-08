namespace Pal.Core.Battle;

/// <summary>The original 32-bit LCG and range scaling, independent of any engine or clock.</summary>
/// <param name="seed">The initial unsigned seed, mixed once as in the original lsrand.</param>
public sealed class OriginalBattleRandom(uint seed) : IForkableBattleRandom
{
    private uint state = unchecked(1664525u * seed + 1013904223u);

    public bool IsDisposed { get; private set; }

    /// <summary>The complete continuation state; exporting it does not draw entropy.</summary>
    public uint CurrentState
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return state;
        }
    }

    /// <summary>Restores an exported state without seed mixing, including the value zero.</summary>
    public static OriginalBattleRandom FromState(uint state) => new(0) { state = state };

    public OriginalBattleRandom Fork() => FromState(CurrentState);
    /// <summary>Continues the shared stream in place after an isolated battle, without seed mixing.</summary>
    internal void RestoreState(uint continuation)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        state = continuation;
    }
    IForkableBattleRandom IForkableBattleRandom.Fork() => Fork();

    public int NextInclusive(int from, int to) => to <= from ? from :
        (int)(from + NextRaw() / (int.MaxValue / ((long)to - from + 1)));

    public float NextInclusive(float from, float to) => to <= from ? from :
        from + (float)NextRaw() / (int.MaxValue / (to - from));

    private int NextRaw()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        state = unchecked(1664525u * state + 1013904223u);
        return (unchecked((int)state) >> 1) + 1073741824;
    }

    public void Dispose() => IsDisposed = true;
}
