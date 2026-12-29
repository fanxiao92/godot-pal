using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GrantSourceTests
{
    [Fact]
    public void Constructor_WithValidIdAndOptionalCategory_PreservesValues()
    {
        var withoutCategory = new GrantSource("cutscene.opening");
        Assert.Equal("cutscene.opening", withoutCategory.Id);
        Assert.Null(withoutCategory.Category);
        Assert.True(withoutCategory.IsValid);
        Assert.Equal("cutscene.opening", withoutCategory.ToString());

        var withCategory = new GrantSource("equip.weapon.iron_sword", "Equipment");
        Assert.Equal("equip.weapon.iron_sword", withCategory.Id);
        Assert.Equal("Equipment", withCategory.Category);
        Assert.True(withCategory.IsValid);
        Assert.Equal("Equipment:equip.weapon.iron_sword", withCategory.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\r\n")]
    public void Constructor_WithNullOrWhitespaceId_ThrowsArgumentException(string? invalidId)
    {
        var ex = Assert.Throws<ArgumentException>(() => new GrantSource(invalidId!));
        Assert.Equal("id", ex.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\n")]
    public void Constructor_WithWhitespaceCategory_ThrowsArgumentException(string invalidCategory)
    {
        var ex = Assert.Throws<ArgumentException>(() => new GrantSource("buff.haste", invalidCategory));
        Assert.Equal("category", ex.ParamName);
    }

    [Fact]
    public void Equality_UsesValueSemanticsOnIdAndCategory()
    {
        var left = new GrantSource("equip.armor", "Equipment");
        var same = new GrantSource("equip.armor", "Equipment");
        var differentCategory = new GrantSource("equip.armor", "Buff");
        var noCategory = new GrantSource("equip.armor");
        var differentId = new GrantSource("equip.helm", "Equipment");

        Assert.Equal(left, same);
        Assert.True(left == same);
        Assert.Equal(left.GetHashCode(), same.GetHashCode());

        Assert.NotEqual(left, differentCategory);
        Assert.NotEqual(left, noCategory);
        Assert.NotEqual(left, differentId);
    }

    [Fact]
    public void DefaultValue_IsInvalid()
    {
        GrantSource uninitialized = default;

        Assert.False(uninitialized.IsValid);
        Assert.Equal("<invalid>", uninitialized.ToString());
    }
}
