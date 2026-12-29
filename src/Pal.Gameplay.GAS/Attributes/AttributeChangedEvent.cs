namespace Pal.Gameplay.GAS;

/// <summary>
/// Change notification emitted by <see cref="AttributeSet"/> when an attribute's base value,
/// current value, or both change after recalculation and clamping.
/// </summary>
public readonly record struct AttributeChangedEvent(
    string AttributeId,
    double OldBaseValue,
    double NewBaseValue,
    double OldCurrentValue,
    double NewCurrentValue,
    GrantSource? TriggerSource,
    AttributeChangeReason Reason)
{
    public bool BaseValueChanged => OldBaseValue != NewBaseValue;

    public bool CurrentValueChanged => OldCurrentValue != NewCurrentValue;
}