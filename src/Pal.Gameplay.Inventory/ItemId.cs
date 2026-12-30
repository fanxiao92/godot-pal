namespace Pal.Gameplay.Inventory;

/// <summary>
/// Strongly typed positive integer identifier for an inventory item definition.
/// Value <c>0</c> is reserved for the <see cref="Invalid"/> sentinel.
/// </summary>
public readonly record struct ItemId : IComparable<ItemId>
{
    public ItemId(int value)
    {
        if (value <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "ItemId must be a positive integer.");
        }

        Value = value;
    }

    public int Value { get; }

    public static ItemId Invalid => default;

    public bool IsValid => Value > 0;

    public static bool TryCreate(int value, out ItemId itemId)
    {
        if (value > 0)
        {
            itemId = new ItemId(value);
            return true;
        }

        itemId = default;
        return false;
    }

    public int CompareTo(ItemId other) => Value.CompareTo(other.Value);

    public static bool operator <(ItemId left, ItemId right) => left.Value < right.Value;

    public static bool operator <=(ItemId left, ItemId right) => left.Value <= right.Value;

    public static bool operator >(ItemId left, ItemId right) => left.Value > right.Value;

    public static bool operator >=(ItemId left, ItemId right) => left.Value >= right.Value;

    public override string ToString() => IsValid ? $"ItemId({Value})" : "ItemId(Invalid)";
}