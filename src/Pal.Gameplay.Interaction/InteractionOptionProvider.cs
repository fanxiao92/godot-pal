namespace Pal.Gameplay.Interaction;

/// <summary>
/// Optional dynamic callback registered alongside an <see cref="InteractableSpec"/> to evaluate
/// which <see cref="InteractionOption"/> entries are currently available for a given query.
/// </summary>
public delegate IReadOnlyList<InteractionOption>? InteractionOptionProvider(InteractionOptionQuery query);