namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable stable identifier for an interaction option preserving original display casing while comparing
/// with culture-independent <see cref="StringComparer.OrdinalIgnoreCase"/>.
/// </summary>
public readonly struct InteractionOptionId : IEquatable<InteractionOptionId>, IComparable<InteractionOptionId>
{
    private readonly string? _value;

    public InteractionOptionId(string value)
    {
        if (!InteractionValueGuards.IsValidIdentifier(value))
        {
            throw new ArgumentException("InteractionOptionId cannot be null, empty, whitespace, or have leading/trailing whitespace.", nameof(value));
        }

        _value = value;
    }

    public static InteractionOptionId Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static InteractionOptionId Parse(string value) => new(value);

    public static bool TryParse(string? value, out InteractionOptionId optionId)
    {
        if (InteractionValueGuards.IsValidIdentifier(value))
        {
            optionId = new InteractionOptionId(value!);
            return true;
        }

        optionId = default;
        return false;
    }

    public static bool IsValidName(string? value) => InteractionValueGuards.IsValidIdentifier(value);

    public bool Equals(InteractionOptionId other)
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

    public override bool Equals(object? obj) => obj is InteractionOptionId other && Equals(other);

    public override int GetHashCode() => _value is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(_value);

    public int CompareTo(InteractionOptionId other)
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

    public static bool operator ==(InteractionOptionId left, InteractionOptionId right) => left.Equals(right);

    public static bool operator !=(InteractionOptionId left, InteractionOptionId right) => !left.Equals(right);

    public static bool operator <(InteractionOptionId left, InteractionOptionId right) => left.CompareTo(right) < 0;

    public static bool operator <=(InteractionOptionId left, InteractionOptionId right) => left.CompareTo(right) <= 0;

    public static bool operator >(InteractionOptionId left, InteractionOptionId right) => left.CompareTo(right) > 0;

    public static bool operator >=(InteractionOptionId left, InteractionOptionId right) => left.CompareTo(right) >= 0;

    public override string ToString() => _value ?? "<invalid>";
}