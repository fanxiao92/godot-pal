#nullable enable

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Distinguishes the sandbox caster slot from dynamic target dummy slots inside
/// <see cref="GasPlaygroundSession"/>.
/// </summary>
public enum GasPlaygroundUnitKind
{
    Caster = 0,
    Target = 1,
}
