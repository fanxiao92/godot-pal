using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerTryTransferTests
{
    [Fact]
    public void TryTransfer_CoreAcceptance_TransferFiveWhenTargetAcceptsThree_EnforcesAllOrNothingAndAllowPartialConservation()
    {
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);

        // --- Form 1: by sourceSlotIndex + count ---
        {
            var source = ItemContainer.CreateBounded(new ContainerId("SourceBag"), capacity: 2);
            var target = ItemContainer.CreateBounded(new ContainerId("TargetChest"), capacity: 1);

            Assert.True(source.TryAdd(potion, 5, out _, targetSlotIndex: 0));
            Assert.True(target.TryAdd(potion, 2, out _, targetSlotIndex: 0)); // headroom = 3
            int combinedBefore = source.GetTotalCount(potion.ItemId) + target.GetTotalCount(potion.ItemId);

            // Default AllOrNothing: fails cleanly, both containers completely unchanged.
            Assert.False(source.TryTransfer(target, 0, 5, out var allOrNothing));
            Assert.True(allOrNothing.IsFailure);
            Assert.Equal(InventoryFailureReason.InsufficientCapacity, allOrNothing.FailureReason);
            Assert.Equal(5, allOrNothing.RequestedQuantity);
            Assert.Equal(0, allOrNothing.AppliedQuantity);
            Assert.Equal(5, allOrNothing.RemainingQuantity);
            Assert.Equal(InventoryPartialMode.AllOrNothing, allOrNothing.PartialMode);
            Assert.Equal(5, source.GetSlot(0)!.Value.Count);
            Assert.Equal(2, target.GetSlot(0)!.Value.Count);
            Assert.Equal(combinedBefore, source.GetTotalCount(potion.ItemId) + target.GetTotalCount(potion.ItemId));

            // Explicit AllowPartial: moves 3, leaves 2 in source, fills target to 5, total strictly conserved.
            Assert.True(source.TryTransfer(target, 0, 5, out var partial, partialMode: InventoryPartialMode.AllowPartial));
            Assert.True(partial.IsSuccess);
            Assert.True(partial.IsPartial);
            Assert.Equal(InventoryFailureReason.None, partial.FailureReason);
            Assert.Equal(5, partial.RequestedQuantity);
            Assert.Equal(3, partial.AppliedQuantity);
            Assert.Equal(2, partial.RemainingQuantity);
            Assert.Equal(InventoryPartialMode.AllowPartial, partial.PartialMode);

            Assert.Equal(2, source.GetSlot(0)!.Value.Count);
            Assert.Equal(5, target.GetSlot(0)!.Value.Count);
            Assert.Equal(combinedBefore, source.GetTotalCount(potion.ItemId) + target.GetTotalCount(potion.ItemId));
        }

        // --- Form 2: by ItemId + count ---
        {
            var source = ItemContainer.CreateUnbounded(new ContainerId("SourceUnbounded"));
            var target = ItemContainer.CreateBounded(new ContainerId("TargetBounded"), capacity: 1);

            Assert.True(source.TryAdd(potion, 5, out _)); // slot 0: 5
            Assert.True(source.TryAdd(potion, 2, out _)); // slot 1: 2 (trailing partial stack)
            Assert.True(target.TryAdd(potion, 2, out _)); // slot 0: 2 (headroom = 3)
            int combinedBefore = source.GetTotalCount(potion.ItemId) + target.GetTotalCount(potion.ItemId);

            // Default AllOrNothing: both unchanged.
            Assert.False(source.TryTransfer(target, potion.ItemId, 5, out var allOrNothing));
            Assert.Equal(InventoryFailureReason.InsufficientCapacity, allOrNothing.FailureReason);
            Assert.Equal(7, source.GetTotalCount(potion.ItemId));
            Assert.Equal(2, target.GetTotalCount(potion.ItemId));
            Assert.Equal(2, source.SlotCount);

            // Explicit AllowPartial: moves 3 in descending order (drains slot 1's 2 -> trims tail, then 1 from slot 0 -> 4).
            Assert.True(source.TryTransfer(target, potion.ItemId, 5, out var partial, partialMode: InventoryPartialMode.AllowPartial));
            Assert.True(partial.IsSuccess);
            Assert.True(partial.IsPartial);
            Assert.Equal(5, partial.RequestedQuantity);
            Assert.Equal(3, partial.AppliedQuantity);
            Assert.Equal(2, partial.RemainingQuantity);

            Assert.Equal(1, source.SlotCount);
            Assert.Equal(4, source.GetSlot(0)!.Value.Count);
            Assert.Equal(5, target.GetSlot(0)!.Value.Count);
            Assert.Equal(combinedBefore, source.GetTotalCount(potion.ItemId) + target.GetTotalCount(potion.ItemId));
        }
    }

    [Fact]
    public void TryTransfer_BySourceSlot_SupportsExplicitTargetPartialMinSourceTargetAndRejections()
    {
        var source = ItemContainer.CreateBounded(new ContainerId("Src"), capacity: 4);
        var target = ItemContainer.CreateBounded(new ContainerId("Dst"), capacity: 3);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 5);
        var sword = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        Assert.True(source.TryAdd(potion, 4, out _, targetSlotIndex: 0));
        Assert.True(source.TryAdd(sword, 1, out _, targetSlotIndex: 1));
        Assert.True(target.TryAdd(herb, 2, out _, targetSlotIndex: 0));
        Assert.True(target.TryAdd(potion, 3, out _, targetSlotIndex: 1)); // headroom = 2

        // Explicit compatible target slot with partial mode: request 4, slot 1 headroom is 2 -> transfers 2.
        Assert.True(source.TryTransfer(target, 0, 4, out var toExplicitPartial, targetSlotIndex: 1, partialMode: InventoryPartialMode.AllowPartial));
        Assert.True(toExplicitPartial.IsSuccess);
        Assert.Equal(2, toExplicitPartial.AppliedQuantity);
        Assert.Equal(2, toExplicitPartial.RemainingQuantity);
        Assert.Equal(2, source.GetSlot(0)!.Value.Count);
        Assert.Equal(5, target.GetSlot(1)!.Value.Count);

        // AllowPartial bounded by source availability: source slot 0 has 2, request 5 into empty target slot 2 -> transfers 2 (min(2, 5)).
        Assert.True(source.TryTransfer(target, 0, 5, out var sourceLimited, targetSlotIndex: 2, partialMode: InventoryPartialMode.AllowPartial));
        Assert.True(sourceLimited.IsSuccess);
        Assert.Equal(5, sourceLimited.RequestedQuantity);
        Assert.Equal(2, sourceLimited.AppliedQuantity);
        Assert.Equal(3, sourceLimited.RemainingQuantity);
        Assert.Null(source.GetSlot(0));
        Assert.Equal(2, target.GetSlot(2)!.Value.Count);

        // Rejections with zero mutation:
        Assert.False(source.TryTransfer(null!, 1, 1, out var nullTarget));
        Assert.Equal(InventoryFailureReason.InvalidArgument, nullTarget.FailureReason);

        Assert.False(source.TryTransfer(source, 1, 1, out var sameContainer));
        Assert.Equal(InventoryFailureReason.SameContainer, sameContainer.FailureReason);

        Assert.False(source.TryTransfer(target, 1, 0, out var zeroCount));
        Assert.Equal(InventoryFailureReason.InvalidArgument, zeroCount.FailureReason);

        Assert.False(source.TryTransfer(target, -1, 1, out var negSourceSlot));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negSourceSlot.FailureReason);

        Assert.False(source.TryTransfer(target, 0, 1, out var emptySourceSlot));
        Assert.Equal(InventoryFailureReason.SlotEmpty, emptySourceSlot.FailureReason);

        Assert.False(source.TryTransfer(target, 1, 2, out var tooManyAllOrNothing));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, tooManyAllOrNothing.FailureReason);

        Assert.False(source.TryTransfer(target, 1, 1, out var occupiedTargetForSword, targetSlotIndex: 0));
        Assert.Equal(InventoryFailureReason.SlotOccupied, occupiedTargetForSword.FailureReason);

        Assert.False(source.TryTransfer(target, 1, 1, out var outOfRangeTarget, targetSlotIndex: 3));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, outOfRangeTarget.FailureReason);

        // Duplicate non-stackable reference in target rejected.
        var dupTarget = ItemContainer.CreateUnbounded(new ContainerId("DupTarget"));
        Assert.True(dupTarget.TryAdd(sword, 1, out _));
        Assert.False(source.TryTransfer(dupTarget, 1, 1, out var dupRef));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupRef.FailureReason);

        // Transferring non-stackable to unbounded target at explicit SlotCount appends and updates refs on both sides.
        var freshTarget = ItemContainer.CreateUnbounded(new ContainerId("FreshUnbounded"));
        Assert.True(freshTarget.TryAdd(herb, 1, out _)); // slot 0
        Assert.True(source.TryTransfer(freshTarget, 1, 1, out var swordMove, targetSlotIndex: 1));
        Assert.True(swordMove.IsSuccess);
        Assert.False(source.TryFindSlot(sword, out _));
        Assert.True(freshTarget.TryFindSlot(sword, out int dstSlot));
        Assert.Equal(1, dstSlot);

        // Incompatible explicit target for stackable item -> IncompatibleItems.
        Assert.True(source.TryAdd(potion, 3, out _, targetSlotIndex: 0));
        Assert.False(source.TryTransfer(target, 0, 1, out var incompatibleExplicit, targetSlotIndex: 0));
        Assert.Equal(InventoryFailureReason.IncompatibleItems, incompatibleExplicit.FailureReason);
        Assert.Equal(3, source.GetSlot(0)!.Value.Count);

        // Invalid enum values throw ArgumentException.
        Assert.Throws<ArgumentException>(() => source.TryTransfer(target, 0, 1, out _, partialMode: (InventoryPartialMode)99));
        Assert.Throws<ArgumentException>(() => source.TryTransfer(target, 0, 1, out _, executionMode: (InventoryExecutionMode)99));
    }

    [Fact]
    public void TryTransfer_ByItemId_HandlesMixedCanStackWithVariantsNonStackablesAndDuplicateReferenceGuard()
    {
        var firePotion = new TestVariantItem(new ItemId(30), maxStack: 5, "fire");
        var icePotion = new TestVariantItem(new ItemId(30), maxStack: 5, "ice");

        // Mixed CanStackWith variants sharing the same ItemId:
        // Source has [0: fire x4, 1: ice x4]. Target is Bounded(1) with [0: fire x2] (only fire fits, headroom 3).
        var source = ItemContainer.CreateBounded(new ContainerId("VariantSrc"), capacity: 3);
        var target = ItemContainer.CreateBounded(new ContainerId("VariantDst"), capacity: 1);

        Assert.True(source.TryAdd(firePotion, 4, out _, targetSlotIndex: 0));
        Assert.True(source.TryAdd(icePotion, 4, out _, targetSlotIndex: 1));
        Assert.True(target.TryAdd(firePotion, 2, out _, targetSlotIndex: 0));

        // Transfer 3 of ItemId(30): slot 1 (ice) cannot fit, so slot 0 (fire) provides the exact 3 compatible items!
        Assert.True(source.TryTransfer(target, new ItemId(30), 3, out var variantResult));
        Assert.True(variantResult.IsSuccess);
        Assert.Equal(3, variantResult.AppliedQuantity);
        Assert.Same(firePotion, source.GetSlot(0)!.Value.Item);
        Assert.Equal(1, source.GetSlot(0)!.Value.Count);
        Assert.Same(icePotion, source.GetSlot(1)!.Value.Item);
        Assert.Equal(4, source.GetSlot(1)!.Value.Count);
        Assert.Same(firePotion, target.GetSlot(0)!.Value.Item);
        Assert.Equal(5, target.GetSlot(0)!.Value.Count);
        Assert.Equal(10, source.GetTotalCount(new ItemId(30)) + target.GetTotalCount(new ItemId(30)));

        // Non-stackables sharing ItemId + duplicate reference guard on target:
        var sword1 = new SimpleInventoryItem(new ItemId(200), maxStack: 1);
        var sword2 = new SimpleInventoryItem(new ItemId(200), maxStack: 1);
        var swordSource = ItemContainer.CreateUnbounded(new ContainerId("SwordSrc"));
        var swordTarget = ItemContainer.CreateBounded(new ContainerId("SwordDst"), capacity: 3);

        Assert.True(swordSource.TryAdd(sword1, 1, out _)); // slot 0
        Assert.True(swordSource.TryAdd(sword2, 1, out _)); // slot 1
        Assert.True(swordTarget.TryAdd(sword2, 1, out _)); // duplicate ref already in target!

        // AllOrNothing for 2 swords fails with DuplicateInstanceReference and zero mutation.
        Assert.False(swordSource.TryTransfer(swordTarget, new ItemId(200), 2, out var dupAll));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupAll.FailureReason);
        Assert.Equal(2, swordSource.GetTotalCount(new ItemId(200)));
        Assert.Equal(1, swordTarget.GetTotalCount(new ItemId(200)));

        // AllowPartial for 2 swords skips duplicate sword2 and atomically transfers sword1 (applied = 1, remaining = 1).
        Assert.True(swordSource.TryTransfer(swordTarget, new ItemId(200), 2, out var partialSword, partialMode: InventoryPartialMode.AllowPartial));
        Assert.True(partialSword.IsSuccess);
        Assert.Equal(1, partialSword.AppliedQuantity);
        Assert.Equal(1, partialSword.RemainingQuantity);
        Assert.False(swordSource.TryFindSlot(sword1, out _));
        Assert.True(swordSource.TryFindSlot(sword2, out _));
        Assert.True(swordTarget.TryFindSlot(sword1, out _));
        Assert.True(swordTarget.TryFindSlot(sword2, out _));

        // Now only sword2 remains in source (already in target) -> AllowPartial must fail with DuplicateInstanceReference (cannot transfer 0!).
        Assert.False(swordSource.TryTransfer(swordTarget, new ItemId(200), 1, out var zeroTransfer, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, zeroTransfer.FailureReason);

        // Source-limited AllowPartial by ItemId: source has 2, request 5, target has plenty of room -> transfers 2 (min(2, 5)).
        var smallSource = ItemContainer.CreateUnbounded(new ContainerId("SmallSrc"));
        var bigTarget = ItemContainer.CreateUnbounded(new ContainerId("BigDst"));
        var herb = new SimpleInventoryItem(new ItemId(77), maxStack: 10);
        Assert.True(smallSource.TryAdd(herb, 2, out _));
        Assert.True(smallSource.TryTransfer(bigTarget, herb.ItemId, 5, out var srcLimitedById, partialMode: InventoryPartialMode.AllowPartial));
        Assert.True(srcLimitedById.IsSuccess);
        Assert.True(srcLimitedById.IsPartial);
        Assert.Equal(5, srcLimitedById.RequestedQuantity);
        Assert.Equal(2, srcLimitedById.AppliedQuantity);
        Assert.Equal(3, srcLimitedById.RemainingQuantity);
        Assert.True(smallSource.IsEmpty);
        Assert.Equal(2, bigTarget.GetTotalCount(herb.ItemId));

        // Basic ItemId validation failures.
        Assert.False(swordSource.TryTransfer(null!, new ItemId(200), 1, out var nullT));
        Assert.Equal(InventoryFailureReason.InvalidArgument, nullT.FailureReason);
        Assert.False(swordSource.TryTransfer(swordSource, new ItemId(200), 1, out var sameC));
        Assert.Equal(InventoryFailureReason.SameContainer, sameC.FailureReason);
        Assert.False(swordSource.TryTransfer(swordTarget, ItemId.Invalid, 1, out var badId));
        Assert.Equal(InventoryFailureReason.InvalidArgument, badId.FailureReason);
        Assert.False(swordSource.TryTransfer(swordTarget, new ItemId(200), 0, out var badCount));
        Assert.Equal(InventoryFailureReason.InvalidArgument, badCount.FailureReason);
        Assert.False(swordSource.TryTransfer(swordTarget, new ItemId(999), 1, out var missingStock, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, missingStock.FailureReason);
    }

    [Fact]
    public void TryTransfer_ByNonStackableReference_TransfersExactInstanceAndGuardsAllInvalidPaths()
    {
        var source = ItemContainer.CreateUnbounded(new ContainerId("RefSrc"));
        var target = ItemContainer.CreateBounded(new ContainerId("RefDst"), capacity: 2);
        var swordA = new SimpleInventoryItem(new ItemId(500), maxStack: 1);
        var swordB = new SimpleInventoryItem(new ItemId(500), maxStack: 1);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);

        Assert.True(source.TryAdd(swordA, 1, out _)); // slot 0
        Assert.True(source.TryAdd(swordB, 1, out _)); // slot 1

        // Transfer swordB explicitly to target slot 1.
        Assert.True(source.TryTransfer(target, swordB, out var transferB, targetSlotIndex: 1));
        Assert.True(transferB.IsSuccess);
        Assert.Equal(1, transferB.RequestedQuantity);
        Assert.Equal(1, transferB.AppliedQuantity);
        Assert.Equal(0, transferB.RemainingQuantity);
        Assert.False(transferB.IsPartial);
        Assert.Equal(InventoryPartialMode.AllOrNothing, transferB.PartialMode);

        // Source tail trimmed, swordB now in target slot 1.
        Assert.Equal(1, source.SlotCount);
        Assert.False(source.TryFindSlot(swordB, out _));
        Assert.True(source.TryFindSlot(swordA, out int srcSlotA));
        Assert.Equal(0, srcSlotA);
        Assert.True(target.TryFindSlot(swordB, out int dstSlotB));
        Assert.Equal(1, dstSlotB);

        // Rejections:
        Assert.False(source.TryTransfer(null!, swordA, out var nullTarget));
        Assert.Equal(InventoryFailureReason.InvalidArgument, nullTarget.FailureReason);

        Assert.False(source.TryTransfer(source, swordA, out var sameContainer));
        Assert.Equal(InventoryFailureReason.SameContainer, sameContainer.FailureReason);

        Assert.False(source.TryTransfer(target, (IInventoryItem)null!, out var nullItem));
        Assert.Equal(InventoryFailureReason.InvalidItem, nullItem.FailureReason);

        Assert.False(source.TryTransfer(target, potion, out var stackableItem));
        Assert.Equal(InventoryFailureReason.InvalidArgument, stackableItem.FailureReason);

        Assert.False(source.TryTransfer(target, swordB, out var notInSource));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, notInSource.FailureReason);

        Assert.False(source.TryTransfer(target, swordA, out var occupiedSlot, targetSlotIndex: 1));
        Assert.Equal(InventoryFailureReason.SlotOccupied, occupiedSlot.FailureReason);

        Assert.False(source.TryTransfer(target, swordA, out var outOfRange, targetSlotIndex: 2));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, outOfRange.FailureReason);

        // Duplicate reference already present in target.
        var dupBag = ItemContainer.CreateUnbounded(new ContainerId("DupBag"));
        Assert.True(dupBag.TryAdd(swordA, 1, out _));
        Assert.False(source.TryTransfer(dupBag, swordA, out var dupRef));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupRef.FailureReason);

        // Full bounded target rejects auto placement.
        Assert.True(target.TryAdd(potion, 1, out _, targetSlotIndex: 0)); // target full (slots 0 & 1)
        Assert.False(source.TryTransfer(target, swordA, out var fullTarget));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, fullTarget.FailureReason);
        Assert.True(source.TryFindSlot(swordA, out _));

        // Invalid execution mode throws.
        Assert.Throws<ArgumentException>(() => source.TryTransfer(target, swordA, out _, executionMode: (InventoryExecutionMode)55));
    }

    [Fact]
    public void TryTransfer_PreviewHasZeroSideEffects_AndCommitRevalidatesLiveState()
    {
        var source = ItemContainer.CreateBounded(new ContainerId("PrevSrc"), capacity: 2);
        var target = ItemContainer.CreateBounded(new ContainerId("PrevDst"), capacity: 1);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var sword = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        Assert.True(source.TryAdd(potion, 4, out _, targetSlotIndex: 0));
        Assert.True(source.TryAdd(sword, 1, out _, targetSlotIndex: 1));

        // Preview all 3 forms -> zero mutation on both containers!
        Assert.True(source.TryTransfer(target, 0, 4, out var prevSlot, executionMode: InventoryExecutionMode.Preview));
        Assert.True(prevSlot.IsSuccess);
        Assert.Equal(4, prevSlot.AppliedQuantity);
        Assert.Equal(InventoryExecutionMode.Preview, prevSlot.ExecutionMode);

        Assert.True(source.TryTransfer(target, potion.ItemId, 4, out var prevId, executionMode: InventoryExecutionMode.Preview));
        Assert.True(prevId.IsSuccess);
        Assert.Equal(4, prevId.AppliedQuantity);

        Assert.True(source.TryTransfer(target, sword, out var prevRef, executionMode: InventoryExecutionMode.Preview));
        Assert.True(prevRef.IsSuccess);
        Assert.Equal(1, prevRef.AppliedQuantity);

        Assert.Equal(4, source.GetSlot(0)!.Value.Count);
        Assert.Same(sword, source.GetSlot(1)!.Value.Item);
        Assert.True(target.IsEmpty);

        // Target fills up after preview -> live Commit re-validates and rejects all 3!
        var blocker = new SimpleInventoryItem(new ItemId(999), maxStack: 1);
        Assert.True(target.TryAdd(blocker, 1, out _));

        Assert.False(source.TryTransfer(target, 0, 4, out var staleSlot));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, staleSlot.FailureReason);

        Assert.False(source.TryTransfer(target, potion.ItemId, 4, out var staleId));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, staleId.FailureReason);

        Assert.False(source.TryTransfer(target, sword, out var staleRef));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, staleRef.FailureReason);

        Assert.Equal(4, source.GetSlot(0)!.Value.Count);
        Assert.Same(sword, source.GetSlot(1)!.Value.Item);
        Assert.Same(blocker, target.GetSlot(0)!.Value.Item);
    }

    [Fact]
    public void TryTransfer_ByItemId_MixedCapacityBlockedValidNonStackableAndDuplicateRef_ReportsInsufficientCapacity()
    {
        var swordId = new ItemId(505);
        var swordDup = new SimpleInventoryItem(swordId, maxStack: 1);
        var swordValid = new SimpleInventoryItem(swordId, maxStack: 1);

        // Order A: slot 0 = dup, slot 1 = valid; target bounded(1) already full with swordDup.
        var sourceA = ItemContainer.CreateBounded(new ContainerId("MixSrcA"), capacity: 2);
        var targetA = ItemContainer.CreateBounded(new ContainerId("MixDstA"), capacity: 1);
        Assert.True(sourceA.TryAdd(swordDup, 1, out _, targetSlotIndex: 0));
        Assert.True(sourceA.TryAdd(swordValid, 1, out _, targetSlotIndex: 1));
        Assert.True(targetA.TryAdd(swordDup, 1, out _, targetSlotIndex: 0));

        Assert.False(sourceA.TryTransfer(targetA, swordId, 1, out var resAAll, InventoryPartialMode.AllOrNothing));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, resAAll.FailureReason);
        Assert.False(sourceA.TryTransfer(targetA, swordId, 1, out var resAPartial, InventoryPartialMode.AllowPartial));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, resAPartial.FailureReason);

        // Order B: slot 0 = valid, slot 1 = dup; target bounded(1) already full with swordDup.
        var sourceB = ItemContainer.CreateBounded(new ContainerId("MixSrcB"), capacity: 2);
        var targetB = ItemContainer.CreateBounded(new ContainerId("MixDstB"), capacity: 1);
        Assert.True(sourceB.TryAdd(swordValid, 1, out _, targetSlotIndex: 0));
        Assert.True(sourceB.TryAdd(swordDup, 1, out _, targetSlotIndex: 1));
        Assert.True(targetB.TryAdd(swordDup, 1, out _, targetSlotIndex: 0));

        Assert.False(sourceB.TryTransfer(targetB, swordId, 1, out var resBAll, InventoryPartialMode.AllOrNothing));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, resBAll.FailureReason);
        Assert.False(sourceB.TryTransfer(targetB, swordId, 1, out var resBPartial, InventoryPartialMode.AllowPartial));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, resBPartial.FailureReason);

        // Control: target has enough capacity for swordValid, so only swordDup blocks transferring 2 -> DuplicateInstanceReference.
        var targetHasRoom = ItemContainer.CreateBounded(new ContainerId("MixDstRoom"), capacity: 3);
        Assert.True(targetHasRoom.TryAdd(swordDup, 1, out _));
        Assert.False(sourceA.TryTransfer(targetHasRoom, swordId, 2, out var resDupOnly, InventoryPartialMode.AllOrNothing));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, resDupOnly.FailureReason);

        // Zero mutation on all failures.
        Assert.Equal(2, sourceA.GetTotalCount(swordId));
        Assert.Equal(1, targetA.GetTotalCount(swordId));
        Assert.Equal(2, sourceB.GetTotalCount(swordId));
        Assert.Equal(1, targetB.GetTotalCount(swordId));
        Assert.Equal(1, targetHasRoom.GetTotalCount(swordId));
    }

    [Fact]
    public void CompoundOperations_IdenticalSequencesProduceIdenticalDeterministicLayoutsAcrossRuns()
    {
        var run1 = RunFullCompoundScenario();
        var run2 = RunFullCompoundScenario();
        var run3 = RunFullCompoundScenario();

        Assert.Equal(run1, run2);
        Assert.Equal(run2, run3);
    }

    private static string RunFullCompoundScenario()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("HeroBag"));
        var chest = ItemContainer.CreateBounded(new ContainerId("TownChest"), capacity: 4);

        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 4);
        var swordA = new SimpleInventoryItem(new ItemId(100), maxStack: 1);
        var swordB = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        Assert.True(bag.TryAdd(
            [
                new InventoryItemStack(potion, 9),
                new InventoryItemStack(swordA, 1),
                new InventoryItemStack(herb, 6),
                new InventoryItemStack(swordB, 1),
            ],
            out _));

        Assert.True(bag.TrySplit(0, 2, out _));
        Assert.True(bag.TryMoveOrSwap(1, 0, out _));
        Assert.True(bag.TryMoveOrSwap(2, 4, out _));
        Assert.True(bag.TryTransfer(chest, potion.ItemId, 6, out _, partialMode: InventoryPartialMode.AllowPartial));
        Assert.True(bag.TryTransfer(chest, swordA, out _));
        Assert.True(chest.TryTransfer(bag, 0, 3, out _, partialMode: InventoryPartialMode.AllowPartial));
        Assert.True(bag.TryCompact(out _, mergeCompatibleStacks: true));
        Assert.True(chest.TryCompact(out _, mergeCompatibleStacks: true));

        // Strict conservation across both containers after full compound sequence.
        Assert.Equal(9, bag.GetTotalCount(potion.ItemId) + chest.GetTotalCount(potion.ItemId));
        Assert.Equal(6, bag.GetTotalCount(herb.ItemId) + chest.GetTotalCount(herb.ItemId));
        Assert.Equal(2, bag.GetTotalCount(swordA.ItemId) + chest.GetTotalCount(swordA.ItemId));

        return $"{Snapshot(bag)}||{Snapshot(chest)}";
    }

    private static string Snapshot(ItemContainer container)
    {
        var occupied = container.GetOccupiedSlots();
        var parts = new string[occupied.Count + 1];
        parts[0] = $"{container.ContainerId.Value}:{container.SlotCount}/{container.OccupiedSlotCount}";
        for (int i = 0; i < occupied.Count; i++)
        {
            var e = occupied[i];
            parts[i + 1] = $"{e.SlotIndex}={e.ItemId.Value}x{e.Count}";
        }

        return string.Join(",", parts);
    }
}
