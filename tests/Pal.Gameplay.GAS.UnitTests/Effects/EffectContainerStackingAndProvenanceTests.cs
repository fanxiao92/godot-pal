using System.Collections.ObjectModel;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class EffectContainerStackingAndProvenanceTests
{
    private static AttributeSetDefinition CreateStandardAttributes()
        => new([
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 80.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("ATK", defaultBaseValue: 20.0, minValue: 0.0),
            new AttributeDefinition("DEF", defaultBaseValue: 10.0, minValue: 0.0),
        ]);

    [Fact]
    public void MaxStacksOne_NoRefresh_PermanentAndFiniteCoexistWithoutChurn_AndRevokingPermanentPromotesFinite()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var buffTag = GameplayTag.Parse("State.Buff.AtkUp");
        var atkBuff = new EffectDefinition(
            "Effect.AtkBuff",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.FromParameter("Bonus", defaultValue: 15.0))],
            grantedTags: [buffTag],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(5.0))],
                executePeriodicOnApplication: true),
            maxStacks: 1,
            refreshDuration: false);
        var registry = new GasDefinitionRegistry([atkBuff]);
        var effects = new EffectContainer(tags, attrs, registry);

        var sourceA = new GrantSource("Ring.Hero", "Equipment");
        var sourceB = new GrantSource("Potion.Might", "Consumable");

        // Source A grants permanent copy (overridden to Infinite) with Bonus = 15 (default).
        var applyA = effects.ApplyEffect(
            "Effect.AtkBuff",
            sourceA,
            EffectApplyOptions.WithDuration(EffectDurationOverride.Infinite));

        Assert.True(applyA.IsSuccess);
        Assert.True(applyA.IsEffective);
        Assert.Equal(35.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal(85.0, attrs.GetBaseValue("HP").Value); // ExecutePeriodicOnApplication fired once for A
        Assert.Equal(1, tags.GetTagCount(buffTag));

        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        using var attrSub = attrs.Subscribe(attrEvents.Add);
        using var tagSub = tags.Subscribe(tagEvents.Add);

        // Source B grants finite 3-step copy with Bonus = 25 -> must be suppressed, zero churn on A, no periodic trigger!
        var applyB = effects.ApplyEffect(
            "Effect.AtkBuff",
            sourceB,
            new EffectApplyOptions(
                parameters: new Dictionary<string, double> { ["bonus"] = 25.0 },
                durationOverride: EffectDurationOverride.Steps(3)));

        Assert.True(applyB.IsSuccess);
        Assert.True(applyB.HasActiveInstance);
        Assert.False(applyB.IsEffective);
        Assert.Equal(2, effects.ActiveEffectCount);
        Assert.Equal(1, effects.EffectiveEffectCount);

        // Zero churn on incumbent A, zero modifiers/tags mounted for B, zero ExecutePeriodicOnApplication for B!
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);
        Assert.Equal(35.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal(85.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(1, tags.GetTagCount(buffTag));

        Assert.True(effects.TryGetEffect(applyB.Handle, out var suppressedB));
        Assert.True(suppressedB.IsSuppressed);
        Assert.False(suppressedB.IsInfinite);
        Assert.Equal(3, suppressedB.RemainingSteps);
        Assert.Equal(25.0, suppressedB.ResolvedModifiers[0].Magnitude);

        // Revoking A immediately promotes B with full 3 remaining steps and its locked +25 ATK bonus!
        var revokeA = effects.Revoke(applyA.Handle);
        Assert.True(revokeA.IsSuccess);
        Assert.Equal(1, effects.ActiveEffectCount);
        Assert.Equal(1, effects.EffectiveEffectCount);
        Assert.Equal(45.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal(1, tags.GetTagCount(buffTag));
        // Tag count went 1 -> 0 -> 1 inside a single batch, so net TagChanged event is zero!
        Assert.Empty(tagEvents);
        // Attribute ATK changed cleanly from 35 -> 45 in a single net event!
        Assert.Single(attrEvents);
        Assert.Equal(35.0, attrEvents[0].OldCurrentValue);
        Assert.Equal(45.0, attrEvents[0].NewCurrentValue);

        Assert.True(effects.TryGetEffect(applyB.Handle, out var promotedB));
        Assert.True(promotedB.IsEffective);
        Assert.Equal(3, promotedB.RemainingSteps);

        // Revoking B cleans up back to baseline.
        Assert.True(effects.Revoke(applyB.Handle).IsSuccess);
        Assert.Equal(20.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal(20.0, attrs.GetBaseValue("ATK").Value);
        Assert.False(tags.HasTag(buffTag));
        Assert.Equal(0, effects.ActiveEffectCount);
    }

    [Fact]
    public void RefreshDurationTrue_RefreshesFiniteInstancesOnly_AndStopsGrowingAtMaxStacks()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var poisonTag = GameplayTag.Parse("State.Debuff.Poison");
        var poison = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-2.0))],
            grantedTags: [poisonTag],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-5.0))],
                executePeriodicOnApplication: true),
            maxStacks: 2,
            refreshDuration: true);
        var registry = new GasDefinitionRegistry([poison]);
        var effects = new EffectContainer(tags, attrs, registry);

        var s1 = new GrantSource("Enemy.Snake.1");
        var s2 = new GrantSource("Enemy.Snake.2");
        var s3 = new GrantSource("Enemy.Snake.3");

        // Stack 1: finite 2 steps -> HP drops 80 -> 75, DEF drops 10 -> 8
        var r1 = effects.ApplyEffect("Effect.Poison", s1, EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(2)));
        Assert.True(r1.IsSuccess);
        Assert.True(r1.HasActiveInstance);
        Assert.True(r1.IsEffective);
        Assert.Equal(0, r1.RefreshedInstanceCount);
        Assert.Equal(75.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(8.0, attrs.GetCurrentValue("DEF").Value);

        // Stack 2: finite 5 steps -> refreshes stack 1 (2 -> 5) AND adds stack 2 (rem=5), HP drops 75 -> 70, DEF 8 -> 6
        var r2 = effects.ApplyEffect("Effect.Poison", s2, EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(5)));
        Assert.True(r2.IsSuccess);
        Assert.True(r2.HasActiveInstance);
        Assert.True(r2.IsEffective);
        Assert.Equal(1, r2.RefreshedInstanceCount);
        Assert.Equal(2, effects.ActiveEffectCount);
        Assert.Equal(70.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(6.0, attrs.GetCurrentValue("DEF").Value);

        Assert.True(effects.TryGetEffect(r1.Handle, out var afterSecond1));
        Assert.True(effects.TryGetEffect(r2.Handle, out var afterSecond2));
        Assert.Equal(5, afterSecond1.RemainingSteps);
        Assert.Equal(5, afterSecond2.RemainingSteps);

        // Stack 3 at MaxStacks = 2: refreshes both existing finite instances to 7 steps, does NOT grow instance count, does NOT re-trigger ExecutePeriodicOnApplication!
        var r3 = effects.ApplyEffect("Effect.Poison", s3, EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(7)));
        Assert.True(r3.IsSuccess);
        Assert.False(r3.HasActiveInstance);
        Assert.Equal(GrantHandle.Invalid, r3.Handle);
        Assert.Equal(2, r3.RefreshedInstanceCount);
        Assert.Equal(2, effects.ActiveEffectCount);
        Assert.Equal(2, effects.EffectiveEffectCount);
        Assert.Equal(70.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(6.0, attrs.GetCurrentValue("DEF").Value);

        Assert.True(effects.TryGetEffect(r1.Handle, out var afterThird1));
        Assert.True(effects.TryGetEffect(r2.Handle, out var afterThird2));
        Assert.Equal(7, afterThird1.RemainingSteps);
        Assert.Equal(7, afterThird2.RemainingSteps);
    }

    [Fact]
    public void RefreshDurationTrue_NeverModifiesPermanentInstances_AndHandlesInfiniteOverrideAndCapCleanly()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var aura = new EffectDefinition(
            "Effect.RefreshingAura",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0))],
            maxStacks: 3,
            refreshDuration: true);
        var registry = new GasDefinitionRegistry([aura]);
        var effects = new EffectContainer(tags, attrs, registry);

        var permApply = effects.ApplyEffect(
            "Effect.RefreshingAura",
            new GrantSource("Relic.A", "Equipment"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Infinite));
        var finiteApply = effects.ApplyEffect(
            "Effect.RefreshingAura",
            new GrantSource("Scroll.B", "Consumable"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(2)));

        // Re-applying with 6 steps refreshes only the finite instance (2 -> 6) and leaves permanent untouched.
        var thirdApply = effects.ApplyEffect(
            "Effect.RefreshingAura",
            new GrantSource("Scroll.C", "Consumable"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(6)));

        Assert.True(thirdApply.IsSuccess);
        Assert.Equal(1, thirdApply.RefreshedInstanceCount);
        Assert.Equal(3, effects.ActiveEffectCount);

        Assert.True(effects.TryGetEffect(permApply.Handle, out var permInstance));
        Assert.True(permInstance.IsInfinite);
        Assert.Null(permInstance.RemainingSteps);

        Assert.True(effects.TryGetEffect(finiteApply.Handle, out var finiteInstance));
        Assert.False(finiteInstance.IsInfinite);
        Assert.Equal(6, finiteInstance.RemainingSteps);

        // At MaxStacks = 3, applying with Infinite override does not grow instance count or alter finite durations.
        var fourthInfinite = effects.ApplyEffect(
            "Effect.RefreshingAura",
            new GrantSource("Relic.D", "Equipment"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Infinite));

        Assert.True(fourthInfinite.IsSuccess);
        Assert.False(fourthInfinite.HasActiveInstance);
        Assert.Equal(0, fourthInfinite.RefreshedInstanceCount);
        Assert.Equal(3, effects.ActiveEffectCount);
        Assert.True(effects.TryGetEffect(finiteApply.Handle, out var finiteStill6));
        Assert.Equal(6, finiteStill6.RemainingSteps);
    }

    [Fact]
    public void ApplyAndRevoke_RejectAllInvalidInputsWithExplicitFailureReasonAndZeroSideEffects()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var validParamBuff = new EffectDefinition(
            "Effect.ParamBuff",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.FromParameter("Power"))],
            grantedTags: [GameplayTag.Parse("State.Powered")]);
        var instantEffect = new EffectDefinition(
            "Effect.Heal",
            EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("Amount"))]);
        var unknownAttrEffect = new EffectDefinition(
            "Effect.BadAttr",
            EffectDurationType.Duration,
            durationSteps: 2,
            modifiers: [new EffectModifierSpec("LUCK", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0))]);
        var badDurationDef = new EffectDefinition(
            "Effect.BadDuration",
            EffectDurationType.Duration,
            durationSteps: 0);
        var emptyInstantDef = new EffectDefinition(
            "Effect.EmptyInstant",
            EffectDurationType.Instant);
        var invalidInstantDef = new EffectDefinition(
            "Effect.BadInstantWithMods",
            EffectDurationType.Instant,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0))]);
        var badMaxStacksDef = new EffectDefinition(
            "Effect.BadStacks",
            EffectDurationType.Infinite,
            maxStacks: 0);

        var registry = new GasDefinitionRegistry([
            validParamBuff,
            instantEffect,
            unknownAttrEffect,
            badDurationDef,
            emptyInstantDef,
            invalidInstantDef,
            badMaxStacksDef,
        ]);
        var effects = new EffectContainer(tags, attrs, registry);
        var validSource = new GrantSource("Tester");

        // InvalidSource
        Assert.Equal(GasFailureReason.InvalidSource, effects.ApplyEffect("Effect.ParamBuff", default).FailureReason);
        Assert.Equal(GasFailureReason.InvalidSource, effects.RevokeBySource(default).FailureReason);

        // UnknownEffect
        Assert.Equal(GasFailureReason.UnknownEffect, effects.ApplyEffect("Effect.Missing", validSource).FailureReason);
        Assert.Equal(GasFailureReason.UnknownEffect, effects.ApplyEffect("   ", validSource).FailureReason);

        // MissingParameter
        Assert.Equal(GasFailureReason.MissingParameter, effects.ApplyEffect("Effect.ParamBuff", validSource).FailureReason);

        // InvalidValue (non-finite / duplicate case-insensitive / blank key)
        Assert.Equal(
            GasFailureReason.InvalidValue,
            effects.ApplyEffect("Effect.ParamBuff", validSource, EffectApplyOptions.WithParameters(new Dictionary<string, double> { ["Power"] = double.NaN })).FailureReason);
        Assert.Equal(
            GasFailureReason.InvalidValue,
            effects.ApplyEffect("Effect.ParamBuff", validSource, EffectApplyOptions.WithParameters(new Dictionary<string, double> { ["Power"] = double.PositiveInfinity })).FailureReason);
        Assert.Equal(
            GasFailureReason.InvalidValue,
            effects.ApplyEffect("Effect.ParamBuff", validSource, EffectApplyOptions.WithParameters([new("Power", 5.0), new("power", 6.0)])).FailureReason);

        // InvalidDuration (override on Instant, 0/negative/default override, missing duration in def)
        Assert.Equal(
            GasFailureReason.InvalidDuration,
            effects.ApplyEffect("Effect.Heal", validSource, new EffectApplyOptions(new Dictionary<string, double> { ["Amount"] = 10.0 }, EffectDurationOverride.Steps(2))).FailureReason);
        Assert.Equal(
            GasFailureReason.InvalidDuration,
            effects.ApplyEffect("Effect.ParamBuff", validSource, new EffectApplyOptions(new Dictionary<string, double> { ["Power"] = 10.0 }, EffectDurationOverride.Steps(0))).FailureReason);
        Assert.Equal(
            GasFailureReason.InvalidDuration,
            effects.ApplyEffect("Effect.ParamBuff", validSource, new EffectApplyOptions(new Dictionary<string, double> { ["Power"] = 10.0 }, EffectDurationOverride.Steps(-3))).FailureReason);
        Assert.Equal(
            GasFailureReason.InvalidDuration,
            effects.ApplyEffect("Effect.ParamBuff", validSource, new EffectApplyOptions(new Dictionary<string, double> { ["Power"] = 10.0 }, default(EffectDurationOverride))).FailureReason);
        Assert.Equal(
            GasFailureReason.InvalidDuration,
            effects.ApplyEffect("Effect.BadDuration", validSource).FailureReason);

        // UnknownAttribute & InvalidDefinition
        Assert.Equal(GasFailureReason.UnknownAttribute, effects.ApplyEffect("Effect.BadAttr", validSource).FailureReason);
        Assert.Equal(GasFailureReason.InvalidDefinition, effects.ApplyEffect("Effect.BadInstantWithMods", validSource).FailureReason);
        Assert.Equal(GasFailureReason.InvalidDefinition, effects.ApplyEffect("Effect.BadStacks", validSource).FailureReason);

        // Empty Instant effect aligns with GasDefinitionValidator Warning (IsValid == true) as a legal 0-change no-op
        var validationReport = new GasDefinitionRegistry([emptyInstantDef]).Validate(
            attrs.Definition,
            new GameplayTagCatalog(Array.Empty<GameplayTag>()));
        Assert.True(validationReport.IsValid);
        Assert.Contains(validationReport.Diagnostics, d =>
            d.Code == GasDefinitionValidationCodes.EmptyInstantEffect
            && d.Severity == GasValidationSeverity.Warning);
        var emptyInstantResult = effects.ApplyEffect("Effect.EmptyInstant", validSource);
        Assert.True(emptyInstantResult.IsSuccess);
        Assert.True(emptyInstantResult.WasInstant);
        Assert.False(emptyInstantResult.Handle.IsValid);
        Assert.Equal(0, emptyInstantResult.DispelledCount);
        Assert.Equal(0, emptyInstantResult.RefreshedInstanceCount);

        // InvalidHandle & AlreadyRevoked
        Assert.Equal(GasFailureReason.InvalidHandle, effects.Revoke(GrantHandle.Invalid).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, effects.Revoke(new GrantHandle(999)).FailureReason);

        // Confirm zero side effects across every rejection above.
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(20.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Empty(tags.GetActiveTags());

        // Apply once, revoke once, then second revoke returns AlreadyRevoked.
        var applied = effects.ApplyEffect(
            "Effect.ParamBuff",
            validSource,
            EffectApplyOptions.WithParameters(new Dictionary<string, double> { ["Power"] = 12.0 }));
        Assert.True(applied.IsSuccess);
        Assert.True(effects.Revoke(applied.Handle).IsSuccess);
        Assert.Equal(GasFailureReason.AlreadyRevoked, effects.Revoke(applied.Handle).FailureReason);
    }

    [Fact]
    public void RevokeBySource_AtomicallyRevokesAcrossMultipleGroups_PromotesSurvivors_AndExposesFullProvenance()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var atkBuff = new EffectDefinition(
            "Effect.Atk",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.FromParameter("Value"))],
            grantedTags: [GameplayTag.Parse("State.Atk")],
            maxStacks: 1);
        var defBuff = new EffectDefinition(
            "Effect.Def",
            EffectDurationType.Infinite,
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(8.0))],
            grantedTags: [GameplayTag.Parse("State.Def")]);
        var registry = new GasDefinitionRegistry([atkBuff, defBuff]);
        var effects = new EffectContainer(tags, attrs, registry);

        var gearSource = new GrantSource("Armor.Plate", "Equipment");
        var potionSource = new GrantSource("Potion.Atk", "Consumable");

        var hGearAtk = effects.ApplyEffect(
            "Effect.Atk",
            gearSource,
            new EffectApplyOptions(new Dictionary<string, double> { ["Value"] = 10.0 }, EffectDurationOverride.Infinite)).Handle;
        var hGearDef = effects.ApplyEffect("Effect.Def", gearSource).Handle;
        var hPotionAtk = effects.ApplyEffect(
            "Effect.Atk",
            potionSource,
            new EffectApplyOptions(new Dictionary<string, double> { ["Value"] = 6.0 }, EffectDurationOverride.Steps(4))).Handle;

        // Provenance queries
        var all = effects.GetActiveEffects();
        var effective = effects.GetEffectiveEffects();
        var byGear = effects.GetEffectsBySource(gearSource);
        var byEquipCategory = effects.GetEffectsByCategory("Equipment");
        var byAtkDef = effects.GetEffectsByDefinition("effect.atk");

        Assert.IsType<ReadOnlyCollection<ActiveEffectInstance>>(all);
        Assert.Equal([hGearAtk, hGearDef, hPotionAtk], all.Select(e => e.Handle).ToArray());
        Assert.Equal([hGearAtk, hGearDef], effective.Select(e => e.Handle).ToArray());
        Assert.Equal([hGearAtk, hGearDef], byGear.Select(e => e.Handle).ToArray());
        Assert.Equal([hGearAtk, hGearDef], byEquipCategory.Select(e => e.Handle).ToArray());
        Assert.Equal([hGearAtk, hPotionAtk], byAtkDef.Select(e => e.Handle).ToArray());
        Assert.True(effects.HasActiveEffect("EFFECT.ATK"));
        Assert.True(effects.HasEffectiveEffect("EFFECT.DEF"));

        // RevokeBySource(gearSource) revokes both gear effects and promotes potionSource's ATK buff!
        var revokeResult = effects.RevokeBySource(gearSource);

        Assert.True(revokeResult.IsSuccess);
        Assert.Equal(gearSource, revokeResult.Source);
        Assert.Equal(2, revokeResult.RevokedCount);
        Assert.Equal([hGearAtk, hGearDef], revokeResult.RevokedEffects.Select(e => e.Handle).ToArray());

        Assert.Equal(1, effects.ActiveEffectCount);
        Assert.Equal(1, effects.EffectiveEffectCount);
        Assert.Equal(26.0, attrs.GetCurrentValue("ATK").Value); // promoted potion +6
        Assert.Equal(10.0, attrs.GetCurrentValue("DEF").Value); // gear +8 removed
        Assert.True(tags.HasTag(GameplayTag.Parse("State.Atk")));
        Assert.False(tags.HasTag(GameplayTag.Parse("State.Def")));
        Assert.False(effects.HasActiveEffect("Effect.Def"));
        Assert.Equal(GasFailureReason.AlreadyRevoked, effects.Revoke(hGearAtk).FailureReason);
        Assert.Equal(GasFailureReason.AlreadyRevoked, effects.Revoke(hGearDef).FailureReason);
    }

    [Fact]
    public void SharedRegistryAndDefinitions_AreCompletelyIsolatedAcrossIndependentHolders()
    {
        var sharedBuff = new EffectDefinition(
            "Effect.SharedBuff",
            EffectDurationType.Duration,
            durationSteps: 4,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.FromParameter("Amount", defaultValue: 10.0))],
            grantedTags: [GameplayTag.Parse("State.SharedBuff")],
            maxStacks: 1);
        var sharedRegistry = new GasDefinitionRegistry([sharedBuff]);
        var sharedSchema = CreateStandardAttributes();

        var tags1 = new GameplayTagSet();
        var attrs1 = new AttributeSet(sharedSchema);
        var holder1 = new EffectContainer(tags1, attrs1, sharedRegistry);

        var tags2 = new GameplayTagSet();
        var attrs2 = new AttributeSet(sharedSchema);
        var holder2 = new EffectContainer(tags2, attrs2, sharedRegistry);

        var apply1 = holder1.ApplyEffect(
            "Effect.SharedBuff",
            new GrantSource("Holder1.Source"),
            new EffectApplyOptions(new Dictionary<string, double> { ["Amount"] = 30.0 }, EffectDurationOverride.Infinite));
        var apply2 = holder2.ApplyEffect(
            "Effect.SharedBuff",
            new GrantSource("Holder2.Source"),
            new EffectApplyOptions(new Dictionary<string, double> { ["Amount"] = 5.0 }, EffectDurationOverride.Steps(2)));

        Assert.True(apply1.IsSuccess);
        Assert.True(apply2.IsSuccess);

        Assert.Equal(50.0, attrs1.GetCurrentValue("ATK").Value);
        Assert.Equal(25.0, attrs2.GetCurrentValue("ATK").Value);
        Assert.Equal(1, holder1.ActiveEffectCount);
        Assert.Equal(1, holder2.ActiveEffectCount);

        // Shared definition remains untouched.
        Assert.Equal(EffectDurationType.Duration, sharedBuff.DurationType);
        Assert.Equal(4, sharedBuff.DurationSteps);

        // Revoking on holder1 does not affect holder2.
        Assert.True(holder1.Revoke(apply1.Handle).IsSuccess);
        Assert.Equal(20.0, attrs1.GetCurrentValue("ATK").Value);
        Assert.False(tags1.HasTag(GameplayTag.Parse("State.SharedBuff")));
        Assert.Equal(25.0, attrs2.GetCurrentValue("ATK").Value);
        Assert.True(tags2.HasTag(GameplayTag.Parse("State.SharedBuff")));
    }

    [Fact]
    public void MaxStacksTwo_RevokingOneEffectiveInstancePromotesOldestSuppressedWithoutChurningRemainingEffective()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var stackBuff = new EffectDefinition(
            "Effect.Stack2",
            EffectDurationType.Duration,
            durationSteps: 5,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.FromParameter("Amount"))],
            grantedTags: [GameplayTag.Parse("State.Stack2")],
            maxStacks: 2,
            refreshDuration: false);
        var registry = new GasDefinitionRegistry([stackBuff]);
        var effects = new EffectContainer(tags, attrs, registry);

        var hA = effects.ApplyEffect("Effect.Stack2", new GrantSource("A"), EffectApplyOptions.WithParameters(new Dictionary<string, double> { ["Amount"] = 10.0 })).Handle;
        var hB = effects.ApplyEffect("Effect.Stack2", new GrantSource("B"), EffectApplyOptions.WithParameters(new Dictionary<string, double> { ["Amount"] = 20.0 })).Handle;
        var hC = effects.ApplyEffect("Effect.Stack2", new GrantSource("C"), EffectApplyOptions.WithParameters(new Dictionary<string, double> { ["Amount"] = 30.0 })).Handle;
        var hD = effects.ApplyEffect("Effect.Stack2", new GrantSource("D"), EffectApplyOptions.WithParameters(new Dictionary<string, double> { ["Amount"] = 40.0 })).Handle;

        // Effective: A (+10) & B (+20) => ATK = 20 + 30 = 50. Suppressed: C, D.
        Assert.Equal(50.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal([hA, hB], effects.GetEffectiveEffects().Select(e => e.Handle).ToArray());

        // Capture B's derived modifier handle in AttributeSet to prove B is NOT unmounted/remounted!
        var bModHandleBefore = attrs.GetModifiersBySource(new GrantSource("B")).Single().Handle;

        Assert.True(effects.Revoke(hA).IsSuccess);

        // Effective should now be B (+20) & C (+30) => ATK = 20 + 50 = 70. D still suppressed.
        Assert.Equal(70.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal([hB, hC], effects.GetEffectiveEffects().Select(e => e.Handle).ToArray());
        Assert.True(effects.TryGetEffect(hD, out var stillSuppressedD));
        Assert.True(stillSuppressedD.IsSuppressed);

        // B kept the exact same derived modifier handle (zero unmount/remount churn!).
        var bModHandleAfter = attrs.GetModifiersBySource(new GrantSource("B")).Single().Handle;
        Assert.Equal(bModHandleBefore, bModHandleAfter);
    }

    [Fact]
    public void ClampPolicyThrow_RollsBackRevokeAndRefreshDurationAtomically()
    {
        var policy = new ThrowingClampPolicy("ATK");
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes(), policy);
        var buffTag = GameplayTag.Parse("State.Volatile");
        var refreshingBuff = new EffectDefinition(
            "Effect.Refreshing",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(10.0))],
            grantedTags: [buffTag],
            maxStacks: 2,
            refreshDuration: true);
        var registry = new GasDefinitionRegistry([refreshingBuff]);
        var effects = new EffectContainer(tags, attrs, registry);

        var s1 = new GrantSource("S1");
        var r1 = effects.ApplyEffect("Effect.Refreshing", s1, EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(2)));
        Assert.True(r1.IsSuccess);
        Assert.Equal(30.0, attrs.GetCurrentValue("ATK").Value);

        // Throw during second apply: stack 1's RemainingSteps must remain 2 (not refreshed to 6) and no 2nd instance created.
        policy.ShouldThrow = true;
        Assert.Throws<InvalidOperationException>(() =>
            effects.ApplyEffect("Effect.Refreshing", new GrantSource("S2"), EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(6))));

        Assert.Equal(1, effects.ActiveEffectCount);
        Assert.Equal(1, effects.EffectiveEffectCount);
        Assert.Equal(30.0, attrs.GetCurrentValue("ATK").Value);
        Assert.True(tags.HasTag(buffTag));
        Assert.True(effects.TryGetEffect(r1.Handle, out var afterFailedApply));
        Assert.Equal(2, afterFailedApply.RemainingSteps);

        // Throw during Revoke and RevokeBySource: stack 1 must remain alive, effective, and mounted!
        Assert.Throws<InvalidOperationException>(() => effects.Revoke(r1.Handle));
        Assert.Throws<InvalidOperationException>(() => effects.RevokeBySource(s1));

        Assert.Equal(1, effects.ActiveEffectCount);
        Assert.Equal(1, effects.EffectiveEffectCount);
        Assert.Equal(30.0, attrs.GetCurrentValue("ATK").Value);
        Assert.True(tags.HasTag(buffTag));
        Assert.True(effects.TryGetEffect(r1.Handle, out var afterFailedRevoke));
        Assert.True(afterFailedRevoke.IsEffective);

        // Disable throw -> revoke succeeds cleanly.
        policy.ShouldThrow = false;
        Assert.True(effects.Revoke(r1.Handle).IsSuccess);
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Equal(20.0, attrs.GetCurrentValue("ATK").Value);
        Assert.False(tags.HasTag(buffTag));
    }

    private sealed class ThrowingClampPolicy(string failingAttributeId) : IAttributeClampPolicy
    {
        public bool ShouldThrow { get; set; }

        public double Clamp(in AttributeClampContext context)
        {
            if (ShouldThrow && string.Equals(context.Definition.AttributeId, failingAttributeId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Simulated clamp failure on {failingAttributeId}.");
            }

            return context.ClampedValue;
        }
    }
}
