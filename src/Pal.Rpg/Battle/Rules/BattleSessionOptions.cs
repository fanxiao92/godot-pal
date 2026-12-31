using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Director;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.TurnScheduling;

namespace Pal.Rpg.Battle.Rules;

/// <summary>Policy controlling execution behavior when a planned single-target action's target becomes invalid.</summary>
public enum DeadTargetPolicy
{
    /// <summary>Deterministically retargets to the canonical fallback target, or skips if none remains.</summary>
    AutoRetarget = 0,

    /// <summary>
    /// Pauses via <see cref="TurnActionScheduler{TActionPayload}.Wait"/> so an external caller can
    /// submit a retarget or skip decision and resume without redoing completed slots.
    /// </summary>
    PauseForExternalDecision = 1,
}

/// <summary>Immutable configuration options for a <see cref="BattleSession"/>.</summary>
public sealed class BattleSessionOptions
{
    public const int DefaultMaxSlotsPerRound = TurnActionScheduler<BattleScheduledAction>.DefaultMaxSlotsPerRound;
    public const int DefaultMaxExtraActionsPerActorPerRound = 4;
    public const int DefaultMaxRounds = 100;
    public const int DefaultMaxDirectorReentrancyDepth = EncounterDirectorRuntime.DefaultMaxReentrancyDepth;

    public static BattleSessionOptions Default { get; } = new();

    public DeadTargetPolicy DeadTargetPolicy { get; init; } = DeadTargetPolicy.AutoRetarget;

    public BattleEventMode EventMode { get; init; } = BattleEventMode.Full;

    public int MaxSlotsPerRound { get; init; } = DefaultMaxSlotsPerRound;

    public int MaxExtraActionsPerActorPerRound { get; init; } = DefaultMaxExtraActionsPerActorPerRound;

    public int MaxRounds { get; init; } = DefaultMaxRounds;

    public int MaxDirectorReentrancyDepth { get; init; } = DefaultMaxDirectorReentrancyDepth;

    public GasCatalogSpec? GasCatalog { get; init; }

    public AbilitySystemDefinition? EnemyAbilitySystemDefinition { get; init; }

    public IBattleScriptCatalog? ScriptCatalog { get; init; }

    public BattleEncounterCatalogSpec? EncounterCatalog { get; init; }

    public IReadOnlyDictionary<string, AiPolicySpec>? AiPolicies { get; init; }

    public IReadOnlyDictionary<string, BattleEnemySpec>? Enemies { get; init; }

    public IReadOnlyDictionary<string, LootPoolSpec>? LootPools { get; init; }

    public IBattleDecisionProvider? EnemyDecisionProvider { get; init; }

    public IBattleDecisionProvider? PartyDecisionProvider { get; init; }

    public DeterministicBattleAiOptions? AiOptions { get; init; }

    public BattleFormulaOptions FormulaOptions { get; init; } = BattleFormulaOptions.Default;

    /// <summary>
    /// When <see langword="true"/>, computes and records canonical round-end and terminal SHA-256
    /// logic checksums in <see cref="BattleSession.LogicChecksums"/>. Defaults to <see langword="false"/>
    /// to keep batch hot paths free of hashing overhead unless requested.
    /// </summary>
    public bool RecordLogicChecksums { get; init; }
}

/// <summary>Read-only result returned by stepping one scheduled action or submitting an external decision.</summary>
public sealed record BattleActionStepResult(
    BattleSessionPhase Phase,
    int RoundNumber,
    int WaveIndex,
    int? ExecutedSlotId,
    string? ActorUnitId,
    bool RoundEnded,
    bool WaitingForExternalDecision,
    BattleOutcome Outcome);

/// <summary>Immutable read-only snapshot of a combatant's logical state.</summary>
public sealed record BattleUnitSnapshot(
    string UnitId,
    BattleTeam Team,
    int FormationSlot,
    string DisplayNameKey,
    string? EnemyId,
    int EffectiveLevel,
    string? ActiveAiPolicyId,
    bool IsAlive,
    int CurrentHp,
    int MaxHp,
    int CurrentMp,
    int MaxMp,
    int Atk,
    int Mag,
    int Def,
    int Spd,
    int Flee,
    int ResWind,
    int ResThunder,
    int ResWater,
    int ResFire,
    int ResEarth,
    int ResPoison,
    IReadOnlyList<string> ActiveTags,
    IReadOnlyList<ActiveEffectInstance> ActiveEffects);

/// <summary>Immutable read-only snapshot of a single battle item's real stock and soft reservation state.</summary>
public sealed record BattleItemStockState(
    string ItemId,
    int RemainingCount,
    int ReservedCount,
    int AvailableCount,
    bool IsBattleUsable,
    string? UseEffectId);

/// <summary>Payload stored in each <see cref="TurnActionScheduler{TActionPayload}"/> slot.</summary>
public readonly record struct BattleScheduledAction(
    BattleCommand? Command,
    bool HasSoftReservation,
    bool IsExtraAction,
    bool CanTriggerCombo,
    string? SourceReason);

// ----- Internal same-assembly extension seams for #892 (AI), #893 (Director), and #894 (Replay) -----

internal readonly record struct BattleDirectorHookContext(
    BattleSession Session,
    EncounterHook Hook,
    string? ActorUnitId = null,
    string? TargetUnitId = null,
    string? AbilityId = null,
    int? TargetHp = null,
    int? TargetMaxHp = null);

internal interface IBattleDirectorHook
{
    void OnHook(BattleDirectorHookContext context);
}

internal interface IBattleUnitDecisionHook
{
    BattleCommand? DecideCommand(BattleSession session, string unitId);
}

internal sealed class BattleSessionInternalHooks
{
    public IBattleDirectorHook? DirectorHook { get; init; }

    public IBattleUnitDecisionHook? EnemyDecisionHook { get; init; }

    public Action<int>? OnRoundCompleted { get; init; }

    public Action<BattleOutcome>? OnBattleEnded { get; init; }
}
