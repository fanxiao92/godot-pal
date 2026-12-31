using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.Interaction;

/// <summary>
/// Lightweight immutable value-type outcome for submitting an interaction request, exposing the
/// request snapshot and whether an existing pending request was deduplicated and reused.
/// </summary>
public readonly record struct InteractionRequestResult
{
    private InteractionRequestResult(
        bool isSuccess,
        InteractionRequest? request,
        bool wasDeduplicated,
        InteractionFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Request = request;
        WasDeduplicated = wasDeduplicated;
        FailureReason = failureReason;
        Message = message;
    }

    [MemberNotNullWhen(true, nameof(Request))]
    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public InteractionRequest? Request { get; }

    public InteractionRequestId RequestId => Request?.RequestId ?? InteractionRequestId.Invalid;

    public bool WasDeduplicated { get; }

    public InteractionFailureReason FailureReason { get; }

    public string? Message { get; }

    public static InteractionRequestResult Success(
        InteractionRequest request,
        bool wasDeduplicated = false,
        string? message = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.RequestId.IsValid)
        {
            throw new ArgumentException(
                "Successful request result requires a valid non-zero InteractionRequestId.",
                nameof(request));
        }

        return new InteractionRequestResult(
            isSuccess: true,
            request,
            wasDeduplicated,
            InteractionFailureReason.None,
            message);
    }

    public static InteractionRequestResult Failure(InteractionFailureReason reason, string? message = null)
    {
        InteractionEnumGuards.ThrowIfInvalidFailure(reason);
        return new InteractionRequestResult(
            isSuccess: false,
            request: null,
            wasDeduplicated: false,
            reason,
            message);
    }

    public InteractionResult<InteractionRequest> ToResult()
        => IsSuccess
            ? InteractionResult<InteractionRequest>.Success(Request, Message)
            : InteractionResult<InteractionRequest>.Failure(FailureReason, Message);
}