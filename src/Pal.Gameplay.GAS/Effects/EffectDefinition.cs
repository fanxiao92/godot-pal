using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable, shareable specification of a gameplay effect declaring its lifetime behavior,
/// tags, application requirements, ongoing modifiers and tags, dynamic immunity, periodic
/// base-value changes, dispel query, and stacking rules.
/// </summary>
public sealed class EffectDefinition
{
    public EffectDefinition(
        string effectId,
        EffectDurationType durationType,
        int? durationSteps = null,
        IEnumerable<GameplayTag>? effectTags = null,
        GameplayTagQuery? applicationQuery = null,
        IEnumerable<EffectBaseValueChange>? instantChanges = null,
        IEnumerable<EffectModifierSpec>? modifiers = null,
        IEnumerable<GameplayTag>? grantedTags = null,
        GameplayTagQuery? immunityQuery = null,
        EffectPeriodicSpec? periodic = null,
        GameplayTagQuery? removeEffectsQuery = null,
        int? maxStacks = null,
        bool refreshDuration = false)
    {
        if (!AttributeDefinition.IsValidIdentifier(effectId))
        {
            throw new ArgumentException(
                "Effect id cannot be null, whitespace, or have leading/trailing whitespace.",
                nameof(effectId));
        }

        if (!Enum.IsDefined(durationType))
        {
            throw new ArgumentException(
                "Effect duration type must be a defined EffectDurationType.",
                nameof(durationType));
        }

        EffectId = effectId;
        DurationType = durationType;
        DurationSteps = durationSteps;
        EffectTags = FreezeList(effectTags);
        ApplicationQuery = applicationQuery;
        InstantChanges = FreezeList(instantChanges);
        Modifiers = FreezeList(modifiers);
        GrantedTags = FreezeList(grantedTags);
        ImmunityQuery = immunityQuery;
        Periodic = periodic;
        RemoveEffectsQuery = removeEffectsQuery;
        MaxStacks = maxStacks;
        RefreshDuration = refreshDuration;
    }

    public string EffectId { get; }

    public EffectDurationType DurationType { get; }

    public int? DurationSteps { get; }

    public IReadOnlyList<GameplayTag> EffectTags { get; }

    public GameplayTagQuery? ApplicationQuery { get; }

    public IReadOnlyList<EffectBaseValueChange> InstantChanges { get; }

    public IReadOnlyList<EffectModifierSpec> Modifiers { get; }

    public IReadOnlyList<GameplayTag> GrantedTags { get; }

    public GameplayTagQuery? ImmunityQuery { get; }

    public EffectPeriodicSpec? Periodic { get; }

    public GameplayTagQuery? RemoveEffectsQuery { get; }

    public int? MaxStacks { get; }

    public bool RefreshDuration { get; }

    private static IReadOnlyList<T> FreezeList<T>(IEnumerable<T>? items)
    {
        if (items is null)
        {
            return ReadOnlyCollection<T>.Empty;
        }

        var copy = items.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(copy);
    }
}
