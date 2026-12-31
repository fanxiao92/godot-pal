using System.Collections.ObjectModel;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Battle.Rules;

/// <summary>
/// Shared registry builder, setup validation helper, and multi-tier AI policy resolver
/// used by <see cref="BattleSession"/>, <see cref="Pal.Rpg.Battle.Replay.BattleReplayPlayer"/>,
/// and <see cref="Pal.Rpg.Battle.Simulation.BattleBatchSimulator"/>.
/// </summary>
internal static class BattleRegistryBuilder
{
    internal static void ValidateSetup(
        RpgBattleSetup setup,
        IBattleScriptCatalog? scriptCatalog,
        string paramName,
        string setupDescription = "RpgBattleSetup")
    {
        IReadOnlyList<BattleSetupError> errors = setup.Validate(scriptCatalog);
        if (errors.Count == 0)
        {
            return;
        }

        List<BattleSetupError>? blocking = null;
        for (int i = 0; i < errors.Count; i++)
        {
            BattleSetupError err = errors[i];
            if (scriptCatalog is null && err.Code == BattleSetupErrorCode.BattleScriptCatalogMissing)
            {
                continue;
            }

            blocking ??= [];
            blocking.Add(err);
        }

        if (blocking is { Count: > 0 })
        {
            BattleSetupError first = blocking[0];
            throw new ArgumentException(
                $"Invalid {setupDescription} ({blocking.Count} error(s); first: {first.Code} at '{first.FieldPath}').",
                paramName);
        }
    }

    internal static AiPolicySpec? TryFindPolicy(
        string? policyId,
        IReadOnlyDictionary<string, AiPolicySpec>? explicitPolicies,
        BattleEncounterCatalogSpec? encounterCatalog,
        DeterministicBattleAiOptions? aiOptions)
    {
        if (string.IsNullOrWhiteSpace(policyId))
        {
            return null;
        }

        if (explicitPolicies is not null && explicitPolicies.TryGetValue(policyId, out AiPolicySpec? explicitPolicy))
        {
            return explicitPolicy;
        }

        if (encounterCatalog is not null
            && encounterCatalog.AiPolicies.TryGetValue(policyId, out AiPolicySpec? catalogPolicy))
        {
            return catalogPolicy;
        }

        if (string.Equals(
            policyId,
            DeterministicBattleAiOptions.DefaultPartyAutoPolicy.PolicyId,
            StringComparison.Ordinal))
        {
            return DeterministicBattleAiOptions.DefaultPartyAutoPolicy;
        }

        if (aiOptions?.FallbackPolicy is AiPolicySpec customFallback
            && string.Equals(policyId, customFallback.PolicyId, StringComparison.Ordinal))
        {
            return customFallback;
        }

        if (string.Equals(
            policyId,
            DeterministicBattleAiOptions.DefaultFallbackPolicy.PolicyId,
            StringComparison.Ordinal))
        {
            return DeterministicBattleAiOptions.DefaultFallbackPolicy;
        }

        return null;
    }

    internal static IBattleDecisionProvider? TryResolvePartyProviderFromPolicyId(
        string? partyAutoPolicyId,
        IReadOnlyDictionary<string, AiPolicySpec>? explicitPolicies,
        BattleEncounterCatalogSpec? encounterCatalog,
        DeterministicBattleAiOptions? aiOptions)
    {
        AiPolicySpec? policy = TryFindPolicy(partyAutoPolicyId, explicitPolicies, encounterCatalog, aiOptions);
        return policy is not null
            ? DeterministicBattleAiProvider.ForFixedPolicy(policy, aiOptions)
            : null;
    }

    internal static IReadOnlyDictionary<string, AiPolicySpec> BuildAiPolicyRegistry(
        RpgBattleSetup setup,
        BattleSessionOptions options)
    {
        var map = new Dictionary<string, AiPolicySpec>(StringComparer.Ordinal);

        BattleEncounterSpec? encounter = setup.Encounter;
        if (encounter is not null)
        {
            for (int w = 0; w < encounter.Waves.Count; w++)
            {
                IReadOnlyList<EncounterEnemyPlacementSpec> placements = encounter.Waves[w].Enemies;
                for (int i = 0; i < placements.Count; i++)
                {
                    EncounterEnemyPlacementSpec placement = placements[i];
                    if (placement.Enemy?.DefaultAiPolicy is not null && !string.IsNullOrWhiteSpace(placement.Enemy.DefaultAiPolicy.PolicyId))
                    {
                        map[placement.Enemy.DefaultAiPolicy.PolicyId] = placement.Enemy.DefaultAiPolicy;
                    }

                    if (placement.EffectiveAiPolicy is not null && !string.IsNullOrWhiteSpace(placement.EffectiveAiPolicy.PolicyId))
                    {
                        map[placement.EffectiveAiPolicy.PolicyId] = placement.EffectiveAiPolicy;
                    }
                }
            }
        }

        if (options.EncounterCatalog is not null)
        {
            foreach ((string id, AiPolicySpec policy) in options.EncounterCatalog.AiPolicies)
            {
                if (!string.IsNullOrWhiteSpace(id) && policy is not null)
                {
                    map[id] = policy;
                }
            }
        }

        if (options.AiPolicies is not null)
        {
            foreach ((string id, AiPolicySpec policy) in options.AiPolicies)
            {
                if (!string.IsNullOrWhiteSpace(id) && policy is not null)
                {
                    map[id] = policy;
                }
            }
        }

        return new ReadOnlyDictionary<string, AiPolicySpec>(map);
    }

    internal static IReadOnlyDictionary<string, BattleEnemySpec> BuildEnemyRegistry(
        RpgBattleSetup setup,
        BattleSessionOptions options)
    {
        var map = new Dictionary<string, BattleEnemySpec>(StringComparer.Ordinal);

        BattleEncounterSpec? encounter = setup.Encounter;
        if (encounter is not null)
        {
            for (int w = 0; w < encounter.Waves.Count; w++)
            {
                IReadOnlyList<EncounterEnemyPlacementSpec> placements = encounter.Waves[w].Enemies;
                for (int i = 0; i < placements.Count; i++)
                {
                    BattleEnemySpec? enemy = placements[i].Enemy;
                    if (enemy is not null && !string.IsNullOrWhiteSpace(enemy.EnemyId))
                    {
                        map[enemy.EnemyId] = enemy;
                    }
                }
            }
        }

        if (options.EncounterCatalog is not null)
        {
            foreach ((string id, BattleEnemySpec enemy) in options.EncounterCatalog.Enemies)
            {
                if (!string.IsNullOrWhiteSpace(id) && enemy is not null)
                {
                    map[id] = enemy;
                }
            }
        }

        if (options.Enemies is not null)
        {
            foreach ((string id, BattleEnemySpec enemy) in options.Enemies)
            {
                if (!string.IsNullOrWhiteSpace(id) && enemy is not null)
                {
                    map[id] = enemy;
                }
            }
        }

        return new ReadOnlyDictionary<string, BattleEnemySpec>(map);
    }

    internal static IReadOnlyDictionary<string, LootPoolSpec> BuildLootPoolRegistry(
        RpgBattleSetup setup,
        BattleSessionOptions options)
    {
        var map = new Dictionary<string, LootPoolSpec>(StringComparer.Ordinal);

        BattleEncounterSpec? encounter = setup.Encounter;
        if (encounter is not null)
        {
            if (encounter.BonusLootPool is not null && !string.IsNullOrWhiteSpace(encounter.BonusLootPool.LootPoolId))
            {
                map[encounter.BonusLootPool.LootPoolId] = encounter.BonusLootPool;
            }

            for (int w = 0; w < encounter.Waves.Count; w++)
            {
                IReadOnlyList<EncounterEnemyPlacementSpec> placements = encounter.Waves[w].Enemies;
                for (int i = 0; i < placements.Count; i++)
                {
                    LootPoolSpec? pool = placements[i].Enemy?.LootPool;
                    if (pool is not null && !string.IsNullOrWhiteSpace(pool.LootPoolId))
                    {
                        map[pool.LootPoolId] = pool;
                    }
                }
            }
        }

        if (options.EncounterCatalog is not null)
        {
            foreach ((string id, LootPoolSpec pool) in options.EncounterCatalog.LootPools)
            {
                if (!string.IsNullOrWhiteSpace(id) && pool is not null)
                {
                    map[id] = pool;
                }
            }
        }

        if (options.LootPools is not null)
        {
            foreach ((string id, LootPoolSpec pool) in options.LootPools)
            {
                if (!string.IsNullOrWhiteSpace(id) && pool is not null)
                {
                    map[id] = pool;
                }
            }
        }

        return new ReadOnlyDictionary<string, LootPoolSpec>(map);
    }
}
