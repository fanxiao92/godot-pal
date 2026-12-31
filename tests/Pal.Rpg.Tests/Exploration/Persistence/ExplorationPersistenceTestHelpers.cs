using Pal.Rpg.Exploration.Persistence;

namespace Pal.Rpg.Tests.Exploration.Persistence;

internal static class ExplorationPersistenceTestSchemas
{
    internal static StoryProgressSchema CreateStorySchema(bool includeExtendedKeys = false)
    {
        var definitions = new List<StoryProgressKeyDefinition>
        {
            StoryProgressKeyDefinition.Bool(new StoryProgressKey("ch1.met_elder"), defaultValue: false),
            StoryProgressKeyDefinition.Int32(new StoryProgressKey("ch1.stage"), defaultValue: 0, minValue: 0, maxValue: 10),
        };

        if (includeExtendedKeys)
        {
            definitions.Add(StoryProgressKeyDefinition.Bool(new StoryProgressKey("ch1.bridge_open"), defaultValue: true));
            definitions.Add(StoryProgressKeyDefinition.Int32(new StoryProgressKey("global.reputation"), defaultValue: 50, minValue: -100, maxValue: 100));
        }

        return StoryProgressSchema.Create(definitions);
    }

    internal static SceneObjectFieldSchema CreateFieldSchema(params SceneObjectFieldDefinition[] extensionFields)
        => SceneObjectFieldSchema.Create(extensionFields);
}

internal sealed class FakeSceneHydrationTarget : ISceneHydrationTarget
{
    private readonly Dictionary<PlacementId, Dictionary<SceneObjectFieldKey, PersistenceValue>> _objects = new();

    public FakeSceneHydrationTarget(SceneId sceneId, IEnumerable<PlacementId> placements)
    {
        SceneId = sceneId;
        foreach (PlacementId placement in placements)
        {
            _objects[placement] = new Dictionary<SceneObjectFieldKey, PersistenceValue>();
        }
    }

    public SceneId SceneId { get; }

    public Action<SceneObjectStatePatch>? OnBeforeApplyPatch { get; init; }

    public PlacementId FailApplyForPlacement { get; init; }

    public string? FailApplyReason { get; init; }

    public List<SceneObjectStatePatch> AppliedPatches { get; } = [];

    public void SetInitialField(PlacementId placementId, SceneObjectFieldKey fieldKey, PersistenceValue value)
    {
        _objects[placementId][fieldKey] = value;
    }

    public PersistenceValue GetField(PlacementId placementId, SceneObjectFieldKey fieldKey)
        => _objects[placementId][fieldKey];

    public bool ContainsPlacement(PlacementId placementId) => _objects.ContainsKey(placementId);

    public bool TryApplyPatch(SceneObjectStatePatch patch, out string? failureDetail)
    {
        OnBeforeApplyPatch?.Invoke(patch);

        if (FailApplyForPlacement.IsValid && patch.PlacementId.PlacementId == FailApplyForPlacement)
        {
            failureDetail = FailApplyReason;
            return false;
        }

        if (!_objects.TryGetValue(patch.PlacementId.PlacementId, out Dictionary<SceneObjectFieldKey, PersistenceValue>? state))
        {
            failureDetail = $"Placement '{patch.PlacementId.PlacementId.Value}' not found.";
            return false;
        }

        foreach (SceneObjectFieldEntry entry in patch.Fields)
        {
            state[entry.FieldKey] = entry.Value;
        }

        AppliedPatches.Add(patch);
        failureDetail = null;
        return true;
    }
}
