using System.Text.Json;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>
/// Pure C# read-only TableData loader for <c>Pal.Rpg.Demo</c>.
/// Contains zero Godot scene-tree dependencies, never hardcodes machine-specific paths,
/// and redacts host filesystem paths from all surfaced load exceptions.
/// </summary>
public static class DemoTableDataLoader
{
    public const string RelativeJsonDirectory = "tabledata/output/json";

    public static string LocateExportedJsonDirectory(string startDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(startDirectory);

        string? current = Path.GetFullPath(startDirectory);
        while (!string.IsNullOrEmpty(current))
        {
            string candidate = Path.Combine(current, "tabledata", "output", "json");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "l10n_tbtext.json")))
            {
                return candidate;
            }

            current = Path.GetDirectoryName(current);
        }

        throw new DirectoryNotFoundException(
            $"Could not locate '{RelativeJsonDirectory}' by traversing ancestors of the project directory.");
    }

    public static TableDatabase LoadFromRepositoryRoot(string startDirectory)
    {
        string jsonDirectory = LocateExportedJsonDirectory(startDirectory);
        return LoadFromReadOnlyDirectory(jsonDirectory);
    }

    public static TableDatabase LoadFromReadOnlyDirectory(string jsonDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonDirectory);

        if (!Directory.Exists(jsonDirectory))
        {
            throw new TableDataLoadException(
                $"Exported table directory '{RelativeJsonDirectory}' does not exist.");
        }

        return TableDataLoader.Load(tableName =>
        {
            if (string.IsNullOrWhiteSpace(tableName) ||
                tableName.Contains('/') ||
                tableName.Contains('\\') ||
                tableName.Contains("..", StringComparison.Ordinal))
            {
                throw new TableDataLoadException($"Invalid table name '{tableName}'.");
            }

            string fileName = tableName + ".json";
            string filePath = Path.Combine(jsonDirectory, fileName);
            if (!File.Exists(filePath))
            {
                throw new TableDataLoadException($"Missing exported table JSON '{fileName}'.");
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(filePath);
                using JsonDocument document = JsonDocument.Parse(bytes);
                return document.RootElement.Clone();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                throw new TableDataLoadException($"Failed to read exported table JSON '{fileName}'.", ex);
            }
            catch (JsonException ex)
            {
                throw new TableDataLoadException($"Failed to parse exported table JSON '{fileName}'.", ex);
            }
        });
    }
}
