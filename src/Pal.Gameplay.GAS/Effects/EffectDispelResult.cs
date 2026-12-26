using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable outcome of dispelling active effect instances matching a <see cref="GameplayTagQuery"/>
/// against each instance's <see cref="EffectDefinition.EffectTags"/>, ordered by ascending
/// <see cref="GrantHandle"/>.
/// </summary>
public sealed class EffectDispelResult
{
    private EffectDispelResult(
        bool isSuccess,
        IReadOnlyList<ActiveEffectInstance> dispelledEffects,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        DispelledEffects = dispelledEffects;
        FailureReason = failureReason;
        Message = message;
    }

    public static EffectDispelResult Empty { get; } = new(
        isSuccess: true,
        ReadOnlyCollection<ActiveEffectInstance>.Empty,
        GasFailureReason.None,
        message: null);

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public IReadOnlyList<ActiveEffectInstance> DispelledEffects { get; }

    public int DispelledCount => DispelledEffects.Count;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static EffectDispelResult Success(IEnumerable<ActiveEffectInstance> dispelledEffects)
    {
        ArgumentNullException.ThrowIfNull(dispelledEffects);

        var copy = dispelledEffects.ToArray();
        if (copy.Length == 0)
        {
            return Empty;
        }

        return new EffectDispelResult(
            isSuccess: true,
            Array.AsReadOnly(copy),
            GasFailureReason.None,
            message: null);
    }

    public static EffectDispelResult Failure(GasFailureReason reason, string? message = null)
    {
        GasFailureReasonGuard.ThrowIfInvalidFailure(reason);
        return new EffectDispelResult(
            isSuccess: false,
            ReadOnlyCollection<ActiveEffectInstance>.Empty,
            reason,
            message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}
