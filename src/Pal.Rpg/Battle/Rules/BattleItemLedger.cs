using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Battle.Rules;

/// <summary>
/// Instance-scoped battle item stock and <c>ItemId</c>-keyed soft reservation ledger.
/// Never mutates <see cref="RpgBattleSetup"/> and never accounts reservations per character.
/// </summary>
internal sealed class BattleItemLedger
{
    private readonly Dictionary<string, MutableItemStock> _stockById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _reservedCountsById = new(StringComparer.Ordinal);
    private readonly List<string> _orderedItemIds = [];

    public BattleItemLedger(IReadOnlyList<BattleItemStockEntry> frozenEntries)
    {
        ArgumentNullException.ThrowIfNull(frozenEntries);

        for (int i = 0; i < frozenEntries.Count; i++)
        {
            BattleItemStockEntry entry = frozenEntries[i];
            if (entry is null || string.IsNullOrWhiteSpace(entry.ItemId))
            {
                continue;
            }

            if (_stockById.TryGetValue(entry.ItemId, out MutableItemStock? existing))
            {
                existing.RemainingCount = checked(existing.RemainingCount + entry.Quantity);
                existing.IsBattleUsable |= entry.IsBattleUsable;
                if (string.IsNullOrWhiteSpace(existing.UseEffectId) && !string.IsNullOrWhiteSpace(entry.UseEffectId))
                {
                    existing.UseEffectId = entry.UseEffectId;
                }
            }
            else
            {
                _orderedItemIds.Add(entry.ItemId);
                _stockById.Add(entry.ItemId, new MutableItemStock(
                    entry.ItemId,
                    entry.Quantity,
                    entry.IsBattleUsable,
                    entry.UseEffectId));
            }
        }

        _orderedItemIds.Sort(StringComparer.Ordinal);
    }

    public bool TryGetStock(string itemId, out BattleItemStockState state)
    {
        if (string.IsNullOrWhiteSpace(itemId) || !_stockById.TryGetValue(itemId, out MutableItemStock? stock))
        {
            state = new BattleItemStockState(itemId ?? string.Empty, 0, 0, 0, false, null);
            return false;
        }

        int reserved = GetReservedCount(itemId);
        int available = Math.Max(0, stock.RemainingCount - reserved);
        state = new BattleItemStockState(
            stock.ItemId,
            stock.RemainingCount,
            reserved,
            available,
            stock.IsBattleUsable,
            stock.UseEffectId);
        return true;
    }

    public int GetRemainingCount(string itemId)
        => !string.IsNullOrWhiteSpace(itemId) && _stockById.TryGetValue(itemId, out MutableItemStock? stock)
            ? stock.RemainingCount
            : 0;

    public int GetReservedCount(string itemId)
        => !string.IsNullOrWhiteSpace(itemId) && _reservedCountsById.TryGetValue(itemId, out int count)
            ? count
            : 0;

    public int GetAvailableCount(string itemId)
        => Math.Max(0, GetRemainingCount(itemId) - GetReservedCount(itemId));

    public BattlePlanError ValidateReservation(string itemId, string? replacingItemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            return BattlePlanError.MissingItemId;
        }

        if (!_stockById.TryGetValue(itemId, out MutableItemStock? stock))
        {
            return BattlePlanError.UnknownItem;
        }

        if (!stock.IsBattleUsable || string.IsNullOrWhiteSpace(stock.UseEffectId))
        {
            return BattlePlanError.ItemNotBattleUsable;
        }

        int effectiveReserved = GetReservedCount(itemId);
        if (string.Equals(itemId, replacingItemId, StringComparison.Ordinal) && effectiveReserved > 0)
        {
            effectiveReserved--;
        }

        int effectiveAvailable = stock.RemainingCount - effectiveReserved;
        return effectiveAvailable >= 1
            ? BattlePlanError.None
            : BattlePlanError.InsufficientAvailableItemStock;
    }

    public void Reserve(string itemId)
    {
        _reservedCountsById.TryGetValue(itemId, out int current);
        _reservedCountsById[itemId] = checked(current + 1);
    }

    public void ReleaseReservation(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId) || !_reservedCountsById.TryGetValue(itemId, out int current))
        {
            return;
        }

        if (current <= 1)
        {
            _reservedCountsById.Remove(itemId);
        }
        else
        {
            _reservedCountsById[itemId] = current - 1;
        }
    }

    public void ClearAllReservations() => _reservedCountsById.Clear();

    public bool CanConsumeNow(string itemId, out string? useEffectId)
    {
        useEffectId = null;
        if (string.IsNullOrWhiteSpace(itemId) || !_stockById.TryGetValue(itemId, out MutableItemStock? stock))
        {
            return false;
        }

        if (!stock.IsBattleUsable || string.IsNullOrWhiteSpace(stock.UseEffectId) || stock.RemainingCount <= 0)
        {
            return false;
        }

        useEffectId = stock.UseEffectId;
        return true;
    }

    public bool TryConsumeOne(string itemId, bool releaseSoftReservation, out int remainingAfter, out string? useEffectId)
    {
        if (releaseSoftReservation)
        {
            ReleaseReservation(itemId);
        }

        if (!CanConsumeNow(itemId, out useEffectId))
        {
            remainingAfter = GetRemainingCount(itemId);
            return false;
        }

        MutableItemStock stock = _stockById[itemId];
        stock.RemainingCount--;
        remainingAfter = stock.RemainingCount;
        return true;
    }

    public IReadOnlyList<BattleItemStockState> ExportStates()
    {
        if (_orderedItemIds.Count == 0)
        {
            return Array.Empty<BattleItemStockState>();
        }

        var result = new BattleItemStockState[_orderedItemIds.Count];
        for (int i = 0; i < _orderedItemIds.Count; i++)
        {
            TryGetStock(_orderedItemIds[i], out BattleItemStockState state);
            result[i] = state;
        }

        return Array.AsReadOnly(result);
    }

    public (string ItemId, int RemainingCount)[] CaptureRemainingCounts()
    {
        if (_orderedItemIds.Count == 0)
        {
            return [];
        }

        var snapshot = new (string ItemId, int RemainingCount)[_orderedItemIds.Count];
        for (int i = 0; i < _orderedItemIds.Count; i++)
        {
            string id = _orderedItemIds[i];
            snapshot[i] = (id, _stockById[id].RemainingCount);
        }

        return snapshot;
    }

    public void RestoreRemainingCounts(IReadOnlyList<(string ItemId, int RemainingCount)> snapshot)
    {
        _reservedCountsById.Clear();
        for (int i = 0; i < snapshot.Count; i++)
        {
            (string itemId, int remaining) = snapshot[i];
            if (_stockById.TryGetValue(itemId, out MutableItemStock? stock))
            {
                stock.RemainingCount = remaining;
            }
        }
    }

    private sealed class MutableItemStock(string itemId, int remainingCount, bool isBattleUsable, string? useEffectId)
    {
        public string ItemId { get; } = itemId;

        public int RemainingCount { get; set; } = remainingCount;

        public bool IsBattleUsable { get; set; } = isBattleUsable;

        public string? UseEffectId { get; set; } = useEffectId;
    }
}
