using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable cross-submodule read-only provenance snapshot listing direct active tag grants,
/// direct active attribute modifiers, active effect instances, and active ability grants
/// in deterministic ascending <see cref="GrantHandle"/> order.
/// </summary>
public sealed class AbilitySystemProvenanceSnapshot
{
    public static AbilitySystemProvenanceSnapshot Empty { get; } = new(
        ReadOnlyCollection<TagGrantRecord>.Empty,
        ReadOnlyCollection<ActiveAttributeModifier>.Empty,
        ReadOnlyCollection<ActiveEffectInstance>.Empty,
        ReadOnlyCollection<AbilityGrantRecord>.Empty);

    internal AbilitySystemProvenanceSnapshot(
        IReadOnlyList<TagGrantRecord> tagGrants,
        IReadOnlyList<ActiveAttributeModifier> attributeModifiers,
        IReadOnlyList<ActiveEffectInstance>? effects = null,
        IReadOnlyList<AbilityGrantRecord>? abilityGrants = null)
    {
        TagGrants = tagGrants;
        AttributeModifiers = attributeModifiers;
        Effects = effects ?? ReadOnlyCollection<ActiveEffectInstance>.Empty;
        AbilityGrants = abilityGrants ?? ReadOnlyCollection<AbilityGrantRecord>.Empty;
    }

    public IReadOnlyList<TagGrantRecord> TagGrants { get; }

    public IReadOnlyList<ActiveAttributeModifier> AttributeModifiers { get; }

    public IReadOnlyList<ActiveEffectInstance> Effects { get; }

    public IReadOnlyList<AbilityGrantRecord> AbilityGrants { get; }

    public int TotalCount => TagGrants.Count + AttributeModifiers.Count + Effects.Count + AbilityGrants.Count;

    public bool IsEmpty => TotalCount == 0;
}