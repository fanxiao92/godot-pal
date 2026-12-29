namespace Pal.Gameplay.Inventory;

/// <summary>
/// Lightweight immutable outcome for inventory operations without quantity breakdowns
/// (such as move/swap or compact).
/// </summary>
public readonly record struct InventoryOperationResult
{
    private InventoryOperationResult(
        bool isSuccess,
        InventoryFailureReason failureReason,
        InventoryExecutionMode executionMode,
        string? message)
    {
        IsSuccess = isSuccess;
        FailureReason = failureReason;
        ExecutionMode = executionMode;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public InventoryFailureReason FailureReason { get; }

    public InventoryExecutionMode ExecutionMode { get; }

    public string? Message { get; }

    public static InventoryOperationResult Success(
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit,
        string? message = null)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);
        return new InventoryOperationResult(isSuccess: true, InventoryFailureReason.None, executionMode, message);
    }

    public static InventoryOperationResult Failure(
        InventoryFailureReason reason,
        string? message = null,
        InventoryExecutionMode executionMode = InventoryExecutionMode.Commit)
    {
        InventoryFailureReasonGuard.ThrowIfInvalidFailure(reason);
        InventoryFailureReasonGuard.ThrowIfInvalidExecutionMode(executionMode);
        return new InventoryOperationResult(isSuccess: false, reason, executionMode, message);
    }
}