#nullable enable

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable per-unit result from advancing discrete steps inside <see cref="GasPlaygroundSession"/>.
/// </summary>
public sealed record GasPlaygroundUnitStepOutcome(
    string UnitId,
    string DisplayName,
    EffectStepResult Result);
