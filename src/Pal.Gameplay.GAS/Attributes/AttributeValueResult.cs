namespace Pal.Gameplay.GAS;

/// <summary>
/// Lightweight value-type outcome for runtime attribute numeric reads.
/// </summary>
public readonly record struct AttributeValueResult
{
    private AttributeValueResult(bool isSuccess, double value, GasFailureReason failureReason, string? message)
    {
        IsSuccess = isSuccess;
        Value = value;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public double Value { get; }

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static AttributeValueResult Success(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException("Successful attribute value must be a finite double.", nameof(value));
        }

        return new AttributeValueResult(
            isSuccess: true,
            AttributeDefinition.NormalizeZero(value),
            GasFailureReason.None,
            message: null);
    }

    public static AttributeValueResult Failure(GasFailureReason reason, string? message = null)
    {
        if (reason == GasFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None GasFailureReason.", nameof(reason));
        }

        return new AttributeValueResult(isSuccess: false, value: 0.0, reason, message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}