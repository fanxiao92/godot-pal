using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Immutable Schema-First catalog declaring every legal story progress variable, its value kind,
/// declared default value, and optional <see cref="int"/> bounds.
/// </summary>
public sealed class StoryProgressSchema
{
    private readonly Dictionary<StoryProgressKey, StoryProgressKeyDefinition> _definitionsByKey;

    private StoryProgressSchema(
        IReadOnlyList<StoryProgressKeyDefinition> sortedDefinitions,
        Dictionary<StoryProgressKey, StoryProgressKeyDefinition> definitionsByKey)
    {
        Definitions = sortedDefinitions;
        _definitionsByKey = definitionsByKey;
        DefinitionsByKey = PersistenceCollectionHelper.FreezeDictionary(definitionsByKey);
    }

    public IReadOnlyList<StoryProgressKeyDefinition> Definitions { get; }

    public IReadOnlyDictionary<StoryProgressKey, StoryProgressKeyDefinition> DefinitionsByKey { get; }

    public int Count => Definitions.Count;

    public static StoryProgressSchemaResult TryCreate(IEnumerable<StoryProgressKeyDefinition>? definitions)
    {
        var errors = new List<PersistenceValidationError>();
        if (definitions is null)
        {
            errors.Add(new PersistenceValidationError(
                PersistenceErrorCode.NullCollection,
                "Definitions",
                "Story progress schema definitions collection cannot be null."));
            return StoryProgressSchemaResult.Failure(PersistenceCollectionHelper.FreezeList(errors));
        }

        var seenKeys = new HashSet<StoryProgressKey>();
        var byKey = new Dictionary<StoryProgressKey, StoryProgressKeyDefinition>();
        int index = 0;
        foreach (StoryProgressKeyDefinition? definition in definitions)
        {
            string fieldPath = $"Definitions[{index}]";
            index++;

            if (definition is null)
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.NullEntry,
                    fieldPath,
                    "Story progress key definition cannot be null."));
                continue;
            }

            bool entryValid = true;
            if (!definition.Key.IsValid)
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.InvalidKey,
                    $"{fieldPath}.Key",
                    "Story progress key must be valid and non-empty."));
                entryValid = false;
            }
            else if (!seenKeys.Add(definition.Key))
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.DuplicateKey,
                    $"{fieldPath}.Key",
                    $"Duplicate story progress key '{definition.Key.Value}'."));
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
            else
            {
                if (!definition.DefaultValue.IsValid)
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.InvalidValue,
                        $"{fieldPath}.DefaultValue",
                        "Default value must be initialized with a valid typed value."));
                    entryValid = false;
                }
                else if (definition.DefaultValue.Kind != definition.Kind)
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.TypeMismatch,
                        $"{fieldPath}.DefaultValue",
                        $"Default value kind '{definition.DefaultValue.Kind}' does not match declared kind '{definition.Kind}'."));
                    entryValid = false;
                }

                if (definition.Kind == PersistenceValueKind.Bool)
                {
                    if (definition.MinValue.HasValue || definition.MaxValue.HasValue)
                    {
                        errors.Add(new PersistenceValidationError(
                            PersistenceErrorCode.BoundsNotAllowedForBool,
                            $"{fieldPath}.MinValue/MaxValue",
                            "Bool story progress keys cannot declare MinValue or MaxValue bounds."));
                        entryValid = false;
                    }
                }
                else
                {
                    if (definition.MinValue.HasValue
                        && definition.MaxValue.HasValue
                        && definition.MinValue.Value > definition.MaxValue.Value)
                    {
                        errors.Add(new PersistenceValidationError(
                            PersistenceErrorCode.InvalidBounds,
                            $"{fieldPath}.MinValue/MaxValue",
                            $"MinValue ({definition.MinValue.Value}) cannot exceed MaxValue ({definition.MaxValue.Value})."));
                        entryValid = false;
                    }
                    else if (definition.DefaultValue.TryGetInt32(out int defaultInt)
                        && !PersistenceValueValidation.IsWithinBounds(defaultInt, definition.MinValue, definition.MaxValue))
                    {
                        errors.Add(new PersistenceValidationError(
                            PersistenceErrorCode.ValueOutOfRange,
                            $"{fieldPath}.DefaultValue",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"Default value {defaultInt} is outside declared bounds {PersistenceValueValidation.FormatBounds(definition.MinValue, definition.MaxValue)}.")));
                        entryValid = false;
                    }
                }
            }

            if (entryValid)
            {
                byKey.Add(definition.Key, definition);
            }
        }

        if (errors.Count > 0)
        {
            return StoryProgressSchemaResult.Failure(PersistenceCollectionHelper.FreezeList(errors));
        }

        var sorted = new List<StoryProgressKeyDefinition>(byKey.Values);
        sorted.Sort(static (left, right) => left.Key.CompareTo(right.Key));
        return StoryProgressSchemaResult.Success(new StoryProgressSchema(
            PersistenceCollectionHelper.FreezeList(sorted),
            byKey));
    }

    public static StoryProgressSchema Create(IEnumerable<StoryProgressKeyDefinition> definitions)
    {
        StoryProgressSchemaResult result = TryCreate(definitions);
        if (result.IsFailure)
        {
            PersistenceValidationError first = result.Errors[0];
            throw new ArgumentException(
                $"Invalid StoryProgressSchema ({result.Errors.Count} error(s)): {first.Code} at {first.FieldPath} - {first.Detail}",
                nameof(definitions));
        }

        return result.Schema!;
    }

    public bool ContainsKey(StoryProgressKey key)
        => key.IsValid && _definitionsByKey.ContainsKey(key);

    public bool TryGetDefinition(
        StoryProgressKey key,
        [NotNullWhen(true)] out StoryProgressKeyDefinition? definition)
    {
        if (!key.IsValid)
        {
            definition = null;
            return false;
        }

        return _definitionsByKey.TryGetValue(key, out definition);
    }

    public PersistenceWriteResult ValidateValue(StoryProgressKey key, PersistenceValue value)
    {
        if (!key.IsValid)
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.InvalidKey,
                "Story progress key must be valid and non-empty.");
        }

        if (!_definitionsByKey.TryGetValue(key, out StoryProgressKeyDefinition? definition))
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.UnknownKey,
                $"Story progress key '{key.Value}' is not declared in the schema.");
        }

        return ValidateValueAgainstDefinition(definition, value);
    }

    internal static PersistenceWriteResult ValidateValueAgainstDefinition(
        StoryProgressKeyDefinition definition,
        PersistenceValue value)
        => PersistenceValueValidation.ValidateValueAgainstDefinition(
            "key",
            definition.Key.Value,
            definition.Kind,
            definition.MinValue,
            definition.MaxValue,
            value);

    internal void ValidateEntries(
        IEnumerable<StoryProgressEntry> entries,
        string collectionName,
        List<PersistenceValidationError> errors,
        Dictionary<StoryProgressKey, PersistenceValue>? dirtyAccumulator = null)
    {
        var seenKeys = new HashSet<StoryProgressKey>();
        int index = 0;
        foreach (StoryProgressEntry entry in entries)
        {
            string fieldPath = $"{collectionName}[{index}]";
            index++;

            if (!entry.Key.IsValid)
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.InvalidKey,
                    $"{fieldPath}.Key",
                    "Story progress key must be valid and non-empty."));
                continue;
            }

            if (!seenKeys.Add(entry.Key))
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.DuplicateKey,
                    $"{fieldPath}.Key",
                    $"Duplicate story progress key '{entry.Key.Value}'."));
                continue;
            }

            if (!_definitionsByKey.TryGetValue(entry.Key, out StoryProgressKeyDefinition? definition))
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.UnknownKey,
                    $"{fieldPath}.Key",
                    $"Story progress key '{entry.Key.Value}' is not declared in the schema."));
                continue;
            }

            PersistenceWriteResult validation = ValidateValueAgainstDefinition(definition, entry.Value);
            if (validation.IsFailure)
            {
                errors.Add(new PersistenceValidationError(
                    validation.ErrorCode,
                    $"{fieldPath}.Value",
                    validation.Detail!));
                continue;
            }

            if (dirtyAccumulator is not null && entry.Value != definition.DefaultValue)
            {
                dirtyAccumulator.Add(entry.Key, entry.Value);
            }
        }
    }
}