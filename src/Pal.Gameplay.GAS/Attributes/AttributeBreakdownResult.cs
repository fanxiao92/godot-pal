namespace Pal.Gameplay.GAS;

/// <summary>
/// Lightweight value-type outcome for runtime attribute breakdown inspection.
/// </summary>
public readonly record struct AttributeBreakdownResult
{
    private AttributeBreakdownResult(
        bool isSuccess,
        AttributeBreakdown? breakdown,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Breakdown = breakdown;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public AttributeBreakdown? Breakdown { get; }

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static AttributeBreakdownResult Success(AttributeBreakdown breakdown)
    {
        ArgumentNullException.ThrowIfNull(breakdown);

        return new AttributeBreakdownResult(isSuccess: true, breakdown, GasFailureReason.None, message: null);
    }

    public static AttributeBreakdownResult Failure(GasFailureReason reason, string? message = null)
    {
        if (reason == GasFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None GasFailureReason.", nameof(reason));
        }

        return new AttributeBreakdownResult(isSuccess: false, breakdown: null, reason, message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}