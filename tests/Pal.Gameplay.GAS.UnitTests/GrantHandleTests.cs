using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GrantHandleTests
{
    [Fact]
    public void InvalidSentinel_IsZeroAndMatchesDefault()
    {
        GrantHandle defaultHandle = default;

        Assert.Equal(0UL, GrantHandle.Invalid.Value);
        Assert.False(GrantHandle.Invalid.IsValid);
        Assert.Equal(GrantHandle.Invalid, defaultHandle);
        Assert.False(defaultHandle.IsValid);
        Assert.Equal("GrantHandle(Invalid)", GrantHandle.Invalid.ToString());
    }

    [Fact]
    public void NonZeroHandle_IsValidAndSupportsDeterministicOrdering()
    {
        var first = new GrantHandle(1);
        var second = new GrantHandle(2);
        var duplicateFirst = new GrantHandle(1);

        Assert.True(first.IsValid);
        Assert.Equal(1UL, first.Value);
        Assert.Equal("GrantHandle(1)", first.ToString());

        Assert.Equal(first, duplicateFirst);
        Assert.Equal(first.GetHashCode(), duplicateFirst.GetHashCode());
        Assert.True(first < second);
        Assert.True(first <= duplicateFirst);
        Assert.True(second > first);
        Assert.True(first >= duplicateFirst);
        Assert.True(first.CompareTo(second) < 0);
        Assert.Equal(0, first.CompareTo(duplicateFirst));
        Assert.True(second.CompareTo(first) > 0);
    }

    [Fact]
    public void Generator_ProducesInstanceScopedDeterministicMonotonicSequence()
    {
        var generatorA = new GrantHandleGenerator();
        var generatorB = new GrantHandleGenerator();

        Assert.Equal(GrantHandle.Invalid, generatorA.LastIssuedHandle);

        var a1 = generatorA.Next();
        var a2 = generatorA.Next();
        var a3 = generatorA.Next();

        var b1 = generatorB.Next();
        var b2 = generatorB.Next();

        Assert.Equal(new GrantHandle(1), a1);
        Assert.Equal(new GrantHandle(2), a2);
        Assert.Equal(new GrantHandle(3), a3);
        Assert.Equal(a3, generatorA.LastIssuedHandle);

        // Independent instance starts from 1 deterministically without shared global counter.
        Assert.Equal(new GrantHandle(1), b1);
        Assert.Equal(new GrantHandle(2), b2);
        Assert.Equal(b2, generatorB.LastIssuedHandle);
    }

    [Fact]
    public void Generator_WhenExhaustedAtMaxValue_ThrowsOverflowInsteadOfWrappingToInvalid()
    {
        var generator = new GrantHandleGenerator(ulong.MaxValue - 1);

        var last = generator.Next();
        Assert.Equal(new GrantHandle(ulong.MaxValue), last);
        Assert.True(last.IsValid);

        Assert.Throws<OverflowException>(() => generator.Next());
        Assert.Equal(new GrantHandle(ulong.MaxValue), generator.LastIssuedHandle);
    }
}
