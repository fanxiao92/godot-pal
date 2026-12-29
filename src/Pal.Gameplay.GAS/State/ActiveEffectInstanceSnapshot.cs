namespace Pal.Gameplay.GAS;

/// <summary>
/// Pure-memory immutable snapshot entry capturing a single alive ongoing effect instance
/// without internal <see cref="GrantHandle"/> values or derivable effective-stack status
/// (ADR-0024). Validation of semantic invariants is performed upfront by
/// <see cref="AbilitySystem.RestoreState"/>.
/// </summary>
public sealed class ActiveEffectInstanceSnapshot
{
    public ActiveEffectInstanceSnapshot(
        GrantSource source,
        string effectId,
        bool isInfinite,
        int? remainingSteps,
        int periodElapsedSteps,
        IEnumerable<AttributeModifier>? resolvedModifiers = null,
        IEnumerable<ResolvedBaseValueChange>? resolvedPeriodicChanges = null)
    {
        Source = source;
        EffectId = effectId;
        IsInfinite = isInfinite;
        RemainingSteps = remainingSteps;
        PeriodElapsedSteps = periodElapsedSteps;
        ResolvedModifiers = GasCollectionHelpers.FreezeList(resolvedModifiers);
        ResolvedPeriodicChanges = GasCollectionHelpers.FreezeList(resolvedPeriodicChanges);
    }

    public GrantSource Source { get; }

    public string EffectId { get; }

    public bool IsInfinite { get; }

    public int? RemainingSteps { get; }

    public int PeriodElapsedSteps { get; }

    public IReadOnlyList<AttributeModifier> ResolvedModifiers { get; }

    public IReadOnlyList<ResolvedBaseValueChange> ResolvedPeriodicChanges { get; }

    public override string ToString()
    {
        var duration = IsInfinite ? "Infinite" : $"Steps={RemainingSteps}";
        return $"{EffectId}({Source}, {duration}, PeriodElapsed={PeriodElapsedSteps})";
    }
}
