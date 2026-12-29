namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable provenance record for an active attribute modifier currently applied to an <see cref="AttributeSet"/>.
/// </summary>
public readonly record struct ActiveAttributeModifier(
    GrantHandle Handle,
    GrantSource Source,
    AttributeModifier Modifier);