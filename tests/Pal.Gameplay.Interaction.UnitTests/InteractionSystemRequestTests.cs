using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemRequestTests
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
    public void RequestFocusedInteraction_UsesDefaultOrExplicitOption_AndReturnsExpectedFailures()
    {
        var system = new InteractionSystem();
        var chestSpec = new InteractableSpec(
            ChestId,
            [
                new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both, Priority: 10, InteractionCompletionMode.External),
                new InteractionOptionSpec(InspectId, InteractionTriggerSources.Manual, Priority: 5, InteractionCompletionMode.Immediate),
            ],
            defaultOptionId: OpenId);
        Assert.True(system.RegisterInteractable(chestSpec).IsSuccess);

        // No focus yet
        var noFocus = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        Assert.True(noFocus.IsFailure);
        Assert.Equal(InteractionFailureReason.NoFocus, noFocus.FailureReason);
        Assert.Null(noFocus.Request);
        Assert.False(noFocus.RequestId.IsValid);
        Assert.False(noFocus.WasDeduplicated);

        // Invalid arguments
        var invalidInteractor = system.RequestFocusedInteraction(InteractorId.Invalid, InteractionSource.Manual);
        Assert.True(invalidInteractor.IsFailure);
        Assert.Equal(InteractionFailureReason.InvalidArgument, invalidInteractor.FailureReason);

        var invalidOption = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, InteractionOptionId.Invalid);
        Assert.True(invalidOption.IsFailure);
        Assert.Equal(InteractionFailureReason.InvalidArgument, invalidOption.FailureReason);

        Assert.Throws<ArgumentException>(() => system.RequestFocusedInteraction(PlayerA, (InteractionSource)999));

        // Focus Chest on Manual
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]).IsSuccess);

        // Unavailable explicit option on focus
        var unavailable = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, TalkId);
        Assert.True(unavailable.IsFailure);
        Assert.Equal(InteractionFailureReason.OptionUnavailable, unavailable.FailureReason);

        // Default option request
        var events = new List<InteractionRequestChangedEvent>();
        using var sub = system.SubscribeRequestChanged(events.Add);

        var defaultReq = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        Assert.True(defaultReq.IsSuccess);
        Assert.False(defaultReq.WasDeduplicated);
        Assert.NotNull(defaultReq.Request);
        Assert.Equal(new InteractionRequestId(1UL), defaultReq.RequestId);
        Assert.Equal(PlayerA, defaultReq.Request.InteractorId);
        Assert.Equal(ChestId, defaultReq.Request.InteractableId);
        Assert.Equal(OpenId, defaultReq.Request.OptionId);
        Assert.Equal(InteractionSource.Manual, defaultReq.Request.Source);
        Assert.Equal(InteractionCompletionMode.External, defaultReq.Request.CompletionMode);
        Assert.Equal(InteractionRequestStatus.Pending, defaultReq.Request.Status);
        Assert.True(defaultReq.Request.IsPending);
        Assert.False(defaultReq.Request.IsTerminal);

        // Explicit option request on same target coexists with a new monotonic RequestId
        var explicitReq = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, InspectId);
        Assert.True(explicitReq.IsSuccess);
        Assert.False(explicitReq.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(2UL), explicitReq.RequestId);
        Assert.Equal(InspectId, explicitReq.Request!.OptionId);
        Assert.Equal(InteractionCompletionMode.Immediate, explicitReq.Request.CompletionMode);

        Assert.Equal(2, events.Count);
        Assert.Null(events[0].PreviousStatus);
        Assert.Equal(InteractionRequestStatus.Pending, events[0].CurrentStatus);
        Assert.Equal(defaultReq.RequestId, events[0].RequestId);
        Assert.Null(events[1].PreviousStatus);
        Assert.Equal(explicitReq.RequestId, events[1].RequestId);

        // Read-only queries
        Assert.Equal(2, system.PendingRequestCount);
        Assert.True(system.TryGetRequest(defaultReq.RequestId, out var queried));
        Assert.Equal(defaultReq.Request, queried);
        Assert.False(system.TryGetRequest(InteractionRequestId.Invalid, out _));
        Assert.False(system.TryGetRequest(new InteractionRequestId(999UL), out _));

        var pending = system.GetPendingRequests(PlayerA);
        Assert.Equal(2, pending.Count);
        Assert.Equal(defaultReq.RequestId, pending[0].RequestId);
        Assert.Equal(explicitReq.RequestId, pending[1].RequestId);
        Assert.Empty(system.GetPendingRequests(PlayerB));
        Assert.Empty(system.GetPendingRequests(InteractorId.Invalid));
    }

    [Fact]
    public void RequestInteraction_EvaluatesTargetDirectly_AndReturnsFailureWhenUnregisteredOrUnavailable()
    {
        var system = new InteractionSystem();
        var isUnlocked = false;
        var chestSpec = new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)]);
        Assert.True(system.RegisterInteractable(
            chestSpec,
            query => isUnlocked
                ? [new InteractionOption(OpenId, Priority: 10, InteractionCompletionMode.External)]
                : []).IsSuccess);

        Assert.Throws<ArgumentException>(() => system.RequestInteraction(PlayerA, ChestId, (InteractionSource)999));

        Assert.Equal(
            InteractionFailureReason.InvalidArgument,
            system.RequestInteraction(InteractorId.Invalid, ChestId, InteractionSource.Manual).FailureReason);
        Assert.Equal(
            InteractionFailureReason.InvalidArgument,
            system.RequestInteraction(PlayerA, InteractableId.Invalid, InteractionSource.Manual).FailureReason);
        Assert.Equal(
            InteractionFailureReason.InvalidArgument,
            system.RequestInteraction(PlayerA, ChestId, InteractionSource.Manual, InteractionOptionId.Invalid).FailureReason);
        Assert.Equal(
            InteractionFailureReason.TargetNotRegistered,
            system.RequestInteraction(PlayerA, NpcId, InteractionSource.Manual).FailureReason);

        // Dynamic provider returns empty -> OptionUnavailable
        var locked = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Contact);
        Assert.True(locked.IsFailure);
        Assert.Equal(InteractionFailureReason.OptionUnavailable, locked.FailureReason);

        // Dynamic provider enables option -> direct request succeeds even with no focus snapshot
        isUnlocked = true;
        var unlocked = system.RequestInteraction(PlayerA, InteractableId.Parse("chest_01"), InteractionSource.Contact);
        Assert.True(unlocked.IsSuccess);
        Assert.False(unlocked.WasDeduplicated);
        Assert.Equal(ChestId, unlocked.Request!.InteractableId);
        Assert.Equal(OpenId, unlocked.Request.OptionId);
        Assert.Equal(InteractionSource.Contact, unlocked.Request.Source);
        Assert.Equal(new InteractionRequestId(1UL), unlocked.RequestId);

        // Explicit unavailable option
        var wrongOption = system.RequestInteraction(PlayerA, ChestId, InteractionSource.Contact, TalkId);
        Assert.True(wrongOption.IsFailure);
        Assert.Equal(InteractionFailureReason.OptionUnavailable, wrongOption.FailureReason);
    }

    [Fact]
    public void PendingDeduplication_SharesManualAndContactKey_SuppressesDuplicateEvent_AndAllowsDistinctTuples()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(
                DoorId,
                [
                    new InteractionOptionSpec(EnterId, InteractionTriggerSources.Both, Priority: 10),
                    new InteractionOptionSpec(InspectId, InteractionTriggerSources.Both, Priority: 5),
                ],
                defaultOptionId: EnterId)).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(
                NpcId,
                [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both)])).IsSuccess);

        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(DoorId)]).IsSuccess);
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Contact, [new InteractionCandidate(DoorId)]).IsSuccess);

        var events = new List<InteractionRequestChangedEvent>();
        using var sub = system.SubscribeRequestChanged(events.Add);

        var first = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        Assert.True(first.IsSuccess);
        Assert.False(first.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(1UL), first.RequestId);
        Assert.Single(events);

        // Same (Interactor, Target, Option) via Contact + different casing + RequestInteraction -> deduplicated!
        var dupContact = system.RequestFocusedInteraction(PlayerA, InteractionSource.Contact);
        Assert.True(dupContact.IsSuccess);
        Assert.True(dupContact.WasDeduplicated);
        Assert.Equal(first.RequestId, dupContact.RequestId);
        Assert.Equal(first.Request, dupContact.Request);

        var dupDirectCaseInsensitive = system.RequestInteraction(
            InteractorId.Parse("player_a"),
            InteractableId.Parse("door_north"),
            InteractionSource.Contact,
            InteractionOptionId.Parse("enter"));
        Assert.True(dupDirectCaseInsensitive.IsSuccess);
        Assert.True(dupDirectCaseInsensitive.WasDeduplicated);
        Assert.Equal(first.RequestId, dupDirectCaseInsensitive.RequestId);

        // No duplicate RequestChanged events emitted
        Assert.Single(events);
        Assert.Equal(1, system.PendingRequestCount);

        // Different option on same target coexists (gets next monotonic ID 2, not 4)
        var diffOption = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual, InspectId);
        Assert.True(diffOption.IsSuccess);
        Assert.False(diffOption.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(2UL), diffOption.RequestId);

        // Different target coexists
        var diffTarget = system.RequestInteraction(PlayerA, NpcId, InteractionSource.Contact);
        Assert.True(diffTarget.IsSuccess);
        Assert.False(diffTarget.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(3UL), diffTarget.RequestId);

        // Different interactor on same target+option coexists
        var diffInteractor = system.RequestInteraction(PlayerB, DoorId, InteractionSource.Manual, EnterId);
        Assert.True(diffInteractor.IsSuccess);
        Assert.False(diffInteractor.WasDeduplicated);
        Assert.Equal(new InteractionRequestId(4UL), diffInteractor.RequestId);

        Assert.Equal(4, events.Count);
        Assert.Equal(4, system.PendingRequestCount);
        Assert.Equal(3, system.GetPendingRequests(PlayerA).Count);
        Assert.Single(system.GetPendingRequests(PlayerB));
    }

    [Fact]
    public void LosingFocusOrReselecting_DoesNotCancelPendingRequests()
    {
        var system = new InteractionSystem();
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Both)])).IsSuccess);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(NpcId, [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both)])).IsSuccess);

        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId)]).IsSuccess);
        var req = system.RequestFocusedInteraction(PlayerA, InteractionSource.Manual);
        Assert.True(req.IsSuccess);

        var requestEvents = new List<InteractionRequestChangedEvent>();
        using var sub = system.SubscribeRequestChanged(requestEvents.Add);

        // Switch focus to Npc, then clear focus completely
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(NpcId)]).IsSuccess);
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, []).IsSuccess);

        Assert.Empty(requestEvents);
        Assert.True(system.TryGetRequest(req.RequestId, out var current));
        Assert.Equal(InteractionRequestStatus.Pending, current.Status);
        Assert.Single(system.GetPendingRequests(PlayerA));
    }
}