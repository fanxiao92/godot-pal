using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

/// <summary>
/// Complete 6-scenario black-box public contract acceptance suite for Spec #815 (GAS 2/3) and
/// Ticket #820. Pure in-memory, zero copyrighted assets, exercising only public APIs of
/// <see cref="Pal.Gameplay.GAS"/>.
/// </summary>
public sealed class Gas2EndToEndContractAcceptanceTests
{
    private static readonly GameplayTag TagBuffEmpower = GameplayTag.Parse("Status.Buff.Empower");
    private static readonly GameplayTag TagBuffShield = GameplayTag.Parse("Status.Buff.Shield");
    private static readonly GameplayTag TagBuffImmunePoison = GameplayTag.Parse("Status.Buff.ImmunePoison");
    private static readonly GameplayTag TagDebuffPoison = GameplayTag.Parse("Status.Debuff.Poison");
    private static readonly GameplayTag TagDebuffSilence = GameplayTag.Parse("Status.Debuff.Silence");
    private static readonly GameplayTag TagEffectDebuffPoison = GameplayTag.Parse("Effect.Debuff.Poison");
    private static readonly GameplayTag TagEffectCleanse = GameplayTag.Parse("Effect.Cleanse.Antidote");
    private static readonly GameplayTag TagCooldownSharedFire = GameplayTag.Parse("Cooldown.School.Fire");
    private static readonly GameplayTag TagEquipPlate = GameplayTag.Parse("Equip.Armor.Plate");

    private static AttributeSetDefinition CreateStandardAttributes() => new(
    [
        new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
        new AttributeDefinition("MP", defaultBaseValue: 50.0, minValue: 0.0),
        new AttributeDefinition("Attack", defaultBaseValue: 20.0, minValue: 0.0),
        new AttributeDefinition("Defense", defaultBaseValue: 10.0, minValue: 0.0),
    ]);

    private static ObservableStepState CaptureObservableState(AbilitySystem system)
    {
        var attributes = system.Attributes.Definition.Attributes
            .Select(def => (
                def.AttributeId,
                Base: system.Attributes.GetBaseValue(def.AttributeId).Value,
                Current: system.Attributes.GetCurrentValue(def.AttributeId).Value))
            .ToArray();

        var tags = system.Tags.GetActiveTags()
            .Select(tag => (tag.Value, Count: system.Tags.GetTagCount(tag)))
            .ToArray();

        var effects = system.Effects.GetActiveEffects()
            .Select(e => (
                e.Source,
                e.EffectId,
                e.IsInfinite,
                e.RemainingSteps,
                e.PeriodElapsedSteps,
                e.IsEffective))
            .ToArray();

        var abilities = system.Abilities.GetGrantedAbilities()
            .Select(a => a.AbilityId)
            .ToArray();

        return new ObservableStepState(attributes, tags, effects, abilities);
    }

    // =========================================================================
    // Scenario 1: 「双来源、一份加成、一次恢复」(#763 / #785 / #820 Golden Acceptance)
    // =========================================================================

    [Fact]
    public void Scenario1_DualSourceSingleBonusSingleRestore_MatchesUninterruptedExecutionStepByStep()
    {
        var attrs = CreateStandardAttributes();

        var empower = new EffectDefinition(
            effectId: "Effect.Empower",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("Attack", AttributeModifierOp.Add, EffectMagnitude.Constant(15.0))],
            grantedTags: [TagBuffEmpower],
            maxStacks: 1,
            refreshDuration: false);

        Assert.True(GasDefinitionRegistry.TryCreate([empower], [], out var registry, out _));
        var definition = new AbilitySystemDefinition(attrs, registry: registry);

        var sourceA = new GrantSource("aura.permanent_banner", "Aura");
        var sourceB = new GrantSource("potion.empower_3step", "Consumable");

        var uninterrupted = new AbilitySystem("hero.continuous", definition);
        var restoredPath = new AbilitySystem("hero.restored", definition);

        // Step 0: Both receive A (permanent) and B (3 steps) on the same MaxStacks = 1, RefreshDuration = false effect
        foreach (var sys in new[] { uninterrupted, restoredPath })
        {
            var grantA = sys.Effects.ApplyEffect(
                "Effect.Empower",
                sourceA,
                EffectApplyOptions.WithDuration(EffectDurationOverride.Infinite));
            var grantB = sys.Effects.ApplyEffect(
                "Effect.Empower",
                sourceB,
                EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(3)));

            Assert.True(grantA.IsSuccess && grantA.IsEffective);
            Assert.True(grantB.IsSuccess && !grantB.IsEffective);

            // Both alive, only 1 copy effective -> Attack = 20 + 15 = 35 (NOT 50)
            Assert.Equal(2, sys.Effects.ActiveEffectCount);
            Assert.Equal(1, sys.Effects.EffectiveEffectCount);
            Assert.Equal(35.0, sys.Attributes.GetCurrentValue("Attack").Value);
            Assert.Equal(1, sys.Tags.GetTagCount(TagBuffEmpower));

            // Revoke A -> B seamlessly promotes with full 3 steps remaining
            var revokeA = sys.RevokeBySource(sourceA);
            Assert.True(revokeA.IsSuccess);
            Assert.Equal(1, sys.Effects.ActiveEffectCount);
            Assert.Equal(1, sys.Effects.EffectiveEffectCount);
            Assert.Equal(35.0, sys.Attributes.GetCurrentValue("Attack").Value);
            Assert.Equal(1, sys.Tags.GetTagCount(TagBuffEmpower));
            var promoted = Assert.Single(sys.Effects.GetActiveEffects());
            Assert.Equal(sourceB, promoted.Source);
            Assert.True(promoted.IsEffective);
            Assert.Equal(3, promoted.RemainingSteps);

            // Advance 1 step -> still effective, 2 steps remaining
            Assert.True(sys.AdvanceStep(1).IsSuccess);
            var afterStep1 = Assert.Single(sys.Effects.GetActiveEffects());
            Assert.True(afterStep1.IsEffective);
            Assert.Equal(2, afterStep1.RemainingSteps);
            Assert.Equal(35.0, sys.Attributes.GetCurrentValue("Attack").Value);
        }

        // Export from restoredPath and restore into a brand-new AbilitySystem instance
        var snapshot = restoredPath.ExportState();
        var freshRestored = new AbilitySystem("hero.restored", definition);
        Assert.True(freshRestored.RestoreState(snapshot).IsSuccess);

        // Immediately after restore: observable state matches uninterrupted 100%
        AssertObservableStatesEqual(
            CaptureObservableState(uninterrupted),
            CaptureObservableState(freshRestored));
        var restoredEffect = Assert.Single(freshRestored.Effects.GetActiveEffects());
        Assert.True(restoredEffect.IsEffective);
        Assert.Equal(2, restoredEffect.RemainingSteps);
        Assert.Equal(35.0, freshRestored.Attributes.GetCurrentValue("Attack").Value);

        // Advance step 2 -> still effective, 1 step remaining; matches uninterrupted
        Assert.True(uninterrupted.AdvanceStep(1).IsSuccess);
        Assert.True(freshRestored.AdvanceStep(1).IsSuccess);
        AssertObservableStatesEqual(
            CaptureObservableState(uninterrupted),
            CaptureObservableState(freshRestored));
        Assert.Equal(1, Assert.Single(freshRestored.Effects.GetActiveEffects()).RemainingSteps);
        Assert.Equal(35.0, freshRestored.Attributes.GetCurrentValue("Attack").Value);

        // Advance step 3 -> expires and returns cleanly to original Attack = 20; matches uninterrupted
        Assert.True(uninterrupted.AdvanceStep(1).IsSuccess);
        Assert.True(freshRestored.AdvanceStep(1).IsSuccess);
        AssertObservableStatesEqual(
            CaptureObservableState(uninterrupted),
            CaptureObservableState(freshRestored));
        Assert.Equal(0, freshRestored.Effects.ActiveEffectCount);
        Assert.Equal(20.0, freshRestored.Attributes.GetCurrentValue("Attack").Value);
        Assert.False(freshRestored.Tags.HasTag(TagBuffEmpower));
    }

    [Fact]
    public void Scenario1_MidCyclePeriodicAndSuppressedStack_ExportRestoreMatchesUninterruptedStepByStep()
    {
        var attrs = CreateStandardAttributes();

        var periodicCurse = new EffectDefinition(
            effectId: "Effect.PeriodicCurse",
            durationType: EffectDurationType.Duration,
            durationSteps: 4,
            modifiers: [new EffectModifierSpec("Attack", AttributeModifierOp.Add, EffectMagnitude.FromParameter("atkDelta"))],
            grantedTags: [TagDebuffPoison],
            periodic: new EffectPeriodicSpec(
                periodSteps: 2,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("tickDamage"), AttributeModifierOp.Add)]),
            maxStacks: 1,
            refreshDuration: false);

        var armorAura = new EffectDefinition(
            effectId: "Effect.ArmorAura",
            durationType: EffectDurationType.Infinite,
            modifiers: [new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(50.0))],
            grantedTags: [TagEquipPlate]);

        var slash = new AbilityDefinition("Ability.Slash");
        Assert.True(GasDefinitionRegistry.TryCreate([periodicCurse, armorAura], [slash], out var registry, out _));
        var definition = new AbilitySystemDefinition(attrs, registry: registry);

        var equipSrc = new GrantSource("equip.armor", "Equipment");
        var curseA = new GrantSource("enemy.curse_a", "Debuff");
        var curseB = new GrantSource("enemy.curse_b", "Debuff");
        var innate = new GrantSource("innate.slash", "Progression");

        void RebuildEquip(AbilitySystem sys)
            => Assert.True(sys.Effects.ApplyEffect("Effect.ArmorAura", equipSrc).IsSuccess);

        var continuous = new AbilitySystem("hero.cont", definition);
        var forked = new AbilitySystem("hero.fork", definition);

        foreach (var sys in new[] { continuous, forked })
        {
            RebuildEquip(sys);
            Assert.True(sys.Attributes.SetBaseValue("HP", 140.0).IsSuccess);
            Assert.True(sys.Abilities.GrantAbility("Ability.Slash", innate).IsSuccess);
            Assert.True(sys.Effects.ApplyEffect(
                "Effect.PeriodicCurse",
                curseA,
                new EffectApplyOptions(
                    parameters:
                    [
                        new KeyValuePair<string, double>("atkDelta", -5.0),
                        new KeyValuePair<string, double>("tickDamage", -8.0),
                    ],
                    durationOverride: EffectDurationOverride.Steps(3))).IsSuccess);
            Assert.True(sys.Effects.ApplyEffect(
                "Effect.PeriodicCurse",
                curseB,
                new EffectApplyOptions(
                    parameters:
                    [
                        new KeyValuePair<string, double>("atkDelta", -3.0),
                        new KeyValuePair<string, double>("tickDamage", -4.0),
                    ],
                    durationOverride: EffectDurationOverride.Steps(5))).IsSuccess);

            // Step 1: curseA advances PeriodElapsedSteps 0 -> 1 (not ticked yet), Remaining 3 -> 2; curseB suppressed Remaining 5 -> 4
            Assert.True(sys.AdvanceStep(1).IsSuccess);
        }

        // Export excluding Equipment at mid-cycle (PeriodElapsedSteps = 1) and restore into fresh instance
        var snapshot = forked.ExportState(new GasStateExportOptions(["Equipment"]));
        var restored = new AbilitySystem("hero.fork", definition);
        Assert.True(restored.RestoreState(snapshot, RebuildEquip).IsSuccess);

        // Compare step-by-step across remaining 5 steps until both curses expire completely
        for (var step = 2; step <= 6; step++)
        {
            var cRes = continuous.AdvanceStep(1);
            var rRes = restored.AdvanceStep(1);
            Assert.Equal(cRes.PeriodicExecutionCount, rRes.PeriodicExecutionCount);
            Assert.Equal(cRes.ExpiredCount, rRes.ExpiredCount);
            var cState = CaptureObservableState(continuous);
            var rState = CaptureObservableState(restored);
            Assert.Equal(cState.Attributes, rState.Attributes);
            Assert.Equal(cState.Tags, rState.Tags);
            Assert.Equal(cState.Abilities, rState.Abilities);
            // Cross-EffectId handle order differs because externally excluded Equipment is rebuilt after snapshot replay;
            // within each EffectId group, relative order and every runtime field must match identically.
            Assert.Equal(
                cState.Effects.OrderBy(e => e.EffectId, StringComparer.Ordinal).ToArray(),
                rState.Effects.OrderBy(e => e.EffectId, StringComparer.Ordinal).ToArray());
        }

        // Verify final state: HP took 1 tick of -8 (step 2 from curseA) + 1 tick of -4 (step 5 from promoted curseB) = 128
        Assert.Equal(128.0, restored.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(150.0, restored.Attributes.GetCurrentValue("MaxHP").Value);
        Assert.Equal(20.0, restored.Attributes.GetCurrentValue("Attack").Value);
        Assert.Single(restored.Effects.GetActiveEffects()); // only permanent armor aura remains
    }

    // =========================================================================
    // Scenario 2: 「四类效果、叠加刷新与离散逻辑步」
    // =========================================================================

    [Fact]
    public void Scenario2_FourEffectKindsStackingRefreshAndDeterministicDiscreteSteps()
    {
        var attrs = CreateStandardAttributes();

        var instantStrike = new EffectDefinition(
            effectId: "Effect.InstantStrike",
            durationType: EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("damage"), AttributeModifierOp.Add)]);

        var poisonCombo = new EffectDefinition(
            effectId: "Effect.PoisonCombo",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [TagEffectDebuffPoison],
            modifiers: [new EffectModifierSpec("Defense", AttributeModifierOp.Add, EffectMagnitude.Constant(-4.0))],
            grantedTags: [TagDebuffPoison],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("dot", defaultValue: -5.0), AttributeModifierOp.Add)]),
            maxStacks: 2,
            refreshDuration: true);

        var ironSkin = new EffectDefinition(
            effectId: "Effect.IronSkin",
            durationType: EffectDurationType.Infinite,
            modifiers: [new EffectModifierSpec("Defense", AttributeModifierOp.Add, EffectMagnitude.Constant(6.0))],
            grantedTags: [TagBuffShield],
            maxStacks: 1,
            refreshDuration: false);

        var periodicSuppressedTest = new EffectDefinition(
            effectId: "Effect.BurnSingleStack",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-7.0), AttributeModifierOp.Add)]),
            maxStacks: 1,
            refreshDuration: false);

        Assert.True(GasDefinitionRegistry.TryCreate(
            [instantStrike, poisonCombo, ironSkin, periodicSuppressedTest],
            [],
            out var registry,
            out _));
        var def = new AbilitySystemDefinition(attrs, registry: registry);

        // 1. Instant permanently modifies BaseValue and creates no active instance
        var sysSingle = new AbilitySystem("hero.single", def);
        var sysBatch = new AbilitySystem("hero.batch", def);
        var src = new GrantSource("combat.1", "Combat");

        foreach (var sys in new[] { sysSingle, sysBatch })
        {
            var hit = sys.Effects.ApplyEffect(
                "Effect.InstantStrike",
                src,
                EffectApplyOptions.WithParameters([new KeyValuePair<string, double>("damage", -12.0)]));
            Assert.True(hit.IsSuccess);
            Assert.Equal(0, sys.Effects.ActiveEffectCount);
            Assert.Equal(88.0, sys.Attributes.GetBaseValue("HP").Value);

            // Duration + ongoing modifier + tag + periodic coexistence (3 steps, period 1 -> ticks 3 times)
            Assert.True(sys.Effects.ApplyEffect(
                "Effect.PoisonCombo",
                src,
                EffectApplyOptions.WithParameters([new KeyValuePair<string, double>("dot", -6.0)])).IsSuccess);
            Assert.Equal(6.0, sys.Attributes.GetCurrentValue("Defense").Value); // 10 - 4
            Assert.True(sys.Tags.HasTag(TagDebuffPoison));
        }

        // AdvanceStep(0) is no-op; AdvanceStep(-1) rejected with InvalidStepCount and zero mutation
        var zeroRes = sysSingle.AdvanceStep(0);
        Assert.True(zeroRes.IsSuccess);
        Assert.Equal(0, zeroRes.StepsAdvanced);
        var negRes = sysSingle.AdvanceStep(-1);
        Assert.True(negRes.IsFailure);
        Assert.Equal(GasFailureReason.InvalidStepCount, negRes.FailureReason);
        Assert.Equal(88.0, sysSingle.Attributes.GetBaseValue("HP").Value);

        // AdvanceStep(3) strictly equals 3 x AdvanceStep(1): 3 ticks of -6 = -18 -> HP = 70 (permanent), Defense restored to 10
        Assert.True(sysSingle.AdvanceStep(1).IsSuccess);
        Assert.True(sysSingle.AdvanceStep(1).IsSuccess);
        Assert.True(sysSingle.AdvanceStep(1).IsSuccess);
        var batchStep = sysBatch.AdvanceStep(3);
        Assert.True(batchStep.IsSuccess);
        Assert.Equal(3, batchStep.PeriodicExecutionCount);
        Assert.Equal(1, batchStep.ExpiredCount);

        AssertObservableStatesEqual(CaptureObservableState(sysSingle), CaptureObservableState(sysBatch));
        Assert.Equal(70.0, sysSingle.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(10.0, sysSingle.Attributes.GetCurrentValue("Defense").Value);
        Assert.False(sysSingle.Tags.HasTag(TagDebuffPoison));

        // 2. RefreshDuration = true refreshes ONLY finite instances (never touches permanent) and caps at MaxStacks = 2
        var refreshSys = new AbilitySystem("hero.refresh", def);
        Assert.True(refreshSys.Effects.ApplyEffect(
            "Effect.PoisonCombo",
            new GrantSource("perm.poison", "Curse"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Infinite)).IsSuccess);
        Assert.True(refreshSys.Effects.ApplyEffect(
            "Effect.PoisonCombo",
            new GrantSource("temp.poison", "Debuff"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(3))).IsSuccess);
        Assert.True(refreshSys.AdvanceStep(2).IsSuccess); // temp remaining -> 1, perm still infinite

        // At MaxStacks = 2: re-applying refreshes finite instance back to 4 without adding a 3rd instance or altering permanent
        var refreshRes = refreshSys.Effects.ApplyEffect(
            "Effect.PoisonCombo",
            new GrantSource("refresh.poison", "Debuff"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(4)));
        Assert.True(refreshRes.IsSuccess);
        Assert.Equal(2, refreshSys.Effects.ActiveEffectCount);
        var activePoisons = refreshSys.Effects.GetActiveEffects();
        Assert.True(activePoisons[0].IsInfinite);
        Assert.Null(activePoisons[0].RemainingSteps);
        Assert.False(activePoisons[1].IsInfinite);
        Assert.Equal(4, activePoisons[1].RemainingSteps);

        // 3. Suppressed instance does NOT tick periodic damage, yet decrements finite steps and expires
        var supSys = new AbilitySystem("hero.suppressed", def);
        Assert.True(supSys.Effects.ApplyEffect(
            "Effect.BurnSingleStack",
            new GrantSource("burn.perm", "Env"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Infinite)).IsSuccess);
        Assert.True(supSys.Effects.ApplyEffect(
            "Effect.BurnSingleStack",
            new GrantSource("burn.temp", "Spell"),
            EffectApplyOptions.WithDuration(EffectDurationOverride.Steps(2))).IsSuccess);

        Assert.Equal(2, supSys.Effects.ActiveEffectCount);
        Assert.Equal(1, supSys.Effects.EffectiveEffectCount);

        // Advance 2 steps: only the 1 effective burn ticks (-7 * 2 = -14 -> HP = 86), while suppressed 2-step burn expires!
        var burnSteps = supSys.AdvanceStep(2);
        Assert.True(burnSteps.IsSuccess);
        Assert.Equal(2, burnSteps.PeriodicExecutionCount);
        Assert.Equal(1, burnSteps.ExpiredCount);
        Assert.Equal(86.0, supSys.Attributes.GetBaseValue("HP").Value);
        Assert.Single(supSys.Effects.GetActiveEffects());
        Assert.True(supSys.Effects.GetActiveEffects()[0].IsInfinite);
    }

    // =========================================================================
    // Scenario 3: 「准入、动态免疫与驱散」
    // =========================================================================

    [Fact]
    public void Scenario3_AdmissionDynamicImmunityAndDispelPipeline()
    {
        var attrs = CreateStandardAttributes();

        var requiresShield = new EffectDefinition(
            effectId: "Effect.ShieldedStrike",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            applicationQuery: GameplayTagQuery.AllTags([TagBuffShield]),
            modifiers: [new EffectModifierSpec("Attack", AttributeModifierOp.Add, EffectMagnitude.Constant(10.0))]);

        var poisonImmunity = new EffectDefinition(
            effectId: "Effect.PoisonImmunity",
            durationType: EffectDurationType.Infinite,
            grantedTags: [TagBuffImmunePoison],
            immunityQuery: GameplayTagQuery.AnyTags([TagEffectDebuffPoison]));

        var poisonWithDispel = new EffectDefinition(
            effectId: "Effect.ToxicPurge",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [TagEffectDebuffPoison],
            grantedTags: [TagDebuffPoison],
            removeEffectsQuery: GameplayTagQuery.AnyTags([TagEffectCleanse]));

        var cleanse = new EffectDefinition(
            effectId: "Effect.Antidote",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            effectTags: [TagEffectCleanse],
            grantedTags: [TagBuffShield],
            removeEffectsQuery: GameplayTagQuery.AnyTags([TagEffectDebuffPoison, TagEffectCleanse]));

        Assert.True(GasDefinitionRegistry.TryCreate(
            [requiresShield, poisonImmunity, poisonWithDispel, cleanse],
            [],
            out var registry,
            out _));

        var system = new AbilitySystem("hero.3", new AbilitySystemDefinition(attrs, registry: registry));
        var src = new GrantSource("battle.3", "Combat");

        // 1. Unmet ApplicationQuery rejected with zero side effects
        var unmet = system.Effects.ApplyEffect("Effect.ShieldedStrike", src);
        Assert.True(unmet.IsFailure);
        Assert.Equal(GasFailureReason.ApplicationRequirementNotMet, unmet.FailureReason);
        Assert.Equal(0, system.Effects.ActiveEffectCount);
        Assert.Equal(20.0, system.Attributes.GetCurrentValue("Attack").Value);

        // 2. Dynamic immunity blocks incoming matching EffectTags AND prevents blocked effect from dispelling existing effects
        var cleanseGrant = system.Effects.ApplyEffect("Effect.Antidote", new GrantSource("potion.antidote", "Consumable"));
        Assert.True(cleanseGrant.IsSuccess);
        var immuneSrc = new GrantSource("buff.immune", "Buff");
        Assert.True(system.Effects.ApplyEffect("Effect.PoisonImmunity", immuneSrc).IsSuccess);

        var blocked = system.Effects.ApplyEffect("Effect.ToxicPurge", src);
        Assert.True(blocked.IsFailure);
        Assert.Equal(GasFailureReason.BlockedByImmunity, blocked.FailureReason);
        Assert.True(system.Effects.TryGetEffect(cleanseGrant.Handle, out _)); // Blocked effect did NOT dispel Antidote!

        // 3. Revoking immunity immediately allows ToxicPurge (which dispels Antidote)
        Assert.True(system.RevokeBySource(immuneSrc).IsSuccess);
        var applied = system.Effects.ApplyEffect("Effect.ToxicPurge", src);
        Assert.True(applied.IsSuccess);
        Assert.Equal(1, applied.DispelledCount);
        Assert.False(system.Effects.TryGetEffect(cleanseGrant.Handle, out _));
        Assert.True(system.Tags.HasTag(TagDebuffPoison));

        // 4. Incoming cleansing effect dispels matching poison and NEVER dispels itself (even though its own EffectTags match RemoveEffectsQuery!)
        var selfSafeCleanse = system.Effects.ApplyEffect("Effect.Antidote", new GrantSource("potion.antidote2", "Consumable"));
        Assert.True(selfSafeCleanse.IsSuccess);
        Assert.Equal(1, selfSafeCleanse.DispelledCount);
        Assert.False(system.Tags.HasTag(TagDebuffPoison));
        Assert.True(system.Effects.TryGetEffect(selfSafeCleanse.Handle, out _));

        // 5. Direct DispelEffects removes remaining matching effects cleanly
        var directDispel = system.Effects.DispelEffects(GameplayTagQuery.AnyTags([TagEffectCleanse]));
        Assert.True(directDispel.IsSuccess);
        Assert.Equal(1, directDispel.DispelledCount);
        Assert.Equal(0, system.Effects.ActiveEffectCount);
    }

    // =========================================================================
    // Scenario 4: 「多来源能力去重、提交原子性、共享冷却与无改库 C# 扩展」
    // =========================================================================

    [Fact]
    public void Scenario4_MultiSourceAbilityDeduplicationAtomicCommitSharedCooldownAndCustomCSharpExecution()
    {
        var attrs = CreateStandardAttributes();

        var instantDamage = new EffectDefinition(
            effectId: "Effect.FireDamage",
            durationType: EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("damage"), AttributeModifierOp.Add)]);

        var burnDebuff = new EffectDefinition(
            effectId: "Effect.FireBurn",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            effectTags: [TagEffectDebuffPoison],
            grantedTags: [TagDebuffPoison]);

        var fireCooldown = new EffectDefinition(
            effectId: "Effect.Cooldown.Fire",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [TagCooldownSharedFire]);

        var fireImmunity = new EffectDefinition(
            effectId: "Effect.BossImmunity",
            durationType: EffectDurationType.Infinite,
            immunityQuery: GameplayTagQuery.AnyTags([TagEffectDebuffPoison]));

        // Custom C# RPG execution handler implemented entirely OUTSIDE Pal.Gameplay.GAS!
        var customHandler = new CustomRpgFormulaExecutionHandler();

        var fireBolt = new AbilityDefinition(
            abilityId: "Ability.FireBolt",
            customExecutionHandler: customHandler,
            activationQuery: GameplayTagQuery.NoTags([TagDebuffSilence, TagCooldownSharedFire]),
            costs: [new AbilityCost("MP", 15.0)],
            cooldownEffectId: "Effect.Cooldown.Fire",
            targetEffects: ["Effect.FireBurn"]);

        var fireNova = new AbilityDefinition(
            abilityId: "Ability.FireNova",
            activationQuery: GameplayTagQuery.NoTags([TagDebuffSilence, TagCooldownSharedFire]),
            costs: [new AbilityCost("MP", 20.0)],
            cooldownEffectId: "Effect.Cooldown.Fire");

        Assert.True(GasDefinitionRegistry.TryCreate(
            [instantDamage, burnDebuff, fireCooldown, fireImmunity],
            [fireBolt, fireNova],
            out var registry,
            out _));

        var def = new AbilitySystemDefinition(attrs, registry: registry);
        var caster = new AbilitySystem("hero.mage", def);
        var target = new AbilitySystem("boss.immune", def);

        // Boss is immune to FireBurn debuff
        Assert.True(target.Effects.ApplyEffect("Effect.BossImmunity", new GrantSource("boss.passive", "Innate")).IsSuccess);

        // 1. Multi-source deduplication (#769): level unlock + weapon both grant Ability.FireBolt -> exposed ONCE
        var levelSrc = new GrantSource("level.10", "Progression");
        var staffSrc = new GrantSource("equip.fire_staff", "Equipment");
        Assert.True(caster.Abilities.GrantAbility("Ability.FireBolt", levelSrc).IsSuccess);
        Assert.True(caster.Abilities.GrantAbility("Ability.FireBolt", staffSrc).IsSuccess);
        Assert.True(caster.Abilities.GrantAbility("Ability.FireNova", levelSrc).IsSuccess);

        Assert.Equal(2, caster.Abilities.GrantedAbilityCount);
        Assert.Equal(3, caster.Abilities.ActiveGrantCount);
        Assert.Equal(2, caster.Abilities.GetAbilityGrants("Ability.FireBolt").Count);

        // Revoking one source keeps FireBolt available
        Assert.True(caster.RevokeBySource(staffSrc).IsSuccess);
        Assert.True(caster.Abilities.HasAbility("Ability.FireBolt"));

        // 2. Shared CanActivateAbility / ActivateAbility precheck: Silence or insufficient MP -> zero deduction/cooldown
        var silenceGrant = caster.Tags.Grant(TagDebuffSilence, new GrantSource("enemy.silence", "Debuff"));
        Assert.Equal(GasFailureReason.ActivationRequirementNotMet, caster.Abilities.CanActivateAbility("Ability.FireBolt").FailureReason);
        Assert.Equal(GasFailureReason.ActivationRequirementNotMet, caster.Abilities.ActivateAbility("Ability.FireBolt").FailureReason);
        Assert.Equal(50.0, caster.Attributes.GetBaseValue("MP").Value);
        Assert.False(caster.Tags.HasTag(TagCooldownSharedFire));
        Assert.True(caster.Tags.Revoke(silenceGrant.Handle).IsSuccess);

        // 3. Successful commit boundary: deducts 15 MP ONCE, applies shared Fire cooldown,
        //    target immunity blocks FireBurn WITHOUT rolling back caster MP/cooldown,
        //    AND custom C# handler computes (Attack 20 * 1.5 - Defense 10) * critMultiplier(2.0) = 40 damage!
        var activationContext = new AbilityActivationContext(
            targets: [target],
            parameters: [new KeyValuePair<string, double>("spellScale", 1.5)],
            userContext: new CustomCombatContext(CritMultiplier: 2.0));

        Assert.True(caster.Abilities.CanActivateAbility("Ability.FireBolt", activationContext).IsSuccess);
        var activation = caster.Abilities.ActivateAbility("Ability.FireBolt", activationContext);

        Assert.True(activation.IsSuccess);
        Assert.True(activation.WasCommitted);
        Assert.True(activation.CustomExecutionInvoked);
        Assert.Equal(35.0, caster.Attributes.GetBaseValue("MP").Value); // 50 - 15 committed once
        Assert.True(caster.Tags.HasTag(TagCooldownSharedFire));

        var targetOutcome = Assert.Single(activation.TargetResults);
        Assert.Equal(1, targetOutcome.BlockedByImmunityCount);
        Assert.Equal(GasFailureReason.BlockedByImmunity, Assert.Single(targetOutcome.EffectOutcomes).Result.FailureReason);
        Assert.Equal(60.0, target.Attributes.GetBaseValue("HP").Value); // 100 - 40 from custom C# handler

        // 4. Shared cooldown tag blocks FireNova until 2 steps expire the cooldown effect
        Assert.Equal(GasFailureReason.ActivationRequirementNotMet, caster.Abilities.CanActivateAbility("Ability.FireNova").FailureReason);
        Assert.True(caster.AdvanceStep(1).IsSuccess);
        Assert.Equal(GasFailureReason.ActivationRequirementNotMet, caster.Abilities.CanActivateAbility("Ability.FireNova").FailureReason);
        Assert.True(caster.AdvanceStep(1).IsSuccess);
        Assert.True(caster.Abilities.CanActivateAbility("Ability.FireNova").IsSuccess);

        // Revoking last source of FireBolt removes it cleanly
        Assert.True(caster.RevokeBySource(levelSrc).IsSuccess);
        Assert.False(caster.Abilities.HasAbility("Ability.FireBolt"));
        Assert.Equal(GasFailureReason.AbilityNotGranted, caster.Abilities.CanActivateAbility("Ability.FireBolt").FailureReason);
    }

    // =========================================================================
    // Scenario 5: 「Runtime State 快照、外部装备排除与非法状态零破坏」
    // =========================================================================

    [Fact]
    public void Scenario5_RuntimeStateSnapshotEquipmentExclusionAtomicRevokeAndInvalidZeroMutation()
    {
        var attrs = CreateStandardAttributes();

        var armorAura = new EffectDefinition(
            effectId: "Effect.ArmorAura",
            durationType: EffectDurationType.Infinite,
            modifiers: [new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(50.0))],
            grantedTags: [TagEquipPlate]);

        var immediateTickBleed = new EffectDefinition(
            effectId: "Effect.ImmediateBleed",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            grantedTags: [TagDebuffPoison],
            periodic: new EffectPeriodicSpec(
                periodSteps: 2,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-10.0), AttributeModifierOp.Add)],
                executePeriodicOnApplication: true));

        var slash = new AbilityDefinition("Ability.Slash", costs: [new AbilityCost("MP", 10.0)]);
        var equipSkill = new AbilityDefinition("Ability.ArmorBash");

        Assert.True(GasDefinitionRegistry.TryCreate(
            [armorAura, immediateTickBleed],
            [slash, equipSkill],
            out var registry,
            out _));
        var def = new AbilitySystemDefinition(attrs, registry: registry);

        var hero = new AbilitySystem("hero.5", def);
        var equipSrc = new GrantSource("equip.plate", "Equipment");
        var innateSrc = new GrantSource("innate.warrior", "Progression");
        var enemySrc = new GrantSource("enemy.wolf", "Debuff");

        void RebuildEquipment(AbilitySystem target)
        {
            Assert.True(target.Tags.Grant(TagBuffShield, equipSrc).IsSuccess);
            Assert.True(target.Attributes.AddModifier("Defense", AttributeModifierOp.Add, 5.0, equipSrc).IsSuccess);
            Assert.True(target.Effects.ApplyEffect("Effect.ArmorAura", equipSrc).IsSuccess);
            Assert.True(target.Abilities.GrantAbility("Ability.ArmorBash", equipSrc).IsSuccess);
        }

        RebuildEquipment(hero);
        Assert.True(hero.Attributes.SetBaseValue("HP", 150.0).IsSuccess);
        Assert.True(hero.Effects.ApplyEffect("Effect.ImmediateBleed", enemySrc).IsSuccess); // immediate -10 -> HP = 140
        Assert.True(hero.Abilities.GrantAbility("Ability.Slash", innateSrc).IsSuccess);
        Assert.True(hero.Abilities.ActivateAbility("Ability.Slash").IsSuccess); // MP 50 -> 40

        // Export excluding Equipment across all 4 grant kinds
        var snapshot = hero.ExportState(new GasStateExportOptions(["Equipment"]));
        Assert.Empty(snapshot.DirectTagGrants);
        Assert.Empty(snapshot.DirectAttributeModifiers);
        Assert.Single(snapshot.ActiveEffects);
        Assert.Equal("Effect.ImmediateBleed", snapshot.ActiveEffects[0].EffectId);
        Assert.Single(snapshot.AbilityGrants);
        Assert.Equal("Ability.Slash", snapshot.AbilityGrants[0].AbilityId);

        // Restore into fresh instance with equipment rebuild inside single BeginBatch()
        var restored = new AbilitySystem("hero.5", def);
        Assert.True(restored.RestoreState(snapshot, RebuildEquipment).IsSuccess);

        // HP = 140 intact (not truncated to naked 100), MP = 40 (no re-cost), no re-tick of ExecutePeriodicOnApplication
        Assert.Equal(150.0, restored.Attributes.GetCurrentValue("MaxHP").Value);
        Assert.Equal(140.0, restored.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(140.0, restored.Attributes.GetCurrentValue("HP").Value);
        Assert.Equal(40.0, restored.Attributes.GetBaseValue("MP").Value);
        Assert.Equal(15.0, restored.Attributes.GetCurrentValue("Defense").Value); // 10 + 5 once (no double stack)
        Assert.Equal(1, restored.Tags.GetTagCount(TagEquipPlate));
        Assert.Single(restored.Abilities.GetAbilityGrants("Ability.ArmorBash"));

        // Invalid snapshot leaves restored state 100% untouched
        var invalid = new GasRuntimeStateSnapshot(
            attributeBaseValues: [new AttributeBaseValueSnapshot("HP", double.NaN)]);
        var badRestore = restored.RestoreState(invalid);
        Assert.Equal(GasFailureReason.InvalidSnapshot, badRestore.FailureReason);
        Assert.Equal(140.0, restored.Attributes.GetBaseValue("HP").Value);

        // AbilitySystem.RevokeBySource cleans all 4 equipment grant kinds in ONE BeginBatch()
        var attrEvents = new List<AttributeChangedEvent>();
        restored.Attributes.AttributeChanged += attrEvents.Add;
        var revokeEquip = restored.RevokeBySource(equipSrc);
        Assert.True(revokeEquip.IsSuccess);
        Assert.Equal(1, revokeEquip.RevokedTagCount);
        Assert.Equal(1, revokeEquip.RevokedAttributeModifierCount);
        Assert.Equal(1, revokeEquip.RevokedEffectCount);
        Assert.Equal(1, revokeEquip.RevokedAbilityCount);
        Assert.Equal(100.0, restored.Attributes.GetCurrentValue("MaxHP").Value);
        Assert.Equal(100.0, restored.Attributes.GetCurrentValue("HP").Value);
        Assert.False(restored.Abilities.HasAbility("Ability.ArmorBash"));
        Assert.All(attrEvents, e => Assert.Equal(AttributeChangeReason.BatchCommitted, e.Reason));
    }

    // =========================================================================
    // Scenario 6: 「脱离编辑器的静态校验」
    // =========================================================================

    [Fact]
    public void Scenario6_HeadlessOfflineStaticValidation_ReportsPreciseErrorsAndUnverifiedStates()
    {
        var attrs = CreateStandardAttributes();
        var catalog = new GameplayTagCatalog(
        [
            TagBuffEmpower.Value,
            TagDebuffPoison.Value,
            TagCooldownSharedFire.Value,
        ]);

        // Broken registry with multiple distinct offline defects
        var brokenInstant = new EffectDefinition(
            effectId: "Effect.BrokenInstant",
            durationType: EffectDurationType.Instant,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("MissingAttr", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0))]);

        var brokenDuration = new EffectDefinition(
            effectId: "Effect.BrokenDuration",
            durationType: EffectDurationType.Duration,
            durationSteps: 0,
            maxStacks: 0);

        var brokenAbility = new AbilityDefinition(
            abilityId: "Ability.Broken",
            costs: [new AbilityCost("UnknownResource", 10.0)],
            cooldownEffectId: "Effect.MissingCooldown",
            selfEffects: ["Effect.MissingSelf"]);

        Assert.True(GasDefinitionRegistry.TryCreate(
            [brokenInstant, brokenDuration],
            [brokenAbility],
            out var brokenRegistry,
            out _));

        var errorReport = brokenRegistry.Validate(attrs, catalog);
        Assert.Equal(GasValidationStatus.Invalid, errorReport.Status);
        Assert.True(errorReport.HasErrors);
        Assert.Contains(errorReport.Diagnostics, d => d.TargetId == "Effect:Effect.BrokenInstant.Modifiers[0].AttributeId" && d.Code == GasDefinitionValidationCodes.UnknownAttribute);
        Assert.Contains(errorReport.Diagnostics, d => d.TargetId == "Effect:Effect.BrokenInstant.DurationSteps" && d.Code == GasDefinitionValidationCodes.InstantEffectDisallowedField);
        Assert.Contains(errorReport.Diagnostics, d => d.TargetId == "Effect:Effect.BrokenDuration.DurationSteps" && d.Code == GasDefinitionValidationCodes.InvalidDurationSteps);
        Assert.Contains(errorReport.Diagnostics, d => d.TargetId == "Effect:Effect.BrokenDuration.MaxStacks" && d.Code == GasDefinitionValidationCodes.InvalidMaxStacks);
        Assert.Contains(errorReport.Diagnostics, d => d.TargetId == "Ability:Ability.Broken.Costs[0].AttributeId" && d.Code == GasDefinitionValidationCodes.UnknownAttribute);
        Assert.Contains(errorReport.Diagnostics, d => d.TargetId == "Ability:Ability.Broken.CooldownEffectId" && d.Code == GasDefinitionValidationCodes.UnknownEffectReference);
        Assert.Contains(errorReport.Diagnostics, d => d.TargetId == "Ability:Ability.Broken.SelfEffects[0]" && d.Code == GasDefinitionValidationCodes.UnknownEffectReference);

        // Valid registry without tagCatalog / without attribute schema reports Unverified
        var validEffect = new EffectDefinition(
            effectId: "Effect.ValidBuff",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            modifiers: [new EffectModifierSpec("Attack", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0))],
            grantedTags: [TagBuffEmpower]);

        Assert.True(GasDefinitionRegistry.TryCreate([validEffect], [], out var validRegistry, out _));

        var fullyVerified = validRegistry.Validate(attrs, catalog);
        Assert.Equal(GasValidationStatus.Valid, fullyVerified.Status);
        Assert.True(fullyVerified.IsValid);

        var unverifiedTags = validRegistry.Validate(attrs, tagCatalog: null);
        Assert.Equal(GasValidationStatus.Unverified, unverifiedTags.Status);
        Assert.True(unverifiedTags.IsUnverified);
        Assert.False(unverifiedTags.HasErrors);

        var unverifiedAttrs = validRegistry.Validate(attributes: null, tagCatalog: catalog);
        Assert.Equal(GasValidationStatus.Unverified, unverifiedAttrs.Status);
        Assert.Contains(unverifiedAttrs.Diagnostics, d => d.Code == GasDefinitionValidationCodes.AttributeSchemaUnverified);
    }

    private static void AssertObservableStatesEqual(ObservableStepState expected, ObservableStepState actual)
    {
        Assert.Equal(expected.Attributes, actual.Attributes);
        Assert.Equal(expected.Tags, actual.Tags);
        Assert.Equal(expected.Effects, actual.Effects);
        Assert.Equal(expected.Abilities, actual.Abilities);
    }

    private sealed record ObservableStepState(
        (string AttributeId, double Base, double Current)[] Attributes,
        (string Tag, int Count)[] Tags,
        (GrantSource Source, string EffectId, bool IsInfinite, int? RemainingSteps, int PeriodElapsedSteps, bool IsEffective)[] Effects,
        string[] Abilities);

    private sealed record CustomCombatContext(double CritMultiplier);

    private sealed class CustomRpgFormulaExecutionHandler : IAbilityExecutionHandler
    {
        public void Execute(AbilityExecutionContext context)
        {
            var scale = context.ActivationContext.TryGetParameter("spellScale", out var p) ? p : 1.0;
            var crit = context.UserContext is CustomCombatContext combat ? combat.CritMultiplier : 1.0;
            var attack = context.CasterAttributes.GetCurrentValue("Attack").Value;

            foreach (var target in context.Targets)
            {
                var defense = target.Attributes.GetCurrentValue("Defense").Value;
                var rawDamage = Math.Max(0.0, ((attack * scale) - defense) * crit);
                var apply = target.Effects.ApplyEffect(
                    "Effect.FireDamage",
                    context.ExecutionSource,
                    EffectApplyOptions.WithParameters([new KeyValuePair<string, double>("damage", -rawDamage)]));
                Assert.True(apply.IsSuccess);
            }
        }
    }
}
