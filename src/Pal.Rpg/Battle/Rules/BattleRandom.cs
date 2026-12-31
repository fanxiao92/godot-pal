namespace Pal.Rpg.Battle.Rules;

/// <summary>
/// Minimal, explicit-state 64-bit SplitMix64 deterministic PRNG implemented with pure bit operations.
/// Contains zero static mutable state and zero dependency on <see cref="Random"/>.
/// </summary>
public sealed class BattleRandom
{
    public const int BasisPointsScale = 10_000;

    private const ulong Increment = 0x9E3779B97F4A7C15UL;
    private const ulong Multiplier1 = 0xBF58476D1CE4E5B9UL;
    private const ulong Multiplier2 = 0x94D049BB133111EBUL;

    private ulong _state;

    public BattleRandom(ulong seed)
    {
        _state = seed;
    }

    /// <summary>Current internal 64-bit state snapshot for deterministic checksums and rewind.</summary>
    public ulong State => _state;

    /// <summary>Restores the PRNG internal state to a previously captured <see cref="State"/>.</summary>
    public void RestoreState(ulong state)
    {
        _state = state;
    }

    /// <summary>Creates an independent copy starting at the exact same internal state.</summary>
    public BattleRandom Clone() => new(_state);

    /// <summary>Pure stateless 64-bit SplitMix64 mixing function suitable for deterministic seed derivation.</summary>
    public static ulong SplitMix64(ulong value)
    {
        ulong z = unchecked(value + Increment);
        z = unchecked((z ^ (z >> 30)) * Multiplier1);
        z = unchecked((z ^ (z >> 27)) * Multiplier2);
        return z ^ (z >> 31);
    }

    /// <summary>Advances the state and returns the next deterministic 64-bit unsigned integer.</summary>
    public ulong NextUInt64()
    {
        _state = unchecked(_state + Increment);
        ulong z = _state;
        z = unchecked((z ^ (z >> 30)) * Multiplier1);
        z = unchecked((z ^ (z >> 27)) * Multiplier2);
        return z ^ (z >> 31);
    }

    /// <summary>Returns a deterministic integer in [<paramref name="minInclusive"/>, <paramref name="maxExclusive"/>).</summary>
    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxExclusive),
                maxExclusive,
                $"maxExclusive ({maxExclusive}) must be greater than minInclusive ({minInclusive}).");
        }

        ulong range = (ulong)((long)maxExclusive - minInclusive);
        if (range == 1UL)
        {
            return minInclusive;
        }

        // Unbiased rejection sampling over 64-bit space.
        ulong limit = ulong.MaxValue - (ulong.MaxValue % range);
        ulong sample;
        do
        {
            sample = NextUInt64();
        }
        while (sample >= limit);

        return (int)((long)minInclusive + (long)(sample % range));
    }

    /// <summary>Returns a deterministic basis-points roll in [0, 10000).</summary>
    public int NextBasisPoints() => NextInt(0, BasisPointsScale);

    /// <summary>Consumes one basis-points roll and returns <see langword="true"/> when roll &lt; <paramref name="chanceBps"/>.</summary>
    public bool RollBasisPoints(int chanceBps)
    {
        int roll = NextBasisPoints();
        return roll < chanceBps;
    }
}
