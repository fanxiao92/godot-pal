using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerTryCompactTests
{
    [Fact]
    public void TryCompact_WithoutMerge_PacksOccupiedSlotsToLowestIndicesAndPreservesTotalsAndReferences()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("CompactBag"), capacity: 6);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var swordA = new SimpleInventoryItem(new ItemId(100), maxStack: 1);
        var swordB = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        Assert.True(bag.TryAdd(potion, 3, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(swordA, 1, out _, targetSlotIndex: 3));
        Assert.True(bag.TryAdd(potion, 4, out _, targetSlotIndex: 4));
        Assert.True(bag.TryAdd(swordB, 1, out _, targetSlotIndex: 5));

        Assert.True(bag.TryCompact(out var compactResult, mergeCompatibleStacks: false));
        Assert.True(compactResult.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, compactResult.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, compactResult.ExecutionMode);

        // Order preserved, packed into 0..3, compatible stacks NOT merged.
        Assert.Equal(3, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(potion.ItemId, bag.GetSlot(0)!.Value.ItemId);
        Assert.Same(swordA, bag.GetSlot(1)!.Value.Item);
        Assert.Equal(4, bag.GetSlot(2)!.Value.Count);
        Assert.Equal(potion.ItemId, bag.GetSlot(2)!.Value.ItemId);
        Assert.Same(swordB, bag.GetSlot(3)!.Value.Item);
        Assert.Null(bag.GetSlot(4));
        Assert.Null(bag.GetSlot(5));

        Assert.Equal(7, bag.GetTotalCount(potion.ItemId));
        Assert.Equal(2, bag.GetTotalCount(swordA.ItemId));
        Assert.True(bag.TryFindSlot(swordA, out int slotA));
        Assert.True(bag.TryFindSlot(swordB, out int slotB));
        Assert.Equal(1, slotA);
        Assert.Equal(3, slotB);

        // Calling TryCompact(mergeCompatibleStacks: false) again yields NoChange.
        Assert.False(bag.TryCompact(out var noChange, mergeCompatibleStacks: false));
        Assert.Equal(InventoryFailureReason.NoChange, noChange.FailureReason);
    }

    [Fact]
    public void TryCompact_WithMerge_MergesCompatibleStacksRespectsCustomCompatibilityAndTrimsUnboundedTail()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("MergeCompactBag"));
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var firePotion = new CustomVariantItem(new ItemId(30), maxStack: 5, "fire");
        var icePotion = new CustomVariantItem(new ItemId(30), maxStack: 5, "ice");
        var sword = new SimpleInventoryItem(new ItemId(100), maxStack: 1);

        // Build scattered layout: [0: empty, 1: potion x3, 2: fire x2, 3: empty, 4: potion x4, 5: ice x3, 6: sword, 7: fire x4]
        Assert.True(bag.TryAdd(potion, 3, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(firePotion, 2, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(potion, 4, out _, targetSlotIndex: 2));
        Assert.True(bag.TryAdd(icePotion, 3, out _, targetSlotIndex: 3));
        Assert.True(bag.TryAdd(sword, 1, out _, targetSlotIndex: 4));
        Assert.True(bag.TryAdd(firePotion, 4, out _, targetSlotIndex: 5));
        // Move slot 0 to slot 6 to create hole at 0 (so we have both holes and partial stacks).
        Assert.True(bag.TryMoveOrSwap(0, 6, out _));

        int potionBefore = bag.GetTotalCount(potion.ItemId);
        int variantBefore = bag.GetTotalCount(firePotion.ItemId);
        int swordBefore = bag.GetTotalCount(sword.ItemId);

        Assert.True(bag.TryCompact(out var compactMerge, mergeCompatibleStacks: true));
        Assert.True(compactMerge.IsSuccess);

        // Expected ascending order merge:
        // slot 1: fire x2 -> slot 0: fire x2, then slot 5: fire x4 merges 3 -> slot 0: fire x5, remainder fire x1
        // slot 2: potion x4 -> slot 1: potion x4, then slot 6: potion x3 merges 1 -> slot 1: potion x5, remainder potion x2
        // slot 3: ice x3 -> slot 2: ice x3 (cannot merge with fire!)
        // slot 4: sword -> slot 3: sword
        // slot 5 remainder: fire x1 -> slot 4: fire x1
        // slot 6 remainder: potion x2 -> slot 5: potion x2
        Assert.Equal(6, bag.SlotCount);
        Assert.Equal(6, bag.OccupiedSlotCount);

        Assert.Same(firePotion, bag.GetSlot(0)!.Value.Item);
        Assert.Equal(5, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(potion.ItemId, bag.GetSlot(1)!.Value.ItemId);
        Assert.Equal(5, bag.GetSlot(1)!.Value.Count);
        Assert.Same(icePotion, bag.GetSlot(2)!.Value.Item);
        Assert.Equal(3, bag.GetSlot(2)!.Value.Count);
        Assert.Same(sword, bag.GetSlot(3)!.Value.Item);
        Assert.Same(firePotion, bag.GetSlot(4)!.Value.Item);
        Assert.Equal(1, bag.GetSlot(4)!.Value.Count);
        Assert.Equal(potion.ItemId, bag.GetSlot(5)!.Value.ItemId);
        Assert.Equal(2, bag.GetSlot(5)!.Value.Count);

        // Strict conservation across every ItemId.
        Assert.Equal(potionBefore, bag.GetTotalCount(potion.ItemId));
        Assert.Equal(variantBefore, bag.GetTotalCount(firePotion.ItemId));
        Assert.Equal(swordBefore, bag.GetTotalCount(sword.ItemId));
        Assert.True(bag.TryFindSlot(sword, out int swordSlot));
        Assert.Equal(3, swordSlot);

        // Already compacted and merged -> NoChange.
        Assert.False(bag.TryCompact(out var secondCompact, mergeCompatibleStacks: true));
        Assert.Equal(InventoryFailureReason.NoChange, secondCompact.FailureReason);
    }

    [Fact]
    public void TryCompact_EmptyAndAlreadyCompactContainersReturnNoChange_AndPreviewIsSideEffectFree()
    {
        var emptyBounded = ItemContainer.CreateBounded(new ContainerId("EmptyBounded"), capacity: 3);
        var emptyUnbounded = ItemContainer.CreateUnbounded(new ContainerId("EmptyUnbounded"));

        Assert.False(emptyBounded.TryCompact(out var r1));
        Assert.Equal(InventoryFailureReason.NoChange, r1.FailureReason);
        Assert.False(emptyUnbounded.TryCompact(out var r2, mergeCompatibleStacks: true));
        Assert.Equal(InventoryFailureReason.NoChange, r2.FailureReason);

        // Packed-without-holes but mergeable partial stacks:
        // mergeCompatibleStacks=false -> NoChange; mergeCompatibleStacks=true -> Preview succeeds with zero mutation.
        var bag = ItemContainer.CreateBounded(new ContainerId("PackedMergeable"), capacity: 4);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        Assert.True(bag.TryAdd(potion, 2, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(potion, 2, out _, targetSlotIndex: 1));

        Assert.False(bag.TryCompact(out var noHoleResult, mergeCompatibleStacks: false));
        Assert.Equal(InventoryFailureReason.NoChange, noHoleResult.FailureReason);

        Assert.True(bag.TryCompact(out var previewMerge, mergeCompatibleStacks: true, InventoryExecutionMode.Preview));
        Assert.True(previewMerge.IsSuccess);
        Assert.Equal(InventoryExecutionMode.Preview, previewMerge.ExecutionMode);
        // Zero mutation after preview!
        Assert.Equal(2, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(2, bag.GetSlot(1)!.Value.Count);

        // State changes (slot 1 removed) -> live Commit re-validates and now returns NoChange!
        Assert.True(bag.TryRemove(1, 2, out _));
        Assert.False(bag.TryCompact(out var staleCommit, mergeCompatibleStacks: true));
        Assert.Equal(InventoryFailureReason.NoChange, staleCommit.FailureReason);
        Assert.Equal(2, bag.GetSlot(0)!.Value.Count);

        Assert.Throws<ArgumentException>(() => bag.TryCompact(out _, executionMode: (InventoryExecutionMode)42));
    }

    private sealed class CustomVariantItem : IInventoryItem
    {
        public CustomVariantItem(ItemId itemId, int maxStack, string variant)
        {
            ItemId = itemId;
            MaxStack = maxStack;
            Variant = variant;
        }

        public ItemId ItemId { get; }

        public int MaxStack { get; }

        public string Variant { get; }

        public bool CanStackWith(IInventoryItem other)
            => other is CustomVariantItem typed
                && ItemId == typed.ItemId
                && MaxStack == typed.MaxStack
                && string.Equals(Variant, typed.Variant, StringComparison.Ordinal);
    }
}
