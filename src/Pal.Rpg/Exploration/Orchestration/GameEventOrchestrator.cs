using System.Collections.ObjectModel;
using System.Globalization;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Exploration.Orchestration;

/// <summary>
/// Explicit synchronous state machine for exclusive exploration game event orchestration,
/// pending exploration input gating, and session-scoped <c>Input.Block.Exploration</c> locking.
/// Contains zero static mutable state, zero threads/tasks, and zero references to engine/subsystem instances.
/// </summary>
public sealed class GameEventOrchestrator
{
    private readonly ExplorationInputLock _inputLock = new();
    private readonly List<EventEntry> _pendingQueue = [];
    private readonly HashSet<GameEventSourceKey> _occupiedSources = [];
    private ulong _nextInstanceSequence;
    private EventEntry? _activeEvent;
    private PendingExplorationInput? _pendingInput;
    private bool _isEvaluatingValidator;

    public GameEventOrchestratorPhase Phase
        => _activeEvent is null ? GameEventOrchestratorPhase.Idle : GameEventOrchestratorPhase.Running;

    public bool HasActiveEvent => _activeEvent is not null;

    public ActiveGameEventSnapshot? ActiveEvent => _activeEvent?.ToActiveSnapshot();

    public int PendingEventCount => _pendingQueue.Count;

    public bool HasPendingInput => _pendingInput.HasValue;

    public PendingExplorationInput? PendingInput => _pendingInput;

    public bool IsExplorationInputLocked => _inputLock.IsLocked;

    public int ExplorationInputLockCount => _inputLock.LockCount;

    public bool HasInputLockTag(GameplayTag tag) => _inputLock.HasTag(tag);

    public IReadOnlyList<TagGrantRecord> GetActiveInputLockGrants() => _inputLock.GetActiveGrants();

    public IReadOnlyList<GameplayTag> GetActiveInputLockTags() => _inputLock.GetActiveTags();

    public IReadOnlyList<QueuedGameEventSnapshot> GetPendingEvents()
    {
        if (_pendingQueue.Count == 0)
        {
            return ReadOnlyCollection<QueuedGameEventSnapshot>.Empty;
        }

        var snapshots = new QueuedGameEventSnapshot[_pendingQueue.Count];
        for (int i = 0; i < _pendingQueue.Count; i++)
        {
            snapshots[i] = _pendingQueue[i].ToQueuedSnapshot();
        }

        return Array.AsReadOnly(snapshots);
    }

    public IDisposable SubscribeInputLockChanges(Action<TagChangedEvent> handler)
        => _inputLock.Subscribe(handler);

    public GameEventOrchestratorStepResult StagePendingInput(PendingExplorationInput input)
    {
        EnsureNotReenteringValidator();

        if (!input.IsValid)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.InvalidPendingInput,
                "Pending exploration input kind must not be None.");
        }

        var decisions = new List<GameEventDecision>();
        if (_inputLock.IsLocked || _activeEvent is not null)
        {
            decisions.Add(new PendingInputDiscardedDecision(input, PendingInputDiscardReason.InputLocked));
            return GameEventOrchestratorStepResult.Success(decisions);
        }

        _pendingInput = input;
        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventOrchestratorStepResult ArbitrateStepArrival(GameEventRequest? contactEvent = null)
    {
        if (contactEvent is null)
        {
            return ArbitrateStepArrival(Array.Empty<GameEventRequest>());
        }

        return ArbitrateStepArrival([contactEvent]);
    }

    public GameEventOrchestratorStepResult ArbitrateStepArrival(IReadOnlyList<GameEventRequest> contactEvents)
    {
        EnsureNotReenteringValidator();
        ArgumentNullException.ThrowIfNull(contactEvents);

        for (int i = 0; i < contactEvents.Count; i++)
        {
            if (contactEvents[i] is null)
            {
                throw new ArgumentException(
                    $"Contact event at index {i} must not be null.",
                    nameof(contactEvents));
            }
        }

        var decisions = new List<GameEventDecision>();
        bool anyContactAccepted = false;

        for (int i = 0; i < contactEvents.Count; i++)
        {
            GameEventSubmissionResult submission = SubmitEventInternal(
                contactEvents[i],
                decisions,
                discardPendingInputOnAccept: false);
            if (submission.IsAccepted)
            {
                anyContactAccepted = true;
            }
        }

        if (_pendingInput.HasValue)
        {
            PendingExplorationInput staged = _pendingInput.Value;
            _pendingInput = null;

            if (anyContactAccepted)
            {
                decisions.Add(new PendingInputDiscardedDecision(staged, PendingInputDiscardReason.SupersededByContactEvent));
            }
            else if (_inputLock.IsLocked || _activeEvent is not null)
            {
                decisions.Add(new PendingInputDiscardedDecision(staged, PendingInputDiscardReason.InputLocked));
            }
            else
            {
                decisions.Add(new PendingInputReleasedDecision(staged));
            }
        }

        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventSubmissionResult SubmitEvent(GameEventRequest request)
    {
        EnsureNotReenteringValidator();
        var decisions = new List<GameEventDecision>();
        return SubmitEventInternal(request, decisions, discardPendingInputOnAccept: true);
    }

    private GameEventSubmissionResult SubmitEventInternal(
        GameEventRequest request,
        List<GameEventDecision> decisions,
        bool discardPendingInputOnAccept)
    {
        ArgumentNullException.ThrowIfNull(request);

        var localDecisions = new List<GameEventDecision>();
        if (!TryValidateRequest(request, out GameEventRejectionReason invalidReason, out string invalidDetail))
        {
            return RejectSubmission(request, invalidReason, invalidDetail, localDecisions, decisions);
        }

        if (_occupiedSources.Contains(request.SourceKey))
        {
            return RejectSubmission(
                request,
                GameEventRejectionReason.Deduplicated,
                $"Source '{request.SourceKey}' is already active or queued.",
                localDecisions,
                decisions);
        }

        if (_activeEvent is null)
        {
            if (!EvaluatePreStartValidator(request.PreStartValidator))
            {
                return RejectSubmission(
                    request,
                    GameEventRejectionReason.PreStartValidationFailed,
                    $"Pre-start validation failed for event '{request.EventId}'.",
                    localDecisions,
                    decisions);
            }

            GameEventInstanceId startInstanceId = AllocateInstanceId();
            var startEntry = new EventEntry(startInstanceId, request, CreateEventGrantSource(startInstanceId));
            _occupiedSources.Add(startEntry.SourceKey);
            StartEntry(startEntry, localDecisions);

            if (discardPendingInputOnAccept)
            {
                DiscardPendingInputIfPresent(localDecisions, PendingInputDiscardReason.SupersededByEvent);
            }

            decisions.AddRange(localDecisions);
            return new GameEventSubmissionResult(
                GameEventSubmissionOutcome.Started,
                startEntry.InstanceId,
                GameEventRejectionReason.None,
                startEntry.InteractionRequestId,
                localDecisions);
        }

        GameEventInstanceId queuedInstanceId = AllocateInstanceId();
        var queuedEntry = new EventEntry(queuedInstanceId, request, CreateEventGrantSource(queuedInstanceId));
        _occupiedSources.Add(queuedEntry.SourceKey);
        InsertIntoPendingQueue(queuedEntry);
        localDecisions.Add(new GameEventEnqueuedDecision(
            queuedEntry.InstanceId,
            queuedEntry.EventId,
            queuedEntry.SourceKey,
            queuedEntry.Priority,
            queuedEntry.InteractionRequestId));

        if (discardPendingInputOnAccept)
        {
            DiscardPendingInputIfPresent(localDecisions, PendingInputDiscardReason.SupersededByEvent);
        }

        decisions.AddRange(localDecisions);
        return new GameEventSubmissionResult(
            GameEventSubmissionOutcome.Enqueued,
            queuedEntry.InstanceId,
            GameEventRejectionReason.None,
            queuedEntry.InteractionRequestId,
            localDecisions);
    }

    public GameEventOrchestratorStepResult CompleteActiveEvent(GameEventInstanceId? expectedInstanceId = null)
    {
        EnsureNotReenteringValidator();

        if (_activeEvent is null)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.NoActiveEvent,
                "Cannot complete active event when no event is currently running.");
        }

        if (expectedInstanceId.HasValue && _activeEvent.InstanceId != expectedInstanceId.Value)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.ActiveEventMismatch,
                $"Active event is {_activeEvent.InstanceId}, expected {expectedInstanceId.Value}.");
        }

        EventEntry completed = _activeEvent;
        _occupiedSources.Remove(completed.SourceKey);

        var decisions = new List<GameEventDecision>
        {
            new GameEventCompletedDecision(
                completed.InstanceId,
                completed.EventId,
                completed.SourceKey,
                completed.InteractionRequestId),
        };

        EventEntry? nextEntry = DequeueNextValidEvent(decisions);
        if (nextEntry is not null)
        {
            // Strict handoff invariant: grant new source before revoking the previous event's source.
            StartEntry(nextEntry, decisions);
            _inputLock.Revoke(completed.GrantSource, out _);
            return GameEventOrchestratorStepResult.Success(decisions);
        }

        _activeEvent = null;
        _inputLock.Revoke(completed.GrantSource, out bool releasedToZero);
        if (releasedToZero)
        {
            DiscardPendingInputIfPresent(decisions, PendingInputDiscardReason.InputLockReleased);
            decisions.Add(new ClearInputBufferDecision(ExplorationGameplayTags.InputBlockExploration));
        }

        return GameEventOrchestratorStepResult.Success(decisions);
    }

    private static bool TryValidateRequest(
        GameEventRequest request,
        out GameEventRejectionReason reason,
        out string detail)
    {
        if (string.IsNullOrWhiteSpace(request.EventId))
        {
            reason = GameEventRejectionReason.InvalidEventId;
            detail = "EventId must be non-empty and non-whitespace.";
            return false;
        }

        if (!request.SourceKey.IsValid)
        {
            reason = GameEventRejectionReason.InvalidSourceKey;
            detail = "SourceKey must be valid.";
            return false;
        }

        if (request.InteractionRequestId.HasValue && !request.InteractionRequestId.Value.IsValid)
        {
            reason = GameEventRejectionReason.InvalidInteractionRequestId;
            detail = "InteractionRequestId must be valid when provided.";
            return false;
        }

        reason = GameEventRejectionReason.None;
        detail = string.Empty;
        return true;
    }

    private static GameEventSubmissionResult RejectSubmission(
        GameEventRequest request,
        GameEventRejectionReason reason,
        string detail,
        List<GameEventDecision> localDecisions,
        List<GameEventDecision> aggregateDecisions)
    {
        string safeEventId = request.EventId ?? string.Empty;
        localDecisions.Add(new GameEventRejectedDecision(
            safeEventId,
            request.SourceKey,
            request.InteractionRequestId,
            reason,
            detail));
        aggregateDecisions.AddRange(localDecisions);

        return new GameEventSubmissionResult(
            GameEventSubmissionOutcome.Rejected,
            GameEventInstanceId.Invalid,
            reason,
            request.InteractionRequestId,
            localDecisions,
            detail);
    }

    private void StartEntry(EventEntry entry, List<GameEventDecision> decisions)
    {
        _inputLock.Grant(entry.GrantSource);
        _activeEvent = entry;
        decisions.Add(new GameEventStartedDecision(
            entry.InstanceId,
            entry.EventId,
            entry.SourceKey,
            entry.Priority,
            entry.InteractionRequestId));
    }

    private void InsertIntoPendingQueue(EventEntry entry)
    {
        int insertIndex = _pendingQueue.Count;
        for (int i = 0; i < _pendingQueue.Count; i++)
        {
            EventEntry existing = _pendingQueue[i];
            if (entry.Priority > existing.Priority
                || (entry.Priority == existing.Priority && entry.InstanceId < existing.InstanceId))
            {
                insertIndex = i;
                break;
            }
        }

        _pendingQueue.Insert(insertIndex, entry);
    }

    private EventEntry? DequeueNextValidEvent(List<GameEventDecision> decisions)
    {
        while (_pendingQueue.Count > 0)
        {
            EventEntry candidate = _pendingQueue[0];
            _pendingQueue.RemoveAt(0);

            if (EvaluatePreStartValidator(candidate.PreStartValidator))
            {
                return candidate;
            }

            _occupiedSources.Remove(candidate.SourceKey);
            decisions.Add(new GameEventDroppedDecision(
                candidate.InstanceId,
                candidate.EventId,
                candidate.SourceKey,
                candidate.InteractionRequestId,
                GameEventDropReason.PreStartValidationFailed,
                $"Pre-start validation failed for queued event '{candidate.EventId}'."));
        }

        return null;
    }

    private void EnsureNotReenteringValidator()
    {
        if (_isEvaluatingValidator)
        {
            throw new InvalidOperationException(
                "GameEventOrchestrator cannot be mutated reentrantly from inside a PreStartValidator predicate.");
        }
    }

    private bool EvaluatePreStartValidator(Func<bool>? validator)
    {
        if (validator is null)
        {
            return true;
        }

        _isEvaluatingValidator = true;
        try
        {
            return validator();
        }
        finally
        {
            _isEvaluatingValidator = false;
        }
    }

    private void DiscardPendingInputIfPresent(List<GameEventDecision> decisions, PendingInputDiscardReason reason)
    {
        if (_pendingInput.HasValue)
        {
            PendingExplorationInput staged = _pendingInput.Value;
            _pendingInput = null;
            decisions.Add(new PendingInputDiscardedDecision(staged, reason));
        }
    }

    private GameEventInstanceId AllocateInstanceId()
    {
        checked
        {
            _nextInstanceSequence++;
        }

        return new GameEventInstanceId(_nextInstanceSequence);
    }

    private static GrantSource CreateEventGrantSource(GameEventInstanceId instanceId)
        => new(
            string.Create(CultureInfo.InvariantCulture, $"event:{instanceId.Value}"),
            ExplorationInputLockSourceCategories.Event);

    private sealed class EventEntry
    {
        public EventEntry(GameEventInstanceId instanceId, GameEventRequest request, GrantSource grantSource)
        {
            InstanceId = instanceId;
            EventId = request.EventId;
            SourceKey = request.SourceKey;
            Priority = request.Priority;
            InteractionRequestId = request.InteractionRequestId;
            PreStartValidator = request.PreStartValidator;
            GrantSource = grantSource;
        }

        public GameEventInstanceId InstanceId { get; }

        public string EventId { get; }

        public GameEventSourceKey SourceKey { get; }

        public int Priority { get; }

        public InteractionRequestId? InteractionRequestId { get; }

        public Func<bool>? PreStartValidator { get; }

        public GrantSource GrantSource { get; }

        public ActiveGameEventSnapshot ToActiveSnapshot()
            => new(InstanceId, EventId, SourceKey, Priority, InteractionRequestId, GrantSource);

        public QueuedGameEventSnapshot ToQueuedSnapshot()
            => new(InstanceId, EventId, SourceKey, Priority, InteractionRequestId);
    }
}