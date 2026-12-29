namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable value-type specification of a numeric attribute modifier targeting a declared
/// attribute via <see cref="AttributeModifierOp"/> with IEEE-754 <see cref="double"/> precision
/// and optional <see cref="Priority"/> (used for <see cref="AttributeModifierOp.Override"/> tie-breaking).
/// </summary>
public readonly record struct AttributeModifier
{
    public AttributeModifier(
        string attributeId,
        AttributeModifierOp operation,
        double magnitude,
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

        if (!double.IsFinite(magnitude))
        {
            throw new ArgumentException(
                "Modifier magnitude must be a finite double.",
                nameof(magnitude));
        }

        AttributeId = attributeId;
        Operation = operation;
        Magnitude = AttributeDefinition.NormalizeZero(magnitude);
        Priority = priority;
    }

    public string AttributeId { get; }

    public AttributeModifierOp Operation { get; }

    public double Magnitude { get; }

    public int Priority { get; }

    public bool IsValid
        => AttributeDefinition.IsValidIdentifier(AttributeId)
            && Enum.IsDefined(Operation)
            && double.IsFinite(Magnitude);
}