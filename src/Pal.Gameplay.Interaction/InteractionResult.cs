namespace Pal.Gameplay.Interaction;

/// <summary>
/// Lightweight immutable value-type outcome for interaction operations without a payload.
/// </summary>
public readonly record struct InteractionResult
{
    private InteractionResult(bool isSuccess, InteractionFailureReason failureReason, string? message)
    {
        IsSuccess = isSuccess;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public InteractionFailureReason FailureReason { get; }

    public string? Message { get; }

    public static InteractionResult Success(string? message = null)
        => new(isSuccess: true, InteractionFailureReason.None, message);

    public static InteractionResult Failure(InteractionFailureReason reason, string? message = null)
    {
        InteractionEnumGuards.ThrowIfInvalidFailure(reason);
        return new InteractionResult(isSuccess: false, reason, message);
    }
}

/// <summary>
/// Lightweight immutable value-type outcome for interaction operations carrying a typed payload.
/// </summary>
public readonly record struct InteractionResult<T>
{
    private InteractionResult(bool isSuccess, T? value, InteractionFailureReason failureReason, string? message)
    {
        IsSuccess = isSuccess;
        Value = value;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public T? Value { get; }

    public InteractionFailureReason FailureReason { get; }

    public string? Message { get; }

    public static InteractionResult<T> Success(T value, string? message = null)
        => new(isSuccess: true, value, InteractionFailureReason.None, message);

    public static InteractionResult<T> Failure(InteractionFailureReason reason, string? message = null)
    {
        InteractionEnumGuards.ThrowIfInvalidFailure(reason);
        return new InteractionResult<T>(isSuccess: false, default, reason, message);
    }
}