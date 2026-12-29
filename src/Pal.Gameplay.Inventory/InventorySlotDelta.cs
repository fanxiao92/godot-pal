namespace Pal.Gameplay.Inventory;

/// <summary>
/// Net per-slot state change produced by committing an <see cref="ItemContainer"/> mutation.
/// Captures the immutable pre-commit and post-commit slot snapshots for post-commit notifications.
/// </summary>
public readonly record struct InventorySlotDelta(
    int SlotIndex,
    InventoryItemStack? Before,
    InventoryItemStack? After);