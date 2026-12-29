namespace Pal.Gameplay.GAS;

/// <summary>
/// Pure-memory immutable runtime state snapshot for an <see cref="AbilitySystem"/> containing
/// strictly minimal non-derivable state in original grant order: attribute <c>BaseValue</c>s,
/// non-excluded direct tag grants, non-excluded direct attribute modifiers, non-excluded alive
/// effect instances, and non-excluded ability grants. Contains zero derived <c>CurrentValue</c>s,
/// zero effect-derived modifiers/tags, zero internal <see cref="GrantHandle"/> values, and zero
/// serialization or disk coupling (ADR-0024).
/// </summary>
public sealed class GasRuntimeStateSnapshot
{
    public static GasRuntimeStateSnapshot Empty { get; } = new();

    public GasRuntimeStateSnapshot(
        IEnumerable<AttributeBaseValueSnapshot>? attributeBaseValues = null,
        IEnumerable<DirectTagGrantSnapshot>? directTagGrants = null,
        IEnumerable<DirectAttributeModifierSnapshot>? directAttributeModifiers = null,
        IEnumerable<ActiveEffectInstanceSnapshot>? activeEffects = null,
        IEnumerable<AbilityGrantSnapshot>? abilityGrants = null)
    {
        AttributeBaseValues = GasCollectionHelpers.FreezeList(attributeBaseValues);
        DirectTagGrants = GasCollectionHelpers.FreezeList(directTagGrants);
        DirectAttributeModifiers = GasCollectionHelpers.FreezeList(directAttributeModifiers);
        ActiveEffects = GasCollectionHelpers.FreezeList(activeEffects);
        AbilityGrants = GasCollectionHelpers.FreezeList(abilityGrants);
    }

    public IReadOnlyList<AttributeBaseValueSnapshot> AttributeBaseValues { get; }

    public IReadOnlyList<DirectTagGrantSnapshot> DirectTagGrants { get; }

    public IReadOnlyList<DirectAttributeModifierSnapshot> DirectAttributeModifiers { get; }

    public IReadOnlyList<ActiveEffectInstanceSnapshot> ActiveEffects { get; }

    public IReadOnlyList<AbilityGrantSnapshot> AbilityGrants { get; }
}
