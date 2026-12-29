namespace Pal.Gameplay.Inventory;

internal static class InventoryFailureReasonGuard
{
    internal static void ThrowIfInvalidFailure(InventoryFailureReason reason, string paramName = "reason")
    {
        if (reason == InventoryFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None InventoryFailureReason.", paramName);
        }
    }

    internal static void ThrowIfInvalidExecutionMode(InventoryExecutionMode executionMode, string paramName = "executionMode")
    {
        if (!Enum.IsDefined(executionMode))
        {
            throw new ArgumentException("Execution mode must be a defined InventoryExecutionMode.", paramName);
        }
    }

    internal static void ThrowIfInvalidPartialMode(InventoryPartialMode partialMode, string paramName = "partialMode")
    {
        if (!Enum.IsDefined(partialMode))
        {
            throw new ArgumentException("Partial mode must be a defined InventoryPartialMode.", paramName);
        }
    }

    internal static void ThrowIfInvalidOperationKind(InventoryOperationKind operationKind, string paramName = "operationKind")
    {
        if (!Enum.IsDefined(operationKind))
        {
            throw new ArgumentException("Operation kind must be a defined InventoryOperationKind.", paramName);
        }
    }
}