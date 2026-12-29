namespace Pal.Gameplay.Inventory;

/// <summary>
/// Lightweight immutable outcome for atomic all-or-nothing batch item insertion.
/// </summary>
public readonly record struct InventoryBatchAddResult
{
    private InventoryBatchAddResult(
        bool isSuccess,
        InventoryFailureReason failureReason,
        int requestedEntryCount,
        int requestedQuantity,
        int appliedQuantity,
        int remainingQuantity,
        int? failedEntryIndex,
        InventoryExecutionMode executionMode,
        string? message)
    {
        IsSuccess = isSuccess;
        FailureReason = failureReason;
        RequestedEntryCount = requestedEntryCount;
        RequestedQuantity = requestedQuantity;
        AppliedQuantity = appliedQuantity;
        RemainingQuantity = remainingQuantity;
        FailedEntryIndex = failedEntryIndex;
        ExecutionMode = executionMode;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public InventoryFailureReason FailureReason { get; }

    public int RequestedEntryCount { get; }

    public int RequestedQuantity { get; }

    public int AppliedQuantity { get; }

    public int RemainingQuantity { get; }

    public int? FailedEntryIndex { get; }

    public InventoryExecutionMode ExecutionMode { get; }

    public string? Message { get; }

    public static InventoryBatchAddResult Success(
        int requestedEntryCount,
        int requestedQuantity,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit,
        string? message = null)
    {
        if (requestedEntryCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedEntryCount), requestedEntryCount, "Requested entry count must be greater than zero.");
        }

        if (requestedQuantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedQuantity), requestedQuantity, "Requested quantity must be greater than zero.");
        }

        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);
        return new InventoryBatchAddResult(
            isSuccess: true,
            InventoryFailureReason.None,
            requestedEntryCount,
            requestedQuantity,
            appliedQuantity: requestedQuantity,
            remainingQuantity: 0,
            failedEntryIndex: null,
            executionMode,
            message);
    }

    public static InventoryBatchAddResult Failure(
        InventoryFailureReason reason,
        int requestedEntryCount = 0,
        int requestedQuantity = 0,
        int? failedEntryIndex = null,
        string? message = null,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidFailure(reason);
        if (requestedEntryCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedEntryCount), requestedEntryCount, "Requested entry count cannot be negative.");
        }

        if (requestedQuantity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedQuantity), requestedQuantity, "Requested quantity cannot be negative.");
        }

        if (failedEntryIndex.HasValue && (failedEntryIndex.Value < 0 || (requestedEntryCount > 0 && failedEntryIndex.Value >= requestedEntryCount)))
        {
            throw new ArgumentOutOfRangeException(nameof(failedEntryIndex), failedEntryIndex, "Failed entry index must be within the requested batch bounds.");
        }

        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);
        return new InventoryBatchAddResult(
            isSuccess: false,
            reason,
            requestedEntryCount,
            requestedQuantity,
            appliedQuantity: 0,
            remainingQuantity: requestedQuantity,
            failedEntryIndex,
            executionMode,
            message);
    }
}