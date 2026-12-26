namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable outcome of applying a gameplay effect via <see cref="EffectContainer.ApplyEffect"/>.
/// </summary>
public readonly record struct EffectApplyResult
{
    private EffectApplyResult(
        bool isSuccess,
        GrantHandle handle,
        bool isEffective,
        bool wasInstant,
        int refreshedInstanceCount,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Handle = handle;
        IsEffective = isEffective;
        WasInstant = wasInstant;
        RefreshedInstanceCount = refreshedInstanceCount;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GrantHandle Handle { get; }

    public bool HasActiveInstance => Handle.IsValid;

    public bool IsEffective { get; }

    public bool WasInstant { get; }

    public int RefreshedInstanceCount { get; }

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static EffectApplyResult InstantApplied()
        => new(
            isSuccess: true,
            handle: GrantHandle.Invalid,
            isEffective: false,
            wasInstant: true,
            refreshedInstanceCount: 0,
            failureReason: GasFailureReason.None,
            message: null);

    public static EffectApplyResult InstanceApplied(
        GrantHandle handle,
        bool isEffective,
        int refreshedInstanceCount = 0)
    {
        if (!handle.IsValid)
        {
            throw new ArgumentException("Applied effect instance requires a valid GrantHandle.", nameof(handle));
        }

        if (refreshedInstanceCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(refreshedInstanceCount),
                refreshedInstanceCount,
                "Refreshed instance count cannot be negative.");
        }

        return new EffectApplyResult(
            isSuccess: true,
            handle: handle,
            isEffective: isEffective,
            wasInstant: false,
            refreshedInstanceCount: refreshedInstanceCount,
            failureReason: GasFailureReason.None,
            message: null);
    }

    public static EffectApplyResult RefreshedExisting(int refreshedInstanceCount)
    {
        if (refreshedInstanceCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(refreshedInstanceCount),
                refreshedInstanceCount,
                "Refreshed instance count cannot be negative.");
        }

        return new EffectApplyResult(
            isSuccess: true,
            handle: GrantHandle.Invalid,
            isEffective: false,
            wasInstant: false,
            refreshedInstanceCount: refreshedInstanceCount,
            failureReason: GasFailureReason.None,
            message: null);
    }

    public static EffectApplyResult Failure(GasFailureReason reason, string? message = null)
    {
        GasFailureReasonGuard.ThrowIfInvalidFailure(reason);
        return new EffectApplyResult(
            isSuccess: false,
            handle: GrantHandle.Invalid,
            isEffective: false,
            wasInstant: false,
            refreshedInstanceCount: 0,
            failureReason: reason,
            message: message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}
