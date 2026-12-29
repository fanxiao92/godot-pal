namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable periodic execution configuration attached to a <see cref="EffectDurationType.Duration"/>
/// or <see cref="EffectDurationType.Infinite"/> effect definition.
/// </summary>
public sealed class EffectPeriodicSpec
{
    public EffectPeriodicSpec(
        int periodSteps,
        IEnumerable<EffectBaseValueChange>? changes,
        bool executePeriodicOnApplication = false)
    {
        PeriodSteps = periodSteps;
        Changes = GasCollectionHelpers.FreezeList(changes);
        ExecutePeriodicOnApplication = executePeriodicOnApplication;
    }

    public int PeriodSteps { get; }

    public IReadOnlyList<EffectBaseValueChange> Changes { get; }

    public bool ExecutePeriodicOnApplication { get; }
}
