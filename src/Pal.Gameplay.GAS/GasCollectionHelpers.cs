using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

internal static class GasCollectionHelpers
{
    internal static ReadOnlyDictionary<string, double> EmptyParameters { get; } =
        new(new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));

    internal static IReadOnlyList<T> FreezeList<T>(IEnumerable<T>? items)
    {
        if (items is null)
        {
            return ReadOnlyCollection<T>.Empty;
        }

        var copy = items.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(copy);
    }

    internal static Dictionary<string, double>? FreezeParameters(
        IEnumerable<KeyValuePair<string, double>>? parameters,
        out ReadOnlyDictionary<string, double> readOnlyParameters,
        out GasFailureReason errorReason,
        out string? errorMessage)
    {
        errorReason = GasFailureReason.None;
        errorMessage = null;

        if (parameters is null)
        {
            readOnlyParameters = EmptyParameters;
            return null;
        }

        var lookup = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var entry in parameters)
        {
            if (!GasValueGuards.IsValidIdentifier(entry.Key))
            {
                if (errorReason == GasFailureReason.None)
                {
                    errorReason = GasFailureReason.InvalidValue;
                    errorMessage = $"Effect parameter key at index {index} cannot be null, whitespace, or padded.";
                }

                index++;
                continue;
            }

            if (!double.IsFinite(entry.Value))
            {
                if (errorReason == GasFailureReason.None)
                {
                    errorReason = GasFailureReason.InvalidValue;
                    errorMessage = $"Effect parameter '{entry.Key}' value must be a finite double.";
                }

                index++;
                continue;
            }

            if (!lookup.TryAdd(entry.Key, GasValueGuards.NormalizeZero(entry.Value)))
            {
                if (errorReason == GasFailureReason.None)
                {
                    errorReason = GasFailureReason.InvalidValue;
                    errorMessage = $"Duplicate effect parameter key '{entry.Key}' (case-insensitive match).";
                }
            }

            index++;
        }

        if (lookup.Count == 0)
        {
            readOnlyParameters = EmptyParameters;
            return null;
        }

        readOnlyParameters = new ReadOnlyDictionary<string, double>(lookup);
        return lookup;
    }

    internal static Dictionary<string, double>? FreezeParametersOrThrow(
        IEnumerable<KeyValuePair<string, double>>? parameters,
        string paramName,
        out ReadOnlyDictionary<string, double> readOnlyParameters)
    {
        if (parameters is null)
        {
            readOnlyParameters = EmptyParameters;
            return null;
        }

        var lookup = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var entry in parameters)
        {
            if (!GasValueGuards.IsValidIdentifier(entry.Key))
            {
                throw new ArgumentException(
                    $"Parameter key at index {index} cannot be null, whitespace, or have leading/trailing whitespace.",
                    paramName);
            }

            if (!double.IsFinite(entry.Value))
            {
                throw new ArgumentException(
                    $"Parameter '{entry.Key}' value must be a finite double.",
                    paramName);
            }

            if (!lookup.TryAdd(entry.Key, GasValueGuards.NormalizeZero(entry.Value)))
            {
                throw new ArgumentException(
                    $"Duplicate parameter key '{entry.Key}' (case-insensitive match).",
                    paramName);
            }

            index++;
        }

        if (lookup.Count == 0)
        {
            readOnlyParameters = EmptyParameters;
            return null;
        }

        readOnlyParameters = new ReadOnlyDictionary<string, double>(lookup);
        return lookup;
    }
}
