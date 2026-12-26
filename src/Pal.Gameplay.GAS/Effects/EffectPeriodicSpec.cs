using System.Collections.ObjectModel;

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
        Changes = FreezeList(changes);
        ExecutePeriodicOnApplication = executePeriodicOnApplication;
    }

    public int PeriodSteps { get; }

    public IReadOnlyList<EffectBaseValueChange> Changes { get; }

    public bool ExecutePeriodicOnApplication { get; }

    private static IReadOnlyList<EffectBaseValueChange> FreezeList(IEnumerable<EffectBaseValueChange>? items)
    {
        if (items is null)
        {
            return ReadOnlyCollection<EffectBaseValueChange>.Empty;
        }

        var copy = items.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<EffectBaseValueChange>.Empty
            : Array.AsReadOnly(copy);
    }
}
