using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemClearTests
{
    private static readonly InteractorId PlayerA = InteractorId.Parse("Player_A");
    private static readonly InteractorId PlayerB = InteractorId.Parse("Player_B");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Elder");
    private static readonly InteractableId DoorId = InteractableId.Parse("Door_North");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId InspectId = InteractionOptionId.Parse("Inspect");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");
    private static readonly InteractionOptionId EnterId = InteractionOptionId.Parse("Enter");

    [Fact]
    public void ClearInteractor_WithInvalidInteractorId_ReturnsInvalidArgumentFailure()
    {
        var system = new InteractionSystem();

        var result = system.ClearInteractor(InteractorId.Invalid);

        Assert.True(result.IsFailure);
        Assert.Equal(InteractionFailureReason.InvalidArgument, result.FailureReason);
    }

    [Fact]
    public void ClearInteractor_WithNoState_SucceedsIdempotentlyWithoutEmittingEvents()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);

        var eventCount = 0;
        using var selSub = system.SubscribeSelectionChanged(_ => eventCount++);
        using var reqSub = system.SubscribeRequestChanged(_ => eventCount++);
        using var sessSub = system.SubscribeSessionChanged(_ => eventCount++);

        var result = system.ClearInteractor(PlayerA);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, eventCount);
        Assert.True(system.IsRegistered(ChestId));
    }

    [Fact]
    public void ClearInteractor_AtomicallyClearsDualFocusAndInvalidatesOnlyTargetInteractorState_LeavingOthersAndInteractablesUntouched()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(
                ChestId,
                [
                    new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both, Priority: 10),
                    new InteractionOptionSpec(InspectId, InteractionTriggerSources.Both, Priority: 5),
                ],
                defaultOptionId: OpenId)).IsSuccess);
        RegisterBoth(system, NpcId, TalkId);
        RegisterBoth(system, DoorId, EnterId);

        // PlayerA has Manual focus on Chest, Contact focus on Door
        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);
        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Contact,
            [new InteractionCandidate(DoorId, 5)]).IsSuccess);

        // PlayerB has Manual focus on Npc and Contact focus on Door
        Assert.True(system.UpdateSelection(
            PlayerB,
            InteractionSource.Manual,
            [new InteractionCandidate(NpcId, 15)]).IsSuccess);
        Assert.True(system.UpdateSelection(
            PlayerB,
            InteractionSource.Contact,
            [new InteractionCandidate(DoorId, 8)]).IsSuccess);

        // PlayerA: 1 completed historical session, 1 denied historical request, 1 Active session, 2 Pending requests
        var reqACompleted = system.RequestInteraction(PlayerA, DoorId, InteractionSource.Contact);
        var sessACompleted = system.ApproveRequest(reqACompleted.RequestId);
        Assert.True(sessACompleted.IsSuccess);
        Assert.True(system.CompleteSession(sessACompleted.Value!.SessionId).IsSuccess);

        var reqADenied = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        Assert.True(system.DenyRequest(reqADenied.RequestId, "busy").IsSuccess);

        var reqAActive = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, OpenId);
        var sessAActive = system.ApproveRequest(reqAActive.RequestId);
        Assert.True(sessAActive.IsSuccess);

        var reqAPending1 = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, InspectId);
        var reqAPending2 = system.RequestFocusedInteraction(PlayerA, InteractionSource.Contact, EnterId);
        Assert.True(reqAPending1.IsSuccess);
        Assert.True(reqAPending2.IsSuccess);

        // PlayerB: 1 Active session and 1 Pending request
        var reqBActive = system.RequestFocusedInteraction(PlayerB, InteractionSource.Manual);
        var sessBActive = system.ApproveRequest(reqBActive.RequestId);
        Assert.True(sessBActive.IsSuccess);
        var reqBPending = system.RequestFocusedInteraction(PlayerB, InteractionSource.Contact);
        Assert.True(reqBPending.IsSuccess);

        var timeline = new List<string>();
        var sawCleanStateDuringFirstCallback = false;
        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            if (timeline.Count == 0)
            {
                sawCleanStateDuringFirstCallback =
                    !system.HasActiveSession(PlayerA)
                    && system.GetPendingRequests(PlayerA).Count == 0
                    && !system.GetSelection(PlayerA, InteractionSource.Manual).HasFocus
                    && !system.GetSelection(PlayerA, InteractionSource.Contact).HasFocus;
            }

            timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");
        });
        using var sessSub = system.SubscribeSessionChanged(e =>
            timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var selSub = system.SubscribeSelectionChanged(e =>
            timeline.Add($"Sel:{e.InteractorId.Value}:{e.Source}:{e.Previous.FocusedInteractableId?.Value ?? "<none>"}->{e.Current.FocusedInteractableId?.Value ?? "<none>"}"));

        // Clear using case-insensitive equivalent ID
        var clearResult = system.ClearInteractor(InteractorId.Parse("player_a"));
        Assert.True(clearResult.IsSuccess);
        Assert.True(sawCleanStateDuringFirstCallback);

        // Deterministic FIFO order: Pending requests (by RequestId) -> Active session -> Non-empty selections (Manual, Contact)
        Assert.Equal(
            [
                $"Req:{reqAPending1.RequestId.Value}:Pending->Invalidated",
                $"Req:{reqAPending2.RequestId.Value}:Pending->Invalidated",
                $"Sess:{sessAActive.Value!.SessionId.Value}:Active->Invalidated",
                "Sel:Player_A:Manual:Chest_01-><none>",
                "Sel:Player_A:Contact:Door_North-><none>",
            ],
            timeline);

        // PlayerA state is fully cleared; historical completed/denied states stay intact without Invalidated re-emission
        Assert.False(system.GetSelection(PlayerA, InteractionSource.Manual).HasFocus);
        Assert.False(system.GetSelection(PlayerA, InteractionSource.Contact).HasFocus);
        Assert.Empty(system.GetPendingRequests(PlayerA));
        Assert.False(system.HasActiveSession(PlayerA));

        Assert.True(system.TryGetRequest(reqAPending1.RequestId, out var invReq1));
        Assert.Equal(InteractionRequestStatus.Invalidated, invReq1.Status);
        Assert.True(system.TryGetRequest(reqAPending2.RequestId, out var invReq2));
        Assert.Equal(InteractionRequestStatus.Invalidated, invReq2.Status);
        Assert.True(system.TryGetSession(sessAActive.Value.SessionId, out var invSessA));
        Assert.Equal(InteractionSessionStatus.Invalidated, invSessA.Status);

        Assert.True(system.TryGetSession(sessACompleted.Value.SessionId, out var completedSess));
        Assert.Equal(InteractionSessionStatus.Completed, completedSess.Status);
        Assert.True(system.TryGetRequest(reqADenied.RequestId, out var deniedReq));
        Assert.Equal(InteractionRequestStatus.Denied, deniedReq.Status);

        // Interactables and PlayerB state remain completely untouched
        Assert.Equal(3, system.RegisteredInteractableCount);
        Assert.True(system.IsRegistered(ChestId));
        Assert.True(system.IsRegistered(NpcId));
        Assert.True(system.IsRegistered(DoorId));
        Assert.Equal(NpcId, system.GetSelection(PlayerB, InteractionSource.Manual).FocusedInteractableId);
        Assert.Equal(DoorId, system.GetSelection(PlayerB, InteractionSource.Contact).FocusedInteractableId);
        Assert.True(system.TryGetActiveSession(PlayerB, out var liveSessB));
        Assert.Equal(sessBActive.Value!.SessionId, liveSessB.SessionId);
        Assert.Single(system.GetPendingRequests(PlayerB));
        Assert.Equal(reqBPending.RequestId, system.GetPendingRequests(PlayerB)[0].RequestId);

        // Late callbacks on PlayerA's cleared handles all fail safely
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.ApproveRequest(reqAPending1.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.DenyRequest(reqAPending1.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.CancelRequest(reqAPending2.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CompleteSession(sessAActive.Value.SessionId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CancelSession(sessAActive.Value.SessionId).FailureReason);

        // Dedup slots and occupancy for PlayerA were released: re-requesting gets a fresh monotonic handle
        var freshReq = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual, InspectId);
        Assert.True(freshReq.IsSuccess);
        Assert.False(freshReq.WasDeduplicated);
        Assert.True(freshReq.RequestId > reqBPending.RequestId);

        var freshSess = system.ApproveRequest(freshReq.RequestId);
        Assert.True(freshSess.IsSuccess);
        Assert.True(freshSess.Value!.SessionId > sessBActive.Value.SessionId);

        // Late callbacks on cleared session cannot affect the new session
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CompleteSession(sessAActive.Value.SessionId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CancelSession(sessAActive.Value.SessionId).FailureReason);
        Assert.True(system.TryGetActiveSession(PlayerA, out var stillActive));
        Assert.Equal(freshSess.Value.SessionId, stillActive.SessionId);
    }

    [Fact]
    public void ClearInteractor_AlsoClearsCachedZeroOptionCandidatesWithoutSpuriousSelectionEvent()
    {
        var system = new InteractionSystem();
        var optionEnabled = false;
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)]),
            _ => optionEnabled ? [new InteractionOption(OpenId)] : []).IsSuccess);
        RegisterBoth(system, NpcId, TalkId);

        // Cache Chest (0 options -> empty snapshot) in Manual, and Npc (valid) in Contact
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]).IsSuccess);
        Assert.False(system.GetSelection(PlayerA, InteractionSource.Manual).HasFocus);
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Contact, [new InteractionCandidate(NpcId, 10)]).IsSuccess);

        var selEvents = new List<InteractionSelectionChangedEvent>();
        using var selSub = system.SubscribeSelectionChanged(selEvents.Add);

        Assert.True(system.ClearInteractor(PlayerA).IsSuccess);

        // Only Contact emitted SelectionChanged because Manual was already empty
        Assert.Single(selEvents);
        Assert.Equal(InteractionSource.Contact, selEvents[0].Source);
        Assert.Null(selEvents[0].Current.FocusedInteractableId);

        // Even if Chest option flips true and another object is unregistered, PlayerA's cleared cache must NOT resurrect Chest
        optionEnabled = true;
        Assert.True(system.UnregisterInteractable(NpcId).IsSuccess);
        Assert.False(system.GetSelection(PlayerA, InteractionSource.Manual).HasFocus);
        Assert.Single(selEvents);
    }

    [Fact]
    public void Clear_WhenEmpty_IsNoOpWithoutEvents_AndNeverResetsMonotonicCounters()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);

        var req1 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        var sess1 = system.ApproveRequest(req1.RequestId);
        Assert.True(sess1.IsSuccess);
        Assert.True(system.CompleteSession(sess1.Value!.SessionId).IsSuccess);

        var eventCount = 0;
        using var selSub = system.SubscribeSelectionChanged(_ => eventCount++);
        using var reqSub = system.SubscribeRequestChanged(_ => eventCount++);
        using var sessSub = system.SubscribeSessionChanged(_ => eventCount++);

        // First Clear clears the registered interactable (no live requests/sessions/focus -> 0 events)
        system.Clear();
        // Second Clear on completely empty system -> 0 events
        system.Clear();
        Assert.Equal(0, eventCount);
        Assert.Equal(0, system.RegisteredInteractableCount);

        // Re-register and create new request/session -> monotonic counters strictly continue past 1
        RegisterBoth(system, ChestId, OpenId);
        Assert.Equal(0, eventCount);

        var req2 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(req2.IsSuccess);
        Assert.Equal(new InteractionRequestId(2UL), req2.RequestId);

        var sess2 = system.ApproveRequest(req2.RequestId);
        Assert.True(sess2.IsSuccess);
        Assert.Equal(new InteractionSessionId(2UL), sess2.Value!.SessionId);
    }

    [Fact]
    public void Clear_AtomicallyClearsAllState_EmitsInvalidatedAndEmptyFocusNotifications_PreservesMonotonicCounters_AndRejectsAllLateCallbacks()
    {
        var system = new InteractionSystem();
        var hiddenOptionEnabled = false;
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(
                ChestId,
                [
                    new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both, Priority: 10),
                    new InteractionOptionSpec(InspectId, InteractionTriggerSources.Both, Priority: 5),
                ],
                defaultOptionId: OpenId)).IsSuccess);
        RegisterBoth(system, NpcId, TalkId);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(DoorId, [new InteractionOptionSpec(EnterId, InteractionTriggerSources.Both)]),
            _ => hiddenOptionEnabled ? [new InteractionOption(EnterId)] : []).IsSuccess);

        // PlayerA: Manual focus on Chest, Contact cached Door (0 options -> empty snapshot)
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 20)]).IsSuccess);
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Contact, [new InteractionCandidate(DoorId, 10)]).IsSuccess);
        Assert.False(system.GetSelection(PlayerA, InteractionSource.Contact).HasFocus);

        // PlayerB: Manual focus on Npc, Contact focus on Chest
        Assert.True(system.UpdateSelection(PlayerB, InteractionSource.Manual, [new InteractionCandidate(NpcId, 15)]).IsSuccess);
        Assert.True(system.UpdateSelection(PlayerB, InteractionSource.Contact, [new InteractionCandidate(ChestId, 12)]).IsSuccess);

        // Historical terminal request & session (should NOT emit Invalidated on Clear)
        var reqTerminal = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        Assert.True(system.CancelRequest(reqTerminal.RequestId, "pre-clear cancel").IsSuccess);
        var reqCompleted = system.RequestInteraction(PlayerB, NpcId, InteractionSource.Manual);
        var sessCompleted = system.ApproveRequest(reqCompleted.RequestId);
        Assert.True(sessCompleted.IsSuccess);
        Assert.True(system.CompleteSession(sessCompleted.Value!.SessionId).IsSuccess);

        // Live active sessions for both PlayerA and PlayerB
        var reqAActive = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, OpenId);
        var sessAActive = system.ApproveRequest(reqAActive.RequestId);
        Assert.True(sessAActive.IsSuccess);

        var reqBActive = system.RequestFocusedInteraction(PlayerB, InteractionSource.Manual, TalkId);
        var sessBActive = system.ApproveRequest(reqBActive.RequestId);
        Assert.True(sessBActive.IsSuccess);

        // Live pending requests for both PlayerA and PlayerB
        var reqAPending = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, InspectId);
        var reqBPending = system.RequestFocusedInteraction(PlayerB, InteractionSource.Contact, OpenId);
        Assert.True(reqAPending.IsSuccess);
        Assert.True(reqBPending.IsSuccess);

        var timeline = new List<string>();
        var sawFullyClearedStateOnFirstCallback = false;
        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            if (timeline.Count == 0)
            {
                sawFullyClearedStateOnFirstCallback =
                    system.RegisteredInteractableCount == 0
                    && system.PendingRequestCount == 0
                    && system.ActiveSessionCount == 0
                    && !system.IsRegistered(ChestId)
                    && !system.GetSelection(PlayerA, InteractionSource.Manual).HasFocus
                    && !system.GetSelection(PlayerB, InteractionSource.Manual).HasFocus
                    && !system.GetSelection(PlayerB, InteractionSource.Contact).HasFocus;
            }

            timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");
        });
        using var sessSub = system.SubscribeSessionChanged(e =>
            timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var selSub = system.SubscribeSelectionChanged(e =>
            timeline.Add($"Sel:{e.InteractorId.Value}:{e.Source}:{e.Previous.FocusedInteractableId?.Value ?? "<none>"}->{e.Current.FocusedInteractableId?.Value ?? "<none>"}"));

        system.Clear();

        Assert.True(sawFullyClearedStateOnFirstCallback);
        Assert.Equal(
            [
                $"Req:{reqAPending.RequestId.Value}:Pending->Invalidated",
                $"Req:{reqBPending.RequestId.Value}:Pending->Invalidated",
                $"Sess:{sessAActive.Value!.SessionId.Value}:Active->Invalidated",
                $"Sess:{sessBActive.Value!.SessionId.Value}:Active->Invalidated",
                "Sel:Player_A:Manual:Chest_01-><none>",
                "Sel:Player_B:Manual:Npc_Elder-><none>",
                "Sel:Player_B:Contact:Chest_01-><none>",
            ],
            timeline);

        // All state is cleared and historical maps do not retain unbounded entries across scene resets
        Assert.Equal(0, system.RegisteredInteractableCount);
        Assert.Equal(0, system.PendingRequestCount);
        Assert.Equal(0, system.ActiveSessionCount);
        Assert.False(system.IsRegistered(ChestId));
        Assert.False(system.IsRegistered(NpcId));
        Assert.False(system.IsRegistered(DoorId));
        Assert.False(system.TryGetRequest(reqAPending.RequestId, out _));
        Assert.False(system.TryGetRequest(reqTerminal.RequestId, out _));
        Assert.False(system.TryGetSession(sessAActive.Value.SessionId, out _));
        Assert.False(system.TryGetSession(sessCompleted.Value.SessionId, out _));

        // Late callbacks for every pre-Clear handle fail safely with NotFound
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.ApproveRequest(reqAPending.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.DenyRequest(reqAPending.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.CancelRequest(reqBPending.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CompleteSession(sessAActive.Value.SessionId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CancelSession(sessBActive.Value.SessionId).FailureReason);

        // Re-registering interactables after Clear must NOT auto-trigger any selection, request, session, or event
        timeline.Clear();
        hiddenOptionEnabled = true;
        RegisterBoth(system, ChestId, OpenId);
        RegisterBoth(system, NpcId, TalkId);
        RegisterBoth(system, DoorId, EnterId);
        Assert.Empty(timeline);
        Assert.False(system.GetSelection(PlayerA, InteractionSource.Manual).HasFocus);
        Assert.False(system.GetSelection(PlayerA, InteractionSource.Contact).HasFocus);
        Assert.False(system.GetSelection(PlayerB, InteractionSource.Manual).HasFocus);
        Assert.False(system.GetSelection(PlayerB, InteractionSource.Contact).HasFocus);
        Assert.Equal(0, system.PendingRequestCount);
        Assert.Equal(0, system.ActiveSessionCount);

        // New requests and sessions after Clear receive strictly monotonic handles greater than pre-Clear max
        var postClearReq = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(postClearReq.IsSuccess);
        Assert.False(postClearReq.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(reqBPending.RequestId.Value + 1UL), postClearReq.RequestId);

        var postClearSess = system.ApproveRequest(postClearReq.RequestId);
        Assert.True(postClearSess.IsSuccess);
        Assert.Equal(new InteractionSessionId(sessBActive.Value.SessionId.Value + 1UL), postClearSess.Value!.SessionId);

        // Pre-Clear stale session handles still fail safely and do not disturb the new active session
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CompleteSession(sessAActive.Value.SessionId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CancelSession(sessAActive.Value.SessionId).FailureReason);
        Assert.True(system.TryGetActiveSession(PlayerA, out var livePostClear));
        Assert.Equal(postClearSess.Value.SessionId, livePostClear.SessionId);
    }

    [Fact]
    public void Clear_AllowsDynamicCrossHubSubscriptionDuringInvalidationDispatch()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]).IsSuccess);
        Assert.True(system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual).IsSuccess);

        var selectionEvents = new List<InteractionSelectionChangedEvent>();
        IDisposable? dynamicSelSub = null;
        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            if (e.CurrentStatus == InteractionRequestStatus.Invalidated)
            {
                dynamicSelSub ??= system.SubscribeSelectionChanged(selectionEvents.Add);
            }
        });

        try
        {
            system.Clear();

            Assert.Single(selectionEvents);
            Assert.Equal(ChestId, selectionEvents[0].Previous.FocusedInteractableId);
            Assert.Null(selectionEvents[0].Current.FocusedInteractableId);
        }
        finally
        {
            dynamicSelSub?.Dispose();
        }
    }

    [Fact]
    public void ClearInteractorAndClear_InsideExtraVerify_PreventSessionStartSafely()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);

        var req1 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(req1.IsSuccess);

        var approveAfterClearInteractor = system.ApproveRequest(req1.RequestId, _ =>
        {
            Assert.True(system.ClearInteractor(PlayerA).IsSuccess);
            return true;
        });

        Assert.True(approveAfterClearInteractor.IsFailure);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, approveAfterClearInteractor.FailureReason);
        Assert.False(system.HasActiveSession(PlayerA));
        Assert.Equal(0, system.ActiveSessionCount);

        var req2 = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual);
        Assert.True(req2.IsSuccess);

        var approveAfterClear = system.ApproveRequest(req2.RequestId, _ =>
        {
            system.Clear();
            return true;
        });

        Assert.True(approveAfterClear.IsFailure);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, approveAfterClear.FailureReason);
        Assert.Equal(0, system.RegisteredInteractableCount);
        Assert.Equal(0, system.PendingRequestCount);
        Assert.Equal(0, system.ActiveSessionCount);
    }

    private static void RegisterBoth(InteractionSystem system, InteractableId id, InteractionOptionId optionId)
    {
        var spec = new InteractableSpec(
            id,
            [new InteractionOptionSpec(optionId, InteractionTriggerSources.Both)]);
        Assert.True(system.RegisterInteractable(spec).IsSuccess);
    }
}