namespace Pal.Gameplay.Inventory;

/// <summary>
/// Immutable zero-allocation value-type payload pairing a read-only <see cref="IInventoryItem"/>
/// with a container-owned positive quantity.
/// </summary>
public readonly record struct InventoryItemStack
{
    public InventoryItemStack(IInventoryItem item, int count)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!item.ItemId.IsValid)
        {
            throw new ArgumentException("Item must have a valid positive ItemId.", nameof(item));
        }

        if (item.MaxStack < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(item), item.MaxStack, "Item MaxStack must be at least 1.");
        }

        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "Stack count must be greater than zero.");
        }

        if (item.MaxStack == 1 && count > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "Non-stackable items cannot have a stack count greater than 1.");
        }

        Item = item;
        Count = count;
    }

    public IInventoryItem Item { get; }

    public int Count { get; }

    public ItemId ItemId => Item is null ? ItemId.Invalid : Item.ItemId;

    public bool IsValid
        => Item is not null
            && Item.ItemId.IsValid
            && Item.MaxStack >= 1
            && Count > 0
            && (Item.MaxStack > 1 || Count == 1);

    public override string ToString()
        => IsValid ? $"InventoryItemStack({Item.ItemId}, Count={Count})" : "InventoryItemStack(Invalid)";
}