using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Immutable result of an explicit candidate submission into <see cref="SceneInteractionHost"/>,
/// exposing the exact read-only <see cref="InteractionCandidate"/> list submitted to
/// <see cref="InteractionSystem.UpdateSelection"/> for deterministic pure-.NET parity checks.
/// </summary>
public sealed record SceneInteractionSyncResult(
    InteractorId InteractorId,
    InteractionSource Source,
    IReadOnlyList<InteractionCandidate> SubmittedCandidates,
    InteractionResult<InteractionSelectionSnapshot> SelectionResult);
