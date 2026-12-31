using Xunit;
using static Pal.Gameplay.Interaction.UnitTests.InteractionTestFixtures;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemCrossEventReentrancyTests
{
    private static readonly InteractorId PlayerA = InteractorId.Parse("Player_A");
    private static readonly InteractorId PlayerB = InteractorId.Parse("Player_B");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Elder");
    private static readonly InteractableId LeverId = InteractableId.Parse("Lever_01");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");
    private static readonly InteractionOptionId PullId = InteractionOptionId.Parse("Pull");

    [Fact]
    public void ReentryFromSelectionChanged_ThroughRequestApproveCompleteAndUnregister_DrainsStrictlyFifoAcrossSubscribers()
    {
        var system = new InteractionSystem();
        Register(system, ChestId, OpenId, InteractionCompletionMode.External);
        Register(system, NpcId, TalkId, InteractionCompletionMode.External);

        var timeline = new List<string>();
        var requestTriggered = false;
        var approvalTriggered = false;
        var completionTriggered = false;

        using var selSub1 = system.SubscribeSelectionChanged(e =>
        {
            var focus = e.Current.FocusedInteractableId?.Value ?? "<none>";
            timeline.Add($"Sel1:{focus}");

            if (!requestTriggered && e.Current.FocusedInteractableId == ChestId)
            {
                requestTriggered = true;
                var req = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
                Assert.True(req.IsSuccess);
                // State committed synchronously before RequestChanged drains
                Assert.Equal(1, system.PendingRequestCount);
            }
        });

        using var selSub2 = system.SubscribeSelectionChanged(e =>
        {
            timeline.Add($"Sel2:{e.Current.FocusedInteractableId?.Value ?? "<none>"}");
        });

        using var reqSub1 = system.SubscribeRequestChanged(e =>
        {
            timeline.Add($"Req1:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");

            if (!approvalTriggered && e.CurrentStatus == InteractionRequestStatus.Pending)
            {
                approvalTriggered = true;
                var approve = system.ApproveRequest(e.RequestId);
                Assert.True(approve.IsSuccess);
                Assert.True(system.HasActiveSession(PlayerA));
            }
        });

        using var reqSub2 = system.SubscribeRequestChanged(e =>
        {
            timeline.Add($"Req2:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");
        });

        using var sessSub1 = system.SubscribeSessionChanged(e =>
        {
            timeline.Add($"Sess1:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");

            if (!completionTriggered && e.CurrentStatus == InteractionSessionStatus.Active)
            {
                completionTriggered = true;
                var completed = system.CompleteSession(e.SessionId);
                Assert.True(completed.IsSuccess);
                Assert.False(system.HasActiveSession(PlayerA));

                // Unregister consumed Chest right after CompleteSession: must NOT emit Invalidated, only promote Npc focus
                var unreg = system.UnregisterInteractable(ChestId);
                Assert.True(unreg.IsSuccess);
                Assert.Equal(NpcId, system.GetSelection(PlayerA, InteractionSource.Manual).FocusedInteractableId);
            }
        });

        using var sessSub2 = system.SubscribeSessionChanged(e =>
        {
            timeline.Add($"Sess2:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");
        });

        var update = system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]);
        Assert.True(update.IsSuccess);

        // Wave 1: Sel(Chest) -> Sel1, Sel2
        // Wave 2: Req(1, Pending) -> Req1, Req2
        // Wave 3: Req(1, Approved) -> Req1, Req2; Sess(1, Active) -> Sess1, Sess2
        // Wave 4: Sess(1, Completed) -> Sess1, Sess2; Sel(Npc) -> Sel1, Sel2
        Assert.Equal(
            [
                "Sel1:Chest_01",
                "Sel2:Chest_01",
                "Req1:1:->Pending",
                "Req2:1:->Pending",
                "Req1:1:Pending->Approved",
                "Req2:1:Pending->Approved",
                "Sess1:1:->Active",
                "Sess2:1:->Active",
                "Sess1:1:Active->Completed",
                "Sess2:1:Active->Completed",
                "Sel1:Npc_Elder",
                "Sel2:Npc_Elder",
            ],
            timeline);
    }

    [Fact]
    public void ReentryFromSessionChanged_CancelSessionThenClearInteractor_DrainsFifoAndPreservesOtherInteractor()
    {
        var system = new InteractionSystem();
        Register(system, ChestId, OpenId, InteractionCompletionMode.External);
        Register(system, NpcId, TalkId, InteractionCompletionMode.External);

        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]).IsSuccess);
        Assert.True(system.UpdateSelection(PlayerB, InteractionSource.Manual, [new InteractionCandidate(NpcId, 10)]).IsSuccess);

        var reqA1 = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        var reqA2 = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);
        var reqB = system.RequestFocusedInteraction(PlayerB, InteractionSource.Manual);
        Assert.True(reqA1.IsSuccess);
        Assert.True(reqA2.IsSuccess);
        Assert.True(reqB.IsSuccess);

        var timeline = new List<string>();
        var cancelledOnce = false;
        var clearedOnce = false;

        using var reqSub = system.SubscribeRequestChanged(e =>
            timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var sessSub = system.SubscribeSessionChanged(e =>
        {
            timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");

            if (!cancelledOnce && e.CurrentStatus == InteractionSessionStatus.Active)
            {
                cancelledOnce = true;
                var cancel = system.CancelSession(e.SessionId, "interrupted");
                Assert.True(cancel.IsSuccess);
            }
            else if (!clearedOnce && e.CurrentStatus == InteractionSessionStatus.Cancelled)
            {
                clearedOnce = true;
                var cleared = system.ClearInteractor(PlayerA);
                Assert.True(cleared.IsSuccess);
            }
        });
        using var selSub = system.SubscribeSelectionChanged(e =>
            timeline.Add($"Sel:{e.InteractorId.Value}:{e.Current.FocusedInteractableId?.Value ?? "<none>"}"));

        var approve = system.ApproveRequest(reqA1.RequestId);
        Assert.True(approve.IsSuccess);

        Assert.Equal(
            [
                $"Req:{reqA1.RequestId.Value}:Pending->Approved",
                "Sess:1:->Active",
                "Sess:1:Active->Cancelled",
                $"Req:{reqA2.RequestId.Value}:Pending->Invalidated",
                "Sel:Player_A:<none>",
            ],
            timeline);

        // PlayerB remains completely unaffected
        Assert.Equal(NpcId, system.GetSelection(PlayerB, InteractionSource.Manual).FocusedInteractableId);
        Assert.Single(system.GetPendingRequests(PlayerB));
        Assert.Equal(reqB.RequestId, system.GetPendingRequests(PlayerB)[0].RequestId);
    }

    [Fact]
    public void ReentryFromRequestChanged_ClearAllInsidePendingCallback_CommitsAtomicallyAndDrainsFifo()
    {
        var system = new InteractionSystem();
        Register(system, ChestId, OpenId, InteractionCompletionMode.External);
        Register(system, NpcId, TalkId, InteractionCompletionMode.External);

        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]).IsSuccess);
        var reqB = system.RequestInteraction(PlayerB, NpcId, InteractionSource.Manual);
        var sessB = system.ApproveRequest(reqB.RequestId);
        Assert.True(sessB.IsSuccess);

        var timeline = new List<string>();
        var cleared = false;

        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");

            if (!cleared && e.CurrentStatus == InteractionRequestStatus.Pending)
            {
                cleared = true;
                system.Clear();
                // State is already cleared synchronously before queued Clear events drain
                Assert.Equal(0, system.RegisteredInteractableCount);
                Assert.Equal(0, system.PendingRequestCount);
                Assert.Equal(0, system.ActiveSessionCount);
            }
        });
        using var sessSub = system.SubscribeSessionChanged(e =>
            timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var selSub = system.SubscribeSelectionChanged(e =>
            timeline.Add($"Sel:{e.InteractorId.Value}:{e.Current.FocusedInteractableId?.Value ?? "<none>"}"));

        var reqA = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        Assert.True(reqA.IsSuccess);

        Assert.Equal(
            [
                $"Req:{reqA.RequestId.Value}:->Pending",
                $"Req:{reqA.RequestId.Value}:Pending->Invalidated",
                $"Sess:{sessB.Value!.SessionId.Value}:Active->Invalidated",
                "Sel:Player_A:<none>",
            ],
            timeline);

        // Late callbacks after reentrant Clear fail cleanly
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.ApproveRequest(reqA.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionNotFound, system.CompleteSession(sessB.Value.SessionId).FailureReason);
    }

    [Fact]
    public void CrossEventInfiniteReentrancyLoop_ThrowsLimitExceeded_AndSystemRecoversCleanlyForAllOperations()
    {
        var system = new InteractionSystem(maxReentrancyRounds: 4);
        Register(system, LeverId, PullId, InteractionCompletionMode.Immediate);
        Register(system, NpcId, TalkId, InteractionCompletionMode.External);

        var loopActive = true;
        var postRecoveryEvents = new List<string>();

        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            if (loopActive)
            {
                if (e.CurrentStatus == InteractionRequestStatus.Pending)
                {
                    system.ApproveRequest(e.RequestId);
                }
            }
            else
            {
                postRecoveryEvents.Add($"Req:{e.RequestId.Value}:{e.CurrentStatus}");
            }
        });

        using var sessSub = system.SubscribeSessionChanged(e =>
        {
            if (loopActive)
            {
                if (e.CurrentStatus == InteractionSessionStatus.Completed)
                {
                    // Triggers another Request -> Approve(Immediate) -> Completed loop across hubs
                    system.RequestInteraction(PlayerA, LeverId, InteractionSource.Manual);
                }
            }
            else
            {
                postRecoveryEvents.Add($"Sess:{e.SessionId.Value}:{e.CurrentStatus}");
            }
        });

        using var selSub = system.SubscribeSelectionChanged(e =>
        {
            if (!loopActive)
            {
                postRecoveryEvents.Add($"Sel:{e.InteractorId.Value}:{e.Current.FocusedInteractableId?.Value ?? "<none>"}");
            }
        });

        var ex = Assert.Throws<InteractionReentrancyLimitExceededException>(() =>
            system.RequestInteraction(PlayerA, LeverId, InteractionSource.Manual));

        Assert.Equal(4, ex.MaxRounds);
        Assert.NotEmpty(ex.InvolvedTargets);

        // Disable loop: dispatcher queue and draining flag were reset in finally, so subsequent operations work cleanly
        loopActive = false;
        postRecoveryEvents.Clear();

        var selResult = system.UpdateSelection(PlayerB, InteractionSource.Manual, [new InteractionCandidate(NpcId, 10)]);
        Assert.True(selResult.IsSuccess);

        var reqResult = system.RequestFocusedInteraction(PlayerB, InteractionSource.Manual);
        Assert.True(reqResult.IsSuccess);

        var sessResult = system.ApproveRequest(reqResult.RequestId);
        Assert.True(sessResult.IsSuccess);

        var completeResult = system.CompleteSession(sessResult.Value!.SessionId);
        Assert.True(completeResult.IsSuccess);

        Assert.Equal(
            [
                "Sel:Player_B:Npc_Elder",
                $"Req:{reqResult.RequestId.Value}:Pending",
                $"Req:{reqResult.RequestId.Value}:Approved",
                $"Sess:{sessResult.Value.SessionId.Value}:Active",
                $"Sess:{sessResult.Value.SessionId.Value}:Completed",
            ],
            postRecoveryEvents);

        // Clear still works cleanly and monotonic counters never regressed
        system.Clear();
        Assert.Equal(0, system.RegisteredInteractableCount);
        Assert.Equal(0, system.PendingRequestCount);
        Assert.Equal(0, system.ActiveSessionCount);

        Register(system, NpcId, TalkId, InteractionCompletionMode.External);
        var nextReq = system.RequestInteraction(PlayerB, NpcId, InteractionSource.Manual);
        Assert.True(nextReq.IsSuccess);
        Assert.True(nextReq.RequestId > reqResult.RequestId);
    }

    [Fact]
    public void CrossEventSelectionRequestSessionInfiniteLoop_ThrowsLimitExceeded_AndRecoversAfterClearInteractor()
    {
        var system = new InteractionSystem(maxReentrancyRounds: 5);
        Register(system, ChestId, OpenId, InteractionCompletionMode.External);
        Register(system, NpcId, TalkId, InteractionCompletionMode.External);

        var loopActive = true;
        var deliveredAfterRecovery = new List<string>();

        using var selSub = system.SubscribeSelectionChanged(e =>
        {
            if (loopActive)
            {
                if (e.Current.HasFocus)
                {
                    system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
                }
            }
            else
            {
                deliveredAfterRecovery.Add($"Sel:{e.Current.FocusedInteractableId?.Value ?? "<none>"}");
            }
        });

        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            if (loopActive)
            {
                if (e.CurrentStatus == InteractionRequestStatus.Pending)
                {
                    system.ApproveRequest(e.RequestId);
                }
            }
            else
            {
                deliveredAfterRecovery.Add($"Req:{e.CurrentStatus}");
            }
        });

        using var sessSub = system.SubscribeSessionChanged(e =>
        {
            if (loopActive)
            {
                if (e.CurrentStatus == InteractionSessionStatus.Active)
                {
                    system.CompleteSession(e.SessionId);
                }
                else if (e.CurrentStatus == InteractionSessionStatus.Completed)
                {
                    var nextTarget = e.Session.InteractableId == ChestId ? NpcId : ChestId;
                    system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(nextTarget, 10)]);
                }
            }
            else
            {
                deliveredAfterRecovery.Add($"Sess:{e.CurrentStatus}");
            }
        });

        var ex = Assert.Throws<InteractionReentrancyLimitExceededException>(() =>
            system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]));

        Assert.Equal(5, ex.MaxRounds);
        Assert.NotEmpty(ex.InvolvedTargets);

        // Stop the cycle, clean up PlayerA with ClearInteractor, and verify fresh normal operation works
        loopActive = false;
        deliveredAfterRecovery.Clear();

        Assert.True(system.ClearInteractor(PlayerA).IsSuccess);
        Assert.Contains("Sel:<none>", deliveredAfterRecovery);

        deliveredAfterRecovery.Clear();
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]).IsSuccess);
        Assert.Equal(["Sel:Chest_01"], deliveredAfterRecovery);
    }

    [Fact]
    public void ReentryFromSelectionChanged_ClearingOtherInteractorWithUnsubscribedRequestOnly_DoesNotExceedTightReentrancyLimit()
    {
        var system = new InteractionSystem(maxReentrancyRounds: 1);
        Register(system, ChestId, OpenId, InteractionCompletionMode.External);
        Register(system, NpcId, TalkId, InteractionCompletionMode.External);

        // PlayerB has ONLY a pending request (no selection), and RequestChanged has NO subscribers
        var reqB = system.RequestInteraction(PlayerB, NpcId, InteractionSource.Manual);
        Assert.True(reqB.IsSuccess);

        var observed = new List<InteractableId?>();
        using var selSub = system.SubscribeSelectionChanged(e =>
        {
            observed.Add(e.Current.FocusedInteractableId);
            if (e.InteractorId == PlayerA)
            {
                Assert.True(system.ClearInteractor(PlayerB).IsSuccess);
            }
        });

        // Must NOT throw InteractionReentrancyLimitExceededException due to an unsubscribed RequestChanged item
        var result = system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]);
        Assert.True(result.IsSuccess);
        Assert.Equal([ChestId], observed);
        Assert.True(system.TryGetRequest(reqB.RequestId, out var stored));
        Assert.Equal(InteractionRequestStatus.Invalidated, stored.Status);
    }

    [Fact]
    public void TightReentrancyLimit_StillAllowsDynamicCrossHubSubscriptionWithinSameWave()
    {
        var system = new InteractionSystem(maxReentrancyRounds: 1);
        Register(system, ChestId, OpenId, InteractionCompletionMode.External);
        Register(system, NpcId, TalkId, InteractionCompletionMode.External);

        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);
        var req = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        Assert.True(req.IsSuccess);

        var receivedSelections = new List<InteractableId?>();
        IDisposable? dynamicSelSub = null;
        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            if (e.CurrentStatus == InteractionRequestStatus.Invalidated)
            {
                dynamicSelSub ??= system.SubscribeSelectionChanged(se => receivedSelections.Add(se.Current.FocusedInteractableId));
            }
        });

        try
        {
            Assert.True(system.UnregisterInteractable(ChestId).IsSuccess);
            Assert.Equal([NpcId], receivedSelections);
        }
        finally
        {
            dynamicSelSub?.Dispose();
        }
    }
}