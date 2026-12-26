namespace Pal.Gameplay.GAS;

/// <summary>
/// Distinguishes which submodule owns a grant record returned by cross-submodule provenance queries
/// on <see cref="AbilitySystem"/>.
/// </summary>
public enum AbilitySystemGrantKind
{
    Tag = 1,
    AttributeModifier = 2,
    Effect = 3,
    Ability = 4,
}