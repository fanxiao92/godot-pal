namespace Pal.Gameplay.Inventory;

/// <summary>
/// Internal net per-slot state change produced by committing an <see cref="InventoryMutationOverlay"/>.
/// Captures the pre-commit and post-commit slot snapshots for downstream compound operations
/// and post-commit notification dispatch.
/// </summary>
internal readonly record struct InventorySlotDelta(
    int SlotIndex,
    InventoryItemStack? Before,
    InventoryItemStack? After);