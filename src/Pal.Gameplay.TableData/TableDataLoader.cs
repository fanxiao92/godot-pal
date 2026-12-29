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
