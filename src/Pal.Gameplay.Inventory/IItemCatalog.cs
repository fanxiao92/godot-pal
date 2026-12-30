using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.Inventory;

/// <summary>
/// Injectable read-only catalog of static item metadata, fully decoupled from runtime
/// item containers. Supports exact <see cref="ItemId"/> lookup, deterministic enumeration
/// ordered by ascending <see cref="ItemId"/>, and case-insensitive flat
/// <see cref="ItemCategory"/> filtering.
/// </summary>
public interface IItemCatalog
{
    int Count { get; }

    /// <summary>
    /// All registered entries ordered deterministically by ascending <see cref="ItemId"/>.
    /// </summary>
    IReadOnlyList<ItemCatalogEntry> Entries { get; }

    /// <summary>
    /// Distinct categories present across registered entries, ordered deterministically by
    /// <see cref="ItemCategory"/> (<see cref="StringComparer.OrdinalIgnoreCase"/>).
    /// </summary>
    IReadOnlyList<ItemCategory> Categories { get; }

    bool Contains(ItemId itemId);

    bool TryGetEntry(ItemId itemId, [NotNullWhen(true)] out ItemCatalogEntry? entry);

    ItemCatalogEntry GetEntry(ItemId itemId);

    /// <summary>
    /// Returns all entries tagged with <paramref name="category"/> (case-insensitive),
    /// ordered deterministically by ascending <see cref="ItemId"/>.
    /// </summary>
    IReadOnlyList<ItemCatalogEntry> GetByCategory(ItemCategory category);

    /// <summary>
    /// Returns all entries tagged with <paramref name="categoryName"/> (case-insensitive),
    /// ordered deterministically by ascending <see cref="ItemId"/>, or an empty list if
    /// the category name is invalid or absent.
    /// </summary>
    IReadOnlyList<ItemCatalogEntry> GetByCategory(string? categoryName);
}