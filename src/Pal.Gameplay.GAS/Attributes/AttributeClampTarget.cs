namespace Pal.Gameplay.GAS;

/// <summary>
/// Identifies whether a clamp operation is targeting an attribute's derived <see cref="CurrentValue"/>
/// or its stored <see cref="BaseValue"/> (when <see cref="AttributeDefinition.ClampBaseValue"/> is enabled).
/// </summary>
public enum AttributeClampTarget
{
    CurrentValue = 0,
    BaseValue = 1,
}