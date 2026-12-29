using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GasReentrancyLimitExceededExceptionTests
{
    [Fact]
    public void DefaultMaxRounds_Is64()
    {
        Assert.Equal(64, GasReentrancyLimitExceededException.DefaultMaxRounds);
    }

    [Fact]
    public void Constructor_WithInvolvedTargets_BuildsDiagnosticMessageAndImmutableSnapshot()
    {
        var targets = new List<string> { "HP", "Shield" };
        var ex = new GasReentrancyLimitExceededException(GasReentrancyLimitExceededException.DefaultMaxRounds, targets);
        targets.Clear();

        Assert.IsAssignableFrom<InvalidOperationException>(ex);
        Assert.Equal(64, ex.MaxRounds);
        Assert.Equal(["HP", "Shield"], ex.InvolvedTargets);
        Assert.False(ex.InvolvedTargets is string[]);
        var targetList = Assert.IsAssignableFrom<IList<string>>(ex.InvolvedTargets);
        Assert.Throws<NotSupportedException>(() => targetList[0] = "Tampered");
        Assert.Contains("64", ex.Message, StringComparison.Ordinal);
        Assert.Contains("HP", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Shield", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_WithoutTargetsOrWithCustomMessage_WorksCleanly()
    {
        var withoutTargets = new GasReentrancyLimitExceededException(32);
        Assert.Equal(32, withoutTargets.MaxRounds);
        Assert.Empty(withoutTargets.InvolvedTargets);
        Assert.Contains("32", withoutTargets.Message, StringComparison.Ordinal);

        var custom = new GasReentrancyLimitExceededException(16, ["Status.Loop"], "Custom loop diagnostic.");
        Assert.Equal(16, custom.MaxRounds);
        Assert.Equal(["Status.Loop"], custom.InvolvedTargets);
        Assert.Equal("Custom loop diagnostic.", custom.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_WithNonPositiveMaxRounds_ThrowsArgumentOutOfRangeException(int invalidMaxRounds)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new GasReentrancyLimitExceededException(invalidMaxRounds));
        Assert.Equal("maxRounds", ex.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Constructor_WithNullOrWhitespaceInvolvedTarget_ThrowsArgumentException(string? invalidTarget)
    {
        string[] targets = ["HP", invalidTarget!];

        var ex = Assert.Throws<ArgumentException>(() =>
            new GasReentrancyLimitExceededException(64, targets));
        Assert.Equal("involvedTargets", ex.ParamName);
    }
}
