using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class InventoryResultTests
{
    [Fact]
    public void InventoryOperationResult_Success_PreservesExecutionModeAndMessage()
    {
        var committed = InventoryOperationResult.Success();
        var previewed = InventoryOperationResult.Success(InventoryExecutionMode.Preview, "Simulated move.");

        Assert.True(committed.IsSuccess);
        Assert.False(committed.IsFailure);
        Assert.Equal(InventoryFailureReason.None, committed.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, committed.ExecutionMode);
        Assert.Null(committed.Message);

        Assert.True(previewed.IsSuccess);
        Assert.Equal(InventoryExecutionMode.Preview, previewed.ExecutionMode);
        Assert.Equal("Simulated move.", previewed.Message);
    }

    [Theory]
    [InlineData(InventoryFailureReason.InvalidArgument)]
    [InlineData(InventoryFailureReason.InvalidItem)]
    [InlineData(InventoryFailureReason.SlotOutOfRange)]
    [InlineData(InventoryFailureReason.SlotEmpty)]
    [InlineData(InventoryFailureReason.SlotOccupied)]
    [InlineData(InventoryFailureReason.SameSlot)]
    [InlineData(InventoryFailureReason.SameContainer)]
    [InlineData(InventoryFailureReason.InsufficientQuantity)]
    [InlineData(InventoryFailureReason.InsufficientCapacity)]
    [InlineData(InventoryFailureReason.IncompatibleItems)]
    [InlineData(InventoryFailureReason.DuplicateInstanceReference)]
    [InlineData(InventoryFailureReason.NotStackable)]
    [InlineData(InventoryFailureReason.InvalidSplitCount)]
    [InlineData(InventoryFailureReason.NoChange)]
    public void InventoryOperationResult_Failure_PreservesReasonAndMessage(InventoryFailureReason reason)
    {
        var result = InventoryOperationResult.Failure(reason, "Rejected.", InventoryExecutionMode.Preview);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal(reason, result.FailureReason);
        Assert.Equal("Rejected.", result.Message);
        Assert.Equal(InventoryExecutionMode.Preview, result.ExecutionMode);
    }

    [Theory]
    [InlineData(InventoryFailureReason.None)]
    [InlineData((InventoryFailureReason)999)]
    public void InventoryOperationResult_Failure_WithNoneOrUndefinedReason_ThrowsArgumentException(InventoryFailureReason invalidReason)
    {
        Assert.Throws<ArgumentException>(() => InventoryOperationResult.Failure(invalidReason));
    }

    [Fact]
    public void InventoryOperationResult_WithUndefinedExecutionMode_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => InventoryOperationResult.Success((InventoryExecutionMode)99));
        Assert.Throws<ArgumentException>(() => InventoryOperationResult.Failure(InventoryFailureReason.SlotEmpty, executionMode: (InventoryExecutionMode)99));
    }

    [Fact]
    public void InventoryQuantityResult_FullAndPartialSuccess_PreserveQuantityConservation()
    {
        var full = InventoryQuantityResult.Success(requestedQuantity: 5, appliedQuantity: 5);
        var partial = InventoryQuantityResult.Success(requestedQuantity: 5, appliedQuantity: 3, InventoryExecutionMode.Preview, "Partial fit.");

        Assert.True(full.IsSuccess);
        Assert.False(full.IsFailure);
        Assert.False(full.IsPartial);
        Assert.Equal(InventoryFailureReason.None, full.FailureReason);
        Assert.Equal(5, full.RequestedQuantity);
        Assert.Equal(5, full.AppliedQuantity);
        Assert.Equal(0, full.RemainingQuantity);
        Assert.Equal(InventoryExecutionMode.Commit, full.ExecutionMode);

        Assert.True(partial.IsSuccess);
        Assert.True(partial.IsPartial);
        Assert.Equal(5, partial.RequestedQuantity);
        Assert.Equal(3, partial.AppliedQuantity);
        Assert.Equal(2, partial.RemainingQuantity);
        Assert.Equal(InventoryExecutionMode.Preview, partial.ExecutionMode);
        Assert.Equal("Partial fit.", partial.Message);
    }

    [Fact]
    public void InventoryQuantityResult_FailureAndInvalidArguments_BehaveDeterministically()
    {
        var failed = InventoryQuantityResult.Failure(InventoryFailureReason.InsufficientCapacity, requestedQuantity: 5, message: "Full.");
        Assert.False(failed.IsSuccess);
        Assert.True(failed.IsFailure);
        Assert.False(failed.IsPartial);
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, failed.FailureReason);
        Assert.Equal(5, failed.RequestedQuantity);
        Assert.Equal(0, failed.AppliedQuantity);
        Assert.Equal(5, failed.RemainingQuantity);

        var zeroRequestedFailure = InventoryQuantityResult.Failure(InventoryFailureReason.InvalidArgument, requestedQuantity: 0);
        Assert.Equal(0, zeroRequestedFailure.RequestedQuantity);
        Assert.Equal(0, zeroRequestedFailure.AppliedQuantity);
        Assert.Equal(0, zeroRequestedFailure.RemainingQuantity);

        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryQuantityResult.Success(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryQuantityResult.Success(5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryQuantityResult.Success(5, 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryQuantityResult.Failure(InventoryFailureReason.InvalidArgument, requestedQuantity: -1));
        Assert.Throws<ArgumentException>(() => InventoryQuantityResult.Failure(InventoryFailureReason.None, 5));
        Assert.Throws<ArgumentException>(() => InventoryQuantityResult.Success(5, 5, (InventoryExecutionMode)42));
    }

    [Fact]
    public void InventoryBatchAddResult_SuccessFailureAndValidation_WorkDeterministically()
    {
        var success = InventoryBatchAddResult.Success(requestedEntryCount: 3, requestedQuantity: 12, InventoryExecutionMode.Preview, "All fit.");
        Assert.True(success.IsSuccess);
        Assert.False(success.IsFailure);
        Assert.Equal(InventoryFailureReason.None, success.FailureReason);
        Assert.Equal(3, success.RequestedEntryCount);
        Assert.Equal(12, success.RequestedQuantity);
        Assert.Equal(12, success.AppliedQuantity);
        Assert.Equal(0, success.RemainingQuantity);
        Assert.Null(success.FailedEntryIndex);
        Assert.Equal(InventoryExecutionMode.Preview, success.ExecutionMode);
        Assert.Equal("All fit.", success.Message);

        var failure = InventoryBatchAddResult.Failure(
            InventoryFailureReason.DuplicateInstanceReference,
            requestedEntryCount: 3,
            requestedQuantity: 4,
            failedEntryIndex: 2,
            message: "Duplicate non-stackable item.");
        Assert.False(failure.IsSuccess);
        Assert.True(failure.IsFailure);
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, failure.FailureReason);
        Assert.Equal(3, failure.RequestedEntryCount);
        Assert.Equal(4, failure.RequestedQuantity);
        Assert.Equal(0, failure.AppliedQuantity);
        Assert.Equal(4, failure.RemainingQuantity);
        Assert.Equal(2, failure.FailedEntryIndex);

        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryBatchAddResult.Success(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryBatchAddResult.Success(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryBatchAddResult.Failure(InventoryFailureReason.InvalidArgument, requestedEntryCount: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryBatchAddResult.Failure(InventoryFailureReason.InvalidArgument, requestedQuantity: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryBatchAddResult.Failure(InventoryFailureReason.InvalidItem, requestedEntryCount: 2, failedEntryIndex: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryBatchAddResult.Failure(InventoryFailureReason.InvalidItem, requestedEntryCount: 2, failedEntryIndex: 2));
        Assert.Throws<ArgumentException>(() => InventoryBatchAddResult.Failure(InventoryFailureReason.None, 1, 1));
        Assert.Throws<ArgumentException>(() => InventoryBatchAddResult.Success(1, 1, (InventoryExecutionMode)7));
    }

    [Theory]
    [InlineData(InventoryPartialMode.AllOrNothing, 5, 5, false)]
    [InlineData(InventoryPartialMode.AllowPartial, 5, 5, false)]
    [InlineData(InventoryPartialMode.AllowPartial, 5, 3, true)]
    public void InventoryTransferResult_Success_RespectsPartialModeAndConservation(
        InventoryPartialMode partialMode,
        int requested,
        int applied,
        bool expectedPartial)
    {
        var result = InventoryTransferResult.Success(requested, applied, partialMode, InventoryExecutionMode.Commit, "Transferred.");

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(expectedPartial, result.IsPartial);
        Assert.Equal(InventoryFailureReason.None, result.FailureReason);
        Assert.Equal(requested, result.RequestedQuantity);
        Assert.Equal(applied, result.AppliedQuantity);
        Assert.Equal(requested - applied, result.RemainingQuantity);
        Assert.Equal(partialMode, result.PartialMode);
        Assert.Equal(InventoryExecutionMode.Commit, result.ExecutionMode);
        Assert.Equal("Transferred.", result.Message);
    }

    [Fact]
    public void InventoryTransferResult_FailureAndInvalidArguments_RejectInconsistentStates()
    {
        var failed = InventoryTransferResult.Failure(
            InventoryFailureReason.SameContainer,
            requestedQuantity: 5,
            partialMode: InventoryPartialMode.AllowPartial,
            message: "Source and target cannot be identical.",
            executionMode: InventoryExecutionMode.Preview);

        Assert.False(failed.IsSuccess);
        Assert.True(failed.IsFailure);
        Assert.False(failed.IsPartial);
        Assert.Equal(InventoryFailureReason.SameContainer, failed.FailureReason);
        Assert.Equal(5, failed.RequestedQuantity);
        Assert.Equal(0, failed.AppliedQuantity);
        Assert.Equal(5, failed.RemainingQuantity);
        Assert.Equal(InventoryPartialMode.AllowPartial, failed.PartialMode);
        Assert.Equal(InventoryExecutionMode.Preview, failed.ExecutionMode);

        Assert.Throws<ArgumentException>(() => InventoryTransferResult.Success(5, 3, InventoryPartialMode.AllOrNothing));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryTransferResult.Success(0, 1, InventoryPartialMode.AllowPartial));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryTransferResult.Success(5, 0, InventoryPartialMode.AllowPartial));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryTransferResult.Success(5, 6, InventoryPartialMode.AllowPartial));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryTransferResult.Failure(InventoryFailureReason.InsufficientCapacity, -1));
        Assert.Throws<ArgumentException>(() => InventoryTransferResult.Failure(InventoryFailureReason.None, 5));
        Assert.Throws<ArgumentException>(() => InventoryTransferResult.Success(5, 5, (InventoryPartialMode)9));
        Assert.Throws<ArgumentException>(() => InventoryTransferResult.Failure(InventoryFailureReason.SameContainer, 5, (InventoryPartialMode)9));
        Assert.Throws<ArgumentException>(() => InventoryTransferResult.Success(5, 5, InventoryPartialMode.AllOrNothing, (InventoryExecutionMode)9));
    }
}