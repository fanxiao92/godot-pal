using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable cross-submodule read-only provenance snapshot listing active tag grants and active
/// attribute modifiers in deterministic ascending <see cref="GrantHandle"/> order.
/// </summary>
public sealed class AbilitySystemProvenanceSnapshot
{
    public static AbilitySystemProvenanceSnapshot Empty { get; } = new(
        ReadOnlyCollection<TagGrantRecord>.Empty,
        ReadOnlyCollection<ActiveAttributeModifier>.Empty);

    internal AbilitySystemProvenanceSnapshot(
        IReadOnlyList<TagGrantRecord> tagGrants,
        IReadOnlyList<ActiveAttributeModifier> attributeModifiers)
    {
        TagGrants = tagGrants;
        AttributeModifiers = attributeModifiers;
    }

    public IReadOnlyList<TagGrantRecord> TagGrants { get; }

    public IReadOnlyList<ActiveAttributeModifier> AttributeModifiers { get; }

    public int TotalCount => TagGrants.Count + AttributeModifiers.Count;

    public bool IsEmpty => TotalCount == 0;
}