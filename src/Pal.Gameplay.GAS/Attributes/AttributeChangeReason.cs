namespace Pal.Gameplay.GAS;

/// <summary>
/// Categorizes the trigger that caused an <see cref="AttributeChangedEvent"/> to be emitted.
/// </summary>
public enum AttributeChangeReason
{
    BaseValueChanged = 0,
    ModifierAdded = 1,
    ModifierRevoked = 2,
    SourceRevoked = 3,
    DynamicBoundChanged = 4,
    BatchCommitted = 5,
}