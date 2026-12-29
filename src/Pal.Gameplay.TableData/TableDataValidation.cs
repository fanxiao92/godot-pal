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
