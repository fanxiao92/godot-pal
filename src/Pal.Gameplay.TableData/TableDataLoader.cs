using System.Text.Json;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Gameplay.TableData.Generated.gas;

namespace Pal.Gameplay.TableData;

/// <summary>Stateless, fail-closed loader for Luban-exported JSON tables.</summary>
public static class TableDataLoader
{
    public static TableDatabase Load(Func<string, JsonElement> tableLoader)
    {
        ArgumentNullException.ThrowIfNull(tableLoader);

        Tables tables;
        try
        {
            tables = new Tables(tableName =>
            {
                JsonElement element;
                try
                {
                    element = tableLoader(tableName);
                }
                catch (TableDataLoadException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new TableDataLoadException($"Failed to load table '{tableName}': {ex.Message}", ex);
                }

                if (element.ValueKind != JsonValueKind.Array)
                {
                    throw new TableDataLoadException(
                        $"Table '{tableName}' JSON root must be an array (found {element.ValueKind}).");
                }

                return element;
            });
        }
        catch (TableDataLoadException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TableDataLoadException($"Failed to deserialize TableData snapshot: {ex.Message}", ex);
        }

        ValidateLoadedTables(tables);
        return new TableDatabase(tables);
    }

    public static TableDatabase LoadFromDirectory(string jsonDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonDirectory);

        if (!Directory.Exists(jsonDirectory))
        {
            throw new TableDataLoadException("TableData JSON directory does not exist.");
        }

        return Load(tableName =>
        {
            if (string.IsNullOrWhiteSpace(tableName) ||
                tableName.Contains('/') ||
                tableName.Contains('\\') ||
                tableName.Contains("..", StringComparison.Ordinal))
            {
                throw new TableDataLoadException($"Invalid table name '{tableName}'.");
            }

            string filePath = Path.Combine(jsonDirectory, tableName + ".json");
            if (!File.Exists(filePath))
            {
                throw new TableDataLoadException($"Missing required table JSON file '{tableName}.json'.");
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(filePath);
                using JsonDocument document = JsonDocument.Parse(bytes);
                return document.RootElement.Clone();
            }
            catch (JsonException ex)
            {
                throw new TableDataLoadException($"Corrupt JSON in table '{tableName}.json': {ex.Message}", ex);
            }
            catch (IOException ex)
            {
                throw new TableDataLoadException($"Failed to read table '{tableName}.json': {ex.Message}", ex);
            }
        });
    }

    private static void ValidateLoadedTables(Tables tables)
    {
        foreach (var row in tables.TbText.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Key))
            {
                throw new TableDataLoadException("l10n.TbText contains a row with an empty or whitespace key.");
            }

            if (string.IsNullOrWhiteSpace(row.ZhCn))
            {
                throw new TableDataLoadException($"l10n.TbText['{row.Key}'].zh_cn must not be empty or whitespace.");
            }
        }

        foreach (var row in tables.TbGameplayTag.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("TbGameplayTag contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"TbGameplayTag['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }
        }

        foreach (var row in tables.TbCueRef.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("TbCueRef contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"TbCueRef['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            _ = TableDataValidation.ValidateAssetPath("TbCueRef", row.Id, "asset_path", row.AssetPath);
        }

        ValidateGasTables(tables);
        ValidateRpgTables(tables);
        ValidateBattleTables(tables);
    }

    private static void ValidateGasTables(Tables tables)
    {
        foreach (var row in tables.TbAttribute.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("gas.TbAttribute contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAttribute['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            string scope = $"gas.TbAttribute['{row.Id}']";
            TableDataValidation.ValidateDoubleRange(scope, "default_base_value", row.DefaultBaseValue, 0.0, 999999.0);
            TableDataValidation.ValidateNullableDoubleRange(scope, "min_value", row.MinValue, 0.0, 999999.0);
            TableDataValidation.ValidateNullableDoubleRange(scope, "max_value", row.MaxValue, 0.0, 999999.0);
            _ = TableDataValidation.ValidateAssetPath("gas.TbAttribute", row.Id, "icon_path", row.IconPath);
        }

        foreach (var row in tables.TbAttributeSet.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("gas.TbAttributeSet contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAttributeSet['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }
        }

        foreach (var row in tables.TbEffect.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("gas.TbEffect contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbEffect['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (!string.IsNullOrEmpty(row.CueId) && row.CueId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbEffect['{row.Id}'].cue_id '{row.CueId}' does not resolve in TbCueRef.");
            }

            string scope = $"gas.TbEffect['{row.Id}']";
            TableDataValidation.ValidateNullableIntRange(scope, "duration_steps", row.DurationSteps, 1, 999);
            TableDataValidation.ValidateNullableIntRange(scope, "max_stacks", row.MaxStacks, 1, 99);

            if (row.InstantChanges is not null)
            {
                for (int i = 0; i < row.InstantChanges.Count; i++)
                {
                    ValidateMagnitudeRange($"{scope}.instant_changes[{i}].magnitude", row.InstantChanges[i]?.Magnitude);
                }
            }

            if (row.Modifiers is not null)
            {
                for (int i = 0; i < row.Modifiers.Count; i++)
                {
                    ModifierSpec? mod = row.Modifiers[i];
                    if (mod is not null)
                    {
                        TableDataValidation.ValidateIntRange($"{scope}.modifiers[{i}]", "priority", mod.Priority, -100, 100);
                        ValidateMagnitudeRange($"{scope}.modifiers[{i}].magnitude", mod.Magnitude);
                    }
                }
            }

            if (row.Periodic is not null)
            {
                TableDataValidation.ValidateIntRange($"{scope}.periodic", "period_steps", row.Periodic.PeriodSteps, 1, 999);
                if (row.Periodic.Changes is not null)
                {
                    for (int i = 0; i < row.Periodic.Changes.Count; i++)
                    {
                        ValidateMagnitudeRange($"{scope}.periodic.changes[{i}].magnitude", row.Periodic.Changes[i]?.Magnitude);
                    }
                }
            }

            _ = TableDataValidation.ValidateAssetPath("gas.TbEffect", row.Id, "icon_path", row.IconPath);
        }

        foreach (var row in tables.TbAbility.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("gas.TbAbility contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAbility['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (string.IsNullOrWhiteSpace(row.DescKey) || row.DescKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAbility['{row.Id}'].desc_key '{row.DescKey}' does not resolve in l10n.TbText.");
            }

            if (!string.IsNullOrEmpty(row.CastCueId) && row.CastCueId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAbility['{row.Id}'].cast_cue_id '{row.CastCueId}' does not resolve in TbCueRef.");
            }

            TableDataValidation.ValidateAbilityFlags("gas.TbAbility", row.Id, row.Flags);
            TableDataValidation.ValidateDoubleRange($"gas.TbAbility['{row.Id}']", "cost_amount", row.CostAmount, 0.0, 9999.0);
            _ = TableDataValidation.ValidateAssetPath("gas.TbAbility", row.Id, "icon_path", row.IconPath);
        }
    }

    private static void ValidateMagnitudeRange(string scope, MagnitudeSpec? magnitude)
    {
        switch (magnitude)
        {
            case ConstantMagnitude constant:
                TableDataValidation.ValidateDoubleRange(scope, "value", constant.Value, -99999.0, 99999.0);
                break;
            case ParameterMagnitude param:
                TableDataValidation.ValidateNullableDoubleRange(scope, "default_value", param.DefaultValue, -99999.0, 99999.0);
                break;
        }
    }

    private static void ValidateRpgTables(Tables tables)
    {
        foreach (var row in tables.TbItemCategory.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("rpg.TbItemCategory contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"rpg.TbItemCategory['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            TableDataValidation.ValidateIntRange($"rpg.TbItemCategory['{row.Id}']", "default_max_stack", row.DefaultMaxStack, 1, 999);
        }

        foreach (var row in tables.TbItem.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("rpg.TbItem contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"rpg.TbItem['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (string.IsNullOrWhiteSpace(row.DescKey) || row.DescKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"rpg.TbItem['{row.Id}'].desc_key '{row.DescKey}' does not resolve in l10n.TbText.");
            }

            if (string.IsNullOrWhiteSpace(row.CategoryId) || row.CategoryId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"rpg.TbItem['{row.Id}'].category_id '{row.CategoryId}' does not resolve in rpg.TbItemCategory.");
            }

            TableDataValidation.ValidateItemRarity("rpg.TbItem", row.Id, row.Rarity);
            TableDataValidation.ValidateItemFlags("rpg.TbItem", row.Id, row.Flags);

            string scope = $"rpg.TbItem['{row.Id}']";
            TableDataValidation.ValidateIntRange(scope, "max_stack", row.MaxStack, 1, 999);
            TableDataValidation.ValidateIntRange(scope, "buy_price", row.BuyPrice, 0, 999999);
            TableDataValidation.ValidateIntRange(scope, "sell_price", row.SellPrice, 0, 999999);

            if (!string.IsNullOrEmpty(row.UseEffectId) && row.UseEffectId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"rpg.TbItem['{row.Id}'].use_effect_id '{row.UseEffectId}' does not resolve in gas.TbEffect.");
            }

            _ = TableDataValidation.ValidateAssetPath("rpg.TbItem", row.Id, "icon_path", row.IconPath);
        }

        foreach (var row in tables.TbCharacterGrowth.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.CharacterId))
            {
                throw new TableDataLoadException("rpg.TbCharacterGrowth contains a row with an empty or whitespace character_id.");
            }

            string scope = $"rpg.TbCharacterGrowth['{row.CharacterId}', {row.Level}]";
            TableDataValidation.ValidateIntRange(scope, "level", row.Level, 1, 99);
            TableDataValidation.ValidateIntRange(scope, "exp_required", row.ExpRequired, 0, 9999999);
            TableDataValidation.ValidateIntRange(scope, "max_hp", row.MaxHp, 1, 99999);
            TableDataValidation.ValidateIntRange(scope, "max_mp", row.MaxMp, 0, 99999);
            TableDataValidation.ValidateIntRange(scope, "atk", row.Atk, 1, 9999);
            TableDataValidation.ValidateIntRange(scope, "def", row.Def, 0, 9999);
            TableDataValidation.ValidateIntRange(scope, "spd", row.Spd, 1, 999);
        }

        foreach (var row in tables.TbShop.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("rpg.TbShop contains a row with an empty or whitespace id.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"rpg.TbShop['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (string.IsNullOrWhiteSpace(row.DescKey) || row.DescKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"rpg.TbShop['{row.Id}'].desc_key '{row.DescKey}' does not resolve in l10n.TbText.");
            }

            string scope = $"rpg.TbShop['{row.Id}']";
            TableDataValidation.ValidateIntRange(scope, "buy_rate_percent", row.BuyRatePercent, 10, 300);
            TableDataValidation.ValidateIntRange(scope, "sell_rate_percent", row.SellRatePercent, 10, 100);

            if (row.StockItemIds is null || row.StockItemIds.Count == 0)
            {
                throw new TableDataLoadException($"rpg.TbShop['{row.Id}'].stock_item_ids must not be empty.");
            }

            foreach (string itemId in row.StockItemIds)
            {
                if (string.IsNullOrWhiteSpace(itemId) || tables.TbItem.GetOrDefault(itemId) is null)
                {
                    throw new TableDataLoadException(
                        $"rpg.TbShop['{row.Id}'].stock_item_ids contains unresolved item '{itemId}'.");
                }
            }
        }
    }

    private static void ValidateBattleTables(Tables tables)
    {
        _ = BattleEncounterMapper.BuildAiPolicies(tables);

        foreach (var row in tables.TbLootPool.DataList)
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

            string scope = $"battle.TbLootPool['{row.Id}']";
            TableDataValidation.ValidateIntRange(scope, "roll_count", row.RollCount, 1, 10);
            TableDataValidation.ValidateIntRange(scope, "guaranteed_gold", row.GuaranteedGold, 0, 999999);

            if (row.Entries is null || row.Entries.Count == 0)
            {
                throw new TableDataLoadException($"battle.TbLootPool['{row.Id}'].entries must not be empty.");
            }

            for (int i = 0; i < row.Entries.Count; i++)
            {
                var entry = row.Entries[i];
                if (entry is null || string.IsNullOrWhiteSpace(entry.ItemId) || entry.ItemId_Ref is null)
                {
                    throw new TableDataLoadException(
                        $"battle.TbLootPool['{row.Id}'].entries contains unresolved item_id '{entry?.ItemId}'.");
                }

                string entryScope = $"{scope}.entries[{i}]";
                TableDataValidation.ValidateIntRange(entryScope, "weight", entry.Weight, 1, 10000);
                TableDataValidation.ValidateIntRange(entryScope, "min_quantity", entry.MinQuantity, 1, 99);
                TableDataValidation.ValidateIntRange(entryScope, "max_quantity", entry.MaxQuantity, 1, 99);
                if (entry.MaxQuantity < entry.MinQuantity)
                {
                    throw new TableDataLoadException(
                        $"battle.TbLootPool['{row.Id}'].entries['{entry.ItemId}'] has invalid quantity range [{entry.MinQuantity}, {entry.MaxQuantity}].");
                }
            }
        }

        foreach (var row in tables.TbEnemy.DataList)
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
                    $"battle.TbEnemy['{row.Id}'].rank has undefined EnemyRank value '{(int)row.Rank}'.");
            }

            string scope = $"battle.TbEnemy['{row.Id}']";
            TableDataValidation.ValidateIntRange(scope, "level", row.Level, 1, 99);
            TableDataValidation.ValidateIntRange(scope, "max_hp", row.MaxHp, 1, 999999);
            TableDataValidation.ValidateIntRange(scope, "max_mp", row.MaxMp, 0, 99999);
            TableDataValidation.ValidateIntRange(scope, "atk", row.Atk, 1, 9999);
            TableDataValidation.ValidateIntRange(scope, "def", row.Def, 0, 9999);
            TableDataValidation.ValidateIntRange(scope, "spd", row.Spd, 1, 999);
            TableDataValidation.ValidateIntRange(scope, "exp_reward", row.ExpReward, 0, 999999);
            TableDataValidation.ValidateIntRange(scope, "gold_reward", row.GoldReward, 0, 999999);

            if (string.IsNullOrWhiteSpace(row.AttributeSetId) || row.AttributeSetId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].attribute_set_id '{row.AttributeSetId}' does not resolve in gas.TbAttributeSet.");
            }

            if (!string.IsNullOrEmpty(row.LootPoolId) && row.LootPoolId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].loot_pool_id '{row.LootPoolId}' does not resolve in battle.TbLootPool.");
            }

            if (!string.IsNullOrEmpty(row.HitCueId) && row.HitCueId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].hit_cue_id '{row.HitCueId}' does not resolve in TbCueRef.");
            }

            _ = TableDataValidation.ValidateAssetPath("battle.TbEnemy", row.Id, "sprite_path", row.SpritePath);
            _ = TableDataValidation.ValidateAssetPath("battle.TbEnemy", row.Id, "portrait_path", row.PortraitPath);

            if (string.IsNullOrWhiteSpace(row.DefaultAiPolicyId) || row.DefaultAiPolicyId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEnemy['{row.Id}'].default_ai_policy_id '{row.DefaultAiPolicyId}' does not resolve in battle.TbAiPolicy.");
            }
        }

        foreach (var row in tables.TbEncounter.DataList)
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

            string scope = $"battle.TbEncounter['{row.Id}']";
            TableDataValidation.ValidateIntRange(scope, "recommended_level", row.RecommendedLevel, 1, 99);

            if (!string.IsNullOrEmpty(row.BgmCueId) && row.BgmCueId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].bgm_cue_id '{row.BgmCueId}' does not resolve in TbCueRef.");
            }

            if (!string.IsNullOrEmpty(row.BonusLootPoolId) && row.BonusLootPoolId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"battle.TbEncounter['{row.Id}'].bonus_loot_pool_id '{row.BonusLootPoolId}' does not resolve in battle.TbLootPool.");
            }

            _ = BattleEncounterMapper.BuildBattlefieldRuleTags(tables, row);
            BattleEncounterMapper.ValidateEncounterWaves(tables, row);

            if (row.DirectorRules is not null)
            {
                for (int i = 0; i < row.DirectorRules.Count; i++)
                {
                    EncounterDirectorRule? rule = row.DirectorRules[i];
                    if (rule is null)
                    {
                        continue;
                    }

                    string ruleScope = string.IsNullOrWhiteSpace(rule.RuleId)
                        ? $"{scope}.director_rules[{i}]"
                        : $"{scope}.director_rules['{rule.RuleId}']";
                    TableDataValidation.ValidateIntRange(ruleScope, "priority", rule.Priority, -100, 100);

                    if (rule.Conditions is not null)
                    {
                        for (int c = 0; c < rule.Conditions.Count; c++)
                        {
                            EncounterCondition? cond = rule.Conditions[c];
                            if (cond is null)
                            {
                                continue;
                            }

                            string condScope = $"{ruleScope}.conditions[{c}]";
                            BattleEncounterMapper.ValidateHookConditionCompatibility(condScope, rule.Hook, cond);
                            switch (cond)
                            {
                                case RoundAtLeastCondition round:
                                    TableDataValidation.ValidateIntRange(condScope, "min_round", round.MinRound, 1, 999);
                                    break;
                                case HpRatioBelowCondition hp:
                                    TableDataValidation.ValidateIntRange(condScope, "threshold_percent", hp.ThresholdPercent, 1, 99);
                                    break;
                                case AliveEnemyCountAtMostCondition alive:
                                    TableDataValidation.ValidateIntRange(condScope, "max_alive_enemies", alive.MaxAliveEnemies, 0, 16);
                                    break;
                                case WaveIndexIsCondition waveIndex:
                                    BattleEncounterMapper.ValidateWaveIndexCondition(condScope, waveIndex, row.Waves.Count);
                                    break;
                            }
                        }
                    }

                    if (rule.Actions is not null)
                    {
                        for (int a = 0; a < rule.Actions.Count; a++)
                        {
                            string actScope = $"{ruleScope}.actions[{a}]";
                            switch (rule.Actions[a])
                            {
                                case SpawnReinforcementAction spawn:
                                    TableDataValidation.ValidateIntRange(actScope, "formation_slot", spawn.FormationSlot, 0, 5);
                                    break;
                                case GrantBonusItemAction grant:
                                    TableDataValidation.ValidateIntRange(actScope, "quantity", grant.Quantity, 1, 99);
                                    break;
                                case RemoveEffectAction removeEffect:
                                    BattleEncounterMapper.ValidateRemoveEffectAction(tables, actScope, removeEffect);
                                    break;
                                case RemoveTagAction removeTag:
                                    BattleEncounterMapper.ValidateRemoveTagAction(tables, actScope, removeTag);
                                    break;
                                case SwitchAiPolicyAction switchAi:
                                    BattleEncounterMapper.ValidateSwitchAiPolicyAction(tables, actScope, switchAi);
                                    break;
                                case ForceBattleOutcomeAction forceOutcome:
                                    BattleEncounterMapper.ValidateForceBattleOutcomeAction(actScope, forceOutcome);
                                    break;
                                case ChangeBgmAction changeBgm:
                                    BattleEncounterMapper.ValidateChangeBgmAction(tables, actScope, changeBgm);
                                    break;
                                case PlayBattleScriptAction playScript:
                                    BattleEncounterMapper.ValidatePlayBattleScriptAction(actScope, playScript);
                                    break;
                            }
                        }
                    }
                }
            }

            _ = TableDataValidation.ValidateAssetPath("battle.TbEncounter", row.Id, "backdrop_path", row.BackdropPath);
        }
    }
}
