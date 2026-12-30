#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable aggregated result of advancing discrete logic steps via
/// <see cref="GasPlaygroundSession.AdvanceStep"/>.
/// </summary>
public sealed class GasPlaygroundStepOutcome
{
    private GasPlaygroundStepOutcome(
        bool isSuccess,
        GasPlaygroundStepScope scope,
        int requestedSteps,
        IReadOnlyList<GasPlaygroundUnitStepOutcome> unitOutcomes,
        int totalPeriodicExecutions,
        int totalExpiredEffects,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Scope = scope;
        RequestedSteps = requestedSteps;
        UnitOutcomes = unitOutcomes;
        TotalPeriodicExecutions = totalPeriodicExecutions;
        TotalExpiredEffects = totalExpiredEffects;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GasPlaygroundStepScope Scope { get; }

    public int RequestedSteps { get; }

    public IReadOnlyList<GasPlaygroundUnitStepOutcome> UnitOutcomes { get; }

    public int TotalPeriodicExecutions { get; }

    public int TotalExpiredEffects { get; }

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static GasPlaygroundStepOutcome Success(
        GasPlaygroundStepScope scope,
        int requestedSteps,
        IReadOnlyList<GasPlaygroundUnitStepOutcome> unitOutcomes)
    {
        ArgumentNullException.ThrowIfNull(unitOutcomes);

        int periodicTotal = 0;
        int expiredTotal = 0;
        for (int i = 0; i < unitOutcomes.Count; i++)
        {
            EffectStepResult result = unitOutcomes[i].Result;
            periodicTotal += result.PeriodicExecutionCount;
            expiredTotal += result.ExpiredCount;
        }

        return new GasPlaygroundStepOutcome(
            isSuccess: true,
            scope,
            requestedSteps,
            unitOutcomes.Count == 0
                ? ReadOnlyCollection<GasPlaygroundUnitStepOutcome>.Empty
                : unitOutcomes,
            periodicTotal,
            expiredTotal,
            GasFailureReason.None,
            message: null);
    }

    public static GasPlaygroundStepOutcome Failure(
        GasPlaygroundStepScope scope,
        int requestedSteps,
        GasFailureReason reason,
        string? message = null)
    {
        return new GasPlaygroundStepOutcome(
            isSuccess: false,
            scope,
            requestedSteps,
            ReadOnlyCollection<GasPlaygroundUnitStepOutcome>.Empty,
            totalPeriodicExecutions: 0,
            totalExpiredEffects: 0,
            reason,
            message);
    }
}
