using Pal.Rpg.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Rules;

public sealed class BattleRandomTests
{
    [Fact]
    public void SplitMix64_ProducesKnownDeterministicSequence()
    {
        // Independent SplitMix64 reference values:
        // Mix64(0x9E3779B97F4A7C15) = 0xBF58476D1CE4E5B9 step -> known constant
        var rngA = new BattleRandom(0UL);
        var rngB = new BattleRandom(0UL);

        ulong a1 = rngA.NextUInt64();
        ulong a2 = rngA.NextUInt64();
        ulong a3 = rngA.NextUInt64();

        Assert.Equal(a1, rngB.NextUInt64());
        Assert.Equal(a2, rngB.NextUInt64());
        Assert.Equal(a3, rngB.NextUInt64());
        Assert.Equal(0xE220A8397B1DCDAFUL, a1);
        Assert.Equal(0x6E789E6AA1B965F4UL, a2);
        Assert.Equal(0x06C45D188009454FUL, a3);
    }

    [Fact]
    public void StateSnapshotAndRestore_ReproducesExactSubsequence()
    {
        var rng = new BattleRandom(123456789UL);
        _ = rng.NextUInt64();
        _ = rng.NextInt(0, 100);

        ulong savedState = rng.State;
        ulong expected1 = rng.NextUInt64();
        int expected2 = rng.NextInt(-10, 25);
        int expected3 = rng.NextBasisPoints();

        rng.RestoreState(savedState);

        Assert.Equal(savedState, rng.State);
        Assert.Equal(expected1, rng.NextUInt64());
        Assert.Equal(expected2, rng.NextInt(-10, 25));
        Assert.Equal(expected3, rng.NextBasisPoints());
    }

    [Fact]
    public void Clone_ProducesIndependentStreamFromSameState()
    {
        var rng = new BattleRandom(42UL);
        _ = rng.NextUInt64();
        BattleRandom clone = rng.Clone();

        Assert.Equal(rng.State, clone.State);
        Assert.Equal(rng.NextUInt64(), clone.NextUInt64());
        Assert.Equal(rng.NextBasisPoints(), clone.NextBasisPoints());
    }

    [Fact]
    public void NextInt_StaysWithinInclusiveExclusiveBounds_AndRejectsInvalidRange()
    {
        var rng = new BattleRandom(98765UL);
        for (int i = 0; i < 256; i++)
        {
            int val = rng.NextInt(9500, 10501);
            Assert.InRange(val, 9500, 10500);
        }

        Assert.Equal(7, rng.NextInt(7, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => rng.NextInt(5, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => rng.NextInt(10, 5));
    }

    [Fact]
    public void RollBasisPoints_RespectsZeroAndFullBasisPointBounds()
    {
        var rng = new BattleRandom(777UL);
        for (int i = 0; i < 64; i++)
        {
            Assert.False(rng.RollBasisPoints(0));
            Assert.True(rng.RollBasisPoints(10_000));
        }
    }

    [Fact]
    public void SplitMix64Static_DerivesDistinctSeedsForDistinctIndices()
    {
        const ulong masterSeed = 0xCAFEBABE12345678UL;
        ulong seed0 = BattleRandom.SplitMix64(masterSeed ^ BattleRandom.SplitMix64(0UL));
        ulong seed1 = BattleRandom.SplitMix64(masterSeed ^ BattleRandom.SplitMix64(1UL));
        ulong seed2 = BattleRandom.SplitMix64(masterSeed ^ BattleRandom.SplitMix64(2UL));

        Assert.NotEqual(seed0, seed1);
        Assert.NotEqual(seed1, seed2);
        Assert.NotEqual(seed0, seed2);
        Assert.Equal(seed1, BattleRandom.SplitMix64(masterSeed ^ BattleRandom.SplitMix64(1UL)));
    }
}
