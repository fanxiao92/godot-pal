using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.Inventory;

/// <summary>
/// Strictly instance-scoped immutable in-memory implementation of <see cref="IItemCatalog"/>.
/// Rejects duplicate <see cref="ItemId"/> registrations and invalid configurations during
/// construction without ever silently overwriting earlier entries, and holds zero shared
/// static mutable state so multiple independent catalogs can coexist safely.
/// </summary>
public sealed class InMemoryItemCatalog : IItemCatalog
{
    private readonly ItemCatalogEntry[] _entries;
    private readonly Dictionary<ItemId, ItemCatalogEntry> _entriesById;
    private readonly Dictionary<ItemCategory, IReadOnlyList<ItemCatalogEntry>> _entriesByCategory;

    public InMemoryItemCatalog(IEnumerable<ItemCatalogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (!InventoryCatalogValidator.ValidateAndBuild(entries, out var built, out var report) || built is null)
        {
            throw new ArgumentException(BuildFailureMessage(report), nameof(entries));
        }

        _entries = built.Entries;
        _entriesById = built.EntriesById;
        _entriesByCategory = built.EntriesByCategory;
        Entries = WrapReadOnly(_entries);
        Categories = WrapReadOnly(built.Categories);
    }

    private InMemoryItemCatalog(InventoryCatalogValidator.BuiltCatalog built)
    {
        _entries = built.Entries;
        _entriesById = built.EntriesById;
        _entriesByCategory = built.EntriesByCategory;
        Entries = WrapReadOnly(_entries);
        Categories = WrapReadOnly(built.Categories);
    }

    public static InMemoryItemCatalog Empty { get; } = new(InventoryCatalogValidator.BuiltCatalog.Empty);

    public int Count => _entries.Length;

    public IReadOnlyList<ItemCatalogEntry> Entries { get; }

    public IReadOnlyList<ItemCategory> Categories { get; }

    public bool Contains(ItemId itemId)
        => itemId.IsValid && _entriesById.ContainsKey(itemId);

    public bool TryGetEntry(ItemId itemId, [NotNullWhen(true)] out ItemCatalogEntry? entry)
    {
        if (!itemId.IsValid)
        {
            entry = null;
            return false;
        }

        return _entriesById.TryGetValue(itemId, out entry);
    }

    public ItemCatalogEntry GetEntry(ItemId itemId)
    {
        if (TryGetEntry(itemId, out var entry))
        {
            return entry;
        }

        throw new KeyNotFoundException($"Item {itemId} is not registered in this item catalog.");
    }

    public IReadOnlyList<ItemCatalogEntry> GetByCategory(ItemCategory category)
    {
        if (!category.IsValid)
        {
            return ReadOnlyCollection<ItemCatalogEntry>.Empty;
        }

        return _entriesByCategory.TryGetValue(category, out var matches)
            ? matches
            : ReadOnlyCollection<ItemCatalogEntry>.Empty;
    }

    public IReadOnlyList<ItemCatalogEntry> GetByCategory(string? categoryName)
    {
        if (!ItemCategory.TryParse(categoryName, out var category))
        {
            return ReadOnlyCollection<ItemCatalogEntry>.Empty;
        }

        return GetByCategory(category);
    }

    public InventoryValidationReport ValidateReferences(
        IEnumerable<ItemId> references,
        string? referenceSource = null)
        => InventoryCatalogValidator.ValidateReferences(references, this, referenceSource);

    public InventoryValidationReport ValidateReferences(
        IEnumerable<int> rawItemIds,
        string? referenceSource = null)
        => InventoryCatalogValidator.ValidateReferences(rawItemIds, this, referenceSource);

    public static InMemoryItemCatalog Create(IEnumerable<ItemCatalogEntryDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        if (!InventoryCatalogValidator.ValidateAndBuild(descriptors, out var built, out var report) || built is null)
        {
            throw new ArgumentException(BuildFailureMessage(report), nameof(descriptors));
        }

        return new InMemoryItemCatalog(built);
    }

    public static bool TryCreate(
        IEnumerable<ItemCatalogEntry> entries,
        [NotNullWhen(true)] out InMemoryItemCatalog? catalog,
        out InventoryValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (InventoryCatalogValidator.ValidateAndBuild(entries, out var built, out report) && built is not null)
        {
            catalog = new InMemoryItemCatalog(built);
            return true;
        }

        catalog = null;
        return false;
    }

    public static bool TryCreate(
        IEnumerable<ItemCatalogEntryDescriptor> descriptors,
        [NotNullWhen(true)] out InMemoryItemCatalog? catalog,
        out InventoryValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        if (InventoryCatalogValidator.ValidateAndBuild(descriptors, out var built, out report) && built is not null)
        {
            catalog = new InMemoryItemCatalog(built);
            return true;
        }

        catalog = null;
        return false;
    }

    private static IReadOnlyList<T> WrapReadOnly<T>(T[] items)
        => items.Length == 0 ? ReadOnlyCollection<T>.Empty : Array.AsReadOnly(items);

    private static string BuildFailureMessage(InventoryValidationReport report)
    {
        var messages = new List<string>();
        for (var i = 0; i < report.Diagnostics.Count; i++)
        {
            var diagnostic = report.Diagnostics[i];
            if (diagnostic.Severity == InventoryValidationSeverity.Error)
            {
                messages.Add($"[{diagnostic.Code}] ({diagnostic.TargetId}): {diagnostic.Message}");
            }
        }

        return $"Invalid InMemoryItemCatalog definitions: {string.Join(" | ", messages)}";
    }
}