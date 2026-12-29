namespace Pal.Gameplay.GAS;

/// <summary>
/// Pure-memory immutable snapshot entry capturing a direct attribute modifier grant
/// (excluding effect-derived modifiers and internal <see cref="GrantHandle"/> values).
/// </summary>
public readonly record struct DirectAttributeModifierSnapshot(
    string AttributeId,
    AttributeModifierOp Operation,
    double Magnitude,
    int Priority,
    GrantSource Source)
{
    public DirectAttributeModifierSnapshot(AttributeModifier modifier, GrantSource source)
        : this(modifier.AttributeId, modifier.Operation, modifier.Magnitude, modifier.Priority, source)
    {
    }
}
