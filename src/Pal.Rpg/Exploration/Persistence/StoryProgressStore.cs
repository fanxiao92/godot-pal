using System.Collections.ObjectModel;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Runtime sparse store for strongly-typed story progress constrained by an immutable
/// <see cref="StoryProgressSchema"/>. Only entries deviating from declared defaults are stored.
/// </summary>
public sealed class StoryProgressStore
{
    private Dictionary<StoryProgressKey, PersistenceValue> _dirtyEntries = new();

    public StoryProgressStore(StoryProgressSchema schema)
    {
        Schema = schema ?? throw new ArgumentNullException(nameof(schema));
    }

    public StoryProgressSchema Schema { get; }

    public int DirtyCount => _dirtyEntries.Count;

    public bool IsDirty(StoryProgressKey key)
        => key.IsValid && _dirtyEntries.ContainsKey(key);

    public PersistenceReadResult<PersistenceValue> GetValue(StoryProgressKey key)
    {
        if (!key.IsValid)
        {
            return PersistenceReadResult<PersistenceValue>.Failure(
                PersistenceErrorCode.InvalidKey,
                "Story progress key must be valid and non-empty.");
        }

        if (!Schema.TryGetDefinition(key, out StoryProgressKeyDefinition? definition))
        {
            return PersistenceReadResult<PersistenceValue>.Failure(
                PersistenceErrorCode.UnknownKey,
                $"Story progress key '{key.Value}' is not declared in the schema.");
        }

        return PersistenceReadResult<PersistenceValue>.Success(
            _dirtyEntries.TryGetValue(key, out PersistenceValue dirtyValue)
                ? dirtyValue
                : definition.DefaultValue);
    }

    public PersistenceReadResult<bool> GetBool(StoryProgressKey key)
    {
        PersistenceReadResult<PersistenceValue> raw = GetValue(key);
        if (raw.IsFailure)
        {
            return PersistenceReadResult<bool>.Failure(raw.ErrorCode, raw.Detail!);
        }

        if (!raw.Value.TryGetBool(out bool boolValue))
        {
            return PersistenceReadResult<bool>.Failure(
                PersistenceErrorCode.TypeMismatch,
                $"Key '{key.Value}' is {raw.Value.Kind} and cannot be read as Bool.");
        }

        return PersistenceReadResult<bool>.Success(boolValue);
    }

    public PersistenceReadResult<int> GetInt32(StoryProgressKey key)
    {
        PersistenceReadResult<PersistenceValue> raw = GetValue(key);
        if (raw.IsFailure)
        {
            return PersistenceReadResult<int>.Failure(raw.ErrorCode, raw.Detail!);
        }

        if (!raw.Value.TryGetInt32(out int intValue))
        {
            return PersistenceReadResult<int>.Failure(
                PersistenceErrorCode.TypeMismatch,
                $"Key '{key.Value}' is {raw.Value.Kind} and cannot be read as Int32.");
        }

        return PersistenceReadResult<int>.Success(intValue);
    }

    public PersistenceWriteResult SetBool(StoryProgressKey key, bool value)
        => SetValue(key, PersistenceValue.FromBool(value));

    public PersistenceWriteResult SetInt32(StoryProgressKey key, int value)
        => SetValue(key, PersistenceValue.FromInt32(value));

    public PersistenceWriteResult SetValue(StoryProgressKey key, PersistenceValue value)
    {
        if (!key.IsValid)
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.InvalidKey,
                "Story progress key must be valid and non-empty.");
        }

        if (!Schema.TryGetDefinition(key, out StoryProgressKeyDefinition? definition))
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.UnknownKey,
                $"Story progress key '{key.Value}' is not declared in the schema.");
        }

        PersistenceWriteResult validation = StoryProgressSchema.ValidateValueAgainstDefinition(definition, value);
        if (validation.IsFailure)
        {
            return validation;
        }

        if (value == definition.DefaultValue)
        {
            bool removed = _dirtyEntries.Remove(key);
            return PersistenceWriteResult.Success(changed: removed);
        }

        if (_dirtyEntries.TryGetValue(key, out PersistenceValue existing) && existing == value)
        {
            return PersistenceWriteResult.Success(changed: false);
        }

        _dirtyEntries[key] = value;
        return PersistenceWriteResult.Success(changed: true);
    }

    public PersistenceWriteResult ResetToDefault(StoryProgressKey key)
    {
        if (!key.IsValid)
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.InvalidKey,
                "Story progress key must be valid and non-empty.");
        }

        if (!Schema.ContainsKey(key))
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.UnknownKey,
                $"Story progress key '{key.Value}' is not declared in the schema.");
        }

        bool removed = _dirtyEntries.Remove(key);
        return PersistenceWriteResult.Success(changed: removed);
    }

    public IReadOnlyList<StoryProgressEntry> ExportDirtyEntries()
    {
        if (_dirtyEntries.Count == 0)
        {
            return ReadOnlyCollection<StoryProgressEntry>.Empty;
        }

        var entries = new StoryProgressEntry[_dirtyEntries.Count];
        int i = 0;
        foreach (KeyValuePair<StoryProgressKey, PersistenceValue> pair in _dirtyEntries)
        {
            entries[i++] = new StoryProgressEntry(pair.Key, pair.Value);
        }

        Array.Sort(entries, static (left, right) => left.Key.CompareTo(right.Key));
        return Array.AsReadOnly(entries);
    }

    public PersistenceValidationResult ValidateReplacementEntries(IEnumerable<StoryProgressEntry>? entries)
        => ValidateAndBuildReplacement(entries, out _);

    public PersistenceValidationResult ReplaceAllDirtyEntries(IEnumerable<StoryProgressEntry>? entries)
    {
        PersistenceValidationResult result = ValidateAndBuildReplacement(
            entries,
            out Dictionary<StoryProgressKey, PersistenceValue>? candidate);
        if (result.IsFailure)
        {
            return result;
        }

        _dirtyEntries = candidate!;
        return PersistenceValidationResult.Valid;
    }

    public void Clear()
        => _dirtyEntries.Clear();

    private PersistenceValidationResult ValidateAndBuildReplacement(
        IEnumerable<StoryProgressEntry>? entries,
        out Dictionary<StoryProgressKey, PersistenceValue>? candidate)
    {
        candidate = null;
        if (entries is null)
        {
            return PersistenceValidationResult.Failure(
                PersistenceErrorCode.NullCollection,
                "Entries",
                "Replacement story progress entries collection cannot be null.");
        }

        var errors = new List<PersistenceValidationError>();
        var seenKeys = new HashSet<StoryProgressKey>();
        var nextDirty = new Dictionary<StoryProgressKey, PersistenceValue>();

        int index = 0;
        foreach (StoryProgressEntry entry in entries)
        {
            string fieldPath = $"Entries[{index}]";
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
                    $"Duplicate story progress key '{entry.Key.Value}' in replacement entries."));
                continue;
            }

            if (!Schema.TryGetDefinition(entry.Key, out StoryProgressKeyDefinition? definition))
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.UnknownKey,
                    $"{fieldPath}.Key",
                    $"Story progress key '{entry.Key.Value}' is not declared in the schema."));
                continue;
            }

            PersistenceWriteResult validation = StoryProgressSchema.ValidateValueAgainstDefinition(definition, entry.Value);
            if (validation.IsFailure)
            {
                errors.Add(new PersistenceValidationError(
                    validation.ErrorCode,
                    $"{fieldPath}.Value",
                    validation.Detail!));
                continue;
            }

            if (entry.Value != definition.DefaultValue)
            {
                nextDirty.Add(entry.Key, entry.Value);
            }
        }

        if (errors.Count > 0)
        {
            return PersistenceValidationResult.Failure(errors);
        }

        candidate = nextDirty;
        return PersistenceValidationResult.Valid;
    }
}