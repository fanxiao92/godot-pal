namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable value-type numeric specification for effect modifiers and base-value changes,
/// supporting either a fixed finite <see cref="double"/> constant or a caller-supplied named
/// parameter key resolved at application time.
/// </summary>
public readonly record struct EffectMagnitude
{
    private EffectMagnitude(
        EffectMagnitudeKind kind,
        double constantValue,
        string? parameterKey,
        double? defaultValue)
    {
        Kind = kind;
        ConstantValue = constantValue;
        ParameterKey = parameterKey;
        DefaultValue = defaultValue;
    }

    public EffectMagnitudeKind Kind { get; }

    public double ConstantValue { get; }

    public string? ParameterKey { get; }

    public double? DefaultValue { get; }

    public bool IsValid
        => Kind switch
        {
            EffectMagnitudeKind.Constant => double.IsFinite(ConstantValue) && ParameterKey is null && DefaultValue is null,
            EffectMagnitudeKind.Parameter => AttributeDefinition.IsValidIdentifier(ParameterKey)
                && (!DefaultValue.HasValue || double.IsFinite(DefaultValue.Value)),
            _ => false,
        };

    public static EffectMagnitude Constant(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException("Effect magnitude constant must be a finite double.", nameof(value));
        }

        return new EffectMagnitude(
            EffectMagnitudeKind.Constant,
            AttributeDefinition.NormalizeZero(value),
            parameterKey: null,
            defaultValue: null);
    }

    public static EffectMagnitude FromParameter(string parameterKey, double? defaultValue = null)
    {
        if (!AttributeDefinition.IsValidIdentifier(parameterKey))
        {
            throw new ArgumentException(
                "Effect magnitude parameter key cannot be null, whitespace, or have leading/trailing whitespace.",
                nameof(parameterKey));
        }

        if (defaultValue.HasValue && !double.IsFinite(defaultValue.Value))
        {
            throw new ArgumentException(
                "Effect magnitude default value must be a finite double when specified.",
                nameof(defaultValue));
        }

        return new EffectMagnitude(
            EffectMagnitudeKind.Parameter,
            constantValue: 0.0,
            parameterKey: parameterKey,
            defaultValue: defaultValue.HasValue ? AttributeDefinition.NormalizeZero(defaultValue.Value) : null);
    }
}
