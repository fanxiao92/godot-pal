using System.Collections.ObjectModel;

namespace Pal.Gameplay.Inventory;

public sealed partial class ItemContainer
{
    /// <summary>
    /// Exports an immutable pure-memory runtime state snapshot of this container, preserving
    /// <see cref="ContainerId"/>, <see cref="CapacityMode"/>, <see cref="Capacity"/>, and all
    /// occupied slots in strictly ascending <see cref="InventorySlotSnapshot.SlotIndex"/> order
    /// without compacting sparse holes.
    /// </summary>
    public InventoryContainerSnapshot ExportState()
    {
        if (_occupiedSlotCount == 0)
        {
            return new InventoryContainerSnapshot(
                ContainerId,
                CapacityMode,
                Capacity,
                ReadOnlyCollection<InventorySlotSnapshot>.Empty);
        }

        var snapshots = new InventorySlotSnapshot[_occupiedSlotCount];
        int writeIndex = 0;
        for (int i = 0; i < _slots.Count; i++)
        {
            var cell = _slots[i];
            if (!cell.IsEmpty)
            {
                snapshots[writeIndex++] = new InventorySlotSnapshot(i, cell.Item!, cell.Count);
            }
        }

        return new InventoryContainerSnapshot(
            ContainerId,
            CapacityMode,
            Capacity,
            Array.AsReadOnly(snapshots));
    }

    /// <summary>
    /// Validates and atomically replaces this container's entire runtime state from
    /// <paramref name="snapshot"/> in a strictly silent manner (emitting zero
    /// <see cref="InventoryChangedEvent"/> notifications). If validation fails, the existing
    /// container state remains completely unchanged.
    /// </summary>
    public bool TryRestoreState(InventoryContainerSnapshot snapshot, out InventoryOperationResult result)
    {
        if (!TryValidateRestoreSnapshot(
            snapshot,
            out var sortedSlots,
            out var totalsByItemId,
            out int targetSlotCount,
            out var failureReason,
            out string? failureMessage))
        {
            result = InventoryOperationResult.Failure(
                failureReason,
                failureMessage,
                InventoryExecutionMode.Commit);
            return false;
        }

        ApplyValidatedRestoreSilently(sortedSlots, totalsByItemId, targetSlotCount);
        result = InventoryOperationResult.Success(InventoryExecutionMode.Commit);
        return true;
    }

    private bool TryValidateRestoreSnapshot(
        InventoryContainerSnapshot? snapshot,
        out InventorySlotSnapshot[] sortedSlots,
        out Dictionary<ItemId, int> totalsByItemId,
        out int targetSlotCount,
        out InventoryFailureReason failureReason,
        out string? failureMessage)
    {
        sortedSlots = [];
        totalsByItemId = [];
        targetSlotCount = 0;

        if (snapshot is null)
        {
            failureReason = InventoryFailureReason.InvalidSnapshot;
            failureMessage = "Snapshot cannot be null.";
            return false;
        }

        if (snapshot.ContainerId != ContainerId)
        {
            failureReason = InventoryFailureReason.InvalidSnapshot;
            failureMessage = $"Snapshot ContainerId '{snapshot.ContainerId}' does not match target container '{ContainerId}'.";
            return false;
        }

        if (snapshot.CapacityMode != CapacityMode)
        {
            failureReason = InventoryFailureReason.InvalidSnapshot;
            failureMessage = $"Snapshot CapacityMode '{snapshot.CapacityMode}' does not match target container '{CapacityMode}'.";
            return false;
        }

        if (snapshot.Capacity != Capacity)
        {
            failureReason = InventoryFailureReason.InvalidSnapshot;
            failureMessage = $"Snapshot Capacity '{snapshot.Capacity}' does not match target container '{Capacity}'.";
            return false;
        }

        var sourceSlots = snapshot.Slots;
        if (sourceSlots is null)
        {
            failureReason = InventoryFailureReason.InvalidSnapshot;
            failureMessage = "Snapshot Slots cannot be null.";
            return false;
        }

        int slotCount = sourceSlots.Count;
        var stagedSlots = slotCount == 0 ? [] : new InventorySlotSnapshot[slotCount];
        var seenSlotIndices = slotCount == 0 ? null : new HashSet<int>(slotCount);
        HashSet<IInventoryItem>? seenNonStackables = null;
        var runningTotals = slotCount == 0 ? null : new Dictionary<ItemId, long>();

        for (int i = 0; i < slotCount; i++)
        {
            var entry = sourceSlots[i];
            int slotIndex = entry.SlotIndex;

            if (slotIndex < 0)
            {
                failureReason = InventoryFailureReason.SlotOutOfRange;
                failureMessage = $"Snapshot Slots[{i}] has a negative SlotIndex ({slotIndex}).";
                return false;
            }

            if (IsBounded)
            {
                if (slotIndex >= Capacity!.Value)
                {
                    failureReason = InventoryFailureReason.SlotOutOfRange;
                    failureMessage = $"Snapshot Slots[{i}] SlotIndex ({slotIndex}) exceeds bounded capacity ({Capacity!.Value}).";
                    return false;
                }
            }
            else if (slotIndex == int.MaxValue)
            {
                failureReason = InventoryFailureReason.SlotOutOfRange;
                failureMessage = $"Snapshot Slots[{i}] SlotIndex ({slotIndex}) exceeds addressable unbounded slot range.";
                return false;
            }

            if (!seenSlotIndices!.Add(slotIndex))
            {
                failureReason = InventoryFailureReason.InvalidSnapshot;
                failureMessage = $"Snapshot contains duplicate SlotIndex ({slotIndex}).";
                return false;
            }

            if (!TryValidateItem(entry.Item, out string? itemError))
            {
                failureReason = InventoryFailureReason.InvalidItem;
                failureMessage = $"Snapshot Slots[{i}] has an invalid item: {itemError}";
                return false;
            }

            if (entry.Count <= 0 || entry.Count > entry.Item.MaxStack)
            {
                failureReason = InventoryFailureReason.InvalidSnapshot;
                failureMessage = $"Snapshot Slots[{i}] Count ({entry.Count}) must be within [1, {entry.Item.MaxStack}].";
                return false;
            }

            if (entry.Item.MaxStack == 1)
            {
                seenNonStackables ??= new HashSet<IInventoryItem>(ReferenceEqualityComparer.Instance);
                if (!seenNonStackables.Add(entry.Item))
                {
                    failureReason = InventoryFailureReason.DuplicateInstanceReference;
                    failureMessage = $"Snapshot contains duplicate non-stackable item instance reference at SlotIndex ({slotIndex}).";
                    return false;
                }
            }

            runningTotals!.TryGetValue(entry.Item.ItemId, out long currentTotal);
            long nextTotal = currentTotal + entry.Count;
            if (nextTotal > int.MaxValue)
            {
                failureReason = InventoryFailureReason.InvalidSnapshot;
                failureMessage = $"Snapshot total count ({nextTotal}) for {entry.Item.ItemId} exceeds Int32.MaxValue.";
                return false;
            }

            runningTotals[entry.Item.ItemId] = nextTotal;
            stagedSlots[i] = entry;
        }

        if (stagedSlots.Length > 1)
        {
            Array.Sort(stagedSlots, static (left, right) => left.SlotIndex.CompareTo(right.SlotIndex));
        }

        var validatedTotals = runningTotals is null
            ? new Dictionary<ItemId, int>()
            : new Dictionary<ItemId, int>(runningTotals.Count);
        if (runningTotals is not null)
        {
            foreach (var pair in runningTotals)
            {
                validatedTotals[pair.Key] = (int)pair.Value;
            }
        }

        sortedSlots = stagedSlots;
        totalsByItemId = validatedTotals;
        targetSlotCount = IsBounded
            ? Capacity!.Value
            : stagedSlots.Length == 0
                ? 0
                : stagedSlots[^1].SlotIndex + 1;
        failureReason = InventoryFailureReason.None;
        failureMessage = null;
        return true;
    }

    private void ApplyValidatedRestoreSilently(
        InventorySlotSnapshot[] sortedSlots,
        Dictionary<ItemId, int> totalsByItemId,
        int targetSlotCount)
    {
        _slots.Clear();
        _emptySlots.Clear();
        _slotsByItemId.Clear();
        _totalCountByItemId.Clear();
        _nonStackableSlotByRef.Clear();
        _occupiedSlotCount = 0;

        _slots.EnsureCapacity(targetSlotCount);

        int nextOccupied = 0;
        for (int slotIndex = 0; slotIndex < targetSlotCount; slotIndex++)
        {
            if (nextOccupied < sortedSlots.Length && sortedSlots[nextOccupied].SlotIndex == slotIndex)
            {
                var entry = sortedSlots[nextOccupied++];
                _slots.Add(new SlotCell(entry.Item, entry.Count));
                _occupiedSlotCount++;
                AddSlotToItemIndex(entry.Item.ItemId, slotIndex);

                if (entry.Item.MaxStack == 1)
                {
                    _nonStackableSlotByRef[entry.Item] = slotIndex;
                }
            }
            else
            {
                _slots.Add(SlotCell.Empty);
                _emptySlots.Add(slotIndex);
            }
        }

        foreach (var pair in totalsByItemId)
        {
            _totalCountByItemId[pair.Key] = pair.Value;
        }
    }
}