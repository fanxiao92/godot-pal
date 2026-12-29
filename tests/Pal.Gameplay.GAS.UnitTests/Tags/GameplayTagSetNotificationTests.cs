using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GameplayTagSetNotificationTests
{
    private static readonly GameplayTag Status = new("Status");
    private static readonly GameplayTag StatusDebuff = new("Status.Debuff");
    private static readonly GameplayTag StatusDebuffPoison = new("Status.Debuff.Poison");
    private static readonly GameplayTag StatusDebuffBurn = new("Status.Debuff.Burn");
    private static readonly GameplayTag InputBlockExploration = new("Input.Block.Exploration");
    private static readonly GameplayTag InputBlockCutscene = new("Input.Block.Exploration.Cutscene");
    private static readonly GameplayTag InputBlockBattle = new("Input.Block.Exploration.Battle");
    private static readonly GameplayTag LoopA = new("Loop.A");
    private static readonly GameplayTag LoopB = new("Loop.B");

    [Fact]
    public void TagChanged_FiresInDeterministicSubscriptionOrder_AndMarksPresenceBoundariesAccurately()
    {
        var tags = new GameplayTagSet();
        var log = new List<string>();
        var events = new List<TagChangedEvent>();

        tags.TagChanged += evt =>
        {
            log.Add($"A:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}");
            events.Add(evt);
        };
        using var subB = tags.Subscribe(evt => log.Add($"B:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}"));

        var src1 = new GrantSource("skill.venom", "Effect");
        var src2 = new GrantSource("trap.swamp", "Environment");

        var g1 = tags.Grant(StatusDebuffPoison, src1);

        Assert.Equal(3, events.Count);
        Assert.Equal(
            [
                new TagChangedEvent(Status, 0, 1, src1),
                new TagChangedEvent(StatusDebuff, 0, 1, src1),
                new TagChangedEvent(StatusDebuffPoison, 0, 1, src1),
            ],
            events);
        Assert.All(events, e =>
        {
            Assert.True(e.WasAdded);
            Assert.False(e.WasRemoved);
            Assert.True(e.CrossedPresenceBoundary);
        });

        Assert.Equal(
            [
                "A:Status:0->1",
                "B:Status:0->1",
                "A:Status.Debuff:0->1",
                "B:Status.Debuff:0->1",
                "A:Status.Debuff.Poison:0->1",
                "B:Status.Debuff.Poison:0->1",
            ],
            log);

        // Second grant moves 1->2 (does NOT cross 0<->1 boundary)
        events.Clear();
        var g2 = tags.Grant(StatusDebuffPoison, src2);
        Assert.Equal(3, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal(1, e.OldCount);
            Assert.Equal(2, e.NewCount);
            Assert.False(e.WasAdded);
            Assert.False(e.WasRemoved);
            Assert.False(e.CrossedPresenceBoundary);
            Assert.Equal(src2, e.TriggerSource);
        });

        // Revoking first moves 2->1 (not boundary)
        events.Clear();
        Assert.True(tags.Revoke(g1.Handle).IsSuccess);
        Assert.Equal(3, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal(2, e.OldCount);
            Assert.Equal(1, e.NewCount);
            Assert.False(e.CrossedPresenceBoundary);
            Assert.Equal(src1, e.TriggerSource);
        });

        // Unsubscribe B (idempotent double dispose) and revoke last grant -> 1->0 (boundary)
        subB.Dispose();
        subB.Dispose();
        events.Clear();
        log.Clear();

        Assert.True(tags.Revoke(g2.Handle).IsSuccess);
        Assert.Equal(3, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal(1, e.OldCount);
            Assert.Equal(0, e.NewCount);
            Assert.False(e.WasAdded);
            Assert.True(e.WasRemoved);
            Assert.True(e.CrossedPresenceBoundary);
            Assert.Equal(src2, e.TriggerSource);
        });
        Assert.All(log, entry => Assert.StartsWith("A:", entry, StringComparison.Ordinal));
    }

    [Fact]
    public void FailedOrNoOpOperations_EmitZeroNoiseNotifications()
    {
        var tags = new GameplayTagSet();
        var emitted = new List<TagChangedEvent>();
        tags.TagChanged += emitted.Add;

        Assert.True(tags.Grant(GameplayTag.Invalid, new GrantSource("src.1")).IsFailure);
        Assert.True(tags.Grant(StatusDebuffPoison, default).IsFailure);
        Assert.True(tags.Revoke(GrantHandle.Invalid).IsFailure);
        Assert.True(tags.Revoke(new GrantHandle(42)).IsFailure);
        Assert.True(tags.RevokeBySource(default).IsFailure);
        Assert.True(tags.RevokeBySource(new GrantSource("unused.source")).IsSuccess);

        Assert.Empty(emitted);
    }

    [Fact]
    public void BeginBatch_ReflectsLiveReadsInsideScope_FoldsNetChangesAndSuppressesNetZero()
    {
        var tags = new GameplayTagSet();
        var emitted = new List<TagChangedEvent>();
        tags.TagChanged += emitted.Add;

        var srcA = new GrantSource("src.a", "Effect");
        var srcB = new GrantSource("src.b", "Effect");

        // Net-zero cancellation inside batch emits zero events.
        using (tags.BeginBatch())
        {
            var r = tags.Grant(StatusDebuffPoison, srcA);
            Assert.True(tags.HasTag(StatusDebuffPoison));
            Assert.Equal(1, tags.GetTagCount(StatusDebuff));
            Assert.Empty(emitted);

            Assert.True(tags.Revoke(r.Handle).IsSuccess);
            Assert.False(tags.HasTag(StatusDebuffPoison));
        }

        Assert.Empty(emitted);

        // Multi-mutation batch folds into 1 event per affected tag in deterministic order.
        var batch = tags.BeginBatch();
        tags.Grant(StatusDebuffPoison, srcA);
        tags.Grant(StatusDebuffPoison, srcB);
        tags.Grant(StatusDebuffBurn, srcA);
        Assert.Empty(emitted);
        Assert.Equal(3, tags.GetTagCount(StatusDebuff));

        batch.Dispose();
        batch.Dispose(); // Double-dispose must be idempotent.

        Assert.Equal(
            [
                new TagChangedEvent(Status, 0, 3, null),
                new TagChangedEvent(StatusDebuff, 0, 3, null),
                new TagChangedEvent(StatusDebuffBurn, 0, 1, srcA),
                new TagChangedEvent(StatusDebuffPoison, 0, 2, null),
            ],
            emitted);
    }

    [Fact]
    public void BeginBatch_NestedScopesAndCutsceneToBattleHandoff_AvoidParentFlicker()
    {
        var tags = new GameplayTagSet();
        var cutscene = new GrantSource("event.cutscene", "Story");
        var battle = new GrantSource("event.battle", "Combat");

        tags.Grant(InputBlockCutscene, cutscene);

        var emitted = new List<TagChangedEvent>();
        tags.TagChanged += emitted.Add;

        using (tags.BeginBatch())
        {
            tags.Grant(InputBlockBattle, battle);
            Assert.Equal(2, tags.GetTagCount(InputBlockExploration));

            using (tags.BeginBatch())
            {
                var revoked = tags.RevokeBySource(cutscene);
                Assert.True(revoked.IsSuccess);
                Assert.Equal(1, revoked.RevokedCount);
                Assert.Equal(1, tags.GetTagCount(InputBlockExploration));
            }

            // Inner batch exit must NOT flush before outer batch completes.
            Assert.Empty(emitted);
        }

        // Input / Input.Block / Input.Block.Exploration remained at count 1 -> zero flicker!
        Assert.Equal(
            [
                new TagChangedEvent(InputBlockBattle, 0, 1, battle),
                new TagChangedEvent(InputBlockCutscene, 1, 0, cutscene),
            ],
            emitted);
    }

    [Fact]
    public void ReentrantCallback_UpdatesStateImmediately_AndDrainsNotificationsInStrictFifoOrder()
    {
        var tags = new GameplayTagSet();
        var src1 = new GrantSource("trigger.initial");
        var src2 = new GrantSource("trigger.reaction");
        var tagA = new GameplayTag("Alpha");
        var tagB = new GameplayTag("Beta");

        var observations = new List<string>();
        bool? sawBetaImmediatelyInsideListener1 = null;

        tags.TagChanged += evt =>
        {
            observations.Add($"L1:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}");
            if (evt.Tag == tagA && evt.WasAdded)
            {
                tags.Grant(tagB, src2);
                sawBetaImmediatelyInsideListener1 = tags.HasTag(tagB);
            }
        };

        tags.TagChanged += evt =>
        {
            observations.Add($"L2:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}");
        };

        tags.Grant(tagA, src1);

        Assert.True(sawBetaImmediatelyInsideListener1);
        Assert.Equal(
            [
                "L1:Alpha:0->1",
                "L2:Alpha:0->1",
                "L1:Beta:0->1",
                "L2:Beta:0->1",
            ],
            observations);
    }

    [Fact]
    public void ReentrantCallbackWithNestedBatch_QueuesNetChangesInFifoOrder()
    {
        var tags = new GameplayTagSet();
        var src = new GrantSource("trigger.batch");
        var tagA = new GameplayTag("Alpha");
        var tagB = new GameplayTag("Beta");
        var tagC = new GameplayTag("Gamma");

        var log = new List<string>();

        tags.TagChanged += evt =>
        {
            log.Add($"L1:{evt.Tag.Value}");
            if (evt.Tag == tagA && evt.WasAdded)
            {
                using (tags.BeginBatch())
                {
                    var cancelled = tags.Grant(tagC, src);
                    tags.Revoke(cancelled.Handle);
                    tags.Grant(tagB, src);
                }
            }
        };

        tags.TagChanged += evt => log.Add($"L2:{evt.Tag.Value}");

        tags.Grant(tagA, src);

        Assert.Equal(["L1:Alpha", "L2:Alpha", "L1:Beta", "L2:Beta"], log);
    }

    [Fact]
    public void MutualTriggerLoop_ThrowsGasReentrancyLimitExceededAt64Rounds_AndLeavesContainerUsable()
    {
        var tags = new GameplayTagSet();
        var src = new GrantSource("loop.source");
        var triggerRounds = 0;

        Action<TagChangedEvent>? loopHandler = null;
        loopHandler = evt =>
        {
            if (evt.Tag == LoopA)
            {
                triggerRounds++;
                tags.Grant(LoopB, src);
            }
            else if (evt.Tag == LoopB)
            {
                triggerRounds++;
                tags.Grant(LoopA, src);
            }
        };

        tags.TagChanged += loopHandler;

        var ex = Assert.Throws<GasReentrancyLimitExceededException>(() => tags.Grant(LoopA, src));

        Assert.Equal(GasReentrancyLimitExceededException.DefaultMaxRounds, ex.MaxRounds);
        Assert.Equal(64, ex.MaxRounds);
        Assert.Contains("Loop.A", ex.InvolvedTargets);
        Assert.Contains("Loop.B", ex.InvolvedTargets);
        Assert.Contains("64", ex.Message, StringComparison.Ordinal);
        Assert.Equal(64, triggerRounds);

        // Detach runaway handler and verify pending queue was cleared and container remains healthy.
        tags.TagChanged -= loopHandler;
        var recoveryEvents = new List<TagChangedEvent>();
        tags.TagChanged += recoveryEvents.Add;

        var fresh = new GameplayTag("Recovered");
        var recoveryGrant = tags.Grant(fresh, new GrantSource("after.recovery"));
        Assert.True(recoveryGrant.IsSuccess);
        Assert.Single(recoveryEvents);
        Assert.Equal(fresh, recoveryEvents[0].Tag);
    }

    [Fact]
    public void ReentrancyLimitBoundary_AllowsExactly64Rounds_AndRejects65thRound()
    {
        var src = new GrantSource("chain.src");
        var chainTag = new GameplayTag("Chain");

        static void RunChain(int targetDispatches, GameplayTag tag, GrantSource source)
        {
            var tags = new GameplayTagSet();
            var seen = 0;
            tags.TagChanged += _ =>
            {
                seen++;
                if (seen < targetDispatches)
                {
                    tags.Grant(tag, source);
                }
            };

            tags.Grant(tag, source);
            Assert.Equal(targetDispatches, seen);
        }

        // 64 total dispatch rounds must succeed.
        RunChain(64, chainTag, src);

        // 65 total dispatch rounds must throw at the 64-round limit.
        var ex = Assert.Throws<GasReentrancyLimitExceededException>(() => RunChain(65, chainTag, src));
        Assert.Equal(64, ex.MaxRounds);
        Assert.Contains("Chain", ex.InvolvedTargets);
    }

    [Fact]
    public void LargeNonReentrantBatch_Exceeding64Tags_SucceedsInSingleRound()
    {
        var tags = new GameplayTagSet();
        var src = new GrantSource("bulk.source");
        var count = 0;
        tags.TagChanged += _ => count++;

        using (tags.BeginBatch())
        {
            for (var i = 0; i < 80; i++)
            {
                tags.Grant(new GameplayTag($"Bulk_{i:D2}"), src);
            }
        }

        Assert.Equal(80, count);
    }

    [Fact]
    public void Constructor_WithNonPositiveMaxReentrancyRounds_ThrowsArgumentOutOfRangeException()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new GameplayTagSet(0));
        Assert.Equal("maxReentrancyRounds", ex.ParamName);
    }

    [Fact]
    public void RepeatedExecution_ProducesIdenticalNotificationStreamDeterministically()
    {
        static TagChangedEvent[] RunScenario()
        {
            var tags = new GameplayTagSet();
            var events = new List<TagChangedEvent>();
            var srcA = new GrantSource("src.a", "CatA");
            var srcB = new GrantSource("src.b", "CatB");

            tags.TagChanged += events.Add;

            var g1 = tags.Grant(StatusDebuffPoison, srcA);
            using (tags.BeginBatch())
            {
                tags.Grant(StatusDebuffBurn, srcB);
                tags.Grant(StatusDebuffPoison, srcB);
                tags.Revoke(g1.Handle);
            }

            tags.RevokeBySource(srcB);
            return events.ToArray();
        }

        var first = RunScenario();
        var second = RunScenario();

        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void UnsubscribingSiblingDuringCallback_DoesNotCorruptInFlightDispatch_AndTakesEffectOnNextEvent()
    {
        var tags = new GameplayTagSet();
        var tagA = new GameplayTag("Alpha");
        var tagB = new GameplayTag("Beta");
        var src = new GrantSource("sub.mutation");
        var log = new List<string>();

        IDisposable? sub2 = null;
        tags.TagChanged += evt =>
        {
            log.Add($"L1:{evt.Tag.Value}");
            if (evt.Tag == tagA)
            {
                sub2?.Dispose();
                tags.Grant(tagB, src);
            }
        };

        sub2 = tags.Subscribe(evt => log.Add($"L2:{evt.Tag.Value}"));

        tags.Grant(tagA, src);

        Assert.Equal(["L1:Alpha", "L2:Alpha", "L1:Beta"], log);
    }

    [Fact]
    public void ExceptionThrownBySubscriber_ClearsPendingQueueAndKeepsTagSetUsable()
    {
        var tags = new GameplayTagSet();
        var tagA = new GameplayTag("Alpha");
        var tagB = new GameplayTag("Beta");
        var src = new GrantSource("fault.src");

        Action<TagChangedEvent> failingHandler = evt =>
        {
            if (evt.Tag == tagA)
            {
                tags.Grant(tagB, src);
                throw new InvalidOperationException("Simulated listener failure.");
            }
        };

        tags.TagChanged += failingHandler;

        Assert.Throws<InvalidOperationException>(() => tags.Grant(tagA, src));

        // State updates before throw remain coherent; pending queue was cleared and dispatcher reset.
        Assert.True(tags.HasTag(tagA));
        Assert.True(tags.HasTag(tagB));

        tags.TagChanged -= failingHandler;
        var subsequent = new List<TagChangedEvent>();
        tags.TagChanged += subsequent.Add;

        var tagC = new GameplayTag("Gamma");
        tags.Grant(tagC, src);
        Assert.Single(subsequent);
        Assert.Equal(tagC, subsequent[0].Tag);
    }
}