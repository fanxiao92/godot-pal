using System.Reflection;
using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerStateSnapshotTests
{
    private static readonly ContainerId BagId = ContainerId.Parse("bag_snapshot");
    private static readonly ItemId PotionId = new(101);
    private static readonly ItemId ElixirId = new(102);
    private static readonly ItemId SwordId = new(201);
    private static readonly ItemId ShieldId = new(202);

    [Fact]
    public void ExportState_EmptyBoundedAndUnboundedContainers_PreserveMetadataAndEmptySlots()
    {
        var bounded = ItemContainer.CreateBounded(BagId, capacity: 6);
        var unbounded = ItemContainer.CreateUnbounded(BagId);

        var boundedSnapshot = bounded.ExportState();
        var unboundedSnapshot = unbounded.ExportState();

        Assert.Equal(BagId, boundedSnapshot.ContainerId);
        Assert.Equal(InventoryCapacityMode.Bounded, boundedSnapshot.CapacityMode);
        Assert.Equal(6, boundedSnapshot.Capacity);
        Assert.Empty(boundedSnapshot.Slots);

        Assert.Equal(BagId, unboundedSnapshot.ContainerId);
        Assert.Equal(InventoryCapacityMode.Unbounded, unboundedSnapshot.CapacityMode);
        Assert.Null(unboundedSnapshot.Capacity);
        Assert.Empty(unboundedSnapshot.Slots);
    }

    [Fact]
    public void ExportState_SparseBoundedAndUnboundedContainers_ReturnsAscendingOccupiedSlotsAndIsolatesFromFutureMutations()
    {
        var bounded = ItemContainer.CreateBounded(BagId, capacity: 6);
        var potion = new SimpleInventoryItem(PotionId, maxStack: 20);
        var sword = new TestUniqueEquipmentItem(SwordId, attackBonus: 15, serialNumber: 7, name: "IronBlade");

        Assert.True(bounded.TryAdd(potion, 5, out _, targetSlotIndex: 4));
        Assert.True(bounded.TryAdd(sword, 1, out _, targetSlotIndex: 1));

        var snapshot = bounded.ExportState();

        Assert.Equal(2, snapshot.Slots.Count);
        Assert.Equal(new InventorySlotSnapshot(1, sword, 1), snapshot.Slots[0]);
        Assert.Same(sword, snapshot.Slots[0].Item);
        Assert.Equal(new InventorySlotSnapshot(4, potion, 5), snapshot.Slots[1]);
        Assert.Same(potion, snapshot.Slots[1].Item);

        // Mutate container after export and verify snapshot remains immutable and unaffected.
        Assert.True(bounded.TryRemove(1, 1, out _));
        Assert.True(bounded.TryAdd(potion, 10, out _, targetSlotIndex: 0));

        Assert.Equal(2, snapshot.Slots.Count);
        Assert.Equal(1, snapshot.Slots[0].SlotIndex);
        Assert.Same(sword, snapshot.Slots[0].Item);
        Assert.Equal(1, snapshot.Slots[0].Count);
        Assert.Equal(4, snapshot.Slots[1].SlotIndex);
        Assert.Same(potion, snapshot.Slots[1].Item);
        Assert.Equal(5, snapshot.Slots[1].Count);

        // Verify sparse unbounded container preserves interior holes and ascending ordering.
        var unbounded = ItemContainer.CreateUnbounded(BagId);
        var otherSword = new TestUniqueEquipmentItem(SwordId, attackBonus: 20, serialNumber: 9, name: "SteelBlade");
        Assert.True(unbounded.TryAdd(potion, 3, out _));
        Assert.True(unbounded.TryAdd(otherSword, 1, out _));
        Assert.True(unbounded.TryAdd(potion, 2, out _, targetSlotIndex: 2));
        Assert.True(unbounded.TryRemove(0, 3, out _));

        var unboundedSnapshot = unbounded.ExportState();
        Assert.Equal(InventoryCapacityMode.Unbounded, unboundedSnapshot.CapacityMode);
        Assert.Null(unboundedSnapshot.Capacity);
        Assert.Equal(2, unboundedSnapshot.Slots.Count);
        Assert.Equal(1, unboundedSnapshot.Slots[0].SlotIndex);
        Assert.Same(otherSword, unboundedSnapshot.Slots[0].Item);
        Assert.Equal(2, unboundedSnapshot.Slots[1].SlotIndex);
        Assert.Equal(2, unboundedSnapshot.Slots[1].Count);
    }

    [Fact]
    public void TryRestoreState_BoundedLosslessRoundTrip_RestoresExactQueriesAndClearsOldResidue()
    {
        var container = ItemContainer.CreateBounded(BagId, capacity: 8);
        var potion = new SimpleInventoryItem(PotionId, maxStack: 10);
        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 5);
        var swordA = new TestUniqueEquipmentItem(SwordId, attackBonus: 12, serialNumber: 1, name: "SwordA");
        var swordB = new TestUniqueEquipmentItem(SwordId, attackBonus: 24, serialNumber: 2, name: "SwordB");

        Assert.True(container.TryAdd(potion, 7, out _, targetSlotIndex: 1));
        Assert.True(container.TryAdd(swordA, 1, out _, targetSlotIndex: 3));
        Assert.True(container.TryAdd(potion, 4, out _, targetSlotIndex: 6));

        var snapshot = container.ExportState();

        // Heavily mutate container with different items and non-stackable references.
        Assert.True(container.TryRemove(1, 7, out _));
        Assert.True(container.TryRemove(3, 1, out _));
        Assert.True(container.TryAdd(elixir, 5, out _, targetSlotIndex: 0));
        Assert.True(container.TryAdd(swordB, 1, out _, targetSlotIndex: 2));
        Assert.True(container.TryAdd(potion, 9, out _, targetSlotIndex: 7));

        Assert.True(container.TryRestoreState(snapshot, out var result));
        Assert.True(result.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, result.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, result.ExecutionMode);

        Assert.Equal(8, container.SlotCount);
        Assert.Equal(3, container.OccupiedSlotCount);
        Assert.False(container.IsEmpty);

        Assert.Null(container.GetSlot(0));
        Assert.Equal(7, container.GetSlot(1)?.Count);
        Assert.Same(potion, container.GetSlot(1)?.Item);
        Assert.Null(container.GetSlot(2));
        Assert.Same(swordA, container.GetSlot(3)?.Item);
        Assert.Equal(1, container.GetSlot(3)?.Count);
        Assert.Null(container.GetSlot(4));
        Assert.Null(container.GetSlot(5));
        Assert.Equal(4, container.GetSlot(6)?.Count);
        Assert.Null(container.GetSlot(7));

        Assert.Equal(11, container.GetTotalCount(PotionId));
        Assert.Equal(1, container.GetTotalCount(SwordId));
        Assert.Equal(0, container.GetTotalCount(ElixirId));
        Assert.Equal([1, 6], container.GetSlotsByItemId(PotionId).Select(s => s.SlotIndex).ToArray());
        Assert.Equal([3], container.GetSlotsByItemId(SwordId).Select(s => s.SlotIndex).ToArray());
        Assert.Empty(container.GetSlotsByItemId(ElixirId));
        Assert.Equal([1, 3, 6], container.GetOccupiedSlots().Select(s => s.SlotIndex).ToArray());

        Assert.True(container.TryFindSlot(swordA, out int foundSwordASlot));
        Assert.Equal(3, foundSwordASlot);
        Assert.False(container.TryFindSlot(swordB, out _));

        // Verify zero stale non-stackable reference residue: swordB can be added again cleanly.
        Assert.True(container.TryAdd(swordB, 1, out _));
        Assert.True(container.TryFindSlot(swordB, out int newSwordBSlot));
        Assert.Equal(0, newSwordBSlot);
    }

    [Fact]
    public void TryRestoreState_UnboundedLosslessRoundTrip_TrimsTrailingEmptySlotsAndPreservesInteriorHoles()
    {
        var container = ItemContainer.CreateUnbounded(BagId);
        var potion = new SimpleInventoryItem(PotionId, maxStack: 10);
        var shield = new TestUniqueEquipmentItem(ShieldId, attackBonus: 3, serialNumber: 11, name: "OakShield");

        Assert.True(container.TryAdd(potion, 5, out _, targetSlotIndex: 0));
        Assert.True(container.TryAdd(potion, 5, out _, targetSlotIndex: 1));
        Assert.True(container.TryAdd(shield, 1, out _, targetSlotIndex: 2));
        Assert.True(container.TryRemove(0, 5, out _));
        Assert.True(container.TryRemove(1, 5, out _));

        var snapshot = container.ExportState();
        Assert.Equal(3, container.SlotCount);

        // Grow container to higher indices before restoring.
        for (int i = 0; i < 6; i++)
        {
            Assert.True(container.TryAdd(new TestUniqueEquipmentItem(SwordId, serialNumber: 100 + i), 1, out _));
        }

        Assert.True(container.SlotCount >= 7);

        Assert.True(container.TryRestoreState(snapshot, out var result));
        Assert.True(result.IsSuccess);
        Assert.Equal(3, container.SlotCount);
        Assert.Equal(1, container.OccupiedSlotCount);
        Assert.Null(container.GetSlot(0));
        Assert.Null(container.GetSlot(1));
        Assert.Same(shield, container.GetSlot(2)?.Item);
        Assert.Null(container.GetSlot(3));
        Assert.Equal(0, container.GetTotalCount(SwordId));
        Assert.Equal(1, container.GetTotalCount(ShieldId));
    }

    [Fact]
    public void TryRestoreState_AcceptsUnorderedInputSlots_NormalizesAscendingAndIsolatesSourceList()
    {
        var container = ItemContainer.CreateBounded(BagId, capacity: 6);
        var potion = new SimpleInventoryItem(PotionId, maxStack: 20);
        var sword = new TestUniqueEquipmentItem(SwordId, serialNumber: 42);
        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 10);

        var sourceSlots = new List<InventorySlotSnapshot>
        {
            new(5, elixir, 4),
            new(1, sword, 1),
            new(3, potion, 12),
        };

        var snapshot = new InventoryContainerSnapshot(
            ContainerId.Parse("BAG_SNAPSHOT"),
            InventoryCapacityMode.Bounded,
            capacity: 6,
            slots: sourceSlots);

        // Mutating caller's source list must not affect the frozen snapshot.
        sourceSlots.Clear();
        sourceSlots.Add(new InventorySlotSnapshot(0, potion, 1));

        // Externally constructed snapshot itself exposes Slots in ascending SlotIndex order.
        Assert.Equal([1, 3, 5], snapshot.Slots.Select(s => s.SlotIndex).ToArray());
        Assert.Same(sword, snapshot.Slots[0].Item);
        Assert.Same(potion, snapshot.Slots[1].Item);
        Assert.Equal(12, snapshot.Slots[1].Count);
        Assert.Same(elixir, snapshot.Slots[2].Item);
        Assert.Equal(4, snapshot.Slots[2].Count);

        Assert.True(container.TryRestoreState(snapshot, out var result));
        Assert.True(result.IsSuccess);

        var occupied = container.GetOccupiedSlots();
        Assert.Equal([1, 3, 5], occupied.Select(s => s.SlotIndex).ToArray());
        Assert.Same(sword, occupied[0].Item);
        Assert.Same(potion, occupied[1].Item);
        Assert.Equal(12, occupied[1].Count);
        Assert.Same(elixir, occupied[2].Item);
        Assert.Equal(4, occupied[2].Count);

        var reExported = container.ExportState();
        Assert.Equal([1, 3, 5], reExported.Slots.Select(s => s.SlotIndex).ToArray());
    }

    [Fact]
    public void TryRestoreState_EmptySnapshot_ClearsPopulatedContainersAndSupportsEmptyToEmpty()
    {
        var bounded = ItemContainer.CreateBounded(BagId, capacity: 4);
        var unbounded = ItemContainer.CreateUnbounded(BagId);
        var sword = new TestUniqueEquipmentItem(SwordId, serialNumber: 5);
        var potion = new SimpleInventoryItem(PotionId, maxStack: 10);

        Assert.True(bounded.TryAdd(sword, 1, out _, targetSlotIndex: 2));
        Assert.True(bounded.TryAdd(potion, 6, out _, targetSlotIndex: 0));
        Assert.True(unbounded.TryAdd(potion, 3, out _));
        Assert.True(unbounded.TryAdd(new TestUniqueEquipmentItem(SwordId, serialNumber: 6), 1, out _));

        var emptyBoundedSnapshot = new InventoryContainerSnapshot(BagId, InventoryCapacityMode.Bounded, 4, slots: null);
        var emptyUnboundedSnapshot = new InventoryContainerSnapshot(BagId, InventoryCapacityMode.Unbounded, null);

        Assert.True(bounded.TryRestoreState(emptyBoundedSnapshot, out var boundedResult));
        Assert.True(boundedResult.IsSuccess);
        Assert.True(bounded.IsEmpty);
        Assert.Equal(0, bounded.OccupiedSlotCount);
        Assert.Equal(4, bounded.SlotCount);
        Assert.Equal(0, bounded.GetTotalCount(PotionId));
        Assert.Equal(0, bounded.GetTotalCount(SwordId));
        Assert.False(bounded.TryFindSlot(sword, out _));
        Assert.True(bounded.TryAdd(sword, 1, out _));

        Assert.True(unbounded.TryRestoreState(emptyUnboundedSnapshot, out var unboundedResult));
        Assert.True(unboundedResult.IsSuccess);
        Assert.True(unbounded.IsEmpty);
        Assert.Equal(0, unbounded.OccupiedSlotCount);
        Assert.Equal(0, unbounded.SlotCount);
        Assert.Equal(0, unbounded.GetTotalCount(PotionId));

        // Empty-to-empty restore also succeeds cleanly.
        Assert.True(unbounded.TryRestoreState(emptyUnboundedSnapshot, out var emptyToEmptyResult));
        Assert.True(emptyToEmptyResult.IsSuccess);
        Assert.Equal(0, unbounded.SlotCount);
    }

    [Fact]
    public void TryRestoreState_NullOrMetadataMismatch_FailsAtomicallyWithoutMutationOrEvents()
    {
        var bounded = CreatePopulatedBounded(out var originalSword, out var originalPotion, out var events);
        var unbounded = ItemContainer.CreateUnbounded(BagId);
        var unboundedEvents = new List<InventoryChangedEvent>();
        using var unboundedSub = unbounded.Subscribe(unboundedEvents.Add);
        Assert.True(unbounded.TryAdd(originalPotion, 3, out _));
        unboundedEvents.Clear();

        var invalidBoundedSnapshots = new InventoryContainerSnapshot?[]
        {
            null,
            new(ContainerId.Parse("other_bag"), InventoryCapacityMode.Bounded, 4),
            new(ContainerId.Invalid, InventoryCapacityMode.Bounded, 4),
            new(BagId, InventoryCapacityMode.Unbounded, null),
            new(BagId, (InventoryCapacityMode)99, 4),
            new(BagId, InventoryCapacityMode.Bounded, 5),
            new(BagId, InventoryCapacityMode.Bounded, null),
        };

        foreach (var badSnapshot in invalidBoundedSnapshots)
        {
            Assert.False(bounded.TryRestoreState(badSnapshot!, out var result));
            Assert.True(result.IsFailure);
            Assert.Equal(InventoryFailureReason.InvalidSnapshot, result.FailureReason);
            Assert.False(string.IsNullOrWhiteSpace(result.Message));
            Assert.Equal(InventoryExecutionMode.Commit, result.ExecutionMode);
            AssertPopulatedBoundedUnchanged(bounded, originalSword, originalPotion, events);
        }

        // Unbounded container rejects Bounded mode or non-null Capacity.
        var badUnbounded1 = new InventoryContainerSnapshot(BagId, InventoryCapacityMode.Bounded, 4);
        var badUnbounded2 = new InventoryContainerSnapshot(BagId, InventoryCapacityMode.Unbounded, 4);

        Assert.False(unbounded.TryRestoreState(badUnbounded1, out var uRes1));
        Assert.Equal(InventoryFailureReason.InvalidSnapshot, uRes1.FailureReason);
        Assert.False(unbounded.TryRestoreState(badUnbounded2, out var uRes2));
        Assert.Equal(InventoryFailureReason.InvalidSnapshot, uRes2.FailureReason);
        Assert.Equal(1, unbounded.OccupiedSlotCount);
        Assert.Equal(3, unbounded.GetTotalCount(PotionId));
        Assert.Empty(unboundedEvents);
    }

    [Fact]
    public void TryRestoreState_InvalidSlotEntries_FailsAtomicallyWithoutMutationOrEvents()
    {
        var bounded = CreatePopulatedBounded(out var originalSword, out var originalPotion, out var events);
        var validPotion = new SimpleInventoryItem(PotionId, maxStack: 10);
        var validUnique = new TestUniqueEquipmentItem(SwordId, serialNumber: 99);

        var cases = new (InventoryContainerSnapshot Snapshot, InventoryFailureReason ExpectedReason)[]
        {
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, validPotion, 2), new InventorySlotSnapshot(-1, validPotion, 1)]),
                InventoryFailureReason.SlotOutOfRange
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, validPotion, 2), new InventorySlotSnapshot(4, validPotion, 1)]),
                InventoryFailureReason.SlotOutOfRange
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [
                        new InventorySlotSnapshot(2, validPotion, 2),
                        new InventorySlotSnapshot(0, validUnique, 1),
                        new InventorySlotSnapshot(2, validPotion, 3),
                    ]),
                InventoryFailureReason.InvalidSnapshot
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, validPotion, 2), new InventorySlotSnapshot(1, null!, 1)]),
                InventoryFailureReason.InvalidItem
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, new TestMalformedInventoryItem(ItemId.Invalid, maxStack: 5), 1)]),
                InventoryFailureReason.InvalidItem
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, new TestMalformedInventoryItem(PotionId, maxStack: 0), 1)]),
                InventoryFailureReason.InvalidItem
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, validPotion, 0)]),
                InventoryFailureReason.InvalidSnapshot
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, validPotion, -3)]),
                InventoryFailureReason.InvalidSnapshot
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, validPotion, 11)]),
                InventoryFailureReason.InvalidSnapshot
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, validUnique, 2)]),
                InventoryFailureReason.InvalidSnapshot
            ),
            (
                new InventoryContainerSnapshot(
                    BagId,
                    InventoryCapacityMode.Bounded,
                    4,
                    [new InventorySlotSnapshot(0, validUnique, 1), new InventorySlotSnapshot(3, validUnique, 1)]),
                InventoryFailureReason.DuplicateInstanceReference
            ),
        };

        foreach (var (badSnapshot, expectedReason) in cases)
        {
            Assert.False(bounded.TryRestoreState(badSnapshot, out var result));
            Assert.True(result.IsFailure);
            Assert.Equal(expectedReason, result.FailureReason);
            Assert.False(string.IsNullOrWhiteSpace(result.Message));
            AssertPopulatedBoundedUnchanged(bounded, originalSword, originalPotion, events);
        }

        // Unbounded container also rejects negative SlotIndex and SlotIndex == int.MaxValue.
        var unbounded = ItemContainer.CreateUnbounded(BagId);
        Assert.True(unbounded.TryAdd(validPotion, 4, out _));
        var badUnboundedNegative = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Unbounded,
            null,
            [new InventorySlotSnapshot(-1, validPotion, 1)]);
        var badUnboundedMaxInt = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Unbounded,
            null,
            [new InventorySlotSnapshot(int.MaxValue, validPotion, 1)]);

        Assert.False(unbounded.TryRestoreState(badUnboundedNegative, out var negRes));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, negRes.FailureReason);
        Assert.False(unbounded.TryRestoreState(badUnboundedMaxInt, out var maxRes));
        Assert.Equal(InventoryFailureReason.SlotOutOfRange, maxRes.FailureReason);
        Assert.Equal(4, unbounded.GetTotalCount(PotionId));
    }

    [Fact]
    public void TryRestoreState_TotalCountOverflow_RejectsOverflowAndAllowsExactIntMaxValue()
    {
        var bounded = CreatePopulatedBounded(out var originalSword, out var originalPotion, out var events);
        var hugeStack = new SimpleInventoryItem(PotionId, maxStack: int.MaxValue);

        var overflowSnapshot = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            4,
            [
                new InventorySlotSnapshot(0, hugeStack, int.MaxValue - 10),
                new InventorySlotSnapshot(1, hugeStack, 11),
            ]);

        Assert.False(bounded.TryRestoreState(overflowSnapshot, out var overflowResult));
        Assert.Equal(InventoryFailureReason.InvalidSnapshot, overflowResult.FailureReason);
        AssertPopulatedBoundedUnchanged(bounded, originalSword, originalPotion, events);

        // Exact int.MaxValue across multiple stacks is valid and succeeds.
        var exactMaxSnapshot = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            4,
            [
                new InventorySlotSnapshot(0, hugeStack, int.MaxValue - 10),
                new InventorySlotSnapshot(2, hugeStack, 10),
            ]);

        Assert.True(bounded.TryRestoreState(exactMaxSnapshot, out var exactResult));
        Assert.True(exactResult.IsSuccess);
        Assert.Equal(int.MaxValue, bounded.GetTotalCount(PotionId));
        Assert.Equal(2, bounded.OccupiedSlotCount);
        Assert.Empty(events);
    }

    [Fact]
    public void TryRestoreState_DistinctNonStackableInstancesWithSameItemId_Succeeds()
    {
        var bounded = ItemContainer.CreateBounded(BagId, capacity: 4);
        var swordA = new TestUniqueEquipmentItem(SwordId, attackBonus: 10, serialNumber: 1);
        var swordB = new TestUniqueEquipmentItem(SwordId, attackBonus: 20, serialNumber: 2);

        var snapshot = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            4,
            [new InventorySlotSnapshot(3, swordB, 1), new InventorySlotSnapshot(1, swordA, 1)]);

        Assert.True(bounded.TryRestoreState(snapshot, out var result));
        Assert.True(result.IsSuccess);
        Assert.Equal(2, bounded.GetTotalCount(SwordId));
        Assert.True(bounded.TryFindSlot(swordA, out int slotA));
        Assert.Equal(1, slotA);
        Assert.True(bounded.TryFindSlot(swordB, out int slotB));
        Assert.Equal(3, slotB);
    }

    [Fact]
    public void TryRestoreState_IsStrictlySilentAcrossAllTransitions_AndKeepsSubscriptionsAliveForSubsequentWrites()
    {
        var container = ItemContainer.CreateBounded(BagId, capacity: 5);
        var events = new List<InventoryChangedEvent>();
        using var subscription = container.Subscribe(events.Add);

        var potion = new SimpleInventoryItem(PotionId, maxStack: 20);
        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 10);
        var sword = new TestUniqueEquipmentItem(SwordId, attackBonus: 18, serialNumber: 77);

        var emptySnapshot = new InventoryContainerSnapshot(BagId, InventoryCapacityMode.Bounded, 5);
        var populatedA = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            5,
            new[]
            {
                new InventorySlotSnapshot(3, sword, 1),
                new InventorySlotSnapshot(1, potion, 6),
            }.Select(s => s)); // Exercise non-ICollection IEnumerable branch.
        var populatedB = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            5,
            [new InventorySlotSnapshot(2, elixir, 4)]);

        // Empty -> Empty
        Assert.True(container.TryRestoreState(emptySnapshot, out _));
        // Empty -> Populated
        Assert.True(container.TryRestoreState(populatedA, out _));
        // Populated -> Different Populated
        Assert.True(container.TryRestoreState(populatedB, out _));
        // Populated -> Empty
        Assert.True(container.TryRestoreState(emptySnapshot, out _));
        // Empty -> Populated again (reusing immutable snapshot)
        Assert.True(container.TryRestoreState(populatedA, out _));

        // Strictly zero InventoryChangedEvent across all restores.
        Assert.Empty(events);

        // Subscriptions remain active and all internal indices are consistent for subsequent operations.
        Assert.False(container.TryAdd(sword, 1, out var dupRes));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupRes.FailureReason);
        Assert.Empty(events);

        // Auto-add compatible stackable merges into slot 1.
        Assert.True(container.TryAdd(potion, 4, out _));
        Assert.Equal(10, container.GetSlot(1)?.Count);
        Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Add, events[0].OperationKind);

        // Auto-add new item picks lowest empty slot 0.
        Assert.True(container.TryAdd(elixir, 3, out _));
        Assert.Equal(3, container.GetSlot(0)?.Count);
        Assert.Equal(2, events.Count);

        // Split, move/swap, compact, remove, and transfer all function normally after restore.
        Assert.True(container.TrySplit(1, 3, out _, targetSlotIndex: 4));
        Assert.Equal(7, container.GetSlot(1)?.Count);
        Assert.Equal(3, container.GetSlot(4)?.Count);

        Assert.True(container.TryMoveOrSwap(3, 2, out _));
        Assert.True(container.TryFindSlot(sword, out int movedSwordSlot));
        Assert.Equal(2, movedSwordSlot);

        Assert.True(container.TryCompact(out _, mergeCompatibleStacks: true));
        Assert.Equal(10, container.GetTotalCount(PotionId));

        var target = ItemContainer.CreateBounded(ContainerId.Parse("stash"), capacity: 4);
        Assert.True(container.TryTransfer(target, sword, out _));
        Assert.Equal(0, container.GetTotalCount(SwordId));
        Assert.Equal(1, target.GetTotalCount(SwordId));
        Assert.True(container.TryRemove(PotionId, 5, out _));
        Assert.Equal(5, container.GetTotalCount(PotionId));
        Assert.Equal(7, events.Count);
    }

    [Fact]
    public void TryRestoreState_UnboundedSparseRestore_RebuildsEmptySlotsAndTrimsOnSubsequentRemoval()
    {
        var unbounded = ItemContainer.CreateUnbounded(BagId);
        var potion = new SimpleInventoryItem(PotionId, maxStack: 10);
        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 10);

        var sparseSnapshot = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Unbounded,
            capacity: null,
            [new InventorySlotSnapshot(4, potion, 5)]);

        Assert.True(unbounded.TryRestoreState(sparseSnapshot, out var res));
        Assert.True(res.IsSuccess);
        Assert.Equal(5, unbounded.SlotCount);
        Assert.Equal(1, unbounded.OccupiedSlotCount);

        // Auto-add picks lowest empty slot 0.
        Assert.True(unbounded.TryAdd(elixir, 2, out _));
        Assert.Equal(2, unbounded.GetSlot(0)?.Count);
        Assert.Equal(5, unbounded.SlotCount);

        // Removing the highest occupied slot trims trailing empties down to slot 0.
        Assert.True(unbounded.TryRemove(4, 5, out _));
        Assert.Equal(1, unbounded.SlotCount);
        Assert.Equal(1, unbounded.OccupiedSlotCount);
    }

    [Fact]
    public void ExportAndRestore_RepeatedRunsWithIdenticalInputs_AreCompletelyDeterministic()
    {
        static (InventoryContainerSnapshot Exported, int[] OccupiedIndices, int TotalPotion, InventoryOperationKind[] EventKinds) RunSequence()
        {
            var container = ItemContainer.CreateBounded(BagId, capacity: 6);
            var events = new List<InventoryChangedEvent>();
            using var sub = container.Subscribe(events.Add);

            var potion = new SimpleInventoryItem(PotionId, maxStack: 15);
            var sword = new TestUniqueEquipmentItem(SwordId, attackBonus: 10, serialNumber: 1);

            Assert.True(container.TryAdd(potion, 8, out _, targetSlotIndex: 4));
            Assert.True(container.TryAdd(sword, 1, out _, targetSlotIndex: 1));
            var snapshot = container.ExportState();

            Assert.True(container.TryRemove(4, 8, out _));
            Assert.True(container.TryRestoreState(snapshot, out _));
            Assert.True(container.TryAdd(potion, 2, out _));

            return (
                container.ExportState(),
                container.GetOccupiedSlots().Select(s => s.SlotIndex).ToArray(),
                container.GetTotalCount(PotionId),
                events.Select(e => e.OperationKind).ToArray());
        }

        var run1 = RunSequence();
        var run2 = RunSequence();

        Assert.Equal(run1.OccupiedIndices, run2.OccupiedIndices);
        Assert.Equal(run1.TotalPotion, run2.TotalPotion);
        Assert.Equal(run1.EventKinds, run2.EventKinds);
        Assert.Equal(run1.Exported.Slots.Count, run2.Exported.Slots.Count);
        for (int i = 0; i < run1.Exported.Slots.Count; i++)
        {
            Assert.Equal(run1.Exported.Slots[i].SlotIndex, run2.Exported.Slots[i].SlotIndex);
            Assert.Equal(run1.Exported.Slots[i].Item.ItemId, run2.Exported.Slots[i].Item.ItemId);
            Assert.Equal(run1.Exported.Slots[i].Count, run2.Exported.Slots[i].Count);
        }
    }

    [Fact]
    public void SnapshotPublicApi_ExcludesRestoreEventChannelsCodecsAndInstanceIds()
    {
        var assembly = typeof(ItemContainer).Assembly;
        var exportedTypeNames = assembly.GetExportedTypes().Select(t => t.Name).ToArray();

        Assert.DoesNotContain(exportedTypeNames, name => name.Contains("StateRestored", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(exportedTypeNames, name => name.Contains("ItemInstanceId", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(exportedTypeNames, name => name.Contains("Codec", StringComparison.OrdinalIgnoreCase));

        var containerMethods = typeof(ItemContainer)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Select(m => m.Name)
            .ToArray();

        Assert.DoesNotContain(containerMethods, name => name.Contains("StateRestored", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(15, (int)InventoryFailureReason.InvalidSnapshot);

        var failure = InventoryOperationResult.Failure(InventoryFailureReason.InvalidSnapshot, "bad snapshot");
        Assert.True(failure.IsFailure);
        Assert.Equal(InventoryFailureReason.InvalidSnapshot, failure.FailureReason);
    }

    [Fact]
    public void InventoryContainerSnapshot_UnorderedSlotsWithDuplicatesAndInvalidEntries_ExposesStableAscendingOrderAndPreservesDuplicates()
    {
        var bounded = CreatePopulatedBounded(out var originalSword, out var originalPotion, out var events);
        var potion = new SimpleInventoryItem(PotionId, maxStack: 10);
        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 10);
        var sword = new TestUniqueEquipmentItem(SwordId, serialNumber: 77);

        // Unordered snapshot with duplicate SlotIndex=2 must stably sort ascending without dropping duplicates.
        var duplicateSnapshot = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            capacity: 4,
            slots:
            [
                new InventorySlotSnapshot(2, potion, 2),
                new InventorySlotSnapshot(0, sword, 1),
                new InventorySlotSnapshot(2, elixir, 3),
            ]);

        Assert.Equal([0, 2, 2], duplicateSnapshot.Slots.Select(s => s.SlotIndex).ToArray());
        Assert.Same(sword, duplicateSnapshot.Slots[0].Item);
        Assert.Same(potion, duplicateSnapshot.Slots[1].Item);
        Assert.Equal(2, duplicateSnapshot.Slots[1].Count);
        Assert.Same(elixir, duplicateSnapshot.Slots[2].Item);
        Assert.Equal(3, duplicateSnapshot.Slots[2].Count);

        Assert.False(bounded.TryRestoreState(duplicateSnapshot, out var duplicateResult));
        Assert.Equal(InventoryFailureReason.InvalidSnapshot, duplicateResult.FailureReason);
        AssertPopulatedBoundedUnchanged(bounded, originalSword, originalPotion, events);

        // Negative SlotIndex and null Item entries must not throw during construction and must sort ascending.
        var invalidEntriesSnapshot = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            capacity: 4,
            slots:
            [
                new InventorySlotSnapshot(3, null!, 1),
                new InventorySlotSnapshot(-5, potion, 1),
                new InventorySlotSnapshot(0, null!, 0),
            ]);

        Assert.Equal([-5, 0, 3], invalidEntriesSnapshot.Slots.Select(s => s.SlotIndex).ToArray());
        Assert.Same(potion, invalidEntriesSnapshot.Slots[0].Item);
        Assert.Null(invalidEntriesSnapshot.Slots[1].Item);
        Assert.Null(invalidEntriesSnapshot.Slots[2].Item);
    }

    [Fact]
    public void TryRestoreState_UnboundedSlotIndexAtOrAboveArrayMaxLength_RejectedAtomicallyWithoutThrowing()
    {
        var unbounded = ItemContainer.CreateUnbounded(BagId);
        var originalPotion = new SimpleInventoryItem(PotionId, maxStack: 10);
        var originalSword = new TestUniqueEquipmentItem(SwordId, attackBonus: 12, serialNumber: 13, name: "KeepSword");
        var incomingPotion = new SimpleInventoryItem(PotionId, maxStack: 10);

        Assert.True(unbounded.TryAdd(originalPotion, 4, out _, targetSlotIndex: 0));
        Assert.True(unbounded.TryAdd(originalSword, 1, out _, targetSlotIndex: 1));

        var events = new List<InventoryChangedEvent>();
        using var sub = unbounded.Subscribe(events.Add);

        int[] outOfRangeIndices = [Array.MaxLength, Array.MaxLength + 1, int.MaxValue - 1, int.MaxValue];
        foreach (int badSlotIndex in outOfRangeIndices)
        {
            var snapshot = new InventoryContainerSnapshot(
                BagId,
                InventoryCapacityMode.Unbounded,
                capacity: null,
                slots: [new InventorySlotSnapshot(badSlotIndex, incomingPotion, 1)]);

            Assert.False(unbounded.TryRestoreState(snapshot, out var result));
            Assert.True(result.IsFailure);
            Assert.Equal(InventoryFailureReason.SlotOutOfRange, result.FailureReason);
            Assert.False(string.IsNullOrWhiteSpace(result.Message));

            Assert.Equal(2, unbounded.SlotCount);
            Assert.Equal(2, unbounded.OccupiedSlotCount);
            Assert.Same(originalPotion, unbounded.GetSlot(0)?.Item);
            Assert.Equal(4, unbounded.GetSlot(0)?.Count);
            Assert.Same(originalSword, unbounded.GetSlot(1)?.Item);
            Assert.Equal(1, unbounded.GetSlot(1)?.Count);
            Assert.Equal(4, unbounded.GetTotalCount(PotionId));
            Assert.Equal(1, unbounded.GetTotalCount(SwordId));
            Assert.True(unbounded.TryFindSlot(originalSword, out int foundSlot));
            Assert.Equal(1, foundSlot);
            Assert.Empty(events);
        }
    }

    [Fact]
    public void TryRestoreState_ImmediateTryExchangeAfterRestore_FullBagInPlaceAndPartialStackExchangeSucceedAndEmitSingleEvent()
    {
        // Case 1: Full-bag in-place exchange immediately after TryRestoreState.
        var fullBag = ItemContainer.CreateBounded(BagId, capacity: 2);
        var fullBagEvents = new List<InventoryChangedEvent>();
        using var fullBagSub = fullBag.Subscribe(fullBagEvents.Add);

        var swordA = new TestUniqueEquipmentItem(SwordId, attackBonus: 10, serialNumber: 1, name: "SwordA");
        var swordB = new TestUniqueEquipmentItem(SwordId, attackBonus: 25, serialNumber: 2, name: "SwordB");
        var potion = new SimpleInventoryItem(PotionId, maxStack: 10);

        var fullBagSnapshot = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            capacity: 2,
            slots:
            [
                new InventorySlotSnapshot(0, swordA, 1),
                new InventorySlotSnapshot(1, potion, 10),
            ]);

        Assert.True(fullBag.TryRestoreState(fullBagSnapshot, out var restoreRes1));
        Assert.True(restoreRes1.IsSuccess);
        Assert.Empty(fullBagEvents);

        Assert.True(fullBag.TryExchange(
            sourceSlotIndex: 0,
            removeCount: 1,
            incomingItem: swordB,
            incomingCount: 1,
            out var exchangeRes1));
        Assert.True(exchangeRes1.IsSuccess);
        Assert.Equal(InventoryFailureReason.None, exchangeRes1.FailureReason);
        Assert.Equal(InventoryExecutionMode.Commit, exchangeRes1.ExecutionMode);

        Assert.Equal(2, fullBag.OccupiedSlotCount);
        Assert.Same(swordB, fullBag.GetSlot(0)?.Item);
        Assert.Equal(1, fullBag.GetSlot(0)?.Count);
        Assert.Same(potion, fullBag.GetSlot(1)?.Item);
        Assert.Equal(10, fullBag.GetSlot(1)?.Count);
        Assert.Equal(1, fullBag.GetTotalCount(SwordId));
        Assert.Equal(10, fullBag.GetTotalCount(PotionId));
        Assert.Equal([0], fullBag.GetSlotsByItemId(SwordId).Select(s => s.SlotIndex).ToArray());
        Assert.False(fullBag.TryFindSlot(swordA, out _));
        Assert.True(fullBag.TryFindSlot(swordB, out int swordBSlot));
        Assert.Equal(0, swordBSlot);

        var fullBagEvent = Assert.Single(fullBagEvents);
        Assert.Equal(BagId, fullBagEvent.ContainerId);
        Assert.Equal(InventoryOperationKind.Exchange, fullBagEvent.OperationKind);
        var fullBagDelta = Assert.Single(fullBagEvent.SlotDeltas);
        Assert.Equal(0, fullBagDelta.SlotIndex);
        Assert.Same(swordA, fullBagDelta.Before?.Item);
        Assert.Equal(1, fullBagDelta.Before?.Count);
        Assert.Same(swordB, fullBagDelta.After?.Item);
        Assert.Equal(1, fullBagDelta.After?.Count);

        // Case 2: Partial-stack exchange immediately after TryRestoreState (merges existing stack + spills to empty slot).
        var partialBag = ItemContainer.CreateBounded(BagId, capacity: 3);
        var partialBagEvents = new List<InventoryChangedEvent>();
        using var partialBagSub = partialBag.Subscribe(partialBagEvents.Add);

        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 5);
        var partialSnapshot = new InventoryContainerSnapshot(
            BagId,
            InventoryCapacityMode.Bounded,
            capacity: 3,
            slots:
            [
                new InventorySlotSnapshot(0, potion, 6),
                new InventorySlotSnapshot(2, elixir, 2),
            ]);

        Assert.True(partialBag.TryRestoreState(partialSnapshot, out var restoreRes2));
        Assert.True(restoreRes2.IsSuccess);
        Assert.Empty(partialBagEvents);

        Assert.True(partialBag.TryExchange(
            sourceSlotIndex: 0,
            removeCount: 2,
            incomingItem: elixir,
            incomingCount: 4,
            out var exchangeRes2));
        Assert.True(exchangeRes2.IsSuccess);

        Assert.Equal(3, partialBag.OccupiedSlotCount);
        Assert.Same(potion, partialBag.GetSlot(0)?.Item);
        Assert.Equal(4, partialBag.GetSlot(0)?.Count);
        Assert.Same(elixir, partialBag.GetSlot(1)?.Item);
        Assert.Equal(1, partialBag.GetSlot(1)?.Count);
        Assert.Same(elixir, partialBag.GetSlot(2)?.Item);
        Assert.Equal(5, partialBag.GetSlot(2)?.Count);
        Assert.Equal(4, partialBag.GetTotalCount(PotionId));
        Assert.Equal(6, partialBag.GetTotalCount(ElixirId));
        Assert.Equal([0], partialBag.GetSlotsByItemId(PotionId).Select(s => s.SlotIndex).ToArray());
        Assert.Equal([1, 2], partialBag.GetSlotsByItemId(ElixirId).Select(s => s.SlotIndex).ToArray());

        var partialEvent = Assert.Single(partialBagEvents);
        Assert.Equal(BagId, partialEvent.ContainerId);
        Assert.Equal(InventoryOperationKind.Exchange, partialEvent.OperationKind);
        Assert.Equal([0, 1, 2], partialEvent.SlotDeltas.Select(d => d.SlotIndex).ToArray());
        Assert.Equal(6, partialEvent.SlotDeltas[0].Before?.Count);
        Assert.Equal(4, partialEvent.SlotDeltas[0].After?.Count);
        Assert.Null(partialEvent.SlotDeltas[1].Before);
        Assert.Equal(1, partialEvent.SlotDeltas[1].After?.Count);
        Assert.Equal(2, partialEvent.SlotDeltas[2].Before?.Count);
        Assert.Equal(5, partialEvent.SlotDeltas[2].After?.Count);
    }

    private static ItemContainer CreatePopulatedBounded(
        out TestUniqueEquipmentItem sword,
        out SimpleInventoryItem potion,
        out List<InventoryChangedEvent> events)
    {
        var container = ItemContainer.CreateBounded(BagId, capacity: 4);
        sword = new TestUniqueEquipmentItem(SwordId, attackBonus: 9, serialNumber: 3, name: "OriginalSword");
        potion = new SimpleInventoryItem(PotionId, maxStack: 10);

        Assert.True(container.TryAdd(potion, 6, out _, targetSlotIndex: 0));
        Assert.True(container.TryAdd(sword, 1, out _, targetSlotIndex: 2));

        events = new List<InventoryChangedEvent>();
        container.Subscribe(events.Add);
        return container;
    }

    private static void AssertPopulatedBoundedUnchanged(
        ItemContainer container,
        TestUniqueEquipmentItem expectedSword,
        SimpleInventoryItem expectedPotion,
        List<InventoryChangedEvent> events)
    {
        Assert.Equal(4, container.SlotCount);
        Assert.Equal(2, container.OccupiedSlotCount);
        Assert.Same(expectedPotion, container.GetSlot(0)?.Item);
        Assert.Equal(6, container.GetSlot(0)?.Count);
        Assert.Null(container.GetSlot(1));
        Assert.Same(expectedSword, container.GetSlot(2)?.Item);
        Assert.Equal(1, container.GetSlot(2)?.Count);
        Assert.Null(container.GetSlot(3));
        Assert.Equal(6, container.GetTotalCount(PotionId));
        Assert.Equal(1, container.GetTotalCount(SwordId));
        Assert.Empty(events);
    }
}