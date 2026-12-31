namespace Pal.Gameplay.Interaction;

/// <summary>
/// Event payload emitted after an interaction request is created or transitions to a new lifecycle state.
/// </summary>
public sealed record InteractionRequestChangedEvent(
    InteractionRequestStatus? PreviousStatus,
    InteractionRequest Request)
{
    public InteractionRequestId RequestId => Request.RequestId;

    public InteractionRequestStatus CurrentStatus => Request.Status;
}