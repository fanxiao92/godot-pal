using System.Collections.ObjectModel;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Pure-data cardinal/diagonal facing direction persisted for the player landing pose.
/// Value <c>0</c> is reserved as invalid to enforce fail-closed validation.
/// </summary>
public enum ExplorationFacing
{
    South = 1,
    North = 2,
    West = 3,
    East = 4,
    SouthWest = 5,
    SouthEast = 6,
    NorthWest = 7,
    NorthEast = 8,
}

/// <summary>
/// Pure-data player landing coordinates, facing, and optional named anchor identifier.
/// Contains zero engine types and normalizes <c>-0.0</c> to <c>0.0</c> for deterministic serialization.
/// </summary>
public readonly record struct ExplorationPlayerSpawn
{
    public ExplorationPlayerSpawn(
        double x,
        double y,
        double z,
        ExplorationFacing facing,
        string? anchorId = null)
    {
        if (!double.IsFinite(x))
        {
            throw new ArgumentException("Player spawn X coordinate must be finite.", nameof(x));
        }

        if (!double.IsFinite(y))
        {
            throw new ArgumentException("Player spawn Y coordinate must be finite.", nameof(y));
        }

        if (!double.IsFinite(z))
        {
            throw new ArgumentException("Player spawn Z coordinate must be finite.", nameof(z));
        }

        if (!IsValidFacing(facing))
        {
            throw new ArgumentException($"Unsupported ExplorationFacing '{facing}'.", nameof(facing));
        }

        if (anchorId is not null && !PersistenceKeyValidation.IsValidIdentifier(anchorId))
        {
            throw new ArgumentException(
                "AnchorId must be null or a non-empty identifier without leading/trailing whitespace or control characters.",
                nameof(anchorId));
        }

        X = NormalizeZero(x);
        Y = NormalizeZero(y);
        Z = NormalizeZero(z);
        Facing = facing;
        AnchorId = anchorId;
    }

    public static ExplorationPlayerSpawn Invalid => default;

    public double X { get; }

    public double Y { get; }

    public double Z { get; }

    public ExplorationFacing Facing { get; }

    public string? AnchorId { get; }

    public bool IsValid
        => double.IsFinite(X)
            && double.IsFinite(Y)
            && double.IsFinite(Z)
            && IsValidFacing(Facing)
            && (AnchorId is null || PersistenceKeyValidation.IsValidIdentifier(AnchorId));

    internal static bool IsValidFacing(ExplorationFacing facing)
        => facing is >= ExplorationFacing.South and <= ExplorationFacing.NorthEast;

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;
}

/// <summary>
/// Immutable Release 2.0 pure-memory exploration persistence snapshot containing format version,
/// current scene identity, player spawn metadata, deterministically sorted sparse story progress
/// dirty entries, and deterministically sorted cross-scene field-level object state patches.
/// Physically isolated from Release 1.0 <c>Pal.Core</c> saves.
/// </summary>
public sealed class ExplorationSnapshot
{
    public const int CurrentFormatVersion = 1;

    public ExplorationSnapshot(
        SceneId currentSceneId,
        ExplorationPlayerSpawn playerSpawn,
        IEnumerable<StoryProgressEntry>? storyProgressEntries,
        IEnumerable<SceneObjectStatePatch>? sceneObjectPatches,
        int formatVersion = CurrentFormatVersion)
    {
        if (!currentSceneId.IsValid)
        {
            throw new ArgumentException("CurrentSceneId must be valid.", nameof(currentSceneId));
        }

        if (!playerSpawn.IsValid)
        {
            throw new ArgumentException("PlayerSpawn must be valid.", nameof(playerSpawn));
        }

        FormatVersion = formatVersion;
        CurrentSceneId = currentSceneId;
        PlayerSpawn = playerSpawn;
        StoryProgressEntries = CanonicalizeStoryEntries(storyProgressEntries);
        SceneObjectPatches = CanonicalizeSceneObjectPatches(sceneObjectPatches);
    }

    internal ExplorationSnapshot(
        int formatVersion,
        SceneId currentSceneId,
        ExplorationPlayerSpawn playerSpawn,
        IReadOnlyList<StoryProgressEntry> sortedStoryEntries,
        IReadOnlyList<SceneObjectStatePatch> sortedScenePatches)
    {
        FormatVersion = formatVersion;
        CurrentSceneId = currentSceneId;
        PlayerSpawn = playerSpawn;
        StoryProgressEntries = sortedStoryEntries;
        SceneObjectPatches = sortedScenePatches;
    }

    public int FormatVersion { get; }

    public SceneId CurrentSceneId { get; }

    public ExplorationPlayerSpawn PlayerSpawn { get; }

    public IReadOnlyList<StoryProgressEntry> StoryProgressEntries { get; }

    public IReadOnlyList<SceneObjectStatePatch> SceneObjectPatches { get; }

    public static ExplorationSnapshot Capture(
        SceneId currentSceneId,
        ExplorationPlayerSpawn playerSpawn,
        StoryProgressStore storyProgressStore,
        SceneObjectStateStore sceneObjectStateStore)
    {
        if (!currentSceneId.IsValid)
        {
            throw new ArgumentException("CurrentSceneId must be valid.", nameof(currentSceneId));
        }

        if (!playerSpawn.IsValid)
        {
            throw new ArgumentException("PlayerSpawn must be valid.", nameof(playerSpawn));
        }

        ArgumentNullException.ThrowIfNull(storyProgressStore);
        ArgumentNullException.ThrowIfNull(sceneObjectStateStore);

        return new ExplorationSnapshot(
            CurrentFormatVersion,
            currentSceneId,
            playerSpawn,
            storyProgressStore.ExportDirtyEntries(),
            sceneObjectStateStore.ExportAllDirtyObjects());
    }

    public PersistenceValidationResult ValidateAgainstSchemas(
        StoryProgressSchema storySchema,
        SceneObjectFieldSchema sceneObjectSchema)
    {
        ArgumentNullException.ThrowIfNull(storySchema);
        ArgumentNullException.ThrowIfNull(sceneObjectSchema);

        var errors = new List<PersistenceValidationError>();

        var seenStoryKeys = new HashSet<StoryProgressKey>();
        for (int i = 0; i < StoryProgressEntries.Count; i++)
        {
            StoryProgressEntry entry = StoryProgressEntries[i];
            string path = $"StoryProgressEntries[{i}]";

            if (!entry.Key.IsValid)
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.InvalidKey,
                    $"{path}.Key",
                    "Story progress key must be valid."));
                continue;
            }

            if (!seenStoryKeys.Add(entry.Key))
            {
                errors.Add(new PersistenceValidationError(
                    PersistenceErrorCode.DuplicateKey,
                    $"{path}.Key",
                    $"Duplicate story progress key '{entry.Key.Value}'."));
                continue;
            }

            PersistenceWriteResult valueValidation = storySchema.ValidateValue(entry.Key, entry.Value);
            if (valueValidation.IsFailure)
            {
                errors.Add(new PersistenceValidationError(
                    valueValidation.ErrorCode,
                    $"{path}.Value",
                    valueValidation.Detail!));
            }
        }

        var seenPlacements = new HashSet<ScenePlacementId>();
        for (int i = 0; i < SceneObjectPatches.Count; i++)
        {
            SceneObjectStatePatch patch = SceneObjectPatches[i];
            string patchPath = $"SceneObjectPatches[{i}]";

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
            for (int f = 0; f < patch.Fields.Count; f++)
            {
                SceneObjectFieldEntry field = patch.Fields[f];
                string fieldPath = $"{patchPath}.Fields[{f}]";

                if (!field.FieldKey.IsValid)
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.InvalidKey,
                        $"{fieldPath}.FieldKey",
                        "Scene object field key must be valid."));
                    continue;
                }

                if (!seenFields.Add(field.FieldKey))
                {
                    errors.Add(new PersistenceValidationError(
                        PersistenceErrorCode.DuplicateKey,
                        $"{fieldPath}.FieldKey",
                        $"Duplicate field key '{field.FieldKey.Value}' in patch '{patch.PlacementId}'."));
                    continue;
                }

                PersistenceWriteResult fieldValidation = sceneObjectSchema.ValidateFieldValue(field.FieldKey, field.Value);
                if (fieldValidation.IsFailure)
                {
                    errors.Add(new PersistenceValidationError(
                        fieldValidation.ErrorCode,
                        $"{fieldPath}.Value",
                        fieldValidation.Detail!));
                }
            }
        }

        return errors.Count == 0
            ? PersistenceValidationResult.Valid
            : PersistenceValidationResult.Failure(errors);
    }

    private static IReadOnlyList<StoryProgressEntry> CanonicalizeStoryEntries(
        IEnumerable<StoryProgressEntry>? entries)
    {
        if (entries is null)
        {
            return ReadOnlyCollection<StoryProgressEntry>.Empty;
        }

        var list = new List<StoryProgressEntry>();
        var seen = new HashSet<StoryProgressKey>();
        foreach (StoryProgressEntry entry in entries)
        {
            if (!entry.Key.IsValid)
            {
                throw new ArgumentException("StoryProgressEntry key must be valid.", nameof(entries));
            }

            if (!entry.Value.IsValid)
            {
                throw new ArgumentException(
                    $"StoryProgressEntry '{entry.Key.Value}' has an invalid PersistenceValue.",
                    nameof(entries));
            }

            if (!seen.Add(entry.Key))
            {
                throw new ArgumentException(
                    $"Duplicate story progress key '{entry.Key.Value}' in ExplorationSnapshot.",
                    nameof(entries));
            }

            list.Add(entry);
        }

        if (list.Count == 0)
        {
            return ReadOnlyCollection<StoryProgressEntry>.Empty;
        }

        list.Sort(static (left, right) => left.Key.CompareTo(right.Key));
        return Array.AsReadOnly(list.ToArray());
    }

    private static IReadOnlyList<SceneObjectStatePatch> CanonicalizeSceneObjectPatches(
        IEnumerable<SceneObjectStatePatch>? patches)
    {
        if (patches is null)
        {
            return ReadOnlyCollection<SceneObjectStatePatch>.Empty;
        }

        var list = new List<SceneObjectStatePatch>();
        var seen = new HashSet<ScenePlacementId>();
        foreach (SceneObjectStatePatch? patch in patches)
        {
            if (patch is null)
            {
                throw new ArgumentException("SceneObjectStatePatch entry cannot be null.", nameof(patches));
            }

            if (!patch.PlacementId.IsValid)
            {
                throw new ArgumentException("SceneObjectStatePatch PlacementId must be valid.", nameof(patches));
            }

            if (!seen.Add(patch.PlacementId))
            {
                throw new ArgumentException(
                    $"Duplicate ScenePlacementId '{patch.PlacementId}' in ExplorationSnapshot.",
                    nameof(patches));
            }

            list.Add(patch);
        }

        if (list.Count == 0)
        {
            return ReadOnlyCollection<SceneObjectStatePatch>.Empty;
        }

        list.Sort(static (left, right) => left.PlacementId.CompareTo(right.PlacementId));
        return Array.AsReadOnly(list.ToArray());
    }
}
