using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemDynamicOptionsTests
{
    private static readonly InteractorId PlayerId = InteractorId.Parse("Player_1");
    private static readonly InteractorId CompanionId = InteractorId.Parse("Companion_2");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId TriggerZoneId = InteractableId.Parse("Zone_Cutscene");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Merchant");

    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId InspectId = InteractionOptionId.Parse("Inspect");
    private static readonly InteractionOptionId UnlockId = InteractionOptionId.Parse("Unlock");
    private static readonly InteractionOptionId TriggerId = InteractionOptionId.Parse("Trigger");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");
    private static readonly InteractionOptionId TradeId = InteractionOptionId.Parse("Trade");

    [Fact]
    public void StaticProjection_FiltersByAllowedSources_AndSortsByPriorityAndStableOrder()
    {
        var system = new InteractionSystem();
        var spec = new InteractableSpec(
            ChestId,
            [
                new InteractionOptionSpec(InspectId, InteractionTriggerSources.Manual, Priority: 5, InteractionCompletionMode.Immediate),
                new InteractionOptionSpec(TriggerId, InteractionTriggerSources.Contact, Priority: 100, InteractionCompletionMode.Immediate),
                new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both, Priority: 10, InteractionCompletionMode.External),
                new InteractionOptionSpec(UnlockId, InteractionTriggerSources.Manual, Priority: 10, InteractionCompletionMode.External),
            ]);
        Assert.True(system.RegisterInteractable(spec).IsSuccess);

        var manual = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(ChestId)]).Value!;
        Assert.Equal(
            [
                new InteractionOption(OpenId, Priority: 10, InteractionCompletionMode.External),
                new InteractionOption(UnlockId, Priority: 10, InteractionCompletionMode.External),
                new InteractionOption(InspectId, Priority: 5, InteractionCompletionMode.Immediate),
            ],
            manual.AvailableOptions);
        Assert.Equal(new InteractionOption(OpenId, Priority: 10, InteractionCompletionMode.External), manual.DefaultOption);

        var contact = system.UpdateSelection(PlayerId, InteractionSource.Contact, [new InteractionCandidate(ChestId)]).Value!;
        Assert.Equal(
            [
                new InteractionOption(TriggerId, Priority: 100, InteractionCompletionMode.Immediate),
                new InteractionOption(OpenId, Priority: 10, InteractionCompletionMode.External),
            ],
            contact.AvailableOptions);
        Assert.Equal(new InteractionOption(TriggerId, Priority: 100, InteractionCompletionMode.Immediate), contact.DefaultOption);
    }

    [Fact]
    public void DynamicProvider_ReceivesFullQueryContext_AndCanHideExposeReprioritizeOrAddOptions()
    {
        var system = new InteractionSystem();
        var spec = new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual, Priority: 10)]);

        var hasKey = false;
        var isOpened = false;
        InteractionOptionQuery? capturedQuery = null;

        Assert.True(system.RegisterInteractable(spec, query =>
        {
            capturedQuery = query;
            if (isOpened)
            {
                return [];
            }

            if (query.InteractorId == CompanionId)
            {
                return [new InteractionOption(InspectId, Priority: 1, InteractionCompletionMode.Immediate)];
            }

            return hasKey
                ? [
                    new InteractionOption(InspectId, Priority: 5, InteractionCompletionMode.Immediate),
                    new InteractionOption(UnlockId, Priority: 50, InteractionCompletionMode.External),
                ]
                : [
                    new InteractionOption(InspectId, Priority: 5, InteractionCompletionMode.Immediate),
                ];
        }).IsSuccess);

        // Initial check: Player sees only Inspect
        var snap1 = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(ChestId)]).Value!;
        Assert.NotNull(capturedQuery);
        Assert.Equal(PlayerId, capturedQuery!.Value.InteractorId);
        Assert.Equal(ChestId, capturedQuery.Value.InteractableId);
        Assert.Equal(InteractionSource.Manual, capturedQuery.Value.Source);
        Assert.Same(spec, capturedQuery.Value.Spec);
        Assert.Equal([new InteractionOption(InspectId, Priority: 5, InteractionCompletionMode.Immediate)], snap1.AvailableOptions);

        // Player obtains key -> next check exposes Unlock at higher priority
        hasKey = true;
        var snap2 = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(ChestId)]).Value!;
        Assert.Equal(
            [
                new InteractionOption(UnlockId, Priority: 50, InteractionCompletionMode.External),
                new InteractionOption(InspectId, Priority: 5, InteractionCompletionMode.Immediate),
            ],
            snap2.AvailableOptions);
        Assert.Equal(UnlockId, snap2.DefaultOption!.Value.OptionId);

        // Companion queries the same interactable with different context
        var companionSnap = system.UpdateSelection(CompanionId, InteractionSource.Manual, [new InteractionCandidate(ChestId)]).Value!;
        Assert.Equal([new InteractionOption(InspectId, Priority: 1, InteractionCompletionMode.Immediate)], companionSnap.AvailableOptions);

        // Chest opened -> returns 0 options -> silently filtered out so it does not block Npc behind it
        Assert.True(system.RegisterInteractable(new InteractableSpec(
            NpcId,
            [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)])).IsSuccess);
        isOpened = true;
        var snap3 = system.UpdateSelection(
            PlayerId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, Priority: 100),
                new InteractionCandidate(NpcId, Priority: 1),
            ]).Value!;
        Assert.Equal(NpcId, snap3.FocusedInteractableId);
        Assert.Single(snap3.Candidates);
    }

    [Fact]
    public void DynamicProvider_FiltersInvalidOptions_AndDeduplicatesByHighestPriorityAndStableOrder()
    {
        var system = new InteractionSystem();
        var spec = new InteractableSpec(
            NpcId,
            [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)]);

        Assert.True(system.RegisterInteractable(spec, _ =>
        [
            new InteractionOption(InteractionOptionId.Invalid, Priority: 999),
            new InteractionOption(InspectId, Priority: 999, CompletionMode: (InteractionCompletionMode)77),
            new InteractionOption(TalkId, Priority: 5, InteractionCompletionMode.External),
            new InteractionOption(TradeId, Priority: 10, InteractionCompletionMode.External),
            new InteractionOption(InteractionOptionId.Parse("talk"), Priority: 10, InteractionCompletionMode.Immediate),
            new InteractionOption(InteractionOptionId.Parse("TRADE"), Priority: 10, InteractionCompletionMode.Immediate),
        ]).IsSuccess);

        var snapshot = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(NpcId)]).Value!;

        // Trade (priority 10, index 3) keeps earliest occurrence (External);
        // Talk upgraded to priority 10 at index 4 (Immediate) comes after Trade at index 3.
        Assert.Equal(
            [
                new InteractionOption(TradeId, Priority: 10, InteractionCompletionMode.External),
                new InteractionOption(InteractionOptionId.Parse("talk"), Priority: 10, InteractionCompletionMode.Immediate),
            ],
            snapshot.AvailableOptions);
        Assert.Equal(TradeId, snapshot.DefaultOption!.Value.OptionId);
    }

    [Fact]
    public void DynamicProvider_ReturningNull_TreatsInteractableAsHavingZeroAvailableOptions()
    {
        var system = new InteractionSystem();
        var spec = new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)]);
        Assert.True(system.RegisterInteractable(spec, _ => null).IsSuccess);

        var snapshot = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(ChestId)]).Value!;
        Assert.False(snapshot.HasFocus);
        Assert.Empty(snapshot.Candidates);
        Assert.Empty(snapshot.AvailableOptions);
        Assert.Null(snapshot.DefaultOption);
    }

    [Fact]
    public void ContactReevaluation_WithoutMovement_SelectsTargetAsSoonAsWorldConditionBecomesTrue()
    {
        var system = new InteractionSystem();
        var questReady = false;
        var zoneSpec = new InteractableSpec(
            TriggerZoneId,
            [new InteractionOptionSpec(TriggerId, InteractionTriggerSources.Contact, CompletionMode: InteractionCompletionMode.Immediate)]);

        Assert.True(system.RegisterInteractable(zoneSpec, query =>
            questReady && query.Source == InteractionSource.Contact
                ? [new InteractionOption(TriggerId, Priority: 10, InteractionCompletionMode.Immediate)]
                : []).IsSuccess);

        var events = new List<InteractionSelectionChangedEvent>();
        using var sub = system.SubscribeSelectionChanged(events.Add);

        // Player is standing inside contact trigger while quest condition is false -> no focus, no event
        var before = system.UpdateSelection(PlayerId, InteractionSource.Contact, [new InteractionCandidate(TriggerZoneId)]).Value!;
        Assert.False(before.HasFocus);
        Assert.Empty(events);

        // World condition becomes true while player has NOT moved -> same candidate list now selects trigger zone
        questReady = true;
        var after = system.UpdateSelection(PlayerId, InteractionSource.Contact, [new InteractionCandidate(TriggerZoneId)]).Value!;
        Assert.True(after.HasFocus);
        Assert.Equal(TriggerZoneId, after.FocusedInteractableId);
        Assert.Equal(TriggerId, after.DefaultOption!.Value.OptionId);
        Assert.Single(events);
        Assert.False(events[0].Previous.HasFocus);
        Assert.True(events[0].Current.HasFocus);
    }

    [Fact]
    public void DefaultOption_PrefersSpecDefaultOptionIdWhenAvailable_AndFallsBackToPriorityThenStableOrderWhenHidden()
    {
        var system = new InteractionSystem();
        var allowDefault = true;
        var spec = new InteractableSpec(
            NpcId,
            [
                new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual, Priority: 1),
                new InteractionOptionSpec(TradeId, InteractionTriggerSources.Manual, Priority: 50),
                new InteractionOptionSpec(InspectId, InteractionTriggerSources.Manual, Priority: 50),
            ],
            defaultOptionId: InteractionOptionId.Parse("talk"));

        Assert.True(system.RegisterInteractable(spec, _ =>
            allowDefault
                ? [
                    new InteractionOption(TradeId, Priority: 50),
                    new InteractionOption(InspectId, Priority: 50),
                    new InteractionOption(InteractionOptionId.Parse("TALK"), Priority: 1),
                ]
                : [
                    new InteractionOption(InspectId, Priority: 50),
                    new InteractionOption(TradeId, Priority: 50),
                ]).IsSuccess);

        // DefaultOptionId ("talk") wins even though Trade & Inspect have higher priority 50
        var withDefault = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(NpcId)]).Value!;
        Assert.Equal(TalkId, withDefault.DefaultOption!.Value.OptionId);
        Assert.Equal(1, withDefault.DefaultOption.Value.Priority);

        // Once DefaultOptionId is dynamically hidden, fallback picks highest priority + earliest stable order (Inspect)
        allowDefault = false;
        var fallback = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(NpcId)]).Value!;
        Assert.Equal(InspectId, fallback.DefaultOption!.Value.OptionId);
    }

    [Fact]
    public void UpdateSelection_WhenOptionProviderUnregistersSelf_DoesNotKeepDeadTargetAsFocusOrAllowFocusedRequest()
    {
        var system = new InteractionSystem();
        var spec = new InteractableSpec(
            NpcId,
            [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)]);

        Assert.True(system.RegisterInteractable(spec, _ =>
        {
            Assert.True(system.UnregisterInteractable(NpcId).IsSuccess);
            return [new InteractionOption(TalkId)];
        }).IsSuccess);

        var result = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(NpcId, 10)]);
        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.HasFocus);
        Assert.Empty(result.Value.Candidates);
        Assert.False(system.GetSelection(PlayerId, InteractionSource.Manual).HasFocus);

        // RequestFocusedInteraction must never create a pending request targeting the unregistered interactable
        var req = system.RequestFocusedInteraction(PlayerId, InteractionSource.Manual);
        Assert.True(req.IsFailure);
        Assert.Equal(InteractionFailureReason.NoFocus, req.FailureReason);
        Assert.Equal(0, system.PendingRequestCount);
    }

    [Fact]
    public void UpdateSelection_WhenLaterCandidateOptionProviderUnregistersEarlierCandidate_DoesNotKeepDeadTargetAsFocus()
    {
        var system = new InteractionSystem();
        var firstSpec = new InteractableSpec(
            NpcId,
            [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)]);
        var secondSpec = new InteractableSpec(
            TriggerZoneId,
            [new InteractionOptionSpec(InspectId, InteractionTriggerSources.Manual)]);

        Assert.True(system.RegisterInteractable(firstSpec).IsSuccess);
        Assert.True(system.RegisterInteractable(secondSpec, _ =>
        {
            Assert.True(system.UnregisterInteractable(NpcId).IsSuccess);
            return [new InteractionOption(InspectId)];
        }).IsSuccess);

        var result = system.UpdateSelection(
            PlayerId,
            InteractionSource.Manual,
            [new InteractionCandidate(NpcId, 50), new InteractionCandidate(TriggerZoneId, 10)]);

        Assert.True(result.IsSuccess);
        Assert.Equal(TriggerZoneId, result.Value!.FocusedInteractableId);
        Assert.DoesNotContain(result.Value.Candidates, c => c.InteractableId == NpcId);
        Assert.Equal(TriggerZoneId, system.GetSelection(PlayerId, InteractionSource.Manual).FocusedInteractableId);
    }

    [Fact]
    public void UpdateSelection_WhenOptionProviderClearsSystem_DoesNotWriteStaleCandidatesBack()
    {
        var system = new InteractionSystem();
        var spec = new InteractableSpec(
            NpcId,
            [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Manual)]);

        Assert.True(system.RegisterInteractable(spec, _ =>
        {
            system.Clear();
            return [new InteractionOption(TalkId)];
        }).IsSuccess);

        var selectionEvents = new List<InteractionSelectionChangedEvent>();
        using var sub = system.SubscribeSelectionChanged(selectionEvents.Add);

        var result = system.UpdateSelection(PlayerId, InteractionSource.Manual, [new InteractionCandidate(NpcId, 10)]);
        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.HasFocus);
        Assert.Empty(result.Value.Candidates);
        Assert.False(system.GetSelection(PlayerId, InteractionSource.Manual).HasFocus);
        Assert.Empty(selectionEvents);
    }
}