namespace Pal.Gameplay.GAS;

/// <summary>
/// Read-only provenance record identifying an active grant (a direct <see cref="TagGrantRecord"/>,
/// a direct <see cref="ActiveAttributeModifier"/>, an <see cref="ActiveEffectInstance"/>, or an
/// <see cref="AbilityGrantRecord"/>) managed by an <see cref="AbilitySystem"/>.
/// </summary>
public readonly record struct AbilitySystemGrantRecord
{
    private AbilitySystemGrantRecord(
        GrantHandle handle,
        GrantSource source,
        AbilitySystemGrantKind kind,
        TagGrantRecord? tagGrant,
        ActiveAttributeModifier? attributeModifier,
        ActiveEffectInstance? effect,
        AbilityGrantRecord? abilityGrant)
    {
        Handle = handle;
        Source = source;
        Kind = kind;
        TagGrant = tagGrant;
        AttributeModifier = attributeModifier;
        Effect = effect;
        AbilityGrant = abilityGrant;
    }

    public GrantHandle Handle { get; }

    public GrantSource Source { get; }

    public AbilitySystemGrantKind Kind { get; }

    public TagGrantRecord? TagGrant { get; }

    public ActiveAttributeModifier? AttributeModifier { get; }

    public ActiveEffectInstance? Effect { get; }

    public AbilityGrantRecord? AbilityGrant { get; }

    public static AbilitySystemGrantRecord FromTag(TagGrantRecord tagGrant)
        => new(
            tagGrant.Handle,
            tagGrant.Source,
            AbilitySystemGrantKind.Tag,
            tagGrant,
            attributeModifier: null,
            effect: null,
            abilityGrant: null);

    public static AbilitySystemGrantRecord FromAttributeModifier(ActiveAttributeModifier attributeModifier)
        => new(
            attributeModifier.Handle,
            attributeModifier.Source,
            AbilitySystemGrantKind.AttributeModifier,
            tagGrant: null,
            attributeModifier,
            effect: null,
            abilityGrant: null);

    public static AbilitySystemGrantRecord FromEffect(ActiveEffectInstance effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        return new(
            effect.Handle,
            effect.Source,
            AbilitySystemGrantKind.Effect,
            tagGrant: null,
            attributeModifier: null,
            effect,
            abilityGrant: null);
    }

    public static AbilitySystemGrantRecord FromAbility(AbilityGrantRecord abilityGrant)
        => new(
            abilityGrant.Handle,
            abilityGrant.Source,
            AbilitySystemGrantKind.Ability,
            tagGrant: null,
            attributeModifier: null,
            effect: null,
            abilityGrant);
}