namespace Pal.Gameplay.GAS;

/// <summary>
/// Kind of application-time duration override supplied for a non-instant effect.
/// </summary>
public enum EffectDurationOverrideKind
{
    None = 0,
    FiniteSteps = 1,
    Infinite = 2,
}
