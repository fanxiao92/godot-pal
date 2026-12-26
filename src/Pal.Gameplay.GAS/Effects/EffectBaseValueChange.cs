namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable specification of a permanent <c>BaseValue</c> modification executed by an
/// <see cref="EffectDurationType.Instant"/> effect or a periodic trigger on a sustained effect.
/// </summary>
public readonly record struct EffectBaseValueChange
{
    public EffectBaseValueChange(
        string attributeId,
        EffectMagnitude magnitude,
        AttributeModifierOp operation = AttributeModifierOp.Add)
    {
        if (!AttributeDefinition.IsValidIdentifier(attributeId))
        {
            throw new ArgumentException(
                "Attribute id cannot be null, whitespace, or have leading/trailing whitespace.",
                nameof(attributeId));
        }

        if (!Enum.IsDefined(operation))
        {
            throw new ArgumentException(
                "Base value change operation must be a defined AttributeModifierOp.",
                nameof(operation));
        }

        if (!magnitude.IsValid)
        {
            throw new ArgumentException(
                "Base value change magnitude must be a valid EffectMagnitude.",
                nameof(magnitude));
        }

        AttributeId = attributeId;
        Operation = operation;
        Magnitude = magnitude;
    }

    public string AttributeId { get; }

    public AttributeModifierOp Operation { get; }

    public EffectMagnitude Magnitude { get; }

    public bool IsValid
        => AttributeDefinition.IsValidIdentifier(AttributeId)
            && Enum.IsDefined(Operation)
            && Magnitude.IsValid;
}
