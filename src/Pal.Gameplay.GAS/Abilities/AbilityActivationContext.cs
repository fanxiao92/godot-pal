using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable caller-provided input context for ability eligibility checks and synchronous
/// activation, explicitly supplying 0..N targets, case-insensitive numeric parameters,
/// an optional opaque game-side context object, and an optional activation <see cref="GrantSource"/>.
/// </summary>
public sealed class AbilityActivationContext
{
    private static readonly ReadOnlyDictionary<string, double> EmptyParameters =
        new(new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));

    private readonly Dictionary<string, double>? _parameterLookup;

    public AbilityActivationContext(
        IEnumerable<AbilitySystem>? targets = null,
        IEnumerable<KeyValuePair<string, double>>? parameters = null,
        object? userContext = null,
        GrantSource? activationSource = null)
    {
        if (activationSource.HasValue && !activationSource.Value.IsValid)
        {
            throw new ArgumentException(
                "Activation source must be a valid GrantSource when specified.",
                nameof(activationSource));
        }

        Targets = FreezeTargets(targets);
        _parameterLookup = FreezeParameters(parameters, out var readOnlyParameters);
        Parameters = readOnlyParameters;
        UserContext = userContext;
        ActivationSource = activationSource;
    }

    public static AbilityActivationContext Empty { get; } = new();

    public IReadOnlyList<AbilitySystem> Targets { get; }

    public IReadOnlyDictionary<string, double> Parameters { get; }

    public object? UserContext { get; }

    public GrantSource? ActivationSource { get; }

    public bool TryGetParameter(string? key, out double value)
    {
        if (_parameterLookup is null || string.IsNullOrWhiteSpace(key))
        {
            value = 0.0;
            return false;
        }

        return _parameterLookup.TryGetValue(key, out value);
    }

    private static IReadOnlyList<AbilitySystem> FreezeTargets(IEnumerable<AbilitySystem>? targets)
    {
        if (targets is null)
        {
            return ReadOnlyCollection<AbilitySystem>.Empty;
        }

        var list = new List<AbilitySystem>();
        var index = 0;
        foreach (var target in targets)
        {
            if (target is null)
            {
                throw new ArgumentException($"Target at index {index} cannot be null.", nameof(targets));
            }

            list.Add(target);
            index++;
        }

        return list.Count == 0
            ? ReadOnlyCollection<AbilitySystem>.Empty
            : Array.AsReadOnly(list.ToArray());
    }

    private static Dictionary<string, double>? FreezeParameters(
        IEnumerable<KeyValuePair<string, double>>? parameters,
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
            if (!AttributeDefinition.IsValidIdentifier(entry.Key))
            {
                throw new ArgumentException(
                    $"Parameter key at index {index} cannot be null, whitespace, or have leading/trailing whitespace.",
                    nameof(parameters));
            }

            if (!double.IsFinite(entry.Value))
            {
                throw new ArgumentException(
                    $"Parameter '{entry.Key}' value must be a finite double.",
                    nameof(parameters));
            }

            if (!lookup.TryAdd(entry.Key, AttributeDefinition.NormalizeZero(entry.Value)))
            {
                throw new ArgumentException(
                    $"Duplicate parameter key '{entry.Key}' (case-insensitive match).",
                    nameof(parameters));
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
