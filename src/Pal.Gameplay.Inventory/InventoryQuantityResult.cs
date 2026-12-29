namespace Pal.Gameplay.Inventory;

/// <summary>
/// Lightweight immutable outcome carrying requested, applied, and remaining quantity breakdowns
/// for single-item add, remove, or split operations.
/// </summary>
public readonly record struct InventoryQuantityResult
{
    private InventoryQuantityResult(
        bool isSuccess,
        InventoryFailureReason failureReason,
        int requestedQuantity,
        int appliedQuantity,
        int remainingQuantity,
        InventoryExecutionMode executionMode,
        string? message)
    {
        IsSuccess = isSuccess;
        FailureReason = failureReason;
        RequestedQuantity = requestedQuantity;
        AppliedQuantity = appliedQuantity;
        RemainingQuantity = remainingQuantity;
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

    public InventoryExecutionMode ExecutionMode { get; }

    public string? Message { get; }

    public static InventoryQuantityResult Success(
        int requestedQuantity,
        int appliedQuantity,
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

        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);
        return new InventoryQuantityResult(
            isSuccess: true,
            InventoryFailureReason.None,
            requestedQuantity,
            appliedQuantity,
            requestedQuantity - appliedQuantity,
            executionMode,
            message);
    }

    public static InventoryQuantityResult Failure(
        InventoryFailureReason reason,
        int requestedQuantity = 0,
        string? message = null,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidFailure(reason);
        if (requestedQuantity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedQuantity), requestedQuantity, "Requested quantity cannot be negative.");
        }

        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);
        return new InventoryQuantityResult(
            isSuccess: false,
            reason,
            requestedQuantity,
            appliedQuantity: 0,
            remainingQuantity: requestedQuantity,
            executionMode,
            message);
    }
}