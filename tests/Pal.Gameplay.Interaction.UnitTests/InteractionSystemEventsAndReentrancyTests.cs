using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemEventsAndReentrancyTests
{
    private static readonly InteractorId PlayerA = InteractorId.Parse("Player_A");
    private static readonly InteractorId PlayerB = InteractorId.Parse("Player_B");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Elder");
    private static readonly InteractableId DoorId = InteractableId.Parse("Door_North");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");
    private static readonly InteractionOptionId EnterId = InteractionOptionId.Parse("Enter");

    [Fact]
    public void DualSources_MaintainIndependentFocusSnapshotsWithoutOverwritingEachOther()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);
        RegisterBoth(system, DoorId, EnterId);

        var events = new List<InteractionSelectionChangedEvent>();
        using var sub = system.SubscribeSelectionChanged(events.Add);

        var manualRes = system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, Priority: 5)]);
        var contactRes = system.UpdateSelection(PlayerA, InteractionSource.Contact, [new InteractionCandidate(DoorId, Priority: 20)]);

        Assert.True(manualRes.IsSuccess);
        Assert.True(contactRes.IsSuccess);
        Assert.Equal(ChestId, system.GetSelection(PlayerA, InteractionSource.Manual).FocusedInteractableId);
        Assert.Equal(DoorId, system.GetSelection(PlayerA, InteractionSource.Contact).FocusedInteractableId);

        // Clearing Manual leaves Contact untouched
        Assert.True(system.UpdateSelection(PlayerA, InteractionSource.Manual, []).IsSuccess);
        Assert.False(system.GetSelection(PlayerA, InteractionSource.Manual).HasFocus);
        Assert.Equal(DoorId, system.GetSelection(PlayerA, InteractionSource.Contact).FocusedInteractableId);
        Assert.Equal(3, events.Count);
        Assert.Equal(InteractionSource.Manual, events[0].Source);
        Assert.Equal(InteractionSource.Contact, events[1].Source);
        Assert.Equal(InteractionSource.Manual, events[2].Source);
    }

    [Fact]
    public void SelectionChanged_SuppressesNoOpUpdates_AndFiresOnAnySnapshotValueChange()
    {
        var system = new InteractionSystem();
        var optionPriority = 10;
        var optionMode = InteractionCompletionMode.External;

        Assert.True(system.RegisterInteractable(
            new InteractableSpec(ChestId, [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)]),
            _ => [new InteractionOption(OpenId, optionPriority, optionMode)]).IsSuccess);
        RegisterBoth(system, NpcId, TalkId);

        var events = new List<InteractionSelectionChangedEvent>();
        using var sub = system.SubscribeSelectionChanged(events.Add);

        // Empty -> Empty: no event
        system.UpdateSelection(PlayerA, InteractionSource.Manual, []);
        Assert.Empty(events);

        // Empty -> [Chest(10)]: emits 1 event
        system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId, 10)]);
        Assert.Single(events);

        // Identical snapshot (even with extra unregistered/duplicate entries that collapse identically): no event
        system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [
                new InteractionCandidate(DoorId, 999),
                new InteractionCandidate(InteractableId.Parse("chest_01"), 10),
                new InteractionCandidate(ChestId, 5),
            ]);
        Assert.Single(events);

        // Secondary candidate added (focus unchanged, but Candidates list changed): emits event
        system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, 10),
                new InteractionCandidate(NpcId, 1),
            ]);
        Assert.Equal(2, events.Count);

        // Option priority changed (focus candidate unchanged, AvailableOptions/DefaultOption changed): emits event
        optionPriority = 25;
        system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, 10),
                new InteractionCandidate(NpcId, 1),
            ]);
        Assert.Equal(3, events.Count);

        // Option CompletionMode changed: emits event
        optionMode = InteractionCompletionMode.Immediate;
        system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, 10),
                new InteractionCandidate(NpcId, 1),
            ]);
        Assert.Equal(4, events.Count);
    }

    [Fact]
    public void UnregisterInteractable_PromotesNextValidCachedCandidateOrClearsFocus_AcrossInteractorsAndSources()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);
        RegisterBoth(system, NpcId, TalkId);
        RegisterBoth(system, DoorId, EnterId);

        // PlayerA Manual has [Chest(20), Npc(10)], Contact has [Chest(5)]
        system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 20), new InteractionCandidate(NpcId, 10)]);
        system.UpdateSelection(
            PlayerA,
            InteractionSource.Contact,
            [new InteractionCandidate(ChestId, 5)]);

        // PlayerB Manual has [Door(10)] (unaffected by Chest unregister)
        system.UpdateSelection(
            PlayerB,
            InteractionSource.Manual,
            [new InteractionCandidate(DoorId, 10)]);

        var events = new List<InteractionSelectionChangedEvent>();
        using var sub = system.SubscribeSelectionChanged(events.Add);

        var unregisterResult = system.UnregisterInteractable(ChestId);
        Assert.True(unregisterResult.IsSuccess);

        // PlayerA Manual promotes Npc; PlayerA Contact clears to empty; PlayerB Manual untouched
        var playerAManual = system.GetSelection(PlayerA, InteractionSource.Manual);
        Assert.True(playerAManual.HasFocus);
        Assert.Equal(NpcId, playerAManual.FocusedInteractableId);
        Assert.Single(playerAManual.Candidates);
        Assert.Equal(TalkId, playerAManual.DefaultOption!.Value.OptionId);

        var playerAContact = system.GetSelection(PlayerA, InteractionSource.Contact);
        Assert.False(playerAContact.HasFocus);
        Assert.Empty(playerAContact.Candidates);
        Assert.Empty(playerAContact.AvailableOptions);
        Assert.Null(playerAContact.DefaultOption);

        var playerBManual = system.GetSelection(PlayerB, InteractionSource.Manual);
        Assert.Equal(DoorId, playerBManual.FocusedInteractableId);

        Assert.Equal(2, events.Count);
        Assert.Equal((PlayerA, InteractionSource.Manual), (events[0].InteractorId, events[0].Source));
        Assert.Equal(ChestId, events[0].Previous.FocusedInteractableId);
        Assert.Equal(NpcId, events[0].Current.FocusedInteractableId);

        Assert.Equal((PlayerA, InteractionSource.Contact), (events[1].InteractorId, events[1].Source));
        Assert.Equal(ChestId, events[1].Previous.FocusedInteractableId);
        Assert.Null(events[1].Current.FocusedInteractableId);
    }

    [Fact]
    public void Subscription_RejectsNull_IsIdempotentOnDispose_AndIsolatesMutationsWithinActiveWave()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);
        RegisterBoth(system, NpcId, TalkId);

        Assert.Throws<ArgumentNullException>(() => system.SubscribeSelectionChanged(null!));

        var log = new List<string>();
        IDisposable? sub1 = null;
        IDisposable? sub2 = null;
        IDisposable? subLate = null;
        Action<InteractionSelectionChangedEvent> eventHandler = _ => log.Add("Event");

        sub1 = system.SubscribeSelectionChanged(_ =>
        {
            log.Add("S1");
            sub1!.Dispose();
            sub1.Dispose(); // idempotent inside callback
            sub2!.Dispose();
            subLate = system.SubscribeSelectionChanged(_ => log.Add("SLate"));
        });
        sub2 = system.SubscribeSelectionChanged(_ => log.Add("S2"));
        system.SelectionChanged += eventHandler;

        // Wave 1 snapshot includes S1, S2, Event; excludes SLate
        system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId)]);
        Assert.Equal(["S1", "S2", "Event"], log);

        // Wave 2 reflects unsubscriptions and late subscription
        log.Clear();
        system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(NpcId)]);
        Assert.Equal(["Event", "SLate"], log);

        system.SelectionChanged -= eventHandler;
        subLate?.Dispose();
        log.Clear();
        system.UpdateSelection(PlayerA, InteractionSource.Manual, []);
        Assert.Empty(log);
    }

    [Fact]
    public void ReentrantCallbacks_CommitStateBeforeDispatch_AndDrainStrictlyInFifoOrder()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);
        RegisterBoth(system, NpcId, TalkId);
        RegisterBoth(system, DoorId, EnterId);

        var log = new List<string>();
        var reentered = false;

        using var sub1 = system.SubscribeSelectionChanged(e =>
        {
            var observedFocus = system.GetSelection(e.InteractorId, e.Source).FocusedInteractableId?.Value ?? "<none>";
            log.Add($"S1:{e.Current.FocusedInteractableId?.Value ?? "<none>"}|state={observedFocus}");

            if (!reentered && e.Current.FocusedInteractableId == ChestId)
            {
                reentered = true;
                // Re-entrant updates commit state immediately, but their events MUST queue behind S2 for wave 1!
                system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(NpcId)]);
                system.UpdateSelection(PlayerA, InteractionSource.Contact, [new InteractionCandidate(DoorId)]);
            }
        });

        using var sub2 = system.SubscribeSelectionChanged(e =>
        {
            log.Add($"S2:{e.Source}:{e.Current.FocusedInteractableId?.Value ?? "<none>"}");
        });

        system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId)]);

        // Wave 1 (Chest on Manual) finishes delivering to S1 AND S2 before Wave 2 (Npc on Manual, then Door on Contact).
        // Inside S1 for Chest, state was already Chest before re-entry.
        Assert.Equal(
            [
                "S1:Chest_01|state=Chest_01",
                "S2:Manual:Chest_01",
                "S1:Npc_Elder|state=Npc_Elder",
                "S2:Manual:Npc_Elder",
                "S1:Door_North|state=Door_North",
                "S2:Contact:Door_North",
            ],
            log);
    }

    [Fact]
    public void InfiniteReentrancyLoop_ThrowsInteractionReentrancyLimitExceededException_AndLeavesSystemClean()
    {
        var system = new InteractionSystem(maxReentrancyRounds: 3);
        RegisterBoth(system, ChestId, OpenId);
        RegisterBoth(system, NpcId, TalkId);

        var loopActive = true;
        var deliveredAfterReset = new List<InteractableId?>();

        using var sub = system.SubscribeSelectionChanged(e =>
        {
            if (loopActive)
            {
                var nextTarget = e.Current.FocusedInteractableId == ChestId ? NpcId : ChestId;
                system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(nextTarget)]);
            }
            else
            {
                deliveredAfterReset.Add(e.Current.FocusedInteractableId);
            }
        });

        var ex = Assert.Throws<InteractionReentrancyLimitExceededException>(() =>
            system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId)]));

        Assert.Equal(3, ex.MaxRounds);
        Assert.NotEmpty(ex.InvolvedTargets);
        Assert.Contains("Selection:Player_A:Manual", ex.InvolvedTargets);

        // After the exception, finally cleared queue and draining flag so subsequent mutations work cleanly.
        loopActive = false;
        var currentFocus = system.GetSelection(PlayerA, InteractionSource.Manual).FocusedInteractableId;
        var cleanNext = currentFocus == ChestId ? NpcId : ChestId;

        var recovery = system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(cleanNext)]);
        Assert.True(recovery.IsSuccess);
        Assert.Equal([cleanNext], deliveredAfterReset);
    }

    [Fact]
    public void InteractionReentrancyLimitExceededException_ValidatesConstructorArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InteractionReentrancyLimitExceededException(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InteractionReentrancyLimitExceededException(-2));
        Assert.Throws<ArgumentException>(() => new InteractionReentrancyLimitExceededException(4, ["valid", " "]));

        var exWithoutTargets = new InteractionReentrancyLimitExceededException(4);
        Assert.Equal(4, exWithoutTargets.MaxRounds);
        Assert.Empty(exWithoutTargets.InvolvedTargets);
        Assert.Contains("4", exWithoutTargets.Message);

        var exCustom = new InteractionReentrancyLimitExceededException(4, ["T1"], "custom message");
        Assert.Equal("custom message", exCustom.Message);
        Assert.Equal(["T1"], exCustom.InvolvedTargets);
    }

    [Fact]
    public void UnregisterInteractable_EmitsOnSecondaryCandidateRemoval_AndSuppressesEventWhenZeroOptionCandidateRemoved()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);
        RegisterBoth(system, NpcId, TalkId);
        Assert.True(system.RegisterInteractable(
            new InteractableSpec(DoorId, [new InteractionOptionSpec(EnterId, InteractionTriggerSources.Contact)])).IsSuccess);

        // Under Manual: Chest(20) focused, Npc(10) secondary, Door(5) has 0 Manual options.
        system.UpdateSelection(
            PlayerA,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, 20),
                new InteractionCandidate(NpcId, 10),
                new InteractionCandidate(DoorId, 5),
            ]);

        var events = new List<InteractionSelectionChangedEvent>();
        using var sub = system.SubscribeSelectionChanged(events.Add);

        // Removing Door (had 0 Manual options -> wasn't in snapshot) produces no SelectionChanged
        Assert.True(system.UnregisterInteractable(DoorId).IsSuccess);
        Assert.Empty(events);

        // Removing Npc (secondary candidate in snapshot) shrinks Candidates list -> emits SelectionChanged
        Assert.True(system.UnregisterInteractable(NpcId).IsSuccess);
        Assert.Single(events);
        Assert.Equal(ChestId, events[0].Current.FocusedInteractableId);
        Assert.Single(events[0].Current.Candidates);
    }

    [Fact]
    public void SubscriberException_PreservesCommittedState_AndResetsDispatcherForFutureEvents()
    {
        var system = new InteractionSystem();
        RegisterBoth(system, ChestId, OpenId);
        RegisterBoth(system, NpcId, TalkId);

        var shouldThrow = true;
        var delivered = new List<InteractableId?>();

        using var sub = system.SubscribeSelectionChanged(e =>
        {
            if (shouldThrow)
            {
                throw new InvalidOperationException("subscriber boom");
            }

            delivered.Add(e.Current.FocusedInteractableId);
        });

        Assert.Throws<InvalidOperationException>(() =>
            system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(ChestId)]));

        // State landed atomically before dispatch threw
        Assert.Equal(ChestId, system.GetSelection(PlayerA, InteractionSource.Manual).FocusedInteractableId);

        // Dispatcher recovered cleanly in finally
        shouldThrow = false;
        system.UpdateSelection(PlayerA, InteractionSource.Manual, [new InteractionCandidate(NpcId)]);
        Assert.Equal([NpcId], delivered);
    }

    [Fact]
    public void InteractionSelectionSnapshot_ImplementsValueEqualityAndHashCode()
    {
        var snap1 = new InteractionSelectionSnapshot(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 10)],
            [new InteractionOption(OpenId, 5, InteractionCompletionMode.External)],
            new InteractionOption(OpenId, 5, InteractionCompletionMode.External));

        var snap2 = new InteractionSelectionSnapshot(
            InteractorId.Parse("player_a"),
            InteractionSource.Manual,
            [new InteractionCandidate(InteractableId.Parse("chest_01"), 10)],
            [new InteractionOption(InteractionOptionId.Parse("open"), 5, InteractionCompletionMode.External)],
            new InteractionOption(InteractionOptionId.Parse("open"), 5, InteractionCompletionMode.External));

        var snapDifferent = new InteractionSelectionSnapshot(
            PlayerA,
            InteractionSource.Manual,
            [new InteractionCandidate(ChestId, 10)],
            [new InteractionOption(OpenId, 5, InteractionCompletionMode.Immediate)],
            new InteractionOption(OpenId, 5, InteractionCompletionMode.Immediate));

        Assert.True(snap1 == snap2);
        Assert.False(snap1 != snap2);
        Assert.True(snap1.Equals((object)snap2));
        Assert.Equal(snap1.GetHashCode(), snap2.GetHashCode());

        Assert.False(snap1 == snapDifferent);
        Assert.True(snap1 != snapDifferent);
        Assert.False(snap1.Equals((object?)null));
    }

    private static void RegisterBoth(InteractionSystem system, InteractableId id, InteractionOptionId optionId)
    {
        var spec = new InteractableSpec(
            id,
            [new InteractionOptionSpec(optionId, InteractionTriggerSources.Both)]);
        Assert.True(system.RegisterInteractable(spec).IsSuccess);
    }
}