using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.l10n;
using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Gameplay.TableData;

/// <summary>Immutable, thread-safe snapshot of all loaded Luban tables with fail-closed text resolution.</summary>
public sealed class TableDatabase : ITextResolver
{
    public const string DefaultLanguage = "zh_cn";

    internal TableDatabase(Tables tables)
    {
        Tables = tables ?? throw new ArgumentNullException(nameof(tables));
    }

    public Tables Tables { get; }

    public GasCatalogSpec ToGasSpec() => GasTableMapper.ToSpec(Tables);

    public BattleEncounterCatalogSpec ToBattleEncounterCatalog() => BattleEncounterMapper.ToSpec(Tables);

    public BattleEncounterSpec ToBattleEncounterSpec(string encounterId) =>
        BattleEncounterMapper.ToEncounterSpec(Tables, encounterId);

    public CharacterGrowthSpec GetCharacterGrowth(string characterId, int level)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(level, 0);

        CharacterGrowthRow? row = Tables.TbCharacterGrowth.Get(characterId, level);
        if (row is null)
        {
            throw new KeyNotFoundException(
                $"Composite key ('{characterId}', {level}) does not exist in rpg.TbCharacterGrowth.");
        }

        return MapCharacterGrowth(row);
    }

    public bool TryGetCharacterGrowth(
        string characterId,
        int level,
        [NotNullWhen(true)] out CharacterGrowthSpec? growth)
    {
        if (string.IsNullOrWhiteSpace(characterId) || level <= 0)
        {
            growth = null;
            return false;
        }

        CharacterGrowthRow? row = Tables.TbCharacterGrowth.Get(characterId, level);
        if (row is null)
        {
            growth = null;
            return false;
        }

        growth = MapCharacterGrowth(row);
        return true;
    }

    public IReadOnlyList<CharacterGrowthSpec> GetCharacterGrowthCurve(string characterId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterId);

        var rows = new List<CharacterGrowthSpec>();
        foreach (CharacterGrowthRow row in Tables.TbCharacterGrowth.DataList)
        {
            if (string.Equals(row.CharacterId, characterId, StringComparison.Ordinal))
            {
                rows.Add(MapCharacterGrowth(row));
            }
        }

        if (rows.Count == 0)
        {
            throw new KeyNotFoundException(
                $"Character '{characterId}' has no growth curve rows in rpg.TbCharacterGrowth.");
        }

        rows.Sort(static (left, right) => left.Level.CompareTo(right.Level));
        return new ReadOnlyCollection<CharacterGrowthSpec>(rows);
    }

    public string ResolveText(string key, string lang)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(lang);

        if (!string.Equals(lang, DefaultLanguage, StringComparison.Ordinal))
        {
            throw new NotSupportedException($"Unsupported text language '{lang}'. Supported languages: '{DefaultLanguage}'.");
        }

        if (!Tables.TbText.DataMap.TryGetValue(key, out TextRow? row) || row is null)
        {
            throw new KeyNotFoundException($"Stable text key '{key}' does not exist in l10n.TbText.");
        }

        string? value = row.ZhCn;
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"Stable text key '{key}' has blank text for language '{lang}'.");
        }

        return value;
    }

    private static CharacterGrowthSpec MapCharacterGrowth(CharacterGrowthRow row) =>
        new(
            row.CharacterId,
            row.Level,
            row.ExpRequired,
            row.MaxHp,
            row.MaxMp,
            row.Atk,
            row.Def,
            row.Spd);
}
