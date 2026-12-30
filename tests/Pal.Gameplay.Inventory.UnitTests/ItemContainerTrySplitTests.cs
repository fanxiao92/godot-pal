using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerTrySplitTests
{
    [Fact]
    public void TrySplit_AutoTarget_UsesLowestEmptySlotOrAppendsUnbounded_AndFailsWhenBoundedFull()
    {
        // Bounded with a hole at slot 0 (occupied at slot 1 and slot 2).
        var bounded = ItemContainer.CreateBounded(new ContainerId("BoundedSplit"), capacity: 3);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 10);

        Assert.True(bounded.TryAdd(potion, 7, out _, targetSlotIndex: 1));
        Assert.True(bounded.TryAdd(herb, 3, out _, targetSlotIndex: 2));

        // Split 3 from slot 1 -> must land in lowest empty slot (slot 0), not merge elsewhere.
        Assert.True(bounded.TrySplit(1, 3, out var autoSplit));
        Assert.True(autoSplit.IsSuccess);
        Assert.Equal(3, autoSplit.RequestedQuantity);
        Assert.Equal(3, autoSplit.AppliedQuantity);
        Assert.Equal(0, autoSplit.RemainingQuantity);
        Assert.False(autoSplit.IsPartial);
        Assert.Equal(InventoryExecutionMode.Commit, autoSplit.ExecutionMode);

        Assert.Equal(3, bounded.GetSlot(0)!.Value.Count);
        Assert.Equal(4, bounded.GetSlot(1)!.Value.Count);
        Assert.Equal(7, bounded.GetTotalCount(potion.ItemId));

        // Bounded container now has zero empty slots -> another auto split must fail with InsufficientCapacity and zero mutation.
        Assert.False(bounded.TrySplit(1, 2, out var noEmptySlot));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, noEmptySlot.FailureReason);
        Assert.Equal(2, noEmptySlot.RequestedQuantity);
        Assert.Equal(0, noEmptySlot.AppliedQuantity);
        Assert.Equal(2, noEmptySlot.RemainingQuantity);
        Assert.Equal(4, bounded.GetSlot(1)!.Value.Count);
        Assert.Equal(3, bounded.GetSlot(0)!.Value.Count);
        Assert.Equal(7, bounded.GetTotalCount(potion.ItemId));

        // Unbounded: reuses lowest hole first, then appends at tail when no holes exist.
        var unbounded = ItemContainer.CreateUnbounded(new ContainerId("UnboundedSplit"));
        Assert.True(unbounded.TryAdd(herb, 1, out _)); // slot 0
        Assert.True(unbounded.TryAdd(potion, 8, out _)); // slot 1
        Assert.True(unbounded.TryRemove(0, 1, out _)); // creates hole at slot 0

        Assert.True(unbounded.TrySplit(1, 2, out var reuseHole));
        Assert.True(reuseHole.IsSuccess);
        Assert.Equal(2, unbounded.GetSlot(0)!.Value.Count);
        Assert.Equal(6, unbounded.GetSlot(1)!.Value.Count);
        Assert.Equal(2, unbounded.SlotCount);

        // Now no holes -> splits into appended slot 2.
        Assert.True(unbounded.TrySplit(1, 3, out var appendSlot));
        Assert.True(appendSlot.IsSuccess);
        Assert.Equal(3, unbounded.SlotCount);
        Assert.Equal(3, unbounded.GetSlot(1)!.Value.Count);
        Assert.Equal(3, unbounded.GetSlot(2)!.Value.Count);
        Assert.Equal(8, unbounded.GetTotalCount(potion.ItemId));
    }

    [Fact]
    public void TrySplit_ExplicitTargetSlot_SupportsEmptyAndCompatibleTargetWithFullHeadroom()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("ExplicitSplit"), capacity: 4);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 5);

        Assert.True(bag.TryAdd(potion, 5, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(potion, 2, out _, targetSlotIndex: 1)); // headroom 3
        Assert.True(bag.TryAdd(herb, 1, out _, targetSlotIndex: 2));

        // Split 2 into empty slot 3.
        Assert.True(bag.TrySplit(0, 2, out var toEmpty, targetSlotIndex: 3));
        Assert.True(toEmpty.IsSuccess);
        Assert.Equal(3, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(2, bag.GetSlot(3)!.Value.Count);

        // Split 2 into compatible partial stack at slot 1 (2 + 2 = 4 <= 5).
        Assert.True(bag.TrySplit(0, 2, out var toCompatible, targetSlotIndex: 1));
        Assert.True(toCompatible.IsSuccess);
        Assert.Equal(1, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(4, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(7, bag.GetTotalCount(potion.ItemId));

        // Split 2 from slot 1 (4) into slot 3 (2, headroom 3) -> exact fit (2 + 2 = 4).
        // First test insufficient headroom: split 2 from slot 3 (2 -> cannot split 2 anyway); split 2 from slot 1 into slot 3 (2 -> headroom 3 OK, wait let's fill slot 3 to 4 first).
        Assert.True(bag.TryAdd(potion, 2, out _, targetSlotIndex: 3)); // slot 3 now 4 (headroom 1)
        Assert.False(bag.TrySplit(1, 2, out var tooSmallHeadroom, targetSlotIndex: 3));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, tooSmallHeadroom.FailureReason);
        Assert.Equal(4, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(4, bag.GetSlot(3)!.Value.Count);

        // Incompatible target slot -> IncompatibleItems, zero mutation.
        Assert.False(bag.TrySplit(1, 2, out var incompatible, targetSlotIndex: 2));
        Assert.Equal(InventoryFailureReason.IncompatibleItems, incompatible.FailureReason);
        Assert.Equal(4, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(herb.ItemId, bag.GetSlot(2)!.Value.ItemId);

        // Unbounded explicit target at SlotCount appends cleanly; SlotCount + 1 is out of range.
        var unbounded = ItemContainer.CreateUnbounded(new ContainerId("UnboundedExplicitSplit"));
        Assert.True(unbounded.TryAdd(potion, 4, out _)); // slot 0, SlotCount = 1

        Assert.True(unbounded.TrySplit(0, 1, out var appendExplicit, targetSlotIndex: 1));
        Assert.True(appendExplicit.IsSuccess);
        Assert.Equal(2, unbounded.SlotCount);
        Assert.Equal(3, unbounded.GetSlot(0)!.Value.Count);
        Assert.Equal(1, unbounded.GetSlot(1)!.Value.Count);

        Assert.False(unbounded.TrySplit(0, 1, out var tooHighTarget, targetSlotIndex: 3));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, tooHighTarget.FailureReason);
        Assert.Equal(2, unbounded.SlotCount);
    }

    [Fact]
    public void TrySplit_RejectsInvalidSourceCountNonStackableAndSameSlotWithZeroMutation()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("RejectSplit"), capacity: 4);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var sword = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        Assert.True(bag.TryAdd(potion, 4, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(potion, 1, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(sword, 1, out _, targetSlotIndex: 2));

        // Non-stackable source -> NotStackable.
        Assert.False(bag.TrySplit(2, 1, out var nonStackable));
        Assert.Equal(InventoryFailureReason.NotStackable, nonStackable.FailureReason);

        // Invalid split counts: <= 0, == source.Count, > source.Count, or stack of 1.
        Assert.False(bag.TrySplit(0, 0, out var zeroSplit));
        Assert.Equal(InventoryFailureReason.InvalidSplitCount, zeroSplit.FailureReason);
        Assert.Equal(0, zeroSplit.RequestedQuantity);

        Assert.False(bag.TrySplit(0, -2, out var negSplit));
        Assert.Equal(InventoryFailureReason.InvalidSplitCount, negSplit.FailureReason);
        Assert.Equal(0, negSplit.RequestedQuantity);

        Assert.False(bag.TrySplit(0, 4, out var fullCountSplit));
        Assert.Equal(InventoryFailureReason.InvalidSplitCount, fullCountSplit.FailureReason);
        Assert.Equal(4, fullCountSplit.RequestedQuantity);

        Assert.False(bag.TrySplit(0, 5, out var overCountSplit));
        Assert.Equal(InventoryFailureReason.InvalidSplitCount, overCountSplit.FailureReason);

        Assert.False(bag.TrySplit(1, 1, out var singleStackSplit));
        Assert.Equal(InventoryFailureReason.InvalidSplitCount, singleStackSplit.FailureReason);

        // Empty source -> SlotEmpty.
        Assert.False(bag.TrySplit(3, 1, out var emptySource));
        Assert.Equal(InventoryFailureReason.SlotEmpty, emptySource.FailureReason);

        // Out-of-range source / target -> SlotOutOfRange.
        Assert.False(bag.TrySplit(-1, 1, out var negSource));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negSource.FailureReason);

        Assert.False(bag.TrySplit(4, 1, out var highSource));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, highSource.FailureReason);

        Assert.False(bag.TrySplit(0, 1, out var negTarget, targetSlotIndex: -1));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negTarget.FailureReason);

        Assert.False(bag.TrySplit(0, 1, out var highTarget, targetSlotIndex: 4));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, highTarget.FailureReason);

        // Same slot -> SameSlot.
        Assert.False(bag.TrySplit(0, 2, out var sameSlot, targetSlotIndex: 0));
        Assert.Equal(InventoryFailureReason.SameSlot, sameSlot.FailureReason);

        // Invalid executionMode throws ArgumentException.
        Assert.Throws<ArgumentException>(() => bag.TrySplit(0, 2, out _, executionMode: (InventoryExecutionMode)77));

        // Zero mutation check.
        Assert.Equal(4, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(1, bag.GetSlot(1)!.Value.Count);
        Assert.Same(sword, bag.GetSlot(2)!.Value.Item);
        Assert.Null(bag.GetSlot(3));
        Assert.Equal(5, bag.GetTotalCount(potion.ItemId));
    }

    [Fact]
    public void TrySplit_PreviewHasZeroSideEffects_AndCommitRevalidatesLiveState()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("PreviewSplit"), capacity: 2);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var sword = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        Assert.True(bag.TryAdd(potion, 4, out _, targetSlotIndex: 0));

        // Preview auto-split succeeds with zero mutation.
        Assert.True(bag.TrySplit(0, 2, out var preview, executionMode: InventoryExecutionMode.Preview));
        Assert.True(preview.IsSuccess);
        Assert.Equal(2, preview.AppliedQuantity);
        Assert.Equal(0, preview.RemainingQuantity);
        Assert.Equal(InventoryExecutionMode.Preview, preview.ExecutionMode);
        Assert.Equal(4, bag.GetSlot(0)!.Value.Count);
        Assert.Null(bag.GetSlot(1));

        // Another item takes slot 1 -> Commit must re-validate and fail!
        Assert.True(bag.TryAdd(sword, 1, out _));
        Assert.False(bag.TrySplit(0, 2, out var staleCommit));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, staleCommit.FailureReason);
        Assert.Equal(4, bag.GetSlot(0)!.Value.Count);
        Assert.Same(sword, bag.GetSlot(1)!.Value.Item);
    }
}
