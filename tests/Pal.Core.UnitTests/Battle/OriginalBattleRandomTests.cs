using Pal.Core.Battle;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class OriginalBattleRandomTests
{
    [Fact]
    public void SeededIntegerDrawsMatchOriginalSequence()
    {
        var random = new OriginalBattleRandom(1);
        int[] expected = [87, 0, 20, 55, 87, 27, 5, 52];
        int[] actual = Enumerable.Range(0, expected.Length).Select(_ => random.NextInclusive(0, 100)).ToArray();
        Assert.True(actual.SequenceEqual(expected), "LCG seed 1 must produce [87,0,20,55,87,27,5,52].");
    }

    [Fact]
    public void DegenerateRangesLeaveNextOriginalDrawUnchanged()
    {
        var random = new OriginalBattleRandom(1);
        bool returnsFrom = random.NextInclusive(2, 2) == 2 && random.NextInclusive(3, -1) == 3
            && random.NextInclusive(2f, 2f) == 2f && random.NextInclusive(3f, -1f) == 3f;
        Assert.True(returnsFrom && random.NextInclusive(0, 100) == 87,
            "Degenerate ranges must return from and leave the next original draw at 87.");
    }

    [Fact]
    public void SeededFloatDrawsMatchOriginalSequence()
    {
        var random = new OriginalBattleRandom(1);
        float[] expected = [0.8692707f, 0.0042420323f, 0.20488326f, 0.5505436f];
        float[] actual = Enumerable.Range(0, expected.Length).Select(_ => random.NextInclusive(0f, 1f)).ToArray();
        Assert.True(actual.SequenceEqual(expected),
            "LCG seed 1 must reproduce the original single-precision float sequence.");
    }

    [Fact]
    public void ExportedStateRestoresMixedDrawsIncludingZeroState()
    {
        var source = new OriginalBattleRandom(1);
        source.NextInclusive(0, 100);
        source.NextInclusive(0f, 1f);
        uint exported = source.CurrentState;
        var restored = OriginalBattleRandom.FromState(exported);
        var zero = OriginalBattleRandom.FromState(0);
        Assert.True(exported == 2165703038u && restored.CurrentState == exported
            && source.NextInclusive(0, 100) == 20 && restored.NextInclusive(0, 100) == 20
            && source.NextInclusive(0f, 1f) == 0.5505436f && restored.NextInclusive(0f, 1f) == 0.5505436f
            && zero.CurrentState == 0 && zero.NextInclusive(0, 100) == 74,
            "Exported LCG state must resume the same mixed draws, including state zero.");
    }

    [Fact]
    public void PreviewForkAdvancesAndDisposesIndependently()
    {
        using var source = new OriginalBattleRandom(1);
        source.NextInclusive(0, 100);
        using var preview = source.Fork();
        bool sameContinuation = preview.NextInclusive(0, 100) == 0
            && preview.NextInclusive(0f, 1f) == 0.20488326f;
        Assert.True(sameContinuation && source.CurrentState == 1586005467u,
            "Preview fork must advance and dispose independently of its source.");
        preview.Dispose();
        Assert.True(preview.IsDisposed && !source.IsDisposed && source.NextInclusive(0, 100) == 0,
            "Preview fork must advance and dispose independently of its source.");
    }
}
