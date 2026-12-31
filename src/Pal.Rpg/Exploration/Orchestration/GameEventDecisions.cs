using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Exploration.Orchestration;

/// <summary>
/// Base type for ordered synchronous decisions emitted by <see cref="GameEventOrchestrator"/>.
/// </summary>
public abstract record GameEventDecision;

public sealed record GameEventStartedDecision(
    GameEventInstanceId InstanceId,
    string EventId,
    GameEventSourceKey SourceKey,
    int Priority,
    InteractionRequestId? InteractionRequestId) : GameEventDecision;

public sealed record GameEventEnqueuedDecision(
    GameEventInstanceId InstanceId,
    string EventId,
    GameEventSourceKey SourceKey,
    int Priority,
    InteractionRequestId? InteractionRequestId) : GameEventDecision;

public sealed record GameEventRejectedDecision(
    string EventId,
    GameEventSourceKey SourceKey,
    InteractionRequestId? InteractionRequestId,
    GameEventRejectionReason Reason,
    string Detail) : GameEventDecision;

public sealed record GameEventDroppedDecision(
    GameEventInstanceId InstanceId,
    string EventId,
    GameEventSourceKey SourceKey,
    InteractionRequestId? InteractionRequestId,
    GameEventDropReason Reason,
    string Detail) : GameEventDecision;

public sealed record GameEventCompletedDecision(
    GameEventInstanceId InstanceId,
    string EventId,
    GameEventSourceKey SourceKey,
    InteractionRequestId? InteractionRequestId) : GameEventDecision;

public sealed record PendingInputReleasedDecision(
    PendingExplorationInput Input) : GameEventDecision;

public sealed record PendingInputDiscardedDecision(
    PendingExplorationInput Input,
    PendingInputDiscardReason Reason) : GameEventDecision;

public sealed record ClearInputBufferDecision(
    GameplayTag ReleasedTag) : GameEventDecision;

/// <summary>
/// Immutable result of a synchronous state transition step on <see cref="GameEventOrchestrator"/>.
/// </summary>
public sealed class GameEventOrchestratorStepResult
{
    private readonly IReadOnlyList<GameEventDecision> _decisions;

    internal GameEventOrchestratorStepResult(
        bool isSuccess,
        GameEventOrchestratorError error,
        IReadOnlyList<GameEventDecision> decisions,
        string? detail = null)
    {
        IsSuccess = isSuccess;
        Error = error;
        Detail = detail;
        _decisions = decisions.Count == 0
            ? ReadOnlyCollection<GameEventDecision>.Empty
            : Array.AsReadOnly(decisions.ToArray());

        bool cleared = false;
        for (int i = 0; i < _decisions.Count; i++)
        {
            if (_decisions[i] is ClearInputBufferDecision)
            {
                cleared = true;
                break;
            }
        }

        ClearedInputBuffer = cleared;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GameEventOrchestratorError Error { get; }

    public string? Detail { get; }

    public IReadOnlyList<GameEventDecision> Decisions => _decisions;

    public bool ClearedInputBuffer { get; }

    internal static GameEventOrchestratorStepResult Success(List<GameEventDecision> decisions)
        => new(true, GameEventOrchestratorError.None, decisions);

    internal static GameEventOrchestratorStepResult Failure(GameEventOrchestratorError error, string detail)
        => new(false, error, ReadOnlyCollection<GameEventDecision>.Empty, detail);
}

/// <summary>
/// Immutable result of submitting a <see cref="GameEventRequest"/> to <see cref="GameEventOrchestrator"/>.
/// </summary>
public sealed class GameEventSubmissionResult
{
    private readonly IReadOnlyList<GameEventDecision> _decisions;

    internal GameEventSubmissionResult(
        GameEventSubmissionOutcome outcome,
        GameEventInstanceId instanceId,
        GameEventRejectionReason rejectionReason,
        InteractionRequestId? interactionRequestId,
        IReadOnlyList<GameEventDecision> decisions,
        string? detail = null)
    {
        Outcome = outcome;
        InstanceId = instanceId;
        RejectionReason = rejectionReason;
        InteractionRequestId = interactionRequestId;
        Detail = detail;
        _decisions = decisions.Count == 0
            ? ReadOnlyCollection<GameEventDecision>.Empty
            : Array.AsReadOnly(decisions.ToArray());
    }

    public GameEventSubmissionOutcome Outcome { get; }

    public GameEventInstanceId InstanceId { get; }

    public GameEventRejectionReason RejectionReason { get; }

    public InteractionRequestId? InteractionRequestId { get; }

    public string? Detail { get; }

    public IReadOnlyList<GameEventDecision> Decisions => _decisions;

    public bool IsAccepted => Outcome is GameEventSubmissionOutcome.Started or GameEventSubmissionOutcome.Enqueued;
}