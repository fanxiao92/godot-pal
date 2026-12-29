using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ContainerIdTests
{
    [Fact]
    public void Default_IsInvalidSentinel()
    {
        ContainerId defaultId = default;

        Assert.Equal(ContainerId.Invalid, defaultId);
        Assert.False(defaultId.IsValid);
        Assert.Equal(string.Empty, defaultId.Value);
        Assert.Equal("<invalid>", defaultId.ToString());
        Assert.Equal(0, defaultId.GetHashCode());
    }

    [Fact]
    public void ConstructorAndParse_PreserveOriginalCasingForDisplay()
    {
        var constructed = new ContainerId("PlayerBackpack");
        var parsed = ContainerId.Parse("Warehouse_01");

        Assert.True(constructed.IsValid);
        Assert.Equal("PlayerBackpack", constructed.Value);
        Assert.Equal("PlayerBackpack", constructed.ToString());

        Assert.True(parsed.IsValid);
        Assert.Equal("Warehouse_01", parsed.Value);
        Assert.Equal("Warehouse_01", parsed.ToString());
    }

    [Fact]
    public void EqualityHashAndOrdering_UseOrdinalIgnoreCase()
    {
        var mixed = new ContainerId("PartyBag");
        var lower = new ContainerId("partybag");
        var later = new ContainerId("StashBox");

        Assert.True(mixed.Equals(lower));
        Assert.True(mixed.Equals((object)lower));
        Assert.True(mixed == lower);
        Assert.False(mixed != lower);
        Assert.Equal(mixed.GetHashCode(), lower.GetHashCode());
        Assert.Equal(0, mixed.CompareTo(lower));

        Assert.Equal("PartyBag", mixed.Value);
        Assert.Equal("partybag", lower.Value);

        Assert.False(mixed.Equals(later));
        Assert.True(mixed != later);
        Assert.True(ContainerId.Invalid < mixed);
        Assert.True(mixed > ContainerId.Invalid);
        Assert.True(mixed < later);
        Assert.True(mixed <= lower);
        Assert.True(later > mixed);
        Assert.True(later >= mixed);
        Assert.False(mixed.Equals(ContainerId.Invalid));
        Assert.False(ContainerId.Invalid.Equals(mixed));
        Assert.True(ContainerId.Invalid.Equals(default));
        Assert.False(mixed.Equals((object?)"PartyBag"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\r\n")]
    [InlineData(" Bag")]
    [InlineData("Bag ")]
    [InlineData(" Bag ")]
    public void ConstructorParseAndTryParse_RejectNullEmptyWhitespaceOrOuterPadding(string? invalid)
    {
        Assert.False(ContainerId.IsValidName(invalid));
        Assert.Throws<ArgumentException>(() => new ContainerId(invalid!));
        Assert.Throws<ArgumentException>(() => ContainerId.Parse(invalid!));

        var ok = ContainerId.TryParse(invalid, out var containerId);
        Assert.False(ok);
        Assert.Equal(ContainerId.Invalid, containerId);
    }

    [Fact]
    public void TryParse_WithValidName_ReturnsTrueAndPreservesDisplayText()
    {
        var ok = ContainerId.TryParse("Loot Chest #1", out var containerId);

        Assert.True(ok);
        Assert.True(containerId.IsValid);
        Assert.Equal("Loot Chest #1", containerId.Value);
    }
}