using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerTryExchangeTests
{
    [Fact]
    public void TryExchange_BoundedFullContainer_VacatedSourceSlot_ReplacesInPlaceAtomicallyAndPublishesSingleExchangeEvent()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Hero.Bag"), capacity: 4);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var oldSword = new TestUniqueEquipmentItem(new ItemId(100), attackBonus: 12, serialNumber: 1, name: "IronSword");
        var newSword = new TestUniqueEquipmentItem(new ItemId(101), attackBonus: 25, serialNumber: 2, name: "SteelSword");
        var helm = new TestUniqueEquipmentItem(new ItemId(102), attackBonus: 0, serialNumber: 3, name: "Helm");
        var boots = new TestUniqueEquipmentItem(new ItemId(103), attackBonus: 0, serialNumber: 4, name: "Boots");

        // Fill all 4/4 slots (100% full bounded container).
        Assert.True(bag.TryAdd(potion, 5, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(newSword, 1, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(helm, 1, out _, targetSlotIndex: 2));
        Assert.True(bag.TryAdd(boots, 1, out _, targetSlotIndex: 3));
        Assert.Equal(4, bag.OccupiedSlotCount);

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // Exchange slot 1 (removeCount == source.Count == 1) with oldSword in a 100% full bag.
        Assert.True(bag.TryExchange(1, 1, oldSword, 1, out var result));
        Assert.True(result.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, result.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, result.ExecutionMode);

        // Slot 1 now holds oldSword in-place; other slots are untouched.
        Assert.Equal(4, bag.OccupiedSlotCount);
        Assert.Same(oldSword, bag.GetSlot(1)!.Value.Item);
        Assert.Equal(1, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(5, bag.GetSlot(0)!.Value.Count);
        Assert.Same(helm, bag.GetSlot(2)!.Value.Item);
        Assert.Same(boots, bag.GetSlot(3)!.Value.Item);

        // Indices and totals reflect the atomic replacement.
        Assert.Equal(0, bag.GetTotalCount(newSword.ItemId));
        Assert.Equal(1, bag.GetTotalCount(oldSword.ItemId));
        Assert.False(bag.TryFindSlot(newSword, out _));
        Assert.True(bag.TryFindSlot(oldSword, out int foundSlot));
        Assert.Equal(1, foundSlot);

        // Strictly 1 immutable Exchange event with exact slot delta.
        var evt = Assert.Single(events);
        Assert.Equal(bag.ContainerId, evt.ContainerId);
        Assert.Equal(InventoryOperationKind.Exchange, evt.OperationKind);
        var delta = Assert.Single(evt.SlotDeltas);
        Assert.Equal(1, delta.SlotIndex);
        Assert.Same(newSword, delta.Before!.Value.Item);
        Assert.Equal(1, delta.Before!.Value.Count);
        Assert.Same(oldSword, delta.After!.Value.Item);
        Assert.Equal(1, delta.After!.Value.Count);
    }

    [Fact]
    public void TryExchange_VacatedSourceSlot_SpillsOverflowAboveMaxStackToPartialStacksThenLowestEmptySlot()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Spill.Bag"), capacity: 5);
        var gem = new SimpleInventoryItem(new ItemId(20), maxStack: 5);
        var questToken = new SimpleInventoryItem(new ItemId(21), maxStack: 10);

        // Layout:
        // slot 0: gem x3 (headroom 2)
        // slot 1: empty
        // slot 2: gem x4 (headroom 1)
        // slot 3: questToken x2 (sourceSlotIndex)
        // slot 4: empty
        Assert.True(bag.TryAdd(gem, 3, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(gem, 4, out _, targetSlotIndex: 2));
        Assert.True(bag.TryAdd(questToken, 2, out _, targetSlotIndex: 3));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // Exchange slot 3 (questToken x2 -> vacated) for gem x11 (MaxStack = 5):
        // - 5 into vacated slot 3 first
        // - remaining 6 spills via auto-add: +2 into slot 0 (becomes 5), +1 into slot 2 (becomes 5), +3 into lowest empty slot 1.
        Assert.True(bag.TryExchange(3, 2, gem, 11, out var result));
        Assert.True(result.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, result.FailureReason);

        Assert.Equal(5, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(3, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(5, bag.GetSlot(2)!.Value.Count);
        Assert.Equal(5, bag.GetSlot(3)!.Value.Count);
        Assert.Null(bag.GetSlot(4));
        Assert.Equal(18, bag.GetTotalCount(gem.ItemId));
        Assert.Equal(0, bag.GetTotalCount(questToken.ItemId));

        // Single Exchange event with strictly ascending SlotDeltas: [0, 1, 2, 3].
        var evt = Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Exchange, evt.OperationKind);
        Assert.Equal([0, 1, 2, 3], evt.SlotDeltas.Select(d => d.SlotIndex).ToArray());
        Assert.Equal(3, evt.SlotDeltas[0].Before!.Value.Count);
        Assert.Equal(5, evt.SlotDeltas[0].After!.Value.Count);
        Assert.Null(evt.SlotDeltas[1].Before);
        Assert.Equal(3, evt.SlotDeltas[1].After!.Value.Count);
        Assert.Equal(4, evt.SlotDeltas[2].Before!.Value.Count);
        Assert.Equal(5, evt.SlotDeltas[2].After!.Value.Count);
        Assert.Equal(questToken.ItemId, evt.SlotDeltas[3].Before!.Value.ItemId);
        Assert.Equal(gem.ItemId, evt.SlotDeltas[3].After!.Value.ItemId);
        Assert.Equal(5, evt.SlotDeltas[3].After!.Value.Count);
    }

    [Fact]
    public void TryExchange_VacatedSourceSlot_SpillExceedsCapacity_FailsAtomicallyWithZeroMutationAndZeroEvents()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Tight.Bag"), capacity: 3);
        var gem = new SimpleInventoryItem(new ItemId(20), maxStack: 5);
        var questToken = new SimpleInventoryItem(new ItemId(21), maxStack: 10);
        var shield = new TestUniqueEquipmentItem(new ItemId(105), serialNumber: 10);

        // Layout:
        // slot 0: gem x4 (headroom 1)
        // slot 1: questToken x3 (sourceSlotIndex -> capacity 5 once vacated)
        // slot 2: shield x1
        // Max total gem that can be added = 5 (vacated slot 1) + 1 (slot 0 headroom) = 6.
        Assert.True(bag.TryAdd(gem, 4, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(questToken, 3, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(shield, 1, out _, targetSlotIndex: 2));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // Requesting 7 gems exceeds available 6 -> atomic failure.
        Assert.False(bag.TryExchange(1, 3, gem, 7, out var result));
        Assert.True(result.IsFailure);
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, result.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, result.ExecutionMode);
        Assert.Empty(events);

        // Zero state mutation verified across every slot and total.
        Assert.Equal(4, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(questToken.ItemId, bag.GetSlot(1)!.Value.ItemId);
        Assert.Equal(3, bag.GetSlot(1)!.Value.Count);
        Assert.Same(shield, bag.GetSlot(2)!.Value.Item);
        Assert.Equal(4, bag.GetTotalCount(gem.ItemId));
        Assert.Equal(3, bag.GetTotalCount(questToken.ItemId));
    }

    [Fact]
    public void TryExchange_PartialDeduction_PlacesIncomingViaAutoAddIntoCompatiblePartialStacksOrLowestEmptySlot()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Partial.Bag"), capacity: 4);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 99);
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 5);
        var sword = new TestUniqueEquipmentItem(new ItemId(100), serialNumber: 1);

        // Layout:
        // slot 0: herb x3 (headroom 2)
        // slot 1: empty
        // slot 2: herb x4 (headroom 1)
        // slot 3: potion x99
        Assert.True(bag.TryAdd(herb, 3, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(herb, 4, out _, targetSlotIndex: 2));
        Assert.True(bag.TryAdd(potion, 99, out _, targetSlotIndex: 3));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // 1. Deduct 1 potion from slot 3 (leaves 98) and add 1 unique sword -> lands in lowest empty slot 1.
        Assert.True(bag.TryExchange(3, 1, sword, 1, out var swordSwap));
        Assert.True(swordSwap.IsSuccess);
        Assert.Equal(98, bag.GetSlot(3)!.Value.Count);
        Assert.Same(sword, bag.GetSlot(1)!.Value.Item);
        Assert.Equal(4, bag.OccupiedSlotCount);

        var evt1 = Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Exchange, evt1.OperationKind);
        Assert.Equal([1, 3], evt1.SlotDeltas.Select(d => d.SlotIndex).ToArray());
        events.Clear();

        // 2. Bag is now 4/4 full. Deduct 2 potions from slot 3 (leaves 96) and add 3 herbs -> merges +2 into slot 0 and +1 into slot 2!
        Assert.True(bag.TryExchange(3, 2, herb, 3, out var herbMerge));
        Assert.True(herbMerge.IsSuccess);
        Assert.Equal(5, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(5, bag.GetSlot(2)!.Value.Count);
        Assert.Equal(96, bag.GetSlot(3)!.Value.Count);
        Assert.Equal(10, bag.GetTotalCount(herb.ItemId));
        Assert.Equal(96, bag.GetTotalCount(potion.ItemId));

        var evt2 = Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Exchange, evt2.OperationKind);
        Assert.Equal([0, 2, 3], evt2.SlotDeltas.Select(d => d.SlotIndex).ToArray());
    }

    [Fact]
    public void TryExchange_PartialDeduction_FullBoundedContainerWithNoSpace_FailsAtomicallyWithZeroMutationAndZeroEvents()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("FullPartial.Bag"), capacity: 2);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 99);
        var shield = new TestUniqueEquipmentItem(new ItemId(101), serialNumber: 1);
        var oldSword = new TestUniqueEquipmentItem(new ItemId(100), serialNumber: 2);

        Assert.True(bag.TryAdd(potion, 99, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(shield, 1, out _, targetSlotIndex: 1));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // Removing 1 out of 99 potions does NOT vacate slot 0; oldSword cannot stack or find an empty slot -> fail atomically.
        Assert.False(bag.TryExchange(0, 1, oldSword, 1, out var result));
        Assert.True(result.IsFailure);
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, result.FailureReason);
        Assert.Empty(events);

        Assert.Equal(99, bag.GetSlot(0)!.Value.Count);
        Assert.Same(shield, bag.GetSlot(1)!.Value.Item);
        Assert.Equal(99, bag.GetTotalCount(potion.ItemId));
        Assert.Equal(0, bag.GetTotalCount(oldSword.ItemId));
        Assert.False(bag.TryFindSlot(oldSword, out _));
    }

    [Fact]
    public void TryExchange_UnboundedContainer_FollowsInPlaceAndAutoAddRules_ReusesInteriorHolesAndAppendsOnlyWhenNeeded()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("Unbounded.Bag"));
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 5);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var token = new SimpleInventoryItem(new ItemId(30), maxStack: 10);

        // Build sparse layout: slot 0 = potion x10, slot 1 = empty hole, slot 2 = token x4 -> SlotCount == 3.
        Assert.True(bag.TryAdd(potion, 10, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(token, 4, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(token, 4, out _, targetSlotIndex: 2));
        Assert.True(bag.TryRemove(1, 4, out _));
        Assert.Equal(3, bag.SlotCount);
        Assert.Null(bag.GetSlot(1));

        // 1. Vacated slot 2 (token x4) replaced by herb x7 (MaxStack = 5):
        //    5 into slot 2, remainder 2 spills into interior empty slot 1 -> SlotCount stays 3 (no append).
        Assert.True(bag.TryExchange(2, 4, herb, 7, out var res1));
        Assert.True(res1.IsSuccess);
        Assert.Equal(3, bag.SlotCount);
        Assert.Equal(2, bag.GetSlot(1)!.Value.Count);
        Assert.Equal(5, bag.GetSlot(2)!.Value.Count);

        // 2. Partial deduction on slot 0 (potion x10 -> 7) with token x3:
        //    all 3 existing slots occupied and incompatible -> appends exactly 1 slot at index 3 (SlotCount == 4).
        Assert.True(bag.TryExchange(0, 3, token, 3, out var res2));
        Assert.True(res2.IsSuccess);
        Assert.Equal(4, bag.SlotCount);
        Assert.Equal(7, bag.GetSlot(0)!.Value.Count);
        Assert.Equal(3, bag.GetSlot(3)!.Value.Count);

        // 3. Clearing the appended tail slot still trims trailing empty slots cleanly.
        Assert.True(bag.TryRemove(3, 3, out _));
        Assert.Equal(3, bag.SlotCount);
    }

    [Fact]
    public void TryExchange_EntryValidation_RejectsInvalidArgumentsOutOfRangeEmptyAndMalformedItemsWithZeroMutation()
    {
        var bounded = ItemContainer.CreateBounded(new ContainerId("Validate.Bounded"), capacity: 3);
        var unbounded = ItemContainer.CreateUnbounded(new ContainerId("Validate.Unbounded"));
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var herb = new SimpleInventoryItem(new ItemId(20), maxStack: 10);
        var sword = new TestUniqueEquipmentItem(new ItemId(100), serialNumber: 1);
        var invalidIdItem = new TestMalformedInventoryItem(ItemId.Invalid, maxStack: 5);
        var zeroMaxStackItem = new TestMalformedInventoryItem(new ItemId(30), maxStack: 0);
        var negMaxStackItem = new TestMalformedInventoryItem(new ItemId(31), maxStack: -2);
        var lyingNonStackable = new TestMalformedInventoryItem(new ItemId(40), maxStack: 1, alwaysCanStack: true);

        Assert.True(bounded.TryAdd(potion, 5, out _, targetSlotIndex: 0));
        Assert.True(unbounded.TryAdd(potion, 5, out _)); // SlotCount == 1

        var events = new List<InventoryChangedEvent>();
        using var sub = bounded.Subscribe(events.Add);

        // Invalid enum throws ArgumentException.
        Assert.Throws<ArgumentException>(() => bounded.TryExchange(0, 1, herb, 1, out _, (InventoryExecutionMode)99));

        // Out-of-range source slots (bounded and unbounded).
        Assert.False(bounded.TryExchange(-1, 1, herb, 1, out var negSlot));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negSlot.FailureReason);

        Assert.False(bounded.TryExchange(3, 1, herb, 1, out var highBounded));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, highBounded.FailureReason);

        Assert.False(unbounded.TryExchange(1, 1, herb, 1, out var highUnbounded));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, highUnbounded.FailureReason);

        // Empty source slot.
        Assert.False(bounded.TryExchange(1, 1, herb, 1, out var emptySource));
        Assert.Equal(InventoryFailureReason.SlotEmpty, emptySource.FailureReason);

        // Invalid removeCount.
        Assert.False(bounded.TryExchange(0, 0, herb, 1, out var zeroRemove));
        Assert.Equal(InventoryFailureReason.InvalidArgument, zeroRemove.FailureReason);

        Assert.False(bounded.TryExchange(0, -2, herb, 1, out var negRemove));
        Assert.Equal(InventoryFailureReason.InvalidArgument, negRemove.FailureReason);

        Assert.False(bounded.TryExchange(0, 6, herb, 1, out var tooManyRemove));
        Assert.Equal(InventoryFailureReason.InsufficientQuantity, tooManyRemove.FailureReason);

        // Null and malformed incoming items.
        Assert.False(bounded.TryExchange(0, 1, null!, 1, out var nullIncoming));
        Assert.Equal(InventoryFailureReason.InvalidItem, nullIncoming.FailureReason);

        Assert.False(bounded.TryExchange(0, 1, invalidIdItem, 1, out var badId));
        Assert.Equal(InventoryFailureReason.InvalidItem, badId.FailureReason);

        Assert.False(bounded.TryExchange(0, 1, zeroMaxStackItem, 1, out var zeroStack));
        Assert.Equal(InventoryFailureReason.InvalidItem, zeroStack.FailureReason);

        Assert.False(bounded.TryExchange(0, 1, negMaxStackItem, 1, out var negStack));
        Assert.Equal(InventoryFailureReason.InvalidItem, negStack.FailureReason);

        // Invalid incomingCount and non-stackable incomingCount > 1.
        Assert.False(bounded.TryExchange(0, 1, herb, 0, out var zeroIncoming));
        Assert.Equal(InventoryFailureReason.InvalidArgument, zeroIncoming.FailureReason);

        Assert.False(bounded.TryExchange(0, 1, herb, -3, out var negIncoming));
        Assert.Equal(InventoryFailureReason.InvalidArgument, negIncoming.FailureReason);

        Assert.False(bounded.TryExchange(0, 1, sword, 2, out var nonStackOverOne));
        Assert.Equal(InventoryFailureReason.NotStackable, nonStackOverOne.FailureReason);

        Assert.False(bounded.TryExchange(0, 1, lyingNonStackable, 2, out var lyingOverOne));
        Assert.Equal(InventoryFailureReason.NotStackable, lyingOverOne.FailureReason);

        // Zero mutation & zero events across all rejections.
        Assert.Empty(events);
        Assert.Equal(1, bounded.OccupiedSlotCount);
        Assert.Equal(5, bounded.GetSlot(0)!.Value.Count);
        Assert.Null(bounded.GetSlot(1));
        Assert.Null(bounded.GetSlot(2));
        Assert.Equal(1, unbounded.SlotCount);
        Assert.Equal(5, unbounded.GetSlot(0)!.Value.Count);
    }

    [Fact]
    public void TryExchange_DuplicateNonStackableReferenceAndNoChangeSemantics_EnforceInvariantsWithZeroEvents()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Identity.Bag"), capacity: 4);
        var swordA = new TestUniqueEquipmentItem(new ItemId(100), attackBonus: 10, serialNumber: 1);
        var swordB = new TestUniqueEquipmentItem(new ItemId(100), attackBonus: 20, serialNumber: 2);
        var swordC = new TestUniqueEquipmentItem(new ItemId(100), attackBonus: 30, serialNumber: 3);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);

        Assert.True(bag.TryAdd(swordA, 1, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(swordB, 1, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(potion, 5, out _, targetSlotIndex: 2));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // 1. Non-stackable already in another slot (slot 0) cannot be exchanged into vacated slot 1.
        Assert.False(bag.TryExchange(1, 1, swordA, 1, out var dupVacated));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupVacated.FailureReason);

        // 2. Non-stackable already in another slot (slot 0) cannot be exchanged via partial deduction of slot 2.
        Assert.False(bag.TryExchange(2, 1, swordA, 1, out var dupPartial));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupPartial.FailureReason);

        // 3. Same-slot same-reference same-count (non-stackable) -> NoChange, not DuplicateInstanceReference.
        Assert.False(bag.TryExchange(0, 1, swordA, 1, out var noChangeNonStack));
        Assert.Equal(InventoryFailureReason.NoChange, noChangeNonStack.FailureReason);

        // 4. Same-slot same-reference same-count (stackable) -> NoChange.
        Assert.False(bag.TryExchange(2, 5, potion, 5, out var noChangeStackFull));
        Assert.Equal(InventoryFailureReason.NoChange, noChangeStackFull.FailureReason);

        // 5. Partial deduction of stackable where incoming merges straight back into the same slot to identical count -> NoChange.
        Assert.False(bag.TryExchange(2, 2, potion, 2, out var noChangeStackPartial));
        Assert.Equal(InventoryFailureReason.NoChange, noChangeStackPartial.FailureReason);

        Assert.Empty(events);

        // 6. Replacing non-stackable in slot 1 with a distinct instance of the SAME ItemId succeeds and updates ref index.
        Assert.True(bag.TryExchange(1, 1, swordC, 1, out var replaceSameItemId));
        Assert.True(replaceSameItemId.IsSuccess);
        Assert.Same(swordC, bag.GetSlot(1)!.Value.Item);
        Assert.False(bag.TryFindSlot(swordB, out _));
        Assert.True(bag.TryFindSlot(swordC, out int foundC));
        Assert.Equal(1, foundC);
        Assert.Equal(2, bag.GetTotalCount(swordA.ItemId));
        Assert.Single(events);
    }

    [Fact]
    public void TryExchange_64BitTotalOverflowProtection_HandlesDifferentAndSameItemIdAccurately()
    {
        var coinId = new ItemId(999);
        var goldCoin = new TestVariantItem(coinId, maxStack: int.MaxValue, variant: "gold");
        var silverCoin = new TestVariantItem(coinId, maxStack: int.MaxValue, variant: "silver");
        var herb = new SimpleInventoryItem(new ItemId(10), maxStack: 10);

        // Case A: Different ItemId overflow when container already holds int.MaxValue - 3 of incoming ItemId.
        var bagA = ItemContainer.CreateBounded(new ContainerId("Overflow.Diff"), capacity: 3);
        Assert.True(bagA.TryAdd(herb, 5, out _, targetSlotIndex: 0));
        Assert.True(bagA.TryAdd(goldCoin, int.MaxValue - 3, out _, targetSlotIndex: 1));

        var eventsA = new List<InventoryChangedEvent>();
        using var subA = bagA.Subscribe(eventsA.Add);

        // Adding 4 goldCoin would reach int.MaxValue + 1 -> rejected atomically.
        Assert.False(bagA.TryExchange(0, 5, goldCoin, 4, out var diffOverflow));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, diffOverflow.FailureReason);
        Assert.Empty(eventsA);
        Assert.Equal(5, bagA.GetSlot(0)!.Value.Count);
        Assert.Equal(int.MaxValue - 3, bagA.GetTotalCount(coinId));

        // Adding 3 goldCoin hits exact int.MaxValue -> succeeds.
        Assert.True(bagA.TryExchange(0, 5, goldCoin, 3, out var diffExact));
        Assert.True(diffExact.IsSuccess);
        Assert.Equal(int.MaxValue, bagA.GetTotalCount(coinId));
        Assert.Equal(3, bagA.GetSlot(0)!.Value.Count);
        Assert.Single(eventsA);

        // Case B: Same ItemId exchange accounts for deducted removeCount.
        var bagB = ItemContainer.CreateBounded(new ContainerId("Overflow.Same"), capacity: 3);
        Assert.True(bagB.TryAdd(goldCoin, int.MaxValue, out _, targetSlotIndex: 0));

        var eventsB = new List<InventoryChangedEvent>();
        using var subB = bagB.Subscribe(eventsB.Add);

        // Deduct 10 goldCoin, incoming 11 silverCoin (same ItemId) -> net int.MaxValue + 1 -> rejected.
        Assert.False(bagB.TryExchange(0, 10, silverCoin, 11, out var sameOverflow));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, sameOverflow.FailureReason);
        Assert.Empty(eventsB);
        Assert.Equal(int.MaxValue, bagB.GetTotalCount(coinId));
        Assert.Equal(int.MaxValue, bagB.GetSlot(0)!.Value.Count);
        Assert.Null(bagB.GetSlot(1));

        // Deduct 10 goldCoin, incoming 10 silverCoin (same ItemId) -> net exact int.MaxValue -> succeeds!
        Assert.True(bagB.TryExchange(0, 10, silverCoin, 10, out var sameExact));
        Assert.True(sameExact.IsSuccess);
        Assert.Equal(int.MaxValue, bagB.GetTotalCount(coinId));
        Assert.Equal(int.MaxValue - 10, bagB.GetSlot(0)!.Value.Count);
        Assert.Same(silverCoin, bagB.GetSlot(1)!.Value.Item);
        Assert.Equal(10, bagB.GetSlot(1)!.Value.Count);
        Assert.Single(eventsB);
    }

    [Fact]
    public void TryExchange_PreviewHasZeroSideEffectsAndZeroEvents_AndCommitRevalidatesLiveState()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Preview.Bag"), capacity: 2);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 99);
        var oldSword = new TestUniqueEquipmentItem(new ItemId(100), serialNumber: 1);
        var blocker = new TestUniqueEquipmentItem(new ItemId(101), serialNumber: 2);

        Assert.True(bag.TryAdd(potion, 99, out _, targetSlotIndex: 0));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // 1. Preview succeeds with zero mutation and zero events (slot 1 is currently empty).
        Assert.True(bag.TryExchange(0, 1, oldSword, 1, out var previewOk, InventoryExecutionMode.Preview));
        Assert.True(previewOk.IsSuccess);
        Assert.Equal(InventoryExecutionMode.Preview, previewOk.ExecutionMode);
        Assert.Empty(events);
        Assert.Equal(99, bag.GetSlot(0)!.Value.Count);
        Assert.Null(bag.GetSlot(1));
        Assert.Equal(1, bag.OccupiedSlotCount);

        // 2. Intervening mutation occupies slot 1 -> stale preview must NOT be trusted on Commit.
        Assert.True(bag.TryAdd(blocker, 1, out _, targetSlotIndex: 1));
        events.Clear();

        Assert.False(bag.TryExchange(0, 1, oldSword, 1, out var stalePreview, InventoryExecutionMode.Preview));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, stalePreview.FailureReason);
        Assert.Equal(InventoryExecutionMode.Preview, stalePreview.ExecutionMode);

        Assert.False(bag.TryExchange(0, 1, oldSword, 1, out var staleCommit, InventoryExecutionMode.Commit));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, staleCommit.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, staleCommit.ExecutionMode);
        Assert.Empty(events);
        Assert.Equal(99, bag.GetSlot(0)!.Value.Count);
        Assert.Same(blocker, bag.GetSlot(1)!.Value.Item);
    }

    [Fact]
    public void TryExchange_IdenticalOperationSequence_ReplaysDeterministicallyAcrossRuns()
    {
        var runA = ExecuteDeterministicExchangeSequence();
        var runB = ExecuteDeterministicExchangeSequence();

        Assert.Equal(runA.SlotSignature, runB.SlotSignature);
        Assert.Equal(runA.EventSignature, runB.EventSignature);
        Assert.Equal(3, runA.EventSignature.Count);
    }

    [Fact]
    public void TryExchange_ExternalEquipmentCompositionWithCatalog_SupportsFullLifecycleWithoutModifyingContainer()
    {
        var weaponCategory = ItemCategory.Parse("Weapon");
        var quickItemCategory = ItemCategory.Parse("QuickItem");
        var materialCategory = ItemCategory.Parse("Material");

        var ironSwordId = new ItemId(1001);
        var steelSwordId = new ItemId(1002);
        var potionId = new ItemId(2001);
        var elixirId = new ItemId(2002);
        var oreId = new ItemId(3001);

        IItemCatalog catalog = new InMemoryItemCatalog(
        [
            new ItemCatalogEntry(ironSwordId, maxStack: 1, requiresUniqueIdentity: true, categories: [weaponCategory]),
            new ItemCatalogEntry(steelSwordId, maxStack: 1, requiresUniqueIdentity: true, categories: [weaponCategory]),
            new ItemCatalogEntry(potionId, maxStack: 99, categories: [quickItemCategory]),
            new ItemCatalogEntry(elixirId, maxStack: 1, requiresUniqueIdentity: true, categories: [quickItemCategory]),
            new ItemCatalogEntry(oreId, maxStack: 99, categories: [materialCategory]),
        ]);

        var bag = ItemContainer.CreateBounded(new ContainerId("Hero.Bag"), capacity: 10);
        var equipment = new ThinExternalEquipmentLayer(bag, catalog, new Dictionary<string, ItemCategory>
        {
            ["MainHand"] = weaponCategory,
            ["QuickSlot"] = quickItemCategory,
        });

        var ironSword = new TestUniqueEquipmentItem(ironSwordId, attackBonus: 10, serialNumber: 1, name: "IronSword");
        var steelSword = new TestUniqueEquipmentItem(steelSwordId, attackBonus: 25, serialNumber: 2, name: "SteelSword");
        var potion = new SimpleInventoryItem(potionId, maxStack: 99);
        var elixir = new TestUniqueEquipmentItem(elixirId, serialNumber: 3, name: "UniqueElixir");
        var ore = new SimpleInventoryItem(oreId, maxStack: 99);

        // Populate bag: slot 0 = ironSword, slot 3 = steelSword, slot 5 = potion x99, slot 6 = elixir, slot 7 = ore x10
        Assert.True(bag.TryAdd(ironSword, 1, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(steelSword, 1, out _, targetSlotIndex: 3));
        Assert.True(bag.TryAdd(potion, 99, out _, targetSlotIndex: 5));
        Assert.True(bag.TryAdd(elixir, 1, out _, targetSlotIndex: 6));
        Assert.True(bag.TryAdd(ore, 10, out _, targetSlotIndex: 7));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // 1. Empty-slot equip: equip ironSword from slot 0 into MainHand via TryRemove.
        Assert.True(equipment.TryEquipFromBagSlot(0, "MainHand", out var equipEmptyReason));
        Assert.Equal(InventoryFailureReason.None, equipEmptyReason);
        Assert.Same(ironSword, equipment.GetEquipped("MainHand"));
        Assert.Null(bag.GetSlot(0));
        Assert.Equal(InventoryOperationKind.Remove, Assert.Single(events).OperationKind);
        events.Clear();

        // Fill ALL remaining bag slots to make it 10/10 completely full!
        for (int i = 0; i < 10; i++)
        {
            if (bag.GetSlot(i) is null)
            {
                Assert.True(bag.TryAdd(new TestUniqueEquipmentItem(new ItemId(9000 + i), serialNumber: 100 + i), 1, out _, targetSlotIndex: i));
            }
        }

        Assert.Equal(10, bag.OccupiedSlotCount);
        events.Clear();

        // 2. 10/10 full-bag in-place swap: equip steelSword from slot 3 into MainHand (already holding ironSword).
        Assert.True(equipment.TryEquipFromBagSlot(3, "MainHand", out var fullBagSwapReason));
        Assert.Equal(InventoryFailureReason.None, fullBagSwapReason);
        Assert.Same(steelSword, equipment.GetEquipped("MainHand"));
        Assert.Same(ironSword, bag.GetSlot(3)!.Value.Item);
        Assert.Equal(10, bag.OccupiedSlotCount);
        var swapEvt = Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Exchange, swapEvt.OperationKind);
        Assert.Equal([3], swapEvt.SlotDeltas.Select(d => d.SlotIndex).ToArray());
        events.Clear();

        // 3. Incompatible category rejection: trying to equip ore (Material) into MainHand (Weapon) fails cleanly with zero pollution.
        Assert.False(equipment.TryEquipFromBagSlot(7, "MainHand", out var badCatReason));
        Assert.Equal(InventoryFailureReason.IncompatibleItems, badCatReason);
        Assert.Same(steelSword, equipment.GetEquipped("MainHand"));
        Assert.Equal(10, bag.GetSlot(7)!.Value.Count);
        Assert.Empty(events);

        // 4. Equip unique elixir from slot 6 into empty QuickSlot (now 9/10 bag slots occupied, slot 6 is empty).
        Assert.True(equipment.TryEquipFromBagSlot(6, "QuickSlot", out _));
        Assert.Same(elixir, equipment.GetEquipped("QuickSlot"));
        Assert.Null(bag.GetSlot(6));
        events.Clear();

        // 5. 99-potion split-1 equip swap (SUCCESS when bag has empty slot 6):
        //    takes 1 potion out of slot 5 (99 -> 98) and returns elixir into lowest empty slot 6.
        Assert.True(equipment.TryEquipFromBagSlot(5, "QuickSlot", out var splitSwapOk));
        Assert.Equal(InventoryFailureReason.None, splitSwapOk);
        Assert.Same(potion, equipment.GetEquipped("QuickSlot"));
        Assert.Equal(98, bag.GetSlot(5)!.Value.Count);
        Assert.Same(elixir, bag.GetSlot(6)!.Value.Item);
        Assert.Equal(10, bag.OccupiedSlotCount);
        var splitEvt = Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Exchange, splitEvt.OperationKind);
        Assert.Equal([5, 6], splitEvt.SlotDeltas.Select(d => d.SlotIndex).ToArray());
        events.Clear();

        // 6. Restore QuickSlot to unique elixir while keeping the bag 10/10 full (slot 5 has potion x99).
        Assert.True(bag.TryRemove(6, 1, out _));
        Assert.True(bag.TryAdd(new TestUniqueEquipmentItem(new ItemId(9500), serialNumber: 500), 1, out _, targetSlotIndex: 6));
        Assert.True(equipment.TryUnequipToBag("QuickSlot", out _)); // potion merges into slot 5 (98 -> 99), QuickSlot empty.
        Assert.Equal(99, bag.GetSlot(5)!.Value.Count);
        Assert.Equal(10, bag.OccupiedSlotCount);

        Assert.True(bag.TryExchange(6, 1, elixir, 1, out _));
        Assert.True(equipment.TryEquipFromBagSlot(6, "QuickSlot", out _));
        Assert.True(bag.TryAdd(new TestUniqueEquipmentItem(new ItemId(9501), serialNumber: 501), 1, out _, targetSlotIndex: 6));
        Assert.Equal(10, bag.OccupiedSlotCount);
        events.Clear();

        // 99-potion split-1 equip swap when 10/10 bag is full and old equipped elixir cannot stack -> InsufficientCapacity, zero pollution!
        Assert.False(equipment.TryEquipFromBagSlot(5, "QuickSlot", out var splitSwapFail));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, splitSwapFail);
        Assert.Same(elixir, equipment.GetEquipped("QuickSlot"));
        Assert.Equal(99, bag.GetSlot(5)!.Value.Count);
        Assert.Empty(events);

        // 7. Unequip to full bag fails cleanly; once a slot is freed, unequip succeeds via TryAdd!
        Assert.False(equipment.TryUnequipToBag("MainHand", out var unequipFull));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, unequipFull);
        Assert.Same(steelSword, equipment.GetEquipped("MainHand"));
        Assert.Empty(events);

        Assert.True(bag.TryRemove(0, 1, out _));
        events.Clear();

        Assert.True(equipment.TryUnequipToBag("MainHand", out var unequipOk));
        Assert.Equal(InventoryFailureReason.None, unequipOk);
        Assert.Null(equipment.GetEquipped("MainHand"));
        Assert.Same(steelSword, bag.GetSlot(0)!.Value.Item);
        Assert.Equal(InventoryOperationKind.Add, Assert.Single(events).OperationKind);
    }

    private static (List<string> SlotSignature, List<string> EventSignature) ExecuteDeterministicExchangeSequence()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Det.Bag"), capacity: 4);
        var gem = new SimpleInventoryItem(new ItemId(20), maxStack: 5);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 10);
        var swordA = new TestUniqueEquipmentItem(new ItemId(100), serialNumber: 1);
        var swordB = new TestUniqueEquipmentItem(new ItemId(101), serialNumber: 2);

        Assert.True(bag.TryAdd(gem, 3, out _, targetSlotIndex: 0));
        Assert.True(bag.TryAdd(potion, 8, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(swordA, 1, out _, targetSlotIndex: 2));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // Preview (0 events)
        Assert.True(bag.TryExchange(2, 1, swordB, 1, out _, InventoryExecutionMode.Preview));
        // Vacated in-place swap
        Assert.True(bag.TryExchange(2, 1, swordB, 1, out _));
        // Partial deduction + auto-add merge/spill
        Assert.True(bag.TryExchange(1, 3, gem, 4, out _));
        // Failed exchange (0 events)
        Assert.False(bag.TryExchange(1, 1, swordA, 1, out _));
        // Vacated source with spill
        Assert.True(bag.TryExchange(2, 1, potion, 6, out _));

        var slotSignature = bag.GetOccupiedSlots()
            .Select(s => $"{s.SlotIndex}:{s.ItemId.Value}x{s.Count}")
            .ToList();
        var eventSignature = events
            .Select(e => $"{e.OperationKind}:[{string.Join(",", e.SlotDeltas.Select(d => $"{d.SlotIndex}:{d.Before?.ItemId.Value ?? 0}x{d.Before?.Count ?? 0}->{d.After?.ItemId.Value ?? 0}x{d.After?.Count ?? 0}"))}]")
            .ToList();
        return (slotSignature, eventSignature);
    }

    /// <summary>
    /// Thin gameplay-side equipment coordinator built purely on top of <see cref="ItemContainer"/>
    /// public primitives (<see cref="ItemContainer.TryRemove(int, int, out InventoryQuantityResult, InventoryExecutionMode)"/>,
    /// <see cref="ItemContainer.TryAdd(IInventoryItem, int, out InventoryQuantityResult, int?, InventoryPartialMode, InventoryExecutionMode)"/>,
    /// <see cref="ItemContainer.TryExchange"/>) and external <see cref="IItemCatalog"/> category lookup.
    /// </summary>
    private sealed class ThinExternalEquipmentLayer
    {
        private readonly ItemContainer _bag;
        private readonly IItemCatalog _catalog;
        private readonly Dictionary<string, ItemCategory> _slotCategories;
        private readonly Dictionary<string, IInventoryItem> _equipped = new(StringComparer.Ordinal);

        public ThinExternalEquipmentLayer(
            ItemContainer bag,
            IItemCatalog catalog,
            Dictionary<string, ItemCategory> slotCategories)
        {
            _bag = bag;
            _catalog = catalog;
            _slotCategories = slotCategories;
        }

        public IInventoryItem? GetEquipped(string equipSlot)
            => _equipped.TryGetValue(equipSlot, out var item) ? item : null;

        public bool TryEquipFromBagSlot(int bagSlotIndex, string equipSlot, out InventoryFailureReason failureReason)
        {
            if (!_slotCategories.TryGetValue(equipSlot, out var requiredCategory))
            {
                failureReason = InventoryFailureReason.InvalidArgument;
                return false;
            }

            var bagStack = _bag.GetSlot(bagSlotIndex);
            if (!bagStack.HasValue)
            {
                failureReason = InventoryFailureReason.SlotEmpty;
                return false;
            }

            var candidate = bagStack.Value.Item;
            if (!_catalog.TryGetEntry(candidate.ItemId, out var entry) || !entry.HasCategory(requiredCategory))
            {
                failureReason = InventoryFailureReason.IncompatibleItems;
                return false;
            }

            if (_equipped.TryGetValue(equipSlot, out var currentlyEquipped))
            {
                if (!_bag.TryExchange(bagSlotIndex, removeCount: 1, currentlyEquipped, incomingCount: 1, out var exchangeResult))
                {
                    failureReason = exchangeResult.FailureReason;
                    return false;
                }

                _equipped[equipSlot] = candidate;
                failureReason = InventoryFailureReason.None;
                return true;
            }

            if (!_bag.TryRemove(bagSlotIndex, count: 1, out var removeResult))
            {
                failureReason = removeResult.FailureReason;
                return false;
            }

            _equipped[equipSlot] = candidate;
            failureReason = InventoryFailureReason.None;
            return true;
        }

        public bool TryUnequipToBag(string equipSlot, out InventoryFailureReason failureReason)
        {
            if (!_equipped.TryGetValue(equipSlot, out var currentlyEquipped))
            {
                failureReason = InventoryFailureReason.SlotEmpty;
                return false;
            }

            if (!_bag.TryAdd(currentlyEquipped, count: 1, out var addResult))
            {
                failureReason = addResult.FailureReason;
                return false;
            }

            _equipped.Remove(equipSlot);
            failureReason = InventoryFailureReason.None;
            return true;
        }
    }
}