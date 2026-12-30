#nullable enable

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable metadata summary for a unit slot (<c>Caster</c> or a named <c>Target</c> dummy)
/// managed by <see cref="GasPlaygroundSession"/>.
/// </summary>
public sealed record GasPlaygroundUnitSummary(
    string UnitId,
    string DisplayName,
    GasPlaygroundUnitKind Kind,
    bool IsSelectedForTargeting,
    bool IsInspected);
