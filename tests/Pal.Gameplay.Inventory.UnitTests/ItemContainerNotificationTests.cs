using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerNotificationTests
{
    private static readonly ItemId HerbId = new(101);
    private static readonly ItemId ElixirId = new(102);
    private static readonly ItemId SwordId = new(201);

    [Fact]
    public void InventoryChangedEvent_ValidatesArgumentsAndCopiesSlotDeltasDefensively()
    {
        var herb = new SimpleInventoryItem(HerbId, maxStack: 5);
        var deltas = new List<InventorySlotDelta>
        {
            new(0, null, new InventoryItemStack(herb, 3)),
            new(2, new InventoryItemStack(herb, 1), new InventoryItemStack(herb, 5)),
        };

        var evt = new InventoryChangedEvent(ContainerId.Parse("Bag"), InventoryOperationKind.Add, deltas);
        deltas.Clear();

        Assert.Equal(ContainerId.Parse("Bag"), evt.ContainerId);
        Assert.Equal(InventoryOperationKind.Add, evt.OperationKind);
        Assert.Equal(2, evt.SlotDeltas.Count);
        Assert.Equal(0, evt.SlotDeltas[0].SlotIndex);
        Assert.Null(evt.SlotDeltas[0].Before);
        Assert.Equal(3, evt.SlotDeltas[0].After!.Value.Count);
        Assert.Equal(2, evt.SlotDeltas[1].SlotIndex);
        Assert.Equal(1, evt.SlotDeltas[1].Before!.Value.Count);
        Assert.Equal(5, evt.SlotDeltas[1].After!.Value.Count);

        Assert.Throws<ArgumentException>(() => new InventoryChangedEvent(ContainerId.Invalid, InventoryOperationKind.Add, evt.SlotDeltas));
        Assert.Throws<ArgumentException>(() => new InventoryChangedEvent(ContainerId.Parse("Bag"), (InventoryOperationKind)999, evt.SlotDeltas));
        Assert.Throws<ArgumentNullException>(() => new InventoryChangedEvent(ContainerId.Parse("Bag"), InventoryOperationKind.Add, null!));
        Assert.Throws<ArgumentException>(() => new InventoryChangedEvent(ContainerId.Parse("Bag"), InventoryOperationKind.Add, []));
        Assert.Throws<ArgumentException>(() => new InventoryChangedEvent(
            ContainerId.Parse("Bag"),
            InventoryOperationKind.Add,
            [new InventorySlotDelta(-1, null, new InventoryItemStack(herb, 1))]));
        Assert.Throws<ArgumentException>(() => new InventoryChangedEvent(
            ContainerId.Parse("Bag"),
            InventoryOperationKind.Add,
            [
                new InventorySlotDelta(2, null, new InventoryItemStack(herb, 1)),
                new InventorySlotDelta(1, null, new InventoryItemStack(herb, 1)),
            ]));
        Assert.Throws<ArgumentException>(() => new InventoryChangedEvent(
            ContainerId.Parse("Bag"),
            InventoryOperationKind.Add,
            [
                new InventorySlotDelta(1, null, new InventoryItemStack(herb, 1)),
                new InventorySlotDelta(1, null, new InventoryItemStack(herb, 2)),
            ]));
    }

    [Fact]
    public void SingleContainerCommits_EmitExactlyOneOrderedEventPerOperation()
    {
        var container = ItemContainer.CreateBounded(ContainerId.Parse("Hero.Bag"), capacity: 6);
        var herb = new SimpleInventoryItem(HerbId, maxStack: 5);
        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 3);
        var sword = new SimpleInventoryItem(SwordId, maxStack: 1);

        var events = new List<InventoryChangedEvent>();
        using var sub = container.Subscribe(events.Add);

        // 1. Multi-slot single TryAdd (12 herbs -> slots 0:5, 1:5, 2:2) emits exactly 1 event
        Assert.True(container.TryAdd(herb, 12, out _));
        Assert.Single(events);
        Assert.Equal(ContainerId.Parse("Hero.Bag"), events[0].ContainerId);
        Assert.Equal(InventoryOperationKind.Add, events[0].OperationKind);
        Assert.Equal([0, 1, 2], events[0].SlotDeltas.Select(d => d.SlotIndex));
        Assert.Equal([5, 5, 2], events[0].SlotDeltas.Select(d => d.After!.Value.Count));
        Assert.All(events[0].SlotDeltas, d => Assert.Null(d.Before));

        // 2. Batch TryAdd (herb x4 merges into slot 2 + spills to slot 3; sword -> slot 4) emits exactly 1 event
        events.Clear();
        Assert.True(container.TryAdd([new InventoryItemStack(herb, 4), new InventoryItemStack(sword, 1)], out _));
        Assert.Single(events);
        Assert.Equal(InventoryOperationKind.BatchAdd, events[0].OperationKind);
        Assert.Equal([2, 3, 4], events[0].SlotDeltas.Select(d => d.SlotIndex));
        Assert.Equal(2, events[0].SlotDeltas[0].Before!.Value.Count);
        Assert.Equal(5, events[0].SlotDeltas[0].After!.Value.Count);
        Assert.Null(events[0].SlotDeltas[1].Before);
        Assert.Equal(1, events[0].SlotDeltas[1].After!.Value.Count);
        Assert.Same(sword, events[0].SlotDeltas[2].After!.Value.Item);

        // 3. TryRemove across multiple slots (remove 6 herbs -> drains slot 3 (1) and slot 2 (5)) emits 1 ascending event
        events.Clear();
        Assert.True(container.TryRemove(HerbId, 6, out _));
        Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Remove, events[0].OperationKind);
        Assert.Equal([2, 3], events[0].SlotDeltas.Select(d => d.SlotIndex));
        Assert.Null(events[0].SlotDeltas[0].After);
        Assert.Null(events[0].SlotDeltas[1].After);

        // 4. TrySplit (slot 0: 5 -> slot 0: 3, slot 2: 2) emits 1 event
        events.Clear();
        Assert.True(container.TrySplit(0, 2, out _));
        Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Split, events[0].OperationKind);
        Assert.Equal([0, 2], events[0].SlotDeltas.Select(d => d.SlotIndex));
        Assert.Equal(5, events[0].SlotDeltas[0].Before!.Value.Count);
        Assert.Equal(3, events[0].SlotDeltas[0].After!.Value.Count);
        Assert.Null(events[0].SlotDeltas[1].Before);
        Assert.Equal(2, events[0].SlotDeltas[1].After!.Value.Count);

        // 5. TryMoveOrSwap (swap slot 4 sword with slot 0 herb) emits 1 ascending event
        events.Clear();
        Assert.True(container.TryMoveOrSwap(4, 0, out _));
        Assert.Single(events);
        Assert.Equal(InventoryOperationKind.MoveOrSwap, events[0].OperationKind);
        Assert.Equal([0, 4], events[0].SlotDeltas.Select(d => d.SlotIndex));
        Assert.Equal(HerbId, events[0].SlotDeltas[0].Before!.Value.ItemId);
        Assert.Same(sword, events[0].SlotDeltas[0].After!.Value.Item);
        Assert.Same(sword, events[0].SlotDeltas[1].Before!.Value.Item);
        Assert.Equal(HerbId, events[0].SlotDeltas[1].After!.Value.ItemId);

        // Add elixir at slot 5 to create sparse layout before compact
        Assert.True(container.TryAdd(elixir, 2, out _, targetSlotIndex: 5));

        // 6. TryCompact with merge emits exactly 1 ascending event covering all changed slots
        events.Clear();
        Assert.True(container.TryCompact(out _, mergeCompatibleStacks: true));
        Assert.Single(events);
        Assert.Equal(InventoryOperationKind.Compact, events[0].OperationKind);
        var indices = events[0].SlotDeltas.Select(d => d.SlotIndex).ToArray();
        Assert.Equal(indices.OrderBy(i => i), indices);
        Assert.All(events[0].SlotDeltas, d => Assert.NotEqual(d.Before, d.After));
    }

    [Fact]
    public void FailedNoChangeAndPreviewOperations_EmitZeroEvents()
    {
        var container = ItemContainer.CreateBounded(ContainerId.Parse("Bag"), capacity: 2);
        var herb = new SimpleInventoryItem(HerbId, maxStack: 5);
        var sword = new SimpleInventoryItem(SwordId, maxStack: 1);

        Assert.True(container.TryAdd(herb, 4, out _));
        Assert.True(container.TryAdd(sword, 1, out _));

        var events = new List<InventoryChangedEvent>();
        using var sub = container.Subscribe(events.Add);

        // Failures across all single-container primitives
        Assert.False(container.TryAdd(herb, 5, out _)); // insufficient capacity
        Assert.False(container.TryAdd([new InventoryItemStack(herb, 10)], out _));
        Assert.False(container.TryRemove(HerbId, 99, out _));
        Assert.False(container.TryRemove(0, 99, out _));
        Assert.False(container.TryRemove(new SimpleInventoryItem(SwordId, maxStack: 1), out _));
        Assert.False(container.TryMoveOrSwap(0, 0, out _));
        Assert.False(container.TrySplit(0, 2, out _)); // no empty slot
        Assert.False(container.TryCompact(out var compactRes)); // already compact -> NoChange
        Assert.Equal(InventoryFailureReason.NoChange, compactRes.FailureReason);

        // Preview calls across all single-container primitives (including operations that would succeed on Commit)
        Assert.True(container.TryAdd(herb, 1, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(container.TryAdd([new InventoryItemStack(herb, 1)], out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(container.TryRemove(HerbId, 2, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(container.TryRemove(0, 2, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(container.TryRemove(sword, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(container.TryMoveOrSwap(0, 1, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(container.TrySplit(0, 1, out _, targetSlotIndex: 0, executionMode: InventoryExecutionMode.Preview) == false);

        // Make a gap to preview TryCompact
        var compactTarget = ItemContainer.CreateBounded(ContainerId.Parse("PreviewCompact2"), capacity: 3);
        Assert.True(compactTarget.TryAdd(herb, 2, out _, targetSlotIndex: 2));
        using var compactSub = compactTarget.Subscribe(events.Add);
        Assert.True(compactTarget.TryCompact(out _, executionMode: InventoryExecutionMode.Preview));

        Assert.Empty(events);
    }

    [Fact]
    public void CrossContainerTryTransfer_AllOrNothingAndAllowPartial_NotifySourceThenTargetAfterDualCommit()
    {
        var source = ItemContainer.CreateBounded(ContainerId.Parse("Bag.Source"), capacity: 4);
        var target = ItemContainer.CreateBounded(ContainerId.Parse("Chest.Target"), capacity: 2);
        var herb = new SimpleInventoryItem(HerbId, maxStack: 5);
        var sword = new SimpleInventoryItem(SwordId, maxStack: 1);

        Assert.True(source.TryAdd(herb, 9, out _)); // slot 0:5, slot 1:4
        Assert.True(source.TryAdd(sword, 1, out _)); // slot 2: sword
        Assert.True(target.TryAdd(herb, 2, out _)); // slot 0:2 (headroom 3 in slot 0 + 5 in slot 1 = 8)

        var timeline = new List<(string Stage, ContainerId ContainerId, InventoryOperationKind Kind, int SourceTotal, int TargetTotal, IReadOnlyList<InventorySlotDelta> Deltas)>();
        using var srcSub = source.Subscribe(e =>
            timeline.Add(("Source", e.ContainerId, e.OperationKind, source.GetTotalCount(HerbId), target.GetTotalCount(HerbId), e.SlotDeltas)));
        using var dstSub = target.Subscribe(e =>
            timeline.Add(("Target", e.ContainerId, e.OperationKind, source.GetTotalCount(HerbId), target.GetTotalCount(HerbId), e.SlotDeltas)));

        // 1. AllOrNothing by ItemId (transfer 6 herbs: source 9->3, target 2->8; conserved total = 11)
        Assert.True(source.TryTransfer(target, HerbId, 6, out var transferAll));
        Assert.Equal(6, transferAll.AppliedQuantity);
        Assert.Equal(2, timeline.Count);

        Assert.Equal("Source", timeline[0].Stage);
        Assert.Equal(ContainerId.Parse("Bag.Source"), timeline[0].ContainerId);
        Assert.Equal(InventoryOperationKind.TransferOut, timeline[0].Kind);
        // When source callback fires, BOTH containers are already committed and total is conserved!
        Assert.Equal(3, timeline[0].SourceTotal);
        Assert.Equal(8, timeline[0].TargetTotal);
        Assert.Equal([0, 1], timeline[0].Deltas.Select(d => d.SlotIndex));

        Assert.Equal("Target", timeline[1].Stage);
        Assert.Equal(ContainerId.Parse("Chest.Target"), timeline[1].ContainerId);
        Assert.Equal(InventoryOperationKind.TransferIn, timeline[1].Kind);
        Assert.Equal(3, timeline[1].SourceTotal);
        Assert.Equal(8, timeline[1].TargetTotal);
        Assert.Equal([0, 1], timeline[1].Deltas.Select(d => d.SlotIndex));

        // 2. AllowPartial by source slot (target slot 1 has headroom 2; request 3 -> transfers 2)
        timeline.Clear();
        Assert.True(source.TryTransfer(target, sourceSlotIndex: 0, count: 3, out var partialRes, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(2, partialRes.AppliedQuantity);
        Assert.Equal(1, partialRes.RemainingQuantity);
        Assert.True(partialRes.IsPartial);
        Assert.Equal(2, timeline.Count);
        Assert.Equal(InventoryOperationKind.TransferOut, timeline[0].Kind);
        Assert.Equal(1, timeline[0].SourceTotal);
        Assert.Equal(10, timeline[0].TargetTotal);
        Assert.Equal(InventoryOperationKind.TransferIn, timeline[1].Kind);
        Assert.Equal(1, timeline[1].SourceTotal);
        Assert.Equal(10, timeline[1].TargetTotal);

        // 3. Non-stackable reference transfer to an unbounded vault
        var vault = ItemContainer.CreateUnbounded(ContainerId.Parse("Vault"));
        var refEvents = new List<InventoryChangedEvent>();
        using var vaultSub = vault.Subscribe(refEvents.Add);
        timeline.Clear();

        Assert.True(source.TryTransfer(vault, sword, out var refTransfer));
        Assert.Equal(1, refTransfer.AppliedQuantity);
        Assert.Single(timeline);
        Assert.Equal(InventoryOperationKind.TransferOut, timeline[0].Kind);
        Assert.Single(timeline[0].Deltas);
        Assert.Equal(2, timeline[0].Deltas[0].SlotIndex);
        Assert.Same(sword, timeline[0].Deltas[0].Before!.Value.Item);
        Assert.Null(timeline[0].Deltas[0].After);

        Assert.Single(refEvents);
        Assert.Equal(InventoryOperationKind.TransferIn, refEvents[0].OperationKind);
        Assert.Single(refEvents[0].SlotDeltas);
        Assert.Equal(0, refEvents[0].SlotDeltas[0].SlotIndex);
        Assert.Null(refEvents[0].SlotDeltas[0].Before);
        Assert.Same(sword, refEvents[0].SlotDeltas[0].After!.Value.Item);
    }

    [Fact]
    public void CrossContainerTryTransfer_FailuresAndPreview_EmitZeroEvents_AndTargetOnlySubscriberWorks()
    {
        var source = ItemContainer.CreateBounded(ContainerId.Parse("Src"), capacity: 2);
        var target = ItemContainer.CreateBounded(ContainerId.Parse("Dst"), capacity: 1);
        var herb = new SimpleInventoryItem(HerbId, maxStack: 5);

        Assert.True(source.TryAdd(herb, 5, out _));
        Assert.True(target.TryAdd(herb, 3, out _)); // headroom = 2

        var sourceEvents = new List<InventoryChangedEvent>();
        var targetEvents = new List<InventoryChangedEvent>();
        using var srcSub = source.Subscribe(sourceEvents.Add);
        using var dstSub = target.Subscribe(targetEvents.Add);

        // Failure: insufficient capacity (AllOrNothing requests 4, headroom is 2)
        Assert.False(source.TryTransfer(target, HerbId, 4, out _));
        // Failure: same container
        Assert.False(source.TryTransfer(source, HerbId, 1, out _));
        // Failure: null target
        Assert.False(source.TryTransfer(null!, HerbId, 1, out _));
        // Preview: valid AllOrNothing and AllowPartial
        Assert.True(source.TryTransfer(target, HerbId, 2, out _, executionMode: InventoryExecutionMode.Preview));
        Assert.True(source.TryTransfer(target, sourceSlotIndex: 0, count: 4, out _, partialMode: InventoryPartialMode.AllowPartial, executionMode: InventoryExecutionMode.Preview));

        Assert.Empty(sourceEvents);
        Assert.Empty(targetEvents);

        // Unsubscribe source only; target still receives TransferIn cleanly
        srcSub.Dispose();
        Assert.True(source.TryTransfer(target, HerbId, 2, out _));
        Assert.Empty(sourceEvents);
        Assert.Single(targetEvents);
        Assert.Equal(InventoryOperationKind.TransferIn, targetEvents[0].OperationKind);
        Assert.Equal(5, target.GetTotalCount(HerbId));
        Assert.Equal(3, source.GetTotalCount(HerbId));
    }

    [Fact]
    public void UnboundedContainer_SingleSlotAddAndClear_EmitExactSlotDeltasWithoutIndexShift()
    {
        var bag = ItemContainer.CreateUnbounded(ContainerId.Parse("Unlimited"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 5);
        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 5);

        Assert.True(bag.TryAdd(herb, 5, out _));   // slot 0
        Assert.True(bag.TryAdd(elixir, 3, out _)); // slot 1

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        Assert.True(bag.TryRemove(0, 5, out _));
        Assert.Single(events);
        Assert.Single(events[0].SlotDeltas);
        Assert.Equal(0, events[0].SlotDeltas[0].SlotIndex);
        Assert.Equal(5, events[0].SlotDeltas[0].Before!.Value.Count);
        Assert.Null(events[0].SlotDeltas[0].After);
        Assert.Equal(elixir, bag.GetSlot(1)!.Value.Item);
    }

    [Fact]
    public void IntMaxValueStack_MoveSplitAndCompactToLowerSlot_CommitAtomicallyWithoutOverflowAndEmitCompleteEvents()
    {
        var goldId = new ItemId(777);
        var gold = new SimpleInventoryItem(goldId, maxStack: int.MaxValue);

        // 1. TryMoveOrSwap(1 -> 0) with int.MaxValue in slot 1 and empty slot 0
        var moveBag = ItemContainer.CreateBounded(ContainerId.Parse("MaxMoveBag"), capacity: 2);
        Assert.True(moveBag.TryAdd(gold, int.MaxValue, out _, targetSlotIndex: 1));
        var moveEvents = new List<InventoryChangedEvent>();
        using (moveBag.Subscribe(moveEvents.Add))
        {
            Assert.True(moveBag.TryMoveOrSwap(1, 0, out var moveRes));
            Assert.True(moveRes.IsSuccess);
        }

        Assert.Equal(int.MaxValue, moveBag.GetTotalCount(goldId));
        Assert.Equal(int.MaxValue, moveBag.GetSlot(0)!.Value.Count);
        Assert.Null(moveBag.GetSlot(1));
        var moveEvt = Assert.Single(moveEvents);
        Assert.Equal(InventoryOperationKind.MoveOrSwap, moveEvt.OperationKind);
        Assert.Equal(2, moveEvt.SlotDeltas.Count);
        Assert.Equal(0, moveEvt.SlotDeltas[0].SlotIndex);
        Assert.Null(moveEvt.SlotDeltas[0].Before);
        Assert.Equal(int.MaxValue, moveEvt.SlotDeltas[0].After!.Value.Count);
        Assert.Equal(1, moveEvt.SlotDeltas[1].SlotIndex);
        Assert.Equal(int.MaxValue, moveEvt.SlotDeltas[1].Before!.Value.Count);
        Assert.Null(moveEvt.SlotDeltas[1].After);

        // 2. TrySplit(1, 1, targetSlotIndex: 0) with int.MaxValue in slot 1 and empty slot 0
        var splitBag = ItemContainer.CreateBounded(ContainerId.Parse("MaxSplitBag"), capacity: 2);
        Assert.True(splitBag.TryAdd(gold, int.MaxValue, out _, targetSlotIndex: 1));
        var splitEvents = new List<InventoryChangedEvent>();
        using (splitBag.Subscribe(splitEvents.Add))
        {
            Assert.True(splitBag.TrySplit(1, 1, out var splitRes, targetSlotIndex: 0));
            Assert.True(splitRes.IsSuccess);
            Assert.Equal(1, splitRes.AppliedQuantity);
        }

        Assert.Equal(int.MaxValue, splitBag.GetTotalCount(goldId));
        Assert.Equal(1, splitBag.GetSlot(0)!.Value.Count);
        Assert.Equal(int.MaxValue - 1, splitBag.GetSlot(1)!.Value.Count);
        var splitEvt = Assert.Single(splitEvents);
        Assert.Equal(InventoryOperationKind.Split, splitEvt.OperationKind);
        Assert.Equal(2, splitEvt.SlotDeltas.Count);
        Assert.Equal(0, splitEvt.SlotDeltas[0].SlotIndex);
        Assert.Null(splitEvt.SlotDeltas[0].Before);
        Assert.Equal(1, splitEvt.SlotDeltas[0].After!.Value.Count);
        Assert.Equal(1, splitEvt.SlotDeltas[1].SlotIndex);
        Assert.Equal(int.MaxValue, splitEvt.SlotDeltas[1].Before!.Value.Count);
        Assert.Equal(int.MaxValue - 1, splitEvt.SlotDeltas[1].After!.Value.Count);

        // 3. TryCompact() with int.MaxValue in slot 1 and empty slot 0
        var compactBag = ItemContainer.CreateBounded(ContainerId.Parse("MaxCompactBag"), capacity: 2);
        Assert.True(compactBag.TryAdd(gold, int.MaxValue, out _, targetSlotIndex: 1));
        var compactEvents = new List<InventoryChangedEvent>();
        using (compactBag.Subscribe(compactEvents.Add))
        {
            Assert.True(compactBag.TryCompact(out var compactRes));
            Assert.True(compactRes.IsSuccess);
        }

        Assert.Equal(int.MaxValue, compactBag.GetTotalCount(goldId));
        Assert.Equal(int.MaxValue, compactBag.GetSlot(0)!.Value.Count);
        Assert.Null(compactBag.GetSlot(1));
        var compactEvt = Assert.Single(compactEvents);
        Assert.Equal(InventoryOperationKind.Compact, compactEvt.OperationKind);
        Assert.Equal(2, compactEvt.SlotDeltas.Count);
        Assert.Equal(0, compactEvt.SlotDeltas[0].SlotIndex);
        Assert.Null(compactEvt.SlotDeltas[0].Before);
        Assert.Equal(int.MaxValue, compactEvt.SlotDeltas[0].After!.Value.Count);
        Assert.Equal(1, compactEvt.SlotDeltas[1].SlotIndex);
        Assert.Equal(int.MaxValue, compactEvt.SlotDeltas[1].Before!.Value.Count);
        Assert.Null(compactEvt.SlotDeltas[1].After);
    }
}
