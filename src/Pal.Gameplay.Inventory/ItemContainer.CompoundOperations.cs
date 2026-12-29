namespace Pal.Gameplay.Inventory;

public sealed partial class ItemContainer
{
    /// <summary>
    /// Moves, merges compatible partial stacks (leaving any overflow in the source slot), or
    /// atomically swaps incompatible/full/non-stackable slots within this container.
    /// Rejects <paramref name="fromSlotIndex"/> == <paramref name="toSlotIndex"/>, empty source slots,
    /// and out-of-range slot indices with zero state mutation.
    /// </summary>
    public bool TryMoveOrSwap(
        int fromSlotIndex,
        int toSlotIndex,
        out InventoryOperationResult result,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);

        if (!IsValidSourceSlot(fromSlotIndex))
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.SlotOutOfRange,
                "Source SlotIndex is outside the addressable slot range.",
                executionMode);
            return false;
        }

        if (!IsValidTargetSlot(toSlotIndex))
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.SlotOutOfRange,
                IsBounded
                    ? "Target SlotIndex exceeds bounded container capacity."
                    : "Target SlotIndex on an unbounded container must be in [0, SlotCount].",
                executionMode);
            return false;
        }

        if (fromSlotIndex == toSlotIndex)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.SameSlot,
                "Source and target SlotIndex must be distinct.",
                executionMode);
            return false;
        }

        var sourceCell = _slots[fromSlotIndex];
        if (sourceCell.IsEmpty)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.SlotEmpty,
                "Source slot is empty.",
                executionMode);
            return false;
        }

        var targetCell = GetSlotCellRaw(toSlotIndex);
        var overlay = CreateOverlay();

        if (targetCell.IsEmpty)
        {
            overlay.SetSlot(fromSlotIndex, SlotCell.Empty);
            overlay.SetSlot(toSlotIndex, sourceCell);
        }
        else if (CanStack(targetCell.Item!, sourceCell.Item!) && targetCell.Count < targetCell.Item!.MaxStack)
        {
            int headroom = targetCell.Item!.MaxStack - targetCell.Count;
            int moved = Math.Min(sourceCell.Count, headroom);
            int remaining = sourceCell.Count - moved;

            overlay.SetSlot(toSlotIndex, new SlotCell(targetCell.Item!, targetCell.Count + moved));
            overlay.SetSlot(fromSlotIndex, remaining == 0 ? SlotCell.Empty : new SlotCell(sourceCell.Item!, remaining));
        }
        else
        {
            overlay.SetSlot(fromSlotIndex, targetCell);
            overlay.SetSlot(toSlotIndex, sourceCell);
        }

        result = InventoryOperationResult.Success(executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.MoveOrSwap);
        }

        return true;
    }

    /// <summary>
    /// Splits <paramref name="count"/> units from a stackable source slot (<c>0 &lt; count &lt; source.Count</c>)
    /// into either the lowest available empty slot (or appended slot for unbounded containers) or an explicit
    /// empty/compatible target slot with full headroom for <paramref name="count"/>.
    /// Fails atomically with zero state mutation if any precondition is not met.
    /// </summary>
    public bool TrySplit(
        int fromSlotIndex,
        int count,
        out InventoryQuantityResult result,
        int? targetSlotIndex = null,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);

        int safeRequested = count > 0 ? count : 0;

        if (!IsValidSourceSlot(fromSlotIndex))
        {
            result = InventoryQuantityResult.Failure(
                InventoryFailureReason.SlotOutOfRange,
                safeRequested,
                "Source SlotIndex is outside the addressable slot range.",
                executionMode);
            return false;
        }

        var sourceCell = _slots[fromSlotIndex];
        if (sourceCell.IsEmpty)
        {
            result = InventoryQuantityResult.Failure(
                InventoryFailureReason.SlotEmpty,
                safeRequested,
                "Source slot is empty.",
                executionMode);
            return false;
        }

        if (sourceCell.Item!.MaxStack <= 1)
        {
            result = InventoryQuantityResult.Failure(
                InventoryFailureReason.NotStackable,
                safeRequested,
                "Non-stackable items cannot be split.",
                executionMode);
            return false;
        }

        if (count <= 0 || count >= sourceCell.Count)
        {
            result = InventoryQuantityResult.Failure(
                InventoryFailureReason.InvalidSplitCount,
                safeRequested,
                "Split count must satisfy 0 < count < source.Count.",
                executionMode);
            return false;
        }

        var overlay = CreateOverlay();

        if (targetSlotIndex.HasValue)
        {
            int toSlot = targetSlotIndex.Value;
            if (!IsValidTargetSlot(toSlot))
            {
                result = InventoryQuantityResult.Failure(
                    InventoryFailureReason.SlotOutOfRange,
                    count,
                    IsBounded
                        ? "Target SlotIndex exceeds bounded container capacity."
                        : "Target SlotIndex on an unbounded container must be in [0, SlotCount].",
                    executionMode);
                return false;
            }

            if (toSlot == fromSlotIndex)
            {
                result = InventoryQuantityResult.Failure(
                    InventoryFailureReason.SameSlot,
                    count,
                    "Source and target SlotIndex must be distinct.",
                    executionMode);
                return false;
            }

            var targetCell = GetSlotCellRaw(toSlot);
            if (targetCell.IsEmpty)
            {
                overlay.SetSlot(fromSlotIndex, new SlotCell(sourceCell.Item!, sourceCell.Count - count));
                overlay.SetSlot(toSlot, new SlotCell(sourceCell.Item!, count));
            }
            else
            {
                if (!CanStack(targetCell.Item!, sourceCell.Item!))
                {
                    result = InventoryQuantityResult.Failure(
                        InventoryFailureReason.IncompatibleItems,
                        count,
                        "Target slot is occupied by an incompatible item.",
                        executionMode);
                    return false;
                }

                int headroom = targetCell.Item!.MaxStack - targetCell.Count;
                if (headroom < count)
                {
                    result = InventoryQuantityResult.Failure(
                        InventoryFailureReason.InsufficientCapacity,
                        count,
                        "Target slot does not have enough remaining capacity for the full split count.",
                        executionMode);
                    return false;
                }

                overlay.SetSlot(fromSlotIndex, new SlotCell(sourceCell.Item!, sourceCell.Count - count));
                overlay.SetSlot(toSlot, new SlotCell(targetCell.Item!, targetCell.Count + count));
            }
        }
        else
        {
            if (!overlay.TryAllocateLowestEmptySlot(out int emptySlot))
            {
                result = InventoryQuantityResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    count,
                    "Container has no empty slot available for the split stack.",
                    executionMode);
                return false;
            }

            overlay.SetSlot(fromSlotIndex, new SlotCell(sourceCell.Item!, sourceCell.Count - count));
            overlay.SetSlot(emptySlot, new SlotCell(sourceCell.Item!, count));
        }

        result = InventoryQuantityResult.Success(count, count, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.Split);
        }

        return true;
    }

    /// <summary>
    /// Deterministically compacts occupied slots toward the lowest slot indices in ascending order,
    /// optionally merging compatible partial stacks along the way as a single atomic commit.
    /// Returns <see langword="false"/> with <see cref="InventoryFailureReason.NoChange"/> and zero
    /// mutation when the container is already in the requested compacted state.
    /// </summary>
    public bool TryCompact(
        out InventoryOperationResult result,
        bool mergeCompatibleStacks = false,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);

        if (_occupiedSlotCount == 0)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.NoChange,
                "Container is empty and already compact.",
                executionMode);
            return false;
        }

        var compacted = new List<SlotCell>(_occupiedSlotCount);
        for (int i = 0; i < _slots.Count; i++)
        {
            var cell = _slots[i];
            if (cell.IsEmpty)
            {
                continue;
            }

            if (!mergeCompatibleStacks || cell.Item!.MaxStack <= 1)
            {
                compacted.Add(cell);
                continue;
            }

            int remaining = cell.Count;
            for (int j = 0; j < compacted.Count && remaining > 0; j++)
            {
                var target = compacted[j];
                if (!CanStack(target.Item!, cell.Item!))
                {
                    continue;
                }

                int headroom = target.Item!.MaxStack - target.Count;
                if (headroom <= 0)
                {
                    continue;
                }

                int add = Math.Min(remaining, headroom);
                compacted[j] = new SlotCell(target.Item!, target.Count + add);
                remaining -= add;
            }

            if (remaining > 0)
            {
                compacted.Add(new SlotCell(cell.Item!, remaining));
            }
        }

        var overlay = CreateOverlay();
        for (int i = 0; i < compacted.Count; i++)
        {
            overlay.SetSlot(i, compacted[i]);
        }

        for (int i = compacted.Count; i < _slots.Count; i++)
        {
            overlay.SetSlot(i, SlotCell.Empty);
        }

        if (!overlay.HasWrites)
        {
            result = InventoryOperationResult.Failure(
                InventoryFailureReason.NoChange,
                "Container is already compact.",
                executionMode);
            return false;
        }

        result = InventoryOperationResult.Success(executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.Compact);
        }

        return true;
    }

    /// <summary>
    /// Transfers up to <paramref name="count"/> units from <paramref name="sourceSlotIndex"/> in this
    /// container to <paramref name="target"/> (either into <paramref name="targetSlotIndex"/> or using
    /// automatic placement). Defaults to <see cref="InventoryPartialMode.AllOrNothing"/>; under
    /// <see cref="InventoryPartialMode.AllowPartial"/>, atomically transfers
    /// <c>min(sourceAvailable, targetCapacity)</c> units (at least 1) with strict total conservation.
    /// </summary>
    public bool TryTransfer(
        ItemContainer target,
        int sourceSlotIndex,
        int count,
        out InventoryTransferResult result,
        int? targetSlotIndex = null,
        InventoryPartialMode partialMode = InventoryPartialMode.AllOrNothing,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidPartialMode(partialMode);
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);

        int safeRequested = count > 0 ? count : 0;

        if (!TryValidateTransferTarget(target, safeRequested, partialMode, executionMode, out result))
        {
            return false;
        }

        if (count <= 0)
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.InvalidArgument,
                requestedQuantity: 0,
                partialMode: partialMode,
                message: "Transfer count must be greater than zero.",
                executionMode: executionMode);
            return false;
        }

        if (!IsValidSourceSlot(sourceSlotIndex))
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.SlotOutOfRange,
                count,
                partialMode,
                "Source SlotIndex is outside the addressable slot range.",
                executionMode);
            return false;
        }

        var sourceCell = _slots[sourceSlotIndex];
        if (sourceCell.IsEmpty)
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.SlotEmpty,
                count,
                partialMode,
                "Source slot is empty.",
                executionMode);
            return false;
        }

        int maxFromSource = Math.Min(count, sourceCell.Count);
        if (partialMode == InventoryPartialMode.AllOrNothing && maxFromSource < count)
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.InsufficientQuantity,
                count,
                partialMode,
                "Source slot does not contain enough items for the requested transfer.",
                executionMode);
            return false;
        }

        var item = sourceCell.Item!;
        if (item.MaxStack == 1 && target.ContainsNonStackableReferenceInternal(item))
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.DuplicateInstanceReference,
                count,
                partialMode,
                "The target container already holds this non-stackable item instance.",
                executionMode);
            return false;
        }

        var sourceOverlay = CreateOverlay();
        var targetOverlay = target.CreateOverlay();
        int applied;

        if (targetSlotIndex.HasValue)
        {
            int toSlot = targetSlotIndex.Value;
            if (!target.IsValidTargetSlot(toSlot))
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.SlotOutOfRange,
                    count,
                    partialMode,
                    target.IsBounded
                        ? "Target SlotIndex exceeds bounded container capacity."
                        : "Target SlotIndex on an unbounded container must be in [0, SlotCount].",
                    executionMode);
                return false;
            }

            var existing = targetOverlay.GetSlot(toSlot);
            long maxAllowedByTotal = int.MaxValue - targetOverlay.GetEffectiveTotalCount(item.ItemId);
            int headroom;
            IInventoryItem storedItem;
            int baseCount;

            if (existing.IsEmpty)
            {
                headroom = (int)Math.Min(item.MaxStack, Math.Max(0L, maxAllowedByTotal));
                storedItem = item;
                baseCount = 0;
            }
            else
            {
                if (!CanStack(existing.Item!, item))
                {
                    var reason = item.MaxStack == 1
                        ? InventoryFailureReason.SlotOccupied
                        : InventoryFailureReason.IncompatibleItems;
                    result = InventoryTransferResult.Failure(
                        reason,
                        count,
                        partialMode,
                        "Target slot is occupied by an incompatible item.",
                        executionMode);
                    return false;
                }

                int stackHeadroom = existing.Item!.MaxStack - existing.Count;
                headroom = (int)Math.Min(stackHeadroom, Math.Max(0L, maxAllowedByTotal));
                storedItem = existing.Item!;
                baseCount = existing.Count;
            }

            if (headroom <= 0)
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    count,
                    partialMode,
                    "Target slot has no remaining capacity.",
                    executionMode);
                return false;
            }

            applied = Math.Min(maxFromSource, headroom);
            if (applied < count && partialMode == InventoryPartialMode.AllOrNothing)
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    count,
                    partialMode,
                    "Target slot cannot accommodate the full requested transfer quantity.",
                    executionMode);
                return false;
            }

            targetOverlay.SetSlot(toSlot, new SlotCell(storedItem, baseCount + applied));
        }
        else
        {
            applied = targetOverlay.SimulateAutoAdd(item, maxFromSource);
            if (applied < count && partialMode == InventoryPartialMode.AllOrNothing)
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    count,
                    partialMode,
                    "Target container does not have enough capacity for the requested transfer.",
                    executionMode);
                return false;
            }

            if (applied == 0)
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    count,
                    partialMode,
                    "Target container cannot accept any units of the requested item.",
                    executionMode);
                return false;
            }
        }

        int nextSourceCount = sourceCell.Count - applied;
        sourceOverlay.SetSlot(
            sourceSlotIndex,
            nextSourceCount == 0 ? SlotCell.Empty : new SlotCell(item, nextSourceCount));

        result = InventoryTransferResult.Success(count, applied, partialMode, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitDualOverlaysAndNotify(this, sourceOverlay, target, targetOverlay);
        }

        return true;
    }

    /// <summary>
    /// Transfers up to <paramref name="count"/> units matching <paramref name="itemId"/> from this
    /// container to <paramref name="target"/>, draining source stacks in descending <c>SlotIndex</c>
    /// order so trailing stacks clear first. Ensures the exact item instances deducted from source
    /// match those placed into target, with strict total conservation.
    /// </summary>
    public bool TryTransfer(
        ItemContainer target,
        ItemId itemId,
        int count,
        out InventoryTransferResult result,
        InventoryPartialMode partialMode = InventoryPartialMode.AllOrNothing,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidPartialMode(partialMode);
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);

        int safeRequested = count > 0 ? count : 0;

        if (!TryValidateTransferTarget(target, safeRequested, partialMode, executionMode, out result))
        {
            return false;
        }

        if (!itemId.IsValid)
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.InvalidArgument,
                safeRequested,
                partialMode,
                "ItemId must be valid (positive).",
                executionMode);
            return false;
        }

        if (count <= 0)
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.InvalidArgument,
                requestedQuantity: 0,
                partialMode: partialMode,
                message: "Transfer count must be greater than zero.",
                executionMode: executionMode);
            return false;
        }

        int totalAvailable = GetTotalCount(itemId);
        if (totalAvailable == 0 || (partialMode == InventoryPartialMode.AllOrNothing && totalAvailable < count))
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.InsufficientQuantity,
                count,
                partialMode,
                "Source container does not contain enough items of the requested ItemId.",
                executionMode);
            return false;
        }

        var sourceOverlay = CreateOverlay();
        var targetOverlay = target.CreateOverlay();
        var candidateSlots = sourceOverlay.GetEffectiveSlotIndicesForItemId(itemId);

        int remaining = count;
        int applied = 0;
        bool encounteredDuplicateRef = false;

        for (int i = candidateSlots.Count - 1; i >= 0 && remaining > 0; i--)
        {
            int slotIdx = candidateSlots[i];
            var cell = sourceOverlay.GetSlot(slotIdx);
            if (cell.IsEmpty)
            {
                continue;
            }

            var item = cell.Item!;
            if (item.MaxStack == 1 && targetOverlay.ContainsNonStackableReference(item))
            {
                encounteredDuplicateRef = true;
                continue;
            }

            int want = Math.Min(remaining, cell.Count);
            int added = targetOverlay.SimulateAutoAdd(item, want);
            if (added <= 0)
            {
                continue;
            }

            int nextCount = cell.Count - added;
            sourceOverlay.SetSlot(slotIdx, nextCount == 0 ? SlotCell.Empty : new SlotCell(item, nextCount));
            applied += added;
            remaining -= added;
        }

        if ((partialMode == InventoryPartialMode.AllOrNothing && applied < count) || applied == 0)
        {
            var reason = encounteredDuplicateRef
                ? InventoryFailureReason.DuplicateInstanceReference
                : InventoryFailureReason.InsufficientCapacity;
            string message = encounteredDuplicateRef
                ? "Target container already holds one or more matching non-stackable item instances."
                : "Target container does not have enough capacity for the requested transfer.";

            result = InventoryTransferResult.Failure(reason, count, partialMode, message, executionMode);
            return false;
        }

        result = InventoryTransferResult.Success(count, applied, partialMode, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitDualOverlaysAndNotify(this, sourceOverlay, target, targetOverlay);
        }

        return true;
    }

    /// <summary>
    /// Transfers a specific non-stackable item instance (<c>MaxStack == 1</c>) matched by object
    /// reference equality from this container to <paramref name="target"/> (into an optional explicit
    /// empty <paramref name="targetSlotIndex"/> or the lowest available empty slot).
    /// </summary>
    public bool TryTransfer(
        ItemContainer target,
        IInventoryItem item,
        out InventoryTransferResult result,
        int? targetSlotIndex = null,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);

        if (!TryValidateTransferTarget(
            target,
            requestedQuantity: 1,
            InventoryPartialMode.AllOrNothing,
            executionMode,
            out result))
        {
            return false;
        }

        if (!TryValidateItem(item, out string? itemError))
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.InvalidItem,
                requestedQuantity: 1,
                InventoryPartialMode.AllOrNothing,
                itemError,
                executionMode);
            return false;
        }

        if (item.MaxStack > 1)
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.InvalidArgument,
                requestedQuantity: 1,
                InventoryPartialMode.AllOrNothing,
                "Reference-based TryTransfer only supports non-stackable items (MaxStack == 1).",
                executionMode);
            return false;
        }

        if (!TryGetNonStackableSlotInternal(item, out int sourceSlotIndex))
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.InsufficientQuantity,
                requestedQuantity: 1,
                InventoryPartialMode.AllOrNothing,
                "The specified non-stackable item instance is not present in the source container.",
                executionMode);
            return false;
        }

        if (target.ContainsNonStackableReferenceInternal(item))
        {
            result = InventoryTransferResult.Failure(
                InventoryFailureReason.DuplicateInstanceReference,
                requestedQuantity: 1,
                InventoryPartialMode.AllOrNothing,
                "The specified non-stackable item instance is already present in the target container.",
                executionMode);
            return false;
        }

        var sourceOverlay = CreateOverlay();
        var targetOverlay = target.CreateOverlay();

        if (targetSlotIndex.HasValue)
        {
            int toSlot = targetSlotIndex.Value;
            if (!target.IsValidTargetSlot(toSlot))
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.SlotOutOfRange,
                    requestedQuantity: 1,
                    InventoryPartialMode.AllOrNothing,
                    target.IsBounded
                        ? "Target SlotIndex exceeds bounded container capacity."
                        : "Target SlotIndex on an unbounded container must be in [0, SlotCount].",
                    executionMode);
                return false;
            }

            if (!targetOverlay.GetSlot(toSlot).IsEmpty)
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.SlotOccupied,
                    requestedQuantity: 1,
                    InventoryPartialMode.AllOrNothing,
                    "Target slot is already occupied.",
                    executionMode);
                return false;
            }

            if (targetOverlay.GetEffectiveTotalCount(item.ItemId) >= int.MaxValue)
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    requestedQuantity: 1,
                    InventoryPartialMode.AllOrNothing,
                    "Target container cannot exceed Int32.MaxValue total count for this ItemId.",
                    executionMode);
                return false;
            }

            targetOverlay.SetSlot(toSlot, new SlotCell(item, 1));
        }
        else
        {
            int added = targetOverlay.SimulateAutoAdd(item, 1);
            if (added < 1)
            {
                result = InventoryTransferResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    requestedQuantity: 1,
                    InventoryPartialMode.AllOrNothing,
                    "Target container does not have an empty slot for this item.",
                    executionMode);
                return false;
            }
        }

        sourceOverlay.SetSlot(sourceSlotIndex, SlotCell.Empty);

        result = InventoryTransferResult.Success(1, 1, InventoryPartialMode.AllOrNothing, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitDualOverlaysAndNotify(this, sourceOverlay, target, targetOverlay);
        }

        return true;
    }

    private bool TryValidateTransferTarget(
        ItemContainer? target,
        int requestedQuantity,
        InventoryPartialMode partialMode,
        InventoryExecutionMode executionMode,
        out InventoryTransferResult failureResult)
    {
        if (target is null)
        {
            failureResult = InventoryTransferResult.Failure(
                InventoryFailureReason.InvalidArgument,
                requestedQuantity,
                partialMode,
                "Target container cannot be null.",
                executionMode);
            return false;
        }

        if (ReferenceEquals(this, target))
        {
            failureResult = InventoryTransferResult.Failure(
                InventoryFailureReason.SameContainer,
                requestedQuantity,
                partialMode,
                "Source and target containers must be distinct.",
                executionMode);
            return false;
        }

        failureResult = default;
        return true;
    }

    private static void CommitDualOverlaysAndNotify(
        ItemContainer source,
        InventoryMutationOverlay sourceOverlay,
        ItemContainer target,
        InventoryMutationOverlay targetOverlay)
    {
        var (sourceDeltas, targetDeltas) = CommitDualOverlays(source, sourceOverlay, target, targetOverlay);
        bool dispatchSource = sourceDeltas.Count > 0 && source.HasSubscribersInternal;
        bool dispatchTarget = targetDeltas.Count > 0 && (target.HasSubscribersInternal || dispatchSource);

        if (dispatchSource && dispatchTarget)
        {
            var sourceEvent = InventoryChangedEvent.CreateTrusted(source.ContainerId, InventoryOperationKind.TransferOut, sourceDeltas);
            var targetEvent = InventoryChangedEvent.CreateTrusted(target.ContainerId, InventoryOperationKind.TransferIn, targetDeltas);
            InventoryDispatchCoordinator.EnqueueAndDrain(
                source.CreateDispatchItem(sourceEvent),
                target.CreateDispatchItem(targetEvent));
        }
        else if (dispatchSource)
        {
            var sourceEvent = InventoryChangedEvent.CreateTrusted(source.ContainerId, InventoryOperationKind.TransferOut, sourceDeltas);
            InventoryDispatchCoordinator.EnqueueAndDrain(source.CreateDispatchItem(sourceEvent));
        }
        else if (dispatchTarget)
        {
            var targetEvent = InventoryChangedEvent.CreateTrusted(target.ContainerId, InventoryOperationKind.TransferIn, targetDeltas);
            InventoryDispatchCoordinator.EnqueueAndDrain(target.CreateDispatchItem(targetEvent));
        }
    }

    private static (IReadOnlyList<InventorySlotDelta> SourceDeltas, IReadOnlyList<InventorySlotDelta> TargetDeltas) CommitDualOverlays(
        ItemContainer source,
        InventoryMutationOverlay sourceOverlay,
        ItemContainer target,
        InventoryMutationOverlay targetOverlay)
    {
        var sourceDeltas = source.CommitOverlay(sourceOverlay);
        var targetDeltas = target.CommitOverlay(targetOverlay);
        return (sourceDeltas, targetDeltas);
    }

    private bool IsValidSourceSlot(int slotIndex)
        => slotIndex >= 0 && slotIndex < _slots.Count;

    private bool IsValidTargetSlot(int slotIndex)
    {
        if (slotIndex < 0)
        {
            return false;
        }

        return IsBounded
            ? slotIndex < Capacity!.Value
            : slotIndex <= _slots.Count;
    }
}
