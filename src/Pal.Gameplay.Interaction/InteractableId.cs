namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable stable identifier for an interactable object preserving original display casing while comparing
/// with culture-independent <see cref="StringComparer.OrdinalIgnoreCase"/>.
/// </summary>
public readonly struct InteractableId : IEquatable<InteractableId>, IComparable<InteractableId>
{
    private readonly string? _value;

    public InteractableId(string value)
    {
        if (!InteractionValueGuards.IsValidIdentifier(value))
        {
            throw new ArgumentException("InteractableId cannot be null, empty, whitespace, or have leading/trailing whitespace.", nameof(value));
        }

        _value = value;
    }

    public static InteractableId Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static InteractableId Parse(string value) => new(value);

    public static bool TryParse(string? value, out InteractableId interactableId)
    {
        if (InteractionValueGuards.IsValidIdentifier(value))
        {
            interactableId = new InteractableId(value!);
            return true;
        }

        interactableId = default;
        return false;
    }

    public static bool IsValidName(string? value) => InteractionValueGuards.IsValidIdentifier(value);

    public bool Equals(InteractableId other)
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

    public override bool Equals(object? obj) => obj is InteractableId other && Equals(other);

    public override int GetHashCode() => _value is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(_value);

    public int CompareTo(InteractableId other)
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

    public static bool operator ==(InteractableId left, InteractableId right) => left.Equals(right);

    public static bool operator !=(InteractableId left, InteractableId right) => !left.Equals(right);

    public static bool operator <(InteractableId left, InteractableId right) => left.CompareTo(right) < 0;

    public static bool operator <=(InteractableId left, InteractableId right) => left.CompareTo(right) <= 0;

    public static bool operator >(InteractableId left, InteractableId right) => left.CompareTo(right) > 0;

    public static bool operator >=(InteractableId left, InteractableId right) => left.CompareTo(right) >= 0;

    public override string ToString() => _value ?? "<invalid>";
}