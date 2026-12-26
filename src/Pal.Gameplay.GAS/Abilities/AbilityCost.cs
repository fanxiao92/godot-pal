namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable declarative attribute cost deducted from a caster's <c>BaseValue</c> at the
/// ability commit boundary. Valid costs require a well-formed <see cref="AttributeId"/> and
/// a finite positive <see cref="Amount"/>.
/// </summary>
public readonly record struct AbilityCost
{
    public AbilityCost(string attributeId, double amount)
    {
        AttributeId = attributeId ?? string.Empty;
        Amount = double.IsFinite(amount) ? AttributeDefinition.NormalizeZero(amount) : amount;
    }

    public string AttributeId { get; }

    public double Amount { get; }

    public bool IsValid
        => AttributeDefinition.IsValidIdentifier(AttributeId)
            && double.IsFinite(Amount)
            && Amount > 0.0;
}
