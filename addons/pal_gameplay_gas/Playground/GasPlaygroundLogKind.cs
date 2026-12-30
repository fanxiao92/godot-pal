#nullable enable

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Category for entries recorded in <see cref="GasPlaygroundSession.OperationLog"/>.
/// </summary>
public enum GasPlaygroundLogKind
{
    Lifecycle = 0,
    UnitManagement = 1,
    AttributeEdit = 2,
    TagOperation = 3,
    EffectOperation = 4,
    AbilityOperation = 5,
    Revocation = 6,
    Step = 7,
}
