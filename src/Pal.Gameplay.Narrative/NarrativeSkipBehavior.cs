namespace Pal.Gameplay.Narrative;

/// <summary>
/// Three-state skip policy controlling how a narrative command behaves while the stepper is in skip mode.
/// </summary>
public enum NarrativeSkipBehavior
{
    /// <summary>Pure presentation command automatically skipped without dispatching to the host.</summary>
    Skip = 0,

    /// <summary>Mandatory state-mutating command always dispatched normally to the host even during skip mode.</summary>
    Execute = 1,

    /// <summary>Final-state positioning or cutscene command dispatched with <c>IsSkipMode = true</c> so the host snaps directly to end state.</summary>
    SnapToFinal = 2,
}
