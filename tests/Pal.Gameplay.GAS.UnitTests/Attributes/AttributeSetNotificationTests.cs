using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AttributeSetNotificationTests
{
    private static AttributeSetDefinition CreateStandardCombatSchema() => new(
    [
        new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
        new AttributeDefinition("Attack", defaultBaseValue: 30.0, minValue: 0.0),
        new AttributeDefinition("Defense", defaultBaseValue: 20.0, minValue: 0.0),
    ]);

    [Fact]
    public void ImmediateMutations_EmitAccurateAttributeChangedEvents_InDeterministicSubscriptionOrder()
    {
        var set = new AttributeSet(CreateStandardCombatSchema());
        var events = new List<AttributeChangedEvent>();
        var log = new List<string>();

        set.AttributeChanged += evt =>
        {
            events.Add(evt);
            log.Add($"A:{evt.AttributeId}:{evt.OldBaseValue}->{evt.NewBaseValue}|{evt.OldCurrentValue}->{evt.NewCurrentValue}");
        };
        using var subB = set.Subscribe(evt =>
            log.Add($"B:{evt.AttributeId}:{evt.OldBaseValue}->{evt.NewBaseValue}|{evt.OldCurrentValue}->{evt.NewCurrentValue}"));

        var sword = new GrantSource("equip.sun_blade", "Equipment");
        var levelUp = new GrantSource("progression.level_2", "Progression");

        // 1. SetBaseValue without explicit source
        Assert.True(set.SetBaseValue("attack", 40.0).IsSuccess);
        Assert.Single(events);
        Assert.Equal(
            new AttributeChangedEvent("Attack", 30.0, 40.0, 30.0, 40.0, null, AttributeChangeReason.BaseValueChanged),
            events[0]);
        Assert.True(events[0].BaseValueChanged);
        Assert.True(events[0].CurrentValueChanged);
        Assert.Equal(
            [
                "A:Attack:30->40|30->40",
                "B:Attack:30->40|30->40",
            ],
            log);

        // 2. SetBaseValue with explicit provenance source
        events.Clear();
        Assert.True(set.SetBaseValue("Attack", 45.0, levelUp).IsSuccess);
        Assert.Single(events);
        Assert.Equal(
            new AttributeChangedEvent("Attack", 40.0, 45.0, 40.0, 45.0, levelUp, AttributeChangeReason.BaseValueChanged),
            events[0]);

        // 3. AddModifier
        events.Clear();
        var grant = set.AddModifier("Attack", AttributeModifierOp.Add, 15.0, sword);
        Assert.True(grant.IsSuccess);
        Assert.Single(events);
        Assert.Equal(
            new AttributeChangedEvent("Attack", 45.0, 45.0, 45.0, 60.0, sword, AttributeChangeReason.ModifierAdded),
            events[0]);
        Assert.False(events[0].BaseValueChanged);
        Assert.True(events[0].CurrentValueChanged);

        // 4. Unsubscribe B (including idempotent double dispose) and RevokeModifier
        subB.Dispose();
        subB.Dispose();
        events.Clear();
        log.Clear();

        Assert.True(set.RevokeModifier(grant.Handle).IsSuccess);
        Assert.Single(events);
        Assert.Equal(
            new AttributeChangedEvent("Attack", 45.0, 45.0, 60.0, 45.0, sword, AttributeChangeReason.ModifierRevoked),
            events[0]);
        Assert.Equal(["A:Attack:45->45|60->45"], log);
    }

    [Fact]
    public void ZeroNoiseSuppression_SuppressesNoOpZeroOverrideMaskedFailedAndRolledBackMutations()
    {
        var faultyPolicy = new FaultyNonFiniteClampPolicy();
        var set = new AttributeSet(CreateStandardCombatSchema(), clampPolicy: faultyPolicy);
        var events = new List<AttributeChangedEvent>();
        set.AttributeChanged += events.Add;

        var srcA = new GrantSource("buff.zero", "Buff");
        var srcOverride = new GrantSource("debuff.freeze", "Debuff");
        var srcLow = new GrantSource("buff.minor", "Buff");

        // +0 Add and *0 Multiply modifiers produce zero notifications
        var zeroAdd = set.AddModifier("Attack", AttributeModifierOp.Add, 0.0, srcA);
        var zeroMul = set.AddModifier("Attack", AttributeModifierOp.Multiply, 0.0, srcA);
        Assert.True(zeroAdd.IsSuccess && zeroMul.IsSuccess);
        Assert.Empty(events);

        // Revoking +0 / *0 modifiers produces zero notifications
        Assert.True(set.RevokeModifier(zeroAdd.Handle).IsSuccess);
        Assert.True(set.RevokeModifier(zeroMul.Handle).IsSuccess);
        Assert.Empty(events);

        // Setting BaseValue to identical value or clamped-unchanged value produces zero notifications
        Assert.True(set.SetBaseValue("Attack", 30.0).IsSuccess);
        Assert.True(set.SetBaseValue("HP", 150.0).IsSuccess); // HP already 100 and MaxHP is 100 with ClampBaseValue=true
        Assert.Empty(events);

        // Override matching current value produces zero notifications
        var sameOverride = set.AddModifier("Attack", AttributeModifierOp.Override, 30.0, srcOverride, priority: 10);
        Assert.True(sameOverride.IsSuccess);
        Assert.Empty(events);

        // Mutations masked by higher-priority Override produce zero notifications when neither BaseValue nor CurrentValue changes
        var maskedAdd = set.AddModifier("Attack", AttributeModifierOp.Add, 50.0, srcLow);
        var maskedMul = set.AddModifier("Attack", AttributeModifierOp.Multiply, 1.0, srcLow);
        var maskedLowerOverride = set.AddModifier("Attack", AttributeModifierOp.Override, 999.0, srcLow, priority: 5);
        Assert.True(maskedAdd.IsSuccess && maskedMul.IsSuccess && maskedLowerOverride.IsSuccess);
        Assert.Empty(events);

        // Revoking masked modifiers produces zero notifications
        Assert.True(set.RevokeModifier(maskedAdd.Handle).IsSuccess);
        Assert.True(set.RevokeModifier(maskedMul.Handle).IsSuccess);
        Assert.True(set.RevokeModifier(maskedLowerOverride.Handle).IsSuccess);
        Assert.Empty(events);

        // Modifying BaseValue while Override is active DOES emit when BaseValue changes (even though CurrentValue stays masked)
        Assert.True(set.SetBaseValue("Attack", 55.0).IsSuccess);
        Assert.Single(events);
        Assert.Equal(
            new AttributeChangedEvent("Attack", 30.0, 55.0, 30.0, 30.0, null, AttributeChangeReason.BaseValueChanged),
            events[0]);
        Assert.True(events[0].BaseValueChanged);
        Assert.False(events[0].CurrentValueChanged);
        events.Clear();

        // Failed / invalid operations produce zero notifications
        Assert.True(set.SetBaseValue("NonExistent", 10.0).IsFailure);
        Assert.True(set.SetBaseValue("Attack", double.NaN).IsFailure);
        Assert.True(set.SetBaseValue("Attack", 60.0, default).IsFailure);
        Assert.True(set.AddModifier("Unknown", AttributeModifierOp.Add, 5.0, srcA).IsFailure);
        Assert.True(set.AddModifier("Attack", AttributeModifierOp.Add, double.PositiveInfinity, srcA).IsFailure);
        Assert.True(set.AddModifier("Attack", AttributeModifierOp.Add, 5.0, default).IsFailure);
        Assert.True(set.RevokeModifier(GrantHandle.Invalid).IsFailure);
        Assert.True(set.RevokeModifier(new GrantHandle(999)).IsFailure);
        Assert.True(set.RevokeBySource(default).IsFailure);
        Assert.True(set.RevokeBySource(new GrantSource("missing.source")).IsSuccess);
        Assert.Empty(events);

        // Faulty clamp policy throwing rolls back state and produces zero notifications
        faultyPolicy.ReturnNaN = true;
        Assert.Throws<InvalidOperationException>(() => set.SetBaseValue("Defense", 99.0));
        Assert.Throws<InvalidOperationException>(() => set.AddModifier("Defense", AttributeModifierOp.Add, 10.0, srcA));
        Assert.Empty(events);
        Assert.Equal(20.0, set.GetBaseValue("Defense").Value);
        Assert.Equal(20.0, set.GetCurrentValue("Defense").Value);
    }

    [Fact]
    public void DynamicUpperBoundCascade_EmitsTopologicalAccurateNonDuplicateNotificationsWithCoherentState()
    {
        // Intentionally declare downstream attributes BEFORE upstream MaxHP to verify topological emission order
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("OverShield", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "HP", clampBaseValue: false),
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        ]);

        var set = new AttributeSet(definition);
        var armor = new GrantSource("equip.titan_mail", "Equipment");
        var events = new List<AttributeChangedEvent>();
        double observedHpDuringMaxHpEvent = -1.0;

        set.AttributeChanged += evt =>
        {
            events.Add(evt);
            if (evt.AttributeId == "MaxHP")
            {
                observedHpDuringMaxHpEvent = set.GetCurrentValue("HP").Value;
            }
        };

        // Boost MaxHP with two modifiers from the same armor source, then raise HP to 150
        var h1 = set.AddModifier("MaxHP", AttributeModifierOp.Add, 30.0, armor);
        var h2 = set.AddModifier("MaxHP", AttributeModifierOp.Add, 20.0, armor);
        Assert.True(h1.IsSuccess && h2.IsSuccess);
        Assert.True(set.SetBaseValue("HP", 150.0).IsSuccess);
        Assert.Equal(150.0, set.GetCurrentValue("MaxHP").Value);
        Assert.Equal(150.0, set.GetCurrentValue("HP").Value);
        Assert.Equal(100.0, set.GetCurrentValue("OverShield").Value);

        // RevokeBySource removes both armor modifiers atomically -> MaxHP 150->100, HP 150->100 (OverShield stays 100 -> 0 event)
        events.Clear();
        observedHpDuringMaxHpEvent = -1.0;
        var revoke = set.RevokeBySource(armor);
        Assert.True(revoke.IsSuccess);
        Assert.Equal(2, revoke.RevokedCount);

        // Listener for MaxHP already observes HP clamped to 100 (no transient invariant violation)
        Assert.Equal(100.0, observedHpDuringMaxHpEvent);

        Assert.Equal(
            [
                new AttributeChangedEvent("MaxHP", 100.0, 100.0, 150.0, 100.0, armor, AttributeChangeReason.SourceRevoked),
                new AttributeChangedEvent("HP", 150.0, 100.0, 150.0, 100.0, armor, AttributeChangeReason.DynamicBoundChanged),
            ],
            events);

        // Dropping MaxHP below OverShield cascades across 2 hops: MaxHP -> HP -> OverShield
        events.Clear();
        Assert.True(set.SetBaseValue("MaxHP", 60.0).IsSuccess);
        Assert.Equal(
            [
                new AttributeChangedEvent("MaxHP", 100.0, 60.0, 100.0, 60.0, null, AttributeChangeReason.BaseValueChanged),
                new AttributeChangedEvent("HP", 100.0, 60.0, 100.0, 60.0, null, AttributeChangeReason.DynamicBoundChanged),
                new AttributeChangedEvent("OverShield", 100.0, 100.0, 100.0, 60.0, null, AttributeChangeReason.DynamicBoundChanged),
            ],
            events);

        // Raising MaxHP back up does NOT emit spurious events for HP (clamped base stays 60) or OverShield (capped by HP=60)
        events.Clear();
        Assert.True(set.SetBaseValue("MaxHP", 120.0).IsSuccess);
        Assert.Single(events);
        Assert.Equal(
            new AttributeChangedEvent("MaxHP", 60.0, 120.0, 60.0, 120.0, null, AttributeChangeReason.BaseValueChanged),
            events[0]);
    }

    [Fact]
    public void DynamicUpperBoundDrop_WhenDownstreamCurrentValueMaskedByLowerOverride_StillNotifiesClampedBaseValue()
    {
        var set = new AttributeSet(CreateStandardCombatSchema());
        var lockSrc = new GrantSource("debuff.hp_lock", "Debuff");
        var curseSrc = new GrantSource("debuff.max_hp_curse", "Debuff");

        Assert.True(set.AddModifier("HP", AttributeModifierOp.Override, 50.0, lockSrc).IsSuccess);

        var events = new List<AttributeChangedEvent>();
        set.AttributeChanged += events.Add;

        // Dropping MaxHP from 100 to 80 clamps HP.BaseValue 100->80 while HP.CurrentValue stays overridden at 50
        Assert.True(set.AddModifier("MaxHP", AttributeModifierOp.Add, -20.0, curseSrc).IsSuccess);
        Assert.Equal(
            [
                new AttributeChangedEvent("MaxHP", 100.0, 100.0, 100.0, 80.0, curseSrc, AttributeChangeReason.ModifierAdded),
                new AttributeChangedEvent("HP", 100.0, 80.0, 50.0, 50.0, curseSrc, AttributeChangeReason.DynamicBoundChanged),
            ],
            events);
        Assert.True(events[1].BaseValueChanged);
        Assert.False(events[1].CurrentValueChanged);
    }

    [Fact]
    public void BeginBatch_FoldsEquipmentSwapIntoDeclarationOrderNetEvents_AndSuppressesCancelledChanges()
    {
        // Declaration order: Defense -> HP -> MaxHP -> Attack
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Defense", defaultBaseValue: 20.0, minValue: 0.0),
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("Attack", defaultBaseValue: 30.0, minValue: 0.0),
        ]);

        var set = new AttributeSet(definition);
        var oldGear = new GrantSource("equip.iron_set", "Equipment");
        var newGear = new GrantSource("equip.jade_set", "Equipment");
        var events = new List<AttributeChangedEvent>();

        // Equip oldGear: +50 MaxHP, +15 Defense, +10 Attack; raise HP to 140
        Assert.True(set.AddModifier("MaxHP", AttributeModifierOp.Add, 50.0, oldGear).IsSuccess);
        Assert.True(set.AddModifier("Defense", AttributeModifierOp.Add, 15.0, oldGear).IsSuccess);
        Assert.True(set.AddModifier("Attack", AttributeModifierOp.Add, 10.0, oldGear).IsSuccess);
        Assert.True(set.SetBaseValue("HP", 140.0).IsSuccess);

        set.AttributeChanged += events.Add;

        // Swap oldGear -> newGear (+20 MaxHP, +15 Defense [net zero!], +25 Attack) inside a batch
        using (set.BeginBatch())
        {
            // Mutate in reverse declaration order to verify output still uses AttributeSetDefinition declaration order
            Assert.True(set.RevokeBySource(oldGear).IsSuccess);

            // Reads inside batch immediately reflect latest recalculated and clamped state
            Assert.Equal(100.0, set.GetCurrentValue("MaxHP").Value);
            Assert.Equal(100.0, set.GetCurrentValue("HP").Value); // clamped immediately when oldGear removed
            Assert.Equal(20.0, set.GetCurrentValue("Defense").Value);
            Assert.Equal(30.0, set.GetCurrentValue("Attack").Value);
            Assert.Empty(events);

            Assert.True(set.AddModifier("Attack", AttributeModifierOp.Add, 25.0, newGear).IsSuccess);
            Assert.True(set.AddModifier("MaxHP", AttributeModifierOp.Add, 20.0, newGear).IsSuccess);
            Assert.True(set.AddModifier("Defense", AttributeModifierOp.Add, 15.0, newGear).IsSuccess);

            // Reads inside batch reflect newGear immediately
            Assert.Equal(120.0, set.GetCurrentValue("MaxHP").Value);
            Assert.Equal(100.0, set.GetCurrentValue("HP").Value);
            Assert.Equal(35.0, set.GetCurrentValue("Defense").Value);
            Assert.Equal(55.0, set.GetCurrentValue("Attack").Value);
            Assert.Empty(events);
        }

        // Emitted strictly in AttributeSetDefinition declaration order: HP, MaxHP, Attack (Defense cancelled back to 35 -> suppressed)
        Assert.Equal(
            [
                new AttributeChangedEvent("HP", 140.0, 100.0, 140.0, 100.0, oldGear, AttributeChangeReason.BatchCommitted),
                new AttributeChangedEvent("MaxHP", 100.0, 100.0, 150.0, 120.0, null, AttributeChangeReason.BatchCommitted),
                new AttributeChangedEvent("Attack", 30.0, 30.0, 40.0, 55.0, null, AttributeChangeReason.BatchCommitted),
            ],
            events);
    }

    [Fact]
    public void BeginBatch_SupportsNestingIdempotentDisposeSingleSourceAttributionAndZeroNetCancellation()
    {
        var set = new AttributeSet(CreateStandardCombatSchema());
        var buff = new GrantSource("buff.focus", "Buff");
        var events = new List<AttributeChangedEvent>();
        set.AttributeChanged += events.Add;

        // Nested scopes with double-dispose on inner scope and single-source attribution
        var outer = set.BeginBatch();
        var inner = set.BeginBatch();

        var h1 = set.AddModifier("Attack", AttributeModifierOp.Add, 10.0, buff);
        var h2 = set.AddModifier("Attack", AttributeModifierOp.Add, 5.0, buff);
        var h3 = set.AddModifier("Defense", AttributeModifierOp.Add, 8.0, buff);
        Assert.True(h1.IsSuccess && h2.IsSuccess && h3.IsSuccess);

        // Disposing inner scope (even twice) must NOT emit events or close outer scope
        inner.Dispose();
        inner.Dispose();
        Assert.Empty(events);

        // Cancel Defense back to initial value before outer closes
        Assert.True(set.RevokeModifier(h3.Handle).IsSuccess);
        Assert.Empty(events);

        outer.Dispose();
        outer.Dispose(); // idempotent double dispose

        // Only Attack changed; both mutations came from 'buff', so TriggerSource is preserved as 'buff'
        Assert.Single(events);
        Assert.Equal(
            new AttributeChangedEvent("Attack", 30.0, 30.0, 30.0, 45.0, buff, AttributeChangeReason.BatchCommitted),
            events[0]);

        // Net-zero cancellation batch produces zero notifications
        events.Clear();
        using (set.BeginBatch())
        {
            var temp = set.AddModifier("Defense", AttributeModifierOp.Add, 50.0, buff);
            Assert.Equal(70.0, set.GetCurrentValue("Defense").Value);
            Assert.True(set.RevokeModifier(temp.Handle).IsSuccess);
            Assert.Equal(20.0, set.GetCurrentValue("Defense").Value);
        }

        Assert.Empty(events);
    }

    [Fact]
    public void BeginBatch_DynamicUpperBoundCascade_AndFaultyClampPolicyRollbackStayCoherent()
    {
        var faultyPolicy = new FaultyNonFiniteClampPolicy();
        var set = new AttributeSet(CreateStandardCombatSchema(), clampPolicy: faultyPolicy);
        var armor = new GrantSource("equip.plate", "Equipment");
        var events = new List<AttributeChangedEvent>();
        set.AttributeChanged += events.Add;

        using (set.BeginBatch())
        {
            // Faulty clamp policy inside batch rolls back cleanly and does not pollute snapshots
            faultyPolicy.ReturnNaN = true;
            Assert.Throws<InvalidOperationException>(() => set.SetBaseValue("Attack", 99.0));
            faultyPolicy.ReturnNaN = false;

            // Drop MaxHP twice inside batch: 100 -> 80 -> 60 (clamping HP 100 -> 80 -> 60)
            Assert.True(set.AddModifier("MaxHP", AttributeModifierOp.Add, -20.0, armor).IsSuccess);
            Assert.Equal(80.0, set.GetCurrentValue("HP").Value);
            Assert.True(set.AddModifier("MaxHP", AttributeModifierOp.Add, -20.0, armor).IsSuccess);
            Assert.Equal(60.0, set.GetCurrentValue("HP").Value);
        }

        // Declaration order: MaxHP then HP, each emitted once with pre-batch -> post-batch values; Attack untouched
        Assert.Equal(
            [
                new AttributeChangedEvent("MaxHP", 100.0, 100.0, 100.0, 60.0, armor, AttributeChangeReason.BatchCommitted),
                new AttributeChangedEvent("HP", 100.0, 60.0, 100.0, 60.0, armor, AttributeChangeReason.BatchCommitted),
            ],
            events);

        // Transient MaxHP drop inside batch that later returns to original value:
        // MaxHP nets to 0 change (suppressed), while HP was permanently clamped so HP still emits accurately.
        events.Clear();
        using (set.BeginBatch())
        {
            var tempDrop = set.AddModifier("MaxHP", AttributeModifierOp.Add, -30.0, armor);
            Assert.True(tempDrop.IsSuccess);
            Assert.Equal(30.0, set.GetCurrentValue("MaxHP").Value);
            Assert.Equal(30.0, set.GetCurrentValue("HP").Value);
            Assert.True(set.RevokeModifier(tempDrop.Handle).IsSuccess);
            Assert.Equal(60.0, set.GetCurrentValue("MaxHP").Value);
            Assert.Equal(30.0, set.GetCurrentValue("HP").Value);
        }

        Assert.Single(events);
        Assert.Equal(
            new AttributeChangedEvent("HP", 60.0, 30.0, 60.0, 30.0, armor, AttributeChangeReason.BatchCommitted),
            events[0]);
    }

    [Fact]
    public void ReentrantCallbackMutations_DrainInDeterministicFifoOrder_WithoutCausalInversionAcrossSiblings()
    {
        var set = new AttributeSet(CreateStandardCombatSchema());
        var buff = new GrantSource("passive.berserk", "Passive");
        var log = new List<string>();
        double defenseSeenImmediatelyAfterWrite = -1.0;

        // Listener 1 reacts to Attack change by mutating Defense via modifier and opening a re-entrant batch on MaxHP
        set.AttributeChanged += evt =>
        {
            log.Add($"L1:{evt.AttributeId}:{evt.OldCurrentValue}->{evt.NewCurrentValue}");
            if (evt.AttributeId == "Attack")
            {
                Assert.True(set.AddModifier("Defense", AttributeModifierOp.Add, -5.0, buff).IsSuccess);
                defenseSeenImmediatelyAfterWrite = set.GetCurrentValue("Defense").Value;

                using (set.BeginBatch())
                {
                    Assert.True(set.AddModifier("MaxHP", AttributeModifierOp.Add, 20.0, buff).IsSuccess);
                    Assert.True(set.AddModifier("MaxHP", AttributeModifierOp.Add, 10.0, buff).IsSuccess);
                }
            }
        };

        // Listener 2 must observe Attack BEFORE Defense and MaxHP (no causal inversion)
        set.AttributeChanged += evt =>
            log.Add($"L2:{evt.AttributeId}:{evt.OldCurrentValue}->{evt.NewCurrentValue}");

        Assert.True(set.SetBaseValue("Attack", 50.0).IsSuccess);

        // State updated immediately inside callback
        Assert.Equal(15.0, defenseSeenImmediatelyAfterWrite);
        Assert.Equal(130.0, set.GetCurrentValue("MaxHP").Value);

        Assert.Equal(
            [
                "L1:Attack:30->50",
                "L2:Attack:30->50",
                "L1:Defense:20->15",
                "L2:Defense:20->15",
                "L1:MaxHP:100->130",
                "L2:MaxHP:100->130",
            ],
            log);
    }

    [Fact]
    public void MutatingSubscriptionsDuringCallback_DoesNotCorruptInFlightDispatch_AndTakesEffectOnNextEvent()
    {
        var set = new AttributeSet(CreateStandardCombatSchema());
        var log = new List<string>();

        IDisposable? sub2 = null;
        IDisposable? sub3 = null;

        set.AttributeChanged += evt =>
        {
            log.Add($"L1:{evt.AttributeId}");
            if (evt.AttributeId == "Attack")
            {
                sub2?.Dispose();
                sub3 = set.Subscribe(e => log.Add($"L3:{e.AttributeId}"));
                Assert.True(set.SetBaseValue("Defense", 25.0).IsSuccess);
            }
        };

        sub2 = set.Subscribe(evt => log.Add($"L2:{evt.AttributeId}"));

        Assert.True(set.SetBaseValue("Attack", 40.0).IsSuccess);
        sub3?.Dispose();

        // L2 finishes receiving in-flight Attack; L3 does not receive in-flight Attack;
        // on queued Defense event, L2 is gone and L3 receives it.
        Assert.Equal(["L1:Attack", "L2:Attack", "L1:Defense", "L3:Defense"], log);
    }

    [Fact]
    public void MutualTriggerLoop_AbortsDeterministicallyAt64Rounds_ClearsQueue_AndKeepsAttributeSetReadableAndUsable()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Alpha", defaultBaseValue: 0.0),
            new AttributeDefinition("Beta", defaultBaseValue: 0.0),
            new AttributeDefinition("Gamma", defaultBaseValue: 0.0),
        ]);

        var set = new AttributeSet(definition);
        var src = new GrantSource("loop.reflect", "Effect");

        Action<AttributeChangedEvent> loopHandler = evt =>
        {
            if (evt.AttributeId == "Alpha")
            {
                set.AddModifier("Beta", AttributeModifierOp.Add, 1.0, src);
            }
            else if (evt.AttributeId == "Beta")
            {
                set.AddModifier("Alpha", AttributeModifierOp.Add, 1.0, src);
            }
        };

        set.AttributeChanged += loopHandler;

        var ex = Assert.Throws<GasReentrancyLimitExceededException>(() =>
            set.AddModifier("Alpha", AttributeModifierOp.Add, 1.0, src));

        Assert.Equal(GasReentrancyLimitExceededException.DefaultMaxRounds, ex.MaxRounds);
        Assert.Equal(64, ex.MaxRounds);
        Assert.Contains("Alpha", ex.InvolvedTargets);
        Assert.Contains("Beta", ex.InvolvedTargets);

        // Instance remains deterministic and readable after abort
        var alphaAfter = set.GetCurrentValue("Alpha");
        var betaAfter = set.GetCurrentValue("Beta");
        Assert.True(alphaAfter.IsSuccess && betaAfter.IsSuccess);
        Assert.Equal(33.0, alphaAfter.Value); // 1 initial + 32 loop reactions from Beta
        Assert.Equal(32.0, betaAfter.Value);  // 32 loop reactions from Alpha

        // Detach looping handler and verify pending queue was cleared and subsequent notifications work normally
        set.AttributeChanged -= loopHandler;
        var subsequent = new List<AttributeChangedEvent>();
        set.AttributeChanged += subsequent.Add;

        Assert.True(set.SetBaseValue("Gamma", 7.0).IsSuccess);
        Assert.Single(subsequent);
        Assert.Equal("Gamma", subsequent[0].AttributeId);
        Assert.Equal(7.0, subsequent[0].NewCurrentValue);
    }

    [Fact]
    public void ReentrancyLimit_AllowsExact64DispatchRounds_AndThrowsOn65th()
    {
        static void RunChain(int targetDispatches)
        {
            var def = new AttributeSetDefinition([new AttributeDefinition("Chain", defaultBaseValue: 0.0)]);
            var set = new AttributeSet(def);
            var seen = 0;

            set.AttributeChanged += _ =>
            {
                seen++;
                if (seen < targetDispatches)
                {
                    set.SetBaseValue("Chain", seen + 1);
                }
            };

            set.SetBaseValue("Chain", 1.0);
            Assert.Equal(targetDispatches, seen);
        }

        // Exactly 64 rounds must succeed
        RunChain(64);

        // 65 rounds must throw at the 64-round limit
        var ex = Assert.Throws<GasReentrancyLimitExceededException>(() => RunChain(65));
        Assert.Equal(64, ex.MaxRounds);
        Assert.Contains("Chain", ex.InvolvedTargets);
    }

    [Fact]
    public void LargeNonReentrantBatch_Exceeding64Attributes_SucceedsInSingleWave()
    {
        var definitions = Enumerable.Range(0, 80)
            .Select(i => new AttributeDefinition($"Attr_{i:D2}", defaultBaseValue: 0.0))
            .ToArray();

        var set = new AttributeSet(new AttributeSetDefinition(definitions));
        var emitted = new List<string>();
        set.AttributeChanged += evt => emitted.Add(evt.AttributeId);

        using (set.BeginBatch())
        {
            for (var i = 79; i >= 0; i--)
            {
                Assert.True(set.SetBaseValue($"Attr_{i:D2}", i + 1).IsSuccess);
            }
        }

        Assert.Equal(80, emitted.Count);
        Assert.Equal(definitions.Select(d => d.AttributeId).ToArray(), emitted);
    }

    [Fact]
    public void ExceptionThrownBySubscriber_ClearsPendingQueueAndKeepsAttributeSetUsable()
    {
        var set = new AttributeSet(CreateStandardCombatSchema());

        Action<AttributeChangedEvent> failingHandler = evt =>
        {
            if (evt.AttributeId == "Attack")
            {
                set.SetBaseValue("Defense", 99.0);
                throw new InvalidOperationException("Simulated listener failure.");
            }
        };

        set.AttributeChanged += failingHandler;

        Assert.Throws<InvalidOperationException>(() => set.SetBaseValue("Attack", 50.0));

        // State committed before throw remains coherent; pending Defense event was cleared and dispatcher reset
        Assert.Equal(50.0, set.GetCurrentValue("Attack").Value);
        Assert.Equal(99.0, set.GetCurrentValue("Defense").Value);

        set.AttributeChanged -= failingHandler;
        var subsequent = new List<AttributeChangedEvent>();
        set.AttributeChanged += subsequent.Add;

        Assert.True(set.SetBaseValue("MaxHP", 120.0).IsSuccess);
        Assert.Single(subsequent);
        Assert.Equal("MaxHP", subsequent[0].AttributeId);
    }

    [Fact]
    public void Constructor_ValidatesNullDefinitionAndNonPositiveMaxReentrancyRounds()
    {
        var nullEx = Assert.Throws<ArgumentNullException>(() => new AttributeSet(null!, maxReentrancyRounds: 0));
        Assert.Equal("definition", nullEx.ParamName);

        var rangeEx = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AttributeSet(CreateStandardCombatSchema(), maxReentrancyRounds: 0));
        Assert.Equal("maxReentrancyRounds", rangeEx.ParamName);
    }

    [Fact]
    public void RepeatedExecution_ProducesIdenticalNotificationStreamDeterministically()
    {
        static AttributeChangedEvent[] RunScenario()
        {
            var set = new AttributeSet(CreateStandardCombatSchema());
            var events = new List<AttributeChangedEvent>();
            var srcArmor = new GrantSource("equip.armor", "Equipment");
            var srcWeapon = new GrantSource("equip.weapon", "Equipment");
            var srcBuff = new GrantSource("buff.aura", "Buff");

            set.AttributeChanged += evt =>
            {
                events.Add(evt);
                if (evt.AttributeId == "Attack" && evt.Reason == AttributeChangeReason.BaseValueChanged)
                {
                    set.AddModifier("Defense", AttributeModifierOp.Add, 3.0, srcBuff);
                }
            };

            set.SetBaseValue("Attack", 35.0);
            set.AddModifier("MaxHP", AttributeModifierOp.Add, 40.0, srcArmor);
            set.SetBaseValue("HP", 130.0);

            using (set.BeginBatch())
            {
                set.RevokeBySource(srcArmor);
                set.AddModifier("Attack", AttributeModifierOp.Multiply, 0.25, srcWeapon);
                set.AddModifier("Defense", AttributeModifierOp.Add, 10.0, srcWeapon);
            }

            set.RevokeBySource(srcWeapon);
            return events.ToArray();
        }

        var first = RunScenario();
        var second = RunScenario();

        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    private sealed class FaultyNonFiniteClampPolicy : IAttributeClampPolicy
    {
        public bool ReturnNaN { get; set; }

        public double Clamp(in AttributeClampContext context)
            => ReturnNaN ? double.NaN : context.ClampedValue;
    }
}