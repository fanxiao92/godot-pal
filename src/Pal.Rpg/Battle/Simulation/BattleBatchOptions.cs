using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Battle.Simulation;

/// <summary>
/// Immutable configuration options for running a deterministic multi-threaded
/// batch battle simulation via <see cref="BattleBatchSimulator"/>.
/// </summary>
public sealed class BattleBatchOptions
{
    public const int DefaultRunCount = 100;
    public const int DefaultMaxRounds = BattleSessionOptions.DefaultMaxRounds;
    public const int DefaultTopKOutliers = 5;

    public static BattleBatchOptions Default { get; } = new();

    /// <summary>Number of independent battle runs to simulate (must be &gt;= 1).</summary>
    public int RunCount { get; init; } = DefaultRunCount;

    /// <summary>
    /// Maximum degree of parallelism passed to <see cref="Parallel.For(int, int, ParallelOptions, Action{int})"/>.
    /// Set to <c>-1</c> (default) for automatic thread-pool parallelism, or <c>1</c> for strictly sequential execution.
    /// Values <c>0</c> or less than <c>-1</c> are rejected.
    /// </summary>
    public int MaxDegreeOfParallelism { get; init; } = -1;

    /// <summary>Hard upper bound on logical rounds per simulated battle (defaults to 100).</summary>
    public int MaxRounds { get; init; } = DefaultMaxRounds;

    public int MaxSlotsPerRound { get; init; } = BattleSessionOptions.DefaultMaxSlotsPerRound;

    public int MaxExtraActionsPerActorPerRound { get; init; } = BattleSessionOptions.DefaultMaxExtraActionsPerActorPerRound;

    public int MaxDirectorReentrancyDepth { get; init; } = BattleSessionOptions.DefaultMaxDirectorReentrancyDepth;

    /// <summary>
    /// Number of longest-round and shortest-round outlier runs to report (each list holds up to
    /// <c>Min(TopKOutliers, RunCount)</c> entries). Set to <c>0</c> to omit outlier lists.
    /// </summary>
    public int TopKOutliers { get; init; } = DefaultTopKOutliers;

    /// <summary>
    /// Expected baseline outcome for the simulated encounter (defaults to <see cref="BattleOutcome.Victory"/>).
    /// Non-timeout runs terminating with any outcome other than <see cref="ExpectedOutcome"/> are recorded
    /// in <see cref="BattleBatchReport.UnexpectedOutcomeAnomalies"/>.
    /// </summary>
    public BattleOutcome ExpectedOutcome { get; init; } = BattleOutcome.Victory;

    /// <summary>
    /// When <see langword="true"/>, computes and retains per-round and terminal SHA-256 logic checksums
    /// for every run so generated <see cref="Replay.BattleReplayLog"/> instances carry authoritative
    /// verification hashes. Defaults to <see langword="false"/> to avoid hashing overhead in high-throughput sweeps.
    /// </summary>
    public bool RecordLogicChecksums { get; init; }

    /// <summary>
    /// Optional policy ID used to resolve the auto-party AI when <see cref="PartyDecisionProvider"/> is omitted,
    /// and recorded into <see cref="Replay.BattleReplayRuleConfig.PartyAutoPolicyId"/> for zero-glue replay.
    /// </summary>
    public string? PartyAutoPolicyId { get; init; }

    /// <summary>Optional profile label stored in <see cref="Replay.BattleReplayRuleConfig.RuleProfileId"/>.</summary>
    public string? RuleProfileId { get; init; }

    public GasCatalogSpec? GasCatalog { get; init; }

    public AbilitySystemDefinition? EnemyAbilitySystemDefinition { get; init; }

    public IBattleScriptCatalog? ScriptCatalog { get; init; }

    public BattleEncounterCatalogSpec? EncounterCatalog { get; init; }

    public IReadOnlyDictionary<string, AiPolicySpec>? AiPolicies { get; init; }

    public IReadOnlyDictionary<string, BattleEnemySpec>? Enemies { get; init; }

    public IReadOnlyDictionary<string, LootPoolSpec>? LootPools { get; init; }

    /// <summary>Optional stateless, thread-safe decision provider overriding built-in enemy AI.</summary>
    public IBattleDecisionProvider? EnemyDecisionProvider { get; init; }

    /// <summary>
    /// Optional stateless, thread-safe decision provider controlling party members.
    /// When <see langword="null"/>, defaults to <see cref="DeterministicBattleAiProvider"/> pinned to
    /// <see cref="PartyAutoPolicyId"/> (or <see cref="DeterministicBattleAiOptions.DefaultPartyAutoPolicy"/>).
    /// </summary>
    public IBattleDecisionProvider? PartyDecisionProvider { get; init; }

    public DeterministicBattleAiOptions? AiOptions { get; init; }

    public BattleFormulaOptions FormulaOptions { get; init; } = BattleFormulaOptions.Default;
}
