using System.Collections.ObjectModel;

namespace Pal.Gameplay.Inventory;

/// <summary>
/// Standalone pure-.NET item container with stable slot indexing, zero item-catalog coupling,
/// and a two-phase sparse-overlay simulation and atomic commit pipeline.
/// Supports both fixed-capacity (<see cref="InventoryCapacityMode.Bounded"/>) and dynamically
/// trimmed unlimited (<see cref="InventoryCapacityMode.Unbounded"/>) storage under one contract.
/// </summary>
public sealed partial class ItemContainer
{
    private readonly List<SlotCell> _slots;
    private readonly SortedSet<int> _emptySlots = new();
    private readonly Dictionary<ItemId, SortedSet<int>> _slotsByItemId = new();
    private readonly Dictionary<ItemId, int> _totalCountByItemId = new();
    private readonly Dictionary<IInventoryItem, int> _nonStackableSlotByRef = new(ReferenceEqualityComparer.Instance);
    private readonly InventoryEventHub _eventHub = new();
    private int _occupiedSlotCount;

    private ItemContainer(
        ContainerId containerId,
        InventoryCapacityMode capacityMode,
        int? capacity,
        int maxReentrancyRounds)
    {
        if (!containerId.IsValid)
        {
            throw new ArgumentException("ContainerId must be valid.", nameof(containerId));
        }

        if (maxReentrancyRounds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReentrancyRounds),
                maxReentrancyRounds,
                "MaxReentrancyRounds must be greater than zero.");
        }

        ContainerId = containerId;
        CapacityMode = capacityMode;
        Capacity = capacity;
        MaxReentrancyRounds = maxReentrancyRounds;

        if (capacityMode == InventoryCapacityMode.Bounded)
        {
            int cap = capacity!.Value;
            _slots = new List<SlotCell>(cap);
            for (int i = 0; i < cap; i++)
            {
                _slots.Add(SlotCell.Empty);
                _emptySlots.Add(i);
            }
        }
        else
        {
            _slots = new List<SlotCell>();
        }
    }

    /// <summary>
    /// Creates a fixed-capacity container whose stable slot indices span <c>0..capacity-1</c>.
    /// </summary>
    public static ItemContainer CreateBounded(
        ContainerId containerId,
        int capacity,
        int maxReentrancyRounds = InventoryReentrancyLimitExceededException.DefaultMaxRounds)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Bounded container capacity must be at least 1.");
        }

        return new ItemContainer(containerId, InventoryCapacityMode.Bounded, capacity, maxReentrancyRounds);
    }

    /// <summary>
    /// Creates an unbounded container whose occupied slot indices remain stable and whose trailing
    /// empty slots are automatically trimmed upon slot clearance.
    /// </summary>
    public static ItemContainer CreateUnbounded(
        ContainerId containerId,
        int maxReentrancyRounds = InventoryReentrancyLimitExceededException.DefaultMaxRounds)
        => new(containerId, InventoryCapacityMode.Unbounded, capacity: null, maxReentrancyRounds);

    public ContainerId ContainerId { get; }

    public InventoryCapacityMode CapacityMode { get; }

    public bool IsBounded => CapacityMode == InventoryCapacityMode.Bounded;

    /// <summary>
    /// Fixed slot limit for bounded containers, or <see langword="null"/> for unbounded containers.
    /// </summary>
    public int? Capacity { get; }

    /// <summary>
    /// Maximum number of synchronous notification dispatch rounds permitted for top-level
    /// operations initiated on this container before throwing
    /// <see cref="InventoryReentrancyLimitExceededException"/>.
    /// </summary>
    public int MaxReentrancyRounds { get; }

    /// <summary>
    /// Total currently addressable slot count (<see cref="Capacity"/> for bounded containers, or
    /// trimmed backing length for unbounded containers).
    /// </summary>
    public int SlotCount => _slots.Count;

    public int OccupiedSlotCount => _occupiedSlotCount;

    public bool IsEmpty => _occupiedSlotCount == 0;

    internal SortedSet<int> EmptySlotsInternal => _emptySlots;

    internal bool HasSubscribersInternal => _eventHub.HasSubscribers;

    /// <summary>
    /// Subscribes a synchronous post-commit change listener to this container.
    /// Delivery uses copy-on-mutate snapshots and drains re-entrant mutations in deterministic FIFO
    /// order with a bounded cycle guard. Disposing the returned token is idempotent.
    /// </summary>
    public IDisposable Subscribe(Action<InventoryChangedEvent> handler)
        => _eventHub.Subscribe(handler);

    /// <summary>
    /// Returns the immutable stack snapshot at <paramref name="slotIndex"/>, or <see langword="null"/>
    /// if the slot is empty. Throws <see cref="ArgumentOutOfRangeException"/> when
    /// <paramref name="slotIndex"/> is negative or (for bounded containers) <c>&gt;= Capacity</c>.
    /// For unbounded containers, non-negative indices at or beyond <see cref="SlotCount"/> return <see langword="null"/>.
    /// </summary>
    public InventoryItemStack? GetSlot(int slotIndex)
    {
        if (slotIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "SlotIndex cannot be negative.");
        }

        if (IsBounded && slotIndex >= Capacity!.Value)
        {
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "SlotIndex exceeds bounded container capacity.");
        }

        if (slotIndex >= _slots.Count)
        {
            return null;
        }

        return _slots[slotIndex].ToStack();
    }

    /// <summary>
    /// Returns the O(1) total count of all items matching <paramref name="itemId"/> across all slots.
    /// </summary>
    public int GetTotalCount(ItemId itemId)
    {
        if (!itemId.IsValid)
        {
            return 0;
        }

        return _totalCountByItemId.TryGetValue(itemId, out int total) ? total : 0;
    }

    /// <summary>
    /// Returns all occupied slots containing <paramref name="itemId"/>, ordered by ascending <c>SlotIndex</c>.
    /// </summary>
    public IReadOnlyList<InventorySlotEntry> GetSlotsByItemId(ItemId itemId)
    {
        if (!itemId.IsValid || !_slotsByItemId.TryGetValue(itemId, out var indices) || indices.Count == 0)
        {
            return ReadOnlyCollection<InventorySlotEntry>.Empty;
        }

        var entries = new InventorySlotEntry[indices.Count];
        int i = 0;
        foreach (int slotIndex in indices)
        {
            entries[i++] = new InventorySlotEntry(slotIndex, _slots[slotIndex].ToStack()!.Value);
        }

        return Array.AsReadOnly(entries);
    }

    /// <summary>
    /// Returns an ordered view of all occupied slots sorted by ascending <c>SlotIndex</c>,
    /// skipping empty slots while preserving each entry's true <c>SlotIndex</c> and <c>Count</c>.
    /// </summary>
    public IReadOnlyList<InventorySlotEntry> GetOccupiedSlots()
    {
        if (_occupiedSlotCount == 0)
        {
            return ReadOnlyCollection<InventorySlotEntry>.Empty;
        }

        var entries = new InventorySlotEntry[_occupiedSlotCount];
        int writeIndex = 0;
        for (int i = 0; i < _slots.Count; i++)
        {
            var cell = _slots[i];
            if (!cell.IsEmpty)
            {
                entries[writeIndex++] = new InventorySlotEntry(i, cell.ToStack()!.Value);
            }
        }

        return Array.AsReadOnly(entries);
    }

    /// <summary>
    /// Locates the slot holding the exact object reference <paramref name="item"/>.
    /// O(1) for non-stackable items; scans matching <see cref="ItemId"/> slots in ascending order for stackable items.
    /// </summary>
    public bool TryFindSlot(IInventoryItem item, out int slotIndex)
    {
        if (item is null)
        {
            slotIndex = -1;
            return false;
        }

        if (item.MaxStack == 1)
        {
            if (_nonStackableSlotByRef.TryGetValue(item, out slotIndex))
            {
                return true;
            }

            slotIndex = -1;
            return false;
        }

        if (!item.ItemId.IsValid || !_slotsByItemId.TryGetValue(item.ItemId, out var indices))
        {
            slotIndex = -1;
            return false;
        }

        foreach (int idx in indices)
        {
            if (ReferenceEquals(_slots[idx].Item, item))
            {
                slotIndex = idx;
                return true;
            }
        }

        slotIndex = -1;
        return false;
    }

    /// <summary>
    /// Attempts to add <paramref name="count"/> units of <paramref name="item"/> into either
    /// <paramref name="targetSlotIndex"/> or automatically selected slots (filling compatible
    /// existing stacks in ascending slot order before reusing the lowest empty slot).
    /// Defaults to <see cref="InventoryPartialMode.AllOrNothing"/> and <see cref="InventoryExecutionMode.Commit"/>.
    /// </summary>
    public bool TryAdd(
        IInventoryItem item,
        int count,
        out InventoryQuantityResult result,
        int? targetSlotIndex = null,
        InventoryPartialMode partialMode = InventoryPartialMode.AllOrNothing,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryEnumGuards.ThrowIfInvalidPartialMode(partialMode);
        InventoryEnumGuards.ThrowIfInvalidExecutionMode(executionMode);

        int safeRequested = count > 0 ? count : 0;

        if (!TryValidateItem(item, out string? itemError))
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InvalidItem, safeRequested, itemError, executionMode);
            return false;
        }

        if (count <= 0)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InvalidArgument, 0, "Count must be greater than zero.", executionMode);
            return false;
        }

        if (item.MaxStack == 1 && count > 1)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.NotStackable, count, "Non-stackable items cannot be added with count greater than 1.", executionMode);
            return false;
        }

        if (item.MaxStack == 1 && _nonStackableSlotByRef.ContainsKey(item))
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.DuplicateInstanceReference, count, "This non-stackable item instance is already stored in the container.", executionMode);
            return false;
        }

        var overlay = CreateOverlay();

        if (targetSlotIndex.HasValue)
        {
            return TryAddToExplicitSlot(overlay, item, count, targetSlotIndex.Value, partialMode, executionMode, out result);
        }

        int applied = overlay.SimulateAutoAdd(item, count);
        if (applied < count)
        {
            if (partialMode == InventoryPartialMode.AllOrNothing || applied == 0)
            {
                result = InventoryQuantityResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    count,
                    "Container does not have enough capacity to add the requested quantity.",
                    executionMode);
                return false;
            }
        }

        result = InventoryQuantityResult.Success(count, applied, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.Add);
        }

        return true;
    }

    /// <summary>
    /// Atomically adds a read-only batch of <see cref="InventoryItemStack"/> entries using strict
    /// all-or-nothing semantics. Compatible entries within the batch automatically merge in the
    /// sparse overlay while distinct non-stackable instances occupy separate slots.
    /// </summary>
    public bool TryAdd(
        IReadOnlyCollection<InventoryItemStack> items,
        out InventoryBatchAddResult result,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryEnumGuards.ThrowIfInvalidExecutionMode(executionMode);

        if (items is null)
        {
            result = InventoryBatchAddResult.Failure(
                InventoryFailureReason.InvalidArgument,
                requestedEntryCount: 0,
                requestedQuantity: 0,
                failedEntryIndex: null,
                message: "Items collection cannot be null.",
                executionMode: executionMode);
            return false;
        }

        if (items.Count == 0)
        {
            result = InventoryBatchAddResult.Failure(
                InventoryFailureReason.InvalidArgument,
                requestedEntryCount: 0,
                requestedQuantity: 0,
                failedEntryIndex: null,
                message: "Items collection cannot be empty.",
                executionMode: executionMode);
            return false;
        }

        var entries = new InventoryItemStack[items.Count];
        int copyIndex = 0;
        long totalRequestedLong = 0;
        foreach (var stack in items)
        {
            entries[copyIndex++] = stack;
            if (stack.Count > 0)
            {
                totalRequestedLong += stack.Count;
            }
        }

        int safeTotalRequested = totalRequestedLong > int.MaxValue ? int.MaxValue : (int)totalRequestedLong;

        var seenNonStackables = new HashSet<IInventoryItem>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (!TryValidateItem(entry.Item, out string? itemError))
            {
                result = InventoryBatchAddResult.Failure(
                    InventoryFailureReason.InvalidItem,
                    entries.Length,
                    safeTotalRequested,
                    failedEntryIndex: i,
                    message: itemError,
                    executionMode: executionMode);
                return false;
            }

            if (entry.Count <= 0)
            {
                result = InventoryBatchAddResult.Failure(
                    InventoryFailureReason.InvalidArgument,
                    entries.Length,
                    safeTotalRequested,
                    failedEntryIndex: i,
                    message: "Batch entry count must be greater than zero.",
                    executionMode: executionMode);
                return false;
            }

            if (entry.Item.MaxStack == 1 && entry.Count > 1)
            {
                result = InventoryBatchAddResult.Failure(
                    InventoryFailureReason.NotStackable,
                    entries.Length,
                    safeTotalRequested,
                    failedEntryIndex: i,
                    message: "Non-stackable batch entry cannot have count greater than 1.",
                    executionMode: executionMode);
                return false;
            }

            if (entry.Item.MaxStack == 1)
            {
                if (_nonStackableSlotByRef.ContainsKey(entry.Item) || !seenNonStackables.Add(entry.Item))
                {
                    result = InventoryBatchAddResult.Failure(
                        InventoryFailureReason.DuplicateInstanceReference,
                        entries.Length,
                        safeTotalRequested,
                        failedEntryIndex: i,
                        message: "Duplicate non-stackable item instance reference detected.",
                        executionMode: executionMode);
                    return false;
                }
            }
        }

        if (totalRequestedLong > int.MaxValue)
        {
            result = InventoryBatchAddResult.Failure(
                InventoryFailureReason.InvalidArgument,
                entries.Length,
                int.MaxValue,
                failedEntryIndex: null,
                message: "Total requested batch quantity exceeds Int32.MaxValue.",
                executionMode: executionMode);
            return false;
        }

        int totalRequested = (int)totalRequestedLong;
        var overlay = CreateOverlay();

        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            int applied = overlay.SimulateAutoAdd(entry.Item, entry.Count);
            if (applied < entry.Count)
            {
                result = InventoryBatchAddResult.Failure(
                    InventoryFailureReason.InsufficientCapacity,
                    entries.Length,
                    totalRequested,
                    failedEntryIndex: i,
                    message: "Container does not have enough capacity to fit the entire batch.",
                    executionMode: executionMode);
                return false;
            }
        }

        result = InventoryBatchAddResult.Success(entries.Length, totalRequested, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.BatchAdd);
        }

        return true;
    }

    /// <summary>
    /// Removes <paramref name="count"/> units of <paramref name="itemId"/> across stacks in
    /// descending <c>SlotIndex</c> order (draining trailing stacks first). Fails with zero mutation
    /// when total stock is insufficient.
    /// </summary>
    public bool TryRemove(
        ItemId itemId,
        int count,
        out InventoryQuantityResult result,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryEnumGuards.ThrowIfInvalidExecutionMode(executionMode);

        int safeRequested = count > 0 ? count : 0;
        if (!itemId.IsValid)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InvalidArgument, safeRequested, "ItemId must be valid (positive).", executionMode);
            return false;
        }

        if (count <= 0)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InvalidArgument, 0, "Count must be greater than zero.", executionMode);
            return false;
        }

        if (GetTotalCount(itemId) < count)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InsufficientQuantity, count, "Container does not contain enough items of the requested ItemId.", executionMode);
            return false;
        }

        var overlay = CreateOverlay();
        int removed = overlay.SimulateRemoveByItemId(itemId, count);
        if (removed < count)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InsufficientQuantity, count, "Container does not contain enough items of the requested ItemId.", executionMode);
            return false;
        }

        result = InventoryQuantityResult.Success(count, count, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.Remove);
        }

        return true;
    }

    /// <summary>
    /// Removes <paramref name="count"/> units from the exact slot <paramref name="slotIndex"/>.
    /// Fails with zero mutation when the slot is out of range, empty, or holds fewer than <paramref name="count"/> units.
    /// </summary>
    public bool TryRemove(
        int slotIndex,
        int count,
        out InventoryQuantityResult result,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryEnumGuards.ThrowIfInvalidExecutionMode(executionMode);

        if (count <= 0)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InvalidArgument, 0, "Count must be greater than zero.", executionMode);
            return false;
        }

        if (slotIndex < 0 || slotIndex >= _slots.Count)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.SlotOutOfRange, count, "SlotIndex is outside the addressable slot range.", executionMode);
            return false;
        }

        var existing = _slots[slotIndex];
        if (existing.IsEmpty)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.SlotEmpty, count, "Target slot is empty.", executionMode);
            return false;
        }

        if (existing.Count < count)
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InsufficientQuantity, count, "Target slot does not contain enough items.", executionMode);
            return false;
        }

        var overlay = CreateOverlay();
        int nextCount = existing.Count - count;
        overlay.SetSlot(slotIndex, nextCount == 0 ? SlotCell.Empty : new SlotCell(existing.Item!, nextCount));

        result = InventoryQuantityResult.Success(count, count, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.Remove);
        }

        return true;
    }

    /// <summary>
    /// Removes a specific non-stackable item instance (<c>MaxStack == 1</c>) matched by object reference equality.
    /// </summary>
    public bool TryRemove(
        IInventoryItem item,
        out InventoryQuantityResult result,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryEnumGuards.ThrowIfInvalidExecutionMode(executionMode);

        if (!TryValidateItem(item, out string? itemError))
        {
            result = InventoryQuantityResult.Failure(InventoryFailureReason.InvalidItem, 1, itemError, executionMode);
            return false;
        }

        if (item.MaxStack > 1)
        {
            result = InventoryQuantityResult.Failure(
                InventoryFailureReason.InvalidArgument,
                1,
                "Reference-based TryRemove only supports non-stackable items (MaxStack == 1).",
                executionMode);
            return false;
        }

        if (!_nonStackableSlotByRef.TryGetValue(item, out int slotIndex))
        {
            result = InventoryQuantityResult.Failure(
                InventoryFailureReason.InsufficientQuantity,
                1,
                "The specified non-stackable item instance is not present in this container.",
                executionMode);
            return false;
        }

        var overlay = CreateOverlay();
        overlay.SetSlot(slotIndex, SlotCell.Empty);

        result = InventoryQuantityResult.Success(1, 1, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.Remove);
        }

        return true;
    }

    internal InventoryMutationOverlay CreateOverlay() => new(this);

    internal static bool CanStack(IInventoryItem existing, IInventoryItem incoming)
        => existing.MaxStack > 1
            && incoming.MaxStack > 1
            && existing.ItemId == incoming.ItemId
            && existing.MaxStack == incoming.MaxStack
            && existing.CanStackWith(incoming)
            && incoming.CanStackWith(existing);

    internal static bool TryValidateItem(IInventoryItem? item, out string? errorMessage)
    {
        if (item is null)
        {
            errorMessage = "Item cannot be null.";
            return false;
        }

        if (!item.ItemId.IsValid)
        {
            errorMessage = "Item must have a valid positive ItemId.";
            return false;
        }

        if (item.MaxStack < 1)
        {
            errorMessage = "Item MaxStack must be at least 1.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    internal SlotCell GetSlotCellRaw(int slotIndex)
        => slotIndex >= 0 && slotIndex < _slots.Count ? _slots[slotIndex] : SlotCell.Empty;

    internal bool ContainsNonStackableReferenceInternal(IInventoryItem item)
        => _nonStackableSlotByRef.ContainsKey(item);

    internal bool TryGetNonStackableSlotInternal(IInventoryItem item, out int slotIndex)
        => _nonStackableSlotByRef.TryGetValue(item, out slotIndex);

    internal bool TryGetItemSlotSetInternal(ItemId itemId, out SortedSet<int> slots)
        => _slotsByItemId.TryGetValue(itemId, out slots!);

    internal IReadOnlyList<InventorySlotDelta> CommitOverlay(InventoryMutationOverlay overlay)
    {
        if (!overlay.HasWrites)
        {
            return ReadOnlyCollection<InventorySlotDelta>.Empty;
        }

        List<KeyValuePair<ItemId, int>>? validatedTotals = null;
        if (overlay.TotalDeltaByItemId.Count > 0)
        {
            validatedTotals = new List<KeyValuePair<ItemId, int>>(overlay.TotalDeltaByItemId.Count);
            foreach (var deltaPair in overlay.TotalDeltaByItemId)
            {
                _totalCountByItemId.TryGetValue(deltaPair.Key, out int currentTotal);
                long nextTotal = (long)currentTotal + deltaPair.Value;
                if (nextTotal < 0 || nextTotal > int.MaxValue)
                {
                    throw new OverflowException(
                        $"Commit would produce an out-of-range total count ({nextTotal}) for {deltaPair.Key}.");
                }

                validatedTotals.Add(new KeyValuePair<ItemId, int>(deltaPair.Key, (int)nextTotal));
            }
        }

        if (!IsBounded && overlay.EffectiveSlotCount > _slots.Count)
        {
            int previousCount = _slots.Count;
            for (int i = previousCount; i < overlay.EffectiveSlotCount; i++)
            {
                _slots.Add(SlotCell.Empty);
                _emptySlots.Add(i);
            }
        }

        List<InventorySlotDelta>? deltas = null;

        foreach (var pair in overlay.Writes)
        {
            int slotIndex = pair.Key;
            var afterCell = pair.Value;
            var beforeCell = _slots[slotIndex];

            if (beforeCell.SameAs(afterCell))
            {
                continue;
            }

            deltas ??= new List<InventorySlotDelta>();
            deltas.Add(new InventorySlotDelta(slotIndex, beforeCell.ToStack(), afterCell.ToStack()));

            if (!beforeCell.IsEmpty)
            {
                var beforeItem = beforeCell.Item!;
                _occupiedSlotCount--;
                RemoveSlotFromItemIndex(beforeItem.ItemId, slotIndex);

                if (beforeItem.MaxStack == 1
                    && _nonStackableSlotByRef.TryGetValue(beforeItem, out int mappedSlot)
                    && mappedSlot == slotIndex)
                {
                    _nonStackableSlotByRef.Remove(beforeItem);
                }
            }

            _slots[slotIndex] = afterCell;

            if (!afterCell.IsEmpty)
            {
                var afterItem = afterCell.Item!;
                _occupiedSlotCount++;
                _emptySlots.Remove(slotIndex);
                AddSlotToItemIndex(afterItem.ItemId, slotIndex);

                if (afterItem.MaxStack == 1)
                {
                    _nonStackableSlotByRef[afterItem] = slotIndex;
                }
            }
            else
            {
                _emptySlots.Add(slotIndex);
            }
        }

        if (validatedTotals is not null)
        {
            for (int i = 0; i < validatedTotals.Count; i++)
            {
                var pair = validatedTotals[i];
                if (pair.Value == 0)
                {
                    _totalCountByItemId.Remove(pair.Key);
                }
                else
                {
                    _totalCountByItemId[pair.Key] = pair.Value;
                }
            }
        }

        if (!IsBounded)
        {
            while (_slots.Count > 0 && _slots[_slots.Count - 1].IsEmpty)
            {
                int lastIndex = _slots.Count - 1;
                _slots.RemoveAt(lastIndex);
                _emptySlots.Remove(lastIndex);
            }
        }

        return deltas is null
            ? ReadOnlyCollection<InventorySlotDelta>.Empty
            : Array.AsReadOnly(deltas.ToArray());
    }

    internal void CommitAndNotify(InventoryMutationOverlay overlay, InventoryOperationKind operationKind)
    {
        var deltas = CommitOverlay(overlay);
        if (deltas.Count == 0 || !_eventHub.HasSubscribers)
        {
            return;
        }

        var changedEvent = InventoryChangedEvent.CreateTrusted(ContainerId, operationKind, deltas);
        InventoryDispatchCoordinator.EnqueueAndDrain(MaxReentrancyRounds, CreateDispatchItem(changedEvent));
    }

    internal InventoryDispatchItem CreateDispatchItem(InventoryChangedEvent changedEvent)
        => new(
            $"{changedEvent.ContainerId.Value}:{changedEvent.OperationKind}",
            () => _eventHub.Publish(changedEvent));

    internal bool TryValidateTargetSlot(int slotIndex, out string? errorMessage)
    {
        if (slotIndex < 0)
        {
            errorMessage = "Target SlotIndex cannot be negative.";
            return false;
        }

        if (IsBounded)
        {
            if (slotIndex >= Capacity!.Value)
            {
                errorMessage = "Target SlotIndex exceeds bounded container capacity.";
                return false;
            }
        }
        else if (slotIndex > _slots.Count)
        {
            errorMessage = "Target SlotIndex on an unbounded container must be in [0, SlotCount].";
            return false;
        }

        errorMessage = null;
        return true;
    }

    internal bool TryStageAddToExplicitSlot(
        InventoryMutationOverlay overlay,
        IInventoryItem item,
        int maxToApply,
        int requiredForAllOrNothing,
        int slotIndex,
        InventoryPartialMode partialMode,
        out int applied,
        out InventoryFailureReason failureReason,
        out string? failureMessage)
    {
        applied = 0;

        if (!TryValidateTargetSlot(slotIndex, out string? slotError))
        {
            failureReason = InventoryFailureReason.SlotOutOfRange;
            failureMessage = slotError;
            return false;
        }

        var existing = overlay.GetSlot(slotIndex);
        long maxAllowedByTotal = int.MaxValue - overlay.GetEffectiveTotalCount(item.ItemId);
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
                failureReason = item.MaxStack == 1
                    ? InventoryFailureReason.SlotOccupied
                    : InventoryFailureReason.IncompatibleItems;
                failureMessage = "Target slot is occupied by an incompatible item.";
                return false;
            }

            int stackHeadroom = existing.Item!.MaxStack - existing.Count;
            headroom = (int)Math.Min(stackHeadroom, Math.Max(0L, maxAllowedByTotal));
            storedItem = existing.Item!;
            baseCount = existing.Count;
        }

        if (headroom <= 0)
        {
            failureReason = InventoryFailureReason.InsufficientCapacity;
            failureMessage = "Target slot has no remaining capacity.";
            return false;
        }

        applied = Math.Min(maxToApply, headroom);
        if (applied < requiredForAllOrNothing && partialMode == InventoryPartialMode.AllOrNothing)
        {
            applied = 0;
            failureReason = InventoryFailureReason.InsufficientCapacity;
            failureMessage = "Target slot cannot accommodate the full requested quantity.";
            return false;
        }

        overlay.SetSlot(slotIndex, new SlotCell(storedItem, baseCount + applied));
        failureReason = InventoryFailureReason.None;
        failureMessage = null;
        return true;
    }

    private bool TryAddToExplicitSlot(
        InventoryMutationOverlay overlay,
        IInventoryItem item,
        int count,
        int slotIndex,
        InventoryPartialMode partialMode,
        InventoryExecutionMode executionMode,
        out InventoryQuantityResult result)
    {
        if (!TryStageAddToExplicitSlot(
            overlay,
            item,
            maxToApply: count,
            requiredForAllOrNothing: count,
            slotIndex,
            partialMode,
            out int applied,
            out var failureReason,
            out string? failureMessage))
        {
            result = InventoryQuantityResult.Failure(failureReason, count, failureMessage, executionMode);
            return false;
        }

        result = InventoryQuantityResult.Success(count, applied, executionMode);
        if (executionMode == InventoryExecutionMode.Commit)
        {
            CommitAndNotify(overlay, InventoryOperationKind.Add);
        }

        return true;
    }

    private void AddSlotToItemIndex(ItemId itemId, int slotIndex)
    {
        if (!_slotsByItemId.TryGetValue(itemId, out var set))
        {
            set = new SortedSet<int>();
            _slotsByItemId[itemId] = set;
        }

        set.Add(slotIndex);
    }

    private void RemoveSlotFromItemIndex(ItemId itemId, int slotIndex)
    {
        if (_slotsByItemId.TryGetValue(itemId, out var set))
        {
            set.Remove(slotIndex);
            if (set.Count == 0)
            {
                _slotsByItemId.Remove(itemId);
            }
        }
    }
}