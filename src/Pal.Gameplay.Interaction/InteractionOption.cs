namespace Pal.Gameplay.Interaction;

/// <summary>
/// Runtime-evaluated interaction option available on an interactable for a specific query context.
/// </summary>
public readonly record struct InteractionOption(
    InteractionOptionId OptionId,
    int Priority = 0,
    InteractionCompletionMode CompletionMode = InteractionCompletionMode.External);