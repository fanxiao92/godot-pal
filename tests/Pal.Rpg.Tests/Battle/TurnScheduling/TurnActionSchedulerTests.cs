using Pal.Rpg.Battle.TurnScheduling;
using Xunit;

namespace Pal.Rpg.Tests.Battle.TurnScheduling;

public sealed class TurnActionSchedulerTests
{
    [Fact]
    public void NewScheduler_StartsInIdleWithDefaultMaxSlotsAndNoSlots()
    {
        var scheduler = new TurnActionScheduler<string>();

        Assert.Equal(TurnActionScheduler<string>.DefaultMaxSlotsPerRound, scheduler.MaxSlotsPerRound);
        Assert.Equal(64, scheduler.MaxSlotsPerRound);
        Assert.Equal(TurnSchedulerState.Idle, scheduler.State);
        Assert.Equal(0, scheduler.RoundNumber);
        Assert.Null(scheduler.ActiveSlot);
        Assert.Equal(0, scheduler.TotalEnqueuedSlotsInRound);
        Assert.Equal(0, scheduler.PendingCount);
        Assert.Empty(scheduler.GetSlots());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void Constructor_NonPositiveMaxSlots_ThrowsArgumentOutOfRange(int invalidMaxSlots)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurnActionScheduler<string>(invalidMaxSlots));
    }

    [Fact]
    public void BeginRound_ValidInitialActionsWithRepeatedActor_EntersRunningAndAssignsMonotonicSlotIdsFromOne()
    {
        var scheduler = new TurnActionScheduler<string>();

        var error = scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "attack"),
            new TurnActionRequest<string>("enemy_1", "claw"),
            new TurnActionRequest<string>("hero_1", "second_strike"),
        ]);

        Assert.Equal(TurnScheduleError.None, error);
        Assert.Equal(TurnSchedulerState.Running, scheduler.State);
        Assert.Equal(1, scheduler.RoundNumber);
        Assert.Null(scheduler.ActiveSlot);
        Assert.Equal(3, scheduler.TotalEnqueuedSlotsInRound);
        Assert.Equal(3, scheduler.PendingCount);

        var slots = scheduler.GetSlots();
        Assert.Equal(3, slots.Count);
        Assert.Equal(new TurnActionSlot<string>(1, "hero_1", "attack", TurnActionSlotStatus.Pending), slots[0]);
        Assert.Equal(new TurnActionSlot<string>(2, "enemy_1", "claw", TurnActionSlotStatus.Pending), slots[1]);
        Assert.Equal(new TurnActionSlot<string>(3, "hero_1", "second_strike", TurnActionSlotStatus.Pending), slots[2]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BeginRound_InvalidRoundNumber_ReturnsInvalidRoundNumberWithoutMutatingState(int invalidRoundNumber)
    {
        var scheduler = new TurnActionScheduler<string>();

        var error = scheduler.BeginRound(invalidRoundNumber, [new TurnActionRequest<string>("hero_1", "attack")]);

        Assert.Equal(TurnScheduleError.InvalidRoundNumber, error);
        Assert.Equal(TurnSchedulerState.Idle, scheduler.State);
        Assert.Equal(0, scheduler.RoundNumber);
        Assert.Empty(scheduler.GetSlots());
    }

    [Fact]
    public void BeginRound_EmptyOrNullInitialActions_ReturnsEmptyInitialSlotsWithoutMutatingState()
    {
        var scheduler = new TurnActionScheduler<string>();

        Assert.Equal(TurnScheduleError.EmptyInitialSlots, scheduler.BeginRound(1, []));
        Assert.Equal(TurnScheduleError.EmptyInitialSlots, scheduler.BeginRound(1, null!));
        Assert.Equal(TurnSchedulerState.Idle, scheduler.State);
        Assert.Equal(0, scheduler.RoundNumber);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void BeginRound_EmptyActorId_ReturnsEmptyActorIdAtomically(string? blankActor)
    {
        var scheduler = new TurnActionScheduler<string>();

        var error = scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "attack"),
            new TurnActionRequest<string>(blankActor!, "bad"),
        ]);

        Assert.Equal(TurnScheduleError.EmptyActorId, error);
        Assert.Equal(TurnSchedulerState.Idle, scheduler.State);
        Assert.Equal(0, scheduler.TotalEnqueuedSlotsInRound);
        Assert.Empty(scheduler.GetSlots());
    }

    [Fact]
    public void BeginRound_ExceedingMaxSlotsPerRound_ReturnsSlotLimitExceededWithoutMutatingState()
    {
        var scheduler = new TurnActionScheduler<string>(maxSlotsPerRound: 2);

        var error = scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "a1"),
            new TurnActionRequest<string>("hero_2", "a2"),
            new TurnActionRequest<string>("hero_3", "a3"),
        ]);

        Assert.Equal(TurnScheduleError.SlotLimitExceeded, error);
        Assert.Equal(TurnSchedulerState.Idle, scheduler.State);
        Assert.Equal(0, scheduler.TotalEnqueuedSlotsInRound);
    }

    [Fact]
    public void BeginRound_WhileRunning_ReturnsInvalidStateWithoutResettingRound()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [new TurnActionRequest<string>("hero_1", "a1")]));

        var error = scheduler.BeginRound(2, [new TurnActionRequest<string>("hero_2", "a2")]);

        Assert.Equal(TurnScheduleError.InvalidState, error);
        Assert.Equal(TurnSchedulerState.Running, scheduler.State);
        Assert.Equal(1, scheduler.RoundNumber);
        Assert.Single(scheduler.GetSlots());
    }

    [Fact]
    public void NormalRoundLifecycle_TakeCompleteSkipRoundEndAcknowledgeAndStartNextRound()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "slash"),
            new TurnActionRequest<string>("enemy_1", "bite"),
        ]));

        // Taking slot 1 transitions it to Active and rejects overlapping take until completed/skipped.
        Assert.True(scheduler.TryTakeNextAction(out var slot1, out var err1));
        Assert.Equal(TurnScheduleError.None, err1);
        Assert.Equal(new TurnActionSlot<string>(1, "hero_1", "slash", TurnActionSlotStatus.Active), slot1);
        Assert.Equal(slot1, scheduler.ActiveSlot);
        Assert.Equal(1, scheduler.PendingCount);

        Assert.False(scheduler.TryTakeNextAction(out var overlapSlot, out var overlapErr));
        Assert.Equal(default, overlapSlot);
        Assert.Equal(TurnScheduleError.InvalidState, overlapErr);

        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        Assert.Null(scheduler.ActiveSlot);
        Assert.True(scheduler.TryGetSlot(1, out var completed1));
        Assert.Equal(TurnActionSlotStatus.Completed, completed1.Status);

        // No active slot -> CompleteCurrent/SkipCurrent return NoActiveSlot.
        Assert.Equal(TurnScheduleError.NoActiveSlot, scheduler.CompleteCurrent());
        Assert.Equal(TurnScheduleError.NoActiveSlot, scheduler.SkipCurrent());

        // Taking slot 2 and skipping it.
        Assert.True(scheduler.TryTakeNextAction(out var slot2, out var err2));
        Assert.Equal(TurnScheduleError.None, err2);
        Assert.Equal(new TurnActionSlot<string>(2, "enemy_1", "bite", TurnActionSlotStatus.Active), slot2);
        Assert.Equal(0, scheduler.PendingCount);

        Assert.Equal(TurnScheduleError.None, scheduler.SkipCurrent());
        Assert.Null(scheduler.ActiveSlot);
        Assert.True(scheduler.TryGetSlot(2, out var skipped2));
        Assert.Equal(TurnActionSlotStatus.Skipped, skipped2.Status);

        // No more pending slots -> returns false with None and transitions to RoundEndPending.
        Assert.False(scheduler.TryTakeNextAction(out var endSlot, out var endErr));
        Assert.Equal(default, endSlot);
        Assert.Equal(TurnScheduleError.None, endErr);
        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);

        // Calling TryTakeNextAction again in RoundEndPending returns InvalidState.
        Assert.False(scheduler.TryTakeNextAction(out _, out var afterEndErr));
        Assert.Equal(TurnScheduleError.InvalidState, afterEndErr);

        // First AcknowledgeRoundEnd succeeds; second returns RoundEndAlreadyAcknowledged.
        Assert.Equal(TurnScheduleError.None, scheduler.AcknowledgeRoundEnd());
        Assert.Equal(TurnSchedulerState.RoundCompleted, scheduler.State);
        Assert.Equal(TurnScheduleError.RoundEndAlreadyAcknowledged, scheduler.AcknowledgeRoundEnd());

        // Round 2 starts cleanly with slot IDs resetting to 1.
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(2, [new TurnActionRequest<string>("hero_2", "heal")]));
        Assert.Equal(TurnSchedulerState.Running, scheduler.State);
        Assert.Equal(2, scheduler.RoundNumber);
        Assert.Equal(1, scheduler.TotalEnqueuedSlotsInRound);
        Assert.True(scheduler.TryTakeNextAction(out var r2Slot, out var r2Err));
        Assert.Equal(TurnScheduleError.None, r2Err);
        Assert.Equal(new TurnActionSlot<string>(1, "hero_2", "heal", TurnActionSlotStatus.Active), r2Slot);
    }

    [Fact]
    public void IdleAndNonRoundEndStates_RejectSteppingCompleteSkipAndAcknowledge()
    {
        var scheduler = new TurnActionScheduler<string>();

        Assert.False(scheduler.TryTakeNextAction(out _, out var takeErr));
        Assert.Equal(TurnScheduleError.InvalidState, takeErr);
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.CompleteCurrent());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.SkipCurrent());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.AcknowledgeRoundEnd());
        Assert.False(scheduler.TryGetSlot(1, out _));

        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [new TurnActionRequest<string>("hero_1", "slash")]));
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.AcknowledgeRoundEnd());
    }

    [Fact]
    public void InsertNext_MultipleCallsInSameStep_ExecuteInFifoOrderImmediatelyAfterCurrentSlot()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "first"),
            new TurnActionRequest<string>("hero_2", "original_second"),
        ]));

        Assert.True(scheduler.TryTakeNextAction(out var slot1, out _));
        Assert.Equal(1, slot1.SlotId);

        // Two InsertNext calls while slot 1 is Active -> FIFO order (3 then 4) before slot 2.
        Assert.Equal(TurnScheduleError.None, scheduler.InsertNext(new TurnActionRequest<string>("boss", "counter_1"), out var id3));
        Assert.Equal(TurnScheduleError.None, scheduler.InsertNext(new TurnActionRequest<string>("boss", "counter_2"), out var id4));
        Assert.Equal(3, id3);
        Assert.Equal(4, id4);

        // Append queues after slot 2 at the tail.
        Assert.Equal(TurnScheduleError.None, scheduler.Append(new TurnActionRequest<string>("hero_3", "tail_bonus"), out var id5));
        Assert.Equal(5, id5);

        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        var executedOrder = new List<(int SlotId, string Payload)>();
        while (scheduler.TryTakeNextAction(out var next, out var err))
        {
            Assert.Equal(TurnScheduleError.None, err);
            executedOrder.Add((next.SlotId, next.Payload));
            Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        }

        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);
        Assert.Equal(
            [(3, "counter_1"), (4, "counter_2"), (2, "original_second"), (5, "tail_bonus")],
            executedOrder);
    }

    [Fact]
    public void InsertNext_BeforeFirstTakeAndAfterComplete_PreservesFifoBeforeRemainingPending()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "initial_1"),
            new TurnActionRequest<string>("hero_2", "initial_2"),
        ]));

        // Before taking any action, two InsertNext calls run FIFO before initial_1.
        Assert.Equal(TurnScheduleError.None, scheduler.InsertNext(new TurnActionRequest<string>("director", "opening_a"), out var openA));
        Assert.Equal(TurnScheduleError.None, scheduler.InsertNext(new TurnActionRequest<string>("director", "opening_b"), out var openB));
        Assert.Equal(3, openA);
        Assert.Equal(4, openB);

        Assert.True(scheduler.TryTakeNextAction(out var taken1, out _));
        Assert.Equal(3, taken1.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        // After completing opening_a (with no active slot), InsertNext runs before opening_b.
        Assert.Equal(TurnScheduleError.None, scheduler.InsertNext(new TurnActionRequest<string>("director", "follow_up"), out var followUp));
        Assert.Equal(5, followUp);

        var remaining = new List<int>();
        while (scheduler.TryTakeNextAction(out var next, out _))
        {
            remaining.Add(next.SlotId);
            Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        }

        Assert.Equal([5, 4, 1, 2], remaining);
    }

    [Fact]
    public void InsertNextAndAppend_ValidateStateEmptyActorIdAndMaxSlotsCap()
    {
        var scheduler = new TurnActionScheduler<string>(maxSlotsPerRound: 3);

        // Idle rejects both.
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.InsertNext(new TurnActionRequest<string>("hero_1", "x"), out var idleId));
        Assert.Equal(0, idleId);
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Append(new TurnActionRequest<string>("hero_1", "x"), out var idleAppendId));
        Assert.Equal(0, idleAppendId);

        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "a1"),
            new TurnActionRequest<string>("hero_2", "a2"),
        ]));

        // Blank actor rejected without consuming slot cap.
        Assert.Equal(TurnScheduleError.EmptyActorId, scheduler.InsertNext(new TurnActionRequest<string>("   ", "bad"), out var badId1));
        Assert.Equal(0, badId1);
        Assert.Equal(TurnScheduleError.EmptyActorId, scheduler.Append(new TurnActionRequest<string>("", "bad"), out var badId2));
        Assert.Equal(0, badId2);
        Assert.Equal(2, scheduler.TotalEnqueuedSlotsInRound);

        // 3rd slot hits cap; 4th is rejected with SlotLimitExceeded.
        Assert.Equal(TurnScheduleError.None, scheduler.Append(new TurnActionRequest<string>("hero_3", "a3"), out var id3));
        Assert.Equal(3, id3);
        Assert.Equal(TurnScheduleError.SlotLimitExceeded, scheduler.InsertNext(new TurnActionRequest<string>("hero_4", "a4"), out var over1));
        Assert.Equal(0, over1);
        Assert.Equal(TurnScheduleError.SlotLimitExceeded, scheduler.Append(new TurnActionRequest<string>("hero_4", "a4"), out var over2));
        Assert.Equal(0, over2);
        Assert.Equal(3, scheduler.TotalEnqueuedSlotsInRound);

        // Drain round to RoundEndPending -> InsertNext/Append rejected with InvalidState.
        while (scheduler.TryTakeNextAction(out _, out _))
        {
            Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        }

        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.InsertNext(new TurnActionRequest<string>("hero_1", "late"), out _));
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Append(new TurnActionRequest<string>("hero_1", "late"), out _));
    }

    [Fact]
    public void Cancel_OnlyAllowsPendingSlotsAndNeverReclaimsRoundSlotCap()
    {
        var scheduler = new TurnActionScheduler<string>(maxSlotsPerRound: 3);

        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Cancel(1));

        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "a1"),
            new TurnActionRequest<string>("enemy_1", "a2"),
            new TurnActionRequest<string>("hero_2", "a3"),
        ]));

        // Non-existent slot IDs return SlotNotFound.
        Assert.Equal(TurnScheduleError.SlotNotFound, scheduler.Cancel(0));
        Assert.Equal(TurnScheduleError.SlotNotFound, scheduler.Cancel(99));

        // Take slot 1 -> Active cannot be cancelled.
        Assert.True(scheduler.TryTakeNextAction(out var slot1, out _));
        Assert.Equal(1, slot1.SlotId);
        Assert.Equal(TurnScheduleError.SlotNotPending, scheduler.Cancel(1));

        // Cancel pending slot 2 -> succeeds, cannot cancel twice, and slot ID/capacity is NOT reclaimed!
        Assert.Equal(TurnScheduleError.None, scheduler.Cancel(2));
        Assert.Equal(TurnScheduleError.SlotNotPending, scheduler.Cancel(2));
        Assert.True(scheduler.TryGetSlot(2, out var cancelledSlot));
        Assert.Equal(TurnActionSlotStatus.Cancelled, cancelledSlot.Status);
        Assert.Equal(1, scheduler.PendingCount);
        Assert.Equal(3, scheduler.TotalEnqueuedSlotsInRound);
        Assert.Equal(TurnScheduleError.SlotLimitExceeded, scheduler.InsertNext(new TurnActionRequest<string>("hero_1", "bypass")));
        Assert.Equal(TurnScheduleError.SlotLimitExceeded, scheduler.Append(new TurnActionRequest<string>("hero_1", "bypass")));

        // Complete slot 1 -> Completed cannot be cancelled.
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        Assert.Equal(TurnScheduleError.SlotNotPending, scheduler.Cancel(1));

        // Next taken action skips cancelled slot 2 and yields slot 3, then skipping slot 3 forbids cancelling Skipped.
        Assert.True(scheduler.TryTakeNextAction(out var slot3, out _));
        Assert.Equal(3, slot3.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.SkipCurrent());
        Assert.Equal(TurnScheduleError.SlotNotPending, scheduler.Cancel(3));

        Assert.False(scheduler.TryTakeNextAction(out _, out var endErr));
        Assert.Equal(TurnScheduleError.None, endErr);
        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);
    }

    [Fact]
    public void CancelPendingByActor_CancelsOnlyTargetActorPendingSlotsAndPreservesCompletedAndActive()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.CancelPendingByActor("enemy_1", out var idleCount));
        Assert.Equal(0, idleCount);

        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("enemy_1", "act_1"),
            new TurnActionRequest<string>("enemy_1", "act_2"),
            new TurnActionRequest<string>("hero_1", "hero_act"),
            new TurnActionRequest<string>("enemy_1", "act_3"),
            new TurnActionRequest<string>("enemy_1", "act_4"),
        ]));

        // Blank actor rejected cleanly.
        Assert.Equal(TurnScheduleError.EmptyActorId, scheduler.CancelPendingByActor(" ", out var blankCount));
        Assert.Equal(0, blankCount);

        // Complete enemy_1 act_1, then take enemy_1 act_2 (Active).
        Assert.True(scheduler.TryTakeNextAction(out var s1, out _));
        Assert.Equal(1, s1.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        Assert.True(scheduler.TryTakeNextAction(out var s2, out _));
        Assert.Equal(2, s2.SlotId);

        // Cancel remaining pending slots for enemy_1 (slots 4 and 5) -> leaves slot 1 Completed, slot 2 Active, slot 3 Pending.
        Assert.Equal(TurnScheduleError.None, scheduler.CancelPendingByActor("enemy_1", out var cancelled));
        Assert.Equal(2, cancelled);
        Assert.Equal(1, scheduler.PendingCount);
        Assert.True(scheduler.TryGetSlot(1, out var check1));
        Assert.Equal(TurnActionSlotStatus.Completed, check1.Status);
        Assert.True(scheduler.TryGetSlot(2, out var check2));
        Assert.Equal(TurnActionSlotStatus.Active, check2.Status);
        Assert.True(scheduler.TryGetSlot(3, out var check3));
        Assert.Equal(TurnActionSlotStatus.Pending, check3.Status);
        Assert.True(scheduler.TryGetSlot(4, out var check4));
        Assert.Equal(TurnActionSlotStatus.Cancelled, check4.Status);
        Assert.True(scheduler.TryGetSlot(5, out var check5));
        Assert.Equal(TurnActionSlotStatus.Cancelled, check5.Status);

        // Calling again when actor has 0 remaining pending slots returns None with count 0.
        Assert.Equal(TurnScheduleError.None, scheduler.CancelPendingByActor("enemy_1", out var secondCount));
        Assert.Equal(0, secondCount);

        // Complete slot 2 -> only slot 3 executes -> RoundEndPending.
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        Assert.True(scheduler.TryTakeNextAction(out var s3, out _));
        Assert.Equal(3, s3.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        Assert.False(scheduler.TryTakeNextAction(out _, out var endErr));
        Assert.Equal(TurnScheduleError.None, endErr);
        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);
    }

    [Fact]
    public void WaitAndResume_AfterFirstActionOfTwoActionActor_AllowsQueueMutationAndNeverReplaysCompletedAction()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "action_1"),
            new TurnActionRequest<string>("enemy_dead", "doomed_action"),
            new TurnActionRequest<string>("hero_1", "action_2"),
        ]));

        // Complete hero_1's 1st action.
        Assert.True(scheduler.TryTakeNextAction(out var act1, out _));
        Assert.Equal(1, act1.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        // Enter Waiting between actions (no active slot).
        Assert.Equal(TurnScheduleError.None, scheduler.Wait());
        Assert.Equal(TurnSchedulerState.Waiting, scheduler.State);
        Assert.Equal(TurnScheduleError.AlreadyWaiting, scheduler.Wait());

        // Stepping, completing, skipping, acknowledging, and BeginRound are blocked while Waiting.
        Assert.False(scheduler.TryTakeNextAction(out _, out var takeErr));
        Assert.Equal(TurnScheduleError.InvalidState, takeErr);
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.CompleteCurrent());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.SkipCurrent());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.AcknowledgeRoundEnd());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.BeginRound(2, [new TurnActionRequest<string>("hero_1", "x")]));

        // Queue mutations ARE allowed while Waiting: revoke defeated enemy, insert follow-up, append bonus.
        Assert.Equal(TurnScheduleError.None, scheduler.CancelPendingByActor("enemy_dead", out var cancelledCount));
        Assert.Equal(1, cancelledCount);
        Assert.Equal(TurnScheduleError.None, scheduler.InsertNext(new TurnActionRequest<string>("director", "phase_trigger"), out var triggerId));
        Assert.Equal(TurnScheduleError.None, scheduler.Append(new TurnActionRequest<string>("hero_2", "tail_heal"), out var tailId));
        Assert.Equal(4, triggerId);
        Assert.Equal(5, tailId);

        // Resume returns to Running; slot 1 is STILL Completed and NEVER re-executed!
        Assert.Equal(TurnScheduleError.None, scheduler.Resume());
        Assert.Equal(TurnSchedulerState.Running, scheduler.State);
        Assert.Equal(TurnScheduleError.NotWaiting, scheduler.Resume());
        Assert.True(scheduler.TryGetSlot(1, out var slot1AfterResume));
        Assert.Equal(TurnActionSlotStatus.Completed, slot1AfterResume.Status);

        // Next actions execute in exact expected order: director trigger (4), hero_1's 2nd action (3, skipped), hero_2 tail (5).
        Assert.True(scheduler.TryTakeNextAction(out var next1, out _));
        Assert.Equal(4, next1.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        Assert.True(scheduler.TryTakeNextAction(out var next2, out _));
        Assert.Equal(3, next2.SlotId);
        Assert.Equal("hero_1", next2.ActorId);
        Assert.Equal("action_2", next2.Payload);
        Assert.Equal(TurnScheduleError.None, scheduler.SkipCurrent());

        Assert.True(scheduler.TryTakeNextAction(out var next3, out _));
        Assert.Equal(5, next3.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        Assert.False(scheduler.TryTakeNextAction(out _, out var roundEndErr));
        Assert.Equal(TurnScheduleError.None, roundEndErr);
        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);
    }

    [Fact]
    public void WaitAndResume_WhileSlotIsActive_PreservesActiveSlotForExternalDecisionThenAllowsCompleteOrSkip()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "action_1"),
            new TurnActionRequest<string>("hero_1", "action_2_needs_retarget"),
            new TurnActionRequest<string>("enemy_2", "counter"),
        ]));

        // Complete 1st action, then take 2nd action (Active) and suspend for external retarget decision.
        Assert.True(scheduler.TryTakeNextAction(out _, out _));
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        Assert.True(scheduler.TryTakeNextAction(out var act2, out _));
        Assert.Equal(2, act2.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.Wait());
        Assert.Equal(TurnSchedulerState.Waiting, scheduler.State);
        Assert.Equal(act2, scheduler.ActiveSlot);

        // CompleteCurrent / SkipCurrent / TryTakeNextAction blocked during Waiting even with an active slot.
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.CompleteCurrent());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.SkipCurrent());
        Assert.False(scheduler.TryTakeNextAction(out _, out var takeErr));
        Assert.Equal(TurnScheduleError.InvalidState, takeErr);

        // Active slot still cannot be cancelled; pending slot 3 CAN be cancelled during Waiting.
        Assert.Equal(TurnScheduleError.SlotNotPending, scheduler.Cancel(2));
        Assert.Equal(TurnScheduleError.None, scheduler.Cancel(3));

        // Resume preserves active slot 2 without replaying slot 1, and now CompleteCurrent succeeds.
        Assert.Equal(TurnScheduleError.None, scheduler.Resume());
        Assert.Equal(act2, scheduler.ActiveSlot);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        Assert.Null(scheduler.ActiveSlot);

        Assert.False(scheduler.TryTakeNextAction(out _, out var endErr));
        Assert.Equal(TurnScheduleError.None, endErr);
        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);
    }

    [Fact]
    public void WaitAndResume_InNonRunningStates_ReturnExplicitErrorCodes()
    {
        var scheduler = new TurnActionScheduler<string>();

        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Wait());
        Assert.Equal(TurnScheduleError.NotWaiting, scheduler.Resume());

        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [new TurnActionRequest<string>("hero_1", "a1")]));
        Assert.True(scheduler.TryTakeNextAction(out _, out _));
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        Assert.False(scheduler.TryTakeNextAction(out _, out _));
        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);

        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Wait());
        Assert.Equal(TurnScheduleError.NotWaiting, scheduler.Resume());

        Assert.Equal(TurnScheduleError.None, scheduler.AcknowledgeRoundEnd());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Wait());
        Assert.Equal(TurnScheduleError.NotWaiting, scheduler.Resume());
    }

    [Fact]
    public void TerminateEarly_FromRunning_StopsRemainingPendingSlotsNeverEntersRoundEndAndAllowsNewRound()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.TerminateEarly());

        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "fatal_blow"),
            new TurnActionRequest<string>("enemy_1", "never_runs"),
            new TurnActionRequest<string>("hero_2", "never_runs_either"),
        ]));

        Assert.True(scheduler.TryTakeNextAction(out var slot1, out _));
        Assert.Equal(1, slot1.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        Assert.Equal(TurnScheduleError.None, scheduler.TerminateEarly());
        Assert.Equal(TurnSchedulerState.Terminated, scheduler.State);
        Assert.Null(scheduler.ActiveSlot);

        // Remaining pending slots are never executed and normal round-end settlement is blocked.
        Assert.False(scheduler.TryTakeNextAction(out _, out var takeErr));
        Assert.Equal(TurnScheduleError.InvalidState, takeErr);
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.AcknowledgeRoundEnd());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.CompleteCurrent());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.SkipCurrent());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Wait());
        Assert.Equal(TurnScheduleError.NotWaiting, scheduler.Resume());
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.InsertNext(new TurnActionRequest<string>("hero_1", "x")));
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Append(new TurnActionRequest<string>("hero_1", "x")));
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.Cancel(2));
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.CancelPendingByActor("enemy_1", out var cancelled));
        Assert.Equal(0, cancelled);
        Assert.Equal(TurnScheduleError.InvalidState, scheduler.TerminateEarly());

        // Starting a fresh round after Terminated is allowed and resets slot IDs from 1.
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [new TurnActionRequest<string>("hero_1", "new_battle")]));
        Assert.Equal(TurnSchedulerState.Running, scheduler.State);
        Assert.Equal(1, scheduler.RoundNumber);
        Assert.True(scheduler.TryTakeNextAction(out var freshSlot, out var freshErr));
        Assert.Equal(TurnScheduleError.None, freshErr);
        Assert.Equal(new TurnActionSlot<string>(1, "hero_1", "new_battle", TurnActionSlotStatus.Active), freshSlot);
    }

    [Theory]
    [InlineData(TurnSchedulerState.Waiting)]
    [InlineData(TurnSchedulerState.RoundEndPending)]
    public void TerminateEarly_FromWaitingOrRoundEndPending_TransitionsDirectlyToTerminated(TurnSchedulerState sourceState)
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "a1"),
            new TurnActionRequest<string>("enemy_1", "a2"),
        ]));

        if (sourceState == TurnSchedulerState.Waiting)
        {
            Assert.True(scheduler.TryTakeNextAction(out _, out _));
            Assert.Equal(TurnScheduleError.None, scheduler.Wait());
        }
        else
        {
            while (scheduler.TryTakeNextAction(out _, out _))
            {
                Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
            }
        }

        Assert.Equal(sourceState, scheduler.State);
        Assert.Equal(TurnScheduleError.None, scheduler.TerminateEarly());
        Assert.Equal(TurnSchedulerState.Terminated, scheduler.State);
        Assert.Null(scheduler.ActiveSlot);
        Assert.DoesNotContain(scheduler.GetSlots(), s => s.Status == TurnActionSlotStatus.Active);
        if (sourceState == TurnSchedulerState.Waiting)
        {
            Assert.True(scheduler.TryGetSlot(1, out var cancelledActiveSlot));
            Assert.Equal(TurnActionSlotStatus.Cancelled, cancelledActiveSlot.Status);
            Assert.True(scheduler.TryGetSlot(2, out var untouchedPendingSlot));
            Assert.Equal(TurnActionSlotStatus.Pending, untouchedPendingSlot.Status);
        }

        Assert.Equal(TurnScheduleError.InvalidState, scheduler.AcknowledgeRoundEnd());
    }

    [Fact]
    public void TerminateEarly_WhileSlotIsActiveInRunning_CancelsActiveSlotPreservesCompletedAndSkippedAndLeavesPendingStopped()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "a1_complete"),
            new TurnActionRequest<string>("hero_2", "a2_skip"),
            new TurnActionRequest<string>("enemy_1", "a3_in_flight"),
            new TurnActionRequest<string>("enemy_2", "a4_remaining_pending"),
        ]));

        // Slot 1 -> Completed
        Assert.True(scheduler.TryTakeNextAction(out var slot1, out _));
        Assert.Equal(1, slot1.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());

        // Slot 2 -> Skipped
        Assert.True(scheduler.TryTakeNextAction(out var slot2, out _));
        Assert.Equal(2, slot2.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.SkipCurrent());

        // Slot 3 -> Active (in Running state)
        Assert.True(scheduler.TryTakeNextAction(out var slot3, out _));
        Assert.Equal(3, slot3.SlotId);
        Assert.Equal(TurnActionSlotStatus.Active, slot3.Status);
        Assert.Equal(slot3, scheduler.ActiveSlot);
        Assert.Equal(1, scheduler.PendingCount);

        // TerminateEarly while slot 3 is Active
        Assert.Equal(TurnScheduleError.None, scheduler.TerminateEarly());
        Assert.Equal(TurnSchedulerState.Terminated, scheduler.State);
        Assert.Null(scheduler.ActiveSlot);
        Assert.Equal(1, scheduler.PendingCount);

        var slots = scheduler.GetSlots();
        Assert.DoesNotContain(slots, s => s.Status == TurnActionSlotStatus.Active);
        Assert.Equal(TurnActionSlotStatus.Completed, slots[0].Status);
        Assert.Equal(TurnActionSlotStatus.Skipped, slots[1].Status);
        Assert.Equal(TurnActionSlotStatus.Cancelled, slots[2].Status);
        Assert.Equal(TurnActionSlotStatus.Pending, slots[3].Status);
        Assert.False(scheduler.TryTakeNextAction(out _, out var err));
        Assert.Equal(TurnScheduleError.InvalidState, err);
    }

    [Fact]
    public void TerminateEarly_WhileSlotIsActiveInWaiting_CancelsActiveSlotPreservesCompletedAndSkippedAndLeavesPendingStopped()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("hero_1", "a1_complete"),
            new TurnActionRequest<string>("hero_2", "a2_skip"),
            new TurnActionRequest<string>("enemy_1", "a3_waiting_active"),
            new TurnActionRequest<string>("enemy_2", "a4_remaining_pending"),
        ]));

        Assert.True(scheduler.TryTakeNextAction(out _, out _));
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        Assert.True(scheduler.TryTakeNextAction(out _, out _));
        Assert.Equal(TurnScheduleError.None, scheduler.SkipCurrent());
        Assert.True(scheduler.TryTakeNextAction(out var slot3, out _));
        Assert.Equal(3, slot3.SlotId);
        Assert.Equal(TurnScheduleError.None, scheduler.Wait());
        Assert.Equal(TurnSchedulerState.Waiting, scheduler.State);
        Assert.Equal(slot3, scheduler.ActiveSlot);

        Assert.Equal(TurnScheduleError.None, scheduler.TerminateEarly());
        Assert.Equal(TurnSchedulerState.Terminated, scheduler.State);
        Assert.Null(scheduler.ActiveSlot);
        Assert.Equal(1, scheduler.PendingCount);

        var slots = scheduler.GetSlots();
        Assert.DoesNotContain(slots, s => s.Status == TurnActionSlotStatus.Active);
        Assert.Equal(TurnActionSlotStatus.Completed, slots[0].Status);
        Assert.Equal(TurnActionSlotStatus.Skipped, slots[1].Status);
        Assert.Equal(TurnActionSlotStatus.Cancelled, slots[2].Status);
        Assert.Equal(TurnActionSlotStatus.Pending, slots[3].Status);
    }

    [Fact]
    public void TerminateEarly_FromRoundCompleted_ReturnsInvalidState()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [new TurnActionRequest<string>("hero_1", "a1")]));
        Assert.True(scheduler.TryTakeNextAction(out _, out _));
        Assert.Equal(TurnScheduleError.None, scheduler.CompleteCurrent());
        Assert.False(scheduler.TryTakeNextAction(out _, out _));
        Assert.Equal(TurnScheduleError.None, scheduler.AcknowledgeRoundEnd());

        Assert.Equal(TurnScheduleError.InvalidState, scheduler.TerminateEarly());
        Assert.Equal(TurnSchedulerState.RoundCompleted, scheduler.State);
    }

    [Fact]
    public void CancelAllInitialSlotsBeforeFirstTake_TransitionsCleanlyToRoundEndPending()
    {
        var scheduler = new TurnActionScheduler<string>();
        Assert.Equal(TurnScheduleError.None, scheduler.BeginRound(1, [
            new TurnActionRequest<string>("enemy_1", "a1"),
            new TurnActionRequest<string>("enemy_1", "a2"),
        ]));

        Assert.Equal(TurnScheduleError.None, scheduler.CancelPendingByActor("enemy_1", out var cancelled));
        Assert.Equal(2, cancelled);
        Assert.Equal(0, scheduler.PendingCount);

        Assert.False(scheduler.TryTakeNextAction(out var slot, out var err));
        Assert.Equal(default, slot);
        Assert.Equal(TurnScheduleError.None, err);
        Assert.Equal(TurnSchedulerState.RoundEndPending, scheduler.State);
        Assert.Equal(TurnScheduleError.None, scheduler.AcknowledgeRoundEnd());
        Assert.Equal(TurnSchedulerState.RoundCompleted, scheduler.State);
    }
}
