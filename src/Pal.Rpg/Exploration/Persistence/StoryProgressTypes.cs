namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Strongly-typed non-empty identifier for a declared story progress variable.
/// Uses exact <see cref="StringComparer.Ordinal"/> equality and ordering.
/// </summary>
public readonly struct StoryProgressKey : IEquatable<StoryProgressKey>, IComparable<StoryProgressKey>
{
    private readonly string? _value;

    public StoryProgressKey(string value)
    {
        _value = PersistenceKeyValidation.ValidateIdentifierOrThrow(value, nameof(value));
    }

    public static StoryProgressKey Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static bool TryCreate(string? value, out StoryProgressKey key)
    {
        if (PersistenceKeyValidation.IsValidIdentifier(value))
        {
            key = new StoryProgressKey(value!);
            return true;
        }

        key = Invalid;
        return false;
    }

    public bool Equals(StoryProgressKey other)
        => StringComparer.Ordinal.Equals(_value, other._value);

    public override bool Equals(object? obj)
        => obj is StoryProgressKey other && Equals(other);

    public override int GetHashCode()
        => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    public int CompareTo(StoryProgressKey other)
        => string.CompareOrdinal(Value, other.Value);

    public static bool operator ==(StoryProgressKey left, StoryProgressKey right) => left.Equals(right);

    public static bool operator !=(StoryProgressKey left, StoryProgressKey right) => !left.Equals(right);

    public static bool operator <(StoryProgressKey left, StoryProgressKey right) => left.CompareTo(right) < 0;

    public static bool operator <=(StoryProgressKey left, StoryProgressKey right) => left.CompareTo(right) <= 0;

    public static bool operator >(StoryProgressKey left, StoryProgressKey right) => left.CompareTo(right) > 0;

    public static bool operator >=(StoryProgressKey left, StoryProgressKey right) => left.CompareTo(right) >= 0;

    public override string ToString() => IsValid ? Value : "StoryProgressKey(Invalid)";
}

/// <summary>
/// Schema declaration for a single strongly-typed story progress variable.
/// </summary>
public sealed record StoryProgressKeyDefinition(
    StoryProgressKey Key,
    PersistenceValueKind Kind,
    PersistenceValue DefaultValue,
    int? MinValue = null,
    int? MaxValue = null)
{
    public static StoryProgressKeyDefinition Bool(StoryProgressKey key, bool defaultValue = false)
        => new(key, PersistenceValueKind.Bool, PersistenceValue.FromBool(defaultValue));

    public static StoryProgressKeyDefinition Int32(
        StoryProgressKey key,
        int defaultValue = 0,
        int? minValue = null,
        int? maxValue = null)
        => new(key, PersistenceValueKind.Int32, PersistenceValue.FromInt32(defaultValue), minValue, maxValue);
}

/// <summary>
/// Immutable sparse dirty entry exported from or imported into a <see cref="StoryProgressStore"/>.
/// </summary>
public readonly record struct StoryProgressEntry(StoryProgressKey Key, PersistenceValue Value)
    : IComparable<StoryProgressEntry>
{
    public int CompareTo(StoryProgressEntry other) => Key.CompareTo(other.Key);
}

/// <summary>
/// Result of attempting to build an immutable <see cref="StoryProgressSchema"/>.
/// </summary>
public sealed class StoryProgressSchemaResult
{
    private StoryProgressSchemaResult(StoryProgressSchema? schema, IReadOnlyList<PersistenceValidationError> errors)
    {
        Schema = schema;
        Errors = errors;
    }

    public bool IsSuccess => Schema is not null && Errors.Count == 0;

    public bool IsFailure => !IsSuccess;

    public StoryProgressSchema? Schema { get; }

    public IReadOnlyList<PersistenceValidationError> Errors { get; }

    internal static StoryProgressSchemaResult Success(StoryProgressSchema schema)
        => new(schema, System.Collections.ObjectModel.ReadOnlyCollection<PersistenceValidationError>.Empty);

    internal static StoryProgressSchemaResult Failure(IReadOnlyList<PersistenceValidationError> errors)
        => new(null, errors);
}