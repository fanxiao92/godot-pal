using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemRequestResolutionTests
{
    private static readonly InteractorId PlayerA = InteractorId.Parse("Player_A");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Elder");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");

    [Fact]
    public void ApproveDenyCancel_RejectInvalidAndUnknownRequestIdsWithZeroSideEffects()
    {
        var system = new InteractionSystem();
        var reqEvents = new List<InteractionRequestChangedEvent>();
        var sessEvents = new List<InteractionSessionChangedEvent>();
        using var reqSub = system.SubscribeRequestChanged(reqEvents.Add);
        using var sessSub = system.SubscribeSessionChanged(sessEvents.Add);

        var unknownId = new InteractionRequestId(42UL);

        Assert.Equal(InteractionFailureReason.RequestNotFound, system.ApproveRequest(InteractionRequestId.Invalid).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.ApproveRequest(unknownId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.DenyRequest(InteractionRequestId.Invalid, "bad").FailureReason);
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.DenyRequest(unknownId, "bad").FailureReason);
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.CancelRequest(InteractionRequestId.Invalid, "bad").FailureReason);
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.CancelRequest(unknownId, "bad").FailureReason);

        Assert.Empty(reqEvents);
        Assert.Empty(sessEvents);
        Assert.Equal(0, system.ActiveSessionCount);
    }

    [Fact]
    public void ApproveRequest_StartsAtMostOneSession_AndTerminalRequestRejectsRepeatedResolution()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)])).IsSuccess);

        var reqRes = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(reqRes.IsSuccess);

        var reqEvents = new List<InteractionRequestChangedEvent>();
        var sessEvents = new List<InteractionSessionChangedEvent>();
        using var reqSub = system.SubscribeRequestChanged(reqEvents.Add);
        using var sessSub = system.SubscribeSessionChanged(sessEvents.Add);

        var approve = system.ApproveRequest(reqRes.RequestId);
        Assert.True(approve.IsSuccess);
        var session = approve.Value!;
        Assert.Equal(new InteractionSessionId(1UL), session.SessionId);
        Assert.Equal(reqRes.RequestId, session.RequestId);
        Assert.Equal(PlayerA, session.InteractorId);
        Assert.Equal(ChestId, session.InteractableId);
        Assert.Equal(OpenId, session.OptionId);
        Assert.Equal(InteractionSource.Manual, session.Source);
        Assert.Equal(InteractionCompletionMode.External, session.CompletionMode);
        Assert.Equal(InteractionSessionStatus.Active, session.Status);
        Assert.True(session.IsActive);
        Assert.False(session.IsTerminal);

        Assert.Equal(0, system.PendingRequestCount);
        Assert.Equal(1, system.ActiveSessionCount);
        Assert.True(system.HasActiveSession(PlayerA));
        Assert.True(system.TryGetActiveSession(PlayerA, out var active));
        Assert.Equal(session, active);
        Assert.True(system.TryGetSession(session.SessionId, out var storedSession));
        Assert.Equal(session, storedSession);

        Assert.True(system.TryGetRequest(reqRes.RequestId, out var approvedReq));
        Assert.Equal(InteractionRequestStatus.Approved, approvedReq.Status);
        Assert.Equal(session.SessionId, approvedReq.SessionId);
        Assert.True(approvedReq.IsTerminal);

        Assert.Single(reqEvents);
        Assert.Equal(InteractionRequestStatus.Pending, reqEvents[0].PreviousStatus);
        Assert.Equal(InteractionRequestStatus.Approved, reqEvents[0].CurrentStatus);
        Assert.Single(sessEvents);
        Assert.Null(sessEvents[0].PreviousStatus);
        Assert.Equal(InteractionSessionStatus.Active, sessEvents[0].CurrentStatus);

        // Repeated Approve/Deny/Cancel on already-resolved request all fail with RequestAlreadyResolved
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.ApproveRequest(reqRes.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.DenyRequest(reqRes.RequestId, "late").FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.CancelRequest(reqRes.RequestId, "late").FailureReason);

        Assert.Single(reqEvents);
        Assert.Single(sessEvents);
    }

    [Fact]
    public void DenyAndCancelRequest_TransitionToTerminal_ReleaseDedupSlot_AndAllowReRequestWithNewId()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)])).IsSuccess);

        var req1 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(req1.IsSuccess);
        Assert.Equal(new InteractionRequestId(1UL), req1.RequestId);

        var events = new List<InteractionRequestChangedEvent>();
        using var sub = system.SubscribeRequestChanged(events.Add);

        var denied = system.DenyRequest(req1.RequestId, "CutsceneActive");
        Assert.True(denied.IsSuccess);
        Assert.Equal(InteractionRequestStatus.Denied, denied.Value!.Status);
        Assert.Equal("CutsceneActive", denied.Value.Reason);
        Assert.Equal(0, system.PendingRequestCount);

        // Repeated calls on denied request fail safely
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.ApproveRequest(req1.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.DenyRequest(req1.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.CancelRequest(req1.RequestId).FailureReason);

        // Re-request immediately succeeds with new monotonic ID (slot was released)
        var req2 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(req2.IsSuccess);
        Assert.False(req2.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(2UL), req2.RequestId);

        var cancelled = system.CancelRequest(req2.RequestId, "PlayerMoved");
        Assert.True(cancelled.IsSuccess);
        Assert.Equal(InteractionRequestStatus.Cancelled, cancelled.Value!.Status);
        Assert.Equal("PlayerMoved", cancelled.Value.Reason);
        Assert.Equal(0, system.PendingRequestCount);

        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.ApproveRequest(req2.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.CancelRequest(req2.RequestId).FailureReason);

        var req3 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(req3.IsSuccess);
        Assert.False(req3.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(3UL), req3.RequestId);

        Assert.Equal(4, events.Count);
        Assert.Equal(InteractionRequestStatus.Denied, events[0].CurrentStatus);
        Assert.Equal(InteractionRequestStatus.Pending, events[1].CurrentStatus);
        Assert.Equal(InteractionRequestStatus.Cancelled, events[2].CurrentStatus);
        Assert.Equal(InteractionRequestStatus.Pending, events[3].CurrentStatus);
    }

    [Fact]
    public void ApproveRequest_WhenInteractorBusy_ReturnsInteractorBusy_PreservesPending_AndDoesNotPreemptActiveSession()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)])).IsSuccess);

        var chestReq = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        var npcReq = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        Assert.True(chestReq.IsSuccess);
        Assert.True(npcReq.IsSuccess);

        var chestApprove = system.ApproveRequest(chestReq.RequestId);
        Assert.True(chestApprove.IsSuccess);

        var reqEvents = new List<InteractionRequestChangedEvent>();
        var sessEvents = new List<InteractionSessionChangedEvent>();
        using var reqSub = system.SubscribeRequestChanged(reqEvents.Add);
        using var sessSub = system.SubscribeSessionChanged(sessEvents.Add);

        var extraVerifyCalled = false;
        var busyResult = system.ApproveRequest(npcReq.RequestId, _ =>
        {
            extraVerifyCalled = true;
            return true;
        });

        Assert.True(busyResult.IsFailure);
        Assert.Equal(InteractionFailureReason.InteractorBusy, busyResult.FailureReason);
        Assert.False(extraVerifyCalled);

        // Npc request stays Pending and still occupies its dedup slot
        Assert.True(system.TryGetRequest(npcReq.RequestId, out var stillPending));
        Assert.Equal(InteractionRequestStatus.Pending, stillPending.Status);
        var dedupCheck = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        Assert.True(dedupCheck.IsSuccess);
        Assert.True(dedupCheck.WasDeduplicated);
        Assert.Equal(npcReq.RequestId, dedupCheck.RequestId);

        // Existing Chest session is untouched
        Assert.True(system.TryGetActiveSession(PlayerA, out var active));
        Assert.Equal(chestApprove.Value!.SessionId, active.SessionId);
        Assert.Equal(InteractionSessionStatus.Active, active.Status);
        Assert.Empty(reqEvents);
        Assert.Empty(sessEvents);
    }

    [Fact]
    public void ApproveRequest_ForcedReverificationFailure_RejectsAndReleasesSlot_WithoutRetargetingNeighbor()
    {
        var system = new InteractionSystem();
        var chestCanOpen = true;
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)]),
            _ => chestCanOpen ? [new InteractionOption(OpenId, 10, InteractionCompletionMode.External)] : []).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)])).IsSuccess);

        // Both Chest and Npc are candidates; Chest is focused
        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);

        var chestReq = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        Assert.True(chestReq.IsSuccess);

        // Dynamic option becomes unavailable before approval, while Npc neighbor is still valid & focused after selection update
        chestCanOpen = false;
        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);
        Assert.Equal(NpcId, system.GetSelection(PlayerA, InteractionSource.Manual).FocusedInteractableId);

        var reqEvents = new List<InteractionRequestChangedEvent>();
        var sessEvents = new List<InteractionSessionChangedEvent>();
        using var reqSub = system.SubscribeRequestChanged(reqEvents.Add);
        using var sessSub = system.SubscribeSessionChanged(sessEvents.Add);

        var approveFailed = system.ApproveRequest(chestReq.RequestId);
        Assert.True(approveFailed.IsFailure);
        Assert.Equal(InteractionFailureReason.OptionUnavailable, approveFailed.FailureReason);

        Assert.True(system.TryGetRequest(chestReq.RequestId, out var rejectedReq));
        Assert.Equal(InteractionRequestStatus.Rejected, rejectedReq.Status);
        Assert.Equal(0, system.PendingRequestCount);
        Assert.False(system.HasActiveSession(PlayerA));
        Assert.Single(reqEvents);
        Assert.Equal(InteractionRequestStatus.Pending, reqEvents[0].PreviousStatus);
        Assert.Equal(InteractionRequestStatus.Rejected, reqEvents[0].CurrentStatus);
        Assert.Empty(sessEvents);

        // Slot was released: once chestCanOpen becomes true again, a fresh request gets a new ID
        chestCanOpen = true;
        var chestReq2 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(chestReq2.IsSuccess);
        Assert.False(chestReq2.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(2UL), chestReq2.RequestId);

        // extraVerify returning false also rejects and releases slot without retargeting to Npc
        InteractionRequest? seenByExtraVerify = null;
        var extraFail = system.ApproveRequest(chestReq2.RequestId, req =>
        {
            seenByExtraVerify = req;
            return false;
        });
        Assert.True(extraFail.IsFailure);
        Assert.Equal(InteractionFailureReason.VerificationFailed, extraFail.FailureReason);
        Assert.NotNull(seenByExtraVerify);
        Assert.Equal(InteractionRequestStatus.Pending, seenByExtraVerify.Status);
        Assert.Equal(ChestId, seenByExtraVerify.InteractableId);

        Assert.True(system.TryGetRequest(chestReq2.RequestId, out var rejected2));
        Assert.Equal(InteractionRequestStatus.Rejected, rejected2.Status);
        Assert.Equal(0, system.PendingRequestCount);
        Assert.False(system.HasActiveSession(PlayerA));
    }

    [Fact]
    public void ApproveRequest_PicksUpLatestCompletionModeFromDynamicReverification_AndHandlesReentrantCancelInExtraVerify()
    {
        var system = new InteractionSystem();
        var currentMode = InteractionCompletionMode.External;
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)]),
            _ => [new InteractionOption(OpenId, 10, currentMode)]).IsSuccess);

        var req1 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(req1.IsSuccess);
        Assert.Equal(InteractionCompletionMode.External, req1.Request!.CompletionMode);

        // Dynamic provider switches completion mode to Immediate before ApproveRequest
        currentMode = InteractionCompletionMode.Immediate;
        InteractionCompletionMode? modeSeenInExtraVerify = null;
        var approved = system.ApproveRequest(req1.RequestId, req =>
        {
            modeSeenInExtraVerify = req.CompletionMode;
            return true;
        });
        Assert.True(approved.IsSuccess);
        Assert.Equal(InteractionCompletionMode.Immediate, modeSeenInExtraVerify);
        Assert.Equal(InteractionCompletionMode.Immediate, approved.Value!.CompletionMode);
        Assert.Equal(InteractionSessionStatus.Completed, approved.Value.Status);
        Assert.True(system.TryGetRequest(req1.RequestId, out var storedReq));
        Assert.Equal(InteractionCompletionMode.Immediate, storedReq.CompletionMode);
        Assert.False(system.HasActiveSession(PlayerA));

        // Reentrant CancelRequest inside extraVerify -> returns RequestAlreadyResolved, no session created
        currentMode = InteractionCompletionMode.External;
        var req2 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(req2.IsSuccess);
        var reentrantRes = system.ApproveRequest(req2.RequestId, req =>
        {
            Assert.True(system.CancelRequest(req.RequestId, "CancelledInsideVerify").IsSuccess);
            return true;
        });
        Assert.True(reentrantRes.IsFailure);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, reentrantRes.FailureReason);
        Assert.False(system.HasActiveSession(PlayerA));
    }

    [Fact]
    public void ApproveRequest_ReverifiesAgainstOriginalSource_AndPreservesPendingIfExtraVerifyThrows()
    {
        var system = new InteractionSystem();
        var allowContact = true;
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)]),
            q => q.Source == InteractionSource.Manual || allowContact
                ? [new InteractionOption(OpenId, 10, InteractionCompletionMode.External)]
                : []).IsSuccess);

        var contactReq = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Contact);
        Assert.True(contactReq.IsSuccess);

        // If extraVerify throws, request remains untouched in Pending state
        Assert.Throws<InvalidOperationException>(() =>
            system.ApproveRequest(contactReq.RequestId, _ => throw new InvalidOperationException("verify error")));
        Assert.True(system.TryGetRequest(contactReq.RequestId, out var stillPending));
        Assert.Equal(InteractionRequestStatus.Pending, stillPending.Status);
        Assert.Equal(1, system.PendingRequestCount);

        // Disabling Contact while Manual remains enabled must reject the Contact-sourced request
        allowContact = false;
        var rejected = system.ApproveRequest(contactReq.RequestId);
        Assert.True(rejected.IsFailure);
        Assert.Equal(InteractionFailureReason.OptionUnavailable, rejected.FailureReason);
        Assert.True(system.TryGetRequest(contactReq.RequestId, out var stored));
        Assert.Equal(InteractionRequestStatus.Rejected, stored.Status);
        Assert.Equal(0, system.PendingRequestCount);
    }
}