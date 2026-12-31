namespace Pal.Gameplay.Narrative;

/// <summary>
/// Explicitly injected runtime policy governing how <see cref="NarrativeStepper"/> handles missing or invalid
/// runtime-resolved dynamic bindings in command or query arguments (without conditional compilation macros).
/// </summary>
public enum NarrativeDynamicBindingFailurePolicy
{
    /// <summary>
    /// Immediately transition to <see cref="NarrativeStepKind.Faulted"/> with a structured diagnostic carrying
    /// exact source coordinates and the failed binding name.
    /// </summary>
    FailLoud = 0,

    /// <summary>
    /// Record a structured diagnostic in <see cref="NarrativeStepper.Diagnostics"/>; safely skip pure-presentation
    /// (<see cref="NarrativeSkipBehavior.Skip"/>) commands and continue stepping, or gracefully transition to
    /// <see cref="NarrativeStepKind.Aborted"/> for critical commands (<see cref="NarrativeSkipBehavior.Execute"/>,
    /// <see cref="NarrativeSkipBehavior.SnapToFinal"/>, or <c>StopsSkip</c>) and query evaluations.
    /// </summary>
    SafeFallback = 1,
}
