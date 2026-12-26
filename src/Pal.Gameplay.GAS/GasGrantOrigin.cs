namespace Pal.Gameplay.GAS;

/// <summary>
/// Internal ownership classification separating caller-issued direct grants from grants
/// managed by a higher-level container (such as <see cref="EffectContainer"/>).
/// </summary>
internal enum GasGrantOrigin
{
    Direct = 0,
    Derived = 1,
}
