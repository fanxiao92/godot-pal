namespace Pal.Gameplay.Inventory;

internal readonly struct SlotCell
{
    public SlotCell(IInventoryItem item, int count)
    {
        Item = item;
        Count = count;
    }

    public static SlotCell Empty => default;

    public IInventoryItem? Item { get; }

    public int Count { get; }

    public bool IsEmpty => Item is null;

    public InventoryItemStack? ToStack() => Item is null ? null : new InventoryItemStack(Item, Count);

    public bool SameAs(SlotCell other) => ReferenceEquals(Item, other.Item) && Count == other.Count;
}

/// <summary>
/// Ephemeral sparse write overlay bound to a single <see cref="ItemContainer"/>.
/// Records only touched slots during the simulation/validation phase so previewing incurs zero
/// container mutation and committing applies all net slot deltas atomically in ascending slot order.
/// </summary>
internal sealed class InventoryMutationOverlay
{
    private readonly ItemContainer _container;
    private readonly SortedDictionary<int, SlotCell> _writes = new();
    private readonly HashSet<IInventoryItem> _addedNonStackables = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IInventoryItem> _removedNonStackables = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ItemId, long> _totalDeltaByItemId = new();
    private int _effectiveSlotCount;

    internal InventoryMutationOverlay(ItemContainer container)
    {
        _container = container;
        _effectiveSlotCount = container.SlotCount;
    }

    internal int EffectiveSlotCount => _effectiveSlotCount;

    internal bool HasWrites => _writes.Count > 0;

    internal SortedDictionary<int, SlotCell> Writes => _writes;

    internal Dictionary<ItemId, long> TotalDeltaByItemId => _totalDeltaByItemId;

    internal bool HasNetSlotChanges()
    {
        foreach (var pair in _writes)
        {
            if (!_container.GetSlotCellRaw(pair.Key).SameAs(pair.Value))
            {
                return true;
            }
        }

        return false;
    }

    internal SlotCell GetSlot(int slotIndex)
    {
        if (_writes.TryGetValue(slotIndex, out var written))
        {
            return written;
        }

        return _container.GetSlotCellRaw(slotIndex);
    }

    internal void SetSlot(int slotIndex, SlotCell newValue)
    {
        if (slotIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "SlotIndex cannot be negative.");
        }

        if (slotIndex > _effectiveSlotCount)
        {
            for (int gap = _effectiveSlotCount; gap < slotIndex; gap++)
            {
                _writes.TryAdd(gap, SlotCell.Empty);
            }
        }

        var current = GetSlot(slotIndex);
        if (current.SameAs(newValue))
        {
            return;
        }

        if (current.Item is not null && current.Item.MaxStack == 1)
        {
            if (!_addedNonStackables.Remove(current.Item))
            {
                _removedNonStackables.Add(current.Item);
            }
        }

        if (newValue.Item is not null && newValue.Item.MaxStack == 1)
        {
            if (!_removedNonStackables.Remove(newValue.Item))
            {
                _addedNonStackables.Add(newValue.Item);
            }
        }

        if (current.Item is not null)
        {
            AdjustTotalDelta(current.Item.ItemId, -current.Count);
        }

        if (newValue.Item is not null)
        {
            AdjustTotalDelta(newValue.Item.ItemId, newValue.Count);
        }

        _writes[slotIndex] = newValue;
        if (slotIndex >= _effectiveSlotCount)
        {
            _effectiveSlotCount = slotIndex + 1;
        }
    }

    internal bool ContainsNonStackableReference(IInventoryItem item)
    {
        if (_addedNonStackables.Contains(item))
        {
            return true;
        }

        if (_removedNonStackables.Contains(item))
        {
            return false;
        }

        return _container.ContainsNonStackableReferenceInternal(item);
    }

    internal long GetEffectiveTotalCount(ItemId itemId)
    {
        long total = _container.GetTotalCount(itemId);
        if (_totalDeltaByItemId.TryGetValue(itemId, out long delta))
        {
            total += delta;
        }

        return total;
    }

    internal List<int> GetEffectiveSlotIndicesForItemId(ItemId itemId)
    {
        var indices = new List<int>();
        if (_container.TryGetItemSlotSetInternal(itemId, out var baseSet))
        {
            foreach (int idx in baseSet)
            {
                if (!_writes.ContainsKey(idx))
                {
                    indices.Add(idx);
                }
            }
        }

        if (_writes.Count > 0)
        {
            bool addedFromWrites = false;
            foreach (var pair in _writes)
            {
                if (!pair.Value.IsEmpty && pair.Value.Item!.ItemId == itemId)
                {
                    indices.Add(pair.Key);
                    addedFromWrites = true;
                }
            }

            if (addedFromWrites && indices.Count > 1)
            {
                indices.Sort();
            }
        }

        return indices;
    }

    internal bool TryAllocateLowestEmptySlot(out int slotIndex)
    {
        int? minBase = null;
        foreach (int idx in _container.EmptySlotsInternal)
        {
            if (!_writes.TryGetValue(idx, out var written) || written.IsEmpty)
            {
                minBase = idx;
                break;
            }
        }

        int? minWritten = null;
        foreach (var pair in _writes)
        {
            if (pair.Value.IsEmpty)
            {
                minWritten = pair.Key;
                break;
            }
        }

        if (minBase.HasValue && minWritten.HasValue)
        {
            slotIndex = Math.Min(minBase.Value, minWritten.Value);
            return true;
        }

        if (minBase.HasValue)
        {
            slotIndex = minBase.Value;
            return true;
        }

        if (minWritten.HasValue)
        {
            slotIndex = minWritten.Value;
            return true;
        }

        if (_container.IsBounded)
        {
            slotIndex = -1;
            return false;
        }

        slotIndex = _effectiveSlotCount;
        return true;
    }

    internal int SimulateAutoAdd(IInventoryItem item, int count)
    {
        long currentTotal = GetEffectiveTotalCount(item.ItemId);
        long maxAllowedToAdd = int.MaxValue - currentTotal;
        if (maxAllowedToAdd <= 0)
        {
            return 0;
        }

        int targetToAdd = (int)Math.Min(count, maxAllowedToAdd);
        int remaining = targetToAdd;

        if (item.MaxStack > 1)
        {
            var candidateSlots = GetEffectiveSlotIndicesForItemId(item.ItemId);
            for (int i = 0; i < candidateSlots.Count && remaining > 0; i++)
            {
                int slotIdx = candidateSlots[i];
                var existing = GetSlot(slotIdx);
                if (existing.IsEmpty || !ItemContainer.CanStack(existing.Item!, item))
                {
                    continue;
                }

                int headroom = existing.Item!.MaxStack - existing.Count;
                if (headroom <= 0)
                {
                    continue;
                }

                int add = Math.Min(remaining, headroom);
                SetSlot(slotIdx, new SlotCell(existing.Item!, existing.Count + add));
                remaining -= add;
            }
        }

        while (remaining > 0)
        {
            if (!TryAllocateLowestEmptySlot(out int emptySlot))
            {
                break;
            }

            int add = Math.Min(remaining, item.MaxStack);
            SetSlot(emptySlot, new SlotCell(item, add));
            remaining -= add;
        }

        return targetToAdd - remaining;
    }

    internal int SimulateRemoveByItemId(ItemId itemId, int count)
    {
        var candidateSlots = GetEffectiveSlotIndicesForItemId(itemId);
        int remaining = count;

        for (int i = candidateSlots.Count - 1; i >= 0 && remaining > 0; i--)
        {
            int slotIdx = candidateSlots[i];
            var existing = GetSlot(slotIdx);
            if (existing.IsEmpty)
            {
                continue;
            }

            int take = Math.Min(remaining, existing.Count);
            int nextCount = existing.Count - take;
            SetSlot(slotIdx, nextCount == 0 ? SlotCell.Empty : new SlotCell(existing.Item!, nextCount));
            remaining -= take;
        }

        return count - remaining;
    }

    private void AdjustTotalDelta(ItemId itemId, long delta)
    {
        _totalDeltaByItemId.TryGetValue(itemId, out long current);
        long next = current + delta;
        if (next == 0)
        {
            _totalDeltaByItemId.Remove(itemId);
        }
        else
        {
            _totalDeltaByItemId[itemId] = next;
        }
    }
}