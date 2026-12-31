using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Battle.Replay;

/// <summary>
/// Lightweight, pure-memory unit state captured inside a per-round anchor snapshot.
/// </summary>
internal sealed record BattleUnitAnchor(
    string UnitId,
    BattleTeam Team,
    int FormationSlot,
    string DisplayNameKey,
    string? EnemyId,
    int EffectiveLevel,
    string? ActiveAiPolicyId,
    BattleEnemySpec? EnemySpec,
    AbilitySystemDefinition AbilitySystemDefinition,
    GasRuntimeStateSnapshot GasSnapshot);

/// <summary>
/// Lightweight per-round state anchor captured at the beginning of a logical round
/// (<see cref="BattleSessionPhase.Planning"/>) to enable O(1) rewind to any visited round
/// and deterministic forward fast-forward to any action index inside <see cref="BattleReplayPlayer"/>.
/// </summary>
internal sealed record BattleSessionRoundAnchor(
    RpgBattleSetup Setup,
    int CurrentRound,
    int CurrentWaveIndex,
    ulong RandomState,
    string[] BattlefieldRuleTags,
    BattleUnitAnchor[] PartyUnits,
    BattleUnitAnchor[] EnemyUnits,
    (string ItemId, int RemainingCount)[] ItemRemainingCounts,
    string[] ConsumedDirectorOnceRuleIds,
    int NextLogicSequence,
    int NextPresentationSequence,
    int ReinforcementSequence,
    (string ItemId, int Quantity)[] BonusItems,
    LootPoolSpec? ActiveBonusLootPool,
    BattleEnemySpec[] DefeatedEnemySpecs,
    BattleEvent[] AllEventsPrefix,
    BattleLogicEvent[] LogicEventsPrefix,
    BattleRoundChecksum[] RecordedLogicChecksumsPrefix,
    int LastChecksumLogicEventCount);
