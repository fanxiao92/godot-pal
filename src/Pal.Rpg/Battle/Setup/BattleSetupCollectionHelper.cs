using System.Collections.ObjectModel;

namespace Pal.Rpg.Battle.Setup;

internal static class BattleSetupCollectionHelper
{
    internal static IReadOnlyList<T> FreezeList<T>(IEnumerable<T>? source)
    {
        if (source is null)
        {
            return ReadOnlyCollection<T>.Empty;
        }

        T[] copy = source.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(copy);
    }

    internal static IReadOnlyList<T> FreezeList<T>(List<T>? list)
        => list is null || list.Count == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(list.ToArray());

    internal static IReadOnlyList<string> FreezeNonEmptyStrings(IEnumerable<string>? source)
    {
        if (source is null)
        {
            return ReadOnlyCollection<string>.Empty;
        }

        var list = new List<string>();
        foreach (string item in source)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                list.Add(item);
            }
        }

        return FreezeList(list);
    }
}
