namespace Pal.Gameplay.Inventory;

public sealed partial class ItemContainer
{
    /// <summary>
    /// Atomically removes <paramref name="removeCount"/> units from <paramref name="sourceSlotIndex"/>
    /// and places <paramref name="incomingCount"/> units of <paramref name="incomingItem"/> within this
    /// container under strict all-or-nothing semantics.
    /// When <paramref name="removeCount"/> empties <paramref name="sourceSlotIndex"/>, up to
    /// <see cref="IInventoryItem.MaxStack"/> units of <paramref name="incomingItem"/> are placed directly
    /// into the vacated slot first and any remainder spills via standard auto-add placement.
    /// When <paramref name="removeCount"/> leaves the source slot occupied, all incoming units are placed
    /// via standard auto-add placement.
    /// </summary>
    public bool TryExchange(
        int sourceSlotIndex,
        int removeCount,
        IInventoryItem incomingItem,
        int incomingCount,
        out InventoryOperationResult result,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryEnumGuards.ThrowIfInvalidExecutionMode(executionMode);

        if (!IsValidSourceSlot(sourceSlotIndex))
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.SlotOutOfRange,
                "Source SlotIndex is outside the addressable slot range.",
                executionMode);
            return false;
        }

        var sourceCell = _slots[sourceSlotIndex];
        if (sourceCell.IsEmpty)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.SlotEmpty,
                "Source slot is empty.",
                executionMode);
            return false;
        }

        if (removeCount <= 0)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.InvalidArgument,
                "Remove count must be greater than zero.",
                executionMode);
            return false;
        }

        if (removeCount > sourceCell.Count)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.InsufficientQuantity,
                "Source slot does not contain enough items.",
                executionMode);
            return false;
        }

        if (!TryValidateItem(incomingItem, out string? itemError))
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.InvalidItem,
                itemError,
                executionMode);
            return false;
        }

        if (incomingCount <= 0)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.InvalidArgument,
                "Incoming count must be greater than zero.",
                executionMode);
            return false;
        }

        if (incomingItem.MaxStack == 1 && incomingCount > 1)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.NotStackable,
                "Non-stackable items cannot be added with count greater than 1.",
                executionMode);
            return false;
        }

        bool vacatesSource = removeCount == sourceCell.Count;
        if (vacatesSource
            && incomingCount == sourceCell.Count
            && ReferenceEquals(sourceCell.Item, incomingItem))
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.NoChange,
                "Exchange would leave the source slot unchanged.",
                executionMode);
            return false;
        }

        var overlay = CreateOverlay();
        overlay.SetSlot(
            sourceSlotIndex,
            vacatesSource ? SlotCell.Empty : new SlotCell(sourceCell.Item!, sourceCell.Count - removeCount));

        if (incomingItem.MaxStack == 1 && overlay.ContainsNonStackableReference(incomingItem))
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.DuplicateInstanceReference,
                "This non-stackable item instance is already stored in another slot of the container.",
                executionMode);
            return false;
        }

        long projectedIncomingTotal = overlay.GetEffectiveTotalCount(incomingItem.ItemId) + incomingCount;
        if (projectedIncomingTotal > int.MaxValue)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.InsufficientCapacity,
                "Exchange would cause the total count for the incoming ItemId to exceed Int32.MaxValue.",
                executionMode);
            return false;
        }

        if (vacatesSource)
        {
            int directCount = Math.Min(incomingCount, incomingItem.MaxStack);
            overlay.SetSlot(sourceSlotIndex, new SlotCell(incomingItem, directCount));

            int remaining = incomingCount - directCount;
            if (remaining > 0)
            {
                int spilled = overlay.SimulateAutoAdd(incomingItem, remaining);
                if (spilled < remaining)
                {
                    result = InventoryOperationResult.Failure(
                        InventoryFailureReason.InsufficientCapacity,
                        "Container does not have enough capacity to hold the incoming items.",
                        executionMode);
                    return false;
                }
            }
        }
        else
        {
            int applied = overlay.SimulateAutoAdd(incomingItem, incomingCount);
            if (applied < incomingCount)
            {
                result = InventoryOperationResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    "Container does not have enough capacity to hold the incoming items.",
                    executionMode);
                return false;
            }
        }

        if (!HasNetSlotChange(overlay))
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.NoChange,
                "Exchange would leave all container slots unchanged.",
                executionMode);
            return false;
        }

        result = InventoryOperationResult.Success(executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.Exchange);
        }

        return true;
    }

    private bool HasNetSlotChange(InventoryMutationOverlay overlay)
    {
        foreach (var pair in overlay.Writes)
        {
            if (!GetSlotCellRaw(pair.Key).SameAs(pair.Value))
            {
                return true;
            }
        }

        return false;
    }
}