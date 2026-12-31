using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

internal static class InteractionTestFixtures
{
    public static void Register(
        InteractionSystem system,
        InteractableId id,
        InteractionOptionId optionId,
        InteractionCompletionMode completionMode = InteractionCompletionMode.External,
        InteractionTriggerSources allowedSources = InteractionTriggerSources.Both)
    {
        var spec = new InteractableSpec(
            id,
            [new InteractionOptionSpec(optionId, allowedSources, Priority: 0, completionMode)]);
        Assert.True(system.RegisterInteractable(spec).IsSuccess);
    }

    public static void RegisterBoth(InteractionSystem system, InteractableId id, InteractionOptionId optionId)
        => Register(system, id, optionId, InteractionCompletionMode.External, InteractionTriggerSources.Both);

    public static void RegisterManual(InteractionSystem system, InteractableId id, InteractionOptionId optionId)
        => Register(system, id, optionId, InteractionCompletionMode.External, InteractionTriggerSources.Manual);
}
