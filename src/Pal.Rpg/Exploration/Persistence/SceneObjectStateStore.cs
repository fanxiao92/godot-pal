using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Cross-scene field-level sparse state store indexed by <see cref="ScenePlacementId"/>
/// <c>(SceneId, PlacementId)</c> and constrained by an immutable <see cref="SceneObjectFieldSchema"/>.
/// Records only explicitly mutated fields so unloaded scene objects can be patched without
/// overwriting untouched initial scene properties.
/// </summary>
public sealed class SceneObjectStateStore
{
    private Dictionary<ScenePlacementId, Dictionary<SceneObjectFieldKey, PersistenceValue>> _objectPatches = new();
    private Dictionary<SceneId, HashSet<PlacementId>> _placementsByScene = new();

    public SceneObjectStateStore(SceneObjectFieldSchema schema)
    {
        Schema = schema ?? throw new ArgumentNullException(nameof(schema));
    }

    public SceneObjectFieldSchema Schema { get; }

    public int DirtyObjectCount => _objectPatches.Count;

    public bool HasDirtyState(ScenePlacementId placementId)
        => placementId.IsValid && _objectPatches.ContainsKey(placementId);

    public bool HasDirtyStateForScene(SceneId sceneId)
        => sceneId.IsValid
            && _placementsByScene.TryGetValue(sceneId, out HashSet<PlacementId>? placements)
            && placements.Count > 0;

    public SceneObjectFieldReadResult<PersistenceValue> GetField(
        ScenePlacementId placementId,
        SceneObjectFieldKey fieldKey)
    {
        if (!placementId.IsValid)
        {
            return SceneObjectFieldReadResult<PersistenceValue>.Failure(
                PersistenceErrorCode.InvalidPlacementId,
                "ScenePlacementId must be valid.");
        }

        if (!fieldKey.IsValid)
        {
            return SceneObjectFieldReadResult<PersistenceValue>.Failure(
                PersistenceErrorCode.InvalidKey,
                "Scene object field key must be valid and non-empty.");
        }

        if (!Schema.ContainsField(fieldKey))
        {
            return SceneObjectFieldReadResult<PersistenceValue>.Failure(
                PersistenceErrorCode.UnknownKey,
                $"Scene object field '{fieldKey.Value}' is not declared in the schema.");
        }

        if (_objectPatches.TryGetValue(placementId, out Dictionary<SceneObjectFieldKey, PersistenceValue>? fields)
            && fields.TryGetValue(fieldKey, out PersistenceValue value))
        {
            return SceneObjectFieldReadResult<PersistenceValue>.Found(value);
        }

        return SceneObjectFieldReadResult<PersistenceValue>.NotPatched();
    }

    public SceneObjectFieldReadResult<bool> GetBool(ScenePlacementId placementId, SceneObjectFieldKey fieldKey)
    {
        if (!TryReadTypedField(
            placementId,
            fieldKey,
            PersistenceValueKind.Bool,
            out PersistenceValue value,
            out bool hasValue,
            out PersistenceErrorCode errorCode,
            out string? detail))
        {
            return SceneObjectFieldReadResult<bool>.Failure(errorCode, detail!);
        }

        return hasValue && value.TryGetBool(out bool boolValue)
            ? SceneObjectFieldReadResult<bool>.Found(boolValue)
            : SceneObjectFieldReadResult<bool>.NotPatched();
    }

    public SceneObjectFieldReadResult<int> GetInt32(ScenePlacementId placementId, SceneObjectFieldKey fieldKey)
    {
        if (!TryReadTypedField(
            placementId,
            fieldKey,
            PersistenceValueKind.Int32,
            out PersistenceValue value,
            out bool hasValue,
            out PersistenceErrorCode errorCode,
            out string? detail))
        {
            return SceneObjectFieldReadResult<int>.Failure(errorCode, detail!);
        }

        return hasValue && value.TryGetInt32(out int intValue)
            ? SceneObjectFieldReadResult<int>.Found(intValue)
            : SceneObjectFieldReadResult<int>.NotPatched();
    }

    private bool TryReadTypedField(
        ScenePlacementId placementId,
        SceneObjectFieldKey fieldKey,
        PersistenceValueKind expectedKind,
        out PersistenceValue value,
        out bool hasValue,
        out PersistenceErrorCode errorCode,
        out string? detail)
    {
        value = PersistenceValue.Invalid;
        hasValue = false;

        if (!placementId.IsValid)
        {
            errorCode = PersistenceErrorCode.InvalidPlacementId;
            detail = "ScenePlacementId must be valid.";
            return false;
        }

        if (!fieldKey.IsValid)
        {
            errorCode = PersistenceErrorCode.InvalidKey;
            detail = "Scene object field key must be valid and non-empty.";
            return false;
        }

        if (!Schema.TryGetDefinition(fieldKey, out SceneObjectFieldDefinition? definition))
        {
            errorCode = PersistenceErrorCode.UnknownKey;
            detail = $"Scene object field '{fieldKey.Value}' is not declared in the schema.";
            return false;
        }

        if (definition.Kind != expectedKind)
        {
            errorCode = PersistenceErrorCode.TypeMismatch;
            detail = $"Scene object field '{fieldKey.Value}' is {definition.Kind} and cannot be read as {expectedKind}.";
            return false;
        }

        if (_objectPatches.TryGetValue(placementId, out Dictionary<SceneObjectFieldKey, PersistenceValue>? fields)
            && fields.TryGetValue(fieldKey, out value))
        {
            hasValue = true;
        }

        errorCode = PersistenceErrorCode.None;
        detail = null;
        return true;
    }

    public PersistenceWriteResult SetBool(ScenePlacementId placementId, SceneObjectFieldKey fieldKey, bool value)
        => SetField(placementId, fieldKey, PersistenceValue.FromBool(value));

    public PersistenceWriteResult SetInt32(ScenePlacementId placementId, SceneObjectFieldKey fieldKey, int value)
        => SetField(placementId, fieldKey, PersistenceValue.FromInt32(value));

    public PersistenceWriteResult SetField(
        ScenePlacementId placementId,
        SceneObjectFieldKey fieldKey,
        PersistenceValue value)
    {
        if (!placementId.IsValid)
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.InvalidPlacementId,
                "ScenePlacementId must be valid.");
        }

        if (!fieldKey.IsValid)
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.InvalidKey,
                "Scene object field key must be valid and non-empty.");
        }

        if (!Schema.TryGetDefinition(fieldKey, out SceneObjectFieldDefinition? definition))
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.UnknownKey,
                $"Scene object field '{fieldKey.Value}' is not declared in the schema.");
        }

        PersistenceWriteResult validation = SceneObjectFieldSchema.ValidateValueAgainstDefinition(definition, value);
        if (validation.IsFailure)
        {
            return validation;
        }

        if (!_objectPatches.TryGetValue(placementId, out Dictionary<SceneObjectFieldKey, PersistenceValue>? fields))
        {
            fields = new Dictionary<SceneObjectFieldKey, PersistenceValue>();
            _objectPatches.Add(placementId, fields);
            AddScenePlacementIndex(_placementsByScene, placementId);
        }
        else if (fields.TryGetValue(fieldKey, out PersistenceValue existing) && existing == value)
        {
            return PersistenceWriteResult.Success(changed: false);
        }

        fields[fieldKey] = value;
        return PersistenceWriteResult.Success(changed: true);
    }

    public bool TryGetObjectPatch(
        ScenePlacementId placementId,
        [NotNullWhen(true)] out SceneObjectStatePatch? patch)
    {
        if (!placementId.IsValid
            || !_objectPatches.TryGetValue(placementId, out Dictionary<SceneObjectFieldKey, PersistenceValue>? fields)
            || fields.Count == 0)
        {
            patch = null;
            return false;
        }

        patch = BuildFrozenPatch(placementId, fields);
        return true;
    }

    public IReadOnlyList<SceneObjectStatePatch> ExportSceneDirtyObjects(SceneId sceneId)
    {
        if (!sceneId.IsValid)
        {
            throw new ArgumentException("SceneId must be valid.", nameof(sceneId));
        }

        if (!_placementsByScene.TryGetValue(sceneId, out HashSet<PlacementId>? placements)
            || placements.Count == 0)
        {
            return ReadOnlyCollection<SceneObjectStatePatch>.Empty;
        }

        var sortedPlacements = new PlacementId[placements.Count];
        placements.CopyTo(sortedPlacements);
        Array.Sort(sortedPlacements);

        var patches = new SceneObjectStatePatch[sortedPlacements.Length];
        for (int i = 0; i < sortedPlacements.Length; i++)
        {
            var id = new ScenePlacementId(sceneId, sortedPlacements[i]);
            patches[i] = BuildFrozenPatch(id, _objectPatches[id]);
        }

        return Array.AsReadOnly(patches);
    }

    public IReadOnlyList<SceneObjectStatePatch> ExportAllDirtyObjects()
    {
        if (_objectPatches.Count == 0)
        {
            return ReadOnlyCollection<SceneObjectStatePatch>.Empty;
        }

        var ids = new ScenePlacementId[_objectPatches.Count];
        int i = 0;
        foreach (ScenePlacementId id in _objectPatches.Keys)
        {
            ids[i++] = id;
        }

        Array.Sort(ids);

        var patches = new SceneObjectStatePatch[ids.Length];
        for (int j = 0; j < ids.Length; j++)
        {
            patches[j] = BuildFrozenPatch(ids[j], _objectPatches[ids[j]]);
        }

        return Array.AsReadOnly(patches);
    }

    public PersistenceValidationResult ValidateReplacementPatches(IEnumerable<SceneObjectStatePatch>? patches)
        => ValidateAndBuildReplacement(patches, out _, out _);

    public PersistenceValidationResult ReplaceAllDirtyObjects(IEnumerable<SceneObjectStatePatch>? patches)
    {
        PersistenceValidationResult result = ValidateAndBuildReplacement(
            patches,
            out Dictionary<ScenePlacementId, Dictionary<SceneObjectFieldKey, PersistenceValue>>? nextPatches,
            out Dictionary<SceneId, HashSet<PlacementId>>? nextSceneIndex);
        if (result.IsFailure)
        {
            return result;
        }

        _objectPatches = nextPatches!;
        _placementsByScene = nextSceneIndex!;
        return PersistenceValidationResult.Valid;
    }

    public void Clear()
    {
        _objectPatches.Clear();
        _placementsByScene.Clear();
    }

    private PersistenceValidationResult ValidateAndBuildReplacement(
        IEnumerable<SceneObjectStatePatch>? patches,
        out Dictionary<ScenePlacementId, Dictionary<SceneObjectFieldKey, PersistenceValue>>? candidatePatches,
        out Dictionary<SceneId, HashSet<PlacementId>>? candidateSceneIndex)
    {
        candidatePatches = null;
        candidateSceneIndex = null;

        if (patches is null)
        {
            return PersistenceValidationResult.Failure(
                PersistenceErrorCode.NullCollection,
                "Patches",
                "Replacement scene object patches collection cannot be null.");
        }

        var errors = new List<PersistenceValidationError>();
        var nextPatches = new Dictionary<ScenePlacementId, Dictionary<SceneObjectFieldKey, PersistenceValue>>();
        var nextSceneIndex = new Dictionary<SceneId, HashSet<PlacementId>>();
        Schema.ValidatePatches(patches, "Patches", errors, nextPatches, nextSceneIndex);

        if (errors.Count > 0)
        {
            return PersistenceValidationResult.Failure(errors);
        }

        candidatePatches = nextPatches;
        candidateSceneIndex = nextSceneIndex;
        return PersistenceValidationResult.Valid;
    }

    private static void AddScenePlacementIndex(
        Dictionary<SceneId, HashSet<PlacementId>> index,
        ScenePlacementId placementId)
    {
        if (!index.TryGetValue(placementId.SceneId, out HashSet<PlacementId>? placements))
        {
            placements = new HashSet<PlacementId>();
            index.Add(placementId.SceneId, placements);
        }

        placements.Add(placementId.PlacementId);
    }

    private static SceneObjectStatePatch BuildFrozenPatch(
        ScenePlacementId placementId,
        Dictionary<SceneObjectFieldKey, PersistenceValue> fields)
    {
        var sorted = new SceneObjectFieldEntry[fields.Count];
        var copy = new Dictionary<SceneObjectFieldKey, PersistenceValue>(fields.Count);
        int i = 0;
        foreach (KeyValuePair<SceneObjectFieldKey, PersistenceValue> pair in fields)
        {
            sorted[i++] = new SceneObjectFieldEntry(pair.Key, pair.Value);
            copy.Add(pair.Key, pair.Value);
        }

        Array.Sort(sorted, static (left, right) => left.FieldKey.CompareTo(right.FieldKey));
        return new SceneObjectStatePatch(placementId, sorted, copy);
    }
}