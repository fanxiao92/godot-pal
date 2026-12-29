namespace Pal.Gameplay.Inventory;

/// <summary>
/// Minimal immutable built-in <see cref="IInventoryItem"/> implementation for pure .NET tests
/// and standalone sandboxes.
/// </summary>
public sealed class SimpleInventoryItem : IInventoryItem
{
    public SimpleInventoryItem(ItemId itemId, int maxStack = 1)
    {
        if (!itemId.IsValid)
        {
            throw new ArgumentException("ItemId must be valid (positive).", nameof(itemId));
        }

        if (maxStack < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStack), maxStack, "MaxStack must be at least 1.");
        }

        ItemId = itemId;
        MaxStack = maxStack;
    }

    public ItemId ItemId { get; }

    public int MaxStack { get; }

    public bool IsStackable => MaxStack > 1;

    public bool CanStackWith(IInventoryItem other)
    {
        if (other is null || MaxStack <= 1)
        {
            return false;
        }

        return other is SimpleInventoryItem otherSimple
            && otherSimple.MaxStack > 1
            && ItemId == otherSimple.ItemId
            && MaxStack == otherSimple.MaxStack;
    }

    public override string ToString() => $"SimpleInventoryItem({ItemId}, MaxStack={MaxStack})";
}