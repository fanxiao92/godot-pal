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
    private readonly List<ActiveExternalScopeSnapshot> _activeExternalScopes = [];
    private ulong _nextInstanceSequence;
    private EventEntry? _activeEvent;
    private EventEntry? _pendingInterrupt;
    private PendingExplorationInput? _pendingInput;
    private bool _isEvaluatingValidator;

    public GameEventOrchestratorPhase Phase
    {
        get
        {
            if (_activeExternalScopes.Count > 0)
            {
                return GameEventOrchestratorPhase.ExternalScope;
            }

            if (_activeEvent is not null)
            {
                return _pendingInterrupt is not null
                    ? GameEventOrchestratorPhase.InterruptPending
                    : GameEventOrchestratorPhase.Running;
            }

            return GameEventOrchestratorPhase.Idle;
        }
    }

    public bool HasActiveEvent => _activeEvent is not null;

    public ActiveGameEventSnapshot? ActiveEvent => _activeEvent?.ToActiveSnapshot(_pendingInterrupt is not null);

    public bool HasPendingInterrupt => _pendingInterrupt is not null;

    public PendingInterruptSnapshot? PendingInterrupt => _pendingInterrupt?.ToPendingInterruptSnapshot();

    public bool HasActiveExternalScopes => _activeExternalScopes.Count > 0;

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

    public IReadOnlyList<ActiveExternalScopeSnapshot> GetActiveExternalScopes()
    {
        if (_activeExternalScopes.Count == 0)
        {
            return ReadOnlyCollection<ActiveExternalScopeSnapshot>.Empty;
        }

        return Array.AsReadOnly(_activeExternalScopes.ToArray());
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
                "Pending exploration input kind must be Investigate or Menu.");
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

        if (contactEvents.Count > 0)
        {
            (List<RankedCandidate> rankedCandidates, List<GameEventDecision> prePassRejections) =
                ValidateDeduplicateAndRankCandidates(contactEvents, validatePreStartAll: false);

            if (_activeEvent is null && _activeExternalScopes.Count == 0)
            {
                // Probe PreStartValidator in (Priority descending, FIFO) order BEFORE mutating any state.
                var preStartRejections = new List<GameEventDecision>();
                int winnerIndex = -1;
                for (int i = 0; i < rankedCandidates.Count; i++)
                {
                    GameEventRequest candidate = rankedCandidates[i].Request;
                    if (EvaluatePreStartValidator(candidate.PreStartValidator))
                    {
                        winnerIndex = i;
                        break;
                    }

                    preStartRejections.Add(CreateRejectedDecision(
                        candidate,
                        GameEventRejectionReason.PreStartValidationFailed,
                        $"Pre-start validation failed for event '{candidate.EventId}'."));
                }

                // Commit phase (zero callbacks, infallible).
                decisions.AddRange(prePassRejections);
                decisions.AddRange(preStartRejections);

                if (winnerIndex >= 0)
                {
                    anyContactAccepted = true;
                    EventEntry winner = AllocateAndRegisterEntry(rankedCandidates[winnerIndex].Request);
                    StartEntry(winner, decisions);

                    for (int i = winnerIndex + 1; i < rankedCandidates.Count; i++)
                    {
                        EnqueueRegisteredEntry(AllocateAndRegisterEntry(rankedCandidates[i].Request), decisions);
                    }
                }
            }
            else
            {
                // When an active event is interruptible and no external scope is active, probe the first
                // eligible interrupting candidate's PreStartValidator before mutating any state for the batch.
                int preProbedInterruptIndex = -1;
                bool preProbedInterruptValid = false;
                if (_activeExternalScopes.Count == 0
                    && _activeEvent is not null
                    && !_activeEvent.IsInCommitWindow
                    && _activeEvent.AllowInterrupt
                    && _pendingInterrupt is null)
                {
                    for (int i = 0; i < rankedCandidates.Count; i++)
                    {
                        if (rankedCandidates[i].Request.RequestInterrupt)
                        {
                            preProbedInterruptIndex = i;
                            preProbedInterruptValid = EvaluatePreStartValidator(rankedCandidates[i].Request.PreStartValidator);
                            break;
                        }
                    }
                }

                // Commit phase: pre-pass rejections, then submit ranked candidates in priority + FIFO order.
                decisions.AddRange(prePassRejections);
                for (int i = 0; i < rankedCandidates.Count; i++)
                {
                    GameEventSubmissionResult submission = SubmitEventInternal(
                        rankedCandidates[i].Request,
                        decisions,
                        discardPendingInputOnAccept: false,
                        preEvaluatedValidator: i == preProbedInterruptIndex ? preProbedInterruptValid : null);
                    if (submission.IsAccepted)
                    {
                        anyContactAccepted = true;
                    }
                }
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
        bool discardPendingInputOnAccept,
        bool? preEvaluatedValidator = null)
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

        if (_activeEvent is null && _activeExternalScopes.Count == 0)
        {
            bool isValid = preEvaluatedValidator ?? EvaluatePreStartValidator(request.PreStartValidator);
            if (!isValid)
            {
                return RejectSubmission(
                    request,
                    GameEventRejectionReason.PreStartValidationFailed,
                    $"Pre-start validation failed for event '{request.EventId}'.",
                    localDecisions,
                    decisions);
            }

            EventEntry startEntry = AllocateAndRegisterEntry(request);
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

        if (_activeExternalScopes.Count > 0)
        {
            // One or more external scopes (e.g. Battle, SceneTransition, LoadSave) hold exclusive control.
            // Never start or immediately interrupt into a new event while any external scope is active.
            if (request.RequestInterrupt && request.InterruptFallbackPolicy == GameEventInterruptFallbackPolicy.Reject)
            {
                return RejectSubmission(
                    request,
                    GameEventRejectionReason.ExternalScopeActive,
                    $"Cannot interrupt while {_activeExternalScopes.Count} external scope(s) are active.",
                    localDecisions,
                    decisions);
            }
        }
        else if (request.RequestInterrupt)
        {
            if (_activeEvent!.IsInCommitWindow)
            {
                if (request.InterruptFallbackPolicy == GameEventInterruptFallbackPolicy.Reject)
                {
                    return RejectSubmission(
                        request,
                        GameEventRejectionReason.ActiveEventInCommitWindow,
                        $"Active event '{_activeEvent.EventId}' is inside a non-interruptible commit window.",
                        localDecisions,
                        decisions);
                }
            }
            else if (!_activeEvent.AllowInterrupt)
            {
                if (request.InterruptFallbackPolicy == GameEventInterruptFallbackPolicy.Reject)
                {
                    return RejectSubmission(
                        request,
                        GameEventRejectionReason.ActiveEventNotInterruptible,
                        $"Active event '{_activeEvent.EventId}' does not allow interruption.",
                        localDecisions,
                        decisions);
                }
            }
            else if (_pendingInterrupt is not null)
            {
                if (request.InterruptFallbackPolicy == GameEventInterruptFallbackPolicy.Reject)
                {
                    return RejectSubmission(
                        request,
                        GameEventRejectionReason.InterruptAlreadyPending,
                        $"Active event '{_activeEvent.EventId}' already has a pending interrupt '{_pendingInterrupt.EventId}'.",
                        localDecisions,
                        decisions);
                }
            }
            else
            {
                bool isValid = preEvaluatedValidator ?? EvaluatePreStartValidator(request.PreStartValidator);
                if (!isValid)
                {
                    return RejectSubmission(
                        request,
                        GameEventRejectionReason.PreStartValidationFailed,
                        $"Pre-start validation failed for interrupting event '{request.EventId}'.",
                        localDecisions,
                        decisions);
                }

                EventEntry activeToInterrupt = _activeEvent;
                GameEventInstanceId interruptingId = AllocateInstanceId();
                var interruptingEntry = new EventEntry(interruptingId, request, CreateEventGrantSource(interruptingId));

                if (activeToInterrupt.IsAtSafeInterruptPoint)
                {
                    localDecisions.Add(new GameEventInterruptRequestedDecision(
                        activeToInterrupt.InstanceId,
                        activeToInterrupt.EventId,
                        activeToInterrupt.SourceKey,
                        interruptingEntry.InstanceId,
                        interruptingEntry.EventId,
                        interruptingEntry.SourceKey,
                        interruptingEntry.InteractionRequestId,
                        CanFinalizeImmediately: true));

                    _occupiedSources.Remove(activeToInterrupt.SourceKey);
                    _occupiedSources.Add(interruptingEntry.SourceKey);
                    localDecisions.Add(new GameEventInterruptedDecision(
                        activeToInterrupt.InstanceId,
                        activeToInterrupt.EventId,
                        activeToInterrupt.SourceKey,
                        activeToInterrupt.InteractionRequestId,
                        interruptingEntry.InstanceId,
                        interruptingEntry.EventId));

                    // Strict handoff invariant: grant new source before revoking the interrupted event's source.
                    StartEntry(interruptingEntry, localDecisions);
                    _inputLock.Revoke(activeToInterrupt.GrantSource, out _);

                    if (discardPendingInputOnAccept)
                    {
                        DiscardPendingInputIfPresent(localDecisions, PendingInputDiscardReason.SupersededByEvent);
                    }

                    decisions.AddRange(localDecisions);
                    return new GameEventSubmissionResult(
                        GameEventSubmissionOutcome.Started,
                        interruptingEntry.InstanceId,
                        GameEventRejectionReason.None,
                        interruptingEntry.InteractionRequestId,
                        localDecisions);
                }

                _occupiedSources.Add(interruptingEntry.SourceKey);
                _pendingInterrupt = interruptingEntry;
                localDecisions.Add(new GameEventInterruptRequestedDecision(
                    activeToInterrupt.InstanceId,
                    activeToInterrupt.EventId,
                    activeToInterrupt.SourceKey,
                    interruptingEntry.InstanceId,
                    interruptingEntry.EventId,
                    interruptingEntry.SourceKey,
                    interruptingEntry.InteractionRequestId,
                    CanFinalizeImmediately: false));

                if (discardPendingInputOnAccept)
                {
                    DiscardPendingInputIfPresent(localDecisions, PendingInputDiscardReason.SupersededByEvent);
                }

                decisions.AddRange(localDecisions);
                return new GameEventSubmissionResult(
                    GameEventSubmissionOutcome.InterruptPending,
                    interruptingEntry.InstanceId,
                    GameEventRejectionReason.None,
                    interruptingEntry.InteractionRequestId,
                    localDecisions);
            }
        }

        EventEntry queuedEntry = AllocateAndRegisterEntry(request);
        EnqueueRegisteredEntry(queuedEntry, localDecisions);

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

    public GameEventOrchestratorStepResult SetActiveEventSafeInterruptPoint(
        bool isAtSafeInterruptPoint,
        GameEventInstanceId? expectedInstanceId = null)
    {
        EnsureNotReenteringValidator();

        if (!TryValidateActiveEventCommand(expectedInstanceId, out GameEventOrchestratorStepResult? failure))
        {
            return failure!;
        }

        EventEntry active = _activeEvent!;
        if (active.IsInCommitWindow && isAtSafeInterruptPoint)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.ActiveEventInCommitWindow,
                $"Active event '{active.EventId}' is inside a commit window and cannot enter a safe interrupt point.");
        }

        var decisions = new List<GameEventDecision>();
        if (isAtSafeInterruptPoint && _pendingInterrupt is not null)
        {
            // Keep active.IsAtSafeInterruptPoint untouched if PreStartValidator throws during finalization.
            FinalizePendingInterrupt(active, _pendingInterrupt, decisions);
            return GameEventOrchestratorStepResult.Success(decisions);
        }

        active.IsAtSafeInterruptPoint = isAtSafeInterruptPoint;
        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventOrchestratorStepResult EnterCommitWindow(
        GameEventCommitWindowReason reason = GameEventCommitWindowReason.StateCommit,
        GameEventInstanceId? expectedInstanceId = null)
    {
        EnsureNotReenteringValidator();

        if (!Enum.IsDefined(reason))
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.InvalidCommitWindowReason,
                $"Unsupported commit window reason '{reason}'.");
        }

        if (!TryValidateActiveEventCommand(expectedInstanceId, out GameEventOrchestratorStepResult? failure))
        {
            return failure!;
        }

        EventEntry active = _activeEvent!;
        var decisions = new List<GameEventDecision>();
        if (active.IsInCommitWindow)
        {
            return GameEventOrchestratorStepResult.Success(decisions);
        }

        active.EnterCommitWindow(reason);
        decisions.Add(new GameEventCommitWindowEnteredDecision(
            active.InstanceId,
            active.EventId,
            active.SourceKey,
            reason));

        if (_pendingInterrupt is not null)
        {
            CancelPendingInterruptWithFallback(
                active,
                GameEventInterruptCancelReason.ActiveEventEnteredCommitWindow,
                GameEventRejectionReason.ActiveEventInCommitWindow,
                $"Active event '{active.EventId}' entered commit window '{reason}' before reaching a safe interrupt point.",
                decisions);
        }

        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventOrchestratorStepResult CompleteActiveEventInterrupted(
        GameEventInstanceId? expectedInstanceId = null)
    {
        EnsureNotReenteringValidator();

        if (!TryValidateActiveEventCommand(expectedInstanceId, out GameEventOrchestratorStepResult? failure))
        {
            return failure!;
        }

        if (_pendingInterrupt is null)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.NoPendingInterrupt,
                $"Active event '{_activeEvent!.EventId}' has no pending interrupt to finalize.");
        }

        var decisions = new List<GameEventDecision>();
        FinalizePendingInterrupt(_activeEvent!, _pendingInterrupt, decisions);
        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventOrchestratorStepResult CompleteActiveEvent(GameEventInstanceId? expectedInstanceId = null)
    {
        EnsureNotReenteringValidator();

        if (!TryValidateActiveEventCommand(expectedInstanceId, out GameEventOrchestratorStepResult? failure))
        {
            return failure!;
        }

        EventEntry completed = _activeEvent!;

        // Probe phase: run all PreStartValidators BEFORE mutating _activeEvent, _occupiedSources,
        // _pendingInterrupt, _pendingQueue, or _inputLock so exceptions leave state 100% atomic.
        bool canAdvanceQueue = _activeExternalScopes.Count == 0;
        QueueProbeResult queueProbe = default;
        if (canAdvanceQueue)
        {
            EventEntry? pendingToEnqueue =
                _pendingInterrupt is not null && _pendingInterrupt.InterruptFallbackPolicy == GameEventInterruptFallbackPolicy.Enqueue
                    ? _pendingInterrupt
                    : null;
            queueProbe = ProbePendingQueueWithOptionalInsertion(pendingToEnqueue);
        }

        // Commit phase (zero callbacks, infallible).
        _occupiedSources.Remove(completed.SourceKey);

        var decisions = new List<GameEventDecision>
        {
            new GameEventCompletedDecision(
                completed.InstanceId,
                completed.EventId,
                completed.SourceKey,
                completed.InteractionRequestId),
        };

        if (_pendingInterrupt is not null)
        {
            CancelPendingInterruptWithFallback(
                completed,
                GameEventInterruptCancelReason.ActiveEventCompleted,
                GameEventRejectionReason.ActiveEventCompletedBeforeInterrupt,
                $"Active event '{completed.EventId}' completed naturally before pending interrupt could execute.",
                decisions);
        }

        if (canAdvanceQueue)
        {
            AdvanceQueueOrReleaseLock(queueProbe, completed.GrantSource, decisions);
            return GameEventOrchestratorStepResult.Success(decisions);
        }

        _activeEvent = null;
        ReleaseLockIfZero(completed.GrantSource, decisions);
        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventOrchestratorStepResult HandoffActiveEventToExternal(
        GrantSource externalSource,
        GameEventInstanceId? expectedInstanceId = null)
    {
        EnsureNotReenteringValidator();

        if (!externalSource.IsValid)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.InvalidExternalSource,
                "External grant source must be valid.");
        }

        if (!TryValidateActiveEventCommand(expectedInstanceId, out GameEventOrchestratorStepResult? failure))
        {
            return failure!;
        }

        if (_inputLock.HasGrantForSource(externalSource) || FindExternalScopeIndex(externalSource) >= 0)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.DuplicateExternalSource,
                $"External grant source '{externalSource}' is already active.");
        }

        EventEntry active = _activeEvent!;

        // Strict handoff invariant: grant the external source BEFORE revoking the active event's source.
        _inputLock.Grant(externalSource);
        _activeExternalScopes.Add(new ActiveExternalScopeSnapshot(externalSource, ExternalScopeKind.EventHandoff));
        _occupiedSources.Remove(active.SourceKey);
        _activeEvent = null;

        var decisions = new List<GameEventDecision>
        {
            new GameEventHandedOffToExternalDecision(
                active.InstanceId,
                active.EventId,
                active.SourceKey,
                active.InteractionRequestId,
                externalSource),
            new ExternalScopeEnteredDecision(externalSource, ExternalScopeKind.EventHandoff),
        };

        if (_pendingInterrupt is not null)
        {
            CancelPendingInterruptWithFallback(
                active,
                GameEventInterruptCancelReason.ActiveEventHandedOffToExternal,
                GameEventRejectionReason.ActiveEventHandedOffToExternal,
                $"Active event '{active.EventId}' handed off to external scope '{externalSource}' before pending interrupt could execute.",
                decisions);
        }

        _inputLock.Revoke(active.GrantSource, out _);
        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventOrchestratorStepResult BeginExternalScope(GrantSource externalSource)
    {
        EnsureNotReenteringValidator();

        if (!externalSource.IsValid)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.InvalidExternalSource,
                "External grant source must be valid.");
        }

        if (_inputLock.HasGrantForSource(externalSource) || FindExternalScopeIndex(externalSource) >= 0)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.DuplicateExternalSource,
                $"External grant source '{externalSource}' is already active.");
        }

        _inputLock.Grant(externalSource);
        _activeExternalScopes.Add(new ActiveExternalScopeSnapshot(externalSource, ExternalScopeKind.DirectLock));

        var decisions = new List<GameEventDecision>
        {
            new ExternalScopeEnteredDecision(externalSource, ExternalScopeKind.DirectLock),
        };

        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventOrchestratorStepResult CompleteExternalScope(
        GrantSource externalSource,
        IReadOnlyList<GameEventRequest>? followUpCandidates = null)
    {
        EnsureNotReenteringValidator();

        if (followUpCandidates is not null)
        {
            for (int i = 0; i < followUpCandidates.Count; i++)
            {
                if (followUpCandidates[i] is null)
                {
                    throw new ArgumentException(
                        $"Follow-up candidate at index {i} must not be null.",
                        nameof(followUpCandidates));
                }
            }
        }

        if (!externalSource.IsValid)
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.InvalidExternalSource,
                "External grant source must be valid.");
        }

        int scopeIndex = FindExternalScopeIndex(externalSource);
        if (scopeIndex < 0 || !_inputLock.HasGrantForSource(externalSource))
        {
            return GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.ExternalSourceNotActive,
                $"External grant source '{externalSource}' is not currently active.");
        }

        ActiveExternalScopeSnapshot completingScope = _activeExternalScopes[scopeIndex];
        bool otherExternalScopesRemain = _activeExternalScopes.Count > 1;
        bool canStartEvent = _activeEvent is null && !otherExternalScopesRemain;

        // Probe phase: validate follow-ups and probe existing queue BEFORE mutating any state or revoking externalSource.
        List<RankedCandidate> acceptedFollowUps;
        List<GameEventDecision> rejectedFollowUps;
        if (followUpCandidates is not null && followUpCandidates.Count > 0)
        {
            (acceptedFollowUps, rejectedFollowUps) =
                ValidateDeduplicateAndRankCandidates(followUpCandidates, validatePreStartAll: true);
        }
        else
        {
            acceptedFollowUps = [];
            rejectedFollowUps = [];
        }

        QueueProbeResult queueProbe = default;
        if (canStartEvent && _pendingQueue.Count > 0)
        {
            int stopBeforeIndex = _pendingQueue.Count;
            if (acceptedFollowUps.Count > 0)
            {
                int topFollowUpPriority = acceptedFollowUps[0].Request.Priority;
                for (int i = 0; i < _pendingQueue.Count; i++)
                {
                    if (_pendingQueue[i].Priority < topFollowUpPriority)
                    {
                        stopBeforeIndex = i;
                        break;
                    }
                }
            }

            queueProbe = ProbeNextValidQueuedEvent(stopBeforeIndex);
        }

        // Commit phase (zero callbacks, infallible).
        // Strict handoff invariant: start/enqueue follow-ups (or advance existing queue) while externalSource
        // is STILL granted on _inputLock, so Input.Block.Exploration never drops to 0.
        var decisions = new List<GameEventDecision>(rejectedFollowUps.Count + acceptedFollowUps.Count + 2);
        decisions.AddRange(rejectedFollowUps);

        bool anyEventAcceptedOrStarted = acceptedFollowUps.Count > 0;
        if (canStartEvent)
        {
            ApplyQueueProbeDrops(queueProbe.DroppedCount, decisions);
            if (queueProbe.HasMatch)
            {
                EventEntry nextQueued = _pendingQueue[0];
                _pendingQueue.RemoveAt(0);
                anyEventAcceptedOrStarted = true;
                StartEntry(nextQueued, decisions);

                for (int i = 0; i < acceptedFollowUps.Count; i++)
                {
                    EnqueueRegisteredEntry(AllocateAndRegisterEntry(acceptedFollowUps[i].Request), decisions);
                }
            }
            else if (acceptedFollowUps.Count > 0)
            {
                StartEntry(AllocateAndRegisterEntry(acceptedFollowUps[0].Request), decisions);
                for (int i = 1; i < acceptedFollowUps.Count; i++)
                {
                    EnqueueRegisteredEntry(AllocateAndRegisterEntry(acceptedFollowUps[i].Request), decisions);
                }
            }
        }
        else
        {
            for (int i = 0; i < acceptedFollowUps.Count; i++)
            {
                EnqueueRegisteredEntry(AllocateAndRegisterEntry(acceptedFollowUps[i].Request), decisions);
            }
        }

        if (anyEventAcceptedOrStarted)
        {
            DiscardPendingInputIfPresent(decisions, PendingInputDiscardReason.SupersededByEvent);
        }

        _activeExternalScopes.RemoveAt(scopeIndex);
        _inputLock.Revoke(externalSource, out bool releasedToZero);
        decisions.Add(new ExternalScopeCompletedDecision(completingScope.Source, completingScope.Kind));

        if (releasedToZero)
        {
            EmitLockReleasedToZeroDecisions(decisions);
        }

        return GameEventOrchestratorStepResult.Success(decisions);
    }

    public GameEventOrchestratorResetResult ResetOrchestrationState(bool preserveDirectExternalScopes = true)
    {
        EnsureNotReenteringValidator();

        bool wasLocked = _inputLock.IsLocked;
        var clearedInteractionIds = new List<InteractionRequestId>();
        var clearedExternalSources = new List<GrantSource>();
        var decisions = new List<GameEventDecision>();

        GameEventInstanceId activeTargetId = _activeEvent?.InstanceId ?? GameEventInstanceId.Invalid;

        if (_activeEvent is not null)
        {
            EventEntry active = _activeEvent;
            _activeEvent = null;
            if (active.InteractionRequestId.HasValue)
            {
                clearedInteractionIds.Add(active.InteractionRequestId.Value);
            }

            decisions.Add(new GameEventDroppedDecision(
                active.InstanceId,
                active.EventId,
                active.SourceKey,
                active.InteractionRequestId,
                GameEventDropReason.OrchestratorReset,
                $"Active event '{active.EventId}' cleared by orchestrator reset."));
            _inputLock.Revoke(active.GrantSource, out _);
        }

        if (_pendingInterrupt is not null)
        {
            EventEntry pendingInterrupt = _pendingInterrupt;
            _pendingInterrupt = null;
            if (pendingInterrupt.InteractionRequestId.HasValue)
            {
                clearedInteractionIds.Add(pendingInterrupt.InteractionRequestId.Value);
            }

            decisions.Add(new GameEventInterruptCancelledDecision(
                activeTargetId,
                pendingInterrupt.InstanceId,
                pendingInterrupt.EventId,
                pendingInterrupt.SourceKey,
                pendingInterrupt.InteractionRequestId,
                GameEventInterruptCancelReason.OrchestratorReset));
            decisions.Add(new GameEventDroppedDecision(
                pendingInterrupt.InstanceId,
                pendingInterrupt.EventId,
                pendingInterrupt.SourceKey,
                pendingInterrupt.InteractionRequestId,
                GameEventDropReason.OrchestratorReset,
                $"Pending interrupting event '{pendingInterrupt.EventId}' cleared by orchestrator reset."));
        }

        for (int i = 0; i < _pendingQueue.Count; i++)
        {
            EventEntry queued = _pendingQueue[i];
            if (queued.InteractionRequestId.HasValue)
            {
                clearedInteractionIds.Add(queued.InteractionRequestId.Value);
            }

            decisions.Add(new GameEventDroppedDecision(
                queued.InstanceId,
                queued.EventId,
                queued.SourceKey,
                queued.InteractionRequestId,
                GameEventDropReason.OrchestratorReset,
                $"Queued event '{queued.EventId}' cleared by orchestrator reset."));
        }

        _pendingQueue.Clear();
        _occupiedSources.Clear();

        PendingExplorationInput? clearedPendingInput = _pendingInput;
        if (_pendingInput.HasValue)
        {
            PendingExplorationInput staged = _pendingInput.Value;
            _pendingInput = null;
            decisions.Add(new PendingInputDiscardedDecision(staged, PendingInputDiscardReason.OrchestratorReset));
        }

        if (_activeExternalScopes.Count > 0)
        {
            var retainedScopes = new List<ActiveExternalScopeSnapshot>(_activeExternalScopes.Count);
            for (int i = 0; i < _activeExternalScopes.Count; i++)
            {
                ActiveExternalScopeSnapshot scope = _activeExternalScopes[i];
                if (preserveDirectExternalScopes && scope.Kind == ExternalScopeKind.DirectLock)
                {
                    retainedScopes.Add(scope);
                }
                else
                {
                    clearedExternalSources.Add(scope.Source);
                    _inputLock.Revoke(scope.Source, out _);
                    decisions.Add(new ExternalScopeCompletedDecision(scope.Source, scope.Kind));
                }
            }

            _activeExternalScopes.Clear();
            _activeExternalScopes.AddRange(retainedScopes);
        }

        if (wasLocked && !_inputLock.IsLocked)
        {
            decisions.Add(new ClearInputBufferDecision(ExplorationGameplayTags.InputBlockExploration));
        }

        return new GameEventOrchestratorResetResult(
            clearedInteractionIds,
            clearedExternalSources,
            clearedPendingInput,
            decisions);
    }

    private int FindExternalScopeIndex(GrantSource source)
    {
        for (int i = 0; i < _activeExternalScopes.Count; i++)
        {
            if (_activeExternalScopes[i].Source == source)
            {
                return i;
            }
        }

        return -1;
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

        if (!Enum.IsDefined(request.InterruptFallbackPolicy))
        {
            reason = GameEventRejectionReason.InvalidInterruptFallbackPolicy;
            detail = $"Unsupported interrupt fallback policy '{request.InterruptFallbackPolicy}'.";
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

    private bool TryValidateActiveEventCommand(
        GameEventInstanceId? expectedInstanceId,
        out GameEventOrchestratorStepResult? failure)
    {
        if (_activeEvent is null)
        {
            failure = GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.NoActiveEvent,
                "Cannot operate on active event when no event is currently running.");
            return false;
        }

        if (expectedInstanceId.HasValue && _activeEvent.InstanceId != expectedInstanceId.Value)
        {
            failure = GameEventOrchestratorStepResult.Failure(
                GameEventOrchestratorError.ActiveEventMismatch,
                $"Active event is {_activeEvent.InstanceId}, expected {expectedInstanceId.Value}.");
            return false;
        }

        failure = null;
        return true;
    }

    private void CancelPendingInterruptWithFallback(
        EventEntry active,
        GameEventInterruptCancelReason cancelReason,
        GameEventRejectionReason rejectReason,
        string rejectDetail,
        List<GameEventDecision> decisions)
    {
        EventEntry pending = _pendingInterrupt!;
        _pendingInterrupt = null;

        decisions.Add(new GameEventInterruptCancelledDecision(
            active.InstanceId,
            pending.InstanceId,
            pending.EventId,
            pending.SourceKey,
            pending.InteractionRequestId,
            cancelReason));

        if (pending.InterruptFallbackPolicy == GameEventInterruptFallbackPolicy.Enqueue)
        {
            InsertIntoPendingQueue(pending);
            decisions.Add(new GameEventEnqueuedDecision(
                pending.InstanceId,
                pending.EventId,
                pending.SourceKey,
                pending.Priority,
                pending.InteractionRequestId));
        }
        else
        {
            _occupiedSources.Remove(pending.SourceKey);
            decisions.Add(new GameEventRejectedDecision(
                pending.EventId,
                pending.SourceKey,
                pending.InteractionRequestId,
                rejectReason,
                rejectDetail));
        }
    }

    private void FinalizePendingInterrupt(
        EventEntry active,
        EventEntry pendingInterrupt,
        List<GameEventDecision> decisions)
    {
        if (_activeExternalScopes.Count > 0)
        {
            // External scope holds exclusive control: active event stops cleanly at its safe interrupt point,
            // while the interrupting event cannot start until all external scopes complete.
            _pendingInterrupt = null;
            _occupiedSources.Remove(active.SourceKey);
            decisions.Add(new GameEventInterruptedDecision(
                active.InstanceId,
                active.EventId,
                active.SourceKey,
                active.InteractionRequestId,
                pendingInterrupt.InstanceId,
                pendingInterrupt.EventId));

            if (pendingInterrupt.InterruptFallbackPolicy == GameEventInterruptFallbackPolicy.Enqueue)
            {
                EnqueueRegisteredEntry(pendingInterrupt, decisions);
            }
            else
            {
                _occupiedSources.Remove(pendingInterrupt.SourceKey);
                decisions.Add(new GameEventRejectedDecision(
                    pendingInterrupt.EventId,
                    pendingInterrupt.SourceKey,
                    pendingInterrupt.InteractionRequestId,
                    GameEventRejectionReason.ExternalScopeActive,
                    $"Cannot start interrupting event '{pendingInterrupt.EventId}' while {_activeExternalScopes.Count} external scope(s) are active."));
            }

            _activeEvent = null;
            ReleaseLockIfZero(active.GrantSource, decisions);
            return;
        }

        // Probe phase: evaluate pendingInterrupt and any fallback queue candidates BEFORE mutating state.
        bool pendingStillValid = EvaluatePreStartValidator(pendingInterrupt.PreStartValidator);
        QueueProbeResult queueProbe = pendingStillValid ? default : ProbeNextValidQueuedEvent();

        // Commit phase (zero callbacks, infallible).
        _pendingInterrupt = null;
        _occupiedSources.Remove(active.SourceKey);
        decisions.Add(new GameEventInterruptedDecision(
            active.InstanceId,
            active.EventId,
            active.SourceKey,
            active.InteractionRequestId,
            pendingInterrupt.InstanceId,
            pendingInterrupt.EventId));

        if (pendingStillValid)
        {
            // Strict handoff invariant: grant new source before revoking the interrupted event's source.
            StartEntry(pendingInterrupt, decisions);
            _inputLock.Revoke(active.GrantSource, out _);
            return;
        }

        _occupiedSources.Remove(pendingInterrupt.SourceKey);
        decisions.Add(new GameEventDroppedDecision(
            pendingInterrupt.InstanceId,
            pendingInterrupt.EventId,
            pendingInterrupt.SourceKey,
            pendingInterrupt.InteractionRequestId,
            GameEventDropReason.PreStartValidationFailed,
            $"Pre-start validation failed for pending interrupting event '{pendingInterrupt.EventId}'."));

        AdvanceQueueOrReleaseLock(queueProbe, active.GrantSource, decisions);
    }

    private (List<RankedCandidate> RankedCandidates, List<GameEventDecision> RejectedDecisions)
        ValidateDeduplicateAndRankCandidates(
            IReadOnlyList<GameEventRequest> candidates,
            bool validatePreStartAll)
    {
        var ranked = new List<RankedCandidate>(candidates.Count);
        var rejected = new List<GameEventDecision>();
        var batchSeenSources = new HashSet<GameEventSourceKey>();

        for (int i = 0; i < candidates.Count; i++)
        {
            GameEventRequest candidate = candidates[i];
            if (!TryValidateRequest(candidate, out GameEventRejectionReason invalidReason, out string invalidDetail))
            {
                rejected.Add(CreateRejectedDecision(candidate, invalidReason, invalidDetail));
                continue;
            }

            if (_occupiedSources.Contains(candidate.SourceKey) || batchSeenSources.Contains(candidate.SourceKey))
            {
                rejected.Add(CreateRejectedDecision(
                    candidate,
                    GameEventRejectionReason.Deduplicated,
                    $"Source '{candidate.SourceKey}' is already active or queued."));
                continue;
            }

            if (validatePreStartAll && !EvaluatePreStartValidator(candidate.PreStartValidator))
            {
                rejected.Add(CreateRejectedDecision(
                    candidate,
                    GameEventRejectionReason.PreStartValidationFailed,
                    $"Pre-start validation failed for follow-up event '{candidate.EventId}'."));
                continue;
            }

            batchSeenSources.Add(candidate.SourceKey);
            ranked.Add(new RankedCandidate(candidate, i));
        }

        ranked.Sort(static (left, right) =>
        {
            int priorityComparison = right.Request.Priority.CompareTo(left.Request.Priority);
            return priorityComparison != 0
                ? priorityComparison
                : left.OriginalIndex.CompareTo(right.OriginalIndex);
        });

        return (ranked, rejected);
    }

    private static GameEventRejectedDecision CreateRejectedDecision(
        GameEventRequest request,
        GameEventRejectionReason reason,
        string detail)
        => new(
            request.EventId ?? string.Empty,
            request.SourceKey,
            request.InteractionRequestId,
            reason,
            detail);

    private EventEntry AllocateAndRegisterEntry(GameEventRequest request)
    {
        GameEventInstanceId instanceId = AllocateInstanceId();
        var entry = new EventEntry(instanceId, request, CreateEventGrantSource(instanceId));
        _occupiedSources.Add(entry.SourceKey);
        return entry;
    }

    private void EnqueueRegisteredEntry(EventEntry entry, List<GameEventDecision> decisions)
    {
        InsertIntoPendingQueue(entry);
        decisions.Add(new GameEventEnqueuedDecision(
            entry.InstanceId,
            entry.EventId,
            entry.SourceKey,
            entry.Priority,
            entry.InteractionRequestId));
    }

    private void AdvanceQueueOrReleaseLock(
        QueueProbeResult queueProbe,
        GrantSource previousGrantSource,
        List<GameEventDecision> decisions)
    {
        ApplyQueueProbeDrops(queueProbe.DroppedCount, decisions);

        if (queueProbe.HasMatch)
        {
            EventEntry nextEntry = _pendingQueue[0];
            _pendingQueue.RemoveAt(0);
            // Strict handoff invariant: grant new source before revoking the previous event's source.
            StartEntry(nextEntry, decisions);
            _inputLock.Revoke(previousGrantSource, out _);
            return;
        }

        _activeEvent = null;
        ReleaseLockIfZero(previousGrantSource, decisions);
    }

    private void ReleaseLockIfZero(GrantSource grantSource, List<GameEventDecision> decisions)
    {
        _inputLock.Revoke(grantSource, out bool releasedToZero);
        if (releasedToZero)
        {
            EmitLockReleasedToZeroDecisions(decisions);
        }
    }

    private void EmitLockReleasedToZeroDecisions(List<GameEventDecision> decisions)
    {
        DiscardPendingInputIfPresent(decisions, PendingInputDiscardReason.InputLockReleased);
        decisions.Add(new ClearInputBufferDecision(ExplorationGameplayTags.InputBlockExploration));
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

    private int FindPendingQueueInsertIndex(EventEntry entry)
    {
        for (int i = 0; i < _pendingQueue.Count; i++)
        {
            EventEntry existing = _pendingQueue[i];
            if (entry.Priority > existing.Priority
                || (entry.Priority == existing.Priority && entry.InstanceId < existing.InstanceId))
            {
                return i;
            }
        }

        return _pendingQueue.Count;
    }

    private void InsertIntoPendingQueue(EventEntry entry)
        => _pendingQueue.Insert(FindPendingQueueInsertIndex(entry), entry);

    private QueueProbeResult ProbeNextValidQueuedEvent(int stopBeforeIndex = int.MaxValue)
    {
        int limit = Math.Min(_pendingQueue.Count, stopBeforeIndex);
        for (int i = 0; i < limit; i++)
        {
            if (EvaluatePreStartValidator(_pendingQueue[i].PreStartValidator))
            {
                return new QueueProbeResult(HasMatch: true, DroppedCount: i);
            }
        }

        return new QueueProbeResult(HasMatch: false, DroppedCount: limit);
    }

    private QueueProbeResult ProbePendingQueueWithOptionalInsertion(EventEntry? optionalEntry)
    {
        if (optionalEntry is null)
        {
            return ProbeNextValidQueuedEvent();
        }

        int insertIndex = FindPendingQueueInsertIndex(optionalEntry);
        int dropped = 0;

        for (int i = 0; i < insertIndex; i++)
        {
            if (EvaluatePreStartValidator(_pendingQueue[i].PreStartValidator))
            {
                return new QueueProbeResult(HasMatch: true, DroppedCount: dropped);
            }

            dropped++;
        }

        if (EvaluatePreStartValidator(optionalEntry.PreStartValidator))
        {
            return new QueueProbeResult(HasMatch: true, DroppedCount: dropped);
        }

        dropped++;

        for (int i = insertIndex; i < _pendingQueue.Count; i++)
        {
            if (EvaluatePreStartValidator(_pendingQueue[i].PreStartValidator))
            {
                return new QueueProbeResult(HasMatch: true, DroppedCount: dropped);
            }

            dropped++;
        }

        return new QueueProbeResult(HasMatch: false, DroppedCount: dropped);
    }

    private void ApplyQueueProbeDrops(int droppedCount, List<GameEventDecision> decisions)
    {
        for (int i = 0; i < droppedCount; i++)
        {
            EventEntry candidate = _pendingQueue[0];
            _pendingQueue.RemoveAt(0);
            _occupiedSources.Remove(candidate.SourceKey);
            decisions.Add(new GameEventDroppedDecision(
                candidate.InstanceId,
                candidate.EventId,
                candidate.SourceKey,
                candidate.InteractionRequestId,
                GameEventDropReason.PreStartValidationFailed,
                $"Pre-start validation failed for queued event '{candidate.EventId}'."));
        }
    }

    private readonly record struct RankedCandidate(GameEventRequest Request, int OriginalIndex);

    private readonly record struct QueueProbeResult(bool HasMatch, int DroppedCount);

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
            AllowInterrupt = request.AllowInterrupt;
            IsAtSafeInterruptPoint = request.StartsAtSafeInterruptPoint;
            InterruptFallbackPolicy = request.InterruptFallbackPolicy;
            GrantSource = grantSource;
        }

        public GameEventInstanceId InstanceId { get; }

        public string EventId { get; }

        public GameEventSourceKey SourceKey { get; }

        public int Priority { get; }

        public InteractionRequestId? InteractionRequestId { get; }

        public Func<bool>? PreStartValidator { get; }

        public bool AllowInterrupt { get; }

        public bool IsAtSafeInterruptPoint { get; set; }

        public bool IsInCommitWindow { get; private set; }

        public GameEventCommitWindowReason? CommitWindowReason { get; private set; }

        public GameEventInterruptFallbackPolicy InterruptFallbackPolicy { get; }

        public GrantSource GrantSource { get; }

        public void EnterCommitWindow(GameEventCommitWindowReason reason)
        {
            IsInCommitWindow = true;
            CommitWindowReason = reason;
            IsAtSafeInterruptPoint = false;
        }

        public ActiveGameEventSnapshot ToActiveSnapshot(bool isInterruptPending)
            => new(
                InstanceId,
                EventId,
                SourceKey,
                Priority,
                InteractionRequestId,
                GrantSource,
                AllowInterrupt,
                IsAtSafeInterruptPoint,
                IsInCommitWindow,
                CommitWindowReason,
                isInterruptPending);

        public PendingInterruptSnapshot ToPendingInterruptSnapshot()
            => new(
                InstanceId,
                EventId,
                SourceKey,
                Priority,
                InteractionRequestId,
                InterruptFallbackPolicy);

        public QueuedGameEventSnapshot ToQueuedSnapshot()
            => new(InstanceId, EventId, SourceKey, Priority, InteractionRequestId);
    }
}