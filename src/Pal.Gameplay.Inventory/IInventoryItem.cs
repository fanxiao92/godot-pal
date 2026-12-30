namespace Pal.Gameplay.Inventory;

/// <summary>
/// Minimal read-only dependency-inversion contract consumed by inventory containers.
/// Stack quantities are owned exclusively by containers rather than mutable item objects.
/// </summary>
public interface IInventoryItem
{
    /// <summary>
    /// Positive static item definition identifier.
    /// </summary>
    ItemId ItemId { get; }

    /// <summary>
    /// Maximum quantity allowed in a single slot (must be at least 1).
    /// Non-stackable unique instances declare <c>1</c>.
    /// </summary>
    int MaxStack { get; }

    /// <summary>
    /// Returns <see langword="true"/> when this item can legally merge into the same stack
    /// as <paramref name="other"/>.
    /// </summary>
    bool CanStackWith(IInventoryItem other);
}