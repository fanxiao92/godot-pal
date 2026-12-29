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
    private readonly Dictionary<string, double>? _parameterLookup;

    public EffectApplyOptions(
        IEnumerable<KeyValuePair<string, double>>? parameters = null,
        EffectDurationOverride? durationOverride = null)
    {
        DurationOverride = durationOverride;
        _parameterLookup = GasCollectionHelpers.FreezeParameters(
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
}
