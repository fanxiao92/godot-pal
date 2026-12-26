namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable specification of an ongoing <see cref="AttributeModifier"/> mounted while a
/// <see cref="EffectDurationType.Duration"/> or <see cref="EffectDurationType.Infinite"/> effect is effective.
/// </summary>
public readonly record struct EffectModifierSpec
{
    public EffectModifierSpec(
        string attributeId,
        AttributeModifierOp operation,
        EffectMagnitude magnitude,
        int priority = 0)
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
                "Modifier operation must be a defined AttributeModifierOp.",
                nameof(operation));
        }

        if (!magnitude.IsValid)
        {
            throw new ArgumentException(
                "Effect modifier magnitude must be a valid EffectMagnitude.",
                nameof(magnitude));
        }

        AttributeId = attributeId;
        Operation = operation;
        Magnitude = magnitude;
        Priority = priority;
    }

    public string AttributeId { get; }

    public AttributeModifierOp Operation { get; }

    public EffectMagnitude Magnitude { get; }

    public int Priority { get; }

    public bool IsValid
        => AttributeDefinition.IsValidIdentifier(AttributeId)
            && Enum.IsDefined(Operation)
            && Magnitude.IsValid;
}
