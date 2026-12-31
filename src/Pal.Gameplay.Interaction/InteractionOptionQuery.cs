namespace Pal.Gameplay.Interaction;

/// <summary>
/// Read-only context supplied to an <see cref="InteractionOptionProvider"/> when evaluating
/// currently available options for an interactable.
/// </summary>
public readonly record struct InteractionOptionQuery(
    InteractorId InteractorId,
    InteractableId InteractableId,
    InteractionSource Source,
    InteractableSpec Spec);