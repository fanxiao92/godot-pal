namespace Pal.Gameplay.GAS;

/// <summary>
/// Read-only projection of an <see cref="AttributeSet"/> exposed to pure host extension policies
/// such as <see cref="IAttributeClampPolicy"/> without allowing state mutations.
/// </summary>
public interface IReadOnlyAttributeSet
{
    AttributeSetDefinition Definition { get; }

    bool Contains(string attributeId);

    bool TryGetBaseValue(string attributeId, out double value);

    bool TryGetCurrentValue(string attributeId, out double value);
}