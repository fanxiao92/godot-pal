namespace Pal.Gameplay.Narrative;

/// <summary>
/// Lightweight strongly typed identifier for a host-declared external reference domain
/// (for example an item table, actor roster, or scene waypoint namespace).
/// </summary>
public readonly struct NarrativeReferenceDomainId : IEquatable<NarrativeReferenceDomainId>, IComparable<NarrativeReferenceDomainId>
{
    private readonly string? _value;

    public NarrativeReferenceDomainId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("NarrativeReferenceDomainId cannot be null or whitespace.", nameof(value));
        }

        var trimmed = value.Trim();
        if (trimmed.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("NarrativeReferenceDomainId cannot contain whitespace.", nameof(value));
        }

        _value = trimmed;
    }

    public static NarrativeReferenceDomainId Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static NarrativeReferenceDomainId Parse(string value) => new(value);

    public static bool TryParse(string? value, out NarrativeReferenceDomainId domainId)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var trimmed = value.Trim();
            if (!trimmed.Any(char.IsWhiteSpace))
            {
                domainId = new NarrativeReferenceDomainId(trimmed);
                return true;
            }
        }

        domainId = default;
        return false;
    }

    public bool Equals(NarrativeReferenceDomainId other) => StringComparer.Ordinal.Equals(_value, other._value);

    public override bool Equals(object? obj) => obj is NarrativeReferenceDomainId other && Equals(other);

    public override int GetHashCode() => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    public int CompareTo(NarrativeReferenceDomainId other) => StringComparer.Ordinal.Compare(_value, other._value);

    public static bool operator ==(NarrativeReferenceDomainId left, NarrativeReferenceDomainId right) => left.Equals(right);

    public static bool operator !=(NarrativeReferenceDomainId left, NarrativeReferenceDomainId right) => !left.Equals(right);

    public static bool operator <(NarrativeReferenceDomainId left, NarrativeReferenceDomainId right) => left.CompareTo(right) < 0;

    public static bool operator <=(NarrativeReferenceDomainId left, NarrativeReferenceDomainId right) => left.CompareTo(right) <= 0;

    public static bool operator >(NarrativeReferenceDomainId left, NarrativeReferenceDomainId right) => left.CompareTo(right) > 0;

    public static bool operator >=(NarrativeReferenceDomainId left, NarrativeReferenceDomainId right) => left.CompareTo(right) >= 0;

    public override string ToString() => _value ?? "<invalid>";
}
