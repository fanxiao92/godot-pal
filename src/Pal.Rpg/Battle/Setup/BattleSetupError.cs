namespace Pal.Rpg.Battle.Setup;

/// <summary>
/// Minimal error code enum covering Battle Setup and offline battle-script static validation.
/// </summary>
public enum BattleSetupErrorCode
{
    EmptyParty = 1,
    NullPartyMemberEntry = 2,
    EmptyPartyMemberUnitId = 3,
    DuplicatePartyMemberUnitId = 4,
    NegativePartyFormationSlot = 5,
    DuplicatePartyFormationSlot = 6,
    MissingAbilitySystemDefinition = 7,
    MissingGasRuntimeStateSnapshot = 8,
    IncompatibleGasRuntimeStateSnapshot = 9,
    NullItemStockEntry = 10,
    EmptyItemId = 11,
    DuplicateItemId = 12,
    NonPositiveItemQuantity = 13,
    ItemNotBattleUsable = 14,
    MissingEncounter = 15,
    InvalidEncounterWaveCount = 16,
    NullEncounterWaveEntry = 17,
    NonContiguousEncounterWaveIndex = 18,
    EmptyEncounterWave = 19,
    NullEncounterEnemyEntry = 20,
    InvalidEncounterEnemySlot = 21,
    DuplicateEncounterEnemySlot = 22,
    InvalidBattlefieldRuleTag = 23,
    DuplicateBattlefieldRuleTag = 24,
    ContradictoryEscapeRuleTag = 25,
    BattleScriptCatalogMissing = 26,
    InvalidBattleScriptId = 27,
    InvalidBattleScriptEntryNode = 28,
    UnauthorizedBattleScriptCommand = 29,
    InvalidEncounter = 30,
}

/// <summary>
/// Minimal two-field diagnostic entry returned by Battle Setup and battle-script validation.
/// </summary>
public sealed record BattleSetupError(BattleSetupErrorCode Code, string FieldPath);