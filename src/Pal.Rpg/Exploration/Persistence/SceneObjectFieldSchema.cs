using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Strongly-typed non-empty identifier for a persistable scene object field.
/// Uses exact <see cref="StringComparer.Ordinal"/> equality and ordering.
/// </summary>
public readonly struct SceneObjectFieldKey : IEquatable<SceneObjectFieldKey>, IComparable<SceneObjectFieldKey>
{
    private readonly string? _value;

    public SceneObjectFieldKey(string value)
    {
        _value = PersistenceKeyValidation.ValidateIdentifierOrThrow(value, nameof(value));
    }

    public static SceneObjectFieldKey Invalid => default;

    public bool IsValid => _value is not null;

    public string Value => _value ?? string.Empty;

    public static bool TryCreate(string? value, out SceneObjectFieldKey key)
    {
        if (PersistenceKeyValidation.IsValidIdentifier(value))
        {
            key = new SceneObjectFieldKey(value!);
            return true;
        }

        key = Invalid;
        return false;
    }

    public bool Equals(SceneObjectFieldKey other)
        => StringComparer.Ordinal.Equals(_value, other._value);

    public override bool Equals(object? obj)
        => obj is SceneObjectFieldKey other && Equals(other);

    public override int GetHashCode()
        => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    public int CompareTo(SceneObjectFieldKey other)
        => string.CompareOrdinal(Value, other.Value);

    public static bool operator ==(SceneObjectFieldKey left, SceneObjectFieldKey right) => left.Equals(right);

    public static bool operator !=(SceneObjectFieldKey left, SceneObjectFieldKey right) => !left.Equals(right);

    public static bool operator <(SceneObjectFieldKey left, SceneObjectFieldKey right) => left.CompareTo(right) < 0;

    public static bool operator <=(SceneObjectFieldKey left, SceneObjectFieldKey right) => left.CompareTo(right) <= 0;

    public static bool operator >(SceneObjectFieldKey left, SceneObjectFieldKey right) => left.CompareTo(right) > 0;

    public static bool operator >=(SceneObjectFieldKey left, SceneObjectFieldKey right) => left.CompareTo(right) >= 0;

    public override string ToString() => IsValid ? Value : "SceneObjectFieldKey(Invalid)";
}

/// <summary>
/// Built-in standard scene object field keys guaranteed to be present in every
/// <see cref="SceneObjectFieldSchema"/>.
/// </summary>
public static class SceneObjectStandardFields
{
    public static readonly SceneObjectFieldKey IsRemoved = new("IsRemoved");
    public static readonly SceneObjectFieldKey IsOpened = new("IsOpened");
    public static readonly SceneObjectFieldKey IsUnlocked = new("IsUnlocked");
    public static readonly SceneObjectFieldKey StatePhase = new("StatePhase");

    public static bool IsStandardField(SceneObjectFieldKey key)
        => key == IsRemoved || key == IsOpened || key == IsUnlocked || key == StatePhase;
}

/// <summary>
/// Schema declaration for a single strongly-typed scene object state field.
/// </summary>
public sealed record SceneObjectFieldDefinition(
    SceneObjectFieldKey Key,
    PersistenceValueKind Kind,
    int? MinValue = null,
    int? MaxValue = null)
{
    public static SceneObjectFieldDefinition Bool(SceneObjectFieldKey key)
        => new(key, PersistenceValueKind.Bool);

    public static SceneObjectFieldDefinition Int32(
        SceneObjectFieldKey key,
        int? minValue = null,
        int? maxValue = null)
        => new(key, PersistenceValueKind.Int32, minValue, maxValue);
}

/// <summary>
/// Single field-level sparse delta entry belonging to a <see cref="SceneObjectStatePatch"/>.
/// </summary>
public readonly record struct SceneObjectFieldEntry(SceneObjectFieldKey FieldKey, PersistenceValue Value)
    : IComparable<SceneObjectFieldEntry>
{
    public int CompareTo(SceneObjectFieldEntry other) => FieldKey.CompareTo(other.FieldKey);
}

/// <summary>
/// Immutable, deterministically ordered sparse field patch for a single placed scene object.
/// </summary>
public sealed class SceneObjectStatePatch
{
    private readonly Dictionary<SceneObjectFieldKey, PersistenceValue> _fieldsByKey;

    public SceneObjectStatePatch(ScenePlacementId placementId, IEnumerable<SceneObjectFieldEntry> fields)
    {
        if (!placementId.IsValid)
        {
            throw new ArgumentException("ScenePlacementId must be valid.", nameof(placementId));
        }

        ArgumentNullException.ThrowIfNull(fields);

        var byKey = new Dictionary<SceneObjectFieldKey, PersistenceValue>();
        foreach (SceneObjectFieldEntry entry in fields)
        {
            if (!entry.FieldKey.IsValid)
            {
                throw new ArgumentException("Scene object field key must be valid.", nameof(fields));
            }

            if (!entry.Value.IsValid)
            {
                throw new ArgumentException(
                    $"Field '{entry.FieldKey.Value}' has an invalid PersistenceValue.",
                    nameof(fields));
            }

            if (!byKey.TryAdd(entry.FieldKey, entry.Value))
            {
                throw new ArgumentException(
                    $"Duplicate field key '{entry.FieldKey.Value}' in SceneObjectStatePatch.",
                    nameof(fields));
            }
        }

        if (byKey.Count == 0)
        {
            throw new ArgumentException("SceneObjectStatePatch must contain at least one field entry.", nameof(fields));
        }

        var sorted = new SceneObjectFieldEntry[byKey.Count];
        int i = 0;
        foreach (KeyValuePair<SceneObjectFieldKey, PersistenceValue> pair in byKey)
        {
            sorted[i++] = new SceneObjectFieldEntry(pair.Key, pair.Value);
        }

        Array.Sort(sorted, static (left, right) => left.FieldKey.CompareTo(right.FieldKey));

        PlacementId = placementId;
        Fields = Array.AsReadOnly(sorted);
        _fieldsByKey = byKey;
        FieldsByKey = new ReadOnlyDictionary<SceneObjectFieldKey, PersistenceValue>(byKey);
    }

    internal SceneObjectStatePatch(
        ScenePlacementId placementId,
        SceneObjectFieldEntry[] sortedEntries,
        Dictionary<SceneObjectFieldKey, PersistenceValue> byKey)
    {
        PlacementId = placementId;
        Fields = Array.AsReadOnly(sortedEntries);
        _fieldsByKey = byKey;
        FieldsByKey = new ReadOnlyDictionary<SceneObjectFieldKey, PersistenceValue>(byKey);
    }

    public ScenePlacementId PlacementId { get; }

    public IReadOnlyList<SceneObjectFieldEntry> Fields { get; }

    public IReadOnlyDictionary<SceneObjectFieldKey, PersistenceValue> FieldsByKey { get; }

    public bool TryGetField(SceneObjectFieldKey fieldKey, out PersistenceValue value)
    {
        if (!fieldKey.IsValid)
        {
            value = PersistenceValue.Invalid;
            return false;
        }

        return _fieldsByKey.TryGetValue(fieldKey, out value);
    }
}

/// <summary>
/// Result of attempting to build an immutable <see cref="SceneObjectFieldSchema"/>.
/// </summary>
public sealed class SceneObjectFieldSchemaResult
{
    private SceneObjectFieldSchemaResult(
        SceneObjectFieldSchema? schema,
        IReadOnlyList<PersistenceValidationError> errors)
    {
        Schema = schema;
        Errors = errors;
    }

    public bool IsSuccess => Schema is not null && Errors.Count == 0;

    public bool IsFailure => !IsSuccess;

    public SceneObjectFieldSchema? Schema { get; }

    public IReadOnlyList<PersistenceValidationError> Errors { get; }

    internal static SceneObjectFieldSchemaResult Success(SceneObjectFieldSchema schema)
        => new(schema, ReadOnlyCollection<PersistenceValidationError>.Empty);

    internal static SceneObjectFieldSchemaResult Failure(IReadOnlyList<PersistenceValidationError> errors)
        => new(null, errors);
}

/// <summary>
/// Immutable Schema-First catalog of legal scene object fields.
/// Always includes the built-in standard fields (<c>IsRemoved</c>, <c>IsOpened</c>, <c>IsUnlocked</c>,
/// <c>StatePhase</c>) plus any strongly-typed <c>Bool</c> or optionally-bounded <c>Int32</c> extension fields.
/// </summary>
public sealed class SceneObjectFieldSchema
{
    private static readonly SceneObjectFieldDefinition[] StandardDefinitions =
    [
        SceneObjectFieldDefinition.Bool(SceneObjectStandardFields.IsOpened),
        SceneObjectFieldDefinition.Bool(SceneObjectStandardFields.IsRemoved),
        SceneObjectFieldDefinition.Bool(SceneObjectStandardFields.IsUnlocked),
        SceneObjectFieldDefinition.Int32(SceneObjectStandardFields.StatePhase),
    ];

    private readonly Dictionary<SceneObjectFieldKey, SceneObjectFieldDefinition> _definitionsByKey;

    private SceneObjectFieldSchema(
        IReadOnlyList<SceneObjectFieldDefinition> sortedDefinitions,
        Dictionary<SceneObjectFieldKey, SceneObjectFieldDefinition> definitionsByKey)
    {
        Definitions = sortedDefinitions;
        _definitionsByKey = definitionsByKey;
        DefinitionsByKey = PersistenceCollectionHelper.FreezeDictionary(definitionsByKey);
    }

    public static SceneObjectFieldSchema Default { get; } = Create();

    public IReadOnlyList<SceneObjectFieldDefinition> Definitions { get; }

    public IReadOnlyDictionary<SceneObjectFieldKey, SceneObjectFieldDefinition> DefinitionsByKey { get; }

    public int Count => Definitions.Count;

    public static SceneObjectFieldSchemaResult TryCreate(
        IEnumerable<SceneObjectFieldDefinition>? extensionFields = null)
    {
        var seenKeys = new HashSet<SceneObjectFieldKey>();
        var byKey = new Dictionary<SceneObjectFieldKey, SceneObjectFieldDefinition>(StandardDefinitions.Length);
        for (int i = 0; i < StandardDefinitions.Length; i++)
        {
            SceneObjectFieldDefinition standard = StandardDefinitions[i];
            seenKeys.Add(standard.Key);
            byKey.Add(standard.Key, standard);
        }

        var errors = new List<PersistenceValidationError>();
        if (extensionFields is not null)
        {
            int index = 0;
            foreach (SceneObjectFieldDefinition? definition in extensionFields)
            {
                string fieldPath = $"ExtensionFields[{index}]";
                index++;

                if (definition is null)
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.NullEntry,
                        fieldPath,
                        "Scene object field definition cannot be null."));
                    continue;
                }

                bool entryValid = true;
                if (!definition.Key.IsValid)
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.InvalidKey,
                        $"{fieldPath}.Key",
                        "Scene object field key must be valid and non-empty."));
                    entryValid = false;
                }
                else if (!seenKeys.Add(definition.Key))
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.DuplicateKey,
                        $"{fieldPath}.Key",
                        $"Duplicate scene object field key '{definition.Key.Value}'."));
                    entryValid = false;
                }

                if (definition.Kind is not (PersistenceValueKind.Bool or PersistenceValueKind.Int32))
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.InvalidValueKind,
                        $"{fieldPath}.Kind",
                        $"Unsupported value kind '{definition.Kind}'."));
                    entryValid = false;
                }
                else if (definition.Kind == PersistenceValueKind.Bool)
                {
                    if (definition.MinValue.HasValue || definition.MaxValue.HasValue)
                    {
                        errors.Add(new PersistenceValidationError(
                            PersistenceErrorCode.BoundsNotAllowedForBool,
                            $"{fieldPath}.MinValue/MaxValue",
                            "Bool scene object fields cannot declare MinValue or MaxValue bounds."));
                        entryValid = false;
                    }
                }
                else if (definition.MinValue.HasValue
                    && definition.MaxValue.HasValue
                    && definition.MinValue.Value > definition.MaxValue.Value)
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.InvalidBounds,
                        $"{fieldPath}.MinValue/MaxValue",
                        $"MinValue ({definition.MinValue.Value}) cannot exceed MaxValue ({definition.MaxValue.Value})."));
                    entryValid = false;
                }

                if (entryValid)
                {
                    byKey.Add(definition.Key, definition);
                }
            }
        }

        if (errors.Count > 0)
        {
            return SceneObjectFieldSchemaResult.Failure(PersistenceCollectionHelper.FreezeList(errors));
        }

        var sorted = new List<SceneObjectFieldDefinition>(byKey.Values);
        sorted.Sort(static (left, right) => left.Key.CompareTo(right.Key));
        return SceneObjectFieldSchemaResult.Success(new SceneObjectFieldSchema(
            PersistenceCollectionHelper.FreezeList(sorted),
            byKey));
    }

    public static SceneObjectFieldSchema Create(IEnumerable<SceneObjectFieldDefinition>? extensionFields = null)
    {
        SceneObjectFieldSchemaResult result = TryCreate(extensionFields);
        if (result.IsFailure)
        {
            PersistenceValidationError first = result.Errors[0];
            throw new ArgumentException(
                $"Invalid SceneObjectFieldSchema ({result.Errors.Count} error(s)): {first.Code} at {first.FieldPath} - {first.Detail}",
                nameof(extensionFields));
        }

        return result.Schema!;
    }

    public bool ContainsField(SceneObjectFieldKey fieldKey)
        => fieldKey.IsValid && _definitionsByKey.ContainsKey(fieldKey);

    public bool TryGetDefinition(
        SceneObjectFieldKey fieldKey,
        [NotNullWhen(true)] out SceneObjectFieldDefinition? definition)
    {
        if (!fieldKey.IsValid)
        {
            definition = null;
            return false;
        }

        return _definitionsByKey.TryGetValue(fieldKey, out definition);
    }

    public PersistenceWriteResult ValidateFieldValue(SceneObjectFieldKey fieldKey, PersistenceValue value)
    {
        if (!fieldKey.IsValid)
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.InvalidKey,
                "Scene object field key must be valid and non-empty.");
        }

        if (!_definitionsByKey.TryGetValue(fieldKey, out SceneObjectFieldDefinition? definition))
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.UnknownKey,
                $"Scene object field '{fieldKey.Value}' is not declared in the schema.");
        }

        return ValidateValueAgainstDefinition(definition, value);
    }

    internal static PersistenceWriteResult ValidateValueAgainstDefinition(
        SceneObjectFieldDefinition definition,
        PersistenceValue value)
        => PersistenceValueValidation.ValidateValueAgainstDefinition(
            "field",
            definition.Key.Value,
            definition.Kind,
            definition.MinValue,
            definition.MaxValue,
            value);

    internal void ValidatePatches(
        IEnumerable<SceneObjectStatePatch?> patches,
        string collectionName,
        List<PersistenceValidationError> errors,
        Dictionary<ScenePlacementId, Dictionary<SceneObjectFieldKey, PersistenceValue>>? patchAccumulator = null,
        Dictionary<SceneId, HashSet<PlacementId>>? sceneIndexAccumulator = null)
    {
        var seenPlacements = new HashSet<ScenePlacementId>();
        int patchIndex = 0;
        foreach (SceneObjectStatePatch? patch in patches)
        {
            string patchPath = $"{collectionName}[{patchIndex}]";
            patchIndex++;

            if (patch is null)
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.NullEntry,
                    patchPath,
                    "Scene object state patch cannot be null."));
                continue;
            }

            if (!patch.PlacementId.IsValid)
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.InvalidPlacementId,
                    $"{patchPath}.PlacementId",
                    "ScenePlacementId must be valid."));
                continue;
            }

            if (!seenPlacements.Add(patch.PlacementId))
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.DuplicatePlacementId,
                    $"{patchPath}.PlacementId",
                    $"Duplicate ScenePlacementId '{patch.PlacementId}'."));
                continue;
            }

            if (patch.Fields.Count == 0)
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.EmptyPatch,
                    $"{patchPath}.Fields",
                    $"Scene object patch '{patch.PlacementId}' must contain at least one field."));
                continue;
            }

            var seenFields = new HashSet<SceneObjectFieldKey>();
            Dictionary<SceneObjectFieldKey, PersistenceValue>? fieldsCopy = patchAccumulator is not null
                ? new Dictionary<SceneObjectFieldKey, PersistenceValue>(patch.Fields.Count)
                : null;
            bool patchValid = true;

            for (int f = 0; f < patch.Fields.Count; f++)
            {
                SceneObjectFieldEntry entry = patch.Fields[f];
                string fieldPath = $"{patchPath}.Fields[{f}]";

                if (!entry.FieldKey.IsValid)
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.InvalidKey,
                        $"{fieldPath}.FieldKey",
                        "Scene object field key must be valid."));
                    patchValid = false;
                    continue;
                }

                if (!seenFields.Add(entry.FieldKey))
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.DuplicateKey,
                        $"{fieldPath}.FieldKey",
                        $"Duplicate field key '{entry.FieldKey.Value}' in patch '{patch.PlacementId}'."));
                    patchValid = false;
                    continue;
                }

                if (!_definitionsByKey.TryGetValue(entry.FieldKey, out SceneObjectFieldDefinition? definition))
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.UnknownKey,
                        $"{fieldPath}.FieldKey",
                        $"Scene object field '{entry.FieldKey.Value}' is not declared in the schema."));
                    patchValid = false;
                    continue;
                }

                PersistenceWriteResult validation = ValidateValueAgainstDefinition(definition, entry.Value);
                if (validation.IsFailure)
                {
                    errors.Add(new PersistenceValidationError(
                        validation.ErrorCode,
                        $"{fieldPath}.Value",
                        validation.Detail!));
                    patchValid = false;
                    continue;
                }

                fieldsCopy?.Add(entry.FieldKey, entry.Value);
            }

            if (patchValid && patchAccumulator is not null && fieldsCopy is not null)
            {
                patchAccumulator.Add(patch.PlacementId, fieldsCopy);
                if (sceneIndexAccumulator is not null)
                {
                    if (!sceneIndexAccumulator.TryGetValue(patch.PlacementId.SceneId, out HashSet<PlacementId>? placements))
                    {
                        placements = new HashSet<PlacementId>();
                        sceneIndexAccumulator.Add(patch.PlacementId.SceneId, placements);
                    }

                    placements.Add(patch.PlacementId.PlacementId);
                }
            }
        }
    }
}