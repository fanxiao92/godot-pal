using System.Text.Json;
using Pal.Gameplay.TableData.Generated;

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

            try
            {
                _ = AssetPathHelper.ToGodotResPath(row.AssetPath);
            }
            catch (ArgumentException ex)
            {
                throw new TableDataLoadException(
                    $"TbCueRef['{row.Id}'].asset_path '{row.AssetPath}' is invalid: {ex.Message}",
                    ex);
            }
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

            ValidateAssetPath("gas.TbAttribute", row.Id, "icon_path", row.IconPath);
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

            ValidateAssetPath("gas.TbEffect", row.Id, "icon_path", row.IconPath);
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

            ValidateAssetPath("gas.TbAbility", row.Id, "icon_path", row.IconPath);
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

            if (row.DefaultMaxStack < 1)
            {
                throw new TableDataLoadException(
                    $"rpg.TbItemCategory['{row.Id}'].default_max_stack must be >= 1 (got {row.DefaultMaxStack}).");
            }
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

            if (row.MaxStack < 1 || row.BuyPrice < 0 || row.SellPrice < 0)
            {
                throw new TableDataLoadException(
                    $"rpg.TbItem['{row.Id}'] has out-of-range economy/stack values (max_stack={row.MaxStack}, buy_price={row.BuyPrice}, sell_price={row.SellPrice}).");
            }

            if (!string.IsNullOrEmpty(row.UseEffectId) && row.UseEffectId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"rpg.TbItem['{row.Id}'].use_effect_id '{row.UseEffectId}' does not resolve in gas.TbEffect.");
            }

            ValidateAssetPath("rpg.TbItem", row.Id, "icon_path", row.IconPath);
        }

        foreach (var row in tables.TbCharacterGrowth.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.CharacterId))
            {
                throw new TableDataLoadException("rpg.TbCharacterGrowth contains a row with an empty or whitespace character_id.");
            }

            if (row.Level < 1)
            {
                throw new TableDataLoadException(
                    $"rpg.TbCharacterGrowth['{row.CharacterId}', {row.Level}].level must be >= 1.");
            }

            if (row.ExpRequired < 0 || row.MaxHp < 1 || row.MaxMp < 0 || row.Atk < 1 || row.Def < 0 || row.Spd < 1)
            {
                throw new TableDataLoadException(
                    $"rpg.TbCharacterGrowth['{row.CharacterId}', {row.Level}] contains invalid growth stat values.");
            }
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

            if (row.BuyRatePercent < 10 || row.SellRatePercent < 10)
            {
                throw new TableDataLoadException(
                    $"rpg.TbShop['{row.Id}'] has out-of-range pricing rates (buy={row.BuyRatePercent}, sell={row.SellRatePercent}).");
            }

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

            if (row.RollCount < 1 || row.GuaranteedGold < 0)
            {
                throw new TableDataLoadException(
                    $"battle.TbLootPool['{row.Id}'] has invalid roll_count ({row.RollCount}) or guaranteed_gold ({row.GuaranteedGold}).");
            }

            if (row.Entries is null || row.Entries.Count == 0)
            {
                throw new TableDataLoadException($"battle.TbLootPool['{row.Id}'].entries must not be empty.");
            }

            foreach (var entry in row.Entries)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.ItemId) || entry.ItemId_Ref is null)
                {
                    throw new TableDataLoadException(
                        $"battle.TbLootPool['{row.Id}'].entries contains unresolved item_id '{entry?.ItemId}'.");
                }

                if (entry.Weight < 1 || entry.MinQuantity < 1 || entry.MaxQuantity < entry.MinQuantity)
                {
                    throw new TableDataLoadException(
                        $"battle.TbLootPool['{row.Id}'].entries['{entry.ItemId}'] has invalid weight/quantity bounds.");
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

            ValidateAssetPath("battle.TbEnemy", row.Id, "sprite_path", row.SpritePath);
            ValidateAssetPath("battle.TbEnemy", row.Id, "portrait_path", row.PortraitPath);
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

            ValidateAssetPath("battle.TbEncounter", row.Id, "backdrop_path", row.BackdropPath);
        }
    }

    private static void ValidateAssetPath(string tableName, string rowId, string fieldName, string? path)
    {
        try
        {
            _ = AssetPathHelper.ToGodotResPath(path ?? string.Empty);
        }
        catch (ArgumentException ex)
        {
            throw new TableDataLoadException(
                $"{tableName}['{rowId}'].{fieldName} '{path}' is invalid: {ex.Message}",
                ex);
        }
    }
}
