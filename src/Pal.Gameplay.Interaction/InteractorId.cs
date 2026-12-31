namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable stable identifier for an interactor preserving original display casing while comparing
/// with culture-independent <see cref="StringComparer.OrdinalIgnoreCase"/>.
/// </summary>
public readonly struct InteractorId : IEquatable<InteractorId>, IComparable<InteractorId>
{
    private readonly string? _value;

    public InteractorId(string value)
    {
        if (!InteractionValueGuards.IsValidIdentifier(value))
        {
            throw new ArgumentException("InteractorId cannot be null, empty, whitespace, or have leading/trailing whitespace.", nameof(value));
        }

        _value = value;
    }

    public static InteractorId Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static InteractorId Parse(string value) => new(value);

    public static bool TryParse(string? value, out InteractorId interactorId)
    {
        if (InteractionValueGuards.IsValidIdentifier(value))
        {
            interactorId = new InteractorId(value!);
            return true;
        }

        interactorId = default;
        return false;
    }

    public static bool IsValidName(string? value) => InteractionValueGuards.IsValidIdentifier(value);

    public bool Equals(InteractorId other)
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

    public override bool Equals(object? obj) => obj is InteractorId other && Equals(other);

    public override int GetHashCode() => _value is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(_value);

    public int CompareTo(InteractorId other)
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

    public static bool operator ==(InteractorId left, InteractorId right) => left.Equals(right);

    public static bool operator !=(InteractorId left, InteractorId right) => !left.Equals(right);

    public static bool operator <(InteractorId left, InteractorId right) => left.CompareTo(right) < 0;

    public static bool operator <=(InteractorId left, InteractorId right) => left.CompareTo(right) <= 0;

    public static bool operator >(InteractorId left, InteractorId right) => left.CompareTo(right) > 0;

    public static bool operator >=(InteractorId left, InteractorId right) => left.CompareTo(right) >= 0;

    public override string ToString() => _value ?? "<invalid>";
}