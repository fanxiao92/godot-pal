using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable options controlling <see cref="AbilitySystem.ExportState"/>, enabling uniform
/// exclusion of grants whose <see cref="GrantSource.Category"/> belongs to an external single
/// source of truth (such as <c>"Equipment"</c>). Category exclusion trims configured names and
/// matches using <see cref="StringComparison.OrdinalIgnoreCase"/> for ergonomics at export
/// boundaries, whereas container provenance queries (<c>Get*ByCategory</c>) match canonical
/// <see cref="GrantSource.Category"/> values with <see cref="StringComparison.Ordinal"/>.
/// </summary>
public sealed class GasStateExportOptions
{
    private readonly HashSet<string>? _excludedCategories;

    public static GasStateExportOptions Default { get; } = new();

    public GasStateExportOptions(IEnumerable<string>? excludedSourceCategories = null)
    {
        if (excludedSourceCategories is null)
        {
            ExcludedSourceCategories = ReadOnlyCollection<string>.Empty;
            _excludedCategories = null;
            return;
        }

        var list = new List<string>();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var category in excludedSourceCategories)
        {
            if (string.IsNullOrWhiteSpace(category))
            {
                throw new ArgumentException(
                    $"Excluded source category at index {index} cannot be null or whitespace.",
                    nameof(excludedSourceCategories));
            }

            var trimmed = category.Trim();
            if (set.Add(trimmed))
            {
                list.Add(trimmed);
            }

            index++;
        }

        if (list.Count == 0)
        {
            ExcludedSourceCategories = ReadOnlyCollection<string>.Empty;
            _excludedCategories = null;
            return;
        }

        ExcludedSourceCategories = Array.AsReadOnly(list.ToArray());
        _excludedCategories = set;
    }

    public IReadOnlyList<string> ExcludedSourceCategories { get; }

    public bool IsCategoryExcluded(string? category)
        => _excludedCategories is not null
            && !string.IsNullOrWhiteSpace(category)
            && _excludedCategories.Contains(category.Trim());
}
