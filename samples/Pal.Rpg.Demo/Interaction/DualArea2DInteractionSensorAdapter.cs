using Godot;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Default 2D dual-<see cref="Area2D"/> implementation of <see cref="IInteractionSensorAdapter"/>
/// that enforces a strict spatial sensor pull boundary:
/// <see cref="Area2D.AreaEntered"/> and <see cref="Area2D.AreaExited"/> signals only mutate internal
/// raw overlap sets and never invoke <see cref="InteractionSystem.UpdateSelection"/>, create requests,
/// or run gameplay callbacks. Candidates are resolved, filtered against <see cref="SceneInteractionHost"/>,
/// and ordered strictly by monotonic host registration sequence only when <see cref="CollectCandidates"/> is pulled.
/// </summary>
public sealed class DualArea2DInteractionSensorAdapter : IInteractionSensorAdapter, IDisposable
{
    private readonly SceneInteractionHost _host;
    private readonly Area2D _manualArea;
    private readonly Area2D _contactArea;
    private readonly Dictionary<Area2D, SceneInteractableNode?> _rawManualAreas = [];
    private readonly Dictionary<Area2D, SceneInteractableNode?> _rawContactAreas = [];

    private bool _disposed;

    public DualArea2DInteractionSensorAdapter(
        SceneInteractionHost host,
        DualZoneInteractionSensor2D sensorRig,
        Func<SceneInteractableNode, InteractionSource, int>? priorityOverride = null)
        : this(
            host,
            (sensorRig ?? throw new ArgumentNullException(nameof(sensorRig))).ManualArea,
            sensorRig.ContactArea,
            priorityOverride)
    {
    }

    public DualArea2DInteractionSensorAdapter(
        SceneInteractionHost host,
        Area2D manualArea,
        Area2D contactArea,
        Func<SceneInteractableNode, InteractionSource, int>? priorityOverride = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _manualArea = manualArea ?? throw new ArgumentNullException(nameof(manualArea));
        _contactArea = contactArea ?? throw new ArgumentNullException(nameof(contactArea));
        PriorityOverride = priorityOverride;

        SceneInteractionPhysicsLayers.ConfigureSensorArea(_manualArea);
        SceneInteractionPhysicsLayers.ConfigureSensorArea(_contactArea);

        _manualArea.AreaEntered += OnManualAreaEntered;
        _manualArea.AreaExited += OnManualAreaExited;
        _contactArea.AreaEntered += OnContactAreaEntered;
        _contactArea.AreaExited += OnContactAreaExited;

        SeedExistingOverlaps(_manualArea, _rawManualAreas);
        SeedExistingOverlaps(_contactArea, _rawContactAreas);
    }

    /// <summary>
    /// Optional external priority resolver overriding <see cref="SceneInteractableNode.CandidatePriority"/>
    /// during explicit candidate collection.
    /// </summary>
    public Func<SceneInteractableNode, InteractionSource, int>? PriorityOverride { get; set; }

    public bool IsDisposed => _disposed;

    public int RawManualOverlapCount
    {
        get
        {
            PruneInvalidAreas(_rawManualAreas);
            return _rawManualAreas.Count;
        }
    }

    public int RawContactOverlapCount
    {
        get
        {
            PruneInvalidAreas(_rawContactAreas);
            return _rawContactAreas.Count;
        }
    }

    public IReadOnlyList<InteractionCandidate> CollectCandidates(
        InteractorId interactorId,
        InteractionSource source)
    {
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "InteractionSource must be a defined value.");
        }

        if (_disposed || !interactorId.IsValid)
        {
            return [];
        }

        Dictionary<Area2D, SceneInteractableNode?> rawAreas = source == InteractionSource.Manual
            ? _rawManualAreas
            : _rawContactAreas;

        PruneInvalidAreas(rawAreas);
        if (rawAreas.Count == 0)
        {
            return [];
        }

        var resolvedNodes = new List<SceneInteractableNode>(rawAreas.Count);
        foreach (Area2D area in rawAreas.Keys)
        {
            SceneInteractableNode? owner = ResolveInteractableNode(area);
            if (owner is not null)
            {
                resolvedNodes.Add(owner);
            }
        }

        if (resolvedNodes.Count == 0)
        {
            return [];
        }

        return _host.BuildOrderedCandidates(resolvedNodes, source, PriorityOverride);
    }

    public void RemoveNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (node is not SceneInteractableNode interactable)
        {
            return;
        }

        RemoveAreasForNode(_rawManualAreas, interactable);
        RemoveAreasForNode(_rawContactAreas, interactable);
    }

    public void ClearRawOverlaps()
    {
        _rawManualAreas.Clear();
        _rawContactAreas.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (GodotObject.IsInstanceValid(_manualArea))
        {
            _manualArea.AreaEntered -= OnManualAreaEntered;
            _manualArea.AreaExited -= OnManualAreaExited;
        }

        if (GodotObject.IsInstanceValid(_contactArea))
        {
            _contactArea.AreaEntered -= OnContactAreaEntered;
            _contactArea.AreaExited -= OnContactAreaExited;
        }

        ClearRawOverlaps();
    }

    private void OnManualAreaEntered(Area2D area) => RecordAreaEntered(_rawManualAreas, area);

    private void OnManualAreaExited(Area2D area) => RecordAreaExited(_rawManualAreas, area);

    private void OnContactAreaEntered(Area2D area) => RecordAreaEntered(_rawContactAreas, area);

    private void OnContactAreaExited(Area2D area) => RecordAreaExited(_rawContactAreas, area);

    private void RecordAreaEntered(Dictionary<Area2D, SceneInteractableNode?> targetSet, Area2D area)
    {
        if (_disposed || !IsLiveArea(area))
        {
            return;
        }

        targetSet[area] = ResolveInteractableNode(area);
    }

    private static void RecordAreaExited(Dictionary<Area2D, SceneInteractableNode?> targetSet, Area2D area)
    {
        if (area is null)
        {
            return;
        }

        targetSet.Remove(area);
    }

    private static void SeedExistingOverlaps(Area2D sensorArea, Dictionary<Area2D, SceneInteractableNode?> targetSet)
    {
        if (!GodotObject.IsInstanceValid(sensorArea)
            || !sensorArea.IsInsideTree()
            || !sensorArea.Monitoring)
        {
            return;
        }

        Godot.Collections.Array<Area2D> overlapping = sensorArea.GetOverlappingAreas();
        for (int i = 0; i < overlapping.Count; i++)
        {
            Area2D area = overlapping[i];
            if (IsLiveArea(area))
            {
                targetSet[area] = ResolveInteractableNode(area);
            }
        }
    }

    private static void PruneInvalidAreas(Dictionary<Area2D, SceneInteractableNode?> areas)
    {
        if (areas.Count == 0)
        {
            return;
        }

        List<Area2D>? invalid = null;
        foreach (Area2D area in areas.Keys)
        {
            if (!IsLiveArea(area))
            {
                invalid ??= [];
                invalid.Add(area);
            }
        }

        if (invalid is null)
        {
            return;
        }

        for (int i = 0; i < invalid.Count; i++)
        {
            areas.Remove(invalid[i]);
        }
    }

    private static void RemoveAreasForNode(Dictionary<Area2D, SceneInteractableNode?> areas, SceneInteractableNode targetNode)
    {
        if (areas.Count == 0)
        {
            return;
        }

        List<Area2D>? toRemove = null;
        foreach (KeyValuePair<Area2D, SceneInteractableNode?> pair in areas)
        {
            if (!IsLiveArea(pair.Key)
                || ReferenceEquals(pair.Value, targetNode)
                || BelongsToNode(pair.Key, targetNode))
            {
                toRemove ??= [];
                toRemove.Add(pair.Key);
            }
        }

        if (toRemove is null)
        {
            return;
        }

        for (int i = 0; i < toRemove.Count; i++)
        {
            areas.Remove(toRemove[i]);
        }
    }

    private static bool BelongsToNode(Area2D area, SceneInteractableNode targetNode) =>
        FindInteractableAncestor(area, targetNode) is not null;

    private static SceneInteractableNode? ResolveInteractableNode(Area2D area)
    {
        SceneInteractableNode? interactable = FindInteractableAncestor(area, specificTarget: null);
        return interactable is not null && !interactable.IsQueuedForDeletion() ? interactable : null;
    }

    private static SceneInteractableNode? FindInteractableAncestor(
        Area2D area,
        SceneInteractableNode? specificTarget)
    {
        Node? cursor = area;
        while (cursor is not null && GodotObject.IsInstanceValid(cursor))
        {
            if (cursor is SceneInteractableNode interactable
                && (specificTarget is null || ReferenceEquals(interactable, specificTarget)))
            {
                return interactable;
            }

            if (cursor is SceneInteractionHost)
            {
                return null;
            }

            cursor = cursor.GetParent();
        }

        return null;
    }

    private static bool IsLiveArea(Area2D? area) =>
        area is not null
        && GodotObject.IsInstanceValid(area)
        && !area.IsQueuedForDeletion();
}
