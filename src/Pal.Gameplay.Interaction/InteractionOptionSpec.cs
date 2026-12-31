namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable static specification for a single interaction option declared on an <see cref="InteractableSpec"/>.
/// </summary>
public sealed record InteractionOptionSpec(
    InteractionOptionId OptionId,
    InteractionTriggerSources AllowedSources = InteractionTriggerSources.Manual,
    int Priority = 0,
    InteractionCompletionMode CompletionMode = InteractionCompletionMode.External);