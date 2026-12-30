namespace Pal.Gameplay.Inventory;

/// <summary>
/// Immutable flat item category tag preserving original display casing while comparing
/// with culture-independent <see cref="StringComparer.OrdinalIgnoreCase"/>.
/// </summary>
public readonly struct ItemCategory : IEquatable<ItemCategory>, IComparable<ItemCategory>
{
    private readonly string? _value;

    public ItemCategory(string value)
    {
        if (!InventoryValueGuards.IsValidIdentifier(value))
        {
            throw new ArgumentException("ItemCategory cannot be null, empty, whitespace, or have leading/trailing whitespace.", nameof(value));
        }

        _value = value;
    }

    public static ItemCategory Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static ItemCategory Parse(string value) => new(value);

    public static bool TryParse(string? value, out ItemCategory category)
    {
        if (InventoryValueGuards.IsValidIdentifier(value))
        {
            category = new ItemCategory(value!);
            return true;
        }

        category = default;
        return false;
    }

    public static bool IsValidName(string? value) => InventoryValueGuards.IsValidIdentifier(value);

    public bool Equals(ItemCategory other)
    {
        if (_value is null)
        {
            return other._value is null;
        }

        if (other._value is null)
        {
            return false;
        }

        return StringComparer.OrdinalIgnoreCase.Equals(_value, other._value);
    }

    public override bool Equals(object? obj) => obj is ItemCategory other && Equals(other);

    public override int GetHashCode() => _value is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(_value);

    public int CompareTo(ItemCategory other)
    {
        if (_value is null)
        {
            return other._value is null ? 0 : -1;
        }

        if (other._value is null)
        {
            return 1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(_value, other._value);
    }

    public static bool operator ==(ItemCategory left, ItemCategory right) => left.Equals(right);

    public static bool operator !=(ItemCategory left, ItemCategory right) => !left.Equals(right);

    public static bool operator <(ItemCategory left, ItemCategory right) => left.CompareTo(right) < 0;

    public static bool operator <=(ItemCategory left, ItemCategory right) => left.CompareTo(right) <= 0;

    public static bool operator >(ItemCategory left, ItemCategory right) => left.CompareTo(right) > 0;

    public static bool operator >=(ItemCategory left, ItemCategory right) => left.CompareTo(right) >= 0;

    public override string ToString() => _value ?? "<invalid>";
}