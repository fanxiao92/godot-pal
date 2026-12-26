namespace Pal.Gameplay.GAS;

/// <summary>
/// Matching mode for leaf tag conditions inside a <see cref="GameplayTagQuery"/>.
/// </summary>
public enum GameplayTagMatchMode
{
    /// <summary>
    /// Matches a tag when either the tag itself or any of its descendants is active.
    /// </summary>
    Hierarchical = 0,

    /// <summary>
    /// Matches a tag only when that exact tag is active (ancestors do not satisfy child checks and vice versa).
    /// </summary>
    Exact = 1,
}