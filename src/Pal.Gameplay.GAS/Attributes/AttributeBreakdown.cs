using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable calculation breakdown of a single attribute inside an <see cref="AttributeSet"/>,
/// exposing base value, modifier aggregation components, winning override (if any), pre-clamp raw
/// value, final clamped current value, and active modifiers with provenance in deterministic handle order.
/// </summary>
public sealed class AttributeBreakdown
{
    internal AttributeBreakdown(
        string attributeId,
        double baseValue,
        double addSum,
        double multiplySum,
        ActiveAttributeModifier? winningOverride,
        double rawValue,
        double currentValue,
        ActiveAttributeModifier[] modifiers)
    {
        AttributeId = attributeId;
        BaseValue = baseValue;
        AddSum = addSum;
        MultiplySum = multiplySum;
        WinningOverride = winningOverride;
        RawValue = rawValue;
        CurrentValue = currentValue;
        Modifiers = modifiers.Length == 0
            ? ReadOnlyCollection<ActiveAttributeModifier>.Empty
            : Array.AsReadOnly(modifiers);
    }

    public string AttributeId { get; }

    public double BaseValue { get; }

    public double AddSum { get; }

    public double MultiplySum { get; }

    public ActiveAttributeModifier? WinningOverride { get; }

    public bool HasOverride => WinningOverride.HasValue;

    public double RawValue { get; }

    public double CurrentValue { get; }

    public IReadOnlyList<ActiveAttributeModifier> Modifiers { get; }
}