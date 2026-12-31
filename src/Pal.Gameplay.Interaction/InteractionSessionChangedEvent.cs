namespace Pal.Gameplay.Interaction;

/// <summary>
/// Event payload emitted after an interaction session starts or transitions to a terminal lifecycle state.
/// </summary>
public sealed record InteractionSessionChangedEvent(
    InteractionSessionStatus? PreviousStatus,
    InteractionSession Session)
{
    public InteractionSessionId SessionId => Session.SessionId;

    public InteractionSessionStatus CurrentStatus => Session.Status;
}