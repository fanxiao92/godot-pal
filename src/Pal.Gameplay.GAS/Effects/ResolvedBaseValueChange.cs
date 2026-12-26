namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable, application-time resolved <c>BaseValue</c> modification targeting a canonical
/// attribute id with a concrete finite IEEE-754 <see cref="double"/> magnitude.
/// </summary>
public readonly record struct ResolvedBaseValueChange
{
    public ResolvedBaseValueChange(
        string attributeId,
        AttributeModifierOp operation,
        double magnitude)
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

        if (!double.IsFinite(magnitude))
        {
            throw new ArgumentException(
                "Resolved base value change magnitude must be a finite double.",
                nameof(magnitude));
        }

        AttributeId = attributeId;
        Operation = operation;
        Magnitude = AttributeDefinition.NormalizeZero(magnitude);
    }

    public string AttributeId { get; }

    public AttributeModifierOp Operation { get; }

    public double Magnitude { get; }

    public bool IsValid
        => AttributeDefinition.IsValidIdentifier(AttributeId)
            && Enum.IsDefined(Operation)
            && double.IsFinite(Magnitude);
}
