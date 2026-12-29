using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerTryMoveOrSwapTests
{
    [Fact]
    public void TryMoveOrSwap_MovesIntoEmptySlot_AndTrimsUnboundedTail()
    {
        var bounded = ItemContainer.CreateBounded(new ContainerId("BoundedBag"), capacity: 4);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var sword = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        Assert.True(bounded.TryAdd(potion, 4, out _, targetSlotIndex: 0));
        Assert.True(bounded.TryAdd(sword, 1, out _, targetSlotIndex: 1));

        // Move stackable to empty slot.
        Assert.True(bounded.TryMoveOrSwap(0, 3, out var movePotion));
        Assert.True(movePotion.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, movePotion.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, movePotion.ExecutionMode);
        Assert.Null(bounded.GetSlot(0));
        Assert.Equal(4, bounded.GetSlot(3)!.Value.Count);
        Assert.Equal(4, bounded.GetTotalCount(potion.ItemId));

        // Move non-stackable to empty slot and verify reference index updates.
        Assert.True(bounded.TryMoveOrSwap(1, 0, out var moveSword));
        Assert.True(moveSword.IsSuccess);
        Assert.Null(bounded.GetSlot(1));
        Assert.Same(sword, bounded.GetSlot(0)!.Value.Item);
        Assert.True(bounded.TryFindSlot(sword, out int foundSlot));
        Assert.Equal(0, foundSlot);
        // Duplicate reference must still be rejected after move.
        Assert.False(bounded.TryAdd(sword, 1, out var dupAfterMove));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupAfterMove.FailureReason);

        // Unbounded: moving to SlotCount appends 1 slot; moving tail back trims trailing empties.
        var unbounded = ItemContainer.CreateUnbounded(new ContainerId("UnboundedBag"));
        Assert.True(unbounded.TryAdd(sword, 1, out _)); // slot 0, SlotCount = 1

        Assert.True(unbounded.TryMoveOrSwap(0, 1, out var appendMove));
        Assert.True(appendMove.IsSuccess);
        Assert.Equal(2, unbounded.SlotCount);
        Assert.Null(unbounded.GetSlot(0));
        Assert.Same(sword, unbounded.GetSlot(1)!.Value.Item);

        Assert.True(unbounded.TryMoveOrSwap(1, 0, out var trimMove));
        Assert.True(trimMove.IsSuccess);
        Assert.Equal(1, unbounded.SlotCount);
        Assert.Same(sword, unbounded.GetSlot(0)!.Value.Item);
        Assert.True(unbounded.TryFindSlot(sword, out int unboundedSlot));
        Assert.Equal(0, unboundedSlot);
    }

    [Fact]
    public void TryMoveOrSwap_MergesCompatiblePartialStacks_LeavingRemainderInSource()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("MergeBag"), capacity: 4);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);

        Assert.True(bag.TryAdd(potion, 4, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(potion, 3, out _, targetSlotIndex: 2));

        // Partial merge: 4 into 3 (max 5) -> target becomes 5, source keeps remainder 2.
        Assert.True(bag.TryMoveOrSwap(0, 2, out var partialMerge));
        Assert.True(partialMerge.IsSuccess);
        Assert.Equal(2, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(5, bag.GetSlot(2)!.Value.Count);
        Assert.Equal(7, bag.GetTotalCount(potion.ItemId));

        // Full absorption: add 2 more at slot 1, move slot 0 (2) into slot 1 (2) -> slot 0 cleared, slot 1 becomes 4.
        Assert.True(bag.TryAdd(potion, 2, out _, targetSlotIndex: 1));
        Assert.True(bag.TryMoveOrSwap(0, 1, out var fullMerge));
        Assert.True(fullMerge.IsSuccess);
        Assert.Null(bag.GetSlot(0));
        Assert.Equal(4, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(9, bag.GetTotalCount(potion.ItemId));
    }

    [Fact]
    public void TryMoveOrSwap_AtomicallySwapsIncompatibleFullOrNonStackableSlots()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("SwapBag"), capacity: 5);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 5);
        var swordA = new SimpleInventoryItem(new ItemId(100), maxStack: 1);
        var swordB = new SimpleInventoryItem(new ItemId(100), maxStack: 1);
        var taggedA = new TestVariantItem(new ItemId(30), maxStack: 5, "fire");
        var taggedB = new TestVariantItem(new ItemId(30), maxStack: 5, "ice");

        Assert.True(bag.TryAdd(potion, 3, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(potion, 5, out _, targetSlotIndex: 1)); // full stack
        Assert.True(bag.TryAdd(herb, 2, out _, targetSlotIndex: 2));
        Assert.True(bag.TryAdd(swordA, 1, out _, targetSlotIndex: 3));
        Assert.True(bag.TryAdd(swordB, 1, out _, targetSlotIndex: 4));

        // Target is a full compatible stack -> atomic swap (3 and 5 trade places).
        Assert.True(bag.TryMoveOrSwap(0, 1, out var swapFull));
        Assert.True(swapFull.IsSuccess);
        Assert.Equal(5, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(3, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(8, bag.GetTotalCount(potion.ItemId));

        // Incompatible different ItemId -> atomic swap.
        Assert.True(bag.TryMoveOrSwap(1, 2, out var swapDifferent));
        Assert.True(swapDifferent.IsSuccess);
        Assert.Equal(herb.ItemId, bag.GetSlot(1)!.Value.ItemId);
        Assert.Equal(2, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(potion.ItemId, bag.GetSlot(2)!.Value.ItemId);
        Assert.Equal(3, bag.GetSlot(2)!.Value.Count);

        // Two non-stackables with identical ItemId -> atomic swap & reference maps updated.
        Assert.True(bag.TryMoveOrSwap(3, 4, out var swapSwords));
        Assert.True(swapSwords.IsSuccess);
        Assert.Same(swordB, bag.GetSlot(3)!.Value.Item);
        Assert.Same(swordA, bag.GetSlot(4)!.Value.Item);
        Assert.True(bag.TryFindSlot(swordB, out int slotB));
        Assert.True(bag.TryFindSlot(swordA, out int slotA));
        Assert.Equal(3, slotB);
        Assert.Equal(4, slotA);
        Assert.Equal(2, bag.GetTotalCount(swordA.ItemId));

        // Custom CanStackWith == false with same ItemId -> atomic swap instead of merge.
        var customBag = ItemContainer.CreateBounded(new ContainerId("CustomBag"), capacity: 2);
        Assert.True(customBag.TryAdd(taggedA, 2, out _, targetSlotIndex: 0));
        Assert.True(customBag.TryAdd(taggedB, 1, out _, targetSlotIndex: 1));

        Assert.True(customBag.TryMoveOrSwap(0, 1, out var swapCustom));
        Assert.True(swapCustom.IsSuccess);
        Assert.Same(taggedB, customBag.GetSlot(0)!.Value.Item);
        Assert.Equal(1, customBag.GetSlot(0)!.Value.Count);
        Assert.Same(taggedA, customBag.GetSlot(1)!.Value.Item);
        Assert.Equal(2, customBag.GetSlot(1)!.Value.Count);
        Assert.Equal(3, customBag.GetTotalCount(taggedA.ItemId));
    }

    [Fact]
    public void TryMoveOrSwap_RejectsSameSlotEmptySourceAndOutOfRangeWithZeroMutation()
    {
        var bounded = ItemContainer.CreateBounded(new ContainerId("RejectBag"), capacity: 3);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        Assert.True(bounded.TryAdd(potion, 3, out _, targetSlotIndex: 0));

        Assert.False(bounded.TryMoveOrSwap(0, 0, out var sameOccupied));
        Assert.Equal(InventoryFailureReason.SameSlot, sameOccupied.FailureReason);

        Assert.False(bounded.TryMoveOrSwap(1, 1, out var sameEmpty));
        Assert.Equal(InventoryFailureReason.SameSlot, sameEmpty.FailureReason);

        Assert.False(bounded.TryMoveOrSwap(1, 0, out var emptySource));
        Assert.Equal(InventoryFailureReason.SlotEmpty, emptySource.FailureReason);

        Assert.False(bounded.TryMoveOrSwap(-1, 0, out var negFrom));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negFrom.FailureReason);

        Assert.False(bounded.TryMoveOrSwap(0, -1, out var negTo));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negTo.FailureReason);

        Assert.False(bounded.TryMoveOrSwap(3, 0, out var highFrom));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, highFrom.FailureReason);

        Assert.False(bounded.TryMoveOrSwap(0, 3, out var highTo));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, highTo.FailureReason);

        // Unbounded rejects toSlot > SlotCount and fromSlot >= SlotCount.
        var unbounded = ItemContainer.CreateUnbounded(new ContainerId("UnboundedReject"));
        Assert.True(unbounded.TryAdd(potion, 2, out _)); // SlotCount = 1

        Assert.False(unbounded.TryMoveOrSwap(0, 2, out var unboundedTooHighTo));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, unboundedTooHighTo.FailureReason);

        Assert.False(unbounded.TryMoveOrSwap(1, 0, out var unboundedTooHighFrom));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, unboundedTooHighFrom.FailureReason);

        // Invalid enum throws ArgumentException.
        Assert.Throws<ArgumentException>(() => bounded.TryMoveOrSwap(0, 1, out _, (InventoryExecutionMode)99));

        // State unchanged.
        Assert.Equal(3, bounded.GetSlot(0)!.Value.Count);
        Assert.Null(bounded.GetSlot(1));
        Assert.Null(bounded.GetSlot(2));
        Assert.Equal(1, unbounded.SlotCount);
        Assert.Equal(2, unbounded.GetSlot(0)!.Value.Count);
    }

    [Fact]
    public void TryMoveOrSwap_PreviewHasZeroSideEffects_AndCommitRevalidatesLiveState()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("PreviewBag"), capacity: 2);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        Assert.True(bag.TryAdd(potion, 3, out _, targetSlotIndex: 0));

        Assert.True(bag.TryMoveOrSwap(0, 1, out var preview, InventoryExecutionMode.Preview));
        Assert.True(preview.IsSuccess);
        Assert.Equal(InventoryExecutionMode.Preview, preview.ExecutionMode);
        Assert.Equal(3, bag.GetSlot(0)!.Value.Count);
        Assert.Null(bag.GetSlot(1));

        // State mutates after preview (slot 0 emptied) -> Commit must re-validate and fail.
        Assert.True(bag.TryRemove(0, 3, out _));
        Assert.False(bag.TryMoveOrSwap(0, 1, out var staleCommit));
        Assert.Equal(InventoryFailureReason.SlotEmpty, staleCommit.FailureReason);
        Assert.True(bag.IsEmpty);
    }

    [Fact]
    public void TryMoveOrSwap_IdenticalFullFlyweightOrUnmergeableSameReferenceStacks_ReturnsNoChangeWithZeroEvents()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("NoOpSwapBag"), capacity: 4);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var unmergeable = new TestUnmergeableStackableItem(new ItemId(20), maxStack: 5);

        Assert.True(bag.TryAdd(potion, 5, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(potion, 5, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(unmergeable, 3, out _, targetSlotIndex: 2));
        Assert.True(bag.TryAdd(unmergeable, 3, out _, targetSlotIndex: 3));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // 1. Flyweight equal full stacks: Commit & Preview both return false + NoChange + 0 events
        Assert.False(bag.TryMoveOrSwap(0, 1, out var flyPreview, InventoryExecutionMode.Preview));
        Assert.False(flyPreview.IsSuccess);
        Assert.Equal(InventoryFailureReason.NoChange, flyPreview.FailureReason);
        Assert.Equal(InventoryExecutionMode.Preview, flyPreview.ExecutionMode);

        Assert.False(bag.TryMoveOrSwap(0, 1, out var flyCommit, InventoryExecutionMode.Commit));
        Assert.False(flyCommit.IsSuccess);
        Assert.Equal(InventoryFailureReason.NoChange, flyCommit.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, flyCommit.ExecutionMode);

        // 2. Same-reference equal unmergeable stacks: Commit & Preview both return false + NoChange + 0 events
        Assert.False(bag.TryMoveOrSwap(2, 3, out var unmergePreview, InventoryExecutionMode.Preview));
        Assert.False(unmergePreview.IsSuccess);
        Assert.Equal(InventoryFailureReason.NoChange, unmergePreview.FailureReason);
        Assert.Equal(InventoryExecutionMode.Preview, unmergePreview.ExecutionMode);

        Assert.False(bag.TryMoveOrSwap(2, 3, out var unmergeCommit, InventoryExecutionMode.Commit));
        Assert.False(unmergeCommit.IsSuccess);
        Assert.Equal(InventoryFailureReason.NoChange, unmergeCommit.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, unmergeCommit.ExecutionMode);

        Assert.Empty(events);
        Assert.Equal(5, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(5, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(3, bag.GetSlot(2)!.Value.Count);
        Assert.Equal(3, bag.GetSlot(3)!.Value.Count);
    }
}
