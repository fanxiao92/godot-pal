namespace Pal.Gameplay.Interaction;

/// <summary>
/// Pure sensor candidate submitted to <see cref="InteractionSystem.UpdateSelection"/>.
/// Carries only the target identifier and game-assigned priority; input list order defines stable tie-breaking.
/// </summary>
public readonly record struct InteractionCandidate(InteractableId InteractableId, int Priority = 0);