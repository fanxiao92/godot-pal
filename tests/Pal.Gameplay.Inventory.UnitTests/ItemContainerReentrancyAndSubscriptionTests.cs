using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class ItemContainerReentrancyAndSubscriptionTests
{
    private static readonly ItemId HerbId = new(101);
    private static readonly ItemId ElixirId = new(102);

    [Fact]
    public void Subscribe_RejectsNullHandler_AndDisposeIsIdempotent()
    {
        var bag = ItemContainer.CreateUnbounded(ContainerId.Parse("Bag"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 10);

        Assert.Throws<ArgumentNullException>(() => bag.Subscribe(null!));

        int callsA = 0;
        int callsB = 0;
        var subA = bag.Subscribe(_ => callsA++);
        using var subB = bag.Subscribe(_ => callsB++);

        Assert.True(bag.TryAdd(herb, 1, out _));
        Assert.Equal(1, callsA);
        Assert.Equal(1, callsB);

        subA.Dispose();
        subA.Dispose(); // idempotent repeat dispose must not throw or disturb subB

        Assert.True(bag.TryAdd(herb, 1, out _));
        Assert.Equal(1, callsA);
        Assert.Equal(2, callsB);
    }

    [Fact]
    public void SnapshotIsolation_SelfUnsubscribeOtherUnsubscribeAndLateSubscribeInsideCallback_AreSafe()
    {
        var bag = ItemContainer.CreateUnbounded(ContainerId.Parse("Bag"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 20);
        var log = new List<string>();

        IDisposable? sub1 = null;
        IDisposable? sub2 = null;
        IDisposable? subLate = null;

        sub1 = bag.Subscribe(_ =>
        {
            log.Add("S1");
            sub1!.Dispose();
            sub1.Dispose(); // idempotent inside callback
            sub2!.Dispose(); // unsubscribe sibling during current dispatch wave
            subLate = bag.Subscribe(_ => log.Add("SLate")); // added during current dispatch wave
        });

        sub2 = bag.Subscribe(_ => log.Add("S2"));
        using var sub3 = bag.Subscribe(_ => log.Add("S3"));

        // Wave 1 uses copy-on-mutate snapshot taken before S1 ran: S1, S2, S3 all receive wave 1; SLate does not.
        Assert.True(bag.TryAdd(herb, 1, out _));
        Assert.Equal(["S1", "S2", "S3"], log);

        // Wave 2 reflects mutations: S1 and S2 are gone, S3 and SLate receive wave 2.
        log.Clear();
        Assert.True(bag.TryAdd(herb, 1, out _));
        Assert.Equal(["S3", "SLate"], log);

        subLate?.Dispose();
    }

    [Fact]
    public void ReentrantSingleAndCrossContainerMutations_DrainInDeterministicFifoOrder()
    {
        var bagA = ItemContainer.CreateUnbounded(ContainerId.Parse("BagA"));
        var bagB = ItemContainer.CreateUnbounded(ContainerId.Parse("BagB"));
        var bagC = ItemContainer.CreateUnbounded(ContainerId.Parse("BagC"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 50);
        var elixir = new SimpleInventoryItem(ElixirId, maxStack: 50);

        var log = new List<string>();
        bool triggeredA = false;
        bool triggeredB = false;

        // A1 triggers both a self-reentrant write on A and a cross-container write on B
        using var subA1 = bagA.Subscribe(e =>
        {
            log.Add($"A1:{e.OperationKind}:total={bagA.GetTotalCount(HerbId)}");
            if (!triggeredA)
            {
                triggeredA = true;
                Assert.True(bagA.TryAdd(herb, 2, out _));
                Assert.True(bagB.TryAdd(elixir, 3, out _));
            }
        });

        // A2 MUST observe the initial A event BEFORE A's reentrant event or B's event fires
        using var subA2 = bagA.Subscribe(e =>
        {
            log.Add($"A2:{e.OperationKind}:total={bagA.GetTotalCount(HerbId)}");
        });

        // B1 triggers a write on C
        using var subB1 = bagB.Subscribe(e =>
        {
            log.Add($"B1:{e.OperationKind}:total={bagB.GetTotalCount(ElixirId)}");
            if (!triggeredB)
            {
                triggeredB = true;
                Assert.True(bagC.TryAdd(herb, 4, out _));
            }
        });

        using var subB2 = bagB.Subscribe(e =>
        {
            log.Add($"B2:{e.OperationKind}:total={bagB.GetTotalCount(ElixirId)}");
        });

        using var subC1 = bagC.Subscribe(e =>
        {
            log.Add($"C1:{e.OperationKind}:total={bagC.GetTotalCount(HerbId)}");
        });

        Assert.True(bagA.TryAdd(herb, 1, out _));

        Assert.Equal(
            [
                // Round 1: initial A event delivered to A1 then A2 (A state already committed to 3 when A2 runs)
                "A1:Add:total=1",
                "A2:Add:total=3",
                // Round 2: FIFO order -> reentrant A event first, then B event
                "A1:Add:total=3",
                "A2:Add:total=3",
                "B1:Add:total=3",
                "B2:Add:total=3",
                // Round 3: C event enqueued by B1
                "C1:Add:total=4",
            ],
            log);
    }

    [Fact]
    public void ReentrantWriteInsideTransferSourceCallback_DeliversTargetTransferInBeforeReentrantEvent()
    {
        var source = ItemContainer.CreateUnbounded(ContainerId.Parse("Source"));
        var target = ItemContainer.CreateUnbounded(ContainerId.Parse("Target"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 20);

        Assert.True(source.TryAdd(herb, 5, out _));

        var log = new List<string>();
        bool reentered = false;

        using var srcSub = source.Subscribe(e =>
        {
            log.Add($"{e.ContainerId.Value}:{e.OperationKind}");
            if (!reentered && e.OperationKind == InventoryOperationKind.TransferOut)
            {
                reentered = true;
                Assert.True(source.TryAdd(herb, 1, out _));
            }
        });

        using var dstSub = target.Subscribe(e =>
        {
            log.Add($"{e.ContainerId.Value}:{e.OperationKind}");
        });

        Assert.True(source.TryTransfer(target, HerbId, 2, out _));

        // Same-wave TransferOut and TransferIn drain before the re-entrant Add enqueued by source's callback.
        Assert.Equal(["Source:TransferOut", "Target:TransferIn", "Source:Add"], log);
        Assert.Equal(4, source.GetTotalCount(HerbId));
        Assert.Equal(2, target.GetTotalCount(HerbId));
    }

    [Fact]
    public void Exact64RoundReentrancyChain_CompletesWithoutThrowing_And65thRoundThrows()
    {
        var bag = ItemContainer.CreateUnbounded(ContainerId.Parse("ExactLimitBag"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 200);
        int deliveries = 0;

        using (bag.Subscribe(evt =>
        {
            deliveries++;
            // Round 1..63 trigger another write -> total 64 rounds (allowed)
            if (deliveries < InventoryReentrancyLimitExceededException.DefaultMaxRounds)
            {
                Assert.True(bag.TryAdd(herb, 1, out _));
            }
        }))
        {
            Assert.True(bag.TryAdd(herb, 1, out _));
        }

        Assert.Equal(64, deliveries);
        Assert.Equal(64, bag.GetTotalCount(HerbId));

        // Now allow one more trigger on round 64 -> enters round 65 and throws deterministically
        int overDeliveries = 0;
        using (bag.Subscribe(evt =>
        {
            overDeliveries++;
            if (overDeliveries <= InventoryReentrancyLimitExceededException.DefaultMaxRounds)
            {
                Assert.True(bag.TryAdd(herb, 1, out _));
            }
        }))
        {
            var ex = Assert.Throws<InventoryReentrancyLimitExceededException>(() => bag.TryAdd(herb, 1, out _));
            Assert.Equal(64, ex.MaxRounds);
            Assert.Contains("ExactLimitBag:Add", ex.InvolvedTargets);
        }

        Assert.Equal(64, overDeliveries);
        // 64 from first run + 1 initial + 64 reentrant commits = 129, container state remains consistent
        Assert.Equal(129, bag.GetTotalCount(HerbId));
    }

    [Fact]
    public void CrossContainerMutualCycle_ThrowsAtDefault64Rounds_ClearsQueue_PreservesConsistencyAndRecovers()
    {
        var bagA = ItemContainer.CreateBounded(ContainerId.Parse("BagA"), capacity: 2);
        var bagB = ItemContainer.CreateBounded(ContainerId.Parse("BagB"), capacity: 2);
        var herb = new SimpleInventoryItem(HerbId, maxStack: 10);

        Assert.True(bagA.TryAdd(herb, 5, out _));
        Assert.True(bagB.TryAdd(herb, 5, out _));

        bool cycleEnabled = true;
        int countA = 0;
        int countB = 0;

        using var subA = bagA.Subscribe(e =>
        {
            countA++;
            if (cycleEnabled && e.OperationKind == InventoryOperationKind.TransferIn)
            {
                Assert.True(bagA.TryTransfer(bagB, HerbId, 1, out _));
            }
        });

        using var subB = bagB.Subscribe(e =>
        {
            countB++;
            if (cycleEnabled && e.OperationKind == InventoryOperationKind.TransferIn)
            {
                Assert.True(bagB.TryTransfer(bagA, HerbId, 1, out _));
            }
        });

        var ex = Assert.Throws<InventoryReentrancyLimitExceededException>(() => bagA.TryTransfer(bagB, HerbId, 1, out _));

        Assert.Equal(InventoryReentrancyLimitExceededException.DefaultMaxRounds, ex.MaxRounds);
        Assert.Contains(ex.InvolvedTargets, t => t.StartsWith("BagA:", StringComparison.Ordinal));
        Assert.Contains(ex.InvolvedTargets, t => t.StartsWith("BagB:", StringComparison.Ordinal));
        Assert.Contains("64", ex.Message, StringComparison.Ordinal);

        // Total count is strictly conserved across both containers after the exception
        Assert.Equal(10, bagA.GetTotalCount(HerbId) + bagB.GetTotalCount(HerbId));
        Assert.Equal(64, countA);
        Assert.Equal(64, countB);

        // After breaking the cycle, pending queue was cleared and normal dispatch resumes cleanly
        cycleEnabled = false;
        int afterA = 0;
        int afterB = 0;
        using var verifyA = bagA.Subscribe(_ => afterA++);
        using var verifyB = bagB.Subscribe(_ => afterB++);

        Assert.True(bagA.TryTransfer(bagB, HerbId, 1, out _));
        Assert.Equal(1, afterA);
        Assert.Equal(1, afterB);
        Assert.Equal(10, bagA.GetTotalCount(HerbId) + bagB.GetTotalCount(HerbId));
    }

    [Fact]
    public void ListenerException_ClearsPendingQueueAndSession_SoSubsequentOperationsWorkNormally()
    {
        var bagA = ItemContainer.CreateUnbounded(ContainerId.Parse("ErrA"));
        var bagB = ItemContainer.CreateUnbounded(ContainerId.Parse("ErrB"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 20);

        bool shouldThrow = true;
        int receivedB = 0;

        using var subA = bagA.Subscribe(evt =>
        {
            Assert.True(bagB.TryAdd(herb, 2, out _)); // enqueued for next wave
            if (shouldThrow)
            {
                throw new InvalidOperationException("Boom inside subscriber.");
            }
        });

        using var subB = bagB.Subscribe(_ => receivedB++);

        var thrown = Assert.Throws<InvalidOperationException>(() => bagA.TryAdd(herb, 1, out _));
        Assert.Equal("Boom inside subscriber.", thrown.Message);

        // State commits succeeded before throw, pending queued event for bagB was discarded on unwind
        Assert.Equal(1, bagA.GetTotalCount(HerbId));
        Assert.Equal(2, bagB.GetTotalCount(HerbId));
        Assert.Equal(0, receivedB);

        // Subsequent top-level operations must not observe stale session state
        shouldThrow = false;
        Assert.True(bagA.TryAdd(herb, 1, out _));
        Assert.Equal(2, bagA.GetTotalCount(HerbId));
        Assert.Equal(4, bagB.GetTotalCount(HerbId));
        Assert.Equal(1, receivedB);
    }

    [Fact]
    public void CrossContainerMutualAddCycle_ThrowsAtDefault64RoundsWithBothContainerDiagnostics()
    {
        var bagA = ItemContainer.CreateUnbounded(ContainerId.Parse("LoopA"));
        var bagB = ItemContainer.CreateUnbounded(ContainerId.Parse("LoopB"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 200);

        using var subA = bagA.Subscribe(evt => Assert.True(bagB.TryAdd(herb, 1, out _)));
        using var subB = bagB.Subscribe(evt => Assert.True(bagA.TryAdd(herb, 1, out _)));

        var ex = Assert.Throws<InventoryReentrancyLimitExceededException>(() => bagA.TryAdd(herb, 1, out _));
        Assert.Equal(64, ex.MaxRounds);
        Assert.Contains("LoopA:Add", ex.InvolvedTargets);
        Assert.Contains("LoopB:Add", ex.InvolvedTargets);
        // 33 commits on LoopA (initial + 32 from LoopB) and 32 commits on LoopB (from LoopA) = 65 total commits
        Assert.Equal(33, bagA.GetTotalCount(HerbId));
        Assert.Equal(32, bagB.GetTotalCount(HerbId));
    }

    [Fact]
    public void TransferSourceCallback_SubscribingToTarget_ReceivesSameTransferInEvent()
    {
        var source = ItemContainer.CreateUnbounded(ContainerId.Parse("DynSrc"));
        var target = ItemContainer.CreateUnbounded(ContainerId.Parse("DynDst"));
        var herb = new SimpleInventoryItem(HerbId, maxStack: 10);

        Assert.True(source.TryAdd(herb, 3, out _));

        var log = new List<string>();
        IDisposable? lateTargetSub = null;

        using var srcSub = source.Subscribe(e =>
        {
            log.Add($"Src:{e.OperationKind}");
            lateTargetSub = target.Subscribe(te => log.Add($"Dst:{te.OperationKind}"));
        });

        Assert.True(source.TryTransfer(target, HerbId, 2, out _));
        lateTargetSub?.Dispose();

        Assert.Equal(["Src:TransferOut", "Dst:TransferIn"], log);
    }

    [Fact]
    public void CustomMaxReentrancyRounds_AllowsExactLimitAndThrowsOnNextRoundForSingleAndCrossContainer()
    {
        var bag = ItemContainer.CreateUnbounded(ContainerId.Parse("CustomLimitBag"), maxReentrancyRounds: 3);
        var herb = new SimpleInventoryItem(HerbId, maxStack: 50);

        // Exactly 3 rounds pass cleanly (rounds 1 and 2 enqueue 1 more write each -> 3 total waves).
        int exactDeliveries = 0;
        using (bag.Subscribe(evt =>
        {
            exactDeliveries++;
            if (exactDeliveries < 3)
            {
                Assert.True(bag.TryAdd(herb, 1, out _));
            }
        }))
        {
            Assert.True(bag.TryAdd(herb, 1, out _));
        }

        Assert.Equal(3, exactDeliveries);
        Assert.Equal(3, bag.GetTotalCount(HerbId));

        // 4th round throws with MaxRounds == 3.
        int overDeliveries = 0;
        using (bag.Subscribe(evt =>
        {
            overDeliveries++;
            if (overDeliveries <= 3)
            {
                Assert.True(bag.TryAdd(herb, 1, out _));
            }
        }))
        {
            var ex = Assert.Throws<InventoryReentrancyLimitExceededException>(() => bag.TryAdd(herb, 1, out _));
            Assert.Equal(3, ex.MaxRounds);
            Assert.Contains("CustomLimitBag:Add", ex.InvolvedTargets);
        }

        Assert.Equal(3, overDeliveries);

        // Cross-container transfer initiated by a container with custom limit 3 enforces MaxRounds == 3.
        var src = ItemContainer.CreateBounded(ContainerId.Parse("CustomSrc"), capacity: 2, maxReentrancyRounds: 3);
        var dst = ItemContainer.CreateBounded(ContainerId.Parse("DefaultDst"), capacity: 2);
        Assert.True(src.TryAdd(herb, 5, out _));
        Assert.True(dst.TryAdd(herb, 5, out _));

        using var srcSub = src.Subscribe(e =>
        {
            if (e.OperationKind == InventoryOperationKind.TransferIn)
            {
                Assert.True(src.TryTransfer(dst, HerbId, 1, out _));
            }
        });
        using var dstSub = dst.Subscribe(e =>
        {
            if (e.OperationKind == InventoryOperationKind.TransferIn)
            {
                Assert.True(dst.TryTransfer(src, HerbId, 1, out _));
            }
        });

        var crossEx = Assert.Throws<InventoryReentrancyLimitExceededException>(() => src.TryTransfer(dst, HerbId, 1, out _));
        Assert.Equal(3, crossEx.MaxRounds);
        Assert.Equal(10, src.GetTotalCount(HerbId) + dst.GetTotalCount(HerbId));
    }
}