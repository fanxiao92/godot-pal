using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class InventoryReentrancyLimitExceededExceptionTests
{
    [Fact]
    public void DefaultMaxRounds_Is64()
    {
        Assert.Equal(64, InventoryReentrancyLimitExceededException.DefaultMaxRounds);
    }

    [Fact]
    public void Constructor_DefensivelyCopiesTargetsAndBuildsDiagnosticMessage()
    {
        var targets = new List<string> { "BagA", "BagB" };
        var exception = new InventoryReentrancyLimitExceededException(64, targets);
        targets.Clear();

        Assert.IsAssignableFrom<InvalidOperationException>(exception);
        Assert.Equal(64, exception.MaxRounds);
        Assert.Equal(["BagA", "BagB"], exception.InvolvedTargets);
        Assert.Contains("64", exception.Message, StringComparison.Ordinal);
        Assert.Contains("BagA", exception.Message, StringComparison.Ordinal);
        Assert.Contains("BagB", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_WithoutTargetsOrWithCustomMessage_WorksDeterministically()
    {
        var noTargets = new InventoryReentrancyLimitExceededException(16);
        Assert.Equal(16, noTargets.MaxRounds);
        Assert.Empty(noTargets.InvolvedTargets);
        Assert.Contains("16", noTargets.Message, StringComparison.Ordinal);

        var custom = new InventoryReentrancyLimitExceededException(8, ["Chest"], "Custom loop message.");
        Assert.Equal(8, custom.MaxRounds);
        Assert.Equal(["Chest"], custom.InvolvedTargets);
        Assert.Equal("Custom loop message.", custom.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_WithNonPositiveMaxRounds_ThrowsArgumentOutOfRangeException(int invalidRounds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InventoryReentrancyLimitExceededException(invalidRounds));
    }

    [Fact]
    public void Constructor_WithNullOrWhitespaceTarget_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new InventoryReentrancyLimitExceededException(64, [null!]));
        Assert.Throws<ArgumentException>(() => new InventoryReentrancyLimitExceededException(64, ["BagA", "   "]));
    }
}