namespace Pal.Gameplay.Narrative;

/// <summary>
/// Validation scoping mode for an external reference domain.
/// </summary>
public enum NarrativeReferenceScopeMode
{
    /// <summary>References are looked up globally across the entire project catalog.</summary>
    Global = 0,

    /// <summary>References are scoped by a specific node header key (e.g. <c>scene</c> or <c>map</c>).</summary>
    ScopedByHeader = 1,
}
