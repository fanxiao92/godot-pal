using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerTryAddTests
{
    [Fact]
    public void SingleTryAdd_FillsCompatiblePartialStacksAscending_BeforeLowestEmptySlot()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Bag"), capacity: 5);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var blocker = new SimpleInventoryItem(new ItemId(99), maxStack: 1);

        // Place partial potion stacks at slots 1 and 3, blocker at slot 2, leaving slots 0 and 4 empty.
        Assert.True(bag.TryAdd(potion, 6, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(blocker, 1, out _, targetSlotIndex: 2));
        Assert.True(bag.TryAdd(potion, 7, out _, targetSlotIndex: 3));

        // Add 10 more potions: fills slot 1 (+4 -> 10), slot 3 (+3 -> 10), then lowest empty slot 0 (+3).
        Assert.True(bag.TryAdd(potion, 10, out var result));

        Assert.True(result.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, result.FailureReason);
        Assert.Equal(10, result.RequestedQuantity);
        Assert.Equal(10, result.AppliedQuantity);
        Assert.Equal(0, result.RemainingQuantity);
        Assert.False(result.IsPartial);
        Assert.Equal(InventoryExecutionMode.Commit, result.ExecutionMode);

        Assert.Equal(3, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(10, bag.GetSlot(1)!.Value.Count);
        Assert.Same(blocker, bag.GetSlot(2)!.Value.Item);
        Assert.Equal(10, bag.GetSlot(3)!.Value.Count);
        Assert.Null(bag.GetSlot(4));
        Assert.Equal(23, bag.GetTotalCount(potion.ItemId));
    }

    [Fact]
    public void Bounded_ZeroEmptySlots_StillAcceptsIntoCompatiblePartialStackHeadroom()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("FullSlotsBag"), capacity: 2);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var sword = new SimpleInventoryItem(new ItemId(20), maxStack: 1);

        Assert.True(bag.TryAdd(potion, 6, out _));
        Assert.True(bag.TryAdd(sword, 1, out _));
        Assert.Equal(2, bag.OccupiedSlotCount);

        // No empty slots left, but slot 0 has 4 headroom.
        Assert.True(bag.TryAdd(potion, 4, out var addResult));
        Assert.True(addResult.IsSuccess);
        Assert.Equal(4, addResult.AppliedQuantity);
        Assert.Equal(0, addResult.RemainingQuantity);
        Assert.Equal(10, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(10, bag.GetTotalCount(potion.ItemId));

        // Now truly full: adding 1 more fails with zero mutation.
        Assert.False(bag.TryAdd(potion, 1, out var failResult));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, failResult.FailureReason);
        Assert.Equal(1, failResult.RequestedQuantity);
        Assert.Equal(0, failResult.AppliedQuantity);
        Assert.Equal(1, failResult.RemainingQuantity);
        Assert.Equal(10, bag.GetTotalCount(potion.ItemId));
    }

    [Fact]
    public void SingleTryAdd_InsufficientCapacity_AllOrNothingMutatesNothing_AllowPartialAddsMaximum()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("SmallBag"), capacity: 2);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var sword = new SimpleInventoryItem(new ItemId(20), maxStack: 1);

        Assert.True(bag.TryAdd(potion, 7, out _));
        Assert.True(bag.TryAdd(sword, 1, out _));

        // Default AllOrNothing rejects 5 when only 3 headroom exists -> zero mutation.
        Assert.False(bag.TryAdd(potion, 5, out var aonResult));
        Assert.False(aonResult.IsSuccess);
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, aonResult.FailureReason);
        Assert.Equal(5, aonResult.RequestedQuantity);
        Assert.Equal(0, aonResult.AppliedQuantity);
        Assert.Equal(5, aonResult.RemainingQuantity);
        Assert.Equal(7, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(7, bag.GetTotalCount(potion.ItemId));

        // Explicit AllowPartial adds 3 and reports RemainingQuantity = 2.
        Assert.True(bag.TryAdd(potion, 5, out var partialResult, partialMode: InventoryPartialMode.AllowPartial));
        Assert.True(partialResult.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, partialResult.FailureReason);
        Assert.Equal(5, partialResult.RequestedQuantity);
        Assert.Equal(3, partialResult.AppliedQuantity);
        Assert.Equal(2, partialResult.RemainingQuantity);
        Assert.True(partialResult.IsPartial);
        Assert.Equal(10, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(10, bag.GetTotalCount(potion.ItemId));

        // Explicit AllowPartial returns false when 0 units can be added.
        Assert.False(bag.TryAdd(potion, 5, out var zeroFitResult, partialMode: InventoryPartialMode.AllowPartial));
        Assert.False(zeroFitResult.IsSuccess);
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, zeroFitResult.FailureReason);
        Assert.Equal(0, zeroFitResult.AppliedQuantity);
        Assert.Equal(5, zeroFitResult.RemainingQuantity);
        Assert.Equal(10, bag.GetTotalCount(potion.ItemId));
    }

    [Fact]
    public void ExplicitTargetSlot_EnforcesBoundsHeadroomCompatibilityAndUnboundedSlotCountLimit()
    {
        var bounded = ItemContainer.CreateBounded(new ContainerId("Bounded"), capacity: 3);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var herb = new SimpleInventoryItem(new ItemId(11), maxStack: 10);
        var sword = new SimpleInventoryItem(new ItemId(20), maxStack: 1);

        // Out of range on Bounded
        Assert.False(bounded.TryAdd(potion, 1, out var negSlot, targetSlotIndex: -1));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negSlot.FailureReason);

        Assert.False(bounded.TryAdd(potion, 1, out var highSlot, targetSlotIndex: 3));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, highSlot.FailureReason);

        // Explicit target slot does NOT spill into other slots when count > MaxStack under AllOrNothing.
        Assert.False(bounded.TryAdd(potion, 12, out var spillReject, targetSlotIndex: 1));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, spillReject.FailureReason);
        Assert.True(bounded.IsEmpty);

        // AllowPartial on explicit target slot caps at MaxStack.
        Assert.True(bounded.TryAdd(potion, 12, out var partialTarget, targetSlotIndex: 1, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(10, partialTarget.AppliedQuantity);
        Assert.Equal(2, partialTarget.RemainingQuantity);
        Assert.True(partialTarget.IsPartial);
        Assert.Null(bounded.GetSlot(0));
        Assert.Equal(10, bounded.GetSlot(1)!.Value.Count);
        Assert.Null(bounded.GetSlot(2));

        // Full compatible target slot rejects with InsufficientCapacity.
        Assert.False(bounded.TryAdd(potion, 1, out var fullSlot, targetSlotIndex: 1, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, fullSlot.FailureReason);

        // Incompatible stackable into occupied slot -> IncompatibleItems.
        Assert.False(bounded.TryAdd(herb, 1, out var incompatible, targetSlotIndex: 1));
        Assert.Equal(InventoryFailureReason.IncompatibleItems, incompatible.FailureReason);

        // Non-stackable into occupied slot -> SlotOccupied.
        Assert.False(bounded.TryAdd(sword, 1, out var occupied, targetSlotIndex: 1));
        Assert.Equal(InventoryFailureReason.SlotOccupied, occupied.FailureReason);

        // Compatible partial target slot with AllowPartial and AllOrNothing.
        Assert.True(bounded.TryAdd(herb, 6, out _, targetSlotIndex: 2));
        Assert.False(bounded.TryAdd(herb, 5, out var partialReject, targetSlotIndex: 2));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, partialReject.FailureReason);
        Assert.Equal(6, bounded.GetSlot(2)!.Value.Count);

        Assert.True(bounded.TryAdd(herb, 5, out var partialMerge, targetSlotIndex: 2, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(4, partialMerge.AppliedQuantity);
        Assert.Equal(1, partialMerge.RemainingQuantity);
        Assert.Equal(10, bounded.GetSlot(2)!.Value.Count);

        // Unbounded explicit target slot limited to 0..SlotCount.
        var unbounded = ItemContainer.CreateUnbounded(new ContainerId("Unbounded"));
        Assert.False(unbounded.TryAdd(potion, 1, out var ubTooHigh0, targetSlotIndex: 1));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, ubTooHigh0.FailureReason);
        Assert.Equal(0, unbounded.SlotCount);

        Assert.True(unbounded.TryAdd(potion, 3, out _, targetSlotIndex: 0)); // appends at 0 -> SlotCount = 1
        Assert.Equal(1, unbounded.SlotCount);

        Assert.True(unbounded.TryAdd(herb, 2, out _, targetSlotIndex: 1)); // appends at SlotCount (1) -> SlotCount = 2
        Assert.Equal(2, unbounded.SlotCount);

        Assert.False(unbounded.TryAdd(sword, 1, out var ubTooHigh2, targetSlotIndex: 3)); // > SlotCount (2)
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, ubTooHigh2.FailureReason);
        Assert.Equal(2, unbounded.SlotCount);
    }

    [Fact]
    public void ExternalCustomItems_FlyweightStackable_DistinctUniqueInstances_AndCustomCanStackWith()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("HeroBag"));

        // 1. Shared immutable flyweight stackable prototype (zero cloning across splits/stacks).
        var flyweightElixir = new FlyweightStackableItem(new ItemId(100), maxStack: 10, label: "Elixir");
        Assert.True(bag.TryAdd(flyweightElixir, 25, out _)); // slots 0(10), 1(10), 2(5)
        Assert.True(bag.TryAdd(flyweightElixir, 8, out _));  // slot 2(10), slot 3(3)

        Assert.Equal(33, bag.GetTotalCount(flyweightElixir.ItemId));
        for (int i = 0; i < 4; i++)
        {
            Assert.Same(flyweightElixir, bag.GetSlot(i)!.Value.Item);
        }

        // 2. Two distinct non-stackable instances sharing the exact same ItemId.
        var bladeA = new UniqueEquipmentItem(new ItemId(500), attackBonus: 12, name: "IronBlade+1");
        var bladeB = new UniqueEquipmentItem(new ItemId(500), attackBonus: 25, name: "IronBlade+5");
        Assert.True(bag.TryAdd(bladeA, 1, out _)); // slot 4
        Assert.True(bag.TryAdd(bladeB, 1, out _)); // slot 5

        Assert.Equal(2, bag.GetTotalCount(new ItemId(500)));
        Assert.Same(bladeA, bag.GetSlot(4)!.Value.Item);
        Assert.Same(bladeB, bag.GetSlot(5)!.Value.Item);
        Assert.NotSame(bag.GetSlot(4)!.Value.Item, bag.GetSlot(5)!.Value.Item);

        // Duplicate non-stackable reference into same container MUST be rejected (auto and explicit slot).
        Assert.False(bag.TryAdd(bladeA, 1, out var dupAuto));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupAuto.FailureReason);
        Assert.False(bag.TryAdd(bladeB, 1, out var dupExplicit, targetSlotIndex: 6));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupExplicit.FailureReason);
        Assert.Equal(2, bag.GetTotalCount(new ItemId(500)));

        // 3. Custom CanStackWith (same ItemId & MaxStack > 1, compatibility governed by Quality).
        var gemCommon1 = new QualityGemItem(new ItemId(700), maxStack: 10, quality: "Common");
        var gemCommon2 = new QualityGemItem(new ItemId(700), maxStack: 10, quality: "Common");
        var gemRare = new QualityGemItem(new ItemId(700), maxStack: 10, quality: "Rare");

        Assert.True(bag.TryAdd(gemCommon1, 4, out _)); // slot 6: Common(4)
        Assert.True(bag.TryAdd(gemRare, 3, out _));    // slot 7: Rare(3) (cannot stack with Common)
        Assert.True(bag.TryAdd(gemCommon2, 5, out _)); // merges into slot 6 -> Common(9), keeps original ref

        Assert.Equal(12, bag.GetTotalCount(new ItemId(700)));
        Assert.Equal(9, bag.GetSlot(6)!.Value.Count);
        Assert.Same(gemCommon1, bag.GetSlot(6)!.Value.Item);
        Assert.Equal(3, bag.GetSlot(7)!.Value.Count);
        Assert.Same(gemRare, bag.GetSlot(7)!.Value.Item);
    }

    [Fact]
    public void BatchTryAdd_MergesCompatibleEntries_SeparatesUniqueInstances_AndCommitsAtomically()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("LootBag"), capacity: 5);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var gemCommonA = new QualityGemItem(new ItemId(700), maxStack: 10, quality: "Common");
        var gemCommonB = new QualityGemItem(new ItemId(700), maxStack: 10, quality: "Common");
        var gemRare = new QualityGemItem(new ItemId(700), maxStack: 10, quality: "Rare");
        var sword1 = new UniqueEquipmentItem(new ItemId(500), attackBonus: 10, name: "Sword1");
        var sword2 = new UniqueEquipmentItem(new ItemId(500), attackBonus: 20, name: "Sword2");

        // Pre-seed slot 0 with 2 potions so batch merges into existing partial stack too.
        Assert.True(bag.TryAdd(potion, 2, out _));

        InventoryItemStack[] batch =
        [
            new InventoryItemStack(potion, 2),      // merges into slot 0 -> 4
            new InventoryItemStack(gemCommonA, 3),  // slot 1 -> Common(3)
            new InventoryItemStack(gemRare, 2),     // slot 2 -> Rare(2)
            new InventoryItemStack(potion, 1),      // merges into slot 0 -> 5 (full)
            new InventoryItemStack(gemCommonB, 4),  // merges into slot 1 -> Common(7)
            new InventoryItemStack(sword1, 1),      // slot 3 -> sword1
            new InventoryItemStack(sword2, 1),      // slot 4 -> sword2
        ];

        Assert.True(bag.TryAdd(batch, out var result));
        Assert.True(result.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, result.FailureReason);
        Assert.Equal(7, result.RequestedEntryCount);
        Assert.Equal(14, result.RequestedQuantity);
        Assert.Equal(14, result.AppliedQuantity);
        Assert.Equal(0, result.RemainingQuantity);
        Assert.Null(result.FailedEntryIndex);

        Assert.Equal(5, bag.OccupiedSlotCount);
        Assert.Equal(5, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(7, bag.GetSlot(1)!.Value.Count);
        Assert.Same(gemCommonA, bag.GetSlot(1)!.Value.Item);
        Assert.Equal(2, bag.GetSlot(2)!.Value.Count);
        Assert.Same(gemRare, bag.GetSlot(2)!.Value.Item);
        Assert.Same(sword1, bag.GetSlot(3)!.Value.Item);
        Assert.Same(sword2, bag.GetSlot(4)!.Value.Item);
        Assert.Equal(9, bag.GetTotalCount(new ItemId(700)));
        Assert.Equal(2, bag.GetTotalCount(new ItemId(500)));
    }

    [Fact]
    public void BatchTryAdd_FailsAtomicallyWithZeroMutation_OnInsufficientCapacityDuplicateRefOrInvalidEntry()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("TightBag"), capacity: 2);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var existingSword = new UniqueEquipmentItem(new ItemId(500), attackBonus: 15, name: "Existing");
        var freshSwordA = new UniqueEquipmentItem(new ItemId(500), attackBonus: 20, name: "FreshA");
        var freshSwordB = new UniqueEquipmentItem(new ItemId(500), attackBonus: 25, name: "FreshB");

        Assert.True(bag.TryAdd(existingSword, 1, out _)); // slot 0 occupied, only slot 1 free.

        // 1. Insufficient capacity on entry 1 -> entry 0 MUST NOT be committed.
        InventoryItemStack[] overflowBatch =
        [
            new InventoryItemStack(potion, 5),      // fits into slot 1
            new InventoryItemStack(freshSwordA, 1), // no slot left!
        ];
        Assert.False(bag.TryAdd(overflowBatch, out var capFail));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, capFail.FailureReason);
        Assert.Equal(2, capFail.RequestedEntryCount);
        Assert.Equal(6, capFail.RequestedQuantity);
        Assert.Equal(0, capFail.AppliedQuantity);
        Assert.Equal(6, capFail.RemainingQuantity);
        Assert.Equal(1, capFail.FailedEntryIndex);
        Assert.Equal(1, bag.OccupiedSlotCount);
        Assert.Null(bag.GetSlot(1));
        Assert.Equal(0, bag.GetTotalCount(potion.ItemId));

        // 2. Duplicate non-stackable reference within same batch -> zero mutation.
        var bigBag = ItemContainer.CreateUnbounded(new ContainerId("BigBag"));
        InventoryItemStack[] dupInBatch =
        [
            new InventoryItemStack(potion, 3),
            new InventoryItemStack(freshSwordA, 1),
            new InventoryItemStack(freshSwordA, 1),
        ];
        Assert.False(bigBag.TryAdd(dupInBatch, out var dupBatchFail));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupBatchFail.FailureReason);
        Assert.Equal(2, dupBatchFail.FailedEntryIndex);
        Assert.True(bigBag.IsEmpty);
        Assert.Equal(0, bigBag.SlotCount);

        // 3. Duplicate non-stackable reference already in container -> zero mutation.
        InventoryItemStack[] dupExisting =
        [
            new InventoryItemStack(freshSwordB, 1),
            new InventoryItemStack(existingSword, 1),
        ];
        Assert.False(bag.TryAdd(dupExisting, out var dupExistingFail));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupExistingFail.FailureReason);
        Assert.Equal(1, dupExistingFail.FailedEntryIndex);
        Assert.Equal(1, bag.OccupiedSlotCount);
        Assert.Null(bag.GetSlot(1));

        // 4. Default (invalid) InventoryItemStack entry -> InvalidItem, zero mutation.
        InventoryItemStack[] invalidEntryBatch =
        [
            new InventoryItemStack(potion, 2),
            default,
        ];
        Assert.False(bag.TryAdd(invalidEntryBatch, out var invalidFail));
        Assert.Equal(InventoryFailureReason.InvalidItem, invalidFail.FailureReason);
        Assert.Equal(1, invalidFail.FailedEntryIndex);
        Assert.Equal(1, bag.OccupiedSlotCount);
        Assert.Null(bag.GetSlot(1));

        // 5. Null and empty collections -> InvalidArgument, zero mutation.
        Assert.False(bag.TryAdd((IReadOnlyCollection<InventoryItemStack>)null!, out var nullFail));
        Assert.Equal(InventoryFailureReason.InvalidArgument, nullFail.FailureReason);
        Assert.Null(nullFail.FailedEntryIndex);

        Assert.False(bag.TryAdd(Array.Empty<InventoryItemStack>(), out var emptyFail));
        Assert.Equal(InventoryFailureReason.InvalidArgument, emptyFail.FailureReason);
        Assert.Null(emptyFail.FailedEntryIndex);
    }

    [Fact]
    public void EntryValidation_RejectsAllMalformedInputsAndGuardedEdgeCasesWithZeroMutation()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("StrictBag"));
        var validStackable = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var validNonStackable = new SimpleInventoryItem(new ItemId(20), maxStack: 1);
        var invalidIdItem = new MalformedItem(ItemId.Invalid, maxStack: 5);
        var zeroMaxStackItem = new MalformedItem(new ItemId(30), maxStack: 0);
        var negativeMaxStackItem = new MalformedItem(new ItemId(31), maxStack: -2);
        var lyingNonStackable = new LyingNonStackableItem(new ItemId(40));

        Assert.False(bag.TryAdd(null!, 1, out var nullItem));
        Assert.Equal(InventoryFailureReason.InvalidItem, nullItem.FailureReason);

        Assert.False(bag.TryAdd(invalidIdItem, 1, out var badId));
        Assert.Equal(InventoryFailureReason.InvalidItem, badId.FailureReason);

        Assert.False(bag.TryAdd(zeroMaxStackItem, 1, out var zeroCap));
        Assert.Equal(InventoryFailureReason.InvalidItem, zeroCap.FailureReason);

        Assert.False(bag.TryAdd(negativeMaxStackItem, 1, out var negCap));
        Assert.Equal(InventoryFailureReason.InvalidItem, negCap.FailureReason);

        Assert.False(bag.TryAdd(validStackable, 0, out var zeroCount));
        Assert.Equal(InventoryFailureReason.InvalidArgument, zeroCount.FailureReason);

        Assert.False(bag.TryAdd(validStackable, -4, out var negCount));
        Assert.Equal(InventoryFailureReason.InvalidArgument, negCount.FailureReason);

        Assert.False(bag.TryAdd(validNonStackable, 2, out var nonStackOverOne));
        Assert.Equal(InventoryFailureReason.NotStackable, nonStackOverOne.FailureReason);

        // Even if custom item has MaxStack == 1 and returns CanStackWith == true, container enforces non-stackable rule.
        Assert.False(bag.TryAdd(lyingNonStackable, 2, out var lyingOverOne));
        Assert.Equal(InventoryFailureReason.NotStackable, lyingOverOne.FailureReason);
        Assert.True(bag.TryAdd(lyingNonStackable, 1, out _));
        Assert.False(bag.TryAdd(lyingNonStackable, 1, out var lyingDup));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, lyingDup.FailureReason);

        // Invalid enum values throw ArgumentException.
        Assert.Throws<ArgumentException>(() => bag.TryAdd(validStackable, 1, out _, partialMode: (InventoryPartialMode)99));
        Assert.Throws<ArgumentException>(() => bag.TryAdd(validStackable, 1, out _, executionMode: (InventoryExecutionMode)99));
        Assert.Throws<ArgumentException>(() => bag.TryAdd(Array.Empty<InventoryItemStack>(), out _, executionMode: (InventoryExecutionMode)99));

        // Container only holds the single valid lyingNonStackable added above.
        Assert.Equal(1, bag.OccupiedSlotCount);
        Assert.Equal(1, bag.GetTotalCount(lyingNonStackable.ItemId));
    }

    private sealed class FlyweightStackableItem : IInventoryItem
    {
        public FlyweightStackableItem(ItemId itemId, int maxStack, string label)
        {
            ItemId = itemId;
            MaxStack = maxStack;
            Label = label;
        }

        public ItemId ItemId { get; }

        public int MaxStack { get; }

        public string Label { get; }

        public bool CanStackWith(IInventoryItem other)
            => ReferenceEquals(this, other)
                || (other is FlyweightStackableItem otherFly
                    && MaxStack > 1
                    && ItemId == otherFly.ItemId
                    && MaxStack == otherFly.MaxStack
                    && string.Equals(Label, otherFly.Label, StringComparison.Ordinal));
    }

    private sealed class UniqueEquipmentItem : IInventoryItem
    {
        public UniqueEquipmentItem(ItemId itemId, int attackBonus, string name)
        {
            ItemId = itemId;
            AttackBonus = attackBonus;
            Name = name;
        }

        public ItemId ItemId { get; }

        public int MaxStack => 1;

        public int AttackBonus { get; }

        public string Name { get; }

        public bool CanStackWith(IInventoryItem other) => false;
    }

    private sealed class QualityGemItem : IInventoryItem
    {
        public QualityGemItem(ItemId itemId, int maxStack, string quality)
        {
            ItemId = itemId;
            MaxStack = maxStack;
            Quality = quality;
        }

        public ItemId ItemId { get; }

        public int MaxStack { get; }

        public string Quality { get; }

        public bool CanStackWith(IInventoryItem other)
            => other is QualityGemItem otherGem
                && MaxStack > 1
                && ItemId == otherGem.ItemId
                && MaxStack == otherGem.MaxStack
                && string.Equals(Quality, otherGem.Quality, StringComparison.Ordinal);
    }

    private sealed class MalformedItem : IInventoryItem
    {
        public MalformedItem(ItemId itemId, int maxStack)
        {
            ItemId = itemId;
            MaxStack = maxStack;
        }

        public ItemId ItemId { get; }

        public int MaxStack { get; }

        public bool CanStackWith(IInventoryItem other) => false;
    }

    private sealed class LyingNonStackableItem : IInventoryItem
    {
        public LyingNonStackableItem(ItemId itemId)
        {
            ItemId = itemId;
        }

        public ItemId ItemId { get; }

        public int MaxStack => 1;

        public bool CanStackWith(IInventoryItem other) => true;
    }
}