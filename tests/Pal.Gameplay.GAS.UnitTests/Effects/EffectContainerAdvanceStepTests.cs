using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class EffectContainerAdvanceStepTests
{
    private static readonly GameplayTag StatePoisoned = GameplayTag.Parse("State.Debuff.Poisoned");
    private static readonly GameplayTag StateRegen = GameplayTag.Parse("State.Buff.Regen");
    private static readonly GameplayTag StateHaste = GameplayTag.Parse("State.Buff.Haste");
    private static readonly GameplayTag StateImmuneDebuff = GameplayTag.Parse("State.Immune.Debuff");
    private static readonly GameplayTag EffectDebuff = GameplayTag.Parse("Effect.Debuff");
    private static readonly GameplayTag EffectDebuffPoison = GameplayTag.Parse("Effect.Debuff.Poison");

    private static AttributeSetDefinition CreateStandardAttributes()
        => new([
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 80.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("ATK", defaultBaseValue: 20.0, minValue: 0.0),
            new AttributeDefinition("DEF", defaultBaseValue: 10.0, minValue: 0.0),
        ]);

    [Fact]
    public void AdvanceStep_ZeroIsSafeNoOp_AndNegativeRejectsWithInvalidStepCountAndZeroSideEffects()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));
        tags.Subscribe(e => tagEvents.Add(e));

        var poison = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-4.0))],
            grantedTags: [StatePoisoned],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-10.0))]));

        var registry = new GasDefinitionRegistry([poison]);
        var effects = new EffectContainer(tags, attrs, registry);
        var apply = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.Spider"));
        attrEvents.Clear();
        tagEvents.Clear();

        var zeroRes = effects.AdvanceStep(0);
        Assert.True(zeroRes.IsSuccess);
        Assert.Equal(0, zeroRes.StepsAdvanced);
        Assert.Equal(0, zeroRes.PeriodicExecutionCount);
        Assert.Equal(0, zeroRes.ExpiredCount);
        Assert.Empty(zeroRes.ExpiredEffects);
        Assert.True(effects.TryGetEffect(apply.Handle, out var afterZero));
        Assert.Equal(3, afterZero.RemainingSteps);
        Assert.Equal(0, afterZero.PeriodElapsedSteps);
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);

        var negRes = effects.AdvanceStep(-1);
        Assert.True(negRes.IsFailure);
        Assert.Equal(GasFailureReason.InvalidStepCount, negRes.FailureReason);
        Assert.Equal(0, negRes.StepsAdvanced);
        Assert.Equal(0, negRes.PeriodicExecutionCount);
        Assert.Empty(negRes.ExpiredEffects);
        Assert.True(effects.TryGetEffect(apply.Handle, out var afterNeg));
        Assert.Equal(3, afterNeg.RemainingSteps);
        Assert.Equal(0, afterNeg.PeriodElapsedSteps);
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);
    }

    [Fact]
    public void Duration3Period1Effect_TicksExactly3Times_PersistsBaseValueChanges_AndUnmountsModifiersAndTagsOnExpiration()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));
        tags.Subscribe(e => tagEvents.Add(e));

        var poison = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffPoison],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-4.0))],
            grantedTags: [StatePoisoned],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-10.0))]));

        var registry = new GasDefinitionRegistry([poison]);
        var effects = new EffectContainer(tags, attrs, registry);

        var apply = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.Viper"));
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(6.0, attrs.GetCurrentValue("DEF").Value);
        Assert.True(tags.HasTag(StatePoisoned));

        // Step 1
        var step1 = effects.AdvanceStep(1);
        Assert.True(step1.IsSuccess);
        Assert.Equal(1, step1.StepsAdvanced);
        Assert.Equal(1, step1.PeriodicExecutionCount);
        Assert.Empty(step1.ExpiredEffects);
        Assert.Equal(70.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(6.0, attrs.GetCurrentValue("DEF").Value);
        Assert.True(effects.TryGetEffect(apply.Handle, out var after1));
        Assert.Equal(2, after1.RemainingSteps);
        Assert.Equal(0, after1.PeriodElapsedSteps);

        // Step 2
        var step2 = effects.AdvanceStep(1);
        Assert.True(step2.IsSuccess);
        Assert.Equal(1, step2.PeriodicExecutionCount);
        Assert.Empty(step2.ExpiredEffects);
        Assert.Equal(60.0, attrs.GetBaseValue("HP").Value);
        Assert.True(effects.TryGetEffect(apply.Handle, out var after2));
        Assert.Equal(1, after2.RemainingSteps);

        // Step 3: Phase 1 ticks 3rd time (HP 60 -> 50), Phase 2 expires & unmounts DEF (-4) and State.Debuff.Poisoned
        attrEvents.Clear();
        tagEvents.Clear();
        var step3 = effects.AdvanceStep(1);
        Assert.True(step3.IsSuccess);
        Assert.Equal(1, step3.PeriodicExecutionCount);
        Assert.Equal(1, step3.ExpiredCount);
        Assert.Equal(apply.Handle, step3.ExpiredEffects[0].Handle);
        Assert.Equal(1, step3.ExpiredEffects[0].RemainingSteps);
        Assert.True(step3.ExpiredEffects[0].IsEffective);

        // BaseValue changes remain permanently; ongoing modifiers and tags are fully removed
        Assert.Equal(50.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(50.0, attrs.GetCurrentValue("HP").Value);
        Assert.Equal(10.0, attrs.GetCurrentValue("DEF").Value);
        Assert.False(tags.HasTag(StatePoisoned));
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Equal(0, effects.EffectiveEffectCount);
        Assert.Equal(GasFailureReason.AlreadyRevoked, effects.Revoke(apply.Handle).FailureReason);

        // Step 3 emitted one clean net notification per changed attribute/tag
        Assert.Equal(2, attrEvents.Count);
        Assert.Single(attrEvents, e => e.AttributeId == "HP" && e.OldBaseValue == 60.0 && e.NewBaseValue == 50.0);
        Assert.Single(attrEvents, e => e.AttributeId == "DEF" && e.OldCurrentValue == 6.0 && e.NewCurrentValue == 10.0);
        Assert.Contains(tagEvents, e => e.Tag == StatePoisoned && e.WasRemoved);
    }

    [Fact]
    public void CombinedModifierAndPeriodicEffect_CooperateInSingleStepBatch_OnFinalExpirationStep()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var attrEvents = new List<AttributeChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));

        // MaxHP +50 modifier + periodic HP +20, duration 2, period 1
        var vitalAura = new EffectDefinition(
            "Effect.VitalAura",
            EffectDurationType.Duration,
            durationSteps: 2,
            modifiers: [new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(50.0))],
            grantedTags: [StateRegen],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(20.0))]));

        var registry = new GasDefinitionRegistry([vitalAura]);
        var effects = new EffectContainer(tags, attrs, registry);
        attrs.SetBaseValue("HP", 95.0);

        Assert.True(effects.ApplyEffect("Effect.VitalAura", new GrantSource("Spell.Vital")).IsSuccess);
        Assert.Equal(150.0, attrs.GetCurrentValue("MaxHP").Value);

        // Step 1: HP heals 95 -> 115 (allowed under MaxHP=150)
        Assert.True(effects.AdvanceStep(1).IsSuccess);
        Assert.Equal(115.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(115.0, attrs.GetCurrentValue("HP").Value);

        // Step 2: Phase 1 heals 115 -> 135, Phase 2 unmounts MaxHP+50 -> MaxHP=100 clamps HP down to 100!
        // Because Phase 1 + Phase 2 share one BeginBatch(), HP receives ONE clean net event (115 -> 100), not two!
        attrEvents.Clear();
        var step2 = effects.AdvanceStep(1);
        Assert.True(step2.IsSuccess);
        Assert.Equal(1, step2.PeriodicExecutionCount);
        Assert.Equal(1, step2.ExpiredCount);
        Assert.Equal(100.0, attrs.GetCurrentValue("MaxHP").Value);
        Assert.Equal(100.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(100.0, attrs.GetCurrentValue("HP").Value);
        Assert.False(tags.HasTag(StateRegen));

        var hpEvents = attrEvents.Where(e => e.AttributeId == "HP").ToArray();
        Assert.Single(hpEvents);
        Assert.Equal(115.0, hpEvents[0].OldCurrentValue);
        Assert.Equal(100.0, hpEvents[0].NewCurrentValue);
    }

    [Fact]
    public void MultiStepPeriodAndInfinitePeriodic_AdvancePeriodElapsedStepsDeterministically()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        var slowRegen = new EffectDefinition(
            "Effect.SlowRegen",
            EffectDurationType.Duration,
            durationSteps: 5,
            periodic: new EffectPeriodicSpec(
                periodSteps: 2,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(5.0))]));

        var infiniteTick = new EffectDefinition(
            "Effect.InfiniteTick",
            EffectDurationType.Infinite,
            periodic: new EffectPeriodicSpec(
                periodSteps: 3,
                changes: [new EffectBaseValueChange("ATK", EffectMagnitude.Constant(1.0))]));

        var registry = new GasDefinitionRegistry([slowRegen, infiniteTick]);
        var effects = new EffectContainer(tags, attrs, registry);
        attrs.SetBaseValue("HP", 50.0);

        var regenHandle = effects.ApplyEffect("Effect.SlowRegen", new GrantSource("Potion.Regen")).Handle;
        var infHandle = effects.ApplyEffect("Effect.InfiniteTick", new GrantSource("Relic.Growth")).Handle;

        // Step 1: regen elapsed=1, inf elapsed=1 -> 0 ticks
        var s1 = effects.AdvanceStep(1);
        Assert.Equal(0, s1.PeriodicExecutionCount);
        Assert.True(effects.TryGetEffect(regenHandle, out var r1));
        Assert.Equal(4, r1.RemainingSteps);
        Assert.Equal(1, r1.PeriodElapsedSteps);

        // Step 2: regen ticks (50->55), elapsed resets to 0; inf elapsed=2
        var s2 = effects.AdvanceStep(1);
        Assert.Equal(1, s2.PeriodicExecutionCount);
        Assert.Equal(55.0, attrs.GetBaseValue("HP").Value);
        Assert.True(effects.TryGetEffect(regenHandle, out var r2));
        Assert.Equal(3, r2.RemainingSteps);
        Assert.Equal(0, r2.PeriodElapsedSteps);

        // Step 3: regen elapsed=1; inf ticks (ATK 20->21), elapsed resets to 0
        var s3 = effects.AdvanceStep(1);
        Assert.Equal(1, s3.PeriodicExecutionCount);
        Assert.Equal(21.0, attrs.GetBaseValue("ATK").Value);

        // Steps 4 & 5: regen ticks on step 4 (55->60), expires on step 5 without a 3rd tick; infinite survives
        var s45 = effects.AdvanceStep(2);
        Assert.Equal(1, s45.PeriodicExecutionCount);
        Assert.Equal(1, s45.ExpiredCount);
        Assert.Equal(regenHandle, s45.ExpiredEffects[0].Handle);
        Assert.Equal(60.0, attrs.GetBaseValue("HP").Value);
        Assert.True(effects.TryGetEffect(infHandle, out var infAfter5));
        Assert.True(infAfter5.IsInfinite);
        Assert.Equal(2, infAfter5.PeriodElapsedSteps);
    }

    [Fact]
    public void SuppressedFiniteInstance_DoesNotTickPeriodic_DecrementsLifetime_ExpiresOrPromotesOnIncumbentEnd()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        var hasteHot = new EffectDefinition(
            "Effect.HasteHoT",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(10.0))],
            grantedTags: [StateHaste],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(5.0))]),
            maxStacks: 1,
            refreshDuration: false);

        var registry = new GasDefinitionRegistry([hasteHot]);
        var effects = new EffectContainer(tags, attrs, registry);
        attrs.SetBaseValue("HP", 50.0);

        // Case A: Permanent incumbent A + 2-step suppressed B -> B must NOT tick and must expire at step 2
        var permA = effects.ApplyEffect(
            "Effect.HasteHoT",
            new GrantSource("Aura.Perm", "Equipment"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Infinite));
        var tempB = effects.ApplyEffect(
            "Effect.HasteHoT",
            new GrantSource("Potion.Short", "Consumable"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(2)));

        Assert.True(permA.IsEffective);
        Assert.False(tempB.IsEffective);

        // Step 1: only permA ticks (+5 HP -> 55), tempB remaining drops 2 -> 1 with elapsed still 0
        var s1 = effects.AdvanceStep(1);
        Assert.Equal(1, s1.PeriodicExecutionCount);
        Assert.Equal(55.0, attrs.GetBaseValue("HP").Value);
        Assert.True(effects.TryGetEffect(tempB.Handle, out var bAfter1));
        Assert.False(bAfter1.IsEffective);
        Assert.Equal(1, bAfter1.RemainingSteps);
        Assert.Equal(0, bAfter1.PeriodElapsedSteps);

        // Step 2: only permA ticks (+5 HP -> 60), tempB expires while suppressed without disturbing permA
        var s2 = effects.AdvanceStep(1);
        Assert.Equal(1, s2.PeriodicExecutionCount);
        Assert.Equal(1, s2.ExpiredCount);
        Assert.Equal(tempB.Handle, s2.ExpiredEffects[0].Handle);
        Assert.False(s2.ExpiredEffects[0].IsEffective);
        Assert.Equal(60.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(30.0, attrs.GetCurrentValue("ATK").Value);
        Assert.True(tags.HasTag(StateHaste));
        Assert.Equal(1, effects.ActiveEffectCount);

        // Case B: Revoke permA, then apply 1-step effective C + 3-step suppressed D
        // Step 1 expires C and promotes D (remaining=2) with zero ATK/Tag churn; steps 2 & 3 tick D twice and expire D
        Assert.True(effects.Revoke(permA.Handle).IsSuccess);
        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));
        tags.Subscribe(e => tagEvents.Add(e));

        var effC = effects.ApplyEffect(
            "Effect.HasteHoT",
            new GrantSource("Buff.C"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(1)));
        var supD = effects.ApplyEffect(
            "Effect.HasteHoT",
            new GrantSource("Buff.D"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(3)));
        Assert.True(effC.IsEffective);
        Assert.False(supD.IsEffective);
        attrEvents.Clear();
        tagEvents.Clear();

        var promoteStep = effects.AdvanceStep(1);
        Assert.Equal(1, promoteStep.PeriodicExecutionCount); // Only C ticked
        Assert.Equal(1, promoteStep.ExpiredCount);
        Assert.Equal(effC.Handle, promoteStep.ExpiredEffects[0].Handle);
        Assert.Equal(65.0, attrs.GetBaseValue("HP").Value);
        Assert.True(effects.TryGetEffect(supD.Handle, out var dPromoted));
        Assert.True(dPromoted.IsEffective);
        Assert.Equal(2, dPromoted.RemainingSteps);
        Assert.Equal(0, dPromoted.PeriodElapsedSteps);
        // Zero ATK or StateHaste churn when D seamlessly replaces C
        Assert.DoesNotContain(attrEvents, e => e.AttributeId == "ATK");
        Assert.Empty(tagEvents);

        // Advance 2 more steps: D ticks twice (65 -> 75) and expires
        var finishD = effects.AdvanceStep(2);
        Assert.Equal(2, finishD.PeriodicExecutionCount);
        Assert.Equal(1, finishD.ExpiredCount);
        Assert.Equal(supD.Handle, finishD.ExpiredEffects[0].Handle);
        Assert.Equal(75.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(20.0, attrs.GetCurrentValue("ATK").Value);
        Assert.False(tags.HasTag(StateHaste));
        Assert.Equal(0, effects.ActiveEffectCount);
    }

    [Fact]
    public void ExpiringImmunityEffectViaAdvanceStep_ImmediatelyLiftsImmunity()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        var tempImmunity = new EffectDefinition(
            "Effect.TempWard",
            EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [StateImmuneDebuff],
            immunityQuery: GameplayTagQuery.AnyTags(EffectDebuff));

        var poison = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 2,
            effectTags: [EffectDebuffPoison],
            grantedTags: [StatePoisoned]);

        var registry = new GasDefinitionRegistry([tempImmunity, poison]);
        var effects = new EffectContainer(tags, attrs, registry);

        Assert.True(effects.ApplyEffect("Effect.TempWard", new GrantSource("Skill.Ward")).IsSuccess);
        Assert.Equal(
            GasFailureReason.BlockedByImmunity,
            effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.1")).FailureReason);

        // After 1 step ward still active (remaining = 1)
        effects.AdvanceStep(1);
        Assert.Equal(
            GasFailureReason.BlockedByImmunity,
            effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.2")).FailureReason);

        // After 2nd step ward expires -> poison admitted immediately
        var expiredStep = effects.AdvanceStep(1);
        Assert.Equal(1, expiredStep.ExpiredCount);
        Assert.False(tags.HasTag(StateImmuneDebuff));

        var poisonOk = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.3"));
        Assert.True(poisonOk.IsSuccess);
        Assert.True(tags.HasTag(StatePoisoned));
    }

    [Fact]
    public void AdvanceStepN_IsStrictlyEquivalentToNCallsOfAdvanceStep1_AcrossStateInstancesAndNetEvents()
    {
        var poisonDef = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-3.0))],
            grantedTags: [StatePoisoned],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-7.0))]),
            maxStacks: 1);

        var regenDef = new EffectDefinition(
            "Effect.Regen",
            EffectDurationType.Duration,
            durationSteps: 4,
            modifiers: [new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(20.0))],
            grantedTags: [StateRegen],
            periodic: new EffectPeriodicSpec(
                periodSteps: 2,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(12.0))]));

        var registry = new GasDefinitionRegistry([poisonDef, regenDef]);

        static (GameplayTagSet Tags, AttributeSet Attrs, EffectContainer Effects, List<AttributeChangedEvent> AttrEvents, List<TagChangedEvent> TagEvents)
            Setup(GasDefinitionRegistry reg)
        {
            var t = new GameplayTagSet();
            var a = new AttributeSet(CreateStandardAttributes());
            var e = new EffectContainer(t, a, reg);
            e.ApplyEffect("Effect.Poison", new GrantSource("Src.P1"), EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(2)));
            e.ApplyEffect("Effect.Poison", new GrantSource("Src.P2"), EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(5)));
            e.ApplyEffect("Effect.Regen", new GrantSource("Src.R1"));

            var ae = new List<AttributeChangedEvent>();
            var te = new List<TagChangedEvent>();
            a.Subscribe(ev => ae.Add(ev));
            t.Subscribe(ev => te.Add(ev));
            return (t, a, e, ae, te);
        }

        var single = Setup(registry);
        var multi = Setup(registry);

        var singlePeriodicTotal = 0;
        var singleExpired = new List<ActiveEffectInstance>();
        for (var i = 0; i < 5; i++)
        {
            var r = single.Effects.AdvanceStep(1);
            Assert.True(r.IsSuccess);
            singlePeriodicTotal += r.PeriodicExecutionCount;
            singleExpired.AddRange(r.ExpiredEffects);
        }

        var multiResult = multi.Effects.AdvanceStep(5);
        Assert.True(multiResult.IsSuccess);
        Assert.Equal(5, multiResult.StepsAdvanced);
        Assert.Equal(singlePeriodicTotal, multiResult.PeriodicExecutionCount);
        Assert.Equal(
            singleExpired.Select(static x => (x.Handle, x.EffectId, x.RemainingSteps, x.IsEffective)).ToArray(),
            multiResult.ExpiredEffects.Select(static x => (x.Handle, x.EffectId, x.RemainingSteps, x.IsEffective)).ToArray());

        foreach (var attrId in new[] { "MaxHP", "HP", "ATK", "DEF" })
        {
            Assert.Equal(single.Attrs.GetBaseValue(attrId).Value, multi.Attrs.GetBaseValue(attrId).Value);
            Assert.Equal(single.Attrs.GetCurrentValue(attrId).Value, multi.Attrs.GetCurrentValue(attrId).Value);
        }

        Assert.Equal(single.Tags.GetActiveTags(), multi.Tags.GetActiveTags());
        Assert.Equal(single.Effects.GetActiveEffects().Count, multi.Effects.GetActiveEffects().Count);
        Assert.Equal(single.AttrEvents, multi.AttrEvents);
        Assert.Equal(single.TagEvents, multi.TagEvents);
    }

    [Fact]
    public void Phase1PeriodicExecution_RunsInAscendingHandleOrder_AndSkipsInstancesInvalidatedMidPhase()
    {
        var tags = new GameplayTagSet();
        var callbackOrder = new List<string>();
        EffectContainer? effectsRef = null;
        GrantHandle secondHandle = GrantHandle.Invalid;

        var clampPolicy = new CallbackClampPolicy(context =>
        {
            if (context.Target == AttributeClampTarget.BaseValue)
            {
                callbackOrder.Add(context.Definition.AttributeId);
                if (context.Definition.AttributeId == "HP" && secondHandle.IsValid)
                {
                    // Mid-Phase-1 revocation triggered by first periodic instance's base-value mutation
                    effectsRef!.Revoke(secondHandle);
                    secondHandle = GrantHandle.Invalid;
                }
            }

            return context.ClampedValue;
        });

        var attrs = new AttributeSet(CreateStandardAttributes(), clampPolicy);

        var firstPeriodic = new EffectDefinition(
            "Effect.FirstTick",
            EffectDurationType.Duration,
            durationSteps: 2,
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-10.0))]));

        var secondPeriodic = new EffectDefinition(
            "Effect.SecondTick",
            EffectDurationType.Duration,
            durationSteps: 2,
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("ATK", EffectMagnitude.Constant(5.0))]));

        var registry = new GasDefinitionRegistry([firstPeriodic, secondPeriodic]);
        var effects = new EffectContainer(tags, attrs, registry);
        effectsRef = effects;

        var first = effects.ApplyEffect("Effect.FirstTick", new GrantSource("Src.1"));
        var second = effects.ApplyEffect("Effect.SecondTick", new GrantSource("Src.2"));
        Assert.True(first.Handle < second.Handle);
        secondHandle = second.Handle;
        callbackOrder.Clear();

        var step = effects.AdvanceStep(1);
        Assert.True(step.IsSuccess);
        // Only the first periodic executed; the second was revoked mid-phase and skipped after re-verification
        Assert.Equal(1, step.PeriodicExecutionCount);
        Assert.Equal(70.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(20.0, attrs.GetBaseValue("ATK").Value);
        Assert.Equal(["HP"], callbackOrder);
        Assert.Equal(1, effects.ActiveEffectCount);
    }

    [Fact]
    public void AdvanceStep_SupportsReentrantSubscriberDispelBetweenSteps_AndNestedExternalBatch()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        var poison = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffPoison],
            grantedTags: [StatePoisoned],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-15.0))]));

        var registry = new GasDefinitionRegistry([poison]);
        var effects = new EffectContainer(tags, attrs, registry);

        // When HP drops to <= 65 after step 1, listener dispels all debuffs before step 2 runs
        attrs.Subscribe(e =>
        {
            if (e.AttributeId == "HP" && e.NewCurrentValue <= 65.0)
            {
                effects.DispelEffects(GameplayTagQuery.AnyTags(EffectDebuff));
            }
        });

        Assert.True(effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.1")).IsSuccess);

        var res = effects.AdvanceStep(3);
        Assert.True(res.IsSuccess);
        Assert.Equal(3, res.StepsAdvanced);
        // Step 1 ticked HP 80 -> 65, batch exited -> listener dispelled Poison -> steps 2 & 3 did NOT tick
        Assert.Equal(1, res.PeriodicExecutionCount);
        Assert.Equal(65.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.False(tags.HasTag(StatePoisoned));

        // External BeginBatch wraps AdvanceStep cleanly and emits single net diff on outer batch exit
        var nestedEvents = new List<AttributeChangedEvent>();
        attrs.Subscribe(e => nestedEvents.Add(e));
        attrs.SetBaseValue("HP", 90.0);
        Assert.True(effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.2")).IsSuccess);
        nestedEvents.Clear();

        using (attrs.BeginBatch())
        {
            var innerStep = effects.AdvanceStep(1);
            Assert.True(innerStep.IsSuccess);
            Assert.Empty(nestedEvents);
        }

        Assert.Single(nestedEvents);
        Assert.Equal(90.0, nestedEvents[0].OldBaseValue);
        Assert.Equal(75.0, nestedEvents[0].NewBaseValue);
    }

    [Fact]
    public void RefreshDurationAndAdvanceStep_RefreshExtendsFiniteInstances_AndMaxStacksCapRefreshesWithoutGrowing()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        var poison = new EffectDefinition(
            "Effect.StackPoison",
            EffectDurationType.Duration,
            durationSteps: 3,
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-5.0))]),
            maxStacks: 2,
            refreshDuration: true);

        var registry = new GasDefinitionRegistry([poison]);
        var effects = new EffectContainer(tags, attrs, registry);

        var s1 = effects.ApplyEffect("Effect.StackPoison", new GrantSource("Hit.1"));
        Assert.True(effects.AdvanceStep(2).IsSuccess); // HP 80 -> 70, remaining = 1
        Assert.Equal(70.0, attrs.GetBaseValue("HP").Value);
        Assert.True(effects.TryGetEffect(s1.Handle, out var s1BeforeRefresh));
        Assert.Equal(1, s1BeforeRefresh.RemainingSteps);

        // Apply 2nd stack: refreshes s1 back to 3 and adds s2 (3)
        var s2 = effects.ApplyEffect("Effect.StackPoison", new GrantSource("Hit.2"));
        Assert.True(s2.IsSuccess);
        Assert.True(s2.HasActiveInstance);
        Assert.Equal(1, s2.RefreshedInstanceCount);
        Assert.Equal(2, effects.ActiveEffectCount);

        var tickBoth = effects.AdvanceStep(1); // Both tick: HP 70 -> 60, both remaining = 2
        Assert.Equal(2, tickBoth.PeriodicExecutionCount);
        Assert.Equal(60.0, attrs.GetBaseValue("HP").Value);

        // Apply 3rd hit at MaxStacks=2: refreshes both back to 3 without adding 3rd instance
        var s3 = effects.ApplyEffect("Effect.StackPoison", new GrantSource("Hit.3"));
        Assert.True(s3.IsSuccess);
        Assert.False(s3.HasActiveInstance);
        Assert.Equal(2, s3.RefreshedInstanceCount);
        Assert.Equal(2, effects.ActiveEffectCount);

        var finish = effects.AdvanceStep(3); // 2 stacks * 3 steps = 6 ticks (HP 60 -> 30), both expire
        Assert.Equal(6, finish.PeriodicExecutionCount);
        Assert.Equal(2, finish.ExpiredCount);
        Assert.Equal(30.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(0, effects.ActiveEffectCount);
    }

    [Fact]
    public void AdvanceStep_RollsBackPeriodElapsedAndAttributeState_WhenClampPolicyThrowsInPhase1()
    {
        var tags = new GameplayTagSet();
        var shouldThrow = false;
        var clampPolicy = new CallbackClampPolicy(context =>
        {
            if (shouldThrow && context.Definition.AttributeId == "HP")
            {
                throw new InvalidOperationException("Simulated clamp failure");
            }

            return context.ClampedValue;
        });

        var attrs = new AttributeSet(CreateStandardAttributes(), clampPolicy);
        var poison = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-10.0))]));

        var registry = new GasDefinitionRegistry([poison]);
        var effects = new EffectContainer(tags, attrs, registry);
        var apply = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.1"));

        shouldThrow = true;
        Assert.Throws<InvalidOperationException>(() => effects.AdvanceStep(1));

        // State remains intact on failure
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.True(effects.TryGetEffect(apply.Handle, out var afterThrow));
        Assert.Equal(3, afterThrow.RemainingSteps);
        Assert.Equal(0, afterThrow.PeriodElapsedSteps);
    }

    [Fact]
    public void EffectDispelResultAndEffectStepResult_ValidateFactoryArgumentsAndToResult()
    {
        Assert.True(EffectDispelResult.Empty.IsSuccess);
        Assert.False(EffectDispelResult.Empty.IsFailure);
        Assert.True(EffectDispelResult.Empty.ToResult().IsSuccess);
        Assert.Same(EffectDispelResult.Empty, EffectDispelResult.Success([]));
        Assert.Throws<ArgumentNullException>(() => EffectDispelResult.Success(null!));
        Assert.Throws<ArgumentException>(() => EffectDispelResult.Failure(GasFailureReason.None));

        var dispelFail = EffectDispelResult.Failure(GasFailureReason.InvalidSource, "bad source");
        Assert.True(dispelFail.IsFailure);
        Assert.Equal(GasFailureReason.InvalidSource, dispelFail.ToResult().FailureReason);

        Assert.True(EffectStepResult.Empty.IsSuccess);
        Assert.False(EffectStepResult.Empty.IsFailure);
        Assert.True(EffectStepResult.Empty.ToResult().IsSuccess);
        Assert.Same(EffectStepResult.Empty, EffectStepResult.Success(0, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => EffectStepResult.Success(-1, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => EffectStepResult.Success(0, -1, []));
        Assert.Throws<ArgumentNullException>(() => EffectStepResult.Success(1, 0, null!));
        Assert.Throws<ArgumentException>(() => EffectStepResult.Failure(GasFailureReason.None));

        var stepFail = EffectStepResult.Failure(GasFailureReason.InvalidStepCount, "negative");
        Assert.True(stepFail.IsFailure);
        Assert.Equal(GasFailureReason.InvalidStepCount, stepFail.ToResult().FailureReason);
    }

    private sealed class CallbackClampPolicy : IAttributeClampPolicy
    {
        private readonly Func<AttributeClampContext, double> _callback;

        public CallbackClampPolicy(Func<AttributeClampContext, double> callback)
        {
            _callback = callback;
        }

        public double Clamp(in AttributeClampContext context) => _callback(context);
    }
}
