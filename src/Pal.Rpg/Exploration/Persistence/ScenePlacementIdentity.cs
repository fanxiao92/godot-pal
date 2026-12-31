namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Strongly-typed stable identifier for a scene/map.
/// Uses exact <see cref="StringComparer.Ordinal"/> equality and ordering.
/// </summary>
public readonly struct SceneId : IEquatable<SceneId>, IComparable<SceneId>
{
    private readonly string? _value;

    public SceneId(string value)
    {
        _value = PersistenceKeyValidation.ValidateIdentifierOrThrow(value, nameof(value));
    }

    public static SceneId Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static bool TryCreate(string? value, out SceneId sceneId)
    {
        if (PersistenceKeyValidation.IsValidIdentifier(value))
        {
            sceneId = new SceneId(value!);
            return true;
        }

        sceneId = Invalid;
        return false;
    }

    public bool Equals(SceneId other)
        => StringComparer.Ordinal.Equals(_value, other._value);

    public override bool Equals(object? obj)
        => obj is SceneId other && Equals(other);

    public override int GetHashCode()
        => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    public int CompareTo(SceneId other)
        => string.CompareOrdinal(Value, other.Value);

    public static bool operator ==(SceneId left, SceneId right) => left.Equals(right);

    public static bool operator !=(SceneId left, SceneId right) => !left.Equals(right);

    public static bool operator <(SceneId left, SceneId right) => left.CompareTo(right) < 0;

    public static bool operator <=(SceneId left, SceneId right) => left.CompareTo(right) <= 0;

    public static bool operator >(SceneId left, SceneId right) => left.CompareTo(right) > 0;

    public static bool operator >=(SceneId left, SceneId right) => left.CompareTo(right) >= 0;

    public override string ToString() => IsValid ? Value : "SceneId(Invalid)";
}

/// <summary>
/// Strongly-typed stable identifier for a single placed object instance within a scene.
/// Uses exact <see cref="StringComparer.Ordinal"/> equality and ordering.
/// </summary>
public readonly struct PlacementId : IEquatable<PlacementId>, IComparable<PlacementId>
{
    private readonly string? _value;

    public PlacementId(string value)
    {
        _value = PersistenceKeyValidation.ValidateIdentifierOrThrow(value, nameof(value));
    }

    public static PlacementId Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static bool TryCreate(string? value, out PlacementId placementId)
    {
        if (PersistenceKeyValidation.IsValidIdentifier(value))
        {
            placementId = new PlacementId(value!);
            return true;
        }

        placementId = Invalid;
        return false;
    }

    public bool Equals(PlacementId other)
        => StringComparer.Ordinal.Equals(_value, other._value);

    public override bool Equals(object? obj)
        => obj is PlacementId other && Equals(other);

    public override int GetHashCode()
        => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    public int CompareTo(PlacementId other)
        => string.CompareOrdinal(Value, other.Value);

    public static bool operator ==(PlacementId left, PlacementId right) => left.Equals(right);

    public static bool operator !=(PlacementId left, PlacementId right) => !left.Equals(right);

    public static bool operator <(PlacementId left, PlacementId right) => left.CompareTo(right) < 0;

    public static bool operator <=(PlacementId left, PlacementId right) => left.CompareTo(right) <= 0;

    public static bool operator >(PlacementId left, PlacementId right) => left.CompareTo(right) > 0;

    public static bool operator >=(PlacementId left, PlacementId right) => left.CompareTo(right) >= 0;

    public override string ToString() => IsValid ? Value : "PlacementId(Invalid)";
}

/// <summary>
/// Two-segment stable identity <c>(SceneId, PlacementId)</c> uniquely addressing a single
/// persistable object instance across all scenes.
/// </summary>
public readonly struct ScenePlacementId : IEquatable<ScenePlacementId>, IComparable<ScenePlacementId>
{
    public ScenePlacementId(SceneId sceneId, PlacementId placementId)
    {
        if (!sceneId.IsValid)
        {
            throw new ArgumentException("SceneId must be valid.", nameof(sceneId));
        }

        if (!placementId.IsValid)
        {
            throw new ArgumentException("PlacementId must be valid.", nameof(placementId));
        }

        SceneId = sceneId;
        PlacementId = placementId;
    }

    public static ScenePlacementId Invalid => default;

    public SceneId SceneId { get; }

    public PlacementId PlacementId { get; }

    public bool IsValid => SceneId.IsValid && PlacementId.IsValid;

    public static bool TryCreate(SceneId sceneId, PlacementId placementId, out ScenePlacementId id)
    {
        if (sceneId.IsValid && placementId.IsValid)
        {
            id = new ScenePlacementId(sceneId, placementId);
            return true;
        }

        id = Invalid;
        return false;
    }

    public static bool TryCreate(string? sceneId, string? placementId, out ScenePlacementId id)
    {
        if (SceneId.TryCreate(sceneId, out SceneId parsedSceneId)
            && PlacementId.TryCreate(placementId, out PlacementId parsedPlacementId))
        {
            id = new ScenePlacementId(parsedSceneId, parsedPlacementId);
            return true;
        }

        id = Invalid;
        return false;
    }

    public bool Equals(ScenePlacementId other)
        => SceneId.Equals(other.SceneId) && PlacementId.Equals(other.PlacementId);

    public override bool Equals(object? obj)
        => obj is ScenePlacementId other && Equals(other);

    public override int GetHashCode()
        => HashCode.Combine(SceneId, PlacementId);

    public int CompareTo(ScenePlacementId other)
    {
        int sceneCompare = SceneId.CompareTo(other.SceneId);
        return sceneCompare != 0 ? sceneCompare : PlacementId.CompareTo(other.PlacementId);
    }

    public static bool operator ==(ScenePlacementId left, ScenePlacementId right) => left.Equals(right);

    public static bool operator !=(ScenePlacementId left, ScenePlacementId right) => !left.Equals(right);

    public static bool operator <(ScenePlacementId left, ScenePlacementId right) => left.CompareTo(right) < 0;

    public static bool operator <=(ScenePlacementId left, ScenePlacementId right) => left.CompareTo(right) <= 0;

    public static bool operator >(ScenePlacementId left, ScenePlacementId right) => left.CompareTo(right) > 0;

    public static bool operator >=(ScenePlacementId left, ScenePlacementId right) => left.CompareTo(right) >= 0;

    public override string ToString()
        => IsValid ? $"{SceneId.Value}/{PlacementId.Value}" : "ScenePlacementId(Invalid)";
}