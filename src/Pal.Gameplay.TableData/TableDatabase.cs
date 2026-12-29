using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.l10n;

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
}
