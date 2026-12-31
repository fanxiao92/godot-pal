using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

/// <summary>
/// End-to-end black-box contract acceptance suite for Spec #889 (Interaction 1/2) and Ticket #899.
/// Exercises only public APIs (<see cref="InteractionSystem"/> and <see cref="InteractableSpecValidator"/>),
/// pure data inputs, and inline lambdas (zero mock frameworks, zero reflection) across all five
/// specification acceptance groups plus deterministic twin-run replay and multi-instance isolation.
/// </summary>
public sealed class InteractionEndToEndContractAcceptanceTests
{
    private static readonly InteractorId HeroId = InteractorId.Parse("Hero");
    private static readonly InteractorId CompanionId = InteractorId.Parse("Companion");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Innkeeper");
    private static readonly InteractableId TrapZoneId = InteractableId.Parse("Zone_Trigger");
    private static readonly InteractableId SwitchId = InteractableId.Parse("Switch_Gate");
    private static readonly InteractableId UnregisteredId = InteractableId.Parse("Ghost_Object");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId InspectId = InteractionOptionId.Parse("Inspect");
    private static readonly InteractionOptionId UnlockId = InteractionOptionId.Parse("Unlock");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");
    private static readonly InteractionOptionId ShopId = InteractionOptionId.Parse("Shop");
    private static readonly InteractionOptionId StepOnId = InteractionOptionId.Parse("StepOn");
    private static readonly InteractionOptionId FlipId = InteractionOptionId.Parse("Flip");

    [Fact]
    public void ScenarioGroup1_SelectionDeterminismDynamicOptionsStationaryContactAndDualSources()
    {
        var system = new InteractionSystem();
        var chestOpened = false;
        var hasKey = false;
        var storyReady = false;

        var chestSpec = new InteractableSpec(
            ChestId,
            [
                new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual, Priority: 10),
                new InteractionOptionSpec(InspectId, InteractionTriggerSources.Manual, Priority: 5),
            ],
            defaultOptionId: OpenId);

        Assert.True(system.RegisterInteractable(chestSpec, query =>
        {
            if (query.Source != InteractionSource.Manual || chestOpened)
            {
                return [];
            }

            if (hasKey)
            {
                return
                [
                    new InteractionOption(OpenId, Priority: 10, InteractionCompletionMode.External),
                    new InteractionOption(UnlockId, Priority: 20, InteractionCompletionMode.External),
                ];
            }

            return [new InteractionOption(OpenId, Priority: 10, InteractionCompletionMode.External)];
        }).IsSuccess);

        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual, Priority: 10)])).IsSuccess);

        Assert.True(system.RegisterInteractable(
            new InteractableSpec(TrapZoneId, [new InteractionOptionSpec(StepOnId, InteractionTriggerSources.Contact, Priority: 10)]),
            query => query.Source == InteractionSource.Contact && storyReady
                ? [new InteractionOption(StepOnId, Priority: 10, InteractionCompletionMode.Immediate)]
                : []).IsSuccess);

        var selectionEvents = new List<InteractionSelectionChangedEvent>();
        using var selSub = system.SubscribeSelectionChanged(selectionEvents.Add);

        // 1. Priority wins over input order ("closer" low-priority candidate loses); unregistered & duplicate merged
        var first = system.UpdateSelection(
            HeroId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(UnregisteredId, Priority: 999),
                new InteractionCandidate(ChestId, Priority: 1),
                new InteractionCandidate(NpcId, Priority: 10),
                new InteractionCandidate(ChestId, Priority: 5),
            ]);
        Assert.True(first.IsSuccess);
        Assert.Equal(NpcId, first.Value!.FocusedInteractableId);
        Assert.Equal(2, first.Value.Candidates.Count);
        Assert.Equal(new InteractionCandidate(NpcId, 10), first.Value.Candidates[0]);
        Assert.Equal(new InteractionCandidate(ChestId, 5), first.Value.Candidates[1]);
        Assert.Single(selectionEvents);

        // 2. Identical effective snapshot suppresses SelectionChanged
        var repeat = system.UpdateSelection(
            HeroId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(NpcId, Priority: 10),
                new InteractionCandidate(ChestId, Priority: 5),
            ]);
        Assert.True(repeat.IsSuccess);
        Assert.Single(selectionEvents);

        // 3. Equal priority is 100% deterministic by input order
        var tieA = system.UpdateSelection(
            HeroId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, Priority: 10),
                new InteractionCandidate(NpcId, Priority: 10),
            ]);
        Assert.Equal(ChestId, tieA.Value!.FocusedInteractableId);

        // 4. Dynamic option addition (obtaining key reveals Unlock) updates snapshot
        hasKey = true;
        var withKey = system.UpdateSelection(
            HeroId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, Priority: 10),
                new InteractionCandidate(NpcId, Priority: 10),
            ]);
        Assert.Equal(2, withKey.Value!.AvailableOptions.Count);
        Assert.Equal(UnlockId, withKey.Value.AvailableOptions[0].OptionId);
        Assert.Equal(OpenId, withKey.Value.DefaultOption!.Value.OptionId);

        // 5. Opened chest yields zero options and is silently filtered so Npc behind it becomes focused
        chestOpened = true;
        var afterOpened = system.UpdateSelection(
            HeroId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, Priority: 100),
                new InteractionCandidate(NpcId, Priority: 1),
            ]);
        Assert.Equal(NpcId, afterOpened.Value!.FocusedInteractableId);
        Assert.Single(afterOpened.Value.Candidates);

        // 6. Stationary Contact check: initially false -> empty; world flag flips true without movement -> selected!
        //    Manual focus on Npc stays completely untouched throughout.
        var contactBefore = system.UpdateSelection(HeroId, InteractionSource.Contact, [new InteractionCandidate(TrapZoneId, 1)]);
        Assert.False(contactBefore.Value!.HasFocus);
        Assert.Equal(NpcId, system.GetSelection(HeroId, InteractionSource.Manual).FocusedInteractableId);

        storyReady = true;
        var contactAfter = system.UpdateSelection(HeroId, InteractionSource.Contact, [new InteractionCandidate(TrapZoneId, 1)]);
        Assert.True(contactAfter.Value!.HasFocus);
        Assert.Equal(TrapZoneId, contactAfter.Value.FocusedInteractableId);
        Assert.Equal(NpcId, system.GetSelection(HeroId, InteractionSource.Manual).FocusedInteractableId);
    }

    [Fact]
    public void ScenarioGroup2_DefaultOptionResolutionStaticValidationAndRegistrationRejection()
    {
        // Static validation catches invalid ID, duplicate OptionId (case-insensitive), empty sources, and dangling DefaultOptionId
        var invalidSpec = new InteractableSpec(
            InteractableId.Invalid,
            [
                new InteractionOptionSpec(OpenId, InteractionTriggerSources.None, Priority: 1),
                new InteractionOptionSpec(InteractionOptionId.Parse("open"), InteractionTriggerSources.Manual, Priority: 2),
            ],
            defaultOptionId: TalkId);

        var report = InteractableSpecValidator.Validate(invalidSpec);
        Assert.False(report.IsValid);
        Assert.Contains(report.Diagnostics, d => d.Code == InteractableSpecValidationCodes.InvalidInteractableId);
        Assert.Contains(report.Diagnostics, d => d.Code == InteractableSpecValidationCodes.DuplicateOptionId);
        Assert.Contains(report.Diagnostics, d => d.Code == InteractableSpecValidationCodes.EmptyAllowedSources);
        Assert.Contains(report.Diagnostics, d => d.Code == InteractableSpecValidationCodes.UnknownDefaultOptionReference);

        var system = new InteractionSystem();
        Assert.Equal(InteractionFailureReason.InvalidSpec, system.RegisterInteractable(invalidSpec).FailureReason);
        Assert.Equal(0, system.RegisteredInteractableCount);

        // DefaultOptionId wins when available; falls back to option priority + stable order when dynamically hidden
        var allowTalk = true;
        var npcSpec = new InteractableSpec(
            NpcId,
            [
                new InteractionOptionSpec(InspectId, InteractionTriggerSources.Manual, Priority: 20),
                new InteractionOptionSpec(ShopId, InteractionTriggerSources.Manual, Priority: 20),
                new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual, Priority: 5),
            ],
            defaultOptionId: TalkId);

        Assert.True(InteractableSpecValidator.Validate(npcSpec).IsValid);
        Assert.True(system.RegisterInteractable(npcSpec, _ => allowTalk
            ? [
                new InteractionOption(InspectId, Priority: 20, InteractionCompletionMode.External),
                new InteractionOption(ShopId, Priority: 20, InteractionCompletionMode.External),
                new InteractionOption(TalkId, Priority: 5, InteractionCompletionMode.External),
            ]
            : [
                new InteractionOption(InspectId, Priority: 20, InteractionCompletionMode.External),
                new InteractionOption(ShopId, Priority: 20, InteractionCompletionMode.External),
            ]).IsSuccess);

        // Duplicate registration fails and NEVER overwrites the existing interactable
        var overwriteSpec = new InteractableSpec(NpcId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)]);
        Assert.Equal(InteractionFailureReason.DuplicateInteractable, system.RegisterInteractable(overwriteSpec).FailureReason);
        Assert.True(system.TryGetInteractableSpec(NpcId, out var storedSpec));
        Assert.Equal(3, storedSpec.Options.Count);

        var selWithTalk = system.UpdateSelection(HeroId, InteractionSource.Manual, [new InteractionCandidate(NpcId, 10)]);
        Assert.Equal(TalkId, selWithTalk.Value!.DefaultOption!.Value.OptionId);

        allowTalk = false;
        var selFallback = system.UpdateSelection(HeroId, InteractionSource.Manual, [new InteractionCandidate(NpcId, 10)]);
        Assert.Equal(InspectId, selFallback.Value!.DefaultOption!.Value.OptionId);
    }

    [Fact]
    public void ScenarioGroup3_RequestDeduplicationReverificationNoSilentSwapAndBusyPreservation()
    {
        var system = new InteractionSystem();
        var chestOpenAllowed = true;

        Assert.True(system.RegisterInteractable(
            new InteractableSpec(
                ChestId,
                [
                    new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both, Priority: 10),
                    new InteractionOptionSpec(InspectId, InteractionTriggerSources.Both, Priority: 5),
                ],
                defaultOptionId: OpenId),
            _ => chestOpenAllowed
                ? [
                    new InteractionOption(OpenId, Priority: 10, InteractionCompletionMode.External),
                    new InteractionOption(InspectId, Priority: 5, InteractionCompletionMode.External),
                ]
                : [new InteractionOption(InspectId, Priority: 5, InteractionCompletionMode.External)]).IsSuccess);

        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both, Priority: 10)])).IsSuccess);

        Assert.True(system.UpdateSelection(
            HeroId,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);
        Assert.True(system.UpdateSelection(
            HeroId,
            InteractionSource.Contact,
            [new InteractionCandidate(ChestId, 20)]).IsSuccess);

        // 1. Deduplication across Manual & Contact for identical (Interactor, Target, Option)
        var reqOpenManual = system.RequestFocusedInteraction(HeroId, InteractionSource.Manual, OpenId);
        var reqOpenContact = system.RequestFocusedInteraction(HeroId, InteractionSource.Contact, OpenId);
        Assert.True(reqOpenManual.IsSuccess);
        Assert.False(reqOpenManual.WasDeduplicated);
        Assert.True(reqOpenContact.IsSuccess);
        Assert.True(reqOpenContact.WasDeduplicated);
        Assert.Equal(reqOpenManual.RequestId, reqOpenContact.RequestId);

        // 2. Different option & different target coexist as independent Pending requests
        var reqInspect = system.RequestFocusedInteraction(HeroId, InteractionSource.Manual, InspectId);
        var reqNpc = system.RequestInteraction(HeroId, NpcId, InteractionSource.Manual, TalkId);
        Assert.True(reqInspect.IsSuccess);
        Assert.True(reqNpc.IsSuccess);
        Assert.Equal(3, system.PendingRequestCount);

        // 3. Losing focus does NOT cancel Pending requests
        Assert.True(system.UpdateSelection(HeroId, InteractionSource.Manual, []).IsSuccess);
        Assert.True(system.UpdateSelection(HeroId, InteractionSource.Contact, []).IsSuccess);
        Assert.Equal(3, system.PendingRequestCount);

        // 4. Approve Npc -> Hero is busy; approving Chest(Inspect) returns InteractorBusy and keeps it Pending without preempting Npc session
        var sessNpc = system.ApproveRequest(reqNpc.RequestId);
        Assert.True(sessNpc.IsSuccess);
        Assert.Equal(InteractionFailureReason.RequestAlreadyResolved, system.ApproveRequest(reqNpc.RequestId).FailureReason);

        var busyRes = system.ApproveRequest(reqInspect.RequestId);
        Assert.True(busyRes.IsFailure);
        Assert.Equal(InteractionFailureReason.InteractorBusy, busyRes.FailureReason);
        Assert.True(system.TryGetRequest(reqInspect.RequestId, out var stillPending));
        Assert.Equal(InteractionRequestStatus.Pending, stillPending.Status);
        Assert.True(system.TryGetActiveSession(HeroId, out var currentSession));
        Assert.Equal(sessNpc.Value!.SessionId, currentSession.SessionId);

        // 5. Complete Npc session, disable Chest(Open), focus Npc nearby -> Approve Chest(Open) MUST reject (never swap to Npc!)
        Assert.True(system.CompleteSession(sessNpc.Value.SessionId).IsSuccess);
        Assert.True(system.UpdateSelection(HeroId, InteractionSource.Manual, [new InteractionCandidate(NpcId, 50)]).IsSuccess);
        chestOpenAllowed = false;

        var rejectedOpen = system.ApproveRequest(reqOpenManual.RequestId);
        Assert.True(rejectedOpen.IsFailure);
        Assert.Equal(InteractionFailureReason.OptionUnavailable, rejectedOpen.FailureReason);
        Assert.False(system.HasActiveSession(HeroId));
        Assert.True(system.TryGetRequest(reqOpenManual.RequestId, out var rejectedStored));
        Assert.Equal(InteractionRequestStatus.Rejected, rejectedStored.Status);

        // 6. Extra verification failure rejects cleanly without swapping targets
        var extraRejected = system.ApproveRequest(reqInspect.RequestId, _ => false);
        Assert.True(extraRejected.IsFailure);
        Assert.Equal(InteractionFailureReason.VerificationFailed, extraRejected.FailureReason);
        Assert.False(system.HasActiveSession(HeroId));
        Assert.True(system.TryGetRequest(reqInspect.RequestId, out var extraRejectedStored));
        Assert.Equal(InteractionRequestStatus.Rejected, extraRejectedStored.Status);
    }

    [Fact]
    public void ScenarioGroup4_SessionModesNormalVsUnexpectedUnregisterStaleProtectionAndMultiInteractorIndependence()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both, 10, InteractionCompletionMode.External)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both, 10, InteractionCompletionMode.External)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(SwitchId, [new InteractionOptionSpec(FlipId, InteractionTriggerSources.Both, 10, InteractionCompletionMode.Immediate)])).IsSuccess);

        var timeline = new List<string>();
        using var reqSub = system.SubscribeRequestChanged(e => timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var sessSub = system.SubscribeSessionChanged(e => timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var selSub = system.SubscribeSelectionChanged(e => timeline.Add($"Sel:{e.InteractorId.Value}:{e.Current.FocusedInteractableId?.Value ?? "<none>"}"));

        // 1. Immediate session allocates handle, emits Approved -> Active -> Completed, and releases occupancy synchronously
        var reqSwitch = system.RequestInteraction(HeroId, SwitchId, InteractionSource.Manual);
        var sessSwitch = system.ApproveRequest(reqSwitch.RequestId);
        Assert.True(sessSwitch.IsSuccess);
        Assert.Equal(InteractionSessionStatus.Completed, sessSwitch.Value!.Status);
        Assert.False(system.HasActiveSession(HeroId));
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CompleteSession(sessSwitch.Value.SessionId).FailureReason);

        // 2. Multi-interactor independence: Hero interacts with Chest while Companion interacts with Npc simultaneously
        Assert.True(system.UpdateSelection(HeroId, InteractionSource.Manual, [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]).IsSuccess);
        var reqHeroChest = system.RequestFocusedInteraction(HeroId, InteractionSource.Manual);
        var sessHeroChest = system.ApproveRequest(reqHeroChest.RequestId);
        Assert.True(sessHeroChest.IsSuccess);

        var reqCompanionNpc = system.RequestInteraction(CompanionId, NpcId, InteractionSource.Manual);
        var sessCompanionNpc = system.ApproveRequest(reqCompanionNpc.RequestId);
        Assert.True(sessCompanionNpc.IsSuccess);
        Assert.Equal(2, system.ActiveSessionCount);

        // Losing focus does NOT interrupt Hero's active session
        Assert.True(system.UpdateSelection(HeroId, InteractionSource.Manual, []).IsSuccess);
        Assert.True(system.HasActiveSession(HeroId));

        // 3. Normal chest open: CompleteSession BEFORE UnregisterInteractable -> keeps Completed, zero Invalidated
        timeline.Clear();
        Assert.True(system.CompleteSession(sessHeroChest.Value!.SessionId).IsSuccess);
        Assert.True(system.UnregisterInteractable(ChestId).IsSuccess);
        Assert.Equal([$"Sess:{sessHeroChest.Value.SessionId.Value}:Active->Completed"], timeline);
        Assert.True(system.TryGetSession(sessHeroChest.Value.SessionId, out var completedChest));
        Assert.Equal(InteractionSessionStatus.Completed, completedChest.Status);

        // 4. Cancel then re-apply: stale session handle can NEVER cancel or complete the new session
        Assert.True(system.CancelSession(sessCompanionNpc.Value!.SessionId, "interrupted").IsSuccess);
        var reqCompanionRetry = system.RequestInteraction(CompanionId, NpcId, InteractionSource.Manual);
        Assert.True(reqCompanionRetry.IsSuccess);
        Assert.True(reqCompanionRetry.RequestId > reqCompanionNpc.RequestId);
        var sessCompanionRetry = system.ApproveRequest(reqCompanionRetry.RequestId);
        Assert.True(sessCompanionRetry.IsSuccess);
        Assert.True(sessCompanionRetry.Value!.SessionId > sessCompanionNpc.Value.SessionId);

        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CompleteSession(sessCompanionNpc.Value.SessionId).FailureReason);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CancelSession(sessCompanionNpc.Value.SessionId).FailureReason);
        Assert.True(system.TryGetActiveSession(CompanionId, out var activeRetry));
        Assert.Equal(sessCompanionRetry.Value.SessionId, activeRetry.SessionId);

        // 5. Unexpected unregister invalidates active session & pending requests and promotes remaining focus
        Assert.True(system.UpdateSelection(HeroId, InteractionSource.Manual, [new InteractionCandidate(NpcId, 20), new InteractionCandidate(SwitchId, 10)]).IsSuccess);
        var reqHeroNpc = system.RequestFocusedInteraction(HeroId, InteractionSource.Manual);
        Assert.True(reqHeroNpc.IsSuccess);

        timeline.Clear();
        Assert.True(system.UnregisterInteractable(NpcId).IsSuccess);
        Assert.Equal(
            [
                $"Req:{reqHeroNpc.RequestId.Value}:Pending->Invalidated",
                $"Sess:{sessCompanionRetry.Value.SessionId.Value}:Active->Invalidated",
                "Sel:Hero:Switch_Gate",
            ],
            timeline);
        Assert.False(system.HasActiveSession(CompanionId));
    }

    [Fact]
    public void ScenarioGroup5_CleanResetReentrancyProtectionDeterminismAndMultiInstanceIsolation()
    {
        var runA = ExecuteFullLifecycleDeterminismScenario();
        var runB = ExecuteFullLifecycleDeterminismScenario();

        Assert.Equal(runA.Timeline, runB.Timeline);
        Assert.Equal(runA.FinalRequestId, runB.FinalRequestId);
        Assert.Equal(runA.FinalSessionId, runB.FinalSessionId);
        Assert.NotEmpty(runA.Timeline);

        // Multi-instance isolation: two InteractionSystem instances never share state or ID sequences
        var worldA = new InteractionSystem();
        var worldB = new InteractionSystem();
        Assert.True(worldA.RegisterInteractable(new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)])).IsSuccess);
        Assert.True(worldB.RegisterInteractable(new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)])).IsSuccess);

        var reqA1 = worldA.RequestInteraction(HeroId, ChestId, InteractionSource.Manual);
        var reqA2 = worldA.RequestInteraction(CompanionId, ChestId, InteractionSource.Manual);
        var reqB1 = worldB.RequestInteraction(HeroId, ChestId, InteractionSource.Manual);

        Assert.Equal(new InteractionRequestId(1UL), reqA1.RequestId);
        Assert.Equal(new InteractionRequestId(2UL), reqA2.RequestId);
        Assert.Equal(new InteractionRequestId(1UL), reqB1.RequestId);

        worldA.Clear();
        Assert.Equal(0, worldA.RegisteredInteractableCount);
        Assert.Equal(1, worldB.RegisteredInteractableCount);
        Assert.Equal(1, worldB.PendingRequestCount);
    }

    private static DeterminismOutcome ExecuteFullLifecycleDeterminismScenario()
    {
        var system = new InteractionSystem(maxReentrancyRounds: 3);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both, 10, InteractionCompletionMode.External)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both, 10, InteractionCompletionMode.External)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(SwitchId, [new InteractionOptionSpec(FlipId, InteractionTriggerSources.Both, 10, InteractionCompletionMode.Immediate)])).IsSuccess);

        var timeline = new List<string>();
        var triggerLoop = false;

        using var selSub = system.SubscribeSelectionChanged(e =>
        {
            timeline.Add($"Sel:{e.InteractorId.Value}:{e.Source}:{e.Current.FocusedInteractableId?.Value ?? "<none>"}");
            if (triggerLoop)
            {
                var next = e.Current.FocusedInteractableId == ChestId ? NpcId : ChestId;
                system.UpdateSelection(HeroId, InteractionSource.Manual, [new InteractionCandidate(next, 10)]);
            }
        });
        using var reqSub = system.SubscribeRequestChanged(e =>
            timeline.Add($"Req:{e.RequestId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));
        using var sessSub = system.SubscribeSessionChanged(e =>
            timeline.Add($"Sess:{e.SessionId.Value}:{e.PreviousStatus}->{e.CurrentStatus}"));

        // Phase 1: Normal flow + ClearInteractor isolating Companion
        Assert.True(system.UpdateSelection(HeroId, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]).IsSuccess);
        Assert.True(system.UpdateSelection(CompanionId, InteractionSource.Manual, [new InteractionCandidate(NpcId, 10)]).IsSuccess);

        var reqHero = system.RequestFocusedInteraction(HeroId, InteractionSource.Manual);
        var sessHero = system.ApproveRequest(reqHero.RequestId);
        Assert.True(sessHero.IsSuccess);

        var reqCompanion = system.RequestFocusedInteraction(CompanionId, InteractionSource.Manual);
        Assert.True(reqCompanion.IsSuccess);

        Assert.True(system.ClearInteractor(HeroId).IsSuccess);
        Assert.Equal(InteractionFailureReason.SessionAlreadyEnded, system.CompleteSession(sessHero.Value!.SessionId).FailureReason);
        Assert.Equal(NpcId, system.GetSelection(CompanionId, InteractionSource.Manual).FocusedInteractableId);

        // Phase 2: Scene Clear invalidates remaining Companion state, preserves monotonic counters, rejects late callbacks
        system.Clear();
        Assert.Equal(InteractionFailureReason.RequestNotFound, system.ApproveRequest(reqCompanion.RequestId).FailureReason);

        // Re-register emits zero events and does not auto-select or auto-request
        var countBeforeReregister = timeline.Count;
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both, 10, InteractionCompletionMode.External)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both, 10, InteractionCompletionMode.External)])).IsSuccess);
        Assert.Equal(countBeforeReregister, timeline.Count);

        // Phase 3: Infinite reentrancy throws deterministic exception and leaves dispatcher clean
        triggerLoop = true;
        var ex = Assert.Throws<InteractionReentrancyLimitExceededException>(() =>
            system.UpdateSelection(HeroId, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]));
        Assert.Equal(3, ex.MaxRounds);

        triggerLoop = false;
        var postRecoveryReq = system.RequestInteraction(HeroId, ChestId, InteractionSource.Manual);
        Assert.True(postRecoveryReq.IsSuccess);
        Assert.True(postRecoveryReq.RequestId > reqCompanion.RequestId);

        var postRecoverySess = system.ApproveRequest(postRecoveryReq.RequestId);
        Assert.True(postRecoverySess.IsSuccess);
        Assert.True(postRecoverySess.Value!.SessionId > sessHero.Value.SessionId);
        Assert.True(system.CompleteSession(postRecoverySess.Value.SessionId).IsSuccess);

        return new DeterminismOutcome(timeline, postRecoveryReq.RequestId, postRecoverySess.Value.SessionId);
    }

    private sealed record DeterminismOutcome(
        IReadOnlyList<string> Timeline,
        InteractionRequestId FinalRequestId,
        InteractionSessionId FinalSessionId);
}