namespace Pal.Gameplay.GAS;

/// <summary>
/// Read-only provenance record identifying an active grant (either a <see cref="TagGrantRecord"/>
/// or an <see cref="ActiveAttributeModifier"/>) managed by an <see cref="AbilitySystem"/>.
/// </summary>
public readonly record struct AbilitySystemGrantRecord
{
    private AbilitySystemGrantRecord(
        GrantHandle handle,
        GrantSource source,
        AbilitySystemGrantKind kind,
        TagGrantRecord? tagGrant,
        ActiveAttributeModifier? attributeModifier)
    {
        Handle = handle;
        Source = source;
        Kind = kind;
        TagGrant = tagGrant;
        AttributeModifier = attributeModifier;
    }

    public GrantHandle Handle { get; }

    public GrantSource Source { get; }

    public AbilitySystemGrantKind Kind { get; }

    public TagGrantRecord? TagGrant { get; }

    public ActiveAttributeModifier? AttributeModifier { get; }

    public static AbilitySystemGrantRecord FromTag(TagGrantRecord tagGrant)
        => new(tagGrant.Handle, tagGrant.Source, AbilitySystemGrantKind.Tag, tagGrant, attributeModifier: null);

    public static AbilitySystemGrantRecord FromAttributeModifier(ActiveAttributeModifier attributeModifier)
        => new(
            attributeModifier.Handle,
            attributeModifier.Source,
            AbilitySystemGrantKind.AttributeModifier,
            tagGrant: null,
            attributeModifier);
}