namespace Pal.Gameplay.GAS;

/// <summary>
/// Lightweight value-type outcome for runtime GAS grant operations returning a <see cref="GrantHandle"/>.
/// </summary>
public readonly record struct GrantResult
{
    private GrantResult(bool isSuccess, GrantHandle handle, GasFailureReason failureReason, string? message)
    {
        IsSuccess = isSuccess;
        Handle = handle;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GrantHandle Handle { get; }

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static GrantResult Success(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            throw new ArgumentException("Successful grant result requires a valid non-zero GrantHandle.", nameof(handle));
        }

        return new GrantResult(isSuccess: true, handle, GasFailureReason.None, message: null);
    }

    public static GrantResult Failure(GasFailureReason reason, string? message = null)
    {
        if (reason == GasFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None GasFailureReason.", nameof(reason));
        }

        return new GrantResult(isSuccess: false, GrantHandle.Invalid, reason, message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}
