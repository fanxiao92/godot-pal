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

        Dictionary<string, AiPolicySpec> aiPolicies = BuildAiPolicies(tables);
        Dictionary<string, LootPoolSpec> lootPools = BuildLootPools(tables);
        Dictionary<string, BattleEnemySpec> enemies = BuildEnemies(tables, lootPools, aiPolicies);
        Dictionary<string, BattleEncounterSpec> encounters = BuildEncounters(tables, lootPools, enemies, aiPolicies);

        return new BattleEncounterCatalogSpec(aiPolicies, lootPools, enemies, encounters);
    }

    public static BattleEncounterSpec ToEncounterSpec(Tables tables, string encounterId)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentException.ThrowIfNullOrWhiteSpace(encounterId);

        BattleEncounterCatalogSpec catalog = ToSpec(tables);
        return catalog.GetEncounter(encounterId);
    }

    internal static Dictionary<string, AiPolicySpec> BuildAiPolicies(Tables tables)
    {
        var result = new Dictionary<string, AiPolicySpec>(StringComparer.Ordinal);

        foreach (AiPolicyRow row in tables.TbAiPolicy.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("battle.TbAiPolicy contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || tables.TbText.GetOrDefault(row.NameKey) is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbAiPolicy['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (!Enum.IsDefined(row.Archetype))
            {
                throw new TableDataLoadException(
                    $"battle.TbAiPolicy['{row.Id}'].archetype has undefined AiArchetype value '{(int)row.Archetype}'.");
            }

            if (!Enum.IsDefined(row.TargetPreference))
            {
                throw new TableDataLoadException(
                    $"battle.TbAiPolicy['{row.Id}'].target_preference has undefined AiTargetPreference value '{(int)row.TargetPreference}'.");
            }

            var spec = new AiPolicySpec(
                row.Id,
                row.NameKey,
                row.Archetype,
                row.TargetPreference);

            if (!result.TryAdd(row.Id, spec))
            {
                throw new TableDataLoadException($"battle.TbAiPolicy contains duplicate id '{row.Id}'.");
            }
        }

        return result;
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
        Dictionary<string, LootPoolSpec> lootPools,
        Dictionary<string, AiPolicySpec> aiPolicies)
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

            if (string.IsNullOrWhiteSpace(row.DefaultAiPolicyId) ||
                !aiPolicies.TryGetValue(row.DefaultAiPolicyId, out AiPolicySpec? defaultAiPolicy))
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].default_ai_policy_id '{row.DefaultAiPolicyId}' does not resolve in battle.TbAiPolicy.");
            }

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
                portraitResPath,
                defaultAiPolicy);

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
        Dictionary<string, BattleEnemySpec> enemies,
        Dictionary<string, AiPolicySpec> aiPolicies)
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

            ReadOnlyCollection<string> battlefieldRuleTags = BuildBattlefieldRuleTags(tables, row);
            ReadOnlyCollection<EncounterWaveSpec> waves = BuildWaves(tables, row, enemies, aiPolicies);
            (ReadOnlyCollection<EncounterDirectorRuleSpec> rules, Dictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>> rulesByHook) =
                BuildDirectorRules(tables, row, waves.Count, enemies, lootPools, aiPolicies);

            var spec = new BattleEncounterSpec(
                row.Id,
                row.NameKey,
                row.DescKey,
                row.CanEscape,
                row.RecommendedLevel,
                backdropResPath,
                bgmCueId,
                bonusLootPool,
                battlefieldRuleTags,
                waves,
                rules,
                rulesByHook);

            if (!result.TryAdd(row.Id, spec))
            {
                throw new TableDataLoadException($"battle.TbEncounter contains duplicate id '{row.Id}'.");
            }
        }

        return result;
    }

    internal static ReadOnlyCollection<string> BuildBattlefieldRuleTags(Tables tables, EncounterRow row)
    {
        if (row.BattlefieldRuleTags is null || row.BattlefieldRuleTags.Count == 0)
        {
            return new ReadOnlyCollection<string>(Array.Empty<string>());
        }

        var seenTags = new HashSet<string>(StringComparer.Ordinal);
        var projectedTags = new List<string>(row.BattlefieldRuleTags.Count);

        for (int i = 0; i < row.BattlefieldRuleTags.Count; i++)
        {
            string tagId = row.BattlefieldRuleTags[i];
            if (string.IsNullOrWhiteSpace(tagId) || tables.TbGameplayTag.GetOrDefault(tagId) is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].battlefield_rule_tags[{i}] '{tagId}' does not resolve in TbGameplayTag.");
            }

            if (!tagId.StartsWith(BattleEncounterSpec.BattlefieldRuleTagPrefix, StringComparison.Ordinal) ||
                tagId.Length <= BattleEncounterSpec.BattlefieldRuleTagPrefix.Length)
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].battlefield_rule_tags[{i}] '{tagId}' must use the '{BattleEncounterSpec.BattlefieldRuleTagPrefix}' hierarchy prefix.");
            }

            if (!seenTags.Add(tagId))
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].battlefield_rule_tags contains duplicate tag '{tagId}'.");
            }

            projectedTags.Add(tagId);
        }

        if (row.CanEscape && seenTags.Contains(BattleEncounterSpec.NoEscapeRuleTag))
        {
            throw new TableDataLoadException(
                $"battle.TbEncounter['{row.Id}'] has contradictory escape configuration: can_escape is true while battlefield_rule_tags contains '{BattleEncounterSpec.NoEscapeRuleTag}'.");
        }

        return new ReadOnlyCollection<string>(projectedTags);
    }

    internal static void ValidateEncounterWaves(Tables tables, EncounterRow row)
        => _ = ProcessEncounterWaves(tables, row, enemies: null, aiPolicies: null);

    private static ReadOnlyCollection<EncounterWaveSpec> BuildWaves(
        Tables tables,
        EncounterRow row,
        Dictionary<string, BattleEnemySpec> enemies,
        Dictionary<string, AiPolicySpec> aiPolicies)
        => ProcessEncounterWaves(tables, row, enemies, aiPolicies)!;

    private static ReadOnlyCollection<EncounterWaveSpec>? ProcessEncounterWaves(
        Tables tables,
        EncounterRow row,
        Dictionary<string, BattleEnemySpec>? enemies,
        Dictionary<string, AiPolicySpec>? aiPolicies)
    {
        if (row.Waves is null ||
            row.Waves.Count < BattleEncounterSpec.MinWaveCount ||
            row.Waves.Count > BattleEncounterSpec.MaxWaveCount)
        {
            int actualCount = row.Waves?.Count ?? 0;
            throw new TableDataLoadException(
                $"battle.TbEncounter['{row.Id}'].waves must contain between {BattleEncounterSpec.MinWaveCount} and {BattleEncounterSpec.MaxWaveCount} waves (got {actualCount}).");
        }

        bool buildSpecs = enemies is not null && aiPolicies is not null;
        List<EncounterWaveSpec>? waves = buildSpecs ? new List<EncounterWaveSpec>(row.Waves.Count) : null;
        var seenWaveIndices = new HashSet<int>();

        for (int w = 0; w < row.Waves.Count; w++)
        {
            EncounterWave wave = row.Waves[w]
                ?? throw new TableDataLoadException($"battle.TbEncounter['{row.Id}'].waves[{w}] must not be null.");

            string waveScope = $"battle.TbEncounter['{row.Id}'].waves[{w}]";
            TableDataValidation.ValidateIntRange(waveScope, "wave_index", wave.WaveIndex, 0, BattleEncounterSpec.MaxWaveCount - 1);

            if (!seenWaveIndices.Add(wave.WaveIndex))
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].waves contains duplicate wave_index {wave.WaveIndex}.");
            }

            if (wave.WaveIndex != w)
            {
                throw new TableDataLoadException(
                    $"{waveScope}.wave_index must be strictly contiguous starting from 0 (expected {w}, got {wave.WaveIndex}).");
            }

            if (!string.IsNullOrEmpty(wave.IntroBannerTextKey) && tables.TbText.GetOrDefault(wave.IntroBannerTextKey) is null)
            {
                throw new TableDataLoadException(
                    $"{waveScope}.intro_banner_text_key '{wave.IntroBannerTextKey}' does not resolve in l10n.TbText.");
            }

            if (!string.IsNullOrEmpty(wave.IntroCueId) && tables.TbCueRef.GetOrDefault(wave.IntroCueId) is null)
            {
                throw new TableDataLoadException(
                    $"{waveScope}.intro_cue_id '{wave.IntroCueId}' does not resolve in TbCueRef.");
            }

            if (wave.Enemies is null || wave.Enemies.Count == 0)
            {
                throw new TableDataLoadException($"{waveScope}.enemies must not be empty.");
            }

            var usedSlots = new HashSet<int>();
            List<EncounterEnemyPlacementSpec>? placements = buildSpecs
                ? new List<EncounterEnemyPlacementSpec>(wave.Enemies.Count)
                : null;

            for (int s = 0; s < wave.Enemies.Count; s++)
            {
                EncounterEnemySlot slot = wave.Enemies[s]
                    ?? throw new TableDataLoadException($"{waveScope}.enemies[{s}] must not be null.");

                string slotScope = $"{waveScope}.enemies[{s}]";
                TableDataValidation.ValidateIntRange(
                    slotScope,
                    "slot_index",
                    slot.SlotIndex,
                    BattleEncounterSpec.MinEnemySlotIndex,
                    BattleEncounterSpec.MaxEnemySlotIndex);

                if (!usedSlots.Add(slot.SlotIndex))
                {
                    throw new TableDataLoadException(
                        $"{waveScope}.enemies contains duplicate slot_index {slot.SlotIndex}.");
                }

                BattleEnemySpec? enemySpec = null;
                if (string.IsNullOrWhiteSpace(slot.EnemyId) ||
                    (enemies is not null
                        ? !enemies.TryGetValue(slot.EnemyId, out enemySpec)
                        : tables.TbEnemy.GetOrDefault(slot.EnemyId) is null))
                {
                    throw new TableDataLoadException(
                        $"{slotScope}.enemy_id '{slot.EnemyId}' does not resolve in battle.TbEnemy.");
                }

                TableDataValidation.ValidateNullableIntRange(slotScope, "level_override", slot.LevelOverride, 1, 99);

                AiPolicySpec? overridePolicy = null;
                if (!string.IsNullOrEmpty(slot.AiPolicyOverrideId))
                {
                    bool policyFound = aiPolicies is not null
                        ? aiPolicies.TryGetValue(slot.AiPolicyOverrideId, out overridePolicy)
                        : tables.TbAiPolicy.GetOrDefault(slot.AiPolicyOverrideId) is not null;
                    if (!policyFound)
                    {
                        throw new TableDataLoadException(
                            $"{slotScope}.ai_policy_override_id '{slot.AiPolicyOverrideId}' does not resolve in battle.TbAiPolicy.");
                    }
                }

                if (buildSpecs)
                {
                    AiPolicySpec effectiveAiPolicy = overridePolicy ?? enemySpec!.DefaultAiPolicy;
                    int effectiveLevel = slot.LevelOverride ?? enemySpec!.Level;
                    placements!.Add(new EncounterEnemyPlacementSpec(
                        slot.SlotIndex,
                        enemySpec!,
                        effectiveLevel,
                        effectiveAiPolicy));
                }
            }

            if (buildSpecs)
            {
                placements!.Sort(static (left, right) => left.SlotIndex.CompareTo(right.SlotIndex));

                string? introBannerTextKey = string.IsNullOrEmpty(wave.IntroBannerTextKey) ? null : wave.IntroBannerTextKey;
                string? introCueId = string.IsNullOrEmpty(wave.IntroCueId) ? null : wave.IntroCueId;

                waves!.Add(new EncounterWaveSpec(
                    wave.WaveIndex,
                    new ReadOnlyCollection<EncounterEnemyPlacementSpec>(placements),
                    introBannerTextKey,
                    introCueId));
            }
        }

        return buildSpecs ? new ReadOnlyCollection<EncounterWaveSpec>(waves!) : null;
    }

    internal static void ValidateDirectorRules(Tables tables, EncounterRow row)
        => _ = CollectDirectorRules(tables, row, row.Waves?.Count ?? 0, enemies: null, lootPools: null, aiPolicies: null);

    private static (ReadOnlyCollection<EncounterDirectorRuleSpec> AllRules, Dictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>> RulesByHook)
        BuildDirectorRules(
            Tables tables,
            EncounterRow row,
            int waveCount,
            Dictionary<string, BattleEnemySpec> enemies,
            Dictionary<string, LootPoolSpec> lootPools,
            Dictionary<string, AiPolicySpec> aiPolicies)
    {
        ReadOnlyCollection<EncounterDirectorRuleSpec> frozenAllRules =
            CollectDirectorRules(tables, row, waveCount, enemies, lootPools, aiPolicies);
        Dictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>> rulesByHook =
            BattleEncounterSpecHelpers.GroupRulesByHook(frozenAllRules);
        return (frozenAllRules, rulesByHook);
    }

    private static ReadOnlyCollection<EncounterDirectorRuleSpec> CollectDirectorRules(
        Tables tables,
        EncounterRow row,
        int waveCount,
        Dictionary<string, BattleEnemySpec>? enemies,
        Dictionary<string, LootPoolSpec>? lootPools,
        Dictionary<string, AiPolicySpec>? aiPolicies)
    {
        if (row.DirectorRules is null || row.DirectorRules.Count == 0)
        {
            return new ReadOnlyCollection<EncounterDirectorRuleSpec>(Array.Empty<EncounterDirectorRuleSpec>());
        }

        var allRules = new List<EncounterDirectorRuleSpec>(row.DirectorRules.Count);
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

            ReadOnlyCollection<EncounterConditionSpec> conditions = MapConditions(tables, row.Id, waveCount, rule, enemies);
            (ReadOnlyCollection<EncounterActionSpec> actions, ReadOnlyCollection<EncounterLogicActionSpec> logicActions, ReadOnlyCollection<EncounterPresentationActionSpec> presentationActions) =
                MapActions(tables, row.Id, rule, enemies, lootPools, aiPolicies);

            allRules.Add(new EncounterDirectorRuleSpec(
                rule.RuleId,
                rule.Hook,
                rule.Priority,
                rule.Once,
                conditions,
                actions,
                logicActions,
                presentationActions));
        }

        return new ReadOnlyCollection<EncounterDirectorRuleSpec>(allRules);
    }

    private static ReadOnlyCollection<EncounterConditionSpec> MapConditions(
        Tables tables,
        string encounterId,
        int waveCount,
        EncounterDirectorRule rule,
        Dictionary<string, BattleEnemySpec>? enemies)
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

            ValidateHookConditionCompatibility(fieldPath, rule.Hook, condition);

            EncounterConditionSpec mapped = condition switch
            {
                RoundAtLeastCondition round => MapRoundCondition(fieldPath, round),
                HpRatioBelowCondition hp => MapHpCondition(tables, fieldPath, hp, enemies),
                UnitHasTagCondition tag => MapTagCondition(tables, fieldPath, tag),
                AliveEnemyCountAtMostCondition alive => MapAliveCondition(fieldPath, alive),
                TargetEnemyDefeatedCondition defeated => MapDefeatedCondition(tables, fieldPath, defeated, enemies),
                ActionUsesAbilityCondition ability => MapAbilityCondition(tables, fieldPath, ability),
                WaveIndexIsCondition waveIndex => MapWaveIndexCondition(fieldPath, waveIndex, waveCount),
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
        Tables tables,
        string fieldPath,
        HpRatioBelowCondition condition,
        Dictionary<string, BattleEnemySpec>? enemies)
    {
        TableDataValidation.ValidateIntRange(fieldPath, "threshold_percent", condition.ThresholdPercent, 1, 99);

        string? enemyId = string.IsNullOrEmpty(condition.EnemyId) ? null : condition.EnemyId;
        if (enemyId is not null && !EnemyExists(tables, enemies, enemyId))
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
        Tables tables,
        string fieldPath,
        TargetEnemyDefeatedCondition condition,
        Dictionary<string, BattleEnemySpec>? enemies)
    {
        if (!EnemyExists(tables, enemies, condition.EnemyId))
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

    internal static void ValidateHookConditionCompatibility(
        string fieldPath,
        EncounterHook hook,
        EncounterCondition condition)
    {
        if (condition is ActionUsesAbilityCondition && hook != EncounterHook.OnBeforeAction)
        {
            throw new TableDataLoadException(
                $"{fieldPath} (ActionUsesAbilityCondition) is only valid on hook '{EncounterHook.OnBeforeAction}' (got '{hook}').");
        }
    }

    internal static void ValidateWaveIndexCondition(string fieldPath, WaveIndexIsCondition condition, int waveCount)
    {
        TableDataValidation.ValidateIntRange(fieldPath, "wave_index", condition.WaveIndex, 0, waveCount - 1);
    }

    private static WaveIndexIsConditionSpec MapWaveIndexCondition(
        string fieldPath,
        WaveIndexIsCondition condition,
        int waveCount)
    {
        ValidateWaveIndexCondition(fieldPath, condition, waveCount);
        return new WaveIndexIsConditionSpec(condition.WaveIndex);
    }

    private static (
        ReadOnlyCollection<EncounterActionSpec> Actions,
        ReadOnlyCollection<EncounterLogicActionSpec> LogicActions,
        ReadOnlyCollection<EncounterPresentationActionSpec> PresentationActions)
        MapActions(
            Tables tables,
            string encounterId,
            EncounterDirectorRule rule,
            Dictionary<string, BattleEnemySpec>? enemies,
            Dictionary<string, LootPoolSpec>? lootPools,
            Dictionary<string, AiPolicySpec>? aiPolicies)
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
            EncounterActionSpec mapped = MapSingleAction(tables, fieldPath, action, enemies, lootPools, aiPolicies);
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
        Dictionary<string, BattleEnemySpec>? enemies,
        Dictionary<string, LootPoolSpec>? lootPools,
        Dictionary<string, AiPolicySpec>? aiPolicies)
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

            case RemoveEffectAction removeEffect:
                ValidateRemoveEffectAction(tables, fieldPath, removeEffect);
                return new RemoveEffectActionSpec(removeEffect.TargetScope, removeEffect.EffectId);

            case GrantTagAction grantTag:
                ValidateTargetScope(fieldPath, "target_scope", grantTag.TargetScope);
                if (string.IsNullOrWhiteSpace(grantTag.TagId) || tables.TbGameplayTag.GetOrDefault(grantTag.TagId) is null)
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.tag_id '{grantTag.TagId}' does not resolve in TbGameplayTag.");
                }

                return new GrantTagActionSpec(grantTag.TargetScope, grantTag.TagId);

            case RemoveTagAction removeTag:
                ValidateRemoveTagAction(tables, fieldPath, removeTag);
                return new RemoveTagActionSpec(removeTag.TargetScope, removeTag.TagId);

            case QueueAbilityAction queueAbility:
                ValidateTargetScope(fieldPath, "target_scope", queueAbility.TargetScope);
                if (!EnemyExists(tables, enemies, queueAbility.CasterEnemyId))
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
                if (!EnemyExists(tables, enemies, spawn.EnemyId))
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.enemy_id '{spawn.EnemyId}' does not resolve in battle.TbEnemy.");
                }

                TableDataValidation.ValidateIntRange(
                    fieldPath,
                    "formation_slot",
                    spawn.FormationSlot,
                    BattleEncounterSpec.MinEnemySlotIndex,
                    BattleEncounterSpec.MaxEnemySlotIndex);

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
                if (!LootPoolExists(tables, lootPools, swapLoot.LootPoolId))
                {
                    throw new TableDataLoadException(
                        $"{fieldPath}.loot_pool_id '{swapLoot.LootPoolId}' does not resolve in battle.TbLootPool.");
                }

                return new SwapBonusLootPoolActionSpec(swapLoot.LootPoolId);

            case SwitchAiPolicyAction switchAi:
                ValidateSwitchAiPolicyAction(tables, fieldPath, switchAi, enemies, aiPolicies);
                return new SwitchAiPolicyActionSpec(switchAi.TargetScope, switchAi.EnemyId, switchAi.AiPolicyId);

            case ForceBattleOutcomeAction forceOutcome:
                ValidateForceBattleOutcomeAction(fieldPath, forceOutcome);
                return new ForceBattleOutcomeActionSpec(forceOutcome.Outcome);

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

            case ChangeBgmAction changeBgm:
                ValidateChangeBgmAction(tables, fieldPath, changeBgm);
                return new ChangeBgmActionSpec(changeBgm.BgmCueId);

            case PlayBattleScriptAction playScript:
                ValidatePlayBattleScriptAction(fieldPath, playScript);
                return new PlayBattleScriptActionSpec(playScript.ScriptId, playScript.EntryNode);

            default:
                throw new TableDataLoadException(
                    $"{fieldPath} has unsupported EncounterAction type '{action.GetType().Name}'.");
        }
    }

    private static bool EnemyExists(
        Tables tables,
        Dictionary<string, BattleEnemySpec>? enemies,
        string? enemyId)
        => !string.IsNullOrWhiteSpace(enemyId) && (enemies is not null
            ? enemies.ContainsKey(enemyId)
            : tables.TbEnemy.GetOrDefault(enemyId) is not null);

    private static bool LootPoolExists(
        Tables tables,
        Dictionary<string, LootPoolSpec>? lootPools,
        string? lootPoolId)
        => !string.IsNullOrWhiteSpace(lootPoolId) && (lootPools is not null
            ? lootPools.ContainsKey(lootPoolId)
            : tables.TbLootPool.GetOrDefault(lootPoolId) is not null);

    private static bool AiPolicyExists(
        Tables tables,
        Dictionary<string, AiPolicySpec>? aiPolicies,
        string? policyId)
        => !string.IsNullOrWhiteSpace(policyId) && (aiPolicies is not null
            ? aiPolicies.ContainsKey(policyId)
            : tables.TbAiPolicy.GetOrDefault(policyId) is not null);

    internal static void ValidateRemoveEffectAction(Tables tables, string fieldPath, RemoveEffectAction action)
    {
        ValidateTargetScope(fieldPath, "target_scope", action.TargetScope);
        if (string.IsNullOrWhiteSpace(action.EffectId) || tables.TbEffect.GetOrDefault(action.EffectId) is null)
        {
            throw new TableDataLoadException(
                $"{fieldPath}.effect_id '{action.EffectId}' does not resolve in gas.TbEffect.");
        }
    }

    internal static void ValidateRemoveTagAction(Tables tables, string fieldPath, RemoveTagAction action)
    {
        ValidateTargetScope(fieldPath, "target_scope", action.TargetScope);
        if (string.IsNullOrWhiteSpace(action.TagId) || tables.TbGameplayTag.GetOrDefault(action.TagId) is null)
        {
            throw new TableDataLoadException(
                $"{fieldPath}.tag_id '{action.TagId}' does not resolve in TbGameplayTag.");
        }
    }

    internal static void ValidateSwitchAiPolicyAction(
        Tables tables,
        string fieldPath,
        SwitchAiPolicyAction action,
        Dictionary<string, BattleEnemySpec>? enemies = null,
        Dictionary<string, AiPolicySpec>? aiPolicies = null)
    {
        ValidateTargetScope(fieldPath, "target_scope", action.TargetScope);

        if (action.EnemyId is not null && !EnemyExists(tables, enemies, action.EnemyId))
        {
            throw new TableDataLoadException(
                $"{fieldPath}.enemy_id '{action.EnemyId}' does not resolve in battle.TbEnemy.");
        }

        if (!AiPolicyExists(tables, aiPolicies, action.AiPolicyId))
        {
            throw new TableDataLoadException(
                $"{fieldPath}.ai_policy_id '{action.AiPolicyId}' does not resolve in battle.TbAiPolicy.");
        }
    }

    internal static void ValidateForceBattleOutcomeAction(string fieldPath, ForceBattleOutcomeAction action)
    {
        if (!Enum.IsDefined(action.Outcome))
        {
            throw new TableDataLoadException(
                $"{fieldPath}.outcome has undefined EncounterForcedOutcome value '{(int)action.Outcome}'.");
        }
    }

    internal static void ValidateChangeBgmAction(Tables tables, string fieldPath, ChangeBgmAction action)
    {
        if (string.IsNullOrWhiteSpace(action.BgmCueId) || tables.TbCueRef.GetOrDefault(action.BgmCueId) is null)
        {
            throw new TableDataLoadException(
                $"{fieldPath}.bgm_cue_id '{action.BgmCueId}' does not resolve in TbCueRef.");
        }
    }

    internal static void ValidatePlayBattleScriptAction(string fieldPath, PlayBattleScriptAction action)
    {
        if (string.IsNullOrWhiteSpace(action.ScriptId) || !IsValidCanonicalScriptIdentifier(action.ScriptId))
        {
            throw new TableDataLoadException(
                $"{fieldPath}.script_id '{action.ScriptId}' must be a non-empty canonical identifier (lowercase ASCII letters, digits, '_', or dot-separated segments).");
        }

        if (action.EntryNode is not null && !IsValidCanonicalScriptIdentifier(action.EntryNode))
        {
            throw new TableDataLoadException(
                $"{fieldPath}.entry_node '{action.EntryNode}' must be null or a valid canonical identifier (lowercase ASCII letters, digits, '_', or dot-separated segments).");
        }
    }

    internal static bool IsValidCanonicalScriptIdentifier(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        bool previousWasDot = true;
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (ch == '.')
            {
                if (previousWasDot)
                {
                    return false;
                }

                previousWasDot = true;
                continue;
            }

            bool isValidChar = (ch >= 'a' && ch <= 'z')
                || (ch >= '0' && ch <= '9')
                || ch == '_';
            if (!isValidChar)
            {
                return false;
            }

            previousWasDot = false;
        }

        return !previousWasDot;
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
