using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable caller-provided application overrides for <see cref="EffectContainer.ApplyEffect"/>,
/// supplying optional case-insensitive named numeric parameters and an optional non-instant
/// <see cref="EffectDurationOverride"/>. Invalid parameter entries or duration overrides are
/// captured without throwing so <see cref="EffectContainer.ApplyEffect"/> can reject them cleanly
/// with an explicit <see cref="GasFailureReason"/> and zero side effects.
/// </summary>
public sealed class EffectApplyOptions
{
    private static readonly ReadOnlyDictionary<string, double> EmptyParameters =
        new(new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));

    private readonly Dictionary<string, double>? _parameterLookup;

    public EffectApplyOptions(
        IEnumerable<KeyValuePair<string, double>>? parameters = null,
        EffectDurationOverride? durationOverride = null)
    {
        DurationOverride = durationOverride;
        _parameterLookup = FreezeParameters(
            parameters,
            out var readOnlyParameters,
            out var parameterError,
            out var parameterErrorMessage);
        Parameters = readOnlyParameters;
        ParameterValidationError = parameterError;
        ParameterValidationMessage = parameterErrorMessage;
    }

    public static EffectApplyOptions Empty { get; } = new();

    public IReadOnlyDictionary<string, double> Parameters { get; }

    public EffectDurationOverride? DurationOverride { get; }

    public bool IsValid
        => ParameterValidationError == GasFailureReason.None
            && (!DurationOverride.HasValue || DurationOverride.Value.IsValid);

    internal GasFailureReason ParameterValidationError { get; }

    internal string? ParameterValidationMessage { get; }

    public static EffectApplyOptions WithParameters(IEnumerable<KeyValuePair<string, double>> parameters)
        => new(parameters: parameters);

    public static EffectApplyOptions WithDuration(EffectDurationOverride durationOverride)
        => new(durationOverride: durationOverride);

    public bool TryGetParameter(string? key, out double value)
    {
        if (_parameterLookup is null || string.IsNullOrWhiteSpace(key))
        {
            value = 0.0;
            return false;
        }

        return _parameterLookup.TryGetValue(key, out value);
    }

    private static Dictionary<string, double>? FreezeParameters(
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
            if (!AttributeDefinition.IsValidIdentifier(entry.Key))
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

            if (!lookup.TryAdd(entry.Key, AttributeDefinition.NormalizeZero(entry.Value)))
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
}
