#nullable enable
using System;
using System.Collections.Generic;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable per-target ability activation summary pairing a playground target slot with the
/// exact pure .NET <see cref="AbilityTargetExecutionResult"/>.
/// </summary>
public sealed class GasPlaygroundTargetActivationOutcome
{
    public GasPlaygroundTargetActivationOutcome(
        int targetIndex,
        string targetUnitId,
        string targetDisplayName,
        AbilityTargetExecutionResult rawResult)
    {
        ArgumentNullException.ThrowIfNull(targetUnitId);
        ArgumentNullException.ThrowIfNull(targetDisplayName);
        ArgumentNullException.ThrowIfNull(rawResult);

        TargetIndex = targetIndex;
        TargetUnitId = targetUnitId;
        TargetDisplayName = targetDisplayName;
        RawResult = rawResult;

        int rejectedByQuery = 0;
        IReadOnlyList<AbilityEffectOutcome> outcomes = rawResult.EffectOutcomes;
        for (int i = 0; i < outcomes.Count; i++)
        {
            if (outcomes[i].IsFailure &&
                outcomes[i].Result.FailureReason == GasFailureReason.ApplicationRequirementNotMet)
            {
                rejectedByQuery++;
            }
        }

        ApplicationRejectedCount = rejectedByQuery;
    }

    public int TargetIndex { get; }

    public string TargetUnitId { get; }

    public string TargetDisplayName { get; }

    public AbilityTargetExecutionResult RawResult { get; }

    public IReadOnlyList<AbilityEffectOutcome> EffectOutcomes => RawResult.EffectOutcomes;

    public int AppliedCount => RawResult.AppliedCount;

    public int FailedCount => RawResult.FailedCount;

    public int BlockedByImmunityCount => RawResult.BlockedByImmunityCount;

    public int ApplicationRejectedCount { get; }

    public bool AllSucceeded => RawResult.AllSucceeded;
}
