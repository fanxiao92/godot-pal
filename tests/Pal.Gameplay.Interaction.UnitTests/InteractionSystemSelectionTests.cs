using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemSelectionTests
{
    private static readonly InteractorId PlayerId = InteractorId.Parse("Player_1");
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Elder");
    private static readonly InteractableId DoorId = InteractableId.Parse("Door_North");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");
    private static readonly InteractionOptionId EnterId = InteractionOptionId.Parse("Enter");

    [Fact]
    public void GetSelection_ReturnsEmptySnapshot_ForUnseenOrInvalidInteractor_AndGuardsUndefinedSource()
    {
        var system = new InteractionSystem();

        var snapshot = system.GetSelection(PlayerId, InteractionSource.Manual);

        Assert.Equal(PlayerId, snapshot.InteractorId);
        Assert.Equal(InteractionSource.Manual, snapshot.Source);
        Assert.False(snapshot.HasFocus);
        Assert.Null(snapshot.FocusedCandidate);
        Assert.Null(snapshot.FocusedInteractableId);
        Assert.Empty(snapshot.Candidates);
        Assert.Empty(snapshot.AvailableOptions);
        Assert.Null(snapshot.DefaultOption);

        var invalidSnapshot = system.GetSelection(InteractorId.Invalid, InteractionSource.Contact);
        Assert.False(invalidSnapshot.HasFocus);

        Assert.Throws<ArgumentException>(() => system.GetSelection(PlayerId, (InteractionSource)99));
    }

    [Fact]
    public void UpdateSelection_ValidatesArguments_AndAllowsUnregisteredInteractorId()
    {
        var system = new InteractionSystem();
        Assert.Throws<ArgumentNullException>(() => system.UpdateSelection(PlayerId, InteractionSource.Manual, null!));
        Assert.Throws<ArgumentException>(() => system.UpdateSelection(PlayerId, (InteractionSource)42, []));

        var invalidInteractor = system.UpdateSelection(InteractorId.Invalid, InteractionSource.Manual, []);
        Assert.True(invalidInteractor.IsFailure);
        Assert.Equal(InteractionFailureReason.InvalidArgument, invalidInteractor.FailureReason);

        var validEmpty = system.UpdateSelection(PlayerId, InteractionSource.Manual, []);
        Assert.True(validEmpty.IsSuccess);
        Assert.NotNull(validEmpty.Value);
        Assert.False(validEmpty.Value!.HasFocus);
    }

    [Fact]
    public void UpdateSelection_RanksByPriorityDescending_AndBreaksTiesByStableInputOrder()
    {
        var system = new InteractionSystem();
        RegisterSimpleManual(system, ChestId, OpenId);
        RegisterSimpleManual(system, NpcId, TalkId);
        RegisterSimpleManual(system, DoorId, EnterId);

        // Chest appears first (e.g. "closer") with lower priority 1; Npc (priority 10) must win,
        // and Door (priority 10, later in input) must come strictly after Npc.
        var result = system.UpdateSelection(
            PlayerId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, Priority: 1),
                new InteractionCandidate(NpcId, Priority: 10),
                new InteractionCandidate(DoorId, Priority: 10),
            ]);

        Assert.True(result.IsSuccess);
        var snapshot = result.Value!;
        Assert.True(snapshot.HasFocus);
        Assert.Equal(new InteractionCandidate(NpcId, Priority: 10), snapshot.FocusedCandidate);
        Assert.Equal(NpcId, snapshot.FocusedInteractableId);
        Assert.Equal(
            [
                new InteractionCandidate(NpcId, Priority: 10),
                new InteractionCandidate(DoorId, Priority: 10),
                new InteractionCandidate(ChestId, Priority: 1),
            ],
            snapshot.Candidates);
        Assert.Equal(snapshot, system.GetSelection(PlayerId, InteractionSource.Manual));
    }

    [Fact]
    public void UpdateSelection_SilentlyFiltersUnregisteredInvalidAndZeroOptionCandidatesWithoutBlockingLaterOnes()
    {
        var system = new InteractionSystem();
        // Chest only supports Contact, so under Manual it yields 0 available options.
        Assert.True(system.RegisterInteractable(new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Contact)])).IsSuccess);
        RegisterSimpleManual(system, NpcId, TalkId);

        var result = system.UpdateSelection(
            PlayerId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(InteractableId.Invalid, Priority: 999),
                new InteractionCandidate(DoorId, Priority: 500), // unregistered
                new InteractionCandidate(ChestId, Priority: 100), // registered but 0 options for Manual
                new InteractionCandidate(NpcId, Priority: 1),
            ]);

        Assert.True(result.IsSuccess);
        var snapshot = result.Value!;
        Assert.True(snapshot.HasFocus);
        Assert.Equal(NpcId, snapshot.FocusedInteractableId);
        Assert.Single(snapshot.Candidates);
        Assert.Equal(new InteractionCandidate(NpcId, Priority: 1), snapshot.Candidates[0]);
        Assert.Single(snapshot.AvailableOptions);
        Assert.Equal(TalkId, snapshot.AvailableOptions[0].OptionId);
        Assert.Equal(snapshot.AvailableOptions[0], snapshot.DefaultOption);
    }

    [Fact]
    public void UpdateSelection_DeduplicatesRepeatedCandidatesByHighestPriorityAndEarliestOccurrence()
    {
        var system = new InteractionSystem();
        RegisterSimpleManual(system, ChestId, OpenId);
        RegisterSimpleManual(system, NpcId, TalkId);

        // Case 1: Higher priority later occurrence upgrades priority (and takes winning position)
        var res1 = system.UpdateSelection(
            PlayerId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, Priority: 1),
                new InteractionCandidate(NpcId, Priority: 10),
                new InteractionCandidate(InteractableId.Parse("chest_01"), Priority: 10),
            ]);
        Assert.True(res1.IsSuccess);
        Assert.Equal(
            [
                new InteractionCandidate(NpcId, Priority: 10),
                new InteractionCandidate(InteractableId.Parse("chest_01"), Priority: 10),
            ],
            res1.Value!.Candidates);

        // Case 2: Equal priority duplicate keeps earliest occurrence position (Chest before Npc)
        var res2 = system.UpdateSelection(
            PlayerId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(ChestId, Priority: 10),
                new InteractionCandidate(NpcId, Priority: 10),
                new InteractionCandidate(InteractableId.Parse("chest_01"), Priority: 10),
            ]);
        Assert.True(res2.IsSuccess);
        Assert.Equal(
            [
                new InteractionCandidate(ChestId, Priority: 10),
                new InteractionCandidate(NpcId, Priority: 10),
            ],
            res2.Value!.Candidates);
        Assert.Equal("Chest_01", res2.Value.FocusedInteractableId!.Value.Value);

        // Case 3: Strictly higher later priority beats lower-priority rival
        var res3 = system.UpdateSelection(
            PlayerId,
            InteractionSource.Manual,
            [
                new InteractionCandidate(NpcId, Priority: 10),
                new InteractionCandidate(ChestId, Priority: 1),
                new InteractionCandidate(InteractableId.Parse("CHEST_01"), Priority: 20),
            ]);
        Assert.True(res3.IsSuccess);
        Assert.Equal(
            [
                new InteractionCandidate(InteractableId.Parse("CHEST_01"), Priority: 20),
                new InteractionCandidate(NpcId, Priority: 10),
            ],
            res3.Value!.Candidates);
    }

    private static void RegisterSimpleManual(InteractionSystem system, InteractableId id, InteractionOptionId optionId)
    {
        var spec = new InteractableSpec(
            id,
            [new InteractionOptionSpec(optionId, InteractionTriggerSources.Manual)]);
        Assert.True(system.RegisterInteractable(spec).IsSuccess);
    }
}