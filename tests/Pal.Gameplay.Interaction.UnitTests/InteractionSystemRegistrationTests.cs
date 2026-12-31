using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionSystemRegistrationTests
{
    private static readonly InteractableId ChestId = InteractableId.Parse("Chest_01");
    private static readonly InteractableId NpcId = InteractableId.Parse("Npc_Elder");
    private static readonly InteractionOptionId OpenId = InteractionOptionId.Parse("Open");
    private static readonly InteractionOptionId TalkId = InteractionOptionId.Parse("Talk");

    [Fact]
    public void Constructor_UsesDefaultMaxReentrancyRounds32_AndAllowsCustomPositiveValue()
    {
        var defaultSystem = new InteractionSystem();
        Assert.Equal(32, defaultSystem.MaxReentrancyRounds);
        Assert.Equal(32, InteractionReentrancyLimitExceededException.DefaultMaxRounds);
        Assert.Equal(0, defaultSystem.RegisteredInteractableCount);

        var customSystem = new InteractionSystem(maxReentrancyRounds: 8);
        Assert.Equal(8, customSystem.MaxReentrancyRounds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void Constructor_RejectsNonPositiveMaxReentrancyRounds(int invalidRounds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InteractionSystem(invalidRounds));
    }

    [Fact]
    public void RegisterInteractable_RejectsNullSpecWithArgumentNullException()
    {
        var system = new InteractionSystem();

        Assert.Throws<ArgumentNullException>(() => system.RegisterInteractable(null!));
    }

    [Fact]
    public void RegisterInteractable_AcceptsValidSpec_AndExposesReadOnlyQueriesCaseInsensitively()
    {
        var system = new InteractionSystem();
        var spec = new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual, Priority: 5)],
            defaultOptionId: OpenId);

        var result = system.RegisterInteractable(spec);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(InteractionFailureReason.None, result.FailureReason);
        Assert.Equal(1, system.RegisteredInteractableCount);
        Assert.True(system.IsRegistered(ChestId));
        Assert.True(system.IsRegistered(InteractableId.Parse("chest_01")));
        Assert.False(system.IsRegistered(NpcId));
        Assert.False(system.IsRegistered(InteractableId.Invalid));

        Assert.True(system.TryGetInteractableSpec(InteractableId.Parse("CHEST_01"), out var stored));
        Assert.Same(spec, stored);
        Assert.False(system.TryGetInteractableSpec(NpcId, out var missing));
        Assert.Null(missing);
        Assert.False(system.TryGetInteractableSpec(InteractableId.Invalid, out _));
    }

    [Fact]
    public void RegisterInteractable_RejectsInvalidSpec_WithoutMutatingRegistry()
    {
        var system = new InteractionSystem();
        var invalidSpec = new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.None)],
            defaultOptionId: TalkId);

        var result = system.RegisterInteractable(invalidSpec);

        Assert.True(result.IsFailure);
        Assert.Equal(InteractionFailureReason.InvalidSpec, result.FailureReason);
        Assert.Equal(0, system.RegisteredInteractableCount);
        Assert.False(system.IsRegistered(ChestId));
    }

    [Fact]
    public void RegisterInteractable_RejectsDuplicateIdCaseInsensitively_AndNeverOverwritesExisting()
    {
        var system = new InteractionSystem();
        var originalSpec = new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual, Priority: 1)]);
        var replacementSpec = new InteractableSpec(
            InteractableId.Parse("chest_01"),
            [new InteractionOptionSpec(TalkId, InteractionTriggerSources.Both, Priority: 99)]);

        Assert.True(system.RegisterInteractable(originalSpec).IsSuccess);

        var duplicateResult = system.RegisterInteractable(replacementSpec);

        Assert.True(duplicateResult.IsFailure);
        Assert.Equal(InteractionFailureReason.DuplicateInteractable, duplicateResult.FailureReason);
        Assert.Equal(1, system.RegisteredInteractableCount);
        Assert.True(system.TryGetInteractableSpec(ChestId, out var stored));
        Assert.Same(originalSpec, stored);
    }

    [Fact]
    public void UnregisterInteractable_RemovesRegisteredTarget_AndIsIdempotentWhenMissing()
    {
        var system = new InteractionSystem();
        var spec = new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)]);
        Assert.True(system.RegisterInteractable(spec).IsSuccess);

        var firstUnregister = system.UnregisterInteractable(InteractableId.Parse("chest_01"));
        Assert.True(firstUnregister.IsSuccess);
        Assert.Equal(0, system.RegisteredInteractableCount);
        Assert.False(system.IsRegistered(ChestId));

        var secondUnregister = system.UnregisterInteractable(ChestId);
        Assert.True(secondUnregister.IsFailure);
        Assert.Equal(InteractionFailureReason.TargetNotRegistered, secondUnregister.FailureReason);

        var neverRegistered = system.UnregisterInteractable(NpcId);
        Assert.True(neverRegistered.IsFailure);
        Assert.Equal(InteractionFailureReason.TargetNotRegistered, neverRegistered.FailureReason);

        var invalidUnregister = system.UnregisterInteractable(InteractableId.Invalid);
        Assert.True(invalidUnregister.IsFailure);
        Assert.Equal(InteractionFailureReason.InvalidArgument, invalidUnregister.FailureReason);
    }

    [Fact]
    public void MultipleInteractionSystemInstances_AreCompletelyIsolated()
    {
        var worldA = new InteractionSystem();
        var worldB = new InteractionSystem();
        var spec = new InteractableSpec(
            ChestId,
            [new InteractionOptionSpec(OpenId, InteractionTriggerSources.Manual)]);

        Assert.True(worldA.RegisterInteractable(spec).IsSuccess);

        Assert.True(worldA.IsRegistered(ChestId));
        Assert.False(worldB.IsRegistered(ChestId));
        Assert.Equal(1, worldA.RegisteredInteractableCount);
        Assert.Equal(0, worldB.RegisteredInteractableCount);
    }
}