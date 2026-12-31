using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Dimension-agnostic pull-boundary sensor adapter that produces deterministic, ordered
/// <see cref="InteractionCandidate"/> snapshots for a given interactor and <see cref="InteractionSource"/>
/// without leaking Godot physics types into <see cref="InteractionSystem"/>.
/// </summary>
public interface IInteractionSensorAdapter
{
    /// <summary>
    /// Pulls and orders active registered candidates for the specified interactor and trigger source.
    /// Must never mutate <see cref="InteractionSystem"/> state or trigger gameplay callbacks.
    /// </summary>
    IReadOnlyList<InteractionCandidate> CollectCandidates(InteractorId interactorId, InteractionSource source);

    /// <summary>
    /// Removes all raw cached overlaps associated with <paramref name="node"/> when that node is
    /// unregistered or removed from the scene tree.
    /// </summary>
    void RemoveNode(SceneInteractableNode node);

    /// <summary>
    /// Clears all cached raw overlap state across every channel (e.g., on stage teardown or reset).
    /// </summary>
    void ClearRawOverlaps();
}
