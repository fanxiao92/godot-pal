namespace Pal.Gameplay.GAS;

/// <summary>
/// Application-time duration override for a non-instant effect, allowing the caller to grant
/// the same <see cref="EffectDefinition"/> either permanently (<see cref="Infinite"/>) or for
/// a specific positive discrete step count (<see cref="Steps(int)"/>).
/// </summary>
public readonly record struct EffectDurationOverride
{
    private EffectDurationOverride(EffectDurationOverrideKind kind, int? durationSteps)
    {
        Kind = kind;
        DurationSteps = durationSteps;
    }

    public static EffectDurationOverride Infinite => new(EffectDurationOverrideKind.Infinite, durationSteps: null);

    public EffectDurationOverrideKind Kind { get; }

    public int? DurationSteps { get; }

    public bool IsValid
        => Kind switch
        {
            EffectDurationOverrideKind.Infinite => !DurationSteps.HasValue,
            EffectDurationOverrideKind.FiniteSteps => DurationSteps.HasValue && DurationSteps.Value > 0,
            _ => false,
        };

    public static EffectDurationOverride Steps(int steps)
        => new(EffectDurationOverrideKind.FiniteSteps, steps);
}
