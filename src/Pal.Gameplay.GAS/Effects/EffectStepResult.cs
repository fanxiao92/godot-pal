using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable outcome of advancing discrete logic steps via <see cref="EffectContainer.AdvanceStep"/>.
/// </summary>
public sealed class EffectStepResult
{
    private EffectStepResult(
        bool isSuccess,
        int stepsAdvanced,
        int periodicExecutionCount,
        IReadOnlyList<ActiveEffectInstance> expiredEffects,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        StepsAdvanced = stepsAdvanced;
        PeriodicExecutionCount = periodicExecutionCount;
        ExpiredEffects = expiredEffects;
        FailureReason = failureReason;
        Message = message;
    }

    public static EffectStepResult Empty { get; } = new(
        isSuccess: true,
        stepsAdvanced: 0,
        periodicExecutionCount: 0,
        ReadOnlyCollection<ActiveEffectInstance>.Empty,
        GasFailureReason.None,
        message: null);

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public int StepsAdvanced { get; }

    public int PeriodicExecutionCount { get; }

    public IReadOnlyList<ActiveEffectInstance> ExpiredEffects { get; }

    public int ExpiredCount => ExpiredEffects.Count;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static EffectStepResult Success(
        int stepsAdvanced,
        int periodicExecutionCount,
        IEnumerable<ActiveEffectInstance> expiredEffects)
    {
        if (stepsAdvanced < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stepsAdvanced),
                stepsAdvanced,
                "StepsAdvanced cannot be negative.");
        }

        if (periodicExecutionCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(periodicExecutionCount),
                periodicExecutionCount,
                "PeriodicExecutionCount cannot be negative.");
        }

        ArgumentNullException.ThrowIfNull(expiredEffects);

        IReadOnlyList<ActiveEffectInstance> snapshot;
        if (expiredEffects is IReadOnlyCollection<ActiveEffectInstance> { Count: 0 })
        {
            if (stepsAdvanced == 0 && periodicExecutionCount == 0)
            {
                return Empty;
            }

            snapshot = ReadOnlyCollection<ActiveEffectInstance>.Empty;
        }
        else
        {
            var copy = expiredEffects.ToArray();
            if (stepsAdvanced == 0 && periodicExecutionCount == 0 && copy.Length == 0)
            {
                return Empty;
            }

            snapshot = copy.Length == 0
                ? ReadOnlyCollection<ActiveEffectInstance>.Empty
                : Array.AsReadOnly(copy);
        }

        return new EffectStepResult(
            isSuccess: true,
            stepsAdvanced,
            periodicExecutionCount,
            snapshot,
            GasFailureReason.None,
            message: null);
    }

    public static EffectStepResult Failure(GasFailureReason reason, string? message = null)
    {
        GasFailureReasonGuard.ThrowIfInvalidFailure(reason);
        return new EffectStepResult(
            isSuccess: false,
            stepsAdvanced: 0,
            periodicExecutionCount: 0,
            ReadOnlyCollection<ActiveEffectInstance>.Empty,
            reason,
            message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}
