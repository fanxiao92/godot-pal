using System.Collections.ObjectModel;

namespace Pal.Gameplay.Inventory;

/// <summary>
/// Unvalidated immutable raw configuration entry for an item catalog definition, used by
/// offline/static validators and tooling to report all configuration errors in a single pass
/// without throwing on the first invalid field.
/// </summary>
public sealed class ItemCatalogEntryDescriptor
{
    public ItemCatalogEntryDescriptor(
        int itemId,
        int maxStack = 1,
        bool requiresUniqueIdentity = false,
        IEnumerable<string?>? categories = null)
    {
        ItemId = itemId;
        MaxStack = maxStack;
        RequiresUniqueIdentity = requiresUniqueIdentity;
        Categories = CopyRawCategories(categories);
    }

    public int ItemId { get; }

    public int MaxStack { get; }

    public bool RequiresUniqueIdentity { get; }

    public IReadOnlyList<string?> Categories { get; }

    private static IReadOnlyList<string?> CopyRawCategories(IEnumerable<string?>? categories)
    {
        if (categories is null)
        {
            return ReadOnlyCollection<string?>.Empty;
        }

        var list = new List<string?>();
        foreach (var category in categories)
        {
            list.Add(category);
        }

        return list.Count == 0
            ? ReadOnlyCollection<string?>.Empty
            : Array.AsReadOnly(list.ToArray());
    }
}