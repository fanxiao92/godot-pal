namespace Pal.Gameplay.Interaction;

/// <summary>
/// Event payload emitted after a focus snapshot changes for an <c>(InteractorId, InteractionSource)</c> channel.
/// </summary>
public sealed record InteractionSelectionChangedEvent(
    InteractorId InteractorId,
    InteractionSource Source,
    InteractionSelectionSnapshot Previous,
    InteractionSelectionSnapshot Current);