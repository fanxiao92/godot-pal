namespace Pal.Gameplay.Narrative;

/// <summary>
/// Lightweight strongly typed identifier for a host-declared narrative execution context
/// (for example <c>Exploration</c>, <c>Battle</c>, or any custom host context).
/// </summary>
public readonly struct NarrativeContextId : IEquatable<NarrativeContextId>, IComparable<NarrativeContextId>
{
    private readonly string? _value;

    public NarrativeContextId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("NarrativeContextId cannot be null or whitespace.", nameof(value));
        }

        var trimmed = value.Trim();
        if (trimmed.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("NarrativeContextId cannot contain whitespace.", nameof(value));
        }

        _value = trimmed;
    }

    public static NarrativeContextId Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static NarrativeContextId Parse(string value) => new(value);

    public static bool TryParse(string? value, out NarrativeContextId contextId)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var trimmed = value.Trim();
            if (!trimmed.Any(char.IsWhiteSpace))
            {
                contextId = new NarrativeContextId(trimmed);
                return true;
            }
        }

        contextId = default;
        return false;
    }

    public bool Equals(NarrativeContextId other) => StringComparer.Ordinal.Equals(_value, other._value);

    public override bool Equals(object? obj) => obj is NarrativeContextId other && Equals(other);

    public override int GetHashCode() => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    public int CompareTo(NarrativeContextId other) => StringComparer.Ordinal.Compare(_value, other._value);

    public static bool operator ==(NarrativeContextId left, NarrativeContextId right) => left.Equals(right);

    public static bool operator !=(NarrativeContextId left, NarrativeContextId right) => !left.Equals(right);

    public static bool operator <(NarrativeContextId left, NarrativeContextId right) => left.CompareTo(right) < 0;

    public static bool operator <=(NarrativeContextId left, NarrativeContextId right) => left.CompareTo(right) <= 0;

    public static bool operator >(NarrativeContextId left, NarrativeContextId right) => left.CompareTo(right) > 0;

    public static bool operator >=(NarrativeContextId left, NarrativeContextId right) => left.CompareTo(right) >= 0;

    public override string ToString() => _value ?? "<invalid>";
}
