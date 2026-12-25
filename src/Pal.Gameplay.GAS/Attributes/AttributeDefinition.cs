namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable schema-first declaration of a single gameplay attribute, including its canonical identifier,
/// finite default base value, optional static numeric bounds, optional dynamic upper-bound attribute
/// reference, and whether clamping also applies to <c>BaseValue</c>.
/// </summary>
public sealed record AttributeDefinition
{
    public AttributeDefinition(
        string attributeId,
        double defaultBaseValue = 0.0,
        double? minValue = null,
        double? maxValue = null,
        string? maxAttributeId = null,
        bool clampBaseValue = false)
    {
        if (!IsValidIdentifier(attributeId))
        {
            throw new ArgumentException(
                "Attribute id cannot be null, whitespace, or have leading/trailing whitespace.",
                nameof(attributeId));
        }

        if (!double.IsFinite(defaultBaseValue))
        {
            throw new ArgumentException(
                "Default base value must be a finite double.",
                nameof(defaultBaseValue));
        }

        if (minValue.HasValue && !double.IsFinite(minValue.Value))
        {
            throw new ArgumentException(
                "Minimum value must be a finite double when specified.",
                nameof(minValue));
        }

        if (maxValue.HasValue && !double.IsFinite(maxValue.Value))
        {
            throw new ArgumentException(
                "Maximum value must be a finite double when specified.",
                nameof(maxValue));
        }

        if (minValue.HasValue && maxValue.HasValue && minValue.Value > maxValue.Value)
        {
            throw new ArgumentException(
                $"Minimum value ({minValue.Value}) cannot be greater than maximum value ({maxValue.Value}).",
                nameof(minValue));
        }

        if (maxAttributeId is not null)
        {
            if (!IsValidIdentifier(maxAttributeId))
            {
                throw new ArgumentException(
                    "Max attribute id cannot be empty, whitespace, or have leading/trailing whitespace when specified.",
                    nameof(maxAttributeId));
            }

            if (string.Equals(maxAttributeId, attributeId, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Attribute '{attributeId}' cannot reference itself as its dynamic upper bound.",
                    nameof(maxAttributeId));
            }
        }

        AttributeId = attributeId;
        DefaultBaseValue = NormalizeZero(defaultBaseValue);
        MinValue = minValue.HasValue ? NormalizeZero(minValue.Value) : null;
        MaxValue = maxValue.HasValue ? NormalizeZero(maxValue.Value) : null;
        MaxAttributeId = maxAttributeId;
        ClampBaseValue = clampBaseValue;
    }

    public string AttributeId { get; }

    public double DefaultBaseValue { get; }

    public double? MinValue { get; }

    public double? MaxValue { get; }

    public string? MaxAttributeId { get; }

    public bool ClampBaseValue { get; }

    public AttributeDefinitionDescriptor ToDescriptor()
        => new(AttributeId, DefaultBaseValue, MinValue, MaxValue, MaxAttributeId, ClampBaseValue);

    internal static bool IsValidIdentifier(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Length == value.Trim().Length;

    internal static double NormalizeZero(double value)
        => value == 0.0 ? 0.0 : value;
}