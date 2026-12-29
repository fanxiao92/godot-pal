namespace Pal.Gameplay.Inventory;

/// <summary>
/// Lightweight immutable outcome for cross-container transfers enforcing strict total conservation.
/// </summary>
public readonly record struct InventoryTransferResult
{
    private InventoryTransferResult(
        bool isSuccess,
        InventoryFailureReason failureReason,
        int requestedQuantity,
        int appliedQuantity,
        int remainingQuantity,
        InventoryPartialMode partialMode,
        InventoryExecutionMode executionMode,
        string? message)
    {
        IsSuccess = isSuccess;
        FailureReason = failureReason;
        RequestedQuantity = requestedQuantity;
        AppliedQuantity = appliedQuantity;
        RemainingQuantity = remainingQuantity;
        PartialMode = partialMode;
        ExecutionMode = executionMode;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public InventoryFailureReason FailureReason { get; }

    public int RequestedQuantity { get; }

    public int AppliedQuantity { get; }

    public int RemainingQuantity { get; }

    public bool IsPartial => IsSuccess && RemainingQuantity > 0;

    public InventoryPartialMode PartialMode { get; }

    public InventoryExecutionMode ExecutionMode { get; }

    public string? Message { get; }

    public static InventoryTransferResult Success(
        int requestedQuantity,
        int appliedQuantity,
        InventoryPartialMode partialMode = InventoryPartialMode.AllOrNothing,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit,
        string? message = null)
    {
        if (requestedQuantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedQuantity), requestedQuantity, "Requested quantity must be greater than zero.");
        }

        if (appliedQuantity <= 0 || appliedQuantity > requestedQuantity)
        {
            throw new ArgumentOutOfRangeException(nameof(appliedQuantity), appliedQuantity, "Applied quantity must be in [1, requestedQuantity].");
        }

        InventoryFailureReasonGuard.ThrowIfInvalidPartialMode(partialMode);
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);

        if (partialMode == InventoryPartialMode.AllOrNothing && appliedQuantity != requestedQuantity)
        {
            throw new ArgumentException("AllOrNothing transfer success requires appliedQuantity to equal requestedQuantity.", nameof(appliedQuantity));
        }

        return new InventoryTransferResult(
            isSuccess: true,
            InventoryFailureReason.None,
            requestedQuantity,
            appliedQuantity,
            requestedQuantity - appliedQuantity,
            partialMode,
            executionMode,
            message);
    }

    public static InventoryTransferResult Failure(
        InventoryFailureReason reason,
        int requestedQuantity = 0,
        InventoryPartialMode partialMode = InventoryPartialMode.AllOrNothing,
        string? message = null,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidFailure(reason);
        if (requestedQuantity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedQuantity), requestedQuantity, "Requested quantity cannot be negative.");
        }

        InventoryFailureReasonGuard.ThrowIfInvalidPartialMode(partialMode);
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);
        return new InventoryTransferResult(
            isSuccess: false,
            reason,
            requestedQuantity,
            appliedQuantity: 0,
            remainingQuantity: requestedQuantity,
            partialMode,
            executionMode,
            message);
    }
}