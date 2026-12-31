using System.Reflection;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Exploration.Orchestration;
using Xunit;

namespace Pal.Rpg.Tests.Exploration.Orchestration;

public sealed class GameEventOrchestratorTests
{
    [Fact]
    public void SubmitAndCompleteSingleEvent_LocksExplorationInputOnStart_AndClearsBufferWhenLockReturnsToZero()
    {
        var orchestrator = new GameEventOrchestrator();

        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.Null(orchestrator.ActiveEvent);
        Assert.Equal(0, orchestrator.PendingEventCount);
        Assert.False(orchestrator.HasPendingInput);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(0, orchestrator.ExplorationInputLockCount);
        Assert.False(orchestrator.HasInputLockTag(ExplorationGameplayTags.InputBlockExploration));
        Assert.Empty(orchestrator.GetActiveInputLockGrants());

        var request = new GameEventRequest(
            eventId: "story.inn.intro",
            sourceKey: new GameEventSourceKey("npc.innkeeper"),
            priority: 10,
            interactionRequestId: new InteractionRequestId(42));

        GameEventSubmissionResult submit = orchestrator.SubmitEvent(request);

        Assert.Equal(GameEventSubmissionOutcome.Started, submit.Outcome);
        Assert.True(submit.InstanceId.IsValid);
        Assert.Equal(GameEventRejectionReason.None, submit.RejectionReason);
        Assert.Equal(new InteractionRequestId(42), submit.InteractionRequestId);

        GameEventStartedDecision started = Assert.IsType<GameEventStartedDecision>(Assert.Single(submit.Decisions));
        Assert.Equal(submit.InstanceId, started.InstanceId);
        Assert.Equal("story.inn.intro", started.EventId);
        Assert.Equal(new GameEventSourceKey("npc.innkeeper"), started.SourceKey);
        Assert.Equal(10, started.Priority);
        Assert.Equal(new InteractionRequestId(42), started.InteractionRequestId);

        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.True(orchestrator.HasActiveEvent);
        Assert.NotNull(orchestrator.ActiveEvent);
        Assert.Equal(submit.InstanceId, orchestrator.ActiveEvent.InstanceId);
        Assert.Equal("story.inn.intro", orchestrator.ActiveEvent.EventId);
        Assert.Equal(new GameEventSourceKey("npc.innkeeper"), orchestrator.ActiveEvent.SourceKey);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        Assert.True(orchestrator.HasInputLockTag(ExplorationGameplayTags.InputBlockExploration));

        TagGrantRecord activeGrant = Assert.Single(orchestrator.GetActiveInputLockGrants());
        Assert.Equal(ExplorationGameplayTags.InputBlockExploration, activeGrant.Tag);
        Assert.Equal(ExplorationInputLockSourceCategories.Event, activeGrant.Source.Category);
        Assert.Equal(orchestrator.ActiveEvent.GrantSource, activeGrant.Source);

        GameEventOrchestratorStepResult completed = orchestrator.CompleteActiveEvent(submit.InstanceId);

        Assert.True(completed.IsSuccess);
        Assert.Equal(GameEventOrchestratorError.None, completed.Error);
        Assert.True(completed.ClearedInputBuffer);
        Assert.Equal(2, completed.Decisions.Count);

        GameEventCompletedDecision completedDecision = Assert.IsType<GameEventCompletedDecision>(completed.Decisions[0]);
        Assert.Equal(submit.InstanceId, completedDecision.InstanceId);
        Assert.Equal("story.inn.intro", completedDecision.EventId);
        Assert.Equal(new GameEventSourceKey("npc.innkeeper"), completedDecision.SourceKey);
        Assert.Equal(new InteractionRequestId(42), completedDecision.InteractionRequestId);

        ClearInputBufferDecision clearDecision = Assert.IsType<ClearInputBufferDecision>(completed.Decisions[1]);
        Assert.Equal(ExplorationGameplayTags.InputBlockExploration, clearDecision.ReleasedTag);

        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.Null(orchestrator.ActiveEvent);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(0, orchestrator.ExplorationInputLockCount);
        Assert.Empty(orchestrator.GetActiveInputLockGrants());
    }

    [Theory]
    [InlineData(PendingExplorationInputKind.Investigate, "front_tile")]
    [InlineData(PendingExplorationInputKind.Menu, "system_menu")]
    public void PendingInputGate_WhenUnlockedAndNoContactEvent_ReleasesStagedInput(
        PendingExplorationInputKind kind,
        string payload)
    {
        var orchestrator = new GameEventOrchestrator();
        var input = new PendingExplorationInput(kind, payload);

        GameEventOrchestratorStepResult staged = orchestrator.StagePendingInput(input);
        Assert.True(staged.IsSuccess);
        Assert.Empty(staged.Decisions);
        Assert.True(orchestrator.HasPendingInput);
        Assert.Equal(input, orchestrator.PendingInput);

        GameEventOrchestratorStepResult arrived = orchestrator.ArbitrateStepArrival();
        Assert.True(arrived.IsSuccess);
        Assert.False(arrived.ClearedInputBuffer);

        PendingInputReleasedDecision released = Assert.IsType<PendingInputReleasedDecision>(Assert.Single(arrived.Decisions));
        Assert.Equal(input, released.Input);
        Assert.False(orchestrator.HasPendingInput);
        Assert.Null(orchestrator.PendingInput);
        Assert.False(orchestrator.IsExplorationInputLocked);
    }

    [Theory]
    [InlineData(PendingExplorationInputKind.Investigate)]
    [InlineData(PendingExplorationInputKind.Menu)]
    public void PendingInputGate_WhenContactEventTakesOverOnStepArrival_DiscardsStagedInputImmediately(
        PendingExplorationInputKind kind)
    {
        var orchestrator = new GameEventOrchestrator();
        var input = new PendingExplorationInput(kind);
        Assert.True(orchestrator.StagePendingInput(input).IsSuccess);
        Assert.True(orchestrator.HasPendingInput);

        var contactEvent = new GameEventRequest(
            eventId: "trigger.forced_cutscene",
            sourceKey: new GameEventSourceKey("zone.courtyard_trap"),
            priority: 50);

        GameEventOrchestratorStepResult arrived = orchestrator.ArbitrateStepArrival(contactEvent);
        Assert.True(arrived.IsSuccess);
        Assert.False(arrived.ClearedInputBuffer);
        Assert.False(orchestrator.HasPendingInput);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);

        Assert.Equal(2, arrived.Decisions.Count);
        GameEventStartedDecision started = Assert.IsType<GameEventStartedDecision>(arrived.Decisions[0]);
        Assert.Equal("trigger.forced_cutscene", started.EventId);
        PendingInputDiscardedDecision discarded = Assert.IsType<PendingInputDiscardedDecision>(arrived.Decisions[1]);
        Assert.Equal(input, discarded.Input);
        Assert.Equal(PendingInputDiscardReason.SupersededByContactEvent, discarded.Reason);

        // Completing the contact event clears the buffer and never releases the discarded input.
        GameEventOrchestratorStepResult completed = orchestrator.CompleteActiveEvent();
        Assert.True(completed.IsSuccess);
        Assert.True(completed.ClearedInputBuffer);
        Assert.DoesNotContain(completed.Decisions, static d => d is PendingInputReleasedDecision);

        GameEventOrchestratorStepResult nextStep = orchestrator.ArbitrateStepArrival();
        Assert.True(nextStep.IsSuccess);
        Assert.Empty(nextStep.Decisions);
    }

    [Fact]
    public void PendingInputGate_WhileLockedOrSupersededByDirectSubmit_DiscardsPendingInput_AndRejectsInvalidInput()
    {
        var orchestrator = new GameEventOrchestrator();

        GameEventOrchestratorStepResult invalid = orchestrator.StagePendingInput(PendingExplorationInput.None);
        Assert.True(invalid.IsFailure);
        Assert.Equal(GameEventOrchestratorError.InvalidPendingInput, invalid.Error);
        Assert.Empty(invalid.Decisions);

        var undefinedKindInput = new PendingExplorationInput((PendingExplorationInputKind)99, "bad");
        Assert.False(undefinedKindInput.IsValid);
        GameEventOrchestratorStepResult invalidUndefined = orchestrator.StagePendingInput(undefinedKindInput);
        Assert.True(invalidUndefined.IsFailure);
        Assert.Equal(GameEventOrchestratorError.InvalidPendingInput, invalidUndefined.Error);
        Assert.Empty(invalidUndefined.Decisions);
        Assert.False(orchestrator.HasPendingInput);

        // Direct SubmitEvent supersedes an already staged input.
        PendingExplorationInput stagedInvestigate = PendingExplorationInput.Investigate();
        Assert.True(orchestrator.StagePendingInput(stagedInvestigate).IsSuccess);

        GameEventSubmissionResult submit = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.ambush",
            sourceKey: new GameEventSourceKey("script.ambush")));
        Assert.Equal(GameEventSubmissionOutcome.Started, submit.Outcome);
        Assert.False(orchestrator.HasPendingInput);
        Assert.Equal(2, submit.Decisions.Count);
        Assert.IsType<GameEventStartedDecision>(submit.Decisions[0]);
        PendingInputDiscardedDecision superseded = Assert.IsType<PendingInputDiscardedDecision>(submit.Decisions[1]);
        Assert.Equal(stagedInvestigate, superseded.Input);
        Assert.Equal(PendingInputDiscardReason.SupersededByEvent, superseded.Reason);

        // Staging input while exploration input lock is active discards immediately.
        PendingExplorationInput menuWhileLocked = PendingExplorationInput.Menu();
        GameEventOrchestratorStepResult whileLocked = orchestrator.StagePendingInput(menuWhileLocked);
        Assert.True(whileLocked.IsSuccess);
        Assert.False(orchestrator.HasPendingInput);
        PendingInputDiscardedDecision lockedDiscard = Assert.IsType<PendingInputDiscardedDecision>(Assert.Single(whileLocked.Decisions));
        Assert.Equal(menuWhileLocked, lockedDiscard.Input);
        Assert.Equal(PendingInputDiscardReason.InputLocked, lockedDiscard.Reason);
    }

    [Fact]
    public void QueueOrderingAndSerialExecution_OrdersByPriorityDescendingThenFifo_AndKeepsInputLockContinuousAcrossTransitions()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable subscription = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        GameEventSubmissionResult a = orchestrator.SubmitEvent(new GameEventRequest("evt.a", new GameEventSourceKey("src.a"), priority: 10));
        Assert.Equal(GameEventSubmissionOutcome.Started, a.Outcome);

        GameEventSubmissionResult b = orchestrator.SubmitEvent(new GameEventRequest("evt.b", new GameEventSourceKey("src.b"), priority: 10));
        GameEventSubmissionResult c = orchestrator.SubmitEvent(new GameEventRequest("evt.c", new GameEventSourceKey("src.c"), priority: 30));
        GameEventSubmissionResult d = orchestrator.SubmitEvent(new GameEventRequest("evt.d", new GameEventSourceKey("src.d"), priority: 10));
        GameEventSubmissionResult e = orchestrator.SubmitEvent(new GameEventRequest("evt.e", new GameEventSourceKey("src.e"), priority: 30));
        GameEventSubmissionResult f = orchestrator.SubmitEvent(new GameEventRequest("evt.f", new GameEventSourceKey("src.f"), priority: 5));

        foreach (GameEventSubmissionResult queued in new[] { b, c, d, e, f })
        {
            Assert.Equal(GameEventSubmissionOutcome.Enqueued, queued.Outcome);
            Assert.True(queued.InstanceId.IsValid);
            GameEventEnqueuedDecision enqueued = Assert.IsType<GameEventEnqueuedDecision>(Assert.Single(queued.Decisions));
            Assert.Equal(queued.InstanceId, enqueued.InstanceId);
        }

        Assert.Equal(5, orchestrator.PendingEventCount);
        Assert.Equal(
            ["evt.c", "evt.e", "evt.b", "evt.d", "evt.f"],
            orchestrator.GetPendingEvents().Select(static x => x.EventId).ToArray());

        string[] expectedTransitions = ["evt.c", "evt.e", "evt.b", "evt.d", "evt.f"];
        for (int i = 0; i < expectedTransitions.Length; i++)
        {
            GameEventOrchestratorStepResult step = orchestrator.CompleteActiveEvent();
            Assert.True(step.IsSuccess);
            Assert.False(step.ClearedInputBuffer);
            Assert.Equal(2, step.Decisions.Count);
            Assert.IsType<GameEventCompletedDecision>(step.Decisions[0]);
            GameEventStartedDecision next = Assert.IsType<GameEventStartedDecision>(step.Decisions[1]);
            Assert.Equal(expectedTransitions[i], next.EventId);
            Assert.True(orchestrator.IsExplorationInputLocked);
            Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        }

        // Before the final completion, lock count never dropped to 0 (always 1 -> 2 -> 1 across handoffs).
        Assert.DoesNotContain(0, observedLockCounts);
        Assert.Contains(2, observedLockCounts);

        GameEventOrchestratorStepResult finalStep = orchestrator.CompleteActiveEvent();
        Assert.True(finalStep.IsSuccess);
        Assert.True(finalStep.ClearedInputBuffer);
        Assert.Equal(2, finalStep.Decisions.Count);
        Assert.IsType<GameEventCompletedDecision>(finalStep.Decisions[0]);
        Assert.IsType<ClearInputBufferDecision>(finalStep.Decisions[1]);
        Assert.Equal(0, observedLockCounts[^1]);
        Assert.Equal(0, orchestrator.PendingEventCount);
        Assert.False(orchestrator.IsExplorationInputLocked);
    }

    [Fact]
    public void ArbitrateStepArrival_WithMultipleContactEvents_ArbitratesByPriorityDescendingThenFifoAndDiscardsPendingInputOnce()
    {
        var orchestrator = new GameEventOrchestrator();
        PendingExplorationInput staged = PendingExplorationInput.Investigate("chest_01");
        Assert.True(orchestrator.StagePendingInput(staged).IsSuccess);

        GameEventOrchestratorStepResult step = orchestrator.ArbitrateStepArrival(
        [
            new GameEventRequest("contact.low", new GameEventSourceKey("zone.low"), priority: 10),
            new GameEventRequest("contact.high_first", new GameEventSourceKey("zone.high_1"), priority: 20),
            new GameEventRequest("contact.high_second", new GameEventSourceKey("zone.high_2"), priority: 20),
        ]);

        Assert.True(step.IsSuccess);
        Assert.Equal(4, step.Decisions.Count);
        Assert.Equal("contact.high_first", Assert.IsType<GameEventStartedDecision>(step.Decisions[0]).EventId);
        Assert.Equal("contact.high_second", Assert.IsType<GameEventEnqueuedDecision>(step.Decisions[1]).EventId);
        Assert.Equal("contact.low", Assert.IsType<GameEventEnqueuedDecision>(step.Decisions[2]).EventId);
        PendingInputDiscardedDecision discarded = Assert.IsType<PendingInputDiscardedDecision>(step.Decisions[3]);
        Assert.Equal(staged, discarded.Input);
        Assert.Equal(PendingInputDiscardReason.SupersededByContactEvent, discarded.Reason);
        Assert.Equal("contact.high_first", orchestrator.ActiveEvent?.EventId);
        Assert.Equal(
            ["contact.high_second", "contact.low"],
            orchestrator.GetPendingEvents().Select(static x => x.EventId).ToArray());
    }

    [Fact]
    public void ArbitrateStepArrival_WhenHighestPriorityContactFailsPreStartValidation_StartsNextHighestValidContact()
    {
        var orchestrator = new GameEventOrchestrator();

        GameEventOrchestratorStepResult step = orchestrator.ArbitrateStepArrival(
        [
            new GameEventRequest("contact.low", new GameEventSourceKey("zone.low"), priority: 10),
            new GameEventRequest(
                "contact.high_invalid",
                new GameEventSourceKey("zone.high_invalid"),
                priority: 30,
                preStartValidator: static () => false),
            new GameEventRequest("contact.mid", new GameEventSourceKey("zone.mid"), priority: 20),
        ]);

        Assert.True(step.IsSuccess);
        Assert.Equal(3, step.Decisions.Count);
        GameEventRejectedDecision rejected = Assert.IsType<GameEventRejectedDecision>(step.Decisions[0]);
        Assert.Equal("contact.high_invalid", rejected.EventId);
        Assert.Equal(GameEventRejectionReason.PreStartValidationFailed, rejected.Reason);
        Assert.Equal("contact.mid", Assert.IsType<GameEventStartedDecision>(step.Decisions[1]).EventId);
        Assert.Equal("contact.low", Assert.IsType<GameEventEnqueuedDecision>(step.Decisions[2]).EventId);
        Assert.Equal("contact.mid", orchestrator.ActiveEvent?.EventId);
        Assert.Equal(["contact.low"], orchestrator.GetPendingEvents().Select(static x => x.EventId).ToArray());
    }

    [Fact]
    public void CompleteActiveEvent_WhenQueuedPreStartValidatorThrows_PreservesActiveEventSourceKeysAndQueueAtomically()
    {
        var orchestrator = new GameEventOrchestrator();
        var activeSource = new GameEventSourceKey("src.active");
        var queued1Source = new GameEventSourceKey("src.queued1");
        var queued2Source = new GameEventSourceKey("src.queued2");

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest("evt.active", activeSource, priority: 10));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);

        bool shouldThrow = true;
        bool throwReentrancy = true;
        GameEventSubmissionResult q1 = orchestrator.SubmitEvent(new GameEventRequest(
            "evt.queued1",
            queued1Source,
            priority: 20,
            preStartValidator: () =>
            {
                if (shouldThrow)
                {
                    if (throwReentrancy)
                    {
                        orchestrator.SubmitEvent(new GameEventRequest("evt.reentrant", new GameEventSourceKey("src.reentrant")));
                    }

                    throw new InvalidOperationException("Simulated validator failure.");
                }

                return true;
            }));
        GameEventSubmissionResult q2 = orchestrator.SubmitEvent(new GameEventRequest("evt.queued2", queued2Source, priority: 10));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, q1.Outcome);
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, q2.Outcome);

        // 1. Reentrancy exception leaves active event, its source key, and queued entries completely intact.
        Assert.Throws<InvalidOperationException>(() => orchestrator.CompleteActiveEvent(active.InstanceId));
        Assert.True(orchestrator.HasActiveEvent);
        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(2, orchestrator.PendingEventCount);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        Assert.Equal(
            GameEventRejectionReason.Deduplicated,
            orchestrator.SubmitEvent(new GameEventRequest("evt.active_dup", activeSource)).RejectionReason);
        Assert.Equal(
            GameEventRejectionReason.Deduplicated,
            orchestrator.SubmitEvent(new GameEventRequest("evt.q1_dup", queued1Source)).RejectionReason);

        // 2. Business exception also preserves full atomicity.
        throwReentrancy = false;
        Assert.Throws<InvalidOperationException>(() => orchestrator.CompleteActiveEvent(active.InstanceId));
        Assert.True(orchestrator.HasActiveEvent);
        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(2, orchestrator.PendingEventCount);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);

        // 3. Once validator succeeds, completion transitions cleanly without leaked keys.
        shouldThrow = false;
        GameEventOrchestratorStepResult completed = orchestrator.CompleteActiveEvent(active.InstanceId);
        Assert.True(completed.IsSuccess);
        Assert.Equal(q1.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(1, orchestrator.PendingEventCount);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
    }

    [Fact]
    public void Deduplication_RejectsDuplicateSourceKeyWhileActiveOrQueued_WithoutReplacingExistingEntries_AndReturnsInteractionRequestId()
    {
        var orchestrator = new GameEventOrchestrator();
        var npcSource = new GameEventSourceKey("npc.elder");
        var chestSource = new GameEventSourceKey("chest.01");

        GameEventSubmissionResult activeSubmit = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.elder.v1",
            sourceKey: npcSource,
            priority: 10,
            interactionRequestId: new InteractionRequestId(101)));
        Assert.Equal(GameEventSubmissionOutcome.Started, activeSubmit.Outcome);

        GameEventSubmissionResult queuedSubmit = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "open.chest.v1",
            sourceKey: chestSource,
            priority: 10,
            interactionRequestId: new InteractionRequestId(102)));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, queuedSubmit.Outcome);

        // Duplicate against active event.
        GameEventSubmissionResult dupActive = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.elder.duplicate",
            sourceKey: npcSource,
            priority: 99,
            interactionRequestId: new InteractionRequestId(201)));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, dupActive.Outcome);
        Assert.False(dupActive.InstanceId.IsValid);
        Assert.Equal(GameEventRejectionReason.Deduplicated, dupActive.RejectionReason);
        Assert.Equal(new InteractionRequestId(201), dupActive.InteractionRequestId);

        GameEventRejectedDecision dupActiveDecision = Assert.IsType<GameEventRejectedDecision>(Assert.Single(dupActive.Decisions));
        Assert.Equal("talk.elder.duplicate", dupActiveDecision.EventId);
        Assert.Equal(npcSource, dupActiveDecision.SourceKey);
        Assert.Equal(new InteractionRequestId(201), dupActiveDecision.InteractionRequestId);
        Assert.Equal(GameEventRejectionReason.Deduplicated, dupActiveDecision.Reason);

        // Duplicate against queued event (even with higher priority must not replace original queued entry).
        GameEventSubmissionResult dupQueued = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "open.chest.duplicate",
            sourceKey: chestSource,
            priority: 999,
            interactionRequestId: new InteractionRequestId(202)));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, dupQueued.Outcome);
        Assert.False(dupQueued.InstanceId.IsValid);
        Assert.Equal(GameEventRejectionReason.Deduplicated, dupQueued.RejectionReason);
        Assert.Equal(new InteractionRequestId(202), dupQueued.InteractionRequestId);

        GameEventRejectedDecision dupQueuedDecision = Assert.IsType<GameEventRejectedDecision>(Assert.Single(dupQueued.Decisions));
        Assert.Equal(new InteractionRequestId(202), dupQueuedDecision.InteractionRequestId);
        Assert.Equal(GameEventRejectionReason.Deduplicated, dupQueuedDecision.Reason);

        // Original active and queued entries remain intact with their original InteractionRequestIds and priorities.
        Assert.NotNull(orchestrator.ActiveEvent);
        Assert.Equal("talk.elder.v1", orchestrator.ActiveEvent.EventId);
        Assert.Equal(new InteractionRequestId(101), orchestrator.ActiveEvent.InteractionRequestId);

        QueuedGameEventSnapshot remainingQueued = Assert.Single(orchestrator.GetPendingEvents());
        Assert.Equal(queuedSubmit.InstanceId, remainingQueued.InstanceId);
        Assert.Equal("open.chest.v1", remainingQueued.EventId);
        Assert.Equal(10, remainingQueued.Priority);
        Assert.Equal(new InteractionRequestId(102), remainingQueued.InteractionRequestId);

        // Completing active event releases npcSource for future submissions while chest starts.
        GameEventOrchestratorStepResult step1 = orchestrator.CompleteActiveEvent();
        Assert.True(step1.IsSuccess);
        Assert.Equal("open.chest.v1", orchestrator.ActiveEvent?.EventId);

        GameEventSubmissionResult reSubmittedNpc = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.elder.v2",
            sourceKey: npcSource,
            priority: 5,
            interactionRequestId: new InteractionRequestId(301)));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, reSubmittedNpc.Outcome);
    }

    [Fact]
    public void InvalidRequestsAndCompletionMismatch_FailClosedWithoutMutatingState_AndReturnInteractionRequestId()
    {
        var orchestrator = new GameEventOrchestrator();

        // Empty EventId
        GameEventSubmissionResult badEventId = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "   ",
            sourceKey: new GameEventSourceKey("src.valid"),
            interactionRequestId: new InteractionRequestId(501)));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, badEventId.Outcome);
        Assert.Equal(GameEventRejectionReason.InvalidEventId, badEventId.RejectionReason);
        Assert.Equal(new InteractionRequestId(501), badEventId.InteractionRequestId);
        GameEventRejectedDecision badEventIdDecision = Assert.IsType<GameEventRejectedDecision>(Assert.Single(badEventId.Decisions));
        Assert.Equal(new InteractionRequestId(501), badEventIdDecision.InteractionRequestId);
        Assert.Equal(GameEventRejectionReason.InvalidEventId, badEventIdDecision.Reason);

        // Invalid SourceKey
        GameEventSubmissionResult badSource = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.valid",
            sourceKey: GameEventSourceKey.Invalid,
            interactionRequestId: new InteractionRequestId(502)));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, badSource.Outcome);
        Assert.Equal(GameEventRejectionReason.InvalidSourceKey, badSource.RejectionReason);
        Assert.Equal(new InteractionRequestId(502), badSource.InteractionRequestId);
        Assert.Equal(
            GameEventRejectionReason.InvalidSourceKey,
            Assert.IsType<GameEventRejectedDecision>(Assert.Single(badSource.Decisions)).Reason);

        // Invalid InteractionRequestId (0UL sentinel)
        GameEventSubmissionResult badInteractionId = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.valid",
            sourceKey: new GameEventSourceKey("src.valid"),
            interactionRequestId: InteractionRequestId.Invalid));
        Assert.Equal(GameEventSubmissionOutcome.Rejected, badInteractionId.Outcome);
        Assert.Equal(GameEventRejectionReason.InvalidInteractionRequestId, badInteractionId.RejectionReason);
        Assert.Equal(InteractionRequestId.Invalid, badInteractionId.InteractionRequestId);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);

        // CompleteActiveEvent when idle fails closed.
        GameEventOrchestratorStepResult completeWhenIdle = orchestrator.CompleteActiveEvent();
        Assert.True(completeWhenIdle.IsFailure);
        Assert.Equal(GameEventOrchestratorError.NoActiveEvent, completeWhenIdle.Error);

        // CompleteActiveEvent with wrong expectedInstanceId fails closed without mutating active event.
        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.running",
            sourceKey: new GameEventSourceKey("src.running")));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);

        GameEventOrchestratorStepResult mismatch = orchestrator.CompleteActiveEvent(new GameEventInstanceId(active.InstanceId.Value + 99));
        Assert.True(mismatch.IsFailure);
        Assert.Equal(GameEventOrchestratorError.ActiveEventMismatch, mismatch.Error);
        Assert.Empty(mismatch.Decisions);
        Assert.True(orchestrator.HasActiveEvent);
        Assert.Equal(active.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.True(orchestrator.IsExplorationInputLocked);
    }

    [Fact]
    public void PreStartValidation_DropsInvalidQueuedEventsAndStartsNextValidEvent_WithoutInvokingValidatorOnEnqueue()
    {
        var orchestrator = new GameEventOrchestrator();
        var observedLockCounts = new List<int>();
        using IDisposable subscription = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                observedLockCounts.Add(change.NewCount);
            }
        });

        bool targetStillPresent = true;
        int expiredValidatorCalls = 0;
        int validValidatorCalls = 0;

        GameEventSubmissionResult active = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.opener",
            sourceKey: new GameEventSourceKey("src.opener"),
            priority: 10));
        Assert.Equal(GameEventSubmissionOutcome.Started, active.Outcome);

        var expiredSource = new GameEventSourceKey("npc.vanishing");
        GameEventSubmissionResult expiredQueued = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.vanishing_npc",
            sourceKey: expiredSource,
            priority: 50,
            interactionRequestId: new InteractionRequestId(601),
            preStartValidator: () =>
            {
                expiredValidatorCalls++;
                return targetStillPresent;
            }));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, expiredQueued.Outcome);

        GameEventSubmissionResult validQueued = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.merchant",
            sourceKey: new GameEventSourceKey("npc.merchant"),
            priority: 20,
            interactionRequestId: new InteractionRequestId(602),
            preStartValidator: () =>
            {
                validValidatorCalls++;
                return true;
            }));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, validQueued.Outcome);

        // Validators are never invoked while merely enqueuing.
        Assert.Equal(0, expiredValidatorCalls);
        Assert.Equal(0, validValidatorCalls);

        // Condition invalidates while waiting in queue.
        targetStillPresent = false;

        GameEventOrchestratorStepResult transition = orchestrator.CompleteActiveEvent();
        Assert.True(transition.IsSuccess);
        Assert.False(transition.ClearedInputBuffer);
        Assert.Equal(1, expiredValidatorCalls);
        Assert.Equal(1, validValidatorCalls);

        Assert.Equal(3, transition.Decisions.Count);
        Assert.IsType<GameEventCompletedDecision>(transition.Decisions[0]);

        GameEventDroppedDecision dropped = Assert.IsType<GameEventDroppedDecision>(transition.Decisions[1]);
        Assert.Equal(expiredQueued.InstanceId, dropped.InstanceId);
        Assert.Equal("talk.vanishing_npc", dropped.EventId);
        Assert.Equal(expiredSource, dropped.SourceKey);
        Assert.Equal(new InteractionRequestId(601), dropped.InteractionRequestId);
        Assert.Equal(GameEventDropReason.PreStartValidationFailed, dropped.Reason);

        GameEventStartedDecision started = Assert.IsType<GameEventStartedDecision>(transition.Decisions[2]);
        Assert.Equal(validQueued.InstanceId, started.InstanceId);
        Assert.Equal("talk.merchant", started.EventId);
        Assert.Equal(new InteractionRequestId(602), started.InteractionRequestId);

        // Lock never dropped to 0 during skip + handoff.
        Assert.DoesNotContain(0, observedLockCounts);
        Assert.True(orchestrator.IsExplorationInputLocked);

        // Dropped event's source key was released and can be submitted again.
        GameEventSubmissionResult reSubmit = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.vanishing_npc.retry",
            sourceKey: expiredSource,
            priority: 10));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, reSubmit.Outcome);
    }

    [Fact]
    public void PreStartValidation_WhenAllQueuedEventsExpire_DropsAllAndReleasesLockWithClearInputBuffer()
    {
        var orchestrator = new GameEventOrchestrator();

        Assert.Equal(
            GameEventSubmissionOutcome.Started,
            orchestrator.SubmitEvent(new GameEventRequest("evt.active", new GameEventSourceKey("src.active"))).Outcome);

        Assert.Equal(
            GameEventSubmissionOutcome.Enqueued,
            orchestrator.SubmitEvent(new GameEventRequest(
                eventId: "evt.expired_high",
                sourceKey: new GameEventSourceKey("src.expired_high"),
                priority: 100,
                interactionRequestId: new InteractionRequestId(701),
                preStartValidator: () => false)).Outcome);

        Assert.Equal(
            GameEventSubmissionOutcome.Enqueued,
            orchestrator.SubmitEvent(new GameEventRequest(
                eventId: "evt.expired_low",
                sourceKey: new GameEventSourceKey("src.expired_low"),
                priority: 10,
                interactionRequestId: new InteractionRequestId(702),
                preStartValidator: () => false)).Outcome);

        GameEventOrchestratorStepResult step = orchestrator.CompleteActiveEvent();
        Assert.True(step.IsSuccess);
        Assert.True(step.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(0, orchestrator.ExplorationInputLockCount);
        Assert.Equal(0, orchestrator.PendingEventCount);

        Assert.Equal(4, step.Decisions.Count);
        Assert.IsType<GameEventCompletedDecision>(step.Decisions[0]);

        GameEventDroppedDecision drop1 = Assert.IsType<GameEventDroppedDecision>(step.Decisions[1]);
        Assert.Equal("evt.expired_high", drop1.EventId);
        Assert.Equal(new InteractionRequestId(701), drop1.InteractionRequestId);
        Assert.Equal(GameEventDropReason.PreStartValidationFailed, drop1.Reason);

        GameEventDroppedDecision drop2 = Assert.IsType<GameEventDroppedDecision>(step.Decisions[2]);
        Assert.Equal("evt.expired_low", drop2.EventId);
        Assert.Equal(new InteractionRequestId(702), drop2.InteractionRequestId);
        Assert.Equal(GameEventDropReason.PreStartValidationFailed, drop2.Reason);

        ClearInputBufferDecision cleared = Assert.IsType<ClearInputBufferDecision>(step.Decisions[3]);
        Assert.Equal(ExplorationGameplayTags.InputBlockExploration, cleared.ReleasedTag);
    }

    [Fact]
    public void PreStartValidation_WhenIdleRequestFailsValidation_RejectsWithoutLockingAndAllowsStagedPendingInputToRelease()
    {
        var orchestrator = new GameEventOrchestrator();
        PendingExplorationInput staged = PendingExplorationInput.Investigate("signpost");
        Assert.True(orchestrator.StagePendingInput(staged).IsSuccess);

        var staleSource = new GameEventSourceKey("zone.already_consumed");
        var staleContact = new GameEventRequest(
            eventId: "zone.one_shot",
            sourceKey: staleSource,
            interactionRequestId: new InteractionRequestId(801),
            preStartValidator: () => false);

        GameEventOrchestratorStepResult arrived = orchestrator.ArbitrateStepArrival(staleContact);
        Assert.True(arrived.IsSuccess);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);

        Assert.Equal(2, arrived.Decisions.Count);
        GameEventRejectedDecision rejected = Assert.IsType<GameEventRejectedDecision>(arrived.Decisions[0]);
        Assert.Equal("zone.one_shot", rejected.EventId);
        Assert.Equal(staleSource, rejected.SourceKey);
        Assert.Equal(new InteractionRequestId(801), rejected.InteractionRequestId);
        Assert.Equal(GameEventRejectionReason.PreStartValidationFailed, rejected.Reason);

        PendingInputReleasedDecision released = Assert.IsType<PendingInputReleasedDecision>(arrived.Decisions[1]);
        Assert.Equal(staged, released.Input);

        // Failed idle submission did not occupy the source key.
        GameEventSubmissionResult validLater = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "zone.one_shot",
            sourceKey: staleSource,
            preStartValidator: () => true));
        Assert.Equal(GameEventSubmissionOutcome.Started, validLater.Outcome);
    }

    [Fact]
    public void OrchestratorGuardrails_BlocksReentrancyInValidator_AndExposesTrulyImmutableCollections()
    {
        var orchestrator = new GameEventOrchestrator();

        Assert.Throws<InvalidOperationException>(() =>
            orchestrator.SubmitEvent(new GameEventRequest(
                eventId: "evt.reentrant",
                sourceKey: new GameEventSourceKey("src.reentrant"),
                preStartValidator: () =>
                {
                    orchestrator.SubmitEvent(new GameEventRequest("evt.nested", new GameEventSourceKey("src.nested")));
                    return true;
                })));

        // Reentrancy guard resets cleanly after exception so orchestrator remains usable and unlocked.
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);

        GameEventSubmissionResult started = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.first",
            sourceKey: new GameEventSourceKey("src.first")));
        GameEventSubmissionResult queued = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "evt.second",
            sourceKey: new GameEventSourceKey("src.second")));

        Assert.False(started.Decisions is List<GameEventDecision>);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GameEventDecision>)started.Decisions).Clear());

        IReadOnlyList<QueuedGameEventSnapshot> pending = orchestrator.GetPendingEvents();
        Assert.False(pending is List<QueuedGameEventSnapshot>);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<QueuedGameEventSnapshot>)pending).Clear());

        GameEventOrchestratorStepResult step = orchestrator.CompleteActiveEvent();
        Assert.False(step.Decisions is List<GameEventDecision>);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GameEventDecision>)step.Decisions).Clear());
    }

    [Fact]
    public void OrchestrationNamespace_OnlyUsesInteractionRequestIdFromInteractionAssembly_AndHoldsNoSubsystemInstances()
    {
        Assembly rpgAssembly = typeof(GameEventOrchestrator).Assembly;
        Type[] orchestrationTypes = rpgAssembly
            .GetTypes()
            .Where(static t => string.Equals(t.Namespace, typeof(GameEventOrchestrator).Namespace, StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(orchestrationTypes);

        foreach (Type type in orchestrationTypes)
        {
            const BindingFlags allMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (FieldInfo field in type.GetFields(allMembers))
            {
                AssertAllowedInteractionDependency(field.FieldType, $"{type.Name}.{field.Name}");
            }

            foreach (PropertyInfo prop in type.GetProperties(allMembers))
            {
                AssertAllowedInteractionDependency(prop.PropertyType, $"{type.Name}.{prop.Name}");
            }

            foreach (MethodInfo method in type.GetMethods(allMembers))
            {
                AssertAllowedInteractionDependency(method.ReturnType, $"{type.Name}.{method.Name}()");
                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    AssertAllowedInteractionDependency(parameter.ParameterType, $"{type.Name}.{method.Name}({parameter.Name})");
                }
            }
        }
    }

    private static void AssertAllowedInteractionDependency(Type type, string memberLocation)
    {
        if (type.IsGenericType)
        {
            foreach (Type arg in type.GetGenericArguments())
            {
                AssertAllowedInteractionDependency(arg, memberLocation);
            }
        }

        if (type.HasElementType && type.GetElementType() is Type elementType)
        {
            AssertAllowedInteractionDependency(elementType, memberLocation);
        }

        string assemblyName = type.Assembly.GetName().Name ?? string.Empty;
        if (string.Equals(assemblyName, "Pal.Gameplay.Interaction", StringComparison.Ordinal))
        {
            Assert.True(
                type == typeof(InteractionRequestId),
                $"Orchestration member '{memberLocation}' must only reference InteractionRequestId from Pal.Gameplay.Interaction, found '{type.FullName}'.");
        }

        Assert.False(
            string.Equals(assemblyName, "Pal.Gameplay.Narrative", StringComparison.Ordinal),
            $"Orchestration member '{memberLocation}' must not reference Pal.Gameplay.Narrative.");
    }
}