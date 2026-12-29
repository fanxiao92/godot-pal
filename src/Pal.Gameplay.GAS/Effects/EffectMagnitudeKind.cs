namespace Pal.Gameplay.GAS;

/// <summary>
/// Discriminator for how an <see cref="EffectMagnitude"/> obtains its numeric value at application time.
/// </summary>
public enum EffectMagnitudeKind
{
    /// <summary>
    /// Uses a fixed finite <see cref="double"/> constant declared on the effect definition.
    /// </summary>
    Constant = 1,

    /// <summary>
    /// Reads a caller-supplied override value by named parameter key at effect application time.
    /// </summary>
    Parameter = 2,
}
