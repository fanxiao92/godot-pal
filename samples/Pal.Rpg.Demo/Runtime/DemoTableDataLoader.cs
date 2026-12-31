using System.Globalization;
using System.Text;
using System.Text.Json;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>
/// Pure C# read-only TableData loader and summary formatter for <c>Pal.Rpg.Demo</c>.
/// Contains zero Godot scene-tree dependencies and never hardcodes machine-specific paths.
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

        return TableDataLoader.Load(tableName =>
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
                throw new TableDataLoadException($"Missing exported table JSON '{tableName}.json'.");
            }

            byte[] bytes = File.ReadAllBytes(filePath);
            using JsonDocument document = JsonDocument.Parse(bytes);
            return document.RootElement.Clone();
        });
    }

    public static TableDatabase Load(Func<string, JsonElement> tableLoader) =>
        TableDataLoader.Load(tableLoader);
}

/// <summary>Structured read-only summary of loaded TableData for UI presentation.</summary>
public sealed record DemoCatalogSummary(
    string TitleText,
    string StatusText,
    string CharactersSectionTitle,
    string CharactersSummaryText,
    string EquipmentsSectionTitle,
    string EquipmentsSummaryText);

/// <summary>Formats loaded <see cref="TableDatabase"/> progression and equipment catalogs via <c>l10n.TbText</c>.</summary>
public static class DemoCatalogSummaryBuilder
{
    public static DemoCatalogSummary Build(TableDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);

        CharacterProgressionCatalogSpec progressionCatalog = database.ToCharacterProgressionCatalog();
        EquipmentCatalogSpec equipmentCatalog = database.ToEquipmentCatalog();
        GasCatalogSpec gasSpec = database.ToGasSpec();

        string lang = TableDatabase.DefaultLanguage;
        string noneText = database.ResolveText("demo.label.none", lang);
        string universalText = database.ResolveText("demo.label.universal", lang);

        var charactersSb = new StringBuilder();
        foreach (string characterId in progressionCatalog.CharacterIds)
        {
            CharacterProgressionProfileSpec profile = progressionCatalog.GetProfile(characterId);
            string displayName = database.ResolveText(profile.NameKey, lang);
            charactersSb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{displayName} [{profile.CharacterId}] (Lv 1..{profile.MaxLevel})"));

            foreach (CharacterGrowthSpec row in profile.Levels)
            {
                string unlocks = row.UnlockAbilityIds.Count == 0
                    ? noneText
                    : string.Join(", ", row.UnlockAbilityIds.Select(id => ResolveAbilityName(database, gasSpec, id, lang)));

                charactersSb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  Lv.{row.Level} | NextExp={row.ExpToNext} | HP={row.MaxHp} MP={row.MaxMp} ATK={row.Attack} MAG={row.MagicPower} DEF={row.Defense} DEX={row.Dexterity} FLEE={row.FleeRate} | +[{unlocks}]"));
            }

            charactersSb.AppendLine();
        }

        var equipmentsSb = new StringBuilder();
        foreach (EquipSlot slot in Enum.GetValues<EquipSlot>())
        {
            string slotName = database.ResolveText(EquipmentSlotCategoryMap.GetSlotDisplayNameKey(slot), lang);
            IReadOnlyList<EquipmentSpec> itemsInSlot = equipmentCatalog.GetEquipmentsBySlot(slot);
            equipmentsSb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"[{slotName} / {slot}] ({itemsInSlot.Count})"));

            foreach (EquipmentSpec equip in itemsInSlot)
            {
                string itemName = database.ResolveText(equip.Item.NameKey, lang);
                string effects = equip.EffectIds.Count == 0
                    ? noneText
                    : string.Join(", ", equip.EffectIds.Select(id => ResolveEffectName(database, gasSpec, id, lang)));
                string abilities = equip.AbilityIds.Count == 0
                    ? noneText
                    : string.Join(", ", equip.AbilityIds.Select(id => ResolveAbilityName(database, gasSpec, id, lang)));
                string allowedChars = equip.AllowedCharacterIds.Count == 0
                    ? universalText
                    : string.Join(", ", equip.AllowedCharacterIds.Select(id =>
                        progressionCatalog.TryGetProfile(id, out CharacterProgressionProfileSpec? p)
                            ? database.ResolveText(p.NameKey, lang)
                            : id));

                equipmentsSb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  - {itemName} [{equip.ItemId}] | MinLv={equip.MinLevel} | MaxStack={equip.Item.MaxStack} | Role={allowedChars}"));
                equipmentsSb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"    Effects(Infinite): {effects} | Abilities: {abilities}"));
            }

            equipmentsSb.AppendLine();
        }

        string statusBase = database.ResolveText("demo.status.loaded", lang);
        string statusText = string.Create(
            CultureInfo.InvariantCulture,
            $"{statusBase} — Characters: {progressionCatalog.CharacterIds.Count}, Equipments: {equipmentCatalog.OrderedEquipments.Count}, Effects: {gasSpec.Registry.EffectCount}, Abilities: {gasSpec.Registry.AbilityCount}");

        return new DemoCatalogSummary(
            TitleText: database.ResolveText("demo.title", lang),
            StatusText: statusText,
            CharactersSectionTitle: database.ResolveText("demo.section.characters", lang),
            CharactersSummaryText: charactersSb.ToString().TrimEnd(),
            EquipmentsSectionTitle: database.ResolveText("demo.section.equipments", lang),
            EquipmentsSummaryText: equipmentsSb.ToString().TrimEnd());
    }

    private static string ResolveAbilityName(TableDatabase db, GasCatalogSpec gas, string abilityId, string lang) =>
        gas.AbilityMetadata.TryGetValue(abilityId, out GasAbilityMetadata? meta)
            ? db.ResolveText(meta.NameKey, lang)
            : abilityId;

    private static string ResolveEffectName(TableDatabase db, GasCatalogSpec gas, string effectId, string lang) =>
        gas.EffectMetadata.TryGetValue(effectId, out GasEffectMetadata? meta)
            ? db.ResolveText(meta.NameKey, lang)
            : effectId;
}
