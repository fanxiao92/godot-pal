namespace Pal.Gameplay.Inventory;

/// <summary>
/// Immutable value-type snapshot pairing a stable <see cref="SlotIndex"/> with its occupied
/// <see cref="InventoryItemStack"/>.
/// </summary>
public readonly record struct InventorySlotEntry
{
    public InventorySlotEntry(int slotIndex, InventoryItemStack stack)
    {
        if (slotIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "SlotIndex cannot be negative.");
        }

        if (!stack.IsValid)
        {
            throw new ArgumentException("Stack must be valid.", nameof(stack));
        }

        SlotIndex = slotIndex;
        Stack = stack;
    }

    public int SlotIndex { get; }

    public InventoryItemStack Stack { get; }

    public IInventoryItem Item => Stack.Item;

    public ItemId ItemId => Stack.ItemId;

    public int Count => Stack.Count;

    public bool IsValid => SlotIndex >= 0 && Stack.IsValid;

    public override string ToString()
        => IsValid ? $"InventorySlotEntry(Slot={SlotIndex}, ItemId={ItemId}, Count={Count})" : "InventorySlotEntry(Invalid)";
}