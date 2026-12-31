using System.Text.Json;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated;

namespace Pal.Gameplay.TableData.UnitTests;

/// <summary>Shared pure-.NET test helpers for loading committed or in-memory TableData snapshots.</summary>
internal static class TableDataTestFixtures
{
    public static string FindRepositoryRoot()
    {
        string? current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "GodotPal.sln")))
            {
                return current;
            }

            current = Path.GetDirectoryName(current);
        }

        throw new InvalidOperationException("Could not locate repository root containing GodotPal.sln.");
    }

    public static string CommittedJsonDirectory =>
        Path.Combine(FindRepositoryRoot(), "tabledata", "output", "json");

    public static TableDatabase LoadCommittedDatabase() =>
        TableDataLoader.LoadFromDirectory(CommittedJsonDirectory);

    public static JsonElement ParseJson(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static TableDatabase LoadInMemory(
        string? textsJson = null,
        string? tagsJson = null,
        string? cuesJson = null,
        string? attributesJson = null,
        string? attributeSetsJson = null,
        string? effectsJson = null,
        string? abilitiesJson = null,
        string? itemCategoriesJson = null,
        string? itemsJson = null,
        string? characterGrowthJson = null,
        string? equipmentsJson = null,
        string? shopsJson = null,
        string? aiPoliciesJson = null,
        string? lootPoolsJson = null,
        string? enemiesJson = null,
        string? encountersJson = null) =>
        TableDataLoader.Load(CreateTableLoader(
            textsJson,
            tagsJson,
            cuesJson,
            attributesJson,
            attributeSetsJson,
            effectsJson,
            abilitiesJson,
            itemCategoriesJson,
            itemsJson,
            characterGrowthJson,
            equipmentsJson,
            shopsJson,
            aiPoliciesJson,
            lootPoolsJson,
            enemiesJson,
            encountersJson));

    public static Tables BuildRawTables(
        string? textsJson = null,
        string? tagsJson = null,
        string? cuesJson = null,
        string? attributesJson = null,
        string? attributeSetsJson = null,
        string? effectsJson = null,
        string? abilitiesJson = null,
        string? itemCategoriesJson = null,
        string? itemsJson = null,
        string? characterGrowthJson = null,
        string? equipmentsJson = null,
        string? shopsJson = null,
        string? aiPoliciesJson = null,
        string? lootPoolsJson = null,
        string? enemiesJson = null,
        string? encountersJson = null) =>
        new(CreateTableLoader(
            textsJson,
            tagsJson,
            cuesJson,
            attributesJson,
            attributeSetsJson,
            effectsJson,
            abilitiesJson,
            itemCategoriesJson,
            itemsJson,
            characterGrowthJson,
            equipmentsJson,
            shopsJson,
            aiPoliciesJson,
            lootPoolsJson,
            enemiesJson,
            encountersJson));

    private static Func<string, JsonElement> CreateTableLoader(
        string? textsJson,
        string? tagsJson,
        string? cuesJson,
        string? attributesJson,
        string? attributeSetsJson,
        string? effectsJson,
        string? abilitiesJson,
        string? itemCategoriesJson,
        string? itemsJson,
        string? characterGrowthJson,
        string? equipmentsJson,
        string? shopsJson,
        string? aiPoliciesJson,
        string? lootPoolsJson,
        string? enemiesJson,
        string? encountersJson) =>
        tableName => tableName switch
        {
            "l10n_tbtext" => ParseJson(textsJson ?? "[]"),
            "tbgameplaytag" => ParseJson(tagsJson ?? "[]"),
            "tbcueref" => ParseJson(cuesJson ?? "[]"),
            "gas_tbattribute" => ParseJson(attributesJson ?? "[]"),
            "gas_tbattributeset" => ParseJson(attributeSetsJson ?? "[]"),
            "gas_tbeffect" => ParseJson(effectsJson ?? "[]"),
            "gas_tbability" => ParseJson(abilitiesJson ?? "[]"),
            "rpg_tbitemcategory" => ParseJson(itemCategoriesJson ?? "[]"),
            "rpg_tbitem" => ParseJson(itemsJson ?? "[]"),
            "rpg_tbcharactergrowth" => ParseJson(characterGrowthJson ?? "[]"),
            "rpg_tbequipment" => ParseJson(equipmentsJson ?? "[]"),
            "rpg_tbshop" => ParseJson(shopsJson ?? "[]"),
            "battle_tbaipolicy" => ParseJson(aiPoliciesJson ?? "[]"),
            "battle_tblootpool" => ParseJson(lootPoolsJson ?? "[]"),
            "battle_tbenemy" => ParseJson(enemiesJson ?? "[]"),
            "battle_tbencounter" => ParseJson(encountersJson ?? "[]"),
            _ => throw new TableDataLoadException($"Unexpected table request '{tableName}'."),
        };
}
