namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable value-type context passed to <see cref="IAttributeClampPolicy"/> during pure numeric clamping.
/// </summary>
public readonly record struct AttributeClampContext(
    AttributeDefinition Definition,
    AttributeClampTarget Target,
    double RawValue,
    double ClampedValue,
    double BaseValue,
    IReadOnlyAttributeSet Attributes);