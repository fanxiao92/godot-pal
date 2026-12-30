using Pal.Gameplay.GAS;

namespace Pal.Rpg.Battle.Setup;

/// <summary>
/// Pure-memory immutable party member snapshot carried into a battle setup.
/// Holds only read-only <see cref="AbilitySystemDefinition"/> and a frozen
/// <see cref="GasRuntimeStateSnapshot"/>—never a live <see cref="AbilitySystem"/> reference.
/// </summary>
public sealed record BattlePartyMemberSetup(
    string UnitId,
    string DisplayNameKey,
    int FormationSlot,
    AbilitySystemDefinition? AbilitySystemDefinition,
    GasRuntimeStateSnapshot? GasRuntimeStateSnapshot);