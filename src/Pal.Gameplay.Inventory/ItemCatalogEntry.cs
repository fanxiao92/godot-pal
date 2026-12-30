using System.Collections.ObjectModel;

namespace Pal.Gameplay.Inventory;

/// <summary>
/// Immutable static metadata entry for an item registered in an <see cref="IItemCatalog"/>.
/// Flat categories are deduplicated case-insensitively while preserving the first declared display text.
/// </summary>
public sealed class ItemCatalogEntry
{
    private readonly ItemCategory[] _categories;
    private readonly HashSet<ItemCategory> _categorySet;

    public ItemCatalogEntry(
        ItemId itemId,
        int maxStack = 1,
        bool requiresUniqueIdentity = false,
        IEnumerable<ItemCategory>? categories = null)
    {
        if (!itemId.IsValid)
        {
            throw new ArgumentException("ItemId must be valid (positive).", nameof(itemId));
        }

        if (maxStack < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStack), maxStack, "MaxStack must be at least 1.");
        }

        if (requiresUniqueIdentity && maxStack > 1)
        {
            throw new ArgumentException(
                $"Item {itemId} requires unique identity and therefore cannot have MaxStack ({maxStack}) greater than 1.",
                nameof(maxStack));
        }

        ItemId = itemId;
        MaxStack = maxStack;
        RequiresUniqueIdentity = requiresUniqueIdentity;

        _categorySet = new HashSet<ItemCategory>();
        var list = new List<ItemCategory>();
        if (categories is not null)
        {
            var index = 0;
            foreach (var category in categories)
            {
                if (!category.IsValid)
                {
                    throw new ArgumentException(
                        $"ItemCategory at index {index} is invalid (default/uninitialized).",
                        nameof(categories));
                }

                if (_categorySet.Add(category))
                {
                    list.Add(category);
                }

                index++;
            }
        }

        _categories = list.Count == 0 ? [] : list.ToArray();
        Categories = _categories.Length == 0
            ? ReadOnlyCollection<ItemCategory>.Empty
            : Array.AsReadOnly(_categories);
    }

    internal ItemCatalogEntry(
        ItemId itemId,
        int maxStack,
        bool requiresUniqueIdentity,
        ItemCategory[] deduplicatedCategories,
        HashSet<ItemCategory> categorySet)
    {
        ItemId = itemId;
        MaxStack = maxStack;
        RequiresUniqueIdentity = requiresUniqueIdentity;
        _categories = deduplicatedCategories;
        _categorySet = categorySet;
        Categories = _categories.Length == 0
            ? ReadOnlyCollection<ItemCategory>.Empty
            : Array.AsReadOnly(_categories);
    }

    public ItemId ItemId { get; }

    public int MaxStack { get; }

    public bool RequiresUniqueIdentity { get; }

    public bool IsStackable => MaxStack > 1;

    public IReadOnlyList<ItemCategory> Categories { get; }

    public bool HasCategory(ItemCategory category)
        => category.IsValid && _categorySet.Contains(category);

    public bool HasCategory(string? categoryName)
        => ItemCategory.TryParse(categoryName, out var category) && _categorySet.Contains(category);

    public ItemCatalogEntryDescriptor ToDescriptor()
    {
        if (_categories.Length == 0)
        {
            return new ItemCatalogEntryDescriptor(ItemId.Value, MaxStack, RequiresUniqueIdentity);
        }

        var categoryNames = new string[_categories.Length];
        for (var i = 0; i < _categories.Length; i++)
        {
            categoryNames[i] = _categories[i].Value;
        }

        return new ItemCatalogEntryDescriptor(ItemId.Value, MaxStack, RequiresUniqueIdentity, categoryNames);
    }

    public override string ToString()
        => $"ItemCatalogEntry({ItemId}, MaxStack={MaxStack}, Unique={RequiresUniqueIdentity}, Categories={_categories.Length})";
}