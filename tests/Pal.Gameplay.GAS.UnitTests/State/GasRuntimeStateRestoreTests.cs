using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GasRuntimeStateRestoreTests
{
    private static readonly GameplayTag TagEquipPlate = GameplayTag.Parse("Equip.Armor.Plate");
    private static readonly GameplayTag TagBuffFocus = GameplayTag.Parse("Status.Buff.Focus");
    private static readonly GameplayTag TagDebuffPoison = GameplayTag.Parse("Status.Debuff.Poison");
    private static readonly GameplayTag TagCooldownFireball = GameplayTag.Parse("Cooldown.Fireball");

    private static AbilitySystemDefinition CreateRpgDefinition(IAttributeClampPolicy? clampPolicy = null)
    {
        var attrs = new AttributeSetDefinition(
        [
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("MP", defaultBaseValue: 50.0, minValue: 0.0),
            new AttributeDefinition("Attack", defaultBaseValue: 20.0, minValue: 0.0),
        ]);

        var instantHeal = new EffectDefinition(
            effectId: "Effect.InstantHeal",
            durationType: EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(25.0), AttributeModifierOp.Add)]);

        var poisonImmediate = new EffectDefinition(
            effectId: "Effect.PoisonImmediate",
            durationType: EffectDurationType.Duration,
            durationSteps: 4,
            grantedTags: [TagDebuffPoison],
            periodic: new EffectPeriodicSpec(
                periodSteps: 2,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-10.0), AttributeModifierOp.Add)],
                executePeriodicOnApplication: true));

        var armorAura = new EffectDefinition(
            effectId: "Effect.ArmorAura",
            durationType: EffectDurationType.Infinite,
            modifiers: [new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(30.0))],
            grantedTags: [TagEquipPlate],
            maxStacks: 1,
            refreshDuration: false);

        var focusBuff = new EffectDefinition(
            effectId: "Effect.Focus",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("Attack", AttributeModifierOp.Add, EffectMagnitude.Constant(8.0))],
            grantedTags: [TagBuffFocus],
            maxStacks: 1,
            refreshDuration: false);

        var cooldownEffect = new EffectDefinition(
            effectId: "Effect.Cooldown.Fireball",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [TagCooldownFireball]);

        var fireball = new AbilityDefinition(
            abilityId: "Ability.Fireball",
            activationQuery: GameplayTagQuery.NoTags([TagCooldownFireball]),
            costs: [new AbilityCost("MP", 15.0)],
            cooldownEffectId: "Effect.Cooldown.Fireball",
            selfEffects: ["Effect.Focus"]);

        var guard = new AbilityDefinition("Ability.Guard");

        Assert.True(GasDefinitionRegistry.TryCreate(
            [instantHeal, poisonImmediate, armorAura, focusBuff, cooldownEffect],
            [fireball, guard],
            out var registry,
            out _));

        return new AbilitySystemDefinition(attrs, clampPolicy, registry: registry);
    }

    private static GasRuntimeStateSnapshot? CreateInvalidSnapshot(string caseName)
    {
        var validSrc = new GrantSource("src.valid", "Buff");

        return caseName switch
        {
            "NullSnapshot" => null,
            "UnknownAttribute" => new GasRuntimeStateSnapshot(attributeBaseValues: [new AttributeBaseValueSnapshot("Luck", 10.0)]),
            "DuplicateAttributeCaseInsensitive" => new GasRuntimeStateSnapshot(attributeBaseValues:
            [
                new AttributeBaseValueSnapshot("HP", 80.0),
                new AttributeBaseValueSnapshot("hp", 90.0),
            ]),
            "NaNBaseValue" => new GasRuntimeStateSnapshot(attributeBaseValues: [new AttributeBaseValueSnapshot("HP", double.NaN)]),
            "PositiveInfinityBaseValue" => new GasRuntimeStateSnapshot(attributeBaseValues: [new AttributeBaseValueSnapshot("HP", double.PositiveInfinity)]),
            "NegativeInfinityBaseValue" => new GasRuntimeStateSnapshot(attributeBaseValues: [new AttributeBaseValueSnapshot("HP", double.NegativeInfinity)]),
            "InvalidDirectTag" => new GasRuntimeStateSnapshot(directTagGrants: [new DirectTagGrantSnapshot(default, validSrc)]),
            "InvalidDirectTagSource" => new GasRuntimeStateSnapshot(directTagGrants: [new DirectTagGrantSnapshot(TagBuffFocus, default)]),
            "UnknownDirectModifierAttribute" => new GasRuntimeStateSnapshot(directAttributeModifiers: [new DirectAttributeModifierSnapshot("Luck", AttributeModifierOp.Add, 5.0, 0, validSrc)]),
            "InvalidDirectModifierOp" => new GasRuntimeStateSnapshot(directAttributeModifiers: [new DirectAttributeModifierSnapshot("Attack", (AttributeModifierOp)99, 5.0, 0, validSrc)]),
            "NaNDirectModifierMagnitude" => new GasRuntimeStateSnapshot(directAttributeModifiers: [new DirectAttributeModifierSnapshot("Attack", AttributeModifierOp.Add, double.NaN, 0, validSrc)]),
            "InvalidDirectModifierSource" => new GasRuntimeStateSnapshot(directAttributeModifiers: [new DirectAttributeModifierSnapshot("Attack", AttributeModifierOp.Add, 5.0, 0, default)]),
            "NullActiveEffectEntry" => new GasRuntimeStateSnapshot(activeEffects: [null!]),
            "InvalidActiveEffectSource" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(default, "Effect.Focus", false, 2, 0)]),
            "UnknownActiveEffectId" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.DoesNotExist", false, 2, 0)]),
            "InstantEffectInActiveEffects" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.InstantHeal", false, 1, 0)]),
            "InfiniteEffectWithRemainingStepsZero" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.ArmorAura", true, 0, 0)]),
            "InfiniteEffectWithRemainingStepsPositive" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.ArmorAura", true, 3, 0)]),
            "FiniteEffectWithNullRemainingSteps" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.Focus", false, null, 0)]),
            "FiniteEffectWithZeroRemainingSteps" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.Focus", false, 0, 0)]),
            "FiniteEffectWithNegativeRemainingSteps" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.Focus", false, -2, 0)]),
            "NegativePeriodElapsedSteps" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.PoisonImmediate", false, 3, -1)]),
            "PeriodElapsedStepsEqualsPeriodSteps" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.PoisonImmediate", false, 3, 2)]),
            "NonZeroPeriodElapsedOnNonPeriodicEffect" => new GasRuntimeStateSnapshot(activeEffects: [new ActiveEffectInstanceSnapshot(validSrc, "Effect.Focus", false, 2, 1)]),
            "ResolvedPeriodicChangesOnNonPeriodicEffect" => new GasRuntimeStateSnapshot(activeEffects:
            [
                new ActiveEffectInstanceSnapshot(
                    validSrc,
                    "Effect.Focus",
                    false,
                    2,
                    0,
                    resolvedPeriodicChanges: [new ResolvedBaseValueChange("HP", AttributeModifierOp.Add, -1.0)]),
            ]),
            "DefaultInvalidResolvedModifierInActiveEffect" => new GasRuntimeStateSnapshot(activeEffects:
            [
                new ActiveEffectInstanceSnapshot(
                    validSrc,
                    "Effect.Focus",
                    false,
                    2,
                    0,
                    resolvedModifiers: [default]),
            ]),
            "UnknownAttributeInEffectResolvedModifier" => new GasRuntimeStateSnapshot(activeEffects:
            [
                new ActiveEffectInstanceSnapshot(
                    validSrc,
                    "Effect.Focus",
                    false,
                    2,
                    0,
                    resolvedModifiers: [new AttributeModifier("Luck", AttributeModifierOp.Add, 5.0)]),
            ]),
            "DefaultInvalidResolvedPeriodicChangeInActiveEffect" => new GasRuntimeStateSnapshot(activeEffects:
            [
                new ActiveEffectInstanceSnapshot(
                    validSrc,
                    "Effect.PoisonImmediate",
                    false,
                    2,
                    0,
                    resolvedPeriodicChanges: [default]),
            ]),
            "UnknownAttributeInEffectResolvedPeriodicChange" => new GasRuntimeStateSnapshot(activeEffects:
            [
                new ActiveEffectInstanceSnapshot(
                    validSrc,
                    "Effect.PoisonImmediate",
                    false,
                    2,
                    0,
                    resolvedPeriodicChanges: [new ResolvedBaseValueChange("Luck", AttributeModifierOp.Add, -5.0)]),
            ]),
            "UnknownAbilityId" => new GasRuntimeStateSnapshot(abilityGrants: [new AbilityGrantSnapshot("Ability.Missing", validSrc)]),
            "InvalidAbilityGrantSource" => new GasRuntimeStateSnapshot(abilityGrants: [new AbilityGrantSnapshot("Ability.Fireball", default)]),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown invalid snapshot case."),
        };
    }

    [Theory]
    [InlineData("NullSnapshot")]
    [InlineData("UnknownAttribute")]
    [InlineData("DuplicateAttributeCaseInsensitive")]
    [InlineData("NaNBaseValue")]
    [InlineData("PositiveInfinityBaseValue")]
    [InlineData("NegativeInfinityBaseValue")]
    [InlineData("InvalidDirectTag")]
    [InlineData("InvalidDirectTagSource")]
    [InlineData("UnknownDirectModifierAttribute")]
    [InlineData("InvalidDirectModifierOp")]
    [InlineData("NaNDirectModifierMagnitude")]
    [InlineData("InvalidDirectModifierSource")]
    [InlineData("NullActiveEffectEntry")]
    [InlineData("InvalidActiveEffectSource")]
    [InlineData("UnknownActiveEffectId")]
    [InlineData("InstantEffectInActiveEffects")]
    [InlineData("InfiniteEffectWithRemainingStepsZero")]
    [InlineData("InfiniteEffectWithRemainingStepsPositive")]
    [InlineData("FiniteEffectWithNullRemainingSteps")]
    [InlineData("FiniteEffectWithZeroRemainingSteps")]
    [InlineData("FiniteEffectWithNegativeRemainingSteps")]
    [InlineData("NegativePeriodElapsedSteps")]
    [InlineData("PeriodElapsedStepsEqualsPeriodSteps")]
    [InlineData("NonZeroPeriodElapsedOnNonPeriodicEffect")]
    [InlineData("ResolvedPeriodicChangesOnNonPeriodicEffect")]
    [InlineData("DefaultInvalidResolvedModifierInActiveEffect")]
    [InlineData("UnknownAttributeInEffectResolvedModifier")]
    [InlineData("DefaultInvalidResolvedPeriodicChangeInActiveEffect")]
    [InlineData("UnknownAttributeInEffectResolvedPeriodicChange")]
    [InlineData("UnknownAbilityId")]
    [InlineData("InvalidAbilityGrantSource")]
    public void RestoreState_InvalidSnapshot_ReturnsInvalidSnapshotWithZeroMutationAndZeroEvents(string caseName)
    {
        var invalidSnapshot = CreateInvalidSnapshot(caseName);
        var system = new AbilitySystem("hero.1", CreateRpgDefinition());
        var existingSrc = new GrantSource("existing.1", "Buff");

        Assert.True(system.Attributes.SetBaseValue("HP", 77.0).IsSuccess);
        var tagGrant = system.Tags.Grant(TagBuffFocus, existingSrc);
        var modGrant = system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 6.0, existingSrc);
        var effGrant = system.Effects.ApplyEffect("Effect.Focus", existingSrc);
        var abilGrant = system.Abilities.GrantAbility("Ability.Guard", existingSrc);
        Assert.True(tagGrant.IsSuccess && modGrant.IsSuccess && effGrant.IsSuccess && abilGrant.IsSuccess);

        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        system.Attributes.AttributeChanged += attrEvents.Add;
        system.Tags.TagChanged += tagEvents.Add;

        var callbackInvoked = false;
        var result = system.RestoreState(invalidSnapshot!, _ => callbackInvoked = true);

        Assert.True(result.IsFailure);
        Assert.Equal(GasFailureReason.InvalidSnapshot, result.FailureReason);
        Assert.False(callbackInvoked);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);

        // Pre-existing state is 100% untouched
        Assert.Equal(77.0, system.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(34.0, system.Attributes.GetCurrentValue("Attack").Value); // 20 + 6 (direct) + 8 (Effect.Focus)
        Assert.Equal(2, system.Tags.GetTagCount(TagBuffFocus)); // 1 direct + 1 derived
        Assert.Equal(1, system.Effects.ActiveEffectCount);
        Assert.True(system.Abilities.HasAbility("Ability.Guard"));
        Assert.True(system.TryGetGrant(tagGrant.Handle, out _));
        Assert.True(system.TryGetGrant(modGrant.Handle, out _));
        Assert.True(system.TryGetGrant(effGrant.Handle, out _));
        Assert.True(system.TryGetGrant(abilGrant.Handle, out _));
    }

    [Fact]
    public void RestoreState_WithRebuildExternalGrantsInSingleBatch_PreservesOverNakedMaxHpWithoutDoubleStackingOrReplayingSideEffects()
    {
        var def = CreateRpgDefinition();
        var original = new AbilitySystem("hero.1", def);

        var ring = new GrantSource("equip.ring", "Equipment");
        var armor = new GrantSource("equip.armor", "Equipment");
        var innate = new GrantSource("innate.mage", "Progression");
        var enemy = new GrantSource("enemy.viper", "Debuff");

        // Equip ring (+20 MaxHP direct modifier) + armor (+30 MaxHP via Infinite effect + TagEquipPlate + Guard ability) => MaxHP = 150
        void RebuildEquipment(AbilitySystem target)
        {
            Assert.True(target.Attributes.AddModifier("MaxHP", AttributeModifierOp.Add, 20.0, ring).IsSuccess);
            Assert.True(target.Effects.ApplyEffect("Effect.ArmorAura", armor).IsSuccess);
            Assert.True(target.Abilities.GrantAbility("Ability.Guard", armor).IsSuccess);
        }

        RebuildEquipment(original);
        Assert.Equal(150.0, original.Attributes.GetCurrentValue("MaxHP").Value);

        // Heal to 150, apply immediate-tick poison (ticks -10 immediately on application -> HP = 140),
        // cast Fireball (pays 15 MP -> MP = 35, applies 2-step cooldown + 3-step Focus)
        Assert.True(original.Attributes.SetBaseValue("HP", 150.0).IsSuccess);
        Assert.True(original.Effects.ApplyEffect("Effect.PoisonImmediate", enemy).IsSuccess);
        Assert.Equal(140.0, original.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(140.0, original.Attributes.GetCurrentValue("HP").Value);

        Assert.True(original.Abilities.GrantAbility("Ability.Fireball", innate).IsSuccess);
        var castResult = original.Abilities.ActivateAbility("Ability.Fireball");
        Assert.True(castResult.IsSuccess);
        Assert.Equal(35.0, original.Attributes.GetBaseValue("MP").Value);

        // Export excluding Equipment category
        var snapshot = original.ExportState(new GasStateExportOptions(["Equipment"]));
        Assert.DoesNotContain(snapshot.DirectAttributeModifiers, m => m.Source.Category == "Equipment");
        Assert.DoesNotContain(snapshot.ActiveEffects, e => e.Source.Category == "Equipment");
        Assert.DoesNotContain(snapshot.AbilityGrants, a => a.Source.Category == "Equipment");

        // Restore into a brand-new AbilitySystem (naked MaxHP = 100!)
        var restored = new AbilitySystem("hero.1", def);
        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        restored.Attributes.AttributeChanged += attrEvents.Add;
        restored.Tags.TagChanged += tagEvents.Add;

        var restoreResult = restored.RestoreState(snapshot, RebuildEquipment);
        Assert.True(restoreResult.IsSuccess);

        // HP = 140 preserved intact (NOT truncated to naked 100 or intermediate ring-only 120!)
        Assert.Equal(150.0, restored.Attributes.GetCurrentValue("MaxHP").Value);
        Assert.Equal(140.0, restored.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(140.0, restored.Attributes.GetCurrentValue("HP").Value);

        // Fireball cost (15 MP) was NOT deducted a second time, and PoisonImmediate ExecutePeriodicOnApplication did NOT tick again!
        Assert.Equal(35.0, restored.Attributes.GetBaseValue("MP").Value);
        Assert.Equal(28.0, restored.Attributes.GetCurrentValue("Attack").Value); // 20 + 8 (Focus)

        // Equipment grants appear exactly ONCE (no double-stacking)
        Assert.Equal(1, restored.Tags.GetTagCount(TagEquipPlate));
        Assert.Single(restored.Effects.GetEffectsByCategory("Equipment"));
        Assert.Single(restored.Abilities.GetAbilityGrants("Ability.Guard"));
        Assert.True(restored.Tags.HasTag(TagCooldownFireball));
        Assert.True(restored.Tags.HasTag(TagDebuffPoison));
        Assert.True(restored.Tags.HasTag(TagBuffFocus));

        // Single folded notification pass: at most one event per changed attribute
        Assert.Equal(attrEvents.Count, attrEvents.Select(e => e.AttributeId).Distinct().Count());
        Assert.All(attrEvents, e => Assert.Equal(AttributeChangeReason.BatchCommitted, e.Reason));
    }

    [Fact]
    public void RestoreState_KeepsGrantHandlesStrictlyMonotonicAcrossRestores()
    {
        var def = CreateRpgDefinition();
        var system = new AbilitySystem("hero.1", def);
        var src = new GrantSource("buff.1", "Buff");

        var oldTagHandle = system.Tags.Grant(TagBuffFocus, src).Handle;
        var oldModHandle = system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 5.0, src).Handle;
        var oldEffHandle = system.Effects.ApplyEffect("Effect.Focus", src).Handle;
        var oldAbilHandle = system.Abilities.GrantAbility("Ability.Guard", src).Handle;
        var maxOldHandle = new[] { oldTagHandle, oldModHandle, oldEffHandle, oldAbilHandle }.Max();

        var snapshot = system.ExportState();
        Assert.True(system.RestoreState(snapshot).IsSuccess);

        // All newly minted handles must be strictly greater than all pre-restore handles
        var newGrants = system.GetActiveGrants();
        Assert.All(newGrants.TagGrants, g => Assert.True(g.Handle > maxOldHandle));
        Assert.All(newGrants.AttributeModifiers, m => Assert.True(m.Handle > maxOldHandle));
        Assert.All(newGrants.Effects, e => Assert.True(e.Handle > maxOldHandle));
        Assert.All(newGrants.AbilityGrants, a => Assert.True(a.Handle > maxOldHandle));

        // Stale pre-restore handles cannot revoke newly restored grants
        Assert.Equal(GasFailureReason.InvalidHandle, system.Revoke(oldTagHandle).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, system.Revoke(oldModHandle).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, system.Revoke(oldEffHandle).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, system.Revoke(oldAbilHandle).FailureReason);
        Assert.Equal(4, system.ActiveGrantCount);
    }

    [Fact]
    public void RestoreState_WhenRebuildCallbackOrClampPolicyThrows_RollsBackAllContainersCleanlyWithZeroEvents()
    {
        var policy = new ThrowingClampPolicy();
        var def = CreateRpgDefinition(policy);
        var system = new AbilitySystem("hero.1", def);
        var src = new GrantSource("orig.1", "Buff");

        Assert.True(system.Attributes.SetBaseValue("HP", 85.0).IsSuccess);
        Assert.True(system.Tags.Grant(TagBuffFocus, src).IsSuccess);
        Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 5.0, src).IsSuccess);
        Assert.True(system.Effects.ApplyEffect("Effect.Focus", src).IsSuccess);
        Assert.True(system.Abilities.GrantAbility("Ability.Guard", src).IsSuccess);

        var targetSnapshot = new GasRuntimeStateSnapshot(
            attributeBaseValues: [new AttributeBaseValueSnapshot("HP", 40.0)],
            abilityGrants: [new AbilityGrantSnapshot("Ability.Fireball", new GrantSource("new.1", "Progression"))]);

        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        system.Attributes.AttributeChanged += attrEvents.Add;
        system.Tags.TagChanged += tagEvents.Add;

        // 1. Throwing rebuildExternalGrants rolls back cleanly (standalone)
        Assert.Throws<InvalidOperationException>(() =>
            system.RestoreState(targetSnapshot, s =>
            {
                s.Tags.Grant(TagEquipPlate, new GrantSource("equip.broken", "Equipment"));
                throw new InvalidOperationException("Simulated external rebuild failure.");
            }));

        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);
        Assert.Equal(85.0, system.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(33.0, system.Attributes.GetCurrentValue("Attack").Value); // 20 + 5 + 8
        Assert.False(system.Tags.HasTag(TagEquipPlate));
        Assert.Equal(2, system.Tags.GetTagCount(TagBuffFocus));
        Assert.Equal(1, system.Effects.ActiveEffectCount);
        Assert.True(system.Abilities.HasAbility("Ability.Guard"));
        Assert.False(system.Abilities.HasAbility("Ability.Fireball"));

        // 2. Throwing IAttributeClampPolicy during unified flush rolls back cleanly
        policy.ShouldThrow = true;
        Assert.Throws<InvalidOperationException>(() => system.RestoreState(targetSnapshot));
        policy.ShouldThrow = false;

        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);
        Assert.Equal(85.0, system.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(33.0, system.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(1, system.Effects.ActiveEffectCount);
        Assert.True(system.Abilities.HasAbility("Ability.Guard"));
        Assert.False(system.Abilities.HasAbility("Ability.Fireball"));

        // 3. Throwing rebuildExternalGrants inside an outer BeginBatch preserves outer batch intact
        using (system.BeginBatch())
        {
            Assert.True(system.Attributes.SetBaseValue("MP", 42.0).IsSuccess);
            Assert.Throws<InvalidOperationException>(() =>
                system.RestoreState(targetSnapshot, _ => throw new InvalidOperationException("Inner failure")));
        }

        Assert.Equal(42.0, system.Attributes.GetBaseValue("MP").Value);
        Assert.Equal(85.0, system.Attributes.GetBaseValue("HP").Value);
        var mpEvent = Assert.Single(attrEvents);
        Assert.Equal("MP", mpEvent.AttributeId);
        Assert.Equal(50.0, mpEvent.OldBaseValue);
        Assert.Equal(42.0, mpEvent.NewBaseValue);
    }

    [Fact]
    public void RestoreState_EmptySnapshot_ResetsAttributesToDefaultsAndClearsAllFourContainers()
    {
        var system = new AbilitySystem("hero.1", CreateRpgDefinition());
        var src = new GrantSource("src.1", "Buff");

        Assert.True(system.Attributes.SetBaseValue("HP", 33.0).IsSuccess);
        Assert.True(system.Tags.Grant(TagBuffFocus, src).IsSuccess);
        Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 10.0, src).IsSuccess);
        Assert.True(system.Effects.ApplyEffect("Effect.Focus", src).IsSuccess);
        Assert.True(system.Abilities.GrantAbility("Ability.Guard", src).IsSuccess);

        var result = system.RestoreState(GasRuntimeStateSnapshot.Empty);
        Assert.True(result.IsSuccess);
        Assert.Equal(100.0, system.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(20.0, system.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(0, system.ActiveGrantCount);
        Assert.Equal(0, system.Tags.ActiveGrantCount);
        Assert.Equal(0, system.Attributes.ActiveModifierCount);
        Assert.Equal(0, system.Effects.ActiveEffectCount);
        Assert.Equal(0, system.Abilities.ActiveGrantCount);
    }

    [Fact]
    public void RestoreState_WithoutRebuildingEquipment_ClampsOverNakedMaxHpOnBatchExit_AndSuppressesNetZeroNotifications()
    {
        var def = CreateRpgDefinition();
        var system = new AbilitySystem("hero.1", def);
        var srcBuff = new GrantSource("buff.1", "Buff");

        // Pre-existing state has TagBuffFocus and Attack = 20
        Assert.True(system.Tags.Grant(TagBuffFocus, srcBuff).IsSuccess);

        // Snapshot has HP = 140 (from previously equipped state), Attack = 20 (unchanged), TagBuffFocus (unchanged)
        var snapshot = new GasRuntimeStateSnapshot(
            attributeBaseValues:
            [
                new AttributeBaseValueSnapshot("MaxHP", 100.0),
                new AttributeBaseValueSnapshot("HP", 140.0),
                new AttributeBaseValueSnapshot("MP", 50.0),
                new AttributeBaseValueSnapshot("Attack", 20.0),
            ],
            directTagGrants: [new DirectTagGrantSnapshot(TagBuffFocus, srcBuff)]);

        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        system.Attributes.AttributeChanged += attrEvents.Add;
        system.Tags.TagChanged += tagEvents.Add;

        // Restore WITHOUT rebuilding equipment: MaxHP stays 100, so HP clamps to 100 (net change from 100 -> 100 is zero!)
        Assert.True(system.RestoreState(snapshot).IsSuccess);

        Assert.Equal(100.0, system.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(100.0, system.Attributes.GetCurrentValue("HP").Value);
        Assert.True(system.Tags.HasTag(TagBuffFocus));
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);
    }

    [Fact]
    public void RestoreState_PreservesCrossEffectOriginalOrder_ForSamePriorityOverrideModifiers()
    {
        var attrs = new AttributeSetDefinition(
        [
            new AttributeDefinition("Attack", defaultBaseValue: 20.0, minValue: 0.0),
        ]);

        var overrideA = new EffectDefinition(
            effectId: "Effect.OverrideA",
            durationType: EffectDurationType.Duration,
            durationSteps: 5,
            modifiers:
            [
                new EffectModifierSpec(
                    "Attack",
                    AttributeModifierOp.Override,
                    EffectMagnitude.FromParameter("Value"),
                    priority: 10),
            ]);

        var overrideB = new EffectDefinition(
            effectId: "Effect.OverrideB",
            durationType: EffectDurationType.Duration,
            durationSteps: 5,
            modifiers:
            [
                new EffectModifierSpec(
                    "Attack",
                    AttributeModifierOp.Override,
                    EffectMagnitude.FromParameter("Value"),
                    priority: 10),
            ]);

        var registry = new GasDefinitionRegistry([overrideA, overrideB]);
        var def = new AbilitySystemDefinition(attrs, registry: registry);

        // Interleave Effect.OverrideA -> Effect.OverrideB -> Effect.OverrideA with identical Priority = 10:
        // Grant order: A1 (50) < B1 (80) < A2 (60).
        // Grouping by EffectId during restore would mount A1, A2 before B1 (making B1=80 win incorrectly).
        var original = new AbilitySystem("hero.override", def);
        var srcA1 = new GrantSource("src.a1", "Buff");
        var srcB1 = new GrantSource("src.b1", "Buff");
        var srcA2 = new GrantSource("src.a2", "Buff");

        Assert.True(original.Effects.ApplyEffect("Effect.OverrideA", srcA1, EffectApplyOptions.WithParameters([new("Value", 50.0)])).IsSuccess);
        Assert.True(original.Effects.ApplyEffect("Effect.OverrideB", srcB1, EffectApplyOptions.WithParameters([new("Value", 80.0)])).IsSuccess);
        Assert.Equal(80.0, original.Attributes.GetCurrentValue("Attack").Value);

        // Snapshot 1: [A1(50), B1(80)] => B1 wins (80)
        var snap1 = original.ExportState();
        var restored1 = new AbilitySystem("hero.override", def);
        Assert.True(restored1.RestoreState(snap1).IsSuccess);
        Assert.Equal(80.0, restored1.Attributes.GetCurrentValue("Attack").Value);

        // Apply A2 (60) after B1 (80): now A2 wins (60)
        Assert.True(original.Effects.ApplyEffect("Effect.OverrideA", srcA2, EffectApplyOptions.WithParameters([new("Value", 60.0)])).IsSuccess);
        Assert.Equal(60.0, original.Attributes.GetCurrentValue("Attack").Value);

        // Snapshot 2: [A1(50), B1(80), A2(60)] => A2 wins (60)
        var snap2 = original.ExportState();
        var restored2 = new AbilitySystem("hero.override", def);
        Assert.True(restored2.RestoreState(snap2).IsSuccess);
        Assert.Equal(60.0, restored2.Attributes.GetCurrentValue("Attack").Value);

        // Revoking A2 on both original and restored2 must fall back identically to B1 (80)
        Assert.True(original.RevokeBySource(srcA2).IsSuccess);
        Assert.True(restored2.RevokeBySource(srcA2).IsSuccess);
        Assert.Equal(80.0, original.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(80.0, restored2.Attributes.GetCurrentValue("Attack").Value);
    }

    [Fact]
    public void RestoreState_RejectsInvalidEffectDefinitionInvariantsAndAsymmetricPeriodicSnapshot_WithZeroMutation()
    {
        var attrs = new AttributeSetDefinition(
        [
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0),
        ]);

        var badMaxStacksZero = new EffectDefinition(
            effectId: "Effect.BadStacksZero",
            durationType: EffectDurationType.Infinite,
            maxStacks: 0);
        var badMaxStacksNegative = new EffectDefinition(
            effectId: "Effect.BadStacksNegative",
            durationType: EffectDurationType.Infinite,
            maxStacks: -2);
        var invalidGrantedTag = new EffectDefinition(
            effectId: "Effect.InvalidGrantedTag",
            durationType: EffectDurationType.Infinite,
            grantedTags: [default]);
        var emptyPeriodicDef = new EffectDefinition(
            effectId: "Effect.EmptyPeriodicDef",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            periodic: new EffectPeriodicSpec(periodSteps: 1, changes: []));
        var validPeriodicDef = new EffectDefinition(
            effectId: "Effect.ValidPeriodic",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-5.0), AttributeModifierOp.Add)]));

        var registry = new GasDefinitionRegistry(
        [
            badMaxStacksZero,
            badMaxStacksNegative,
            invalidGrantedTag,
            emptyPeriodicDef,
            validPeriodicDef,
        ]);
        var system = new AbilitySystem("hero.invariants", new AbilitySystemDefinition(attrs, registry: registry));

        var keepSource = new GrantSource("keep.1", "Buff");
        Assert.True(system.Attributes.SetBaseValue("HP", 65.0).IsSuccess);
        var keptTag = system.Tags.Grant(TagBuffFocus, keepSource);
        Assert.True(keptTag.IsSuccess);

        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        system.Attributes.AttributeChanged += attrEvents.Add;
        system.Tags.TagChanged += tagEvents.Add;

        var src = new GrantSource("snap.1", "Buff");
        GasRuntimeStateSnapshot[] invalidSnapshots =
        [
            new(activeEffects: [new ActiveEffectInstanceSnapshot(src, "Effect.BadStacksZero", true, null, 0)]),
            new(activeEffects: [new ActiveEffectInstanceSnapshot(src, "Effect.BadStacksNegative", true, null, 0)]),
            new(activeEffects: [new ActiveEffectInstanceSnapshot(src, "Effect.InvalidGrantedTag", true, null, 0)]),
            new(activeEffects: [new ActiveEffectInstanceSnapshot(src, "Effect.EmptyPeriodicDef", false, 2, 0)]),
            new(activeEffects: [new ActiveEffectInstanceSnapshot(src, "Effect.ValidPeriodic", false, 2, 0, resolvedPeriodicChanges: [])]),
        ];

        foreach (var badSnapshot in invalidSnapshots)
        {
            var result = system.RestoreState(badSnapshot);
            Assert.True(result.IsFailure);
            Assert.Equal(GasFailureReason.InvalidSnapshot, result.FailureReason);
        }

        // Zero exception, zero events, and pre-existing state is completely untouched
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);
        Assert.Equal(65.0, system.Attributes.GetBaseValue("HP").Value);
        Assert.True(system.Tags.TryGetGrant(keptTag.Handle, out _));
        Assert.Equal(1, system.ActiveGrantCount);
    }

    private sealed class ThrowingClampPolicy : IAttributeClampPolicy
    {
        public bool ShouldThrow { get; set; }

        public double Clamp(in AttributeClampContext context)
        {
            if (ShouldThrow)
            {
                throw new InvalidOperationException("Simulated clamp policy failure.");
            }

            return context.ClampedValue;
        }
    }
}
