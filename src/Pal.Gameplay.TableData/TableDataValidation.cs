using Pal.Gameplay.TableData.Generated.battle;
using Pal.Gameplay.TableData.Generated.gas;
using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Gameplay.TableData;

/// <summary>
/// Shared fail-closed validation helpers enforcing schema constraints (asset paths, ranges,
/// enums, and bitmask flags) consistently across direct JSON loads and domain mappers.
/// </summary>
internal static class TableDataValidation
{
    private const AbilityFlags ValidAbilityFlagsMask =
        AbilityFlags.RequiresTarget
        | AbilityFlags.TargetsSelf
        | AbilityFlags.CanCastInCombat
        | AbilityFlags.CanCastOutOfCombat;

    private const ItemFlags ValidItemFlagsMask =
        ItemFlags.Consumable
        | ItemFlags.Tradeable
        | ItemFlags.QuestItem
        | ItemFlags.BattleUsable;

    public static string ValidateAssetPath(string tableName, string rowId, string fieldName, string? relativePath)
    {
        try
        {
            return AssetPathHelper.ToGodotResPath(relativePath ?? string.Empty);
        }
        catch (ArgumentException ex)
        {
            throw new TableDataLoadException(
                $"{tableName}['{rowId}'].{fieldName} '{relativePath}' is invalid: {ex.Message}",
                ex);
        }
    }

    public static void ValidateIntRange(string scope, string fieldName, int value, int min, int max)
    {
        if (value < min || value > max)
        {
            throw new TableDataLoadException(
                $"{scope}.{fieldName} must be in [{min}, {max}] (got {value}).");
        }
    }

    public static void ValidateNullableIntRange(string scope, string fieldName, int? value, int min, int max)
    {
        if (value.HasValue)
        {
            ValidateIntRange(scope, fieldName, value.Value, min, max);
        }
    }

    public static void ValidateDoubleRange(string scope, string fieldName, double value, double min, double max)
    {
        if (!double.IsFinite(value) || value < min || value > max)
        {
            throw new TableDataLoadException(
                $"{scope}.{fieldName} must be a finite number in [{min}, {max}] (got {value}).");
        }
    }

    public static void ValidateNullableDoubleRange(string scope, string fieldName, double? value, double min, double max)
    {
        if (value.HasValue)
        {
            ValidateDoubleRange(scope, fieldName, value.Value, min, max);
        }
    }

    public static void ValidateAttributeBounds(string scope, AttributeRow row)
    {
        ValidateDoubleRange(scope, "default_base_value", row.DefaultBaseValue, 0.0, 999999.0);
        ValidateNullableDoubleRange(scope, "min_value", row.MinValue, 0.0, 999999.0);
        ValidateNullableDoubleRange(scope, "max_value", row.MaxValue, 0.0, 999999.0);

        if (BattleAttributeIds.IsResistanceAttribute(row.Id))
        {
            ValidateDoubleRange(
                scope,
                "default_base_value",
                row.DefaultBaseValue,
                BattleAttributeIds.MinResistanceValue,
                BattleAttributeIds.MaxResistanceValue);

            if (!row.MinValue.HasValue)
            {
                throw new TableDataLoadException(
                    $"{scope}.min_value must be specified in [{BattleAttributeIds.MinResistanceValue}, {BattleAttributeIds.MaxResistanceValue}] for resistance attribute '{row.Id}'.");
            }

            if (!row.MaxValue.HasValue)
            {
                throw new TableDataLoadException(
                    $"{scope}.max_value must be specified in [{BattleAttributeIds.MinResistanceValue}, {BattleAttributeIds.MaxResistanceValue}] for resistance attribute '{row.Id}'.");
            }

            ValidateDoubleRange(
                scope,
                "min_value",
                row.MinValue.Value,
                BattleAttributeIds.MinResistanceValue,
                BattleAttributeIds.MaxResistanceValue);
            ValidateDoubleRange(
                scope,
                "max_value",
                row.MaxValue.Value,
                BattleAttributeIds.MinResistanceValue,
                BattleAttributeIds.MaxResistanceValue);
        }

        if (row.MinValue.HasValue && row.MaxValue.HasValue && row.MinValue.Value > row.MaxValue.Value)
        {
            throw new TableDataLoadException(
                $"{scope}.min_value ({row.MinValue.Value}) must not exceed max_value ({row.MaxValue.Value}).");
        }

        if (row.MinValue.HasValue && row.DefaultBaseValue < row.MinValue.Value)
        {
            throw new TableDataLoadException(
                $"{scope}.default_base_value ({row.DefaultBaseValue}) must not be less than min_value ({row.MinValue.Value}).");
        }

        if (row.MaxValue.HasValue && row.DefaultBaseValue > row.MaxValue.Value)
        {
            throw new TableDataLoadException(
                $"{scope}.default_base_value ({row.DefaultBaseValue}) must not exceed max_value ({row.MaxValue.Value}).");
        }
    }

    public static void ValidateEnemyNumericRanges(string scope, EnemyRow row)
    {
        ValidateIntRange(scope, "level", row.Level, 1, 99);
        ValidateIntRange(scope, "max_hp", row.MaxHp, 1, 999999);
        ValidateIntRange(scope, "max_mp", row.MaxMp, 0, 99999);
        ValidateIntRange(scope, "atk", row.Atk, 1, 9999);
        ValidateNullableIntRange(scope, "mag", row.Mag, 0, 9999);
        ValidateIntRange(scope, "def", row.Def, 0, 9999);
        ValidateIntRange(scope, "spd", row.Spd, 1, 999);
        ValidateNullableIntRange(scope, "flee", row.Flee, 0, 999);
        ValidateNullableIntRange(scope, "res_wind", row.ResWind, BattleAttributeIds.MinResistanceValue, BattleAttributeIds.MaxResistanceValue);
        ValidateNullableIntRange(scope, "res_thunder", row.ResThunder, BattleAttributeIds.MinResistanceValue, BattleAttributeIds.MaxResistanceValue);
        ValidateNullableIntRange(scope, "res_water", row.ResWater, BattleAttributeIds.MinResistanceValue, BattleAttributeIds.MaxResistanceValue);
        ValidateNullableIntRange(scope, "res_fire", row.ResFire, BattleAttributeIds.MinResistanceValue, BattleAttributeIds.MaxResistanceValue);
        ValidateNullableIntRange(scope, "res_earth", row.ResEarth, BattleAttributeIds.MinResistanceValue, BattleAttributeIds.MaxResistanceValue);
        ValidateNullableIntRange(scope, "res_poison", row.ResPoison, BattleAttributeIds.MinResistanceValue, BattleAttributeIds.MaxResistanceValue);
        ValidateIntRange(scope, "exp_reward", row.ExpReward, 0, 999999);
        ValidateIntRange(scope, "gold_reward", row.GoldReward, 0, 999999);
    }

    public static void ValidateAbilityFlags(string tableName, string rowId, AbilityFlags flags)
    {
        if ((flags & ~ValidAbilityFlagsMask) != 0)
        {
            throw new TableDataLoadException(
                $"{tableName}['{rowId}'].flags contains undefined AbilityFlags bits (value={(int)flags}).");
        }
    }

    public static void ValidateItemRarity(string tableName, string rowId, ItemRarity rarity)
    {
        if (!Enum.IsDefined(rarity))
        {
            throw new TableDataLoadException(
                $"{tableName}['{rowId}'].rarity has undefined ItemRarity value '{(int)rarity}'.");
        }
    }

    public static void ValidateItemFlags(string tableName, string rowId, ItemFlags flags)
    {
        if ((flags & ~ValidItemFlagsMask) != 0)
        {
            throw new TableDataLoadException(
                $"{tableName}['{rowId}'].flags contains undefined ItemFlags bits (value={(int)flags}).");
        }
    }
}
