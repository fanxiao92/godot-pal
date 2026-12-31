using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemUnregisterCascadeTests
{
    private static readonly InteractorId PlayerA = InteractorId.Parse("Player_A");
    private static readonly InteractorId PlayerB = InteractorId.Parse("Player_B");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Elder");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId InspectId = InteractionOptionId.Parse("Inspect");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");

    [Fact]
    public void NormalChestOpen_CompleteSessionThenUnregister_KeepsCompletedStatus_AndNeverEmitsInvalidated()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)])).IsSuccess);

        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);

        var req = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        var sess = system.ApproveRequest(req.RequestId);
        Assert.True(sess.IsSuccess);

        var reqEvents = new List<InteractionRequestChangedEvent>();
        var sessEvents = new List<InteractionSessionChangedEvent>();
        var selEvents = new List<InteractionSelectionChangedEvent>();
        using var reqSub = system.SubscribeRequestChanged(reqEvents.Add);
        using var sessSub = system.SubscribeSessionChanged(sessEvents.Add);
        using var selSub = system.SubscribeSelectionChanged(selEvents.Add);

        // Normal flow: complete session first, then unregister the consumed chest
        var completed = system.CompleteSession(sess.Value!.SessionId);
        Assert.True(completed.IsSuccess);
        Assert.Equal(InteractionSessionStatus.Completed, completed.Value!.Status);

        var unregister = system.UnregisterInteractable(ChestId);
        Assert.True(unregister.IsSuccess);

        // Session stays Completed; no Invalidated event emitted
        Assert.True(system.TryGetSession(sess.Value.SessionId, out var stored));
        Assert.Equal(InteractionSessionStatus.Completed, stored.Status);
        Assert.Empty(reqEvents);
        Assert.Single(sessEvents);
        Assert.Equal(InteractionSessionStatus.Completed, sessEvents[0].CurrentStatus);

        // Focus refreshed cleanly to remaining Npc candidate
        Assert.Single(selEvents);
        Assert.Equal(NpcId, selEvents[0].Current.FocusedInteractableId);
    }

    [Fact]
    public void UnexpectedUnregister_AtomicallyInvalidatesRequestsAndSessions_FreesOccupancy_RefreshesFocus_AndPreservesOtherTargets()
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
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both)])).IsSuccess);

        // Both players have [Chest(20), Npc(10)] cached in Manual
        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);
        Assert.True(system.UpdateSelection(
            PlayerB,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);

        // PlayerA starts Active session on Chest(Open), plus Pending requests on Chest(Inspect) and Npc(Talk)
        var reqAOpen = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, OpenId);
        var sessAOpen = system.ApproveRequest(reqAOpen.RequestId);
        Assert.True(sessAOpen.IsSuccess);

        var reqAInspect = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, InspectId);
        var reqATalk = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual);

        // PlayerB has Active session on Npc(Talk) and Pending request on Chest(Open)
        var reqBTalk = system.RequestInteraction(PlayerB, NpcId, InteractionSource.Manual);
        var sessBTalk = system.ApproveRequest(reqBTalk.RequestId);
        Assert.True(sessBTalk.IsSuccess);
        var reqBOpen = system.RequestFocusedInteraction(PlayerB, InteractionSource.Manual, OpenId);

        Assert.True(reqAInspect.IsSuccess);
        Assert.True(reqATalk.IsSuccess);
        Assert.True(reqBOpen.IsSuccess);

        var timeline = new List<string>();
        var firstCallbackCheckedAtomicity = false;
        using var reqSub = system.SubscribeRequestChanged(e =>
        {
            if (!firstCallbackCheckedAtomicity)
            {
                firstCallbackCheckedAtomicity = true;
                // All state transitions must already be committed before any callback executes
                Assert.False(system.IsRegistered(ChestId));
                Assert.False(system.HasActiveSession(PlayerA));
                Assert.True(system.HasActiveSession(PlayerB));
                Assert.Equal(NpcId, system.GetSelection(PlayerA, InteractionSource.Manual).FocusedInteractableId);
                Assert.Equal(NpcId, system.GetSelection(PlayerB, InteractionSource.Manual).FocusedInteractableId);
                Assert.Equal(1, system.PendingRequestCount);
            }

            timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}");
        });
        using var sessSub = system.SubscribeSessionChanged(e =>
            timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var selSub = system.SubscribeSelectionChanged(e =>
            timeline.Add($"Sel:{e.InteractorId.Value}:{e.Source}:{e.Current.FocusedInteractableId?.Value ?? "None"}"));

        // Unexpectedly unregister Chest while requests & sessions are live
        var unreg = system.UnregisterInteractable(ChestId);
        Assert.True(unreg.IsSuccess);
        Assert.True(firstCallbackCheckedAtomicity);

        // Strict deterministic FIFO order: Pending requests -> Active sessions -> Refreshed selections
        Assert.Equal(
            [
                $"Req:{reqAInspect.RequestId.Value}:Pending->Invalidated",
                $"Req:{reqBOpen.RequestId.Value}:Pending->Invalidated",
                $"Sess:{sessAOpen.Value!.SessionId.Value}:Active->Invalidated",
                "Sel:Player_A:Manual:Npc_Elder",
                "Sel:Player_B:Manual:Npc_Elder",
            ],
            timeline);

        // Verify Chest requests & session are terminal Invalidated; Npc request & PlayerB session are untouched
        Assert.True(system.TryGetRequest(reqAInspect.RequestId, out var invReqA));
        Assert.Equal(InteractionRequestStatus.Invalidated, invReqA.Status);
        Assert.True(system.TryGetRequest(reqBOpen.RequestId, out var invReqB));
        Assert.Equal(InteractionRequestStatus.Invalidated, invReqB.Status);
        Assert.True(system.TryGetSession(sessAOpen.Value.SessionId, out var invSessA));
        Assert.Equal(InteractionSessionStatus.Invalidated, invSessA.Status);

        Assert.True(system.TryGetRequest(reqATalk.RequestId, out var liveReqATalk));
        Assert.Equal(InteractionRequestStatus.Pending, liveReqATalk.Status);
        Assert.True(system.TryGetActiveSession(PlayerB, out var liveSessB));
        Assert.Equal(sessBTalk.Value!.SessionId, liveSessB.SessionId);

        // PlayerA's occupancy was freed -> can immediately approve pending Npc(Talk) request
        var approveATalk = system.ApproveRequest(reqATalk.RequestId);
        Assert.True(approveATalk.IsSuccess);
        Assert.Equal(NpcId, approveATalk.Value!.InteractableId);

        // Even if Chest is re-registered with the same ID, old invalidated handles stay rejected and dedup slot is free
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)])).IsSuccess);

        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.ApproveRequest(reqAInspect.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.ApproveRequest(reqBOpen.RequestId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CompleteSession(sessAOpen.Value.SessionId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CancelSession(sessAOpen.Value.SessionId).FailureReason);

        var freshChestReq = system.RequestInteraction(PlayerB, ChestId, InteractionSource.Manual);
        Assert.True(freshChestReq.IsSuccess);
        Assert.False(freshChestReq.WasDeduplicated);
        Assert.True(freshChestReq.RequestId > reqBOpen.RequestId);
    }

    [Fact]
    public void UnregisterInsideExtraVerify_InvalidatesRequestAndPreventsSessionStart_AndAllowsDynamicCrossHubSubscription()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)])).IsSuccess);

        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);

        var req = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        Assert.True(req.IsSuccess);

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
            var res = system.ApproveRequest(req.RequestId, _ =>
            {
                Assert.True(system.UnregisterInteractable(ChestId).IsSuccess);
                return true;
            });

            Assert.True(res.IsFailure);
            Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, res.FailureReason);
            Assert.False(system.HasActiveSession(PlayerA));
            Assert.True(system.TryGetRequest(req.RequestId, out var stored));
            Assert.Equal(InteractionRequestStatus.Invalidated, stored.Status);

            // Dynamic subscription attached during RequestChanged(Invalidated) received the queued SelectionChanged
            Assert.Single(selectionEvents);
            Assert.Equal(NpcId, selectionEvents[0].Current.FocusedInteractableId);
        }
        finally
        {
            dynamicSelSub?.Dispose();
        }
    }

    [Fact]
    public void UnregisterInteractable_WhenRemainingCandidateProviderThrows_StripsRemovedTargetFromAllSelectionsAndStillDeliversInvalidatedEvents()
    {
        var system = new InteractionSystem();
        var barrelId = InteractableId.Parse("Barrel_01");
        var shouldThrow = false;

        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)]),
            _ =>
            {
                if (shouldThrow)
                {
                    throw new InvalidOperationException("Simulated option provider failure.");
                }

                return [new InteractionOption(TalkId)];
            }).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(barrelId, [new InteractionOptionSpec(InspectId, InteractionTriggerSources.Manual)])).IsSuccess);

        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);
        Assert.True(system.UpdateSelection(
            PlayerB,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(barrelId, 10)]).IsSuccess);

        var reqA = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        var sessA = system.ApproveRequest(reqA.RequestId);
        Assert.True(sessA.IsSuccess);
        var reqB = system.RequestFocusedInteraction(PlayerB, InteractionSource.Manual);
        Assert.True(reqB.IsSuccess);

        var reqEvents = new List<InteractionRequestChangedEvent>();
        var sessEvents = new List<InteractionSessionChangedEvent>();
        var selEvents = new List<InteractionSelectionChangedEvent>();
        using var reqSub = system.SubscribeRequestChanged(reqEvents.Add);
        using var sessSub = system.SubscribeSessionChanged(sessEvents.Add);
        using var selSub = system.SubscribeSelectionChanged(selEvents.Add);

        shouldThrow = true;
        var ex = Assert.Throws<InvalidOperationException>(() => system.UnregisterInteractable(ChestId));
        Assert.Equal("Simulated option provider failure.", ex.Message);

        // Unregistered target must be completely stripped from state and ALL affected selections (including PlayerB)
        Assert.False(system.IsRegistered(ChestId));
        Assert.False(system.HasActiveSession(PlayerA));
        Assert.Equal(0, system.PendingRequestCount);
        Assert.Equal(0, system.ActiveSessionCount);

        var selA = system.GetSelection(PlayerA, InteractionSource.Manual);
        var selB = system.GetSelection(PlayerB, InteractionSource.Manual);
        Assert.DoesNotContain(selA.Candidates, c => c.InteractableId == ChestId);
        Assert.DoesNotContain(selB.Candidates, c => c.InteractableId == ChestId);
        Assert.NotEqual(ChestId, selA.FocusedInteractableId);
        Assert.NotEqual(ChestId, selB.FocusedInteractableId);

        // Committed Invalidated events must NOT be lost when the option provider throws
        var invReqEvent = Assert.Single(reqEvents);
        Assert.Equal(reqB.RequestId, invReqEvent.RequestId);
        Assert.Equal(InteractionRequestStatus.Invalidated, invReqEvent.CurrentStatus);

        var invSessEvent = Assert.Single(sessEvents);
        Assert.Equal(sessA.Value!.SessionId, invSessEvent.SessionId);
        Assert.Equal(InteractionSessionStatus.Invalidated, invSessEvent.CurrentStatus);

        // Subsequent operations after the exception must work cleanly (no stuck deferral/drain state)
        shouldThrow = false;
        var freshReq = system.RequestInteraction(PlayerA, barrelId, InteractionSource.Manual);
        Assert.True(freshReq.IsSuccess);
        Assert.Equal(2, reqEvents.Count);
        Assert.Equal(InteractionRequestStatus.Pending, reqEvents[1].CurrentStatus);
    }

    [Fact]
    public void UnregisterInteractable_WhenRemainingCandidateProviderReenters_DeliversInvalidatedEventsStrictlyBeforeReentrantEvents()
    {
        var system = new InteractionSystem();
        var playerC = InteractorId.Parse("Player_C");
        var barrelId = InteractableId.Parse("Barrel_01");
        var triggerReentry = false;

        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(barrelId, [new InteractionOptionSpec(InspectId, InteractionTriggerSources.Manual)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)]),
            _ =>
            {
                if (triggerReentry)
                {
                    triggerReentry = false;
                    var reentrantReq = system.RequestInteraction(playerC, barrelId, InteractionSource.Manual);
                    Assert.True(reentrantReq.IsSuccess);
                }

                return [new InteractionOption(TalkId)];
            }).IsSuccess);

        Assert.True(system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);

        var reqA = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        var sessA = system.ApproveRequest(reqA.RequestId);
        Assert.True(sessA.IsSuccess);
        var reqB = system.RequestInteraction(PlayerB, ChestId, InteractionSource.Manual);
        Assert.True(reqB.IsSuccess);

        var timeline = new List<string>();
        using var reqSub = system.SubscribeRequestChanged(e =>
            timeline.Add($"Req:{e.Request.InteractorId.Value}:{e.CurrentStatus}"));
        using var sessSub = system.SubscribeSessionChanged(e =>
            timeline.Add($"Sess:{e.Session.InteractorId.Value}:{e.CurrentStatus}"));
        using var selSub = system.SubscribeSelectionChanged(e =>
            timeline.Add($"Sel:{e.InteractorId.Value}:{e.Current.FocusedInteractableId?.Value ?? "<none>"}"));

        triggerReentry = true;
        Assert.True(system.UnregisterInteractable(ChestId).IsSuccess);

        // Committed Invalidated events from Chest MUST drain strictly BEFORE reentrant Player_C request event
        var invReqIdx = timeline.IndexOf("Req:Player_B:Invalidated");
        var invSessIdx = timeline.IndexOf("Sess:Player_A:Invalidated");
        var reentrantIdx = timeline.IndexOf("Req:Player_C:Pending");
        var selRefreshIdx = timeline.IndexOf("Sel:Player_A:Npc_Elder");

        Assert.True(invReqIdx >= 0);
        Assert.True(invSessIdx > invReqIdx);
        Assert.True(reentrantIdx > invSessIdx, $"Expected Invalidated before reentrant event, got: [{string.Join(", ", timeline)}]");
        Assert.True(selRefreshIdx > invSessIdx);
    }
}