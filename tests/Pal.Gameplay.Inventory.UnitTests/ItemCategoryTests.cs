using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemCategoryTests
{
    [Fact]
    public void Default_IsInvalidSentinel()
    {
        ItemCategory defaultCategory = default;

        Assert.Equal(ItemCategory.Invalid, defaultCategory);
        Assert.False(defaultCategory.IsValid);
        Assert.Equal(string.Empty, defaultCategory.Value);
        Assert.Equal("<invalid>", defaultCategory.ToString());
        Assert.Equal(0, defaultCategory.GetHashCode());
    }

    [Fact]
    public void ConstructorAndParse_PreserveOriginalCasingForDisplay()
    {
        var constructed = new ItemCategory("Weapon.Sword");
        var parsed = ItemCategory.Parse("Consumable_HP");

        Assert.True(constructed.IsValid);
        Assert.Equal("Weapon.Sword", constructed.Value);
        Assert.Equal("Weapon.Sword", constructed.ToString());

        Assert.True(parsed.IsValid);
        Assert.Equal("Consumable_HP", parsed.Value);
        Assert.Equal("Consumable_HP", parsed.ToString());
    }

    [Fact]
    public void EqualityHashAndOrdering_UseOrdinalIgnoreCase()
    {
        var upper = new ItemCategory("Consumable");
        var lower = new ItemCategory("consumable");
        var other = new ItemCategory("Equipment");

        Assert.True(upper.Equals(lower));
        Assert.True(upper.Equals((object)lower));
        Assert.True(upper == lower);
        Assert.False(upper != lower);
        Assert.Equal(upper.GetHashCode(), lower.GetHashCode());
        Assert.Equal(0, upper.CompareTo(lower));

        Assert.NotEqual("consumable", upper.Value);
        Assert.Equal("Consumable", upper.Value);
        Assert.Equal("consumable", lower.Value);

        Assert.False(upper.Equals(other));
        Assert.True(upper != other);
        Assert.True(ItemCategory.Invalid < upper);
        Assert.True(upper > ItemCategory.Invalid);
        Assert.True(upper < other);
        Assert.True(upper <= lower);
        Assert.True(other > upper);
        Assert.True(other >= upper);
        Assert.False(upper.Equals(ItemCategory.Invalid));
        Assert.False(ItemCategory.Invalid.Equals(upper));
        Assert.True(ItemCategory.Invalid.Equals(default));
        Assert.False(upper.Equals((object?)"Consumable"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\r\n")]
    [InlineData(" Consumable")]
    [InlineData("Consumable ")]
    [InlineData(" Consumable ")]
    [InlineData("\tWeapon")]
    [InlineData("Weapon\n")]
    public void ConstructorParseAndTryParse_RejectNullEmptyWhitespaceOrOuterPadding(string? invalid)
    {
        Assert.False(ItemCategory.IsValidName(invalid));
        Assert.Throws<ArgumentException>(() => new ItemCategory(invalid!));
        Assert.Throws<ArgumentException>(() => ItemCategory.Parse(invalid!));

        var ok = ItemCategory.TryParse(invalid, out var category);
        Assert.False(ok);
        Assert.Equal(ItemCategory.Invalid, category);
    }

    [Fact]
    public void TryParse_WithValidName_ReturnsTrueAndPreservesDisplayText()
    {
        var ok = ItemCategory.TryParse("Quest Item", out var category);

        Assert.True(ok);
        Assert.True(category.IsValid);
        Assert.Equal("Quest Item", category.Value);
    }
}