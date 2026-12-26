using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable read-only snapshot of a single independent live effect grant held by an
/// <see cref="EffectContainer"/> (ADR-0024). Carries its own <see cref="Handle"/>,
/// <see cref="Source"/>, canonical <see cref="EffectId"/>, lifetime state, periodic progress,
/// application-locked resolved numeric values, and effective/suppressed projection status.
/// </summary>
public sealed class ActiveEffectInstance
{
    public ActiveEffectInstance(
        GrantHandle handle,
        GrantSource source,
        string effectId,
        bool isInfinite,
        int? remainingSteps,
        int periodElapsedSteps,
        int? periodSteps,
        bool isEffective,
        IEnumerable<AttributeModifier>? resolvedModifiers = null,
        IEnumerable<ResolvedBaseValueChange>? resolvedPeriodicChanges = null)
    {
        if (!handle.IsValid)
        {
            throw new ArgumentException("ActiveEffectInstance requires a valid GrantHandle.", nameof(handle));
        }

        if (!source.IsValid)
        {
            throw new ArgumentException("ActiveEffectInstance requires a valid GrantSource.", nameof(source));
        }

        if (!AttributeDefinition.IsValidIdentifier(effectId))
        {
            throw new ArgumentException(
                "Effect id cannot be null, whitespace, or have leading/trailing whitespace.",
                nameof(effectId));
        }

        if (isInfinite && remainingSteps.HasValue)
        {
            throw new ArgumentException(
                "Infinite active effect instance cannot specify RemainingSteps.",
                nameof(remainingSteps));
        }

        if (!isInfinite && (!remainingSteps.HasValue || remainingSteps.Value <= 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(remainingSteps),
                remainingSteps,
                "Finite active effect instance must specify positive RemainingSteps.");
        }

        if (periodSteps.HasValue && periodSteps.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(periodSteps),
                periodSteps,
                "PeriodSteps must be greater than zero when specified.");
        }

        if (periodElapsedSteps < 0 || (!periodSteps.HasValue && periodElapsedSteps != 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(periodElapsedSteps),
                periodElapsedSteps,
                "PeriodElapsedSteps must be non-negative (and zero for non-periodic effects).");
        }

        if (periodSteps.HasValue && periodElapsedSteps >= periodSteps.Value)
        {
            throw new ArgumentOutOfRangeException(
                nameof(periodElapsedSteps),
                periodElapsedSteps,
                $"PeriodElapsedSteps ({periodElapsedSteps}) must be strictly less than PeriodSteps ({periodSteps.Value}).");
        }

        Handle = handle;
        Source = source;
        EffectId = effectId;
        IsInfinite = isInfinite;
        RemainingSteps = remainingSteps;
        PeriodElapsedSteps = periodElapsedSteps;
        PeriodSteps = periodSteps;
        IsEffective = isEffective;
        ResolvedModifiers = FreezeList(resolvedModifiers);
        ResolvedPeriodicChanges = FreezeList(resolvedPeriodicChanges);
    }

    public GrantHandle Handle { get; }

    public GrantSource Source { get; }

    public string EffectId { get; }

    public bool IsInfinite { get; }

    public int? RemainingSteps { get; }

    public int PeriodElapsedSteps { get; }

    public int? PeriodSteps { get; }

    public bool IsPeriodic => PeriodSteps.HasValue;

    public bool IsEffective { get; }

    public bool IsSuppressed => !IsEffective;

    public IReadOnlyList<AttributeModifier> ResolvedModifiers { get; }

    public IReadOnlyList<ResolvedBaseValueChange> ResolvedPeriodicChanges { get; }

    public override string ToString()
    {
        var duration = IsInfinite ? "Infinite" : $"Steps={RemainingSteps}";
        var state = IsEffective ? "Effective" : "Suppressed";
        return $"{EffectId}({Handle}, {Source}, {duration}, {state})";
    }

    private static IReadOnlyList<T> FreezeList<T>(IEnumerable<T>? items)
    {
        if (items is null)
        {
            return ReadOnlyCollection<T>.Empty;
        }

        var copy = items.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(copy);
    }
}
