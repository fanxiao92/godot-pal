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
}
