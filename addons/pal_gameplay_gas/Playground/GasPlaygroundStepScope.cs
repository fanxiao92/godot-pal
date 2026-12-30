#nullable enable

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Scope for discrete step advancement inside <see cref="GasPlaygroundSession"/>.
/// </summary>
public enum GasPlaygroundStepScope
{
    /// <summary>
    /// Advances <c>Caster</c> and every active <c>Target</c> dummy together (simulating end-of-round).
    /// </summary>
    Global = 0,

    /// <summary>
    /// Advances only the currently inspected unit without stepping any other unit.
    /// </summary>
    InspectedUnit = 1,
}
