namespace Pal.Gameplay.GAS;

/// <summary>
/// Lifetime category of a gameplay effect specification.
/// </summary>
public enum EffectDurationType
{
    /// <summary>
    /// Immediately modifies target attribute base values and/or dispels effects without creating an active instance.
    /// </summary>
    Instant = 0,

    /// <summary>
    /// Creates an active effect instance that lasts for a finite number of discrete logic steps.
    /// </summary>
    Duration = 1,

    /// <summary>
    /// Creates an active effect instance that persists until explicitly revoked or dispelled.
    /// </summary>
    Infinite = 2,
}
