namespace Pal.Core.State;

/// <summary>An immutable inventory slot value, including the reserved in-use WORD.</summary>
public sealed record InventorySlot(int ItemId, int Amount, int AmountInUse);

/// <summary>Host-owned inventory, explicitly seeded once. Occupied but depleted slots remain
/// occupied until load or menu entry; consumers own equipment and script flow.</summary>
public sealed class InventoryLiveState
{
    public const int Capacity = 256;
    private readonly InventorySlot[] slots = new InventorySlot[Capacity];
    public IReadOnlyList<InventorySlot> Slots { get; }
    // iCurInvMenuItem is transient, shared by selectors of this bag, never part of a slot snapshot.
    internal int SelectedSlot { get; set; }
    internal void RestoreFrom(InventoryLiveState source) => Array.Copy(source.slots, slots, Capacity);

    public InventoryLiveState(IReadOnlyList<InventorySlot> initialItems)
    {
        ArgumentNullException.ThrowIfNull(initialItems);
        if (initialItems.Count > Capacity) throw new InvalidDataException("Inventory requires at most 256 occupied slots.");
        var ids = new HashSet<int>();
        for (int i = 0; i < initialItems.Count; i++)
        {
            var item = initialItems[i];
            if (item is null || item.ItemId is < 1 or > 65535 || !ids.Add(item.ItemId)
                || item.Amount is < 0 or > 99 || item.AmountInUse is < 0 or > 65535)
                throw new InvalidDataException("Inventory seed requires unique nonzero WORD item IDs, amounts 0..99 and in-use WORDs.");
            slots[i] = item with { };
        }
        for (int i = initialItems.Count; i < Capacity; i++) slots[i] = new(0, 0, 0);
        Slots = System.Array.AsReadOnly(slots);
    }

    /// <summary>PAL_CompressInventory: move whole stocked rows, then clear the unused tail.</summary>
    public void Compress()
    {
        int next = 0;
        foreach (var slot in slots)
            if (slot.Amount > 0) slots[next++] = slot;
        Array.Fill(slots, new InventorySlot(0, 0, 0), next, Capacity - next);
    }

    public int GetAmount(int itemId)
    {
        ValidateItem(itemId);
        if (itemId == 0) return 0;
        int index = Find(itemId);
        return index < Capacity && slots[index].ItemId == itemId ? slots[index].Amount : 0;
    }

    /// <summary>Signed WORD add-command operand; zero means add one. Returns the reference
    /// 1/0/negative-shortage result, not a transaction-success boolean.</summary>
    public int AddItem(int itemId, int amount)
    {
        ValidateItem(itemId);
        if (amount is < -32768 or > 32767) throw new ArgumentOutOfRangeException(nameof(amount));
        return Change(itemId, amount == 0 ? 1 : amount);
    }

    /// <summary>Unsigned WORD remove-command operand; zero means remove one. Equipment fallback
    /// and the branch decision are the caller's responsibility.</summary>
    public int RemoveItem(int itemId, int amount)
    {
        ValidateItem(itemId);
        if (amount is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(amount));
        return Change(itemId, amount == 0 ? -1 : -amount);
    }

    /// <summary>script.c 0x0018's in-place exchange branch: when the incoming item occupies
    /// exactly one copy here and the displaced item is present in no slot (a depleted slot with
    /// its id still counts as present), the displaced item replaces the incoming item's slot —
    /// the reference avoids removing and re-appending at the tail. Returns false without any
    /// write whenever a precondition fails; the caller then runs the remove/add arms.</summary>
    public bool TryExchangeSingle(int newItemId, int oldItemId)
    {
        ValidateItem(newItemId);
        ValidateItem(oldItemId);
        if (newItemId == 0 || oldItemId == 0 || newItemId == oldItemId) return false;
        int index = Find(newItemId);
        if (index == Capacity || slots[index].ItemId != newItemId || slots[index].Amount != 1) return false;
        int existing = Find(oldItemId);
        if (existing != Capacity && slots[existing].ItemId == oldItemId) return false;
        slots[index] = slots[index] with { ItemId = oldItemId };
        return true;
    }

    private int Change(int itemId, int amount)
    {
        if (itemId == 0) return 0;
        int index = Find(itemId);
        if (index == Capacity) return 0;
        InventorySlot slot = slots[index];
        bool found = slot.ItemId == itemId;
        if (amount > 0)
        {
            // The supported signed-WORD add domain cannot overflow the reference USHORT
            // assignment before its 99 cap (at most 99 + 32767).
            slots[index] = slot with { ItemId = itemId, Amount = Math.Min(99, (found ? slot.Amount : 0) + amount) };
            return 1;
        }
        if (!found) return 0;
        int remaining = slot.Amount + amount;
        slots[index] = slot with { Amount = Math.Max(0, remaining) };
        // global.c:1165 checks the physical successor before repacking or appending worn rows.
        if (remaining == 0 && index == SelectedSlot && index > 0 && index + 1 < Capacity && slots[index + 1].Amount == 0)
            SelectedSlot--;
        return remaining < 0 ? remaining : 1;
    }

    private int Find(int itemId)
    {
        int index = 0;
        while (index < Capacity && slots[index].ItemId != 0 && slots[index].ItemId != itemId) index++;
        return index;
    }

    private static void ValidateItem(int itemId)
    {
        if (itemId is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(itemId));
    }
}
