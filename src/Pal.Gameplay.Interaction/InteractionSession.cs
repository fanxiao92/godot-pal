namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable snapshot of a managed interaction session created upon approval of an interaction request.
/// </summary>
public sealed record InteractionSession(
    InteractionSessionId SessionId,
    InteractionRequestId RequestId,
    InteractorId InteractorId,
    InteractableId InteractableId,
    InteractionOptionId OptionId,
    InteractionSource Source,
    InteractionCompletionMode CompletionMode,
    InteractionSessionStatus Status,
    string? Reason = null)
{
    public bool IsActive => Status == InteractionSessionStatus.Active;

    public bool IsTerminal => Status != InteractionSessionStatus.Active;
}