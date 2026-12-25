namespace Pal.Gameplay.GAS;

/// <summary>
/// Lightweight value-type outcome for runtime GAS operations without a return handle.
/// </summary>
public readonly record struct GasResult
{
    private GasResult(bool isSuccess, GasFailureReason failureReason, string? message)
    {
        IsSuccess = isSuccess;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static GasResult Success() => new(isSuccess: true, GasFailureReason.None, message: null);

    public static GasResult Failure(GasFailureReason reason, string? message = null)
    {
        if (reason == GasFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None GasFailureReason.", nameof(reason));
        }

        return new GasResult(isSuccess: false, reason, message);
    }
}
