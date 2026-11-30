using System;
using Godot;
using Pal.Core;
using Pal.Core.Battle;

namespace Pal.Game.Battle;

/// <summary>Per-scene entropy; a seed is a diagnostic input, not SDL sequence compatibility.</summary>
public sealed class GodotBattleRandom : IForkableBattleRandom
{
    private RandomNumberGenerator? random = new();
    private bool disposed;
    public GodotBattleRandom(ulong? seed)
    {
        if (seed is { } value) random.Seed = value;
        else random.Randomize();
    }
    public (ulong Seed, ulong State) CurrentState => (Active.Seed, Active.State);
    public bool IsDisposed => disposed;

    private RandomNumberGenerator Active => !disposed && random is not null
        ? random
        : throw new ObjectDisposedException(nameof(GodotBattleRandom));

    /// <summary>The caller owns the native fork. Seed must precede State: assigning Seed
    /// resets Godot's state, whereas State restores the current position in the stream.</summary>
    public GodotBattleRandom Fork()
    {
        var current = Active;
        var fork = new GodotBattleRandom(current.Seed);
        try { fork.Active.State = current.State; return fork; }
        catch { fork.Dispose(); throw; }
    }

    IForkableBattleRandom IForkableBattleRandom.Fork() => Fork();

    public int NextInclusive(int from, int to) => to <= from ? from : Active.RandiRange(from, to);
    public float NextInclusive(float from, float to) => to <= from ? from : Active.RandfRange(from, to);
    public void Dispose()
    {
        // RandomNumberGenerator is Godot.RefCounted; drop the C# reference and let native refcount reclaim it.
        disposed = true;
        random = null;
    }
}
