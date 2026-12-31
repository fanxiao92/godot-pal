using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Battle.Replay;

/// <summary>
/// Configuration options for driving a <see cref="BattleReplayPlayer"/>.
/// Defaults to <see cref="BattleEventMode.Full"/> so complete Cue, banner, BGM, and battle-script
/// presentation timelines are exposed for diagnostic inspection and editor replay panels.
/// </summary>
public sealed class BattleReplayPlayerOptions
{
    public static BattleReplayPlayerOptions Default { get; } = new();

    public BattleEventMode EventMode { get; init; } = BattleEventMode.Full;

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

    public BattleFormulaOptions? FormulaOptionsOverride { get; init; }
}
