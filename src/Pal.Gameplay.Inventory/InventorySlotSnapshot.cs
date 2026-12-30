namespace Pal.Gameplay.Inventory;

/// <summary>
/// Pure-memory immutable snapshot entry capturing a single occupied slot's stable
/// <see cref="SlotIndex"/>, stored <see cref="IInventoryItem"/> reference, and <see cref="Count"/>.
/// Validation is deferred to <see cref="ItemContainer.TryRestoreState"/> so externally assembled
/// snapshots can be validated atomically without throwing exceptions.
/// </summary>
public readonly record struct InventorySlotSnapshot(
    int SlotIndex,
    IInventoryItem Item,
    int Count);