using System.Collections.ObjectModel;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.battle;

namespace Pal.Gameplay.TableData;

/// <summary>
/// Explicit, fail-closed mapper projecting loaded Luban battle/economy tables into immutable
/// read-only <see cref="BattleEncounterCatalogSpec"/> and <see cref="BattleEncounterSpec"/> DTOs.
/// </summary>
public static class BattleEncounterMapper
{
    public static BattleEncounterCatalogSpec ToSpec(Tables tables)
    {
        ArgumentNullException.ThrowIfNull(tables);

        Dictionary<string, LootPoolSpec> lootPools = BuildLootPools(tables);
        Dictionary<string, BattleEnemySpec> enemies = BuildEnemies(tables, lootPools);
        Dictionary<string, BattleEncounterSpec> encounters = BuildEncounters(tables, lootPools, enemies);

        return new BattleEncounterCatalogSpec(lootPools, enemies, encounters);
    }

    public static BattleEncounterSpec ToEncounterSpec(Tables tables, string encounterId)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentException.ThrowIfNullOrWhiteSpace(encounterId);

        BattleEncounterCatalogSpec catalog = ToSpec(tables);
        return catalog.GetEncounter(encounterId);
    }

    private static Dictionary<string, LootPoolSpec> BuildLootPools(Tables tables)
    {
        var result = new Dictionary<string, LootPoolSpec>(StringComparer.Ordinal);

        foreach (LootPoolRow row in tables.TbLootPool.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("battle.TbLootPool contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbLootPool['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            string poolScope = $"battle.TbLootPool['{row.Id}']";
            TableDataValidation.ValidateIntRange(poolScope, "roll_count", row.RollCount, 1, 10);
            TableDataValidation.ValidateIntRange(poolScope, "guaranteed_gold", row.GuaranteedGold, 0, 999999);

            if (row.Entries is null || row.Entries.Count == 0)
            {
                throw new TableDataLoadException($"battle.TbLootPool['{row.Id}'].entries must not be empty.");
            }

            var projectedEntries = new List<LootDropEntrySpec>(row.Entries.Count);
            int totalWeight = 0;

            for (int i = 0; i < row.Entries.Count; i++)
            {
                LootDropEntry entry = row.Entries[i]
                    ?? throw new TableDataLoadException($"battle.TbLootPool['{row.Id}'].entries[{i}] must not be null.");

                if (string.IsNullOrWhiteSpace(entry.ItemId) || tables.TbItem.GetOrDefault(entry.ItemId) is null)
                {
                    throw new TableDataLoadException(
                        $"battle.TbLootPool['{row.Id}'].entries[{i}].item_id '{entry.ItemId}' does not resolve in rpg.TbItem.");
                }

                string entryScope = $"{poolScope}.entries[{i}]";
                TableDataValidation.ValidateIntRange(entryScope, "weight", entry.Weight, 1, 10000);
                TableDataValidation.ValidateIntRange(entryScope, "min_quantity", entry.MinQuantity, 1, 99);
                TableDataValidation.ValidateIntRange(entryScope, "max_quantity", entry.MaxQuantity, 1, 99);

                if (entry.MaxQuantity < entry.MinQuantity)
                {
                    throw new TableDataLoadException(
                        $"battle.TbLootPool['{row.Id}'].entries[{i}] has invalid quantity range [{entry.MinQuantity}, {entry.MaxQuantity}].");
                }

                try
                {
                    checked
                    {
                        totalWeight += entry.Weight;
                    }
                }
                catch (OverflowException ex)
                {
                    throw new TableDataLoadException(
                        $"battle.TbLootPool['{row.Id}'] total entry weight overflowed Int32.",
                        ex);
                }

                projectedEntries.Add(new LootDropEntrySpec(
                    entry.ItemId,
                    entry.Weight,
                    entry.MinQuantity,
                    entry.MaxQuantity));
            }

            if (!result.TryAdd(
                    row.Id,
                    new LootPoolSpec(
                        row.Id,
                        row.NameKey,
                        row.RollCount,
                        row.GuaranteedGold,
                        new ReadOnlyCollection<LootDropEntrySpec>(projectedEntries),
                        totalWeight)))
            {
                throw new TableDataLoadException($"battle.TbLootPool contains duplicate id '{row.Id}'.");
            }
        }

        return result;
    }

    private static Dictionary<string, BattleEnemySpec> BuildEnemies(
        Tables tables,
        Dictionary<string, LootPoolSpec> lootPools)
    {
        var result = new Dictionary<string, BattleEnemySpec>(StringComparer.Ordinal);

        foreach (EnemyRow row in tables.TbEnemy.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("battle.TbEnemy contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (!Enum.IsDefined(row.Rank))
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].rank has undefined EnemyRank value '{row.Rank}'.");
            }

            string enemyScope = $"battle.TbEnemy['{row.Id}']";
            TableDataValidation.ValidateIntRange(enemyScope, "level", row.Level, 1, 99);
            TableDataValidation.ValidateIntRange(enemyScope, "max_hp", row.MaxHp, 1, 999999);
            TableDataValidation.ValidateIntRange(enemyScope, "max_mp", row.MaxMp, 0, 99999);
            TableDataValidation.ValidateIntRange(enemyScope, "atk", row.Atk, 1, 9999);
            TableDataValidation.ValidateIntRange(enemyScope, "def", row.Def, 0, 9999);
            TableDataValidation.ValidateIntRange(enemyScope, "spd", row.Spd, 1, 999);
            TableDataValidation.ValidateIntRange(enemyScope, "exp_reward", row.ExpReward, 0, 999999);
            TableDataValidation.ValidateIntRange(enemyScope, "gold_reward", row.GoldReward, 0, 999999);

            if (string.IsNullOrWhiteSpace(row.AttributeSetId) || tables.TbAttributeSet.GetOrDefault(row.AttributeSetId) is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].attribute_set_id '{row.AttributeSetId}' does not resolve in gas.TbAttributeSet.");
            }

            if (row.AbilityIds is null || row.AbilityIds.Count == 0)
            {
                throw new TableDataLoadException($"battle.TbEnemy['{row.Id}'].ability_ids must not be empty.");
            }

            var abilityIds = new List<string>(row.AbilityIds.Count);
            for (int i = 0; i < row.AbilityIds.Count; i++)
            {
                string abilityId = row.AbilityIds[i];
                if (string.IsNullOrWhiteSpace(abilityId) || tables.TbAbility.GetOrDefault(abilityId) is null)
                {
                    throw new TableDataLoadException(
                        $"battle.TbEnemy['{row.Id}'].ability_ids[{i}] '{abilityId}' does not resolve in gas.TbAbility.");
                }

                abilityIds.Add(abilityId);
            }

            LootPoolSpec? lootPool = null;
            if (!string.IsNullOrEmpty(row.LootPoolId))
            {
                if (!lootPools.TryGetValue(row.LootPoolId, out lootPool))
                {
                    throw new TableDataLoadException(
                        $"battle.TbEnemy['{row.Id}'].loot_pool_id '{row.LootPoolId}' does not resolve in battle.TbLootPool.");
                }
            }

            string? hitCueId = string.IsNullOrEmpty(row.HitCueId) ? null : row.HitCueId;
            if (hitCueId is not null && tables.TbCueRef.GetOrDefault(hitCueId) is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].hit_cue_id '{hitCueId}' does not resolve in TbCueRef.");
            }

            string spriteResPath = TableDataValidation.ValidateAssetPath("battle.TbEnemy", row.Id, "sprite_path", row.SpritePath);
            string portraitResPath = TableDataValidation.ValidateAssetPath("battle.TbEnemy", row.Id, "portrait_path", row.PortraitPath);

            var enemySpec = new BattleEnemySpec(
                row.Id,
                row.NameKey,
                row.Rank,
                row.Level,
                row.AttributeSetId,
                row.MaxHp,
                row.MaxMp,
                row.Atk,
                row.Def,
                row.Spd,
                row.ExpReward,
                row.GoldReward,
                new ReadOnlyCollection<string>(abilityIds),
                lootPool,
                hitCueId,
                spriteResPath,
                portraitResPath);

            if (!result.TryAdd(row.Id, enemySpec))
            {
                throw new TableDataLoadException($"battle.TbEnemy contains duplicate id '{row.Id}'.");
            }
        }

        return result;
    }

    private static Dictionary<string, BattleEncounterSpec> BuildEncounters(
        Tables tables,
        Dictionary<string, LootPoolSpec> lootPools,
        Dictionary<string, BattleEnemySpec> enemies)
    {
        var result = new Dictionary<string, BattleEncounterSpec>(StringComparer.Ordinal);

        foreach (EncounterRow row in tables.TbEncounter.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("battle.TbEncounter contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (string.IsNullOrWhiteSpace(row.DescKey) || row.DescKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].desc_key '{row.DescKey}' does not resolve in l10n.TbText.");
            }

            TableDataValidation.ValidateIntRange($"battle.TbEncounter['{row.Id}']", "recommended_level", row.RecommendedLevel, 1, 99);

            string backdropResPath = TableDataValidation.ValidateAssetPath("battle.TbEncounter", row.Id, "backdrop_path", row.BackdropPath);

            string? bgmCueId = string.IsNullOrEmpty(row.BgmCueId) ? null : row.BgmCueId;
            if (bgmCueId is not null && tables.TbCueRef.GetOrDefault(bgmCueId) is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].bgm_cue_id '{bgmCueId}' does not resolve in TbCueRef.");
            }

            LootPoolSpec? bonusLootPool = null;
            if (!string.IsNullOrEmpty(row.BonusLootPoolId))
            {
                if (!lootPools.TryGetValue(row.BonusLootPoolId, out bonusLootPool))
                {
                    throw new TableDataLoadException(
                        $"battle.TbEncounter['{row.Id}'].bonus_loot_pool_id '{row.BonusLootPoolId}' does not resolve in battle.TbLootPool.");
                }
            }

            ReadOnlyCollection<EncounterEnemyPlacementSpec> placements = BuildPlacements(row, enemies);
            (ReadOnlyCollection<EncounterDirectorRuleSpec> rules, Dictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>> rulesByHook) =
                BuildDirectorRules(tables, row, enemies, lootPools);

            var spec = new BattleEncounterSpec(
                row.Id,
                row.NameKey,
                row.DescKey,
                row.CanEscape,
                row.RecommendedLevel,
                backdropResPath,
                bgmCueId,
                bonusLootPool,
                placements,
                rules,
                rulesByHook);

            if (!result.TryAdd(row.Id, spec))
            {
                throw new TableDataLoadException($"battle.TbEncounter contains duplicate id '{row.Id}'.");
            }
        }

        return result;
    }

    private static ReadOnlyCollection<EncounterEnemyPlacementSpec> BuildPlacements(
        EncounterRow row,
        Dictionary<string, BattleEnemySpec> enemies)
    {
        if (row.Enemies is null || row.Enemies.Count == 0)
        {
            throw new TableDataLoadException($"battle.TbEncounter['{row.Id}'].enemies must not be empty.");
        }

        var usedSlots = new HashSet<int>();
        var placements = new List<EncounterEnemyPlacementSpec>(row.Enemies.Count);

        for (int i = 0; i < row.Enemies.Count; i++)
        {
            EncounterEnemySlot slot = row.Enemies[i]
                ?? throw new TableDataLoadException($"battle.TbEncounter['{row.Id}'].enemies[{i}] must not be null.");

            if (slot.SlotIndex < 0 || slot.SlotIndex > 5)
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].enemies[{i}].slot_index must be in [0, 5] (got {slot.SlotIndex}).");
            }

            if (!usedSlots.Add(slot.SlotIndex))
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].enemies contains duplicate slot_index {slot.SlotIndex}.");
            }

            if (string.IsNullOrWhiteSpace(slot.EnemyId) || !enemies.TryGetValue(slot.EnemyId, out BattleEnemySpec? enemySpec))
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].enemies[{i}].enemy_id '{slot.EnemyId}' does not resolve in battle.TbEnemy.");
            }

            TableDataValidation.ValidateNullableIntRange($"battle.TbEncounter['{row.Id}'].enemies[{i}]", "level_override", slot.LevelOverride, 1, 99);
            int effectiveLevel = slot.LevelOverride ?? enemySpec.Level;

            placements.Add(new EncounterEnemyPlacementSpec(slot.SlotIndex, enemySpec, effectiveLevel));
        }

        placements.Sort(static (left, right) => left.SlotIndex.CompareTo(right.SlotIndex));
        return new ReadOnlyCollection<EncounterEnemyPlacementSpec>(placements);
    }

    private static (ReadOnlyCollection<EncounterDirectorRuleSpec> AllRules, Dictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>> RulesByHook)
        BuildDirectorRules(
            Tables tables,
            EncounterRow row,
            Dictionary<string, BattleEnemySpec> enemies,
            Dictionary<string, LootPoolSpec> lootPools)
    {
        var allRules = new List<EncounterDirectorRuleSpec>();
        var groupedRaw = new Dictionary<EncounterHook, List<(EncounterDirectorRuleSpec Rule, int Order)>>();

        if (row.DirectorRules is not null)
        {
            var seenRuleIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < row.DirectorRules.Count; i++)
            {
                EncounterDirectorRule rule = row.DirectorRules[i]
                    ?? throw new TableDataLoadException($"battle.TbEncounter['{row.Id}'].director_rules[{i}] must not be null.");

                if (string.IsNullOrWhiteSpace(rule.RuleId))
                {
                    throw new TableDataLoadException(
                        $"battle.TbEncounter['{row.Id}'].director_rules[{i}].rule_id must not be empty or whitespace.");
                }

                if (!seenRuleIds.Add(rule.RuleId))
                {
                    throw new TableDataLoadException(
                        $"battle.TbEncounter['{row.Id}'].director_rules contains duplicate rule_id '{rule.RuleId}'.");
                }

                if (!Enum.IsDefined(rule.Hook))
                {
                    throw new TableDataLoadException(
                        $"battle.TbEncounter['{row.Id}'].director_rules['{rule.RuleId}'].hook has undefined EncounterHook '{rule.Hook}'.");
                }

                TableDataValidation.ValidateIntRange(
                    $"battle.TbEncounter['{row.Id}'].director_rules['{rule.RuleId}']",
                    "priority",
                    rule.Priority,
                    -100,
                    100);

                ReadOnlyCollection<EncounterConditionSpec> conditions = MapConditions(tables, row.Id, rule, enemies);
                (ReadOnlyCollection<EncounterActionSpec> actions, ReadOnlyCollection<EncounterLogicActionSpec> logicActions, ReadOnlyCollection<EncounterPresentationActionSpec> presentationActions) =
                    MapActions(tables, row.Id, rule, enemies, lootPools);

                var projectedRule = new EncounterDirectorRuleSpec(
                    rule.RuleId,
                    rule.Hook,
                    rule.Priority,
                    rule.Once,
                    conditions,
                    actions,
                    logicActions,
                    presentationActions);

                allRules.Add(projectedRule);

                if (!groupedRaw.TryGetValue(rule.Hook, out List<(EncounterDirectorRuleSpec Rule, int Order)>? bucket))
                {
                    bucket = new List<(EncounterDirectorRuleSpec Rule, int Order)>();
                    groupedRaw.Add(rule.Hook, bucket);
                }

                bucket.Add((projectedRule, i));
            }
        }

        var rulesByHook = new Dictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>>(groupedRaw.Count);
        foreach ((EncounterHook hook, List<(EncounterDirectorRuleSpec Rule, int Order)> bucket) in groupedRaw)
        {
            bucket.Sort(static (left, right) =>
            {
                int priorityCmp = right.Rule.Priority.CompareTo(left.Rule.Priority);
                return priorityCmp != 0 ? priorityCmp : left.Order.CompareTo(right.Order);
            });

            var ordered = new EncounterDirectorRuleSpec[bucket.Count];
            for (int i = 0; i < bucket.Count; i++)
            {
                ordered[i] = bucket[i].Rule;
            }

            rulesByHook.Add(hook, new ReadOnlyCollection<EncounterDirectorRuleSpec>(ordered));
        }

        return (new ReadOnlyCollection<EncounterDirectorRuleSpec>(allRules), rulesByHook);
    }

    private static ReadOnlyCollection<EncounterConditionSpec> MapConditions(
        Tables tables,
        string encounterId,
        EncounterDirectorRule rule,
        Dictionary<string, BattleEnemySpec> enemies)
    {
        if (rule.Conditions is null || rule.Conditions.Count == 0)
        {
            return new ReadOnlyCollection<EncounterConditionSpec>(Array.Empty<EncounterConditionSpec>());
        }

        var result = new List<EncounterConditionSpec>(rule.Conditions.Count);
        for (int i = 0; i < rule.Conditions.Count; i++)
        {
            EncounterCondition condition = rule.Conditions[i]
                ?? throw new TableDataLoadException(
                    $"battle.TbEncounter['{encounterId}'].director_rules['{rule.RuleId}'].conditions[{i}] must not be null.");

            string fieldPath = $"battle.TbEncounter['{encounterId}'].director_rules['{rule.RuleId}'].conditions[{i}]";

            EncounterConditionSpec mapped = condition switch
            {
                RoundAtLeastCondition round => MapRoundCondition(fieldPath, round),
                HpRatioBelowCondition hp => MapHpCondition(fieldPath, hp, enemies),
                UnitHasTagCondition tag => MapTagCondition(tables, fieldPath, tag),
                AliveEnemyCountAtMostCondition alive => MapAliveCondition(fieldPath, alive),
                TargetEnemyDefeatedCondition defeated => MapDefeatedCondition(fieldPath, defeated, enemies),
                ActionUsesAbilityCondition ability => MapAbilityCondition(tables, fieldPath, ability),
                _ => throw new TableDataLoadException(
                    $"{fieldPath} has unsupported EncounterCondition type '{condition.GetType().Name}'."),
            };

            result.Add(mapped);
        }

        return new ReadOnlyCollection<EncounterConditionSpec>(result);
    }

    private static RoundAtLeastConditionSpec MapRoundCondition(string fieldPath, RoundAtLeastCondition condition)
    {
        TableDataValidation.ValidateIntRange(fieldPath, "min_round", condition.MinRound, 1, 999);
        return new RoundAtLeastConditionSpec(condition.MinRound);
    }

    private static HpRatioBelowConditionSpec MapHpCondition(
        string fieldPath,
        HpRatioBelowCondition condition,
        Dictionary<string, BattleEnemySpec> enemies)
    {
        if (condition.ThresholdPercent < 1 || condition.ThresholdPercent > 99)
        {
            throw new TableDataLoadException(
                $"{fieldPath}.threshold_percent must be in [1, 99] (got {condition.ThresholdPercent}).");
        }

        string? enemyId = string.IsNullOrEmpty(condition.EnemyId) ? null : condition.EnemyId;
        if (enemyId is not null && !enemies.ContainsKey(enemyId))
        {
            throw new TableDataLoadException($"{fieldPath}.enemy_id '{enemyId}' does not resolve in battle.TbEnemy.");
        }

        return new HpRatioBelowConditionSpec(enemyId, condition.ThresholdPercent);
    }

    private static UnitHasTagConditionSpec MapTagCondition(
        Tables tables,
        string fieldPath,
        UnitHasTagCondition condition)
    {
        ValidateTargetScope(fieldPath, "target_scope", condition.TargetScope);

        if (string.IsNullOrWhiteSpace(condition.TagId) || tables.TbGameplayTag.GetOrDefault(condition.TagId) is null)
        {
            throw new TableDataLoadException($"{fieldPath}.tag_id '{condition.TagId}' does not resolve in TbGameplayTag.");
        }

        return new UnitHasTagConditionSpec(condition.TargetScope, condition.TagId);
    }

    private static AliveEnemyCountAtMostConditionSpec MapAliveCondition(
        string fieldPath,
        AliveEnemyCountAtMostCondition condition)
    {
        TableDataValidation.ValidateIntRange(fieldPath, "max_alive_enemies", condition.MaxAliveEnemies, 0, 16);
        return new AliveEnemyCountAtMostConditionSpec(condition.MaxAliveEnemies);
    }

    private static TargetEnemyDefeatedConditionSpec MapDefeatedCondition(
        string fieldPath,
        TargetEnemyDefeatedCondition condition,
        Dictionary<string, BattleEnemySpec> enemies)
    {
        if (string.IsNullOrWhiteSpace(condition.EnemyId) || !enemies.ContainsKey(condition.EnemyId))
        {
            throw new TableDataLoadException(
                $"{fieldPath}.enemy_id '{condition.EnemyId}' does not resolve in battle.TbEnemy.");
        }

        return new TargetEnemyDefeatedConditionSpec(condition.EnemyId);
    }

    private static ActionUsesAbilityConditionSpec MapAbilityCondition(
        Tables tables,
        string fieldPath,
        ActionUsesAbilityCondition condition)
    {
        if (string.IsNullOrWhiteSpace(condition.AbilityId) || tables.TbAbility.GetOrDefault(condition.AbilityId) is null)
        {
            throw new TableDataLoadException(
                $"{fieldPath}.ability_id '{condition.AbilityId}' does not resolve in gas.TbAbility.");
        }

        return new ActionUsesAbilityConditionSpec(condition.AbilityId);
    }

    private static (
        ReadOnlyCollection<EncounterActionSpec> Actions,
        ReadOnlyCollection<EncounterLogicActionSpec> LogicActions,
        ReadOnlyCollection<EncounterPresentationActionSpec> PresentationActions)
        MapActions(
            Tables tables,
            string encounterId,
            EncounterDirectorRule rule,
            Dictionary<string, BattleEnemySpec> enemies,
            Dictionary<string, LootPoolSpec> lootPools)
    {
        if (rule.Actions is null || rule.Actions.Count == 0)
        {
            throw new TableDataLoadException(
                $"battle.TbEncounter['{encounterId}'].director_rules['{rule.RuleId}'].actions must not be empty.");
        }

        var actions = new List<EncounterActionSpec>(rule.Actions.Count);
        var logicActions = new List<EncounterLogicActionSpec>();
        var presentationActions = new List<EncounterPresentationActionSpec>();

        for (int i = 0; i < rule.Actions.Count; i++)
        {
            EncounterAction action = rule.Actions[i]
                ?? throw new TableDataLoadException(
                    $"battle.TbEncounter['{encounterId}'].director_rules['{rule.RuleId}'].actions[{i}] must not be null.");

            string fieldPath = $"battle.TbEncounter['{encounterId}'].director_rules['{rule.RuleId}'].actions[{i}]";
            EncounterActionSpec mapped = MapSingleAction(tables, fieldPath, action, enemies, lootPools);
            actions.Add(mapped);

            switch (mapped)
            {
                case EncounterLogicActionSpec logic:
                    logicActions.Add(logic);
                    break;
                case EncounterPresentationActionSpec presentation:
                    presentationActions.Add(presentation);
                    break;
                default:
                    throw new TableDataLoadException(
                        $"{fieldPath} produced an unclassified action type '{mapped.GetType().Name}'.");
            }
        }

        return (
            new ReadOnlyCollection<EncounterActionSpec>(actions),
            new ReadOnlyCollection<EncounterLogicActionSpec>(logicActions),
            new ReadOnlyCollection<EncounterPresentationActionSpec>(presentationActions));
    }

    private static EncounterActionSpec MapSingleAction(
        Tables tables,
        string fieldPath,
        EncounterAction action,
        Dictionary<string, BattleEnemySpec> enemies,
        Dictionary<string, LootPoolSpec> lootPools)
    {
        switch (action)
        {
            case ApplyEffectAction applyEffect:
                ValidateTargetScope(fieldPath, "target_scope", applyEffect.TargetScope);
                if (string.IsNullOrWhiteSpace(applyEffect.EffectId) || tables.TbEffect.GetOrDefault(applyEffect.EffectId) is null)
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.effect_id '{applyEffect.EffectId}' does not resolve in gas.TbEffect.");
                }

                return new ApplyEffectActionSpec(applyEffect.TargetScope, applyEffect.EffectId);

            case GrantTagAction grantTag:
                ValidateTargetScope(fieldPath, "target_scope", grantTag.TargetScope);
                if (string.IsNullOrWhiteSpace(grantTag.TagId) || tables.TbGameplayTag.GetOrDefault(grantTag.TagId) is null)
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.tag_id '{grantTag.TagId}' does not resolve in TbGameplayTag.");
                }

                return new GrantTagActionSpec(grantTag.TargetScope, grantTag.TagId);

            case QueueAbilityAction queueAbility:
                ValidateTargetScope(fieldPath, "target_scope", queueAbility.TargetScope);
                if (string.IsNullOrWhiteSpace(queueAbility.CasterEnemyId) || !enemies.ContainsKey(queueAbility.CasterEnemyId))
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.caster_enemy_id '{queueAbility.CasterEnemyId}' does not resolve in battle.TbEnemy.");
                }

                if (string.IsNullOrWhiteSpace(queueAbility.AbilityId) || tables.TbAbility.GetOrDefault(queueAbility.AbilityId) is null)
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.ability_id '{queueAbility.AbilityId}' does not resolve in gas.TbAbility.");
                }

                return new QueueAbilityActionSpec(
                    queueAbility.CasterEnemyId,
                    queueAbility.AbilityId,
                    queueAbility.TargetScope);

            case SpawnReinforcementAction spawn:
                if (string.IsNullOrWhiteSpace(spawn.EnemyId) || !enemies.ContainsKey(spawn.EnemyId))
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.enemy_id '{spawn.EnemyId}' does not resolve in battle.TbEnemy.");
                }

                if (spawn.FormationSlot < 0 || spawn.FormationSlot > 5)
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.formation_slot must be in [0, 5] (got {spawn.FormationSlot}).");
                }

                return new SpawnReinforcementActionSpec(spawn.EnemyId, spawn.FormationSlot);

            case GrantBonusItemAction grantItem:
                if (string.IsNullOrWhiteSpace(grantItem.ItemId) || tables.TbItem.GetOrDefault(grantItem.ItemId) is null)
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.item_id '{grantItem.ItemId}' does not resolve in rpg.TbItem.");
                }

                TableDataValidation.ValidateIntRange(fieldPath, "quantity", grantItem.Quantity, 1, 99);
                return new GrantBonusItemActionSpec(grantItem.ItemId, grantItem.Quantity);

            case SwapBonusLootPoolAction swapLoot:
                if (string.IsNullOrWhiteSpace(swapLoot.LootPoolId) || !lootPools.ContainsKey(swapLoot.LootPoolId))
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.loot_pool_id '{swapLoot.LootPoolId}' does not resolve in battle.TbLootPool.");
                }

                return new SwapBonusLootPoolActionSpec(swapLoot.LootPoolId);

            case PlayCueAction playCue:
                ValidateTargetScope(fieldPath, "target_scope", playCue.TargetScope);
                if (string.IsNullOrWhiteSpace(playCue.CueId) || tables.TbCueRef.GetOrDefault(playCue.CueId) is null)
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.cue_id '{playCue.CueId}' does not resolve in TbCueRef.");
                }

                return new PlayCueActionSpec(playCue.CueId, playCue.TargetScope);

            case ShowBannerTextAction showBanner:
                if (string.IsNullOrWhiteSpace(showBanner.TextKey) || tables.TbText.GetOrDefault(showBanner.TextKey) is null)
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.text_key '{showBanner.TextKey}' does not resolve in l10n.TbText.");
                }

                return new ShowBannerTextActionSpec(showBanner.TextKey);

            default:
                throw new TableDataLoadException(
                    $"{fieldPath} has unsupported EncounterAction type '{action.GetType().Name}'.");
        }
    }

    private static void ValidateTargetScope(string fieldPath, string fieldName, EncounterTargetScope scope)
    {
        if (!Enum.IsDefined(scope))
        {
            throw new TableDataLoadException(
                $"{fieldPath}.{fieldName} has undefined EncounterTargetScope value '{scope}'.");
        }
    }
}
