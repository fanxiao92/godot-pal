using Pal.Gameplay.GAS;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Exploration.Orchestration;
using Xunit;

namespace Pal.Rpg.Tests.Exploration.Orchestration;

public sealed class GameEventOrchestratorInterruptAndHandoffTests
{
    [Fact]
    public void ThreeConditionSeparation_HigherPriorityWithoutRequestInterrupt_OnlyEnqueuesAtFrontWithoutInterrupting()
    {
        var orchestrator = new GameEventOrchestrator();

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.villager",
            sourceKey: new GameEventSourceKey("npc.villager"),
            priority: 1,
            allowInterrupt: true,
            startsAtSafeInterruptPoint: true));

        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);

        GameEventSubmissionResult lowQueued = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.shopkeeper",
            sourceKey: new GameEventSourceKey("npc.shopkeeper"),
            priority: 10));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, lowQueued.Outcome);

        GameEventSubmissionResult highNoInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.urgent_no_interrupt",
            sourceKey: new GameEventSourceKey("zone.urgent_no_interrupt"),
            priority: 100,
            interactionRequestId: new InteractionRequestId(101),
            requestInterrupt: false));

        Assert.Equal(GameEventSubmissionOutcome.Enqueued, highNoInterrupt.Outcome);
        Assert.True(highNoInterrupt.IsAccepted);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.False(orchestrator.HasPendingInterrupt);

        IReadOnlyList<QueuedGameEventSnapshot> pending = orchestrator.GetPendingEvents();
        Assert.Equal(2, pending.Count);
        Assert.Equal("story.urgent_no_interrupt", pending[0].EventId);
        Assert.Equal(new InteractionRequestId(101), pending[0].InteractionRequestId);
        Assert.Equal("talk.shopkeeper", pending[1].EventId);
    }

    [Theory]
    [InlineData(GameEventInterruptFallbackPolicy.Enqueue)]
    [InlineData(GameEventInterruptFallbackPolicy.Reject)]
    public void ThreeConditionSeparation_RequestInterruptAgainstNonInterruptibleActive_AppliesFallbackPolicyAndReturnsInteractionRequestId(
        GameEventInterruptFallbackPolicy fallbackPolicy)
    {
        var orchestrator = new GameEventOrchestrator();

        // Even if startsAtSafeInterruptPoint is true, AllowInterrupt == false blocks interruption.
        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "boss.entrance",
            sourceKey: new GameEventSourceKey("zone.boss_entrance"),
            priority: 10,
            allowInterrupt: false,
            startsAtSafeInterruptPoint: true));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);

        var requestId = new InteractionRequestId(205);
        var incomingSource = new GameEventSourceKey("zone.side_alert");
        GameEventSubmissionResult incoming = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.side_alert",
            sourceKey: incomingSource,
            priority: 99,
            interactionRequestId: requestId,
            requestInterrupt: true,
            interruptFallbackPolicy: fallbackPolicy));

        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Equal(requestId, incoming.InteractionRequestId);

        if (fallbackPolicy == GameEventInterruptFallbackPolicy.Enqueue)
        {
            Assert.Equal(GameEventSubmissionOutcome.Enqueued, incoming.Outcome);
            Assert.True(incoming.IsAccepted);
            Assert.Equal(GameEventRejectionReason.None, incoming.RejectionReason);
            GameEventEnqueuedDecision enqueued = Assert.IsType<GameEventEnqueuedDecision>(Assert.Single(incoming.Decisions));
            Assert.Equal(requestId, enqueued.InteractionRequestId);
            QueuedGameEventSnapshot queued = Assert.Single(orchestrator.GetPendingEvents());
            Assert.Equal("story.side_alert", queued.EventId);
            Assert.Equal(requestId, queued.InteractionRequestId);
        }
        else
        {
            Assert.Equal(GameEventSubmissionOutcome.Rejected, incoming.Outcome);
            Assert.False(incoming.IsAccepted);
            Assert.Equal(GameEventRejectionReason.ActiveEventNotInterruptible, incoming.RejectionReason);
            GameEventRejectedDecision rejected = Assert.IsType<GameEventRejectedDecision>(Assert.Single(incoming.Decisions));
            Assert.Equal(requestId, rejected.InteractionRequestId);
            Assert.Equal(GameEventRejectionReason.ActiveEventNotInterruptible, rejected.Reason);
            Assert.Empty(orchestrator.GetPendingEvents());

            // Rejected event does not occupy its source key.
            GameEventSubmissionResult retryAsEnqueue = orchestrator.SubmitEvent(new GameEventRequest(
                eventId: "story.side_alert",
                sourceKey: incomingSource,
                priority: 99,
                requestInterrupt: false));
            Assert.Equal(GameEventSubmissionOutcome.Enqueued, retryAsEnqueue.Outcome);
        }
    }

    [Fact]
    public void RequestValidation_InvalidInterruptFallbackPolicy_FailsClosed()
    {
        var orchestrator = new GameEventOrchestrator();
        var requestId = new InteractionRequestId(299);

        GameEventSubmissionResult result = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.invalid_policy",
            sourceKey: new GameEventSourceKey("src.invalid_policy"),
            interactionRequestId: requestId,
            requestInterrupt: true,
            interruptFallbackPolicy: (GameEventInterruptFallbackPolicy)999));

        Assert.Equal(GameEventSubmissionOutcome.Rejected, result.Outcome);
        Assert.Equal(GameEventRejectionReason.InvalidInterruptFallbackPolicy, result.RejectionReason);
        Assert.Equal(requestId, result.InteractionRequestId);
        Assert.False(orchestrator.IsExplorationInputLocked);
    }

    [Fact]
    public void SafeInterrupt_WhenActiveEventAlreadyAtSafeInterruptPoint_FinalizesImmediatelyWithoutLockGap()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        bool uncommittedKeyConsumed = false;
        var npcSource = new GameEventSourceKey("npc.chatty_villager");
        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.chatty_villager",
            sourceKey: npcSource,
            priority: 10,
            interactionRequestId: new InteractionRequestId(301),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: true));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);
        Assert.True(orchestrator.ActiveEvent?.AllowInterrupt);
        Assert.True(orchestrator.ActiveEvent?.IsAtSafeInterruptPoint);

        var urgentRequestId = new InteractionRequestId(302);
        GameEventSubmissionResult urgent = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.emergency_alarm",
            sourceKey: new GameEventSourceKey("zone.emergency_alarm"),
            priority: 5, // Lower priority than A, proves RequestInterrupt is decoupled from priority.
            interactionRequestId: urgentRequestId,
            requestInterrupt: true));

        Assert.Equal(GameEventSubmissionOutcome.Started, urgent.Outcome);
        Assert.True(urgent.IsAccepted);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Equal(urgent.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal("story.emergency_alarm", orchestrator.ActiveEvent?.EventId);
        Assert.False(uncommittedKeyConsumed);

        Assert.Equal(3, urgent.Decisions.Count);
        GameEventInterruptRequestedDecision requested = Assert.IsType<GameEventInterruptRequestedDecision>(urgent.Decisions[0]);
        Assert.Equal(active.InstanceId, requested.TargetInstanceId);
        Assert.Equal(urgent.InstanceId, requested.InterruptingInstanceId);
        Assert.Equal(urgentRequestId, requested.InterruptingInteractionRequestId);
        Assert.True(requested.CanFinalizeImmediately);

        GameEventInterruptedDecision interrupted = Assert.IsType<GameEventInterruptedDecision>(urgent.Decisions[1]);
        Assert.Equal(active.InstanceId, interrupted.InstanceId);
        Assert.Equal("talk.chatty_villager", interrupted.EventId);
        Assert.Equal(npcSource, interrupted.SourceKey);
        Assert.Equal(new InteractionRequestId(301), interrupted.InteractionRequestId);
        Assert.Equal(urgent.InstanceId, interrupted.InterruptedByInstanceId);
        Assert.Equal("story.emergency_alarm", interrupted.InterruptedByEventId);

        GameEventStartedDecision started = Assert.IsType<GameEventStartedDecision>(urgent.Decisions[2]);
        Assert.Equal(urgent.InstanceId, started.InstanceId);
        Assert.Equal("story.emergency_alarm", started.EventId);
        Assert.Equal(urgentRequestId, started.InteractionRequestId);

        // Lock transitioned 0->1 (A start), 1->2 (B grant), 2->1 (A revoke): never dropped to 0.
        Assert.Equal([1, 2, 1], observedLockCounts);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        // Interrupted event A released its source key and can be re-triggered later from scratch.
        Assert.True(orchestrator.CompleteActiveEvent(urgent.InstanceId).IsSuccess);
        GameEventSubmissionResult restartedVillager = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.chatty_villager",
            sourceKey: npcSource,
            priority: 10,
            allowInterrupt: true));
        Assert.Equal(GameEventSubmissionOutcome.Started, restartedVillager.Outcome);
    }

    [Fact]
    public void SafeInterrupt_WhenActiveEventMidAction_EntersInterruptPendingAndSwitchesAtNextSafePointWithoutLockGap()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        bool doorUnlocked = false; // Uncommitted state of A remains false when safely interrupted.
        var villagerSource = new GameEventSourceKey("npc.villager_turn");
        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.villager_turn",
            sourceKey: villagerSource,
            priority: 10,
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);

        var urgentSource = new GameEventSourceKey("zone.main_story_alert");
        var urgentRequestId = new InteractionRequestId(401);
        GameEventSubmissionResult interruptSubmit = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.main_alert",
            sourceKey: urgentSource,
            priority: 50,
            interactionRequestId: urgentRequestId,
            requestInterrupt: true));

        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, interruptSubmit.Outcome);
        Assert.True(interruptSubmit.IsAccepted);
        Assert.True(interruptSubmit.InstanceId.IsValid);
        Assert.Equal(GameEventOrchestratorPhase.InterruptPending, orchestrator.Phase);
        Assert.True(orchestrator.HasPendingInterrupt);
        Assert.True(orchestrator.ActiveEvent?.IsInterruptPending);
        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);

        PendingInterruptSnapshot? pendingInterrupt = orchestrator.PendingInterrupt;
        Assert.NotNull(pendingInterrupt);
        Assert.Equal(interruptSubmit.InstanceId, pendingInterrupt.InstanceId);
        Assert.Equal("story.main_alert", pendingInterrupt.EventId);
        Assert.Equal(urgentSource, pendingInterrupt.SourceKey);
        Assert.Equal(urgentRequestId, pendingInterrupt.InteractionRequestId);

        GameEventInterruptRequestedDecision requested = Assert.IsType<GameEventInterruptRequestedDecision>(
            Assert.Single(interruptSubmit.Decisions));
        Assert.False(requested.CanFinalizeImmediately);
        Assert.Equal(active.InstanceId, requested.TargetInstanceId);
        Assert.Equal(interruptSubmit.InstanceId, requested.InterruptingInstanceId);

        // Duplicate submission of pending interrupting event is deduplicated.
        GameEventSubmissionResult duplicate = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.main_alert",
            sourceKey: urgentSource,
            requestInterrupt: true));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, duplicate.Outcome);
        Assert.Equal(GameEventRejectionReason.Deduplicated, duplicate.RejectionReason);

        // Another interrupting event while InterruptPending obeys its own fallback policy.
        GameEventSubmissionResult secondReject = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.second_reject",
            sourceKey: new GameEventSourceKey("zone.second_reject"),
            interactionRequestId: new InteractionRequestId(402),
            requestInterrupt: true,
            interruptFallbackPolicy: GameEventInterruptFallbackPolicy.Reject));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, secondReject.Outcome);
        Assert.Equal(GameEventRejectionReason.InterruptAlreadyPending, secondReject.RejectionReason);
        Assert.Equal(new InteractionRequestId(402), secondReject.InteractionRequestId);

        GameEventSubmissionResult secondEnqueue = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.second_enqueue",
            sourceKey: new GameEventSourceKey("zone.second_enqueue"),
            interactionRequestId: new InteractionRequestId(403),
            requestInterrupt: true,
            interruptFallbackPolicy: GameEventInterruptFallbackPolicy.Enqueue));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, secondEnqueue.Outcome);

        // Event A finishes its half-second turn animation and reaches next safe interrupt point.
        GameEventOrchestratorStepResult safeExit = orchestrator.CompleteActiveEventInterrupted(active.InstanceId);
        Assert.True(safeExit.IsSuccess);
        Assert.False(safeExit.ClearedInputBuffer);
        Assert.False(doorUnlocked);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Null(orchestrator.PendingInterrupt);
        Assert.Equal(interruptSubmit.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal("story.main_alert", orchestrator.ActiveEvent?.EventId);

        Assert.Equal(2, safeExit.Decisions.Count);
        GameEventInterruptedDecision interrupted = Assert.IsType<GameEventInterruptedDecision>(safeExit.Decisions[0]);
        Assert.Equal(active.InstanceId, interrupted.InstanceId);
        Assert.Equal(interruptSubmit.InstanceId, interrupted.InterruptedByInstanceId);

        GameEventStartedDecision started = Assert.IsType<GameEventStartedDecision>(safeExit.Decisions[1]);
        Assert.Equal(interruptSubmit.InstanceId, started.InstanceId);
        Assert.Equal(urgentRequestId, started.InteractionRequestId);

        // Lock stayed continuously held: 1 (A) -> 2 (B granted) -> 1 (A revoked).
        Assert.Equal([1, 2, 1], observedLockCounts);
        Assert.True(orchestrator.IsExplorationInputLocked);
    }

    [Fact]
    public void SafeInterrupt_SetSafeInterruptPointTrueDuringInterruptPending_FinalizesHandoffAutomatically()
    {
        var orchestrator = new GameEventOrchestrator();

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.npc",
            sourceKey: new GameEventSourceKey("npc.1"),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: true));
        Assert.True(orchestrator.ActiveEvent?.IsAtSafeInterruptPoint);

        // Leave safe point during animation.
        GameEventOrchestratorStepResult leftSafe = orchestrator.SetActiveEventSafeInterruptPoint(false, active.InstanceId);
        Assert.True(leftSafe.IsSuccess);
        Assert.Empty(leftSafe.Decisions);
        Assert.False(orchestrator.ActiveEvent?.IsAtSafeInterruptPoint);

        // Interrupt arrives while mid-action.
        GameEventSubmissionResult interrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.interrupt",
            sourceKey: new GameEventSourceKey("story.1"),
            requestInterrupt: true));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, interrupt.Outcome);

        // Re-entering safe interrupt point immediately finalizes the pending interrupt.
        GameEventOrchestratorStepResult reachedSafe = orchestrator.SetActiveEventSafeInterruptPoint(true, active.InstanceId);
        Assert.True(reachedSafe.IsSuccess);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.Equal(interrupt.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(2, reachedSafe.Decisions.Count);
        Assert.IsType<GameEventInterruptedDecision>(reachedSafe.Decisions[0]);
        Assert.IsType<GameEventStartedDecision>(reachedSafe.Decisions[1]);
    }

    [Fact]
    public void SafeInterrupt_PreStartValidatorGuard_RejectsInvalidBeforeInterruptingAndDropsExpiredPendingInterrupt()
    {
        var orchestrator = new GameEventOrchestrator();

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.npc",
            sourceKey: new GameEventSourceKey("npc.1"),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));

        // Invalid interrupting event never disturbs active event A.
        GameEventSubmissionResult invalidInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.invalid",
            sourceKey: new GameEventSourceKey("story.invalid"),
            interactionRequestId: new InteractionRequestId(450),
            preStartValidator: () => false,
            requestInterrupt: true));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, invalidInterrupt.Outcome);
        Assert.Equal(GameEventRejectionReason.PreStartValidationFailed, invalidInterrupt.RejectionReason);
        Assert.Equal(new InteractionRequestId(450), invalidInterrupt.InteractionRequestId);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.False(orchestrator.HasPendingInterrupt);

        // Valid interrupting event enters InterruptPending, then becomes invalid before safe point is reached.
        bool stillValid = true;
        GameEventSubmissionResult expiringInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.expiring",
            sourceKey: new GameEventSourceKey("story.expiring"),
            interactionRequestId: new InteractionRequestId(451),
            preStartValidator: () => stillValid,
            requestInterrupt: true));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, expiringInterrupt.Outcome);

        stillValid = false;

        GameEventOrchestratorStepResult safeExit = orchestrator.CompleteActiveEventInterrupted(active.InstanceId);
        Assert.True(safeExit.IsSuccess);
        Assert.True(safeExit.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
        Assert.False(orchestrator.IsExplorationInputLocked);

        Assert.Equal(3, safeExit.Decisions.Count);
        Assert.IsType<GameEventInterruptedDecision>(safeExit.Decisions[0]);
        GameEventDroppedDecision dropped = Assert.IsType<GameEventDroppedDecision>(safeExit.Decisions[1]);
        Assert.Equal(expiringInterrupt.InstanceId, dropped.InstanceId);
        Assert.Equal(new InteractionRequestId(451), dropped.InteractionRequestId);
        Assert.Equal(GameEventDropReason.PreStartValidationFailed, dropped.Reason);
        Assert.IsType<ClearInputBufferDecision>(safeExit.Decisions[2]);
    }

    [Fact]
    public void SafeInterruptCommands_FailClosedOnInvalidStateOrInstanceMismatch()
    {
        var orchestrator = new GameEventOrchestrator();

        GameEventOrchestratorStepResult noActiveSet = orchestrator.SetActiveEventSafeInterruptPoint(true);
        Assert.True(noActiveSet.IsFailure);
        Assert.Equal(GameEventOrchestratorError.NoActiveEvent, noActiveSet.Error);

        GameEventOrchestratorStepResult noActiveComplete = orchestrator.CompleteActiveEventInterrupted();
        Assert.True(noActiveComplete.IsFailure);
        Assert.Equal(GameEventOrchestratorError.NoActiveEvent, noActiveComplete.Error);

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.npc",
            sourceKey: new GameEventSourceKey("npc.1"),
            allowInterrupt: true));

        GameEventOrchestratorStepResult noPending = orchestrator.CompleteActiveEventInterrupted(active.InstanceId);
        Assert.True(noPending.IsFailure);
        Assert.Equal(GameEventOrchestratorError.NoPendingInterrupt, noPending.Error);

        GameEventOrchestratorStepResult mismatch = orchestrator.SetActiveEventSafeInterruptPoint(
            true,
            new GameEventInstanceId(active.InstanceId.Value + 99));
        Assert.True(mismatch.IsFailure);
        Assert.Equal(GameEventOrchestratorError.ActiveEventMismatch, mismatch.Error);
    }

    [Theory]
    [InlineData(GameEventCommitWindowReason.StateCommit)]
    [InlineData(GameEventCommitWindowReason.CutsceneSkipFinalization)]
    public void CommitWindow_BlocksInterruptionAndNeverRollsBack_ForStateCommitAndCutsceneSkip(
        GameEventCommitWindowReason commitReason)
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "cutscene.temple_unlock",
            sourceKey: new GameEventSourceKey("zone.temple_unlock"),
            priority: 10,
            allowInterrupt: true,
            startsAtSafeInterruptPoint: true));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);

        GameEventOrchestratorStepResult entered = orchestrator.EnterCommitWindow(commitReason, active.InstanceId);
        Assert.True(entered.IsSuccess);
        GameEventCommitWindowEnteredDecision enteredDecision = Assert.IsType<GameEventCommitWindowEnteredDecision>(
            Assert.Single(entered.Decisions));
        Assert.Equal(active.InstanceId, enteredDecision.InstanceId);
        Assert.Equal(commitReason, enteredDecision.Reason);

        Assert.True(orchestrator.ActiveEvent?.IsInCommitWindow);
        Assert.Equal(commitReason, orchestrator.ActiveEvent?.CommitWindowReason);
        Assert.False(orchestrator.ActiveEvent?.IsAtSafeInterruptPoint);

        // Cannot re-open a safe interrupt point once inside the commit window.
        GameEventOrchestratorStepResult reopenSafe = orchestrator.SetActiveEventSafeInterruptPoint(true, active.InstanceId);
        Assert.True(reopenSafe.IsFailure);
        Assert.Equal(GameEventOrchestratorError.ActiveEventInCommitWindow, reopenSafe.Error);

        // Entering commit window again is idempotent and never reverts commit state.
        GameEventOrchestratorStepResult enteredAgain = orchestrator.EnterCommitWindow(commitReason, active.InstanceId);
        Assert.True(enteredAgain.IsSuccess);
        Assert.Empty(enteredAgain.Decisions);
        Assert.True(orchestrator.ActiveEvent?.IsInCommitWindow);

        // Simulate committed state mutation (key deducted / actors placed at skip end state).
        bool stateCommitted = true;

        GameEventSubmissionResult rejectInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "alert.reject",
            sourceKey: new GameEventSourceKey("zone.alert_reject"),
            interactionRequestId: new InteractionRequestId(501),
            requestInterrupt: true,
            interruptFallbackPolicy: GameEventInterruptFallbackPolicy.Reject));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, rejectInterrupt.Outcome);
        Assert.Equal(GameEventRejectionReason.ActiveEventInCommitWindow, rejectInterrupt.RejectionReason);
        Assert.Equal(new InteractionRequestId(501), rejectInterrupt.InteractionRequestId);

        GameEventSubmissionResult enqueueInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.after_commit",
            sourceKey: new GameEventSourceKey("zone.after_commit"),
            interactionRequestId: new InteractionRequestId(502),
            requestInterrupt: true,
            interruptFallbackPolicy: GameEventInterruptFallbackPolicy.Enqueue));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, enqueueInterrupt.Outcome);
        Assert.Equal(new InteractionRequestId(502), enqueueInterrupt.InteractionRequestId);

        // Active event completes with committed state intact, then seamlessly hands off to enqueued event.
        GameEventOrchestratorStepResult completed = orchestrator.CompleteActiveEvent(active.InstanceId);
        Assert.True(completed.IsSuccess);
        Assert.True(stateCommitted);
        Assert.False(completed.ClearedInputBuffer);
        Assert.Equal(enqueueInterrupt.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.DoesNotContain(0, observedLockCounts);
    }

    [Theory]
    [InlineData(GameEventInterruptFallbackPolicy.Enqueue)]
    [InlineData(GameEventInterruptFallbackPolicy.Reject)]
    public void CommitWindowRace_EnteringCommitWindowDuringInterruptPending_CancelsPendingInterruptAndFallsBack(
        GameEventInterruptFallbackPolicy fallbackPolicy)
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "quest.chest_sequence",
            sourceKey: new GameEventSourceKey("chest.1"),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));

        var interruptingSource = new GameEventSourceKey("zone.interrupting");
        var interruptingRequestId = new InteractionRequestId(510);
        GameEventSubmissionResult pending = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.interrupting",
            sourceKey: interruptingSource,
            priority: 40,
            interactionRequestId: interruptingRequestId,
            requestInterrupt: true,
            interruptFallbackPolicy: fallbackPolicy));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, pending.Outcome);
        Assert.Equal(GameEventOrchestratorPhase.InterruptPending, orchestrator.Phase);

        // Active event reaches its commit window (e.g. chest reward granted) before hitting a safe interrupt point.
        GameEventOrchestratorStepResult commitStep = orchestrator.EnterCommitWindow(
            GameEventCommitWindowReason.StateCommit,
            active.InstanceId);

        Assert.True(commitStep.IsSuccess);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Null(orchestrator.PendingInterrupt);
        Assert.True(orchestrator.ActiveEvent?.IsInCommitWindow);
        Assert.False(orchestrator.ActiveEvent?.IsInterruptPending);

        Assert.Equal(3, commitStep.Decisions.Count);
        Assert.IsType<GameEventCommitWindowEnteredDecision>(commitStep.Decisions[0]);
        GameEventInterruptCancelledDecision cancelled = Assert.IsType<GameEventInterruptCancelledDecision>(commitStep.Decisions[1]);
        Assert.Equal(active.InstanceId, cancelled.TargetInstanceId);
        Assert.Equal(pending.InstanceId, cancelled.InterruptingInstanceId);
        Assert.Equal(interruptingRequestId, cancelled.InterruptingInteractionRequestId);
        Assert.Equal(GameEventInterruptCancelReason.ActiveEventEnteredCommitWindow, cancelled.Reason);

        if (fallbackPolicy == GameEventInterruptFallbackPolicy.Enqueue)
        {
            GameEventEnqueuedDecision enqueued = Assert.IsType<GameEventEnqueuedDecision>(commitStep.Decisions[2]);
            Assert.Equal(pending.InstanceId, enqueued.InstanceId);
            Assert.Equal(interruptingRequestId, enqueued.InteractionRequestId);

            GameEventOrchestratorStepResult done = orchestrator.CompleteActiveEvent(active.InstanceId);
            Assert.True(done.IsSuccess);
            Assert.False(done.ClearedInputBuffer);
            Assert.Equal(pending.InstanceId, orchestrator.ActiveEvent?.InstanceId);
            Assert.DoesNotContain(0, observedLockCounts);
        }
        else
        {
            GameEventRejectedDecision rejected = Assert.IsType<GameEventRejectedDecision>(commitStep.Decisions[2]);
            Assert.Equal("story.interrupting", rejected.EventId);
            Assert.Equal(interruptingSource, rejected.SourceKey);
            Assert.Equal(interruptingRequestId, rejected.InteractionRequestId);
            Assert.Equal(GameEventRejectionReason.ActiveEventInCommitWindow, rejected.Reason);
            Assert.Empty(orchestrator.GetPendingEvents());

            GameEventOrchestratorStepResult done = orchestrator.CompleteActiveEvent(active.InstanceId);
            Assert.True(done.IsSuccess);
            Assert.True(done.ClearedInputBuffer);
            Assert.False(orchestrator.IsExplorationInputLocked);
        }
    }

    [Theory]
    [InlineData(GameEventInterruptFallbackPolicy.Enqueue)]
    [InlineData(GameEventInterruptFallbackPolicy.Reject)]
    public void CompleteActiveEventRace_NaturalCompletionDuringInterruptPending_ResolvesPendingInterruptGracefully(
        GameEventInterruptFallbackPolicy fallbackPolicy)
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.short_greeting",
            sourceKey: new GameEventSourceKey("npc.short"),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));

        var interruptingRequestId = new InteractionRequestId(520);
        GameEventSubmissionResult pending = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.alert",
            sourceKey: new GameEventSourceKey("zone.alert"),
            priority: 30,
            interactionRequestId: interruptingRequestId,
            requestInterrupt: true,
            interruptFallbackPolicy: fallbackPolicy));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, pending.Outcome);

        // Active event finishes naturally before receiving/processing the interrupt.
        GameEventOrchestratorStepResult completed = orchestrator.CompleteActiveEvent(active.InstanceId);
        Assert.True(completed.IsSuccess);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Null(orchestrator.PendingInterrupt);

        Assert.IsType<GameEventCompletedDecision>(completed.Decisions[0]);
        GameEventInterruptCancelledDecision cancelled = Assert.IsType<GameEventInterruptCancelledDecision>(completed.Decisions[1]);
        Assert.Equal(GameEventInterruptCancelReason.ActiveEventCompleted, cancelled.Reason);
        Assert.Equal(interruptingRequestId, cancelled.InterruptingInteractionRequestId);

        if (fallbackPolicy == GameEventInterruptFallbackPolicy.Enqueue)
        {
            Assert.False(completed.ClearedInputBuffer);
            Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
            Assert.Equal(pending.InstanceId, orchestrator.ActiveEvent?.InstanceId);
            Assert.IsType<GameEventEnqueuedDecision>(completed.Decisions[2]);
            Assert.IsType<GameEventStartedDecision>(completed.Decisions[3]);
            Assert.DoesNotContain(0, observedLockCounts);
        }
        else
        {
            Assert.True(completed.ClearedInputBuffer);
            Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
            GameEventRejectedDecision rejected = Assert.IsType<GameEventRejectedDecision>(completed.Decisions[2]);
            Assert.Equal(GameEventRejectionReason.ActiveEventCompletedBeforeInterrupt, rejected.Reason);
            Assert.Equal(interruptingRequestId, rejected.InteractionRequestId);
            Assert.IsType<ClearInputBufferDecision>(completed.Decisions[3]);
        }
    }

    [Fact]
    public void EnterCommitWindow_FailClosedOnInvalidStateOrReason()
    {
        var orchestrator = new GameEventOrchestrator();

        GameEventOrchestratorStepResult noActive = orchestrator.EnterCommitWindow();
        Assert.True(noActive.IsFailure);
        Assert.Equal(GameEventOrchestratorError.NoActiveEvent, noActive.Error);

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.active",
            sourceKey: new GameEventSourceKey("src.active"),
            allowInterrupt: true));

        GameEventOrchestratorStepResult invalidReason = orchestrator.EnterCommitWindow(
            (GameEventCommitWindowReason)99,
            active.InstanceId);
        Assert.True(invalidReason.IsFailure);
        Assert.Equal(GameEventOrchestratorError.InvalidCommitWindowReason, invalidReason.Error);
        Assert.False(orchestrator.ActiveEvent?.IsInCommitWindow);

        GameEventOrchestratorStepResult mismatch = orchestrator.EnterCommitWindow(
            GameEventCommitWindowReason.StateCommit,
            new GameEventInstanceId(active.InstanceId.Value + 1));
        Assert.True(mismatch.IsFailure);
        Assert.Equal(GameEventOrchestratorError.ActiveEventMismatch, mismatch.Error);
        Assert.False(orchestrator.ActiveEvent?.IsInCommitWindow);
    }

    [Fact]
    public void ExternalHandoff_PreBattleAToFakeBattleToPostBattleBCD_MaintainsContinuousInputLockWithZeroGap()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        // 1. Pre-battle cutscene A starts.
        GameEventSubmissionResult preBattleA = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.boss_pre_battle",
            sourceKey: new GameEventSourceKey("zone.boss_room"),
            priority: 20,
            interactionRequestId: new InteractionRequestId(601)));
        Assert.Equal(GameEventSubmissionOutcome.Started, preBattleA.Outcome);
        Assert.True(orchestrator.IsExplorationInputLocked);

        // 2. Atomic handoff from A -> fake battle (grant battle before revoking A).
        var battleSource = new GrantSource("battle:boss_01", ExplorationInputLockSourceCategories.Battle);
        GameEventOrchestratorStepResult handoff = orchestrator.HandoffActiveEventToExternal(battleSource, preBattleA.InstanceId);

        Assert.True(handoff.IsSuccess);
        Assert.False(handoff.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.True(orchestrator.HasActiveExternalScopes);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        ActiveExternalScopeSnapshot activeScope = Assert.Single(orchestrator.GetActiveExternalScopes());
        Assert.Equal(battleSource, activeScope.Source);
        Assert.Equal(ExternalScopeKind.EventHandoff, activeScope.Kind);

        Assert.Equal(2, handoff.Decisions.Count);
        GameEventHandedOffToExternalDecision handoffDecision = Assert.IsType<GameEventHandedOffToExternalDecision>(handoff.Decisions[0]);
        Assert.Equal(preBattleA.InstanceId, handoffDecision.InstanceId);
        Assert.Equal("story.boss_pre_battle", handoffDecision.EventId);
        Assert.Equal(new InteractionRequestId(601), handoffDecision.InteractionRequestId);
        Assert.Equal(battleSource, handoffDecision.ExternalSource);

        ExternalScopeEnteredDecision scopeEntered = Assert.IsType<ExternalScopeEnteredDecision>(handoff.Decisions[1]);
        Assert.Equal(battleSource, scopeEntered.ExternalSource);
        Assert.Equal(ExternalScopeKind.EventHandoff, scopeEntered.Kind);

        // Pending input pressed during battle is immediately discarded because lock is held.
        GameEventOrchestratorStepResult midBattleInput = orchestrator.StagePendingInput(PendingExplorationInput.Menu());
        Assert.True(midBattleInput.IsSuccess);
        Assert.IsType<PendingInputDiscardedDecision>(Assert.Single(midBattleInput.Decisions));

        // 3. Battle ends with candidate follow-ups B (defeat - invalid), C (victory - starts), D (epilogue - enqueues).
        bool playerWon = true;
        GameEventRequest candidateBDefeat = new(
            eventId: "story.boss_defeat",
            sourceKey: new GameEventSourceKey("story.boss_defeat"),
            priority: 30,
            interactionRequestId: new InteractionRequestId(602),
            preStartValidator: () => !playerWon);
        GameEventRequest candidateCVictory = new(
            eventId: "story.boss_victory",
            sourceKey: new GameEventSourceKey("story.boss_victory"),
            priority: 30,
            interactionRequestId: new InteractionRequestId(603),
            preStartValidator: () => playerWon);
        GameEventRequest candidateDEpilogue = new(
            eventId: "story.boss_epilogue",
            sourceKey: new GameEventSourceKey("story.boss_epilogue"),
            priority: 20,
            interactionRequestId: new InteractionRequestId(604),
            preStartValidator: () => playerWon);

        GameEventOrchestratorStepResult battleComplete = orchestrator.CompleteExternalScope(
            battleSource,
            [candidateBDefeat, candidateCVictory, candidateDEpilogue]);

        Assert.True(battleComplete.IsSuccess);
        Assert.False(battleComplete.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.False(orchestrator.HasActiveExternalScopes);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        Assert.Equal("story.boss_victory", orchestrator.ActiveEvent?.EventId);
        Assert.Equal(1, orchestrator.PendingEventCount);

        Assert.Equal(4, battleComplete.Decisions.Count);
        GameEventRejectedDecision rejectedB = Assert.IsType<GameEventRejectedDecision>(battleComplete.Decisions[0]);
        Assert.Equal("story.boss_defeat", rejectedB.EventId);
        Assert.Equal(new InteractionRequestId(602), rejectedB.InteractionRequestId);
        Assert.Equal(GameEventRejectionReason.PreStartValidationFailed, rejectedB.Reason);

        GameEventStartedDecision startedC = Assert.IsType<GameEventStartedDecision>(battleComplete.Decisions[1]);
        Assert.Equal("story.boss_victory", startedC.EventId);
        Assert.Equal(new InteractionRequestId(603), startedC.InteractionRequestId);

        GameEventEnqueuedDecision enqueuedD = Assert.IsType<GameEventEnqueuedDecision>(battleComplete.Decisions[2]);
        Assert.Equal("story.boss_epilogue", enqueuedD.EventId);
        Assert.Equal(new InteractionRequestId(604), enqueuedD.InteractionRequestId);

        ExternalScopeCompletedDecision scopeCompleted = Assert.IsType<ExternalScopeCompletedDecision>(battleComplete.Decisions[3]);
        Assert.Equal(battleSource, scopeCompleted.ExternalSource);
        Assert.Equal(ExternalScopeKind.EventHandoff, scopeCompleted.Kind);

        // 4. Victory C completes -> Epilogue D starts without lock gap.
        GameEventOrchestratorStepResult completeC = orchestrator.CompleteActiveEvent(startedC.InstanceId);
        Assert.True(completeC.IsSuccess);
        Assert.False(completeC.ClearedInputBuffer);
        Assert.Equal("story.boss_epilogue", orchestrator.ActiveEvent?.EventId);

        // 5. Epilogue D completes -> lock finally drops to 0 and clears input buffer.
        GameEventOrchestratorStepResult completeD = orchestrator.CompleteActiveEvent(enqueuedD.InstanceId);
        Assert.True(completeD.IsSuccess);
        Assert.True(completeD.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(0, orchestrator.ExplorationInputLockCount);
        Assert.IsType<ClearInputBufferDecision>(completeD.Decisions[1]);

        // Every single transition from A -> Battle -> C -> D held count >= 1; 0 appeared ONLY at final exit.
        Assert.Equal([1, 2, 1, 2, 1, 2, 1, 0], observedLockCounts);
    }

    [Fact]
    public void ExternalHandoff_WithoutFollowUps_AdvancesExistingQueueOrReleasesLockToZero()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.pre_battle",
            sourceKey: new GameEventSourceKey("src.pre_battle")));
        GameEventSubmissionResult queued = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.waiting_after_battle",
            sourceKey: new GameEventSourceKey("src.waiting")));

        var battleSource = new GrantSource("battle:02", ExplorationInputLockSourceCategories.Battle);
        Assert.True(orchestrator.HandoffActiveEventToExternal(battleSource, active.InstanceId).IsSuccess);
        // Queued event remains waiting during battle.
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.Equal(1, orchestrator.PendingEventCount);

        // Completing battle with no follow-ups starts queued event before revoking battle source.
        GameEventOrchestratorStepResult afterBattle = orchestrator.CompleteExternalScope(battleSource);
        Assert.True(afterBattle.IsSuccess);
        Assert.False(afterBattle.ClearedInputBuffer);
        Assert.Equal(queued.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.DoesNotContain(0, observedLockCounts);

        // Handing off again and completing with empty queue releases lock to 0 and clears input buffer.
        var transitionSource = new GrantSource("scene:02", ExplorationInputLockSourceCategories.SceneTransition);
        Assert.True(orchestrator.HandoffActiveEventToExternal(transitionSource, queued.InstanceId).IsSuccess);

        GameEventOrchestratorStepResult exitToIdle = orchestrator.CompleteExternalScope(transitionSource);
        Assert.True(exitToIdle.IsSuccess);
        Assert.True(exitToIdle.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.IsType<ExternalScopeCompletedDecision>(exitToIdle.Decisions[0]);
        Assert.IsType<ClearInputBufferDecision>(exitToIdle.Decisions[1]);
    }

    [Fact]
    public void MultipleExternalSources_StackedLocksNeverReleaseEarlyAndHoldFollowUpsUntilAllExternalScopesComplete()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        var sceneSource = new GrantSource("transition:map_a_to_b", ExplorationInputLockSourceCategories.SceneTransition);
        var loadSaveSource = new GrantSource("load:slot_1", ExplorationInputLockSourceCategories.LoadSave);

        GameEventOrchestratorStepResult enterScene = orchestrator.BeginExternalScope(sceneSource);
        Assert.True(enterScene.IsSuccess);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        GameEventOrchestratorStepResult enterLoad = orchestrator.BeginExternalScope(loadSaveSource);
        Assert.True(enterLoad.IsSuccess);
        Assert.Equal(2, orchestrator.ExplorationInputLockCount);
        Assert.Equal(2, orchestrator.GetActiveExternalScopes().Count);

        // Completing loadSave while sceneTransition is still held enqueues follow-up instead of starting it,
        // and does NOT drop lock to zero or emit ClearInputBufferDecision.
        GameEventOrchestratorStepResult finishLoad = orchestrator.CompleteExternalScope(
            loadSaveSource,
            [new GameEventRequest("story.post_transition", new GameEventSourceKey("zone.post_transition"))]);
        Assert.True(finishLoad.IsSuccess);
        Assert.False(finishLoad.ClearedInputBuffer);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.Equal(1, orchestrator.PendingEventCount);
        Assert.IsType<GameEventEnqueuedDecision>(finishLoad.Decisions[0]);
        Assert.IsType<ExternalScopeCompletedDecision>(finishLoad.Decisions[1]);

        // Completing the final external scope starts the queued follow-up before revoking sceneTransition.
        GameEventOrchestratorStepResult finishScene = orchestrator.CompleteExternalScope(sceneSource);
        Assert.True(finishScene.IsSuccess);
        Assert.False(finishScene.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.Equal("story.post_transition", orchestrator.ActiveEvent?.EventId);
        Assert.DoesNotContain(0, observedLockCounts);

        // Completing the follow-up finally drops lock to 0.
        GameEventOrchestratorStepResult finishFollowUp = orchestrator.CompleteActiveEvent();
        Assert.True(finishFollowUp.IsSuccess);
        Assert.True(finishFollowUp.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);

        // Verify stacked locks with zero events only clear buffer when the LAST source is released.
        Assert.True(orchestrator.BeginExternalScope(sceneSource).IsSuccess);
        Assert.True(orchestrator.BeginExternalScope(loadSaveSource).IsSuccess);

        GameEventOrchestratorStepResult firstRelease = orchestrator.CompleteExternalScope(sceneSource);
        Assert.True(firstRelease.IsSuccess);
        Assert.False(firstRelease.ClearedInputBuffer);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        GameEventOrchestratorStepResult secondRelease = orchestrator.CompleteExternalScope(loadSaveSource);
        Assert.True(secondRelease.IsSuccess);
        Assert.True(secondRelease.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(0, orchestrator.ExplorationInputLockCount);
    }

    [Fact]
    public void ExternalScopes_FailClosedOnInvalidDuplicateUnknownMismatchedAndNullFollowUp()
    {
        var orchestrator = new GameEventOrchestrator();
        GrantSource invalidSource = default;
        var battleSource = new GrantSource("battle:strict", ExplorationInputLockSourceCategories.Battle);

        // Invalid sources rejected fail-closed.
        Assert.Equal(GameEventOrchestratorError.InvalidExternalSource, orchestrator.BeginExternalScope(invalidSource).Error);
        Assert.Equal(GameEventOrchestratorError.InvalidExternalSource, orchestrator.CompleteExternalScope(invalidSource).Error);
        Assert.Equal(GameEventOrchestratorError.InvalidExternalSource, orchestrator.HandoffActiveEventToExternal(invalidSource).Error);

        // Handoff without active event fails closed.
        Assert.Equal(GameEventOrchestratorError.NoActiveEvent, orchestrator.HandoffActiveEventToExternal(battleSource).Error);
        Assert.False(orchestrator.IsExplorationInputLocked);

        // Duplicate external source fails closed and NEVER double-grants in GameplayTagSet.
        Assert.True(orchestrator.BeginExternalScope(battleSource).IsSuccess);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        GameEventOrchestratorStepResult duplicate = orchestrator.BeginExternalScope(battleSource);
        Assert.True(duplicate.IsFailure);
        Assert.Equal(GameEventOrchestratorError.DuplicateExternalSource, duplicate.Error);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        // Unknown / wrong-category / wrong-case sources fail closed (never silently return empty success).
        var wrongCategory = new GrantSource("battle:strict", ExplorationInputLockSourceCategories.SceneTransition);
        var wrongCase = new GrantSource("BATTLE:STRICT", ExplorationInputLockSourceCategories.Battle);
        var unknown = new GrantSource("battle:other", ExplorationInputLockSourceCategories.Battle);

        Assert.Equal(GameEventOrchestratorError.ExternalSourceNotActive, orchestrator.CompleteExternalScope(wrongCategory).Error);
        Assert.Equal(GameEventOrchestratorError.ExternalSourceNotActive, orchestrator.CompleteExternalScope(wrongCase).Error);
        Assert.Equal(GameEventOrchestratorError.ExternalSourceNotActive, orchestrator.CompleteExternalScope(unknown).Error);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        // Null element inside followUpCandidates throws before mutating state.
        Assert.Throws<ArgumentException>(() =>
            orchestrator.CompleteExternalScope(battleSource, [null!]));
        Assert.True(orchestrator.HasActiveExternalScopes);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        // Completing valid source succeeds once, then second completion fails closed.
        GameEventOrchestratorStepResult completed = orchestrator.CompleteExternalScope(battleSource);
        Assert.True(completed.IsSuccess);
        Assert.True(completed.ClearedInputBuffer);

        GameEventOrchestratorStepResult doubleComplete = orchestrator.CompleteExternalScope(battleSource);
        Assert.True(doubleComplete.IsFailure);
        Assert.Equal(GameEventOrchestratorError.ExternalSourceNotActive, doubleComplete.Error);
        Assert.False(doubleComplete.ClearedInputBuffer);

        // Handoff checks active instance mismatch and duplicate against active event's own GrantSource.
        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.check",
            sourceKey: new GameEventSourceKey("src.check")));
        Assert.Equal(
            GameEventOrchestratorError.ActiveEventMismatch,
            orchestrator.HandoffActiveEventToExternal(battleSource, new GameEventInstanceId(active.InstanceId.Value + 1)).Error);
        Assert.Equal(
            GameEventOrchestratorError.DuplicateExternalSource,
            orchestrator.HandoffActiveEventToExternal(orchestrator.ActiveEvent!.GrantSource, active.InstanceId).Error);
        Assert.True(orchestrator.HasActiveEvent);
    }

    [Theory]
    [InlineData(GameEventInterruptFallbackPolicy.Enqueue)]
    [InlineData(GameEventInterruptFallbackPolicy.Reject)]
    public void ExternalHandoff_DuringInterruptPending_ResolvesPendingInterruptByFallbackPolicy(
        GameEventInterruptFallbackPolicy fallbackPolicy)
    {
        var orchestrator = new GameEventOrchestrator();
        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.pre_battle",
            sourceKey: new GameEventSourceKey("src.pre_battle"),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));

        var interruptingRequestId = new InteractionRequestId(650);
        GameEventSubmissionResult pending = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.interrupt_candidate",
            sourceKey: new GameEventSourceKey("src.interrupt_candidate"),
            interactionRequestId: interruptingRequestId,
            requestInterrupt: true,
            interruptFallbackPolicy: fallbackPolicy));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, pending.Outcome);

        var battleSource = new GrantSource("battle:race", ExplorationInputLockSourceCategories.Battle);
        GameEventOrchestratorStepResult handoff = orchestrator.HandoffActiveEventToExternal(battleSource, active.InstanceId);

        Assert.True(handoff.IsSuccess);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);

        Assert.IsType<GameEventHandedOffToExternalDecision>(handoff.Decisions[0]);
        Assert.IsType<ExternalScopeEnteredDecision>(handoff.Decisions[1]);
        GameEventInterruptCancelledDecision cancelled = Assert.IsType<GameEventInterruptCancelledDecision>(handoff.Decisions[2]);
        Assert.Equal(GameEventInterruptCancelReason.ActiveEventHandedOffToExternal, cancelled.Reason);
        Assert.Equal(interruptingRequestId, cancelled.InterruptingInteractionRequestId);

        if (fallbackPolicy == GameEventInterruptFallbackPolicy.Enqueue)
        {
            Assert.IsType<GameEventEnqueuedDecision>(handoff.Decisions[3]);
            Assert.Equal(1, orchestrator.PendingEventCount);
        }
        else
        {
            GameEventRejectedDecision rejected = Assert.IsType<GameEventRejectedDecision>(handoff.Decisions[3]);
            Assert.Equal(GameEventRejectionReason.ActiveEventHandedOffToExternal, rejected.Reason);
            Assert.Equal(interruptingRequestId, rejected.InteractionRequestId);
            Assert.Equal(0, orchestrator.PendingEventCount);
        }
    }

    [Fact]
    public void SubmitEvent_DuringExternalScope_EnqueuesOrRejectsWithoutPreemptingExternalScope()
    {
        var orchestrator = new GameEventOrchestrator();
        var battleSource = new GrantSource("battle:active", ExplorationInputLockSourceCategories.Battle);
        Assert.True(orchestrator.BeginExternalScope(battleSource).IsSuccess);

        GameEventSubmissionResult normal = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.normal",
            sourceKey: new GameEventSourceKey("src.normal")));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, normal.Outcome);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.False(orchestrator.HasActiveEvent);

        GameEventSubmissionResult rejectInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.reject_interrupt",
            sourceKey: new GameEventSourceKey("src.reject_interrupt"),
            interactionRequestId: new InteractionRequestId(660),
            requestInterrupt: true,
            interruptFallbackPolicy: GameEventInterruptFallbackPolicy.Reject));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, rejectInterrupt.Outcome);
        Assert.Equal(GameEventRejectionReason.ExternalScopeActive, rejectInterrupt.RejectionReason);
        Assert.Equal(new InteractionRequestId(660), rejectInterrupt.InteractionRequestId);
    }

    [Fact]
    public void ResetOrchestrationState_ClearsOldEventsPendingInterruptQueueAndHandoffScopes_WhilePreservingDirectLocksAndCollectingInteractionIds()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        // Pre-load live session has active event, pending interrupt, queued events, and an active direct lock.
        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.old_active",
            sourceKey: new GameEventSourceKey("npc.old_active"),
            priority: 10,
            interactionRequestId: new InteractionRequestId(901),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);

        GameEventSubmissionResult pendingInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.old_interrupt",
            sourceKey: new GameEventSourceKey("zone.old_interrupt"),
            priority: 50,
            interactionRequestId: new InteractionRequestId(902),
            requestInterrupt: true));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, pendingInterrupt.Outcome);

        GameEventSubmissionResult queuedHigh = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "quest.old_high",
            sourceKey: new GameEventSourceKey("npc.old_high"),
            priority: 30,
            interactionRequestId: new InteractionRequestId(903)));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, queuedHigh.Outcome);

        GameEventSubmissionResult queuedNoInteraction = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "zone.old_no_interaction",
            sourceKey: new GameEventSourceKey("zone.old_no_interaction"),
            priority: 20));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, queuedNoInteraction.Outcome);

        GameEventSubmissionResult queuedLow = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "chest.old_low",
            sourceKey: new GameEventSourceKey("chest.old_low"),
            priority: 5,
            interactionRequestId: new InteractionRequestId(904)));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, queuedLow.Outcome);

        // Concurrent SceneTransition direct lock + LoadSave direct lock acquired (Step 1).
        var sceneSource = new GrantSource("transition:old_to_loaded", ExplorationInputLockSourceCategories.SceneTransition);
        var loadSaveSource = new GrantSource("load:slot_2", ExplorationInputLockSourceCategories.LoadSave);
        Assert.True(orchestrator.BeginExternalScope(sceneSource).IsSuccess);
        Assert.True(orchestrator.BeginExternalScope(loadSaveSource).IsSuccess);

        // Step 4 reset clears old event state while preserving direct locks.
        GameEventOrchestratorResetResult reset = orchestrator.ResetOrchestrationState(preserveDirectExternalScopes: true);

        Assert.False(reset.ClearedInputBuffer);
        Assert.Equal(
            [
                new InteractionRequestId(901),
                new InteractionRequestId(902),
                new InteractionRequestId(903),
                new InteractionRequestId(904),
            ],
            reset.ClearedInteractionRequestIds);
        Assert.Empty(reset.ClearedExternalSources);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Equal(0, orchestrator.PendingEventCount);
        Assert.True(orchestrator.HasActiveExternalScopes);
        Assert.Equal(2, orchestrator.GetActiveExternalScopes().Count);
        Assert.Equal(2, orchestrator.ExplorationInputLockCount);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.DoesNotContain(0, observedLockCounts);

        // Collections are truly immutable.
        Assert.False(reset.ClearedInteractionRequestIds is List<InteractionRequestId>);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<InteractionRequestId>)reset.ClearedInteractionRequestIds).Clear());
        Assert.False(orchestrator.GetActiveExternalScopes() is List<ActiveExternalScopeSnapshot>);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<ActiveExternalScopeSnapshot>)orchestrator.GetActiveExternalScopes()).Clear());

        // Releasing loadSaveSource while sceneSource remains keeps lock active (no premature buffer clear).
        GameEventOrchestratorStepResult releaseLoad = orchestrator.CompleteExternalScope(loadSaveSource);
        Assert.True(releaseLoad.IsSuccess);
        Assert.False(releaseLoad.ClearedInputBuffer);
        Assert.True(orchestrator.IsExplorationInputLocked);

        // Releasing final sceneSource drops lock to 0 and clears input buffer.
        GameEventOrchestratorStepResult releaseScene = orchestrator.CompleteExternalScope(sceneSource);
        Assert.True(releaseScene.IsSuccess);
        Assert.True(releaseScene.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
    }

    [Fact]
    public void ResetOrchestrationState_ClearsOldEventHandoffScopeAndPendingInput_AndClearsBufferIfLockReachesZero()
    {
        var orchestrator = new GameEventOrchestrator();

        // Scenario A: Old battle entered via EventHandoff is cleared during LoadSave reset while LoadSave lock stays held.
        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.pre_old_battle",
            sourceKey: new GameEventSourceKey("src.pre_old_battle")));
        var oldBattle = new GrantSource("battle:old_session", ExplorationInputLockSourceCategories.Battle);
        Assert.True(orchestrator.HandoffActiveEventToExternal(oldBattle, active.InstanceId).IsSuccess);

        var loadSave = new GrantSource("load:slot_3", ExplorationInputLockSourceCategories.LoadSave);
        Assert.True(orchestrator.BeginExternalScope(loadSave).IsSuccess);
        Assert.Equal(2, orchestrator.ExplorationInputLockCount);

        GameEventOrchestratorResetResult reset = orchestrator.ResetOrchestrationState(preserveDirectExternalScopes: true);
        Assert.False(reset.ClearedInputBuffer);
        Assert.Equal([oldBattle], reset.ClearedExternalSources);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        ActiveExternalScopeSnapshot remaining = Assert.Single(orchestrator.GetActiveExternalScopes());
        Assert.Equal(loadSave, remaining.Source);

        // Completing LoadSave drops lock to 0 with ClearInputBufferDecision.
        GameEventOrchestratorStepResult finishLoad = orchestrator.CompleteExternalScope(loadSave);
        Assert.True(finishLoad.IsSuccess);
        Assert.True(finishLoad.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);

        // Scenario B: Staged pending input + reset when idle clears pending input cleanly.
        PendingExplorationInput staged = PendingExplorationInput.Investigate("old_chest");
        Assert.True(orchestrator.StagePendingInput(staged).IsSuccess);
        GameEventOrchestratorResetResult idleReset = orchestrator.ResetOrchestrationState();
        Assert.Equal(staged, idleReset.ClearedPendingInput);
        Assert.False(orchestrator.HasPendingInput);
        Assert.False(idleReset.ClearedInputBuffer);
        PendingInputDiscardedDecision discarded = Assert.IsType<PendingInputDiscardedDecision>(Assert.Single(idleReset.Decisions));
        Assert.Equal(PendingInputDiscardReason.OrchestratorReset, discarded.Reason);

        // Scenario C: Reset with preserveDirectExternalScopes: false drops lock to 0 and emits ClearInputBufferDecision.
        Assert.True(orchestrator.BeginExternalScope(loadSave).IsSuccess);
        GameEventOrchestratorResetResult fullReset = orchestrator.ResetOrchestrationState(preserveDirectExternalScopes: false);
        Assert.True(fullReset.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal([loadSave], fullReset.ClearedExternalSources);
    }

    [Fact]
    public void CompleteExternalScope_BlocksReentrantMutationInsideFollowUpValidator()
    {
        var orchestrator = new GameEventOrchestrator();
        var battleSource = new GrantSource("battle:reentrant", ExplorationInputLockSourceCategories.Battle);
        Assert.True(orchestrator.BeginExternalScope(battleSource).IsSuccess);

        Assert.Throws<InvalidOperationException>(() =>
            orchestrator.CompleteExternalScope(
                battleSource,
                [
                    new GameEventRequest(
                        eventId: "story.reentrant",
                        sourceKey: new GameEventSourceKey("src.reentrant"),
                        preStartValidator: () =>
                        {
                            orchestrator.BeginExternalScope(new GrantSource("nested", ExplorationInputLockSourceCategories.LoadSave));
                            return true;
                        }),
                ]));

        // After exception, reentrancy flag is reset and external scope can still be completed cleanly.
        GameEventOrchestratorStepResult cleanExit = orchestrator.CompleteExternalScope(battleSource);
        Assert.True(cleanExit.IsSuccess);
        Assert.True(cleanExit.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);
    }

    [Fact]
    public void ConcurrentDirectExternalScope_WithInterruptibleActiveEvent_BlocksInterruptAndReportsExternalScopePhase()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.npc",
            sourceKey: new GameEventSourceKey("npc.talk"),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: true));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);

        var directLock = new GrantSource("transition:concurrent", ExplorationInputLockSourceCategories.SceneTransition);
        Assert.True(orchestrator.BeginExternalScope(directLock).IsSuccess);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.True(orchestrator.HasActiveEvent);
        Assert.True(orchestrator.HasActiveExternalScopes);
        Assert.Equal(2, orchestrator.ExplorationInputLockCount);

        // Interrupt with Reject fallback must fail with ExternalScopeActive rather than preempting during directLock.
        GameEventSubmissionResult rejectInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.urgent_reject",
            sourceKey: new GameEventSourceKey("zone.urgent_reject"),
            priority: 100,
            interactionRequestId: new InteractionRequestId(701),
            requestInterrupt: true,
            interruptFallbackPolicy: GameEventInterruptFallbackPolicy.Reject));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, rejectInterrupt.Outcome);
        Assert.Equal(GameEventRejectionReason.ExternalScopeActive, rejectInterrupt.RejectionReason);
        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);

        // Interrupt with Enqueue fallback must enqueue instead of starting immediately during directLock.
        GameEventSubmissionResult enqueueInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.urgent_enqueue",
            sourceKey: new GameEventSourceKey("zone.urgent_enqueue"),
            priority: 100,
            requestInterrupt: true,
            interruptFallbackPolicy: GameEventInterruptFallbackPolicy.Enqueue));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, enqueueInterrupt.Outcome);
        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(1, orchestrator.PendingEventCount);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);

        // Completing active event while directLock remains active holds queued event until directLock finishes.
        GameEventOrchestratorStepResult activeDone = orchestrator.CompleteActiveEvent(active.InstanceId);
        Assert.True(activeDone.IsSuccess);
        Assert.False(activeDone.ClearedInputBuffer);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.Equal(1, orchestrator.PendingEventCount);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        // Completing directLock advances the queued event atomically with zero lock gap.
        GameEventOrchestratorStepResult scopeDone = orchestrator.CompleteExternalScope(directLock);
        Assert.True(scopeDone.IsSuccess);
        Assert.False(scopeDone.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.Equal(enqueueInterrupt.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.DoesNotContain(0, observedLockCounts);
    }

    [Theory]
    [InlineData(GameEventInterruptFallbackPolicy.Enqueue, true)]
    [InlineData(GameEventInterruptFallbackPolicy.Reject, true)]
    [InlineData(GameEventInterruptFallbackPolicy.Enqueue, false)]
    [InlineData(GameEventInterruptFallbackPolicy.Reject, false)]
    public void ConcurrentDirectExternalScope_OverlaidDuringInterruptPending_NeverStartsNewEventAtSafePoint(
        GameEventInterruptFallbackPolicy fallbackPolicy,
        bool finalizeViaSafePoint)
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable sub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.active",
            sourceKey: new GameEventSourceKey("src.active"),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);

        var interruptSource = new GameEventSourceKey("src.interrupt");
        GameEventSubmissionResult pending = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.interrupt",
            sourceKey: interruptSource,
            priority: 50,
            interactionRequestId: new InteractionRequestId(702),
            requestInterrupt: true,
            interruptFallbackPolicy: fallbackPolicy));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, pending.Outcome);
        Assert.Equal(GameEventOrchestratorPhase.InterruptPending, orchestrator.Phase);

        var directLock = new GrantSource("load:concurrent_overlay", ExplorationInputLockSourceCategories.LoadSave);
        Assert.True(orchestrator.BeginExternalScope(directLock).IsSuccess);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.Equal(2, orchestrator.ExplorationInputLockCount);

        GameEventOrchestratorStepResult finalizeStep = finalizeViaSafePoint
            ? orchestrator.SetActiveEventSafeInterruptPoint(true, active.InstanceId)
            : orchestrator.CompleteActiveEventInterrupted(active.InstanceId);

        Assert.True(finalizeStep.IsSuccess);
        Assert.False(finalizeStep.ClearedInputBuffer);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        Assert.IsType<GameEventInterruptedDecision>(finalizeStep.Decisions[0]);

        if (fallbackPolicy == GameEventInterruptFallbackPolicy.Enqueue)
        {
            Assert.IsType<GameEventEnqueuedDecision>(finalizeStep.Decisions[1]);
            Assert.Equal(1, orchestrator.PendingEventCount);

            GameEventOrchestratorStepResult releaseScope = orchestrator.CompleteExternalScope(directLock);
            Assert.True(releaseScope.IsSuccess);
            Assert.False(releaseScope.ClearedInputBuffer);
            Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
            Assert.Equal(pending.InstanceId, orchestrator.ActiveEvent?.InstanceId);
            Assert.DoesNotContain(0, observedLockCounts);
        }
        else
        {
            GameEventRejectedDecision rejected = Assert.IsType<GameEventRejectedDecision>(finalizeStep.Decisions[1]);
            Assert.Equal(GameEventRejectionReason.ExternalScopeActive, rejected.Reason);
            Assert.Equal(new InteractionRequestId(702), rejected.InteractionRequestId);
            Assert.Equal(0, orchestrator.PendingEventCount);

            GameEventOrchestratorStepResult releaseScope = orchestrator.CompleteExternalScope(directLock);
            Assert.True(releaseScope.IsSuccess);
            Assert.True(releaseScope.ClearedInputBuffer);
            Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);

            // Freed source key can be re-submitted cleanly after rejection.
            GameEventSubmissionResult resubmit = orchestrator.SubmitEvent(new GameEventRequest("story.interrupt", interruptSource));
            Assert.Equal(GameEventSubmissionOutcome.Started, resubmit.Outcome);
        }
    }

    [Fact]
    public void CompleteExternalScope_WithMultipleFollowUpCandidates_ArbitratesByPriorityDescendingThenFifo()
    {
        var orchestrator = new GameEventOrchestrator();
        var battleSource = new GrantSource("battle:priority_batch", ExplorationInputLockSourceCategories.Battle);
        Assert.True(orchestrator.BeginExternalScope(battleSource).IsSuccess);

        GameEventOrchestratorStepResult exitBattle = orchestrator.CompleteExternalScope(
            battleSource,
            [
                new GameEventRequest("post.low", new GameEventSourceKey("src.low"), priority: 10),
                new GameEventRequest("post.high_first", new GameEventSourceKey("src.high_1"), priority: 30),
                new GameEventRequest("post.high_second", new GameEventSourceKey("src.high_2"), priority: 30),
            ]);

        Assert.True(exitBattle.IsSuccess);
        Assert.False(exitBattle.ClearedInputBuffer);
        Assert.Equal("post.high_first", orchestrator.ActiveEvent?.EventId);
        Assert.Equal(
            ["post.high_second", "post.low"],
            orchestrator.GetPendingEvents().Select(static x => x.EventId).ToArray());
        Assert.Equal("post.high_first", Assert.IsType<GameEventStartedDecision>(exitBattle.Decisions[0]).EventId);
        Assert.Equal("post.high_second", Assert.IsType<GameEventEnqueuedDecision>(exitBattle.Decisions[1]).EventId);
        Assert.Equal("post.low", Assert.IsType<GameEventEnqueuedDecision>(exitBattle.Decisions[2]).EventId);
        Assert.IsType<ExternalScopeCompletedDecision>(exitBattle.Decisions[3]);

        // Pre-existing higher-priority queued event still beats lower-priority follow-up candidate on scope exit.
        var orchestrator2 = new GameEventOrchestrator();
        var scope2 = new GrantSource("battle:queue_vs_followup", ExplorationInputLockSourceCategories.Battle);
        Assert.True(orchestrator2.BeginExternalScope(scope2).IsSuccess);
        Assert.Equal(
            GameEventSubmissionOutcome.Enqueued,
            orchestrator2.SubmitEvent(new GameEventRequest("queued.high", new GameEventSourceKey("src.q_high"), priority: 40)).Outcome);

        GameEventOrchestratorStepResult exit2 = orchestrator2.CompleteExternalScope(
            scope2,
            [new GameEventRequest("followup.low", new GameEventSourceKey("src.f_low"), priority: 10)]);
        Assert.True(exit2.IsSuccess);
        Assert.Equal("queued.high", orchestrator2.ActiveEvent?.EventId);
        Assert.Equal(["followup.low"], orchestrator2.GetPendingEvents().Select(static x => x.EventId).ToArray());
    }

    [Fact]
    public void CompleteExternalScope_WhenSecondFollowUpValidatorThrows_PreservesExternalScopeWithoutLeakingEarlierCandidate()
    {
        var orchestrator = new GameEventOrchestrator();
        var battleSource = new GrantSource("battle:atomic_followup", ExplorationInputLockSourceCategories.Battle);
        Assert.True(orchestrator.BeginExternalScope(battleSource).IsSuccess);

        var firstSource = new GameEventSourceKey("src.first_ok");
        var secondSource = new GameEventSourceKey("src.second_throws");

        Assert.Throws<InvalidOperationException>(() =>
            orchestrator.CompleteExternalScope(
                battleSource,
                [
                    new GameEventRequest("post.first_ok", firstSource, priority: 20, preStartValidator: static () => true),
                    new GameEventRequest(
                        "post.second_throws",
                        secondSource,
                        priority: 10,
                        preStartValidator: static () => throw new InvalidOperationException("Boom in second candidate.")),
                ]));

        // External scope must still be active, no event started, and firstSource must not be leaked in occupied sources.
        Assert.True(orchestrator.HasActiveExternalScopes);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.Equal(0, orchestrator.PendingEventCount);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);

        // Retrying with just firstSource succeeds cleanly without Deduplicated rejection.
        GameEventOrchestratorStepResult cleanExit = orchestrator.CompleteExternalScope(
            battleSource,
            [new GameEventRequest("post.first_ok", firstSource, priority: 20)]);
        Assert.True(cleanExit.IsSuccess);
        Assert.False(cleanExit.ClearedInputBuffer);
        Assert.False(orchestrator.HasActiveExternalScopes);
        Assert.Equal("post.first_ok", orchestrator.ActiveEvent?.EventId);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
    }

    [Fact]
    public void FinalizePendingInterrupt_WhenQueuedFallbackValidatorThrows_PreservesActiveAndPendingInterruptAtomically()
    {
        var orchestrator = new GameEventOrchestrator();
        var activeSource = new GameEventSourceKey("src.active");
        var interruptSource = new GameEventSourceKey("src.interrupt");
        var queuedSource = new GameEventSourceKey("src.queued");

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            "talk.active",
            activeSource,
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));
        bool interruptStillValid = true;
        GameEventSubmissionResult pending = orchestrator.SubmitEvent(new GameEventRequest(
            "story.interrupt_false",
            interruptSource,
            requestInterrupt: true,
            preStartValidator: () => interruptStillValid));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, pending.Outcome);

        bool shouldThrow = true;
        GameEventSubmissionResult queued = orchestrator.SubmitEvent(new GameEventRequest(
            "story.queued_throws",
            queuedSource,
            preStartValidator: () =>
            {
                if (shouldThrow)
                {
                    throw new InvalidOperationException("Queued validator threw.");
                }

                return true;
            }));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, queued.Outcome);

        interruptStillValid = false;
        Assert.Throws<InvalidOperationException>(() =>
            orchestrator.SetActiveEventSafeInterruptPoint(true, active.InstanceId));

        // Zero partial mutation: active event, safe point flag, pending interrupt, queue, and occupied sources stay intact.
        Assert.True(orchestrator.HasActiveEvent);
        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.False(orchestrator.ActiveEvent!.IsAtSafeInterruptPoint);
        Assert.True(orchestrator.HasPendingInterrupt);
        Assert.Equal(pending.InstanceId, orchestrator.PendingInterrupt?.InstanceId);
        Assert.Equal(1, orchestrator.PendingEventCount);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        // Once validator stops throwing, reaching safe point transitions cleanly to queued event.
        shouldThrow = false;
        GameEventOrchestratorStepResult recovered = orchestrator.SetActiveEventSafeInterruptPoint(true, active.InstanceId);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(queued.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(0, orchestrator.PendingEventCount);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
    }
}