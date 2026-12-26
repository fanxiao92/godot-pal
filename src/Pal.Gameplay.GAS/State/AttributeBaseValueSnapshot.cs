namespace Pal.Gameplay.GAS;

/// <summary>
/// Pure-memory immutable snapshot entry capturing a single attribute's non-derivable
/// <see cref="BaseValue"/> (strictly excluding derived <c>CurrentValue</c>).
/// </summary>
public readonly record struct AttributeBaseValueSnapshot(string AttributeId, double BaseValue);
