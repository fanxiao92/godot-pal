namespace Pal.Gameplay.Inventory;

/// <summary>
/// Categorizes the committed inventory mutation that produced an <see cref="InventoryChangedEvent"/>.
/// </summary>
public enum InventoryOperationKind
{
    /// <summary>Single-item <see cref="ItemContainer.TryAdd(IInventoryItem, int, out InventoryQuantityResult, int?, InventoryPartialMode, InventoryExecutionMode)"/> commit.</summary>
    Add = 0,

    /// <summary>Batch <see cref="ItemContainer.TryAdd(IReadOnlyCollection{InventoryItemStack}, out InventoryBatchAddResult, InventoryExecutionMode)"/> commit.</summary>
    BatchAdd = 1,

    /// <summary>Any <see cref="ItemContainer.TryRemove(ItemId, int, out InventoryQuantityResult, InventoryExecutionMode)"/> overload commit.</summary>
    Remove = 2,

    /// <summary><see cref="ItemContainer.TryMoveOrSwap"/> commit (move, compatible partial merge, or swap).</summary>
    MoveOrSwap = 3,

    /// <summary><see cref="ItemContainer.TrySplit"/> commit.</summary>
    Split = 4,

    /// <summary><see cref="ItemContainer.TryCompact"/> commit.</summary>
    Compact = 5,

    /// <summary>Source-container side of a cross-container <see cref="ItemContainer.TryTransfer(ItemContainer, int, int, out InventoryTransferResult, int?, InventoryPartialMode, InventoryExecutionMode)"/> commit.</summary>
    TransferOut = 6,

    /// <summary>Target-container side of a cross-container <see cref="ItemContainer.TryTransfer(ItemContainer, int, int, out InventoryTransferResult, int?, InventoryPartialMode, InventoryExecutionMode)"/> commit.</summary>
    TransferIn = 7,

    /// <summary><see cref="ItemContainer.TryExchange"/> commit.</summary>
    Exchange = 8,
}