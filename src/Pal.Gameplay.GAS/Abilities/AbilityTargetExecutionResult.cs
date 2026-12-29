using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable per-target execution summary recording the outcome of every declarative
/// <see cref="AbilityDefinition.TargetEffects"/> application against one target from
/// <see cref="AbilityActivationContext.Targets"/>.
/// </summary>
public sealed class AbilityTargetExecutionResult
{
    public AbilityTargetExecutionResult(
        int targetIndex,
        AbilitySystem target,
        IEnumerable<AbilityEffectOutcome>? effectOutcomes)
    {
        if (targetIndex < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetIndex),
                targetIndex,
                "Target index cannot be negative.");
        }

        ArgumentNullException.ThrowIfNull(target);

        var copy = effectOutcomes is null ? [] : effectOutcomes.ToArray();
        var applied = 0;
        var failed = 0;
        var blockedByImmunity = 0;
        for (var i = 0; i < copy.Length; i++)
        {
            if (copy[i].IsSuccess)
            {
                applied++;
            }
            else
            {
                failed++;
                if (copy[i].Result.FailureReason == GasFailureReason.BlockedByImmunity)
                {
                    blockedByImmunity++;
                }
            }
        }

        TargetIndex = targetIndex;
        Target = target;
        EffectOutcomes = copy.Length == 0
            ? ReadOnlyCollection<AbilityEffectOutcome>.Empty
            : Array.AsReadOnly(copy);
        AppliedCount = applied;
        FailedCount = failed;
        BlockedByImmunityCount = blockedByImmunity;
    }

    public int TargetIndex { get; }

    public AbilitySystem Target { get; }

    public IReadOnlyList<AbilityEffectOutcome> EffectOutcomes { get; }

    public int AppliedCount { get; }

    public int FailedCount { get; }

    public int BlockedByImmunityCount { get; }

    public bool AllSucceeded => FailedCount == 0;
}
