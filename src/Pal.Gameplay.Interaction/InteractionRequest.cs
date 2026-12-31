namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable snapshot of a two-step interaction request bound to a specific
/// <c>(InteractorId, InteractableId, InteractionOptionId)</c> tuple.
/// </summary>
public sealed record InteractionRequest(
    InteractionRequestId RequestId,
    InteractorId InteractorId,
    InteractableId InteractableId,
    InteractionOptionId OptionId,
    InteractionSource Source,
    InteractionCompletionMode CompletionMode,
    InteractionRequestStatus Status,
    InteractionSessionId? SessionId = null,
    string? Reason = null)
{
    public bool IsPending => Status == InteractionRequestStatus.Pending;

    public bool IsTerminal => Status != InteractionRequestStatus.Pending;
}