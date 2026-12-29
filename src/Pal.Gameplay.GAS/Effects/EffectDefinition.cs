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
        if (!GasValueGuards.IsValidIdentifier(effectId))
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
        EffectTags = GasCollectionHelpers.FreezeList(effectTags);
        ApplicationQuery = applicationQuery;
        InstantChanges = GasCollectionHelpers.FreezeList(instantChanges);
        Modifiers = GasCollectionHelpers.FreezeList(modifiers);
        GrantedTags = GasCollectionHelpers.FreezeList(grantedTags);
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

    /// <summary>
    /// When <see langword="true"/>, applying an instance refreshes <c>RemainingSteps</c> on
    /// existing finite instances in the same <see cref="EffectId"/> group to the incoming finite
    /// duration. When the group is already at <see cref="MaxStacks"/>, no new instance is created
    /// and the call returns <see cref="EffectApplyResult.RefreshedExisting"/> (supplying
    /// <see cref="EffectDurationOverride.Infinite"/> when full yields <c>RefreshedExisting(0)</c>
    /// because an infinite override does not specify a finite step count to refresh).
    /// </summary>
    public bool RefreshDuration { get; }
}
