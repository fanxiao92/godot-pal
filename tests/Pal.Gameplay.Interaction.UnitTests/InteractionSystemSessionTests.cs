using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemSessionTests
{
    private static readonly InteractorId PlayerA = InteractorId.Parse("Player_A");
    private static readonly InteractorId PlayerB = InteractorId.Parse("Player_B");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Elder");
    private static readonly InteractableId SwitchId = InteractableId.Parse("Lever_01");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");
    private static readonly InteractionOptionId PullId = InteractionOptionId.Parse("Pull");

    [Fact]
    public void ExternalSession_EmitsStrictFifoEvents_HoldsOccupancyUntilCompleted_ThenAllowsNextApproval()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual, 0, InteractionCompletionMode.External)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual, 0, InteractionCompletionMode.External)])).IsSuccess);

        var req1 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        var req2 = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        Assert.True(req1.IsSuccess);
        Assert.True(req2.IsSuccess);

        var timeline = new List<string>();
        using var reqSub = system.SubscribeRequestChanged(e =>
            timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var sessSub = system.SubscribeSessionChanged(e =>
            timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));

        var approve1 = system.ApproveRequest(req1.RequestId);
        Assert.True(approve1.IsSuccess);
        Assert.Equal(InteractionSessionStatus.Active, approve1.Value!.Status);
        Assert.Equal(["Req:1:Pending->Approved", "Sess:1:->Active"], timeline);

        // Interactor is occupied; approving req2 returns InteractorBusy
        Assert.Equal(InteractionFailureReason.InteractorBusy, system.ApproveRequest(req2.RequestId).FailureReason);

        // Complete session 1 -> releases occupancy and emits SessionChanged(Active->Completed)
        var completed = system.CompleteSession(approve1.Value.SessionId);
        Assert.True(completed.IsSuccess);
        Assert.Equal(InteractionSessionStatus.Completed, completed.Value!.Status);
        Assert.True(completed.Value.IsTerminal);
        Assert.False(system.HasActiveSession(PlayerA));
        Assert.Equal(0, system.ActiveSessionCount);
        Assert.True(system.TryGetSession(approve1.Value.SessionId, out var stored));
        Assert.Equal(InteractionSessionStatus.Completed, stored.Status);

        // Now req2 can be approved and gets monotonic SessionId(2)
        var approve2 = system.ApproveRequest(req2.RequestId);
        Assert.True(approve2.IsSuccess);
        Assert.Equal(new InteractionSessionId(2UL), approve2.Value!.SessionId);
        Assert.Equal(
            [
                "Req:1:Pending->Approved",
                "Sess:1:->Active",
                "Sess:1:Active->Completed",
                "Req:2:Pending->Approved",
                "Sess:2:->Active",
            ],
            timeline);
    }

    [Fact]
    public void ImmediateSession_CompletesSynchronously_EmitsStrictFifoEvents_ReleasesOccupancy_AndRejectsLateCalls()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(SwitchId, [new InteractionOptionSpec(PullId, InteractionTriggerSources.Both, 0, InteractionCompletionMode.Immediate)])).IsSuccess);

        var req = system.RequestInteraction(PlayerA, SwitchId, InteractionSource.Manual);
        Assert.True(req.IsSuccess);

        var timeline = new List<string>();
        bool? activeDuringReqApproved = null;
        bool? activeDuringSessStarted = null;
        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            activeDuringReqApproved = system.HasActiveSession(PlayerA);
            timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");
        });
        using var sessSub = system.SubscribeSessionChanged(e =>
        {
            if (e.CurrentStatus == InteractionSessionStatus.Active)
            {
                activeDuringSessStarted = system.HasActiveSession(PlayerA);
            }

            timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");
        });

        var approved = system.ApproveRequest(req.RequestId);
        Assert.True(approved.IsSuccess);
        var session = approved.Value!;
        Assert.Equal(new InteractionSessionId(1UL), session.SessionId);
        Assert.Equal(InteractionCompletionMode.Immediate, session.CompletionMode);
        Assert.Equal(InteractionSessionStatus.Completed, session.Status);
        Assert.True(session.IsTerminal);

        // Occupancy was already released before callbacks ran
        Assert.False(activeDuringReqApproved);
        Assert.False(activeDuringSessStarted);
        Assert.False(system.HasActiveSession(PlayerA));
        Assert.Equal(0, system.ActiveSessionCount);

        Assert.Equal(
            [
                "Req:1:Pending->Approved",
                "Sess:1:->Active",
                "Sess:1:Active->Completed",
            ],
            timeline);

        // Late CompleteSession / CancelSession on already-completed Immediate session safely fail
        var lateComplete = system.CompleteSession(session.SessionId);
        var lateCancel = system.CancelSession(session.SessionId, "TooLate");
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, lateComplete.FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, lateCancel.FailureReason);
        Assert.Equal(3, timeline.Count);

        // Interactor can immediately start another session and gets SessionId(2)
        var req2 = system.RequestInteraction(PlayerA, SwitchId, InteractionSource.Manual);
        Assert.True(req2.IsSuccess);
        Assert.Equal(new InteractionRequestId(2UL), req2.RequestId);
        var approved2 = system.ApproveRequest(req2.RequestId);
        Assert.True(approved2.IsSuccess);
        Assert.Equal(new InteractionSessionId(2UL), approved2.Value!.SessionId);
    }

    [Fact]
    public void ConcurrentInteractors_HoldIndependentActiveSessions_WithoutLockingEachOther()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)])).IsSuccess);

        var reqA = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        var reqB = system.RequestInteraction(PlayerB, NpcId, InteractionSource.Manual);
        var sessA = system.ApproveRequest(reqA.RequestId);
        var sessB = system.ApproveRequest(reqB.RequestId);

        Assert.True(sessA.IsSuccess);
        Assert.True(sessB.IsSuccess);
        Assert.Equal(2, system.ActiveSessionCount);
        Assert.True(system.TryGetActiveSession(PlayerA, out var activeA));
        Assert.True(system.TryGetActiveSession(PlayerB, out var activeB));
        Assert.Equal(sessA.Value!.SessionId, activeA.SessionId);
        Assert.Equal(sessB.Value!.SessionId, activeB.SessionId);

        // Completing PlayerA does not disturb PlayerB
        Assert.True(system.CompleteSession(sessA.Value.SessionId).IsSuccess);
        Assert.False(system.HasActiveSession(PlayerA));
        Assert.True(system.HasActiveSession(PlayerB));
        Assert.Equal(1, system.ActiveSessionCount);

        // PlayerA can start a new session while PlayerB is still active
        var reqA2 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        var sessA2 = system.ApproveRequest(reqA2.RequestId);
        Assert.True(sessA2.IsSuccess);
        Assert.Equal(2, system.ActiveSessionCount);
    }

    [Fact]
    public void LosingFocusOrHidingDynamicOptions_NeverInterruptsActiveSession()
    {
        var system = new InteractionSystem();
        var showOptions = true;
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both)]),
            _ => showOptions ? [new InteractionOption(TalkId, 10, InteractionCompletionMode.External)] : []).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)])).IsSuccess);

        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(NpcId)]).IsSuccess);
        var req = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        var sess = system.ApproveRequest(req.RequestId);
        Assert.True(sess.IsSuccess);

        var sessionEvents = new List<InteractionSessionChangedEvent>();
        using var sub = system.SubscribeSessionChanged(sessionEvents.Add);

        // Player turns away / clears focus / switches focus / target dynamically hides options
        showOptions = false;
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId)]).IsSuccess);
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, []).IsSuccess);
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Contact, []).IsSuccess);

        Assert.Empty(sessionEvents);
        Assert.True(system.TryGetActiveSession(PlayerA, out var stillActive));
        Assert.Equal(sess.Value!.SessionId, stillActive.SessionId);
        Assert.Equal(InteractionSessionStatus.Active, stillActive.Status);
    }

    [Fact]
    public void CancelSessionAndReRequest_IssuesNewMonotonicHandles_AndStaleCallbacksNeverAffectNewSession()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)])).IsSuccess);

        // Invalid / unknown session IDs return SessionNotFound; invalid query handles return false
        Assert.False(system.TryGetSession(InteractionSessionId.Invalid, out _));
        Assert.False(system.TryGetSession(new InteractionSessionId(99UL), out _));
        Assert.False(system.HasActiveSession(InteractorId.Invalid));
        Assert.False(system.TryGetActiveSession(InteractorId.Invalid, out _));
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CompleteSession(InteractionSessionId.Invalid).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CompleteSession(new InteractionSessionId(99UL)).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CancelSession(InteractionSessionId.Invalid, "x").FailureReason);
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CancelSession(new InteractionSessionId(99UL), "x").FailureReason);

        var sessionEventCount = 0;
        Action<InteractionSessionChangedEvent> directHandler = _ => sessionEventCount++;
        system.SessionChanged += directHandler;
        var req1 = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        var sess1 = system.ApproveRequest(req1.RequestId);
        Assert.True(sess1.IsSuccess);
        Assert.Equal(1, sessionEventCount);
        system.SessionChanged -= directHandler;
        Assert.Equal(new InteractionRequestId(1UL), req1.RequestId);
        Assert.Equal(new InteractionSessionId(1UL), sess1.Value!.SessionId);

        // Cancel session 1 -> immediately re-request and approve same (Interactor, Target, Option)
        var cancelled = system.CancelSession(sess1.Value.SessionId, "InterruptedByHit");
        Assert.True(cancelled.IsSuccess);
        Assert.Equal(InteractionSessionStatus.Cancelled, cancelled.Value!.Status);
        Assert.Equal("InterruptedByHit", cancelled.Value.Reason);
        Assert.False(system.HasActiveSession(PlayerA));

        var req2 = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        Assert.True(req2.IsSuccess);
        Assert.False(req2.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(2UL), req2.RequestId);

        var sess2 = system.ApproveRequest(req2.RequestId);
        Assert.True(sess2.IsSuccess);
        Assert.Equal(new InteractionSessionId(2UL), sess2.Value!.SessionId);

        var reqEvents = new List<InteractionRequestChangedEvent>();
        var sessEvents = new List<InteractionSessionChangedEvent>();
        using var reqSub = system.SubscribeRequestChanged(reqEvents.Add);
        using var sessSub = system.SubscribeSessionChanged(sessEvents.Add);

        // Late stale callbacks referencing old RequestId(1) or old SessionId(1) are rejected with zero side effects
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.ApproveRequest(req1.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.DenyRequest(req1.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.CancelRequest(req1.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CompleteSession(sess1.Value.SessionId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CancelSession(sess1.Value.SessionId, "stale").FailureReason);

        Assert.Empty(reqEvents);
        Assert.Empty(sessEvents);

        // New session 2 remains Active and completely unaffected
        Assert.True(system.TryGetActiveSession(PlayerA, out var active));
        Assert.Equal(sess2.Value.SessionId, active.SessionId);
        Assert.Equal(InteractionSessionStatus.Active, active.Status);
    }

    [Fact]
    public void EventReentrancy_DeliversFifoOrder_AndTripsBoundedLimitWithCleanRecovery()
    {
        var system = new InteractionSystem(maxReentrancyRounds: 4);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)])).IsSuccess);

        var req1 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        var req2 = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        var sess1 = system.ApproveRequest(req1.RequestId);
        Assert.True(sess1.IsSuccess);

        var log = new List<string>();
        using var reqSub = system.SubscribeRequestChanged(e =>
            log.Add($"Req:{e.RequestId.Value}:{e.CurrentStatus}"));
        using var sessSub = system.SubscribeSessionChanged(e =>
        {
            log.Add($"Sess:{e.SessionId.Value}:{e.CurrentStatus}");
            if (e.SessionId == sess1.Value!.SessionId && e.CurrentStatus == InteractionSessionStatus.Completed)
            {
                // Reentrantly approve queued req2 inside completion callback
                var next = system.ApproveRequest(req2.RequestId);
                Assert.True(next.IsSuccess);
            }
        });

        Assert.True(system.CompleteSession(sess1.Value!.SessionId).IsSuccess);
        Assert.Equal(["Sess:1:Completed", "Req:2:Approved", "Sess:2:Active"], log);

        // Now test runaway reentrancy cycle -> trips InteractionReentrancyLimitExceededException
        Assert.True(system.CompleteSession(new InteractionSessionId(2UL)).IsSuccess);
        reqSub.Dispose();
        sessSub.Dispose();

        var cycleActive = true;
        Action<InteractionRequestChangedEvent> cyclicHandler = e =>
        {
            if (cycleActive && e.CurrentStatus == InteractionRequestStatus.Pending)
            {
                system.CancelRequest(e.RequestId, "loop");
            }
            else if (cycleActive && e.CurrentStatus == InteractionRequestStatus.Cancelled)
            {
                system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
            }
        };

        system.RequestChanged += cyclicHandler;
        try
        {
            var ex = Assert.Throws<InteractionReentrancyLimitExceededException>(
                () => system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual));
            Assert.Equal(4, ex.MaxRounds);
            Assert.NotEmpty(ex.InvolvedTargets);
        }
        finally
        {
            cycleActive = false;
            system.RequestChanged -= cyclicHandler;
        }

        // System recovers cleanly after reentrancy exception
        var postEvents = new List<InteractionRequestChangedEvent>();
        using var postSub = system.SubscribeRequestChanged(postEvents.Add);
        var fresh = system.RequestInteraction(PlayerB, NpcId, InteractionSource.Manual);
        Assert.True(fresh.IsSuccess);
        Assert.Single(postEvents);
    }

    [Fact]
    public void InteractionRequestResult_ValidatesArguments_AndConvertsToGenericResult()
    {
        Assert.Throws<ArgumentNullException>(() => InteractionRequestResult.Success(null!));

        var invalidReq = new InteractionRequest(
            InteractionRequestId.Invalid,
            PlayerA,
            ChestId,
            OpenId,
            InteractionSource.Manual,
            InteractionCompletionMode.External,
            InteractionRequestStatus.Pending);
        Assert.Throws<ArgumentException>(() => InteractionRequestResult.Success(invalidReq));

        var validReq = invalidReq with { RequestId = new InteractionRequestId(7UL) };
        var ok = InteractionRequestResult.Success(validReq, wasDeduplicated: true, message: "reused");
        var okGeneric = ok.ToResult();
        Assert.True(okGeneric.IsSuccess);
        Assert.Equal(validReq, okGeneric.Value);
        Assert.Equal("reused", okGeneric.Message);

        var fail = InteractionRequestResult.Failure(InteractionFailureReason.NoFocus, "none");
        var failGeneric = fail.ToResult();
        Assert.True(failGeneric.IsFailure);
        Assert.Equal(InteractionFailureReason.NoFocus, failGeneric.FailureReason);
        Assert.Equal("none", failGeneric.Message);
    }
}