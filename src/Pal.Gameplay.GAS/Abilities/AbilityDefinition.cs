using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable, shareable specification of a synchronous gameplay ability declaring its activation
/// tag query, declarative attribute costs, optional cooldown effect reference, declarative
/// self/target effect references, and optional game-side C# execution callback.
/// </summary>
public sealed class AbilityDefinition
{
    public AbilityDefinition(
        string abilityId,
        GameplayTagQuery? activationQuery = null,
        IEnumerable<AbilityCost>? costs = null,
        string? cooldownEffectId = null,
        IEnumerable<string>? selfEffects = null,
        IEnumerable<string>? targetEffects = null,
        AbilityExecutionCallback? customExecution = null)
    {
        if (!AttributeDefinition.IsValidIdentifier(abilityId))
        {
            throw new ArgumentException(
                "Ability id cannot be null, whitespace, or have leading/trailing whitespace.",
                nameof(abilityId));
        }

        AbilityId = abilityId;
        ActivationQuery = activationQuery;
        Costs = FreezeCosts(costs);
        CooldownEffectId = cooldownEffectId;
        SelfEffects = FreezeEffectIds(selfEffects, nameof(selfEffects));
        TargetEffects = FreezeEffectIds(targetEffects, nameof(targetEffects));
        CustomExecution = customExecution;
    }

    public AbilityDefinition(
        string abilityId,
        IAbilityExecutionHandler customExecutionHandler,
        GameplayTagQuery? activationQuery = null,
        IEnumerable<AbilityCost>? costs = null,
        string? cooldownEffectId = null,
        IEnumerable<string>? selfEffects = null,
        IEnumerable<string>? targetEffects = null)
        : this(
            abilityId,
            activationQuery,
            costs,
            cooldownEffectId,
            selfEffects,
            targetEffects,
            CreateCallback(customExecutionHandler))
    {
    }

    public string AbilityId { get; }

    public GameplayTagQuery? ActivationQuery { get; }

    public IReadOnlyList<AbilityCost> Costs { get; }

    public string? CooldownEffectId { get; }

    public IReadOnlyList<string> SelfEffects { get; }

    public IReadOnlyList<string> TargetEffects { get; }

    public AbilityExecutionCallback? CustomExecution { get; }

    private static AbilityExecutionCallback CreateCallback(IAbilityExecutionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return handler.Execute;
    }

    private static IReadOnlyList<AbilityCost> FreezeCosts(IEnumerable<AbilityCost>? costs)
    {
        if (costs is null)
        {
            return ReadOnlyCollection<AbilityCost>.Empty;
        }

        var copy = costs.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<AbilityCost>.Empty
            : Array.AsReadOnly(copy);
    }

    private static IReadOnlyList<string> FreezeEffectIds(IEnumerable<string>? effectIds, string paramName)
    {
        if (effectIds is null)
        {
            return ReadOnlyCollection<string>.Empty;
        }

        var list = new List<string>();
        var index = 0;
        foreach (var id in effectIds)
        {
            if (id is null)
            {
                throw new ArgumentException($"Effect id at index {index} cannot be null.", paramName);
            }

            list.Add(id);
            index++;
        }

        return list.Count == 0
            ? ReadOnlyCollection<string>.Empty
            : Array.AsReadOnly(list.ToArray());
    }
}
