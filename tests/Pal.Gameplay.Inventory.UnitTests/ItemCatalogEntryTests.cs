using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemCatalogEntryTests
{
    [Fact]
    public void Constructor_ValidInputs_DeduplicatesCategoriesCaseInsensitivelyAndPreservesFirstDisplayText()
    {
        var inputCategories = new List<ItemCategory>
        {
            new("Consumable"),
            new("Healing"),
            new("consumable"),
            new("HEALING"),
            new("BattleItem"),
        };

        var entry = new ItemCatalogEntry(
            new ItemId(1001),
            maxStack: 99,
            requiresUniqueIdentity: false,
            categories: inputCategories);

        // Mutating caller list after construction must not affect the entry.
        inputCategories.Clear();

        Assert.Equal(new ItemId(1001), entry.ItemId);
        Assert.Equal(99, entry.MaxStack);
        Assert.False(entry.RequiresUniqueIdentity);
        Assert.True(entry.IsStackable);
        Assert.Equal(
            ["Consumable", "Healing", "BattleItem"],
            entry.Categories.Select(c => c.Value).ToArray());

        Assert.True(entry.HasCategory(new ItemCategory("CONSUMABLE")));
        Assert.True(entry.HasCategory("healing"));
        Assert.True(entry.HasCategory("battleitem"));
        Assert.False(entry.HasCategory(new ItemCategory("Equipment")));
        Assert.False(entry.HasCategory(ItemCategory.Invalid));
        Assert.False(entry.HasCategory((string?)null));
        Assert.False(entry.HasCategory(" "));
        Assert.False(entry.HasCategory(" Consumable "));
    }

    [Fact]
    public void Constructor_UniqueIdentityItem_AllowsMaxStackOneAndReportsNonStackable()
    {
        var entry = new ItemCatalogEntry(
            new ItemId(2001),
            maxStack: 1,
            requiresUniqueIdentity: true,
            categories: [new ItemCategory("Weapon"), new ItemCategory("Sword")]);

        Assert.Equal(new ItemId(2001), entry.ItemId);
        Assert.Equal(1, entry.MaxStack);
        Assert.True(entry.RequiresUniqueIdentity);
        Assert.False(entry.IsStackable);
        Assert.Equal(["Weapon", "Sword"], entry.Categories.Select(c => c.Value).ToArray());
    }

    [Fact]
    public void Constructor_Defaults_ProduceSingleStackNonUniqueEntryWithEmptyCategories()
    {
        var entry = new ItemCatalogEntry(new ItemId(42));

        Assert.Equal(new ItemId(42), entry.ItemId);
        Assert.Equal(1, entry.MaxStack);
        Assert.False(entry.RequiresUniqueIdentity);
        Assert.False(entry.IsStackable);
        Assert.Empty(entry.Categories);
        Assert.Contains("ItemId(42)", entry.ToString());
        Assert.Empty(entry.ToDescriptor().Categories);
    }

    [Fact]
    public void Constructor_InvalidArguments_ThrowExpectedExceptions()
    {
        Assert.Throws<ArgumentException>(() => new ItemCatalogEntry(ItemId.Invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ItemCatalogEntry(new ItemId(1), maxStack: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ItemCatalogEntry(new ItemId(1), maxStack: -5));
        Assert.Throws<ArgumentException>(() => new ItemCatalogEntry(new ItemId(1), maxStack: 2, requiresUniqueIdentity: true));
        Assert.Throws<ArgumentException>(() => new ItemCatalogEntry(
            new ItemId(1),
            maxStack: 5,
            requiresUniqueIdentity: false,
            categories: [new ItemCategory("Valid"), ItemCategory.Invalid]));
    }

    [Fact]
    public void ToDescriptor_PreservesFieldsAndCategoriesAsImmutableCopy()
    {
        var entry = new ItemCatalogEntry(
            new ItemId(3001),
            maxStack: 10,
            requiresUniqueIdentity: false,
            categories: [new ItemCategory("Material"), new ItemCategory("Ore")]);

        var descriptor = entry.ToDescriptor();

        Assert.Equal(3001, descriptor.ItemId);
        Assert.Equal(10, descriptor.MaxStack);
        Assert.False(descriptor.RequiresUniqueIdentity);
        IEnumerable<string?> expected = ["Material", "Ore"];
        Assert.Equal(expected, descriptor.Categories);
    }

    [Fact]
    public void Descriptor_PreservesRawInvalidFieldsWithoutThrowingAndCopiesCategoriesDefensively()
    {
        var rawCategories = new List<string?> { "Weapon", null, "", "  padded  ", "weapon" };
        var descriptor = new ItemCatalogEntryDescriptor(
            itemId: -10,
            maxStack: 0,
            requiresUniqueIdentity: true,
            categories: rawCategories);

        rawCategories.Clear();

        Assert.Equal(-10, descriptor.ItemId);
        Assert.Equal(0, descriptor.MaxStack);
        Assert.True(descriptor.RequiresUniqueIdentity);
        IEnumerable<string?> expected = ["Weapon", null, "", "  padded  ", "weapon"];
        Assert.Equal(expected, descriptor.Categories);
    }
}