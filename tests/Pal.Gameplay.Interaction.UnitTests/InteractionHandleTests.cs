using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionHandleTests
{
    [Fact]
    public void InteractionRequestId_ZeroIsInvalid_AndOrdersBeforePositiveHandles()
    {
        InteractionRequestId defaultId = default;
        var zeroId = new InteractionRequestId(0UL);
        var first = new InteractionRequestId(1UL);
        var second = new InteractionRequestId(2UL);
        var max = new InteractionRequestId(ulong.MaxValue);

        Assert.Equal(InteractionRequestId.Invalid, defaultId);
        Assert.Equal(InteractionRequestId.Invalid, zeroId);
        Assert.False(defaultId.IsValid);
        Assert.Equal(0UL, defaultId.Value);
        Assert.Equal("InteractionRequestId(Invalid)", defaultId.ToString());

        Assert.True(first.IsValid);
        Assert.Equal(1UL, first.Value);
        Assert.Equal("InteractionRequestId(1)", first.ToString());

        var firstCopy = new InteractionRequestId(1UL);
        Assert.True(defaultId < first);
        Assert.True(first < second);
        Assert.True(second < max);
        Assert.True(first <= firstCopy);
        Assert.True(first >= firstCopy);
        Assert.True(second >= first);
        Assert.True(max > second);
        Assert.Equal(0, first.CompareTo(firstCopy));
        Assert.True(first.CompareTo(second) < 0);
        Assert.True(second.CompareTo(first) > 0);
        Assert.Equal(first, firstCopy);
        Assert.Equal(first.GetHashCode(), firstCopy.GetHashCode());
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void InteractionSessionId_ZeroIsInvalid_AndOrdersBeforePositiveHandles()
    {
        InteractionSessionId defaultId = default;
        var zeroId = new InteractionSessionId(0UL);
        var first = new InteractionSessionId(1UL);
        var second = new InteractionSessionId(2UL);
        var max = new InteractionSessionId(ulong.MaxValue);

        Assert.Equal(InteractionSessionId.Invalid, defaultId);
        Assert.Equal(InteractionSessionId.Invalid, zeroId);
        Assert.False(defaultId.IsValid);
        Assert.Equal(0UL, defaultId.Value);
        Assert.Equal("InteractionSessionId(Invalid)", defaultId.ToString());

        Assert.True(first.IsValid);
        Assert.Equal(1UL, first.Value);
        Assert.Equal("InteractionSessionId(1)", first.ToString());

        var firstCopy = new InteractionSessionId(1UL);
        Assert.True(defaultId < first);
        Assert.True(first < second);
        Assert.True(second < max);
        Assert.True(first <= firstCopy);
        Assert.True(first >= firstCopy);
        Assert.True(second >= first);
        Assert.True(max > second);
        Assert.Equal(0, first.CompareTo(firstCopy));
        Assert.True(first.CompareTo(second) < 0);
        Assert.True(second.CompareTo(first) > 0);
        Assert.Equal(first, firstCopy);
        Assert.Equal(first.GetHashCode(), firstCopy.GetHashCode());
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Handles_SupportDeterministicSortingByMonotonicValue()
    {
        var requests = new[]
        {
            new InteractionRequestId(10UL),
            InteractionRequestId.Invalid,
            new InteractionRequestId(2UL),
            new InteractionRequestId(1UL),
        };
        Array.Sort(requests);
        Assert.Equal(
            [InteractionRequestId.Invalid, new InteractionRequestId(1UL), new InteractionRequestId(2UL), new InteractionRequestId(10UL)],
            requests);

        var sessions = new[]
        {
            new InteractionSessionId(99UL),
            new InteractionSessionId(3UL),
            InteractionSessionId.Invalid,
            new InteractionSessionId(7UL),
        };
        Array.Sort(sessions);
        Assert.Equal(
            [InteractionSessionId.Invalid, new InteractionSessionId(3UL), new InteractionSessionId(7UL), new InteractionSessionId(99UL)],
            sessions);
    }
}