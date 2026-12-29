namespace Pal.Gameplay.GAS;

/// <summary>
/// Public host extension point for applying additional pure numeric clamping or rounding rules
/// (such as flooring or custom cross-attribute bounds) without modifying <c>Pal.Gameplay.GAS</c>.
/// Implementations must be pure, deterministic, return a finite <see cref="double"/>, and never
/// mutate attribute state.
/// </summary>
public interface IAttributeClampPolicy
{
    double Clamp(in AttributeClampContext context);
}