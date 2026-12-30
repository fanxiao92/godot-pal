using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemIdTests
{
    [Fact]
    public void Default_IsInvalidSentinelWithZeroValue()
    {
        ItemId defaultId = default;

        Assert.Equal(ItemId.Invalid, defaultId);
        Assert.Equal(0, defaultId.Value);
        Assert.False(defaultId.IsValid);
        Assert.Equal("ItemId(Invalid)", defaultId.ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(42)]
    [InlineData(int.MaxValue)]
    public void Constructor_WithPositiveValue_ProducesValidItemId(int value)
    {
        var id = new ItemId(value);

        Assert.True(id.IsValid);
        Assert.Equal(value, id.Value);
        Assert.Equal($"ItemId({value})", id.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Constructor_WithZeroOrNegativeValue_ThrowsArgumentOutOfRangeException(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ItemId(value));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(999)]
    public void TryCreate_WithPositiveValue_ReturnsTrueAndValidItemId(int value)
    {
        var ok = ItemId.TryCreate(value, out var id);

        Assert.True(ok);
        Assert.True(id.IsValid);
        Assert.Equal(value, id.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void TryCreate_WithZeroOrNegativeValue_ReturnsFalseAndInvalid(int value)
    {
        var ok = ItemId.TryCreate(value, out var id);

        Assert.False(ok);
        Assert.Equal(ItemId.Invalid, id);
        Assert.False(id.IsValid);
    }

    [Fact]
    public void EqualityHashAndOrdering_AreDeterministicByNumericValue()
    {
        var low = new ItemId(10);
        var lowCopy = new ItemId(10);
        var high = new ItemId(20);

        Assert.Equal(low, lowCopy);
        Assert.True(low == lowCopy);
        Assert.False(low != lowCopy);
        Assert.Equal(low.GetHashCode(), lowCopy.GetHashCode());

        Assert.NotEqual(low, high);
        Assert.True(low != high);
        Assert.True(ItemId.Invalid < low);
        Assert.True(low < high);
        Assert.True(low <= lowCopy);
        Assert.True(low <= high);
        Assert.True(high > low);
        Assert.True(high >= low);
        Assert.True(low >= lowCopy);
        Assert.True(low.CompareTo(high) < 0);
        Assert.True(high.CompareTo(low) > 0);
        Assert.Equal(0, low.CompareTo(lowCopy));
    }
}