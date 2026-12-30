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
            return InventoryContainerSnapshot.CreateTrusted(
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

        return InventoryContainerSnapshot.CreateTrusted(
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
        if (!TryValidateRestoreSnapshot(snapshot, out var plan, out result))
        {
            return false;
        }

        ApplyValidatedRestoreSilently(in plan);
        result = InventoryOperationResult.Success(InventoryExecutionMode.Commit);
        return true;
    }

    private bool TryValidateRestoreSnapshot(
        InventoryContainerSnapshot? snapshot,
        out ValidatedRestorePlan plan,
        out InventoryOperationResult failureResult)
    {
        plan = default;

        if (snapshot is null)
        {
            failureResult = CreateRestoreFailure(InventoryFailureReason.InvalidSnapshot, "Snapshot cannot be null.");
            return false;
        }

        if (snapshot.ContainerId != ContainerId)
        {
            failureResult = CreateRestoreFailure(
                InventoryFailureReason.InvalidSnapshot,
                $"Snapshot ContainerId '{snapshot.ContainerId}' does not match target container '{ContainerId}'.");
            return false;
        }

        if (snapshot.CapacityMode != CapacityMode)
        {
            failureResult = CreateRestoreFailure(
                InventoryFailureReason.InvalidSnapshot,
                $"Snapshot CapacityMode '{snapshot.CapacityMode}' does not match target container '{CapacityMode}'.");
            return false;
        }

        if (snapshot.Capacity != Capacity)
        {
            failureResult = CreateRestoreFailure(
                InventoryFailureReason.InvalidSnapshot,
                $"Snapshot Capacity '{snapshot.Capacity}' does not match target container '{Capacity}'.");
            return false;
        }

        var sourceSlots = snapshot.Slots;
        if (sourceSlots is null)
        {
            failureResult = CreateRestoreFailure(InventoryFailureReason.InvalidSnapshot, "Snapshot Slots cannot be null.");
            return false;
        }

        int slotCount = sourceSlots.Count;
        var stagedSlots = slotCount == 0 ? [] : new InventorySlotSnapshot[slotCount];
        var seenSlotIndices = slotCount == 0 ? null : new HashSet<int>(slotCount);
        var slotsByItemId = new Dictionary<ItemId, SortedSet<int>>();
        var totalCountByItemId = new Dictionary<ItemId, int>();
        var nonStackableSlotByRef = new Dictionary<IInventoryItem, int>(ReferenceEqualityComparer.Instance);
        bool isStrictlyAscending = true;
        int previousSlotIndex = -1;

        for (int i = 0; i < slotCount; i++)
        {
            var entry = sourceSlots[i];
            int slotIndex = entry.SlotIndex;

            if (slotIndex < 0)
            {
                failureResult = CreateRestoreFailure(
                    InventoryFailureReason.SlotOutOfRange,
                    $"Snapshot Slots[{i}] has a negative SlotIndex ({slotIndex}).");
                return false;
            }

            if (IsBounded)
            {
                if (slotIndex >= Capacity!.Value)
                {
                    failureResult = CreateRestoreFailure(
                        InventoryFailureReason.SlotOutOfRange,
                        $"Snapshot Slots[{i}] SlotIndex ({slotIndex}) exceeds bounded capacity ({Capacity!.Value}).");
                    return false;
                }
            }
            else if (slotIndex >= Array.MaxLength)
            {
                failureResult = CreateRestoreFailure(
                    InventoryFailureReason.SlotOutOfRange,
                    $"Snapshot Slots[{i}] SlotIndex ({slotIndex}) exceeds addressable unbounded slot range.");
                return false;
            }

            if (!seenSlotIndices!.Add(slotIndex))
            {
                failureResult = CreateRestoreFailure(
                    InventoryFailureReason.InvalidSnapshot,
                    $"Snapshot contains duplicate SlotIndex ({slotIndex}).");
                return false;
            }

            if (!TryValidateItem(entry.Item, out string? itemError))
            {
                failureResult = CreateRestoreFailure(
                    InventoryFailureReason.InvalidItem,
                    $"Snapshot Slots[{i}] has an invalid item: {itemError}");
                return false;
            }

            if (entry.Count <= 0 || entry.Count > entry.Item.MaxStack)
            {
                failureResult = CreateRestoreFailure(
                    InventoryFailureReason.InvalidSnapshot,
                    $"Snapshot Slots[{i}] Count ({entry.Count}) must be within [1, {entry.Item.MaxStack}].");
                return false;
            }

            if (entry.Item.MaxStack == 1 && !nonStackableSlotByRef.TryAdd(entry.Item, slotIndex))
            {
                failureResult = CreateRestoreFailure(
                    InventoryFailureReason.DuplicateInstanceReference,
                    $"Snapshot contains duplicate non-stackable item instance reference at SlotIndex ({slotIndex}).");
                return false;
            }

            totalCountByItemId.TryGetValue(entry.Item.ItemId, out int currentTotal);
            long nextTotal = (long)currentTotal + entry.Count;
            if (nextTotal > int.MaxValue)
            {
                failureResult = CreateRestoreFailure(
                    InventoryFailureReason.InvalidSnapshot,
                    $"Snapshot total count ({nextTotal}) for {entry.Item.ItemId} exceeds Int32.MaxValue.");
                return false;
            }

            totalCountByItemId[entry.Item.ItemId] = (int)nextTotal;
            AddSlotToIndex(slotsByItemId, entry.Item.ItemId, slotIndex);

            if (slotIndex <= previousSlotIndex)
            {
                isStrictlyAscending = false;
            }

            previousSlotIndex = slotIndex;
            stagedSlots[i] = entry;
        }

        if (!isStrictlyAscending && stagedSlots.Length > 1)
        {
            Array.Sort(stagedSlots, static (left, right) => left.SlotIndex.CompareTo(right.SlotIndex));
        }

        int targetSlotCount = IsBounded
            ? Capacity!.Value
            : stagedSlots.Length == 0
                ? 0
                : stagedSlots[^1].SlotIndex + 1;

        var slots = new List<SlotCell>(targetSlotCount);
        var emptySlots = new SortedSet<int>();
        int nextOccupied = 0;
        for (int slotIndex = 0; slotIndex < targetSlotCount; slotIndex++)
        {
            if (nextOccupied < stagedSlots.Length && stagedSlots[nextOccupied].SlotIndex == slotIndex)
            {
                var entry = stagedSlots[nextOccupied++];
                slots.Add(new SlotCell(entry.Item, entry.Count));
            }
            else
            {
                slots.Add(SlotCell.Empty);
                emptySlots.Add(slotIndex);
            }
        }

        plan = new ValidatedRestorePlan(
            slots,
            emptySlots,
            slotsByItemId,
            totalCountByItemId,
            nonStackableSlotByRef,
            stagedSlots.Length);
        failureResult = default;
        return true;
    }

    private void ApplyValidatedRestoreSilently(in ValidatedRestorePlan plan)
    {
        _slots = plan.Slots;
        _emptySlots = plan.EmptySlots;
        _slotsByItemId = plan.SlotsByItemId;
        _totalCountByItemId = plan.TotalCountByItemId;
        _nonStackableSlotByRef = plan.NonStackableSlotByRef;
        _occupiedSlotCount = plan.OccupiedSlotCount;
    }

    private static InventoryOperationResult CreateRestoreFailure(
        InventoryFailureReason failureReason,
        string failureMessage)
        => InventoryOperationResult.Failure(failureReason, failureMessage, InventoryExecutionMode.Commit);

    private static void AddSlotToIndex(
        Dictionary<ItemId, SortedSet<int>> slotsByItemId,
        ItemId itemId,
        int slotIndex)
    {
        if (!slotsByItemId.TryGetValue(itemId, out var set))
        {
            set = new SortedSet<int>();
            slotsByItemId[itemId] = set;
        }

        set.Add(slotIndex);
    }

    private readonly record struct ValidatedRestorePlan(
        List<SlotCell> Slots,
        SortedSet<int> EmptySlots,
        Dictionary<ItemId, SortedSet<int>> SlotsByItemId,
        Dictionary<ItemId, int> TotalCountByItemId,
        Dictionary<IInventoryItem, int> NonStackableSlotByRef,
        int OccupiedSlotCount);
}