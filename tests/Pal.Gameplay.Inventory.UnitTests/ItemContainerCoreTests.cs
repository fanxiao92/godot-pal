using System.Reflection;
using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerCoreTests
{
    [Fact]
    public void CreateBoundedAndUnbounded_BindContainerIdAndCapacityMode_WithoutCatalogDependency()
    {
        var bounded = ItemContainer.CreateBounded(new ContainerId("PlayerBag"), capacity: 4);
        var unbounded = ItemContainer.CreateUnbounded(new ContainerId("Warehouse"));

        Assert.Equal(new ContainerId("playerbag"), bounded.ContainerId);
        Assert.Equal("PlayerBag", bounded.ContainerId.Value);
        Assert.Equal(InventoryCapacityMode.Bounded, bounded.CapacityMode);
        Assert.True(bounded.IsBounded);
        Assert.Equal(4, bounded.Capacity);
        Assert.Equal(4, bounded.SlotCount);
        Assert.Equal(0, bounded.OccupiedSlotCount);
        Assert.True(bounded.IsEmpty);
        Assert.Empty(bounded.GetOccupiedSlots());

        Assert.Equal(new ContainerId("warehouse"), unbounded.ContainerId);
        Assert.Equal("Warehouse", unbounded.ContainerId.Value);
        Assert.Equal(InventoryCapacityMode.Unbounded, unbounded.CapacityMode);
        Assert.False(unbounded.IsBounded);
        Assert.Null(unbounded.Capacity);
        Assert.Equal(0, unbounded.SlotCount);
        Assert.Equal(0, unbounded.OccupiedSlotCount);
        Assert.True(unbounded.IsEmpty);
        Assert.Empty(unbounded.GetOccupiedSlots());

        // Verify ItemContainer has zero IItemCatalog coupling in public surface.
        var containerType = typeof(ItemContainer);
        foreach (var ctor in containerType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            Assert.DoesNotContain(ctor.GetParameters(), p => p.ParameterType.Name.Contains("Catalog", StringComparison.OrdinalIgnoreCase));
        }

        foreach (var method in containerType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
        {
            Assert.DoesNotContain(method.GetParameters(), p => p.ParameterType.Name.Contains("Catalog", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Create_RejectsInvalidContainerIdAndNonPositiveCapacity()
    {
        Assert.Throws<ArgumentException>(() => ItemContainer.CreateBounded(ContainerId.Invalid, 4));
        Assert.Throws<ArgumentException>(() => ItemContainer.CreateUnbounded(ContainerId.Invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemContainer.CreateBounded(new ContainerId("Bag"), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemContainer.CreateBounded(new ContainerId("Bag"), -3));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemContainer.CreateBounded(new ContainerId("Bag"), 4, maxReentrancyRounds: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemContainer.CreateBounded(new ContainerId("Bag"), 4, maxReentrancyRounds: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemContainer.CreateUnbounded(new ContainerId("Bag"), maxReentrancyRounds: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemContainer.CreateUnbounded(new ContainerId("Bag"), maxReentrancyRounds: -5));

        var defaultBounded = ItemContainer.CreateBounded(new ContainerId("DefaultBounded"), 2);
        var defaultUnbounded = ItemContainer.CreateUnbounded(new ContainerId("DefaultUnbounded"));
        var customBounded = ItemContainer.CreateBounded(new ContainerId("CustomBounded"), 2, maxReentrancyRounds: 5);
        var customUnbounded = ItemContainer.CreateUnbounded(new ContainerId("CustomUnbounded"), maxReentrancyRounds: 3);

        Assert.Equal(InventoryReentrancyLimitExceededException.DefaultMaxRounds, defaultBounded.MaxReentrancyRounds);
        Assert.Equal(InventoryReentrancyLimitExceededException.DefaultMaxRounds, defaultUnbounded.MaxReentrancyRounds);
        Assert.Equal(5, customBounded.MaxReentrancyRounds);
        Assert.Equal(3, customUnbounded.MaxReentrancyRounds);
    }

    [Fact]
    public void MultipleContainers_CoexistIndependentlyWithZeroSharedState()
    {
        var bagA = ItemContainer.CreateBounded(new ContainerId("BagA"), 3);
        var bagB = ItemContainer.CreateBounded(new ContainerId("BagB"), 3);
        var potion = new SimpleInventoryItem(new ItemId(10), maxStack: 5);

        Assert.True(bagA.TryAdd(potion, 3, out _));

        Assert.Equal(3, bagA.GetTotalCount(potion.ItemId));
        Assert.Equal(0, bagB.GetTotalCount(potion.ItemId));
        Assert.Empty(bagB.GetOccupiedSlots());
    }

    [Fact]
    public void Bounded_ClearingMiddleSlot_PreservesSubsequentSlotIndicesAndReusesLowestEmptySlot()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("Bag"), 5);
        var sword0 = new SimpleInventoryItem(new ItemId(101), maxStack: 1);
        var sword1 = new SimpleInventoryItem(new ItemId(102), maxStack: 1);
        var sword2 = new SimpleInventoryItem(new ItemId(103), maxStack: 1);
        var sword3 = new SimpleInventoryItem(new ItemId(104), maxStack: 1);
        var swordNew = new SimpleInventoryItem(new ItemId(105), maxStack: 1);

        Assert.True(bag.TryAdd(sword0, 1, out _));
        Assert.True(bag.TryAdd(sword1, 1, out _));
        Assert.True(bag.TryAdd(sword2, 1, out _));
        Assert.True(bag.TryAdd(sword3, 1, out _));

        // Remove slot 1 and slot 3 -> slot 2 MUST remain at index 2.
        Assert.True(bag.TryRemove(1, 1, out _));
        Assert.True(bag.TryRemove(3, 1, out _));

        Assert.Equal(5, bag.SlotCount);
        Assert.Equal(2, bag.OccupiedSlotCount);
        Assert.NotNull(bag.GetSlot(0));
        Assert.Null(bag.GetSlot(1));
        Assert.Same(sword2, bag.GetSlot(2)!.Value.Item);
        Assert.Null(bag.GetSlot(3));
        Assert.Null(bag.GetSlot(4));

        var occupied = bag.GetOccupiedSlots();
        Assert.Equal(2, occupied.Count);
        Assert.Equal(0, occupied[0].SlotIndex);
        Assert.Same(sword0, occupied[0].Item);
        Assert.Equal(2, occupied[1].SlotIndex);
        Assert.Same(sword2, occupied[1].Item);

        // Next auto-add must reuse lowest empty slot (index 1, not 3 or 4).
        Assert.True(bag.TryAdd(swordNew, 1, out _));
        Assert.Same(swordNew, bag.GetSlot(1)!.Value.Item);
        Assert.True(bag.TryFindSlot(swordNew, out int foundSlot));
        Assert.Equal(1, foundSlot);
    }

    [Fact]
    public void Unbounded_ClearingSlot_PreservesIndices_ReusesLowestEmptySlot_AndTrimsTrailingEmptySlots()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("UnlimitedBag"));
        var a = new SimpleInventoryItem(new ItemId(201), maxStack: 1);
        var b = new SimpleInventoryItem(new ItemId(202), maxStack: 1);
        var c = new SimpleInventoryItem(new ItemId(203), maxStack: 1);
        var d = new SimpleInventoryItem(new ItemId(204), maxStack: 1);

        Assert.True(bag.TryAdd(a, 1, out _)); // slot 0
        Assert.True(bag.TryAdd(b, 1, out _)); // slot 1
        Assert.True(bag.TryAdd(c, 1, out _)); // slot 2
        Assert.True(bag.TryAdd(d, 1, out _)); // slot 3
        Assert.Equal(4, bag.SlotCount);

        // Clear slot 1 -> middle hole stays, slot 2 and 3 keep indices, no trailing trim yet.
        Assert.True(bag.TryRemove(1, 1, out _));
        Assert.Equal(4, bag.SlotCount);
        Assert.Equal(3, bag.OccupiedSlotCount);
        Assert.Null(bag.GetSlot(1));
        Assert.Same(c, bag.GetSlot(2)!.Value.Item);
        Assert.Same(d, bag.GetSlot(3)!.Value.Item);

        // Clear slot 2 -> now slots 1 and 2 are empty holes, slot 3 still anchors tail.
        Assert.True(bag.TryRemove(2, 1, out _));
        Assert.Equal(4, bag.SlotCount);
        Assert.Equal(2, bag.OccupiedSlotCount);

        var occupiedBeforeTrim = bag.GetOccupiedSlots();
        Assert.Equal(2, occupiedBeforeTrim.Count);
        Assert.Equal(0, occupiedBeforeTrim[0].SlotIndex);
        Assert.Same(a, occupiedBeforeTrim[0].Item);
        Assert.Equal(3, occupiedBeforeTrim[1].SlotIndex);
        Assert.Same(d, occupiedBeforeTrim[1].Item);

        // Clear slot 3 -> trailing consecutive empty slots 3, 2, 1 MUST all auto-trim!
        Assert.True(bag.TryRemove(3, 1, out _));
        Assert.Equal(1, bag.SlotCount);
        Assert.Equal(1, bag.OccupiedSlotCount);
        Assert.Same(a, bag.GetSlot(0)!.Value.Item);
        Assert.Null(bag.GetSlot(1));
        Assert.Null(bag.GetSlot(3));

        // Add b back -> appends at slot 1 (lowest available since slot 0 is occupied).
        Assert.True(bag.TryAdd(b, 1, out _));
        Assert.Equal(2, bag.SlotCount);
        Assert.Same(b, bag.GetSlot(1)!.Value.Item);

        // Clear slot 0 -> slot 0 becomes empty hole while slot 1 stays at index 1.
        Assert.True(bag.TryRemove(0, 1, out _));
        Assert.Equal(2, bag.SlotCount);
        Assert.Null(bag.GetSlot(0));
        Assert.Same(b, bag.GetSlot(1)!.Value.Item);

        // Add c -> reuses lowest empty slot 0 without growing SlotCount.
        Assert.True(bag.TryAdd(c, 1, out _));
        Assert.Equal(2, bag.SlotCount);
        Assert.Same(c, bag.GetSlot(0)!.Value.Item);

        // Clear both -> SlotCount trims back to 0.
        Assert.True(bag.TryRemove(0, 1, out _));
        Assert.True(bag.TryRemove(1, 1, out _));
        Assert.Equal(0, bag.SlotCount);
        Assert.Equal(0, bag.OccupiedSlotCount);
        Assert.True(bag.IsEmpty);
    }

    [Fact]
    public void GetSlot_ValidatesBoundsForBoundedAndUnbounded()
    {
        var bounded = ItemContainer.CreateBounded(new ContainerId("Bounded"), 2);
        var unbounded = ItemContainer.CreateUnbounded(new ContainerId("Unbounded"));

        Assert.Throws<ArgumentOutOfRangeException>(() => bounded.GetSlot(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => bounded.GetSlot(2));
        Assert.Null(bounded.GetSlot(0));
        Assert.Null(bounded.GetSlot(1));

        Assert.Throws<ArgumentOutOfRangeException>(() => unbounded.GetSlot(-1));
        Assert.Null(unbounded.GetSlot(0));
        Assert.Null(unbounded.GetSlot(99));
    }

    [Fact]
    public void GetTotalCountAndGetSlotsByItemId_StayStrictlyConservedAcrossMutations()
    {
        var bag = ItemContainer.CreateUnbounded(new ContainerId("Bag"));
        var herb = new SimpleInventoryItem(new ItemId(30), maxStack: 5);
        var gem = new SimpleInventoryItem(new ItemId(40), maxStack: 10);

        Assert.Equal(0, bag.GetTotalCount(ItemId.Invalid));
        Assert.Equal(0, bag.GetTotalCount(herb.ItemId));
        Assert.Empty(bag.GetSlotsByItemId(ItemId.Invalid));
        Assert.Empty(bag.GetSlotsByItemId(herb.ItemId));

        Assert.True(bag.TryAdd(herb, 12, out _)); // slots 0(5), 1(5), 2(2)
        Assert.True(bag.TryAdd(gem, 7, out _));   // slot 3(7)

        Assert.Equal(12, bag.GetTotalCount(herb.ItemId));
        Assert.Equal(7, bag.GetTotalCount(gem.ItemId));

        var herbSlots = bag.GetSlotsByItemId(herb.ItemId);
        Assert.Equal(3, herbSlots.Count);
        Assert.Equal((0, 5), (herbSlots[0].SlotIndex, herbSlots[0].Count));
        Assert.Equal((1, 5), (herbSlots[1].SlotIndex, herbSlots[1].Count));
        Assert.Equal((2, 2), (herbSlots[2].SlotIndex, herbSlots[2].Count));
        Assert.Equal(herbSlots.Sum(s => s.Count), bag.GetTotalCount(herb.ItemId));

        Assert.True(bag.TryRemove(herb.ItemId, 4, out _)); // drains slot 2(2) then slot 1(2) -> slots 0(5), 1(3)
        Assert.Equal(8, bag.GetTotalCount(herb.ItemId));

        var herbSlotsAfter = bag.GetSlotsByItemId(herb.ItemId);
        Assert.Equal(2, herbSlotsAfter.Count);
        Assert.Equal((0, 5), (herbSlotsAfter[0].SlotIndex, herbSlotsAfter[0].Count));
        Assert.Equal((1, 3), (herbSlotsAfter[1].SlotIndex, herbSlotsAfter[1].Count));
        Assert.Equal(herbSlotsAfter.Sum(s => s.Count), bag.GetTotalCount(herb.ItemId));
    }

    [Fact]
    public void InventorySlotEntry_ValidatesArgumentsAndExposesProperties()
    {
        var item = new SimpleInventoryItem(new ItemId(7), maxStack: 10);
        var stack = new InventoryItemStack(item, 4);
        var entry = new InventorySlotEntry(2, stack);

        Assert.True(entry.IsValid);
        Assert.Equal(2, entry.SlotIndex);
        Assert.Equal(stack, entry.Stack);
        Assert.Same(item, entry.Item);
        Assert.Equal(new ItemId(7), entry.ItemId);
        Assert.Equal(4, entry.Count);
        Assert.Contains("Slot=2", entry.ToString(), StringComparison.Ordinal);

        InventorySlotEntry defaultEntry = default;
        Assert.False(defaultEntry.IsValid);
        Assert.Contains("Invalid", defaultEntry.ToString(), StringComparison.Ordinal);

        Assert.Throws<ArgumentOutOfRangeException>(() => new InventorySlotEntry(-1, stack));
        Assert.Throws<ArgumentException>(() => new InventorySlotEntry(0, default));
    }

    [Fact]
    public void TryFindSlot_LocatesNonStackableAndStackableReferencesAndHandlesMissingInputs()
    {
        var bag = ItemContainer.CreateBounded(new ContainerId("SearchBag"), capacity: 4);
        var potionA = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var potionB = new SimpleInventoryItem(new ItemId(10), maxStack: 5);
        var swordA = new SimpleInventoryItem(new ItemId(20), maxStack: 1);
        var swordB = new SimpleInventoryItem(new ItemId(20), maxStack: 1);

        Assert.False(bag.TryFindSlot(null!, out int nullIdx));
        Assert.Equal(-1, nullIdx);
        Assert.False(bag.TryFindSlot(potionA, out int missingStackIdx));
        Assert.Equal(-1, missingStackIdx);
        Assert.False(bag.TryFindSlot(swordA, out int missingUniqueIdx));
        Assert.Equal(-1, missingUniqueIdx);

        Assert.True(bag.TryAdd(swordA, 1, out _, targetSlotIndex: 1));
        Assert.True(bag.TryAdd(potionA, 5, out _, targetSlotIndex: 2));
        Assert.True(bag.TryAdd(potionB, 3, out _, targetSlotIndex: 3));

        Assert.True(bag.TryFindSlot(swordA, out int swordIdx));
        Assert.Equal(1, swordIdx);
        Assert.False(bag.TryFindSlot(swordB, out _));

        Assert.True(bag.TryFindSlot(potionA, out int potionAIdx));
        Assert.Equal(2, potionAIdx);
        Assert.True(bag.TryFindSlot(potionB, out int potionBIdx));
        Assert.Equal(3, potionBIdx);
    }
}