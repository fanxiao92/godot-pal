using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerTryRemoveAndPreviewTests
{
    [Fact]
    public void TryRemoveByItemId_DrainsStacksInDescendingSlotIndexOrder_AndTrimsUnboundedTail()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("PotionBag"));
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var blocker = new SimpleInventoryItem(new ItemId(99), maxStack: 1);

        Assert.True(bag.TryAdd(potion, 10, out _)); // slot 0: 10
        Assert.True(bag.TryAdd(blocker, 1, out _)); // slot 1: blocker
        Assert.True(bag.TryAdd(potion, 10, out _)); // slot 2: 10
        Assert.True(bag.TryAdd(potion, 3, out _));  // slot 3: 3 (trailing partial stack)

        // Remove 5 -> must drain slot 3 (3) completely first, then take 2 from slot 2 -> slot 2 becomes 8, slot 0 stays 10.
        Assert.True(bag.TryRemove(potion.ItemId, 5, out var result));
        Assert.True(result.IsSuccess);
        Assert.Equal(5, result.RequestedQuantity);
        Assert.Equal(5, result.AppliedQuantity);
        Assert.Equal(0, result.RemainingQuantity);
        Assert.False(result.IsPartial);

        Assert.Equal(3, bag.SlotCount); // slot 3 trimmed automatically!
        Assert.Equal(10, bag.GetSlot(0)!.Value.Count);
        Assert.Same(blocker, bag.GetSlot(1)!.Value.Item);
        Assert.Equal(8, bag.GetSlot(2)!.Value.Count);
        Assert.Null(bag.GetSlot(3));
        Assert.Equal(18, bag.GetTotalCount(potion.ItemId));

        // Insufficient quantity fails with zero mutation.
        Assert.False(bag.TryRemove(potion.ItemId, 19, out var insufficient));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, insufficient.FailureReason);
        Assert.Equal(19, insufficient.RequestedQuantity);
        Assert.Equal(0, insufficient.AppliedQuantity);
        Assert.Equal(19, insufficient.RemainingQuantity);
        Assert.Equal(18, bag.GetTotalCount(potion.ItemId));
        Assert.Equal(8, bag.GetSlot(2)!.Value.Count);

        // Invalid ItemId and non-positive count fail with InvalidArgument and zero mutation.
        Assert.False(bag.TryRemove(ItemId.Invalid, 1, out var badId));
        Assert.Equal(InventoryFailureReason.InvalidArgument, badId.FailureReason);
        Assert.False(bag.TryRemove(potion.ItemId, 0, out var zeroCount));
        Assert.Equal(InventoryFailureReason.InvalidArgument, zeroCount.FailureReason);
        Assert.False(bag.TryRemove(potion.ItemId, -2, out var negCount));
        Assert.Equal(InventoryFailureReason.InvalidArgument, negCount.FailureReason);
        Assert.Equal(18, bag.GetTotalCount(potion.ItemId));
    }

    [Fact]
    public void TryRemoveBySlotIndex_HandlesPartialFullClearAndRejectionsWithZeroMutation()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Bag"), capacity: 3);
        var herb = new SimpleInventoryItem(new ItemId(12), maxStack: 10);
        var sword = new SimpleInventoryItem(new ItemId(50), maxStack: 1);

        Assert.True(bag.TryAdd(herb, 6, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(sword, 1, out _, targetSlotIndex: 2));

        // Partial deduction keeps slot and reference.
        Assert.True(bag.TryRemove(0, 2, out var partial));
        Assert.True(partial.IsSuccess);
        Assert.Equal(2, partial.AppliedQuantity);
        Assert.Equal(4, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(4, bag.GetTotalCount(herb.ItemId));

        // Insufficient in slot -> zero mutation.
        Assert.False(bag.TryRemove(0, 5, out var tooMany));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, tooMany.FailureReason);
        Assert.Equal(4, bag.GetSlot(0)!.Value.Count);

        // Empty slot -> SlotEmpty.
        Assert.False(bag.TryRemove(1, 1, out var emptySlot));
        Assert.Equal(InventoryFailureReason.SlotEmpty, emptySlot.FailureReason);

        // Out of range -> SlotOutOfRange.
        Assert.False(bag.TryRemove(-1, 1, out var negSlot));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negSlot.FailureReason);
        Assert.False(bag.TryRemove(3, 1, out var highSlot));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, highSlot.FailureReason);

        // Non-positive count -> InvalidArgument (even if slot is out of range).
        Assert.False(bag.TryRemove(99, 0, out var zeroCount));
        Assert.Equal(InventoryFailureReason.InvalidArgument, zeroCount.FailureReason);

        // Exact deduction clears slot and releases non-stackable reference so it can be re-added.
        Assert.True(bag.TryRemove(2, 1, out var clearSword));
        Assert.True(clearSword.IsSuccess);
        Assert.Null(bag.GetSlot(2));
        Assert.Equal(0, bag.GetTotalCount(sword.ItemId));
        Assert.False(bag.TryFindSlot(sword, out _));
        Assert.True(bag.TryAdd(sword, 1, out _)); // reuses lowest empty slot 1
        Assert.Same(sword, bag.GetSlot(1)!.Value.Item);
    }

    [Fact]
    public void TryRemoveByNonStackableReference_RemovesExactInstanceOnlyAndRejectsInvalidInputs()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("Armory"));
        var swordA = new SimpleInventoryItem(new ItemId(500), maxStack: 1);
        var swordB = new SimpleInventoryItem(new ItemId(500), maxStack: 1);
        var swordAbsent = new SimpleInventoryItem(new ItemId(500), maxStack: 1);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);

        Assert.True(bag.TryAdd(swordA, 1, out _)); // slot 0
        Assert.True(bag.TryAdd(swordB, 1, out _)); // slot 1
        Assert.True(bag.TryAdd(potion, 5, out _)); // slot 2

        // Removing swordA removes ONLY slot 0; swordB stays untouched at slot 1!
        Assert.True(bag.TryRemove(swordA, out var removedA));
        Assert.True(removedA.IsSuccess);
        Assert.Equal(1, removedA.AppliedQuantity);
        Assert.Null(bag.GetSlot(0));
        Assert.Same(swordB, bag.GetSlot(1)!.Value.Item);
        Assert.Equal(1, bag.GetTotalCount(new ItemId(500)));

        // Removing swordA again or an absent instance fails with InsufficientQuantity.
        Assert.False(bag.TryRemove(swordA, out var alreadyGone));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, alreadyGone.FailureReason);
        Assert.False(bag.TryRemove(swordAbsent, out var absent));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, absent.FailureReason);

        // Removing a stackable item by reference is rejected with InvalidArgument.
        Assert.False(bag.TryRemove(potion, out var stackableReject));
        Assert.Equal(InventoryFailureReason.InvalidArgument, stackableReject.FailureReason);
        Assert.Equal(5, bag.GetTotalCount(potion.ItemId));

        // Null item rejected with InvalidItem.
        Assert.False(bag.TryRemove((IInventoryItem)null!, out var nullReject));
        Assert.Equal(InventoryFailureReason.InvalidItem, nullReject.FailureReason);

        // swordA can be re-added after removal and reuses slot 0.
        Assert.True(bag.TryAdd(swordA, 1, out _));
        Assert.Same(swordA, bag.GetSlot(0)!.Value.Item);

        // TryRemove by ItemId on multiple non-stackable instances removes highest slot index first and releases its reference.
        Assert.True(bag.TryRemove(new ItemId(500), 1, out var removedById));
        Assert.True(removedById.IsSuccess);
        Assert.Same(swordA, bag.GetSlot(0)!.Value.Item);
        Assert.Null(bag.GetSlot(1));
        Assert.False(bag.TryFindSlot(swordB, out _));
        Assert.True(bag.TryFindSlot(swordA, out int swordASlot));
        Assert.Equal(0, swordASlot);
        Assert.True(bag.TryAdd(swordB, 1, out _)); // released reference can be re-added cleanly
        Assert.Same(swordB, bag.GetSlot(1)!.Value.Item);
    }

    [Fact]
    public void TotalCountOverflowProtection_RejectsAddingBeyondIntMaxValueWithoutCorruption()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("HugeBag"));
        var coin = new SimpleInventoryItem(new ItemId(999), maxStack: int.MaxValue);

        Assert.True(bag.TryAdd(coin, int.MaxValue - 5, out _));
        Assert.Equal(int.MaxValue - 5, bag.GetTotalCount(coin.ItemId));

        // Adding 10 under AllOrNothing would overflow int.MaxValue -> rejected with zero mutation.
        Assert.False(bag.TryAdd(coin, 10, out var aonOverflow));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, aonOverflow.FailureReason);
        Assert.Equal(int.MaxValue - 5, bag.GetTotalCount(coin.ItemId));

        // Explicit AllowPartial caps cleanly at int.MaxValue (adds 5, remaining 5).
        Assert.True(bag.TryAdd(coin, 10, out var partialOverflow, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(5, partialOverflow.AppliedQuantity);
        Assert.Equal(5, partialOverflow.RemainingQuantity);
        Assert.Equal(int.MaxValue, bag.GetTotalCount(coin.ItemId));

        // Adding 1 more now fails cleanly even with AllowPartial (0 headroom left).
        Assert.False(bag.TryAdd(coin, 1, out var zeroRoom, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, zeroRoom.FailureReason);

        // Batch total exceeding Int32.MaxValue is rejected cleanly with InvalidArgument.
        InventoryItemStack[] hugeBatch =
        [
            new InventoryItemStack(coin, int.MaxValue - 1),
            new InventoryItemStack(coin, 10),
        ];
        Assert.False(bag.TryAdd(hugeBatch, out var batchOverflow));
        Assert.Equal(InventoryFailureReason.InvalidArgument, batchOverflow.FailureReason);
        Assert.Equal(int.MaxValue, bag.GetTotalCount(coin.ItemId));
    }

    [Fact]
    public void PreviewMode_HasZeroSideEffectsAcrossAllTryAddAndTryRemoveOverloads()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("PreviewBag"), capacity: 3);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var swordA = new SimpleInventoryItem(new ItemId(500), maxStack: 1);
        var swordB = new SimpleInventoryItem(new ItemId(500), maxStack: 1);

        Assert.True(bag.TryAdd(potion, 3, out _)); // slot 0: potion(3)
        Assert.True(bag.TryAdd(swordA, 1, out _)); // slot 1: swordA(1)

        var snapshotBefore = CaptureSnapshot(bag);

        // 1. Single auto TryAdd preview (full fit).
        Assert.True(bag.TryAdd(potion, 7, out var addPreview, executionMode: InventoryExecutionMode.Preview));
        Assert.Equal(InventoryExecutionMode.Preview, addPreview.ExecutionMode);
        Assert.Equal(7, addPreview.AppliedQuantity);
        Assert.Equal(0, addPreview.RemainingQuantity);
        Assert.Equal(snapshotBefore, CaptureSnapshot(bag));

        // 2. Single AllowPartial TryAdd preview (partial fit: 2 into slot 0 + 5 into slot 2 = 7 out of 10).
        Assert.True(bag.TryAdd(potion, 10, out var partialPreview, partialMode: InventoryPartialMode.AllowPartial, executionMode: InventoryExecutionMode.Preview));
        Assert.Equal(InventoryExecutionMode.Preview, partialPreview.ExecutionMode);
        Assert.Equal(7, partialPreview.AppliedQuantity);
        Assert.Equal(3, partialPreview.RemainingQuantity);
        Assert.True(partialPreview.IsPartial);
        Assert.Equal(snapshotBefore, CaptureSnapshot(bag));

        // 3. Explicit targetSlot TryAdd preview.
        Assert.True(bag.TryAdd(swordB, 1, out var explicitPreview, targetSlotIndex: 2, executionMode: InventoryExecutionMode.Preview));
        Assert.Equal(InventoryExecutionMode.Preview, explicitPreview.ExecutionMode);
        Assert.Equal(1, explicitPreview.AppliedQuantity);
        Assert.Equal(snapshotBefore, CaptureSnapshot(bag));

        // 4. Batch TryAdd preview.
        InventoryItemStack[] batch =
        [
            new InventoryItemStack(potion, 2),
            new InventoryItemStack(swordB, 1),
        ];
        Assert.True(bag.TryAdd(batch, out var batchPreview, executionMode: InventoryExecutionMode.Preview));
        Assert.Equal(InventoryExecutionMode.Preview, batchPreview.ExecutionMode);
        Assert.Equal(2, batchPreview.RequestedEntryCount);
        Assert.Equal(3, batchPreview.AppliedQuantity);
        Assert.Equal(snapshotBefore, CaptureSnapshot(bag));

        // 5. TryRemove by ItemId preview.
        Assert.True(bag.TryRemove(potion.ItemId, 3, out var removeIdPreview, executionMode: InventoryExecutionMode.Preview));
        Assert.Equal(InventoryExecutionMode.Preview, removeIdPreview.ExecutionMode);
        Assert.Equal(3, removeIdPreview.AppliedQuantity);
        Assert.Equal(snapshotBefore, CaptureSnapshot(bag));

        // 6. TryRemove by SlotIndex preview.
        Assert.True(bag.TryRemove(0, 2, out var removeSlotPreview, executionMode: InventoryExecutionMode.Preview));
        Assert.Equal(InventoryExecutionMode.Preview, removeSlotPreview.ExecutionMode);
        Assert.Equal(2, removeSlotPreview.AppliedQuantity);
        Assert.Equal(snapshotBefore, CaptureSnapshot(bag));

        // 7. TryRemove by non-stackable reference preview.
        Assert.True(bag.TryRemove(swordA, out var removeRefPreview, executionMode: InventoryExecutionMode.Preview));
        Assert.Equal(InventoryExecutionMode.Preview, removeRefPreview.ExecutionMode);
        Assert.Equal(1, removeRefPreview.AppliedQuantity);
        Assert.Equal(snapshotBefore, CaptureSnapshot(bag));
    }

    [Fact]
    public void Commit_RevalidatesAgainstLiveState_AndRejectsStalePreview()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("LiveCheckBag"), capacity: 2);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var swordA = new SimpleInventoryItem(new ItemId(500), maxStack: 1);
        var swordB = new SimpleInventoryItem(new ItemId(500), maxStack: 1);

        Assert.True(bag.TryAdd(potion, 5, out _)); // slot 0 full, slot 1 empty.

        // Scenario A: Single TryAdd preview succeeds, then another item takes the last slot -> Commit fails!
        Assert.True(bag.TryAdd(swordA, 1, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(bag.TryAdd(swordB, 1, out _)); // steals slot 1
        Assert.False(bag.TryAdd(swordA, 1, out var staleAddCommit));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, staleAddCommit.FailureReason);
        Assert.Same(swordB, bag.GetSlot(1)!.Value.Item);

        // Scenario B: TryRemove by ItemId preview succeeds, then partial remove drains stock -> Commit fails!
        Assert.True(bag.TryRemove(potion.ItemId, 4, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(bag.TryRemove(potion.ItemId, 2, out _)); // only 3 remain
        Assert.False(bag.TryRemove(potion.ItemId, 4, out var staleRemoveCommit));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, staleRemoveCommit.FailureReason);
        Assert.Equal(3, bag.GetTotalCount(potion.ItemId));

        // Scenario C: TryRemove by reference preview succeeds, then slot removal removes swordB -> Commit fails!
        Assert.True(bag.TryRemove(swordB, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(bag.TryRemove(1, 1, out _));
        Assert.False(bag.TryRemove(swordB, out var staleRefCommit));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, staleRefCommit.FailureReason);
        Assert.Null(bag.GetSlot(1));

        // Scenario D: Batch TryAdd preview succeeds, then capacity shrinks -> Commit fails atomically!
        InventoryItemStack[] batch =
        [
            new InventoryItemStack(potion, 2), // fits into slot 0 (3 -> 5)
            new InventoryItemStack(swordA, 1), // needs slot 1
        ];
        Assert.True(bag.TryAdd(batch, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(bag.TryAdd(swordB, 1, out _)); // occupies slot 1
        Assert.False(bag.TryAdd(batch, out var staleBatchCommit));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, staleBatchCommit.FailureReason);
        Assert.Equal(1, staleBatchCommit.FailedEntryIndex);
        Assert.Equal(3, bag.GetTotalCount(potion.ItemId)); // slot 0 untouched!
        Assert.Same(swordB, bag.GetSlot(1)!.Value.Item);
    }

    [Fact]
    public void IdenticalOperationSequences_ProduceIdenticalDeterministicLayoutsAcrossRuns()
    {
        var run1 = ExecuteDeterministicScenario();
        var run2 = ExecuteDeterministicScenario();

        Assert.Equal(run1, run2);
    }

    private static string ExecuteDeterministicScenario()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("DetBag"));
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 4);
        var sword1 = new SimpleInventoryItem(new ItemId(100), maxStack: 1);
        var sword2 = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        Assert.True(bag.TryAdd(
            [
                new InventoryItemStack(potion, 7),
                new InventoryItemStack(sword1, 1),
                new InventoryItemStack(herb, 6),
                new InventoryItemStack(potion, 4),
                new InventoryItemStack(sword2, 1),
            ],
            out _));

        Assert.True(bag.TryRemove(sword1, out _));
        Assert.True(bag.TryRemove(potion.ItemId, 3, out _));
        Assert.True(bag.TryAdd(herb, 5, out _, partialMode: InventoryPartialMode.AllowPartial));
        Assert.True(bag.TryRemove(4, 2, out _));

        return CaptureSnapshot(bag);
    }

    private static string CaptureSnapshot(ItemContainer container)
    {
        var occupied = container.GetOccupiedSlots();
        var parts = new string[occupied.Count + 1];
        parts[0] = $"{container.ContainerId.Value}|{container.CapacityMode}|{container.Capacity?.ToString() ?? "null"}|{container.SlotCount}|{container.OccupiedSlotCount}";
        for (int i = 0; i < occupied.Count; i++)
        {
            var e = occupied[i];
            parts[i + 1] = $"{e.SlotIndex}:{e.ItemId.Value}x{e.Count}(max={e.Item.MaxStack})";
        }

        return string.Join(";", parts);
    }
}