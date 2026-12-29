#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using GdUnit4;
using Godot;
using Pal.Gameplay.GAS;
using Pal.Gameplay.GAS.Godot;
using static GdUnit4.Assertions;

namespace Pal.Gameplay.GAS.GodotTests;

/// <summary>
/// End-to-end headless Golden Parity acceptance suite for Ticket #843 / Spec #833:
/// 1. Validates broken-config gating blocks launch.
/// 2. Switches to valid <c>PlaygroundGoldenConfig</c> fixture and drives
///    <see cref="GasPlaygroundSession"/> through:
///    - Two-source non-stacking suppression &amp; promotion (expiry promotion + revoke promotion),
///    - Multi-target AOE ability (Target 1 hit + Target 2 dynamic immunity, Caster cost deducted once),
///    - Shared cooldown blocking activation then clearing after discrete steps,
///    - Discrete step advancement &amp; periodic DoT ticks.
/// 3. Asserts 100% exact parity on every <see cref="AttributeBreakdown"/>, active tag &amp; grant,
///    effective/suppressed <see cref="ActiveEffectInstance"/>, granted ability, and
///    <see cref="AbilityActivationResult"/> against independently constructed pure .NET
///    <see cref="AbilitySystem"/> instances driven with identical inputs.
/// 4. Asserts SHA-256 byte-hash invariance of every fixture <c>.tres</c> file before and after.
/// </summary>
[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
public sealed class GasPlaygroundGoldenParityTests
{
    private const string BrokenConfigRoot = "res://Fixtures/BrokenLayer2Config";
    private const string GoldenConfigRoot = "res://Fixtures/PlaygroundGoldenConfig";

    [TestCase]
    public void GoldenScenario_BrokenGateThenFullPlaygroundFlow_MatchesPureDotNetAbilitySystem100PercentAndPreservesTresHashes()
    {
        Dictionary<string, string> brokenHashesBefore = ComputeTresHashes(BrokenConfigRoot);
        Dictionary<string, string> goldenHashesBefore = ComputeTresHashes(GoldenConfigRoot);
        AssertThat(goldenHashesBefore.Count).IsEqual(9);

        // =====================================================================
        // Phase 0: Broken config must be gated and blocked before launch
        // =====================================================================
        var session = new GasPlaygroundSession();
        GasResourceValidationReport brokenReport = session.Load(BrokenConfigRoot);
        AssertThat(brokenReport.HasErrors).IsTrue();
        AssertThat(brokenReport.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(session.IsReady).IsFalse();
        AssertThat(session.Units.Count).IsEqual(0);
        AssertThat(session.Diagnostics.Count).IsGreater(0);

        // =====================================================================
        // Phase 1: Switch to valid golden config & create independent pure .NET
        //          reference AbilitySystem instances from the exact spec
        // =====================================================================
        GasResourceValidationReport validReport = session.Load(GoldenConfigRoot);
        AssertThat(validReport.Status).IsEqual(GasValidationStatus.Valid);
        AssertThat(validReport.Diagnostics.Count).IsEqual(0);
        AssertThat(session.IsReady).IsTrue();
        AssertThat(session.IsUnverified).IsFalse();

        string target1Id = session.Targets[0].UnitId;
        GasPlaygroundUnitSummary target2Summary = session.AddTarget("Target 2 (Fire Ward)", selectedForTargeting: true);
        string target2Id = target2Summary.UnitId;

        AbilitySystemDefinition referenceDef = BuildIndependentPureDotNetDefinition();
        var refCaster = new AbilitySystem(GasPlaygroundSession.CasterUnitId, referenceDef);
        var refTarget1 = new AbilitySystem(target1Id, referenceDef);
        var refTarget2 = new AbilitySystem(target2Id, referenceDef);

        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        // =====================================================================
        // Phase 2: Two-source non-stacking suppression (Source B 3-step effective,
        //          Source A permanent suppressed) + dynamic fire immunity on Target 2
        // =====================================================================
        var sourceB = new GrantSource("potion.empower_3step", "Consumable");
        var sourceA = new GrantSource("aura.permanent_banner", "Aura");
        var wardSource = new GrantSource("equip.fire_ward_ring", "Equipment");

        var bonusB = new Dictionary<string, double> { ["empower_bonus"] = 25.0 };
        var bonusA = new Dictionary<string, double> { ["empower_bonus"] = 12.0 };

        EffectApplyResult pgGrantB = session.ApplyEffect(
            GasPlaygroundSession.CasterUnitId,
            "effect.empower",
            sourceB,
            durationOverride: EffectDurationOverride.Steps(3),
            parameters: bonusB);
        EffectApplyResult refGrantB = refCaster.Effects.ApplyEffect(
            "effect.empower",
            sourceB,
            new EffectApplyOptions(bonusB, EffectDurationOverride.Steps(3)));
        AssertEffectApplyParity(pgGrantB, refGrantB);
        AssertThat(pgGrantB.IsSuccess && pgGrantB.IsEffective).IsTrue();

        EffectApplyResult pgGrantA = session.ApplyEffect(
            GasPlaygroundSession.CasterUnitId,
            "effect.empower",
            sourceA,
            durationOverride: EffectDurationOverride.Infinite,
            parameters: bonusA);
        EffectApplyResult refGrantA = refCaster.Effects.ApplyEffect(
            "effect.empower",
            sourceA,
            new EffectApplyOptions(bonusA, EffectDurationOverride.Infinite));
        AssertEffectApplyParity(pgGrantA, refGrantA);
        AssertThat(pgGrantA.IsSuccess && !pgGrantA.IsEffective).IsTrue();

        // Confirm Caster has 1 effective (+25 -> ATK=45) and 1 suppressed (permanent)
        GasPlaygroundUnitSnapshot casterAfterEmpower = session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!;
        AssertThat(casterAfterEmpower.EffectiveEffects.Count).IsEqual(1);
        AssertThat(casterAfterEmpower.SuppressedEffects.Count).IsEqual(1);
        AssertThat(casterAfterEmpower.EffectiveEffects[0].Source).IsEqual(sourceB);
        AssertThat(casterAfterEmpower.SuppressedEffects[0].Source).IsEqual(sourceA);
        AssertThat(casterAfterEmpower.TryGetAttributeBreakdown("ATK", out AttributeBreakdown? atkSuppressed)).IsTrue();
        AssertThat(atkSuppressed!.CurrentValue).IsEqual(45.0);

        // Apply dynamic Fire Immunity ward to Target 2
        EffectApplyResult pgWard = session.ApplyEffect(target2Id, "effect.fire_ward", wardSource);
        EffectApplyResult refWard = refTarget2.Effects.ApplyEffect("effect.fire_ward", wardSource);
        AssertEffectApplyParity(pgWard, refWard);

        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        // =====================================================================
        // Phase 3: Multi-target AOE ability (Target 1 hit + Target 2 dynamically
        //          immune, Caster MP cost deducted once without rollback,
        //          shared cooldown applied)
        // =====================================================================
        var spellbookSource = new GrantSource("class.pyromancer", "Class");
        AssertThat(session.GrantAbility("ability.fire_nova", spellbookSource).IsSuccess).IsTrue();
        AssertThat(session.GrantAbility("ability.flame_lance", spellbookSource).IsSuccess).IsTrue();
        AssertThat(refCaster.Abilities.GrantAbility("ability.fire_nova", spellbookSource).IsSuccess).IsTrue();
        AssertThat(refCaster.Abilities.GrantAbility("ability.flame_lance", spellbookSource).IsSuccess).IsTrue();

        var novaParams = new Dictionary<string, double> { ["blast_damage"] = -35.0 };
        var refTargets = new[] { refTarget1, refTarget2 };

        GasPlaygroundActivationOutcome pgNova = session.ActivateAbility("ability.fire_nova", parameters: novaParams);
        AbilityActivationResult refNova = refCaster.Abilities.ActivateAbility(
            "ability.fire_nova",
            new AbilityActivationContext(targets: refTargets, parameters: novaParams));

        AssertActivationParity(pgNova, refNova);
        AssertThat(pgNova.WasCommitted).IsTrue();
        AssertThat(pgNova.TargetOutcomes.Count).IsEqual(2);
        AssertThat(pgNova.TargetOutcomes[0].AppliedCount).IsEqual(2); // blast + burn_dot
        AssertThat(pgNova.TargetOutcomes[1].BlockedByImmunityCount).IsEqual(2); // dynamic immunity blocked both
        AssertThat(session.GetAttributeBreakdown(GasPlaygroundSession.CasterUnitId, "MP").Breakdown!.CurrentValue).IsEqual(80.0);
        AssertThat(session.GetAttributeBreakdown(target1Id, "HP").Breakdown!.CurrentValue).IsEqual(165.0);
        AssertThat(session.GetAttributeBreakdown(target2Id, "HP").Breakdown!.CurrentValue).IsEqual(200.0);

        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        // =====================================================================
        // Phase 4: Shared cooldown blocks second ability immediately (zero cost)
        // =====================================================================
        GasResult pgBlockedCheck = session.CanActivateAbility("ability.flame_lance");
        GasResult refBlockedCheck = refCaster.Abilities.CanActivateAbility(
            "ability.flame_lance",
            new AbilityActivationContext(targets: refTargets));
        AssertThat(pgBlockedCheck.IsFailure).IsTrue();
        AssertThat(pgBlockedCheck.FailureReason).IsEqual(GasFailureReason.ActivationRequirementNotMet);
        AssertThat(pgBlockedCheck.FailureReason).IsEqual(refBlockedCheck.FailureReason);

        GasPlaygroundActivationOutcome pgBlockedLance = session.ActivateAbility("ability.flame_lance");
        AbilityActivationResult refBlockedLance = refCaster.Abilities.ActivateAbility(
            "ability.flame_lance",
            new AbilityActivationContext(targets: refTargets));
        AssertActivationParity(pgBlockedLance, refBlockedLance);
        AssertThat(pgBlockedLance.WasCommitted).IsFalse();
        AssertThat(session.GetAttributeBreakdown(GasPlaygroundSession.CasterUnitId, "MP").Breakdown!.CurrentValue).IsEqual(80.0);

        // =====================================================================
        // Phase 5: Global step +1 -> Burn ticks (-8 HP), Cooldown still 1 step,
        //          Source B 2 steps left (still effective), Source A still suppressed
        // =====================================================================
        AdvanceBothGlobal(session, refCaster, refTarget1, refTarget2, steps: 1);
        AssertThat(session.GetAttributeBreakdown(target1Id, "HP").Breakdown!.CurrentValue).IsEqual(157.0);
        AssertThat(session.CanActivateAbility("ability.flame_lance").FailureReason)
            .IsEqual(GasFailureReason.ActivationRequirementNotMet);
        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        // =====================================================================
        // Phase 6: Global step +1 (total 2) -> Shared cooldown clears!
        //          Burn ticks (-8 -> 149 HP). Flame Lance now activates cleanly.
        // =====================================================================
        AdvanceBothGlobal(session, refCaster, refTarget1, refTarget2, steps: 1);
        AssertThat(session.GetAttributeBreakdown(target1Id, "HP").Breakdown!.CurrentValue).IsEqual(149.0);
        AssertThat(session.CanActivateAbility("ability.flame_lance").IsSuccess).IsTrue();

        var lanceParams = new Dictionary<string, double> { ["blast_damage"] = -15.0 };
        GasPlaygroundActivationOutcome pgLance = session.ActivateAbility("ability.flame_lance", parameters: lanceParams);
        AbilityActivationResult refLance = refCaster.Abilities.ActivateAbility(
            "ability.flame_lance",
            new AbilityActivationContext(targets: refTargets, parameters: lanceParams));
        AssertActivationParity(pgLance, refLance);
        AssertThat(pgLance.WasCommitted).IsTrue();
        AssertThat(session.GetAttributeBreakdown(GasPlaygroundSession.CasterUnitId, "MP").Breakdown!.CurrentValue).IsEqual(70.0);
        AssertThat(session.GetAttributeBreakdown(target1Id, "HP").Breakdown!.CurrentValue).IsEqual(134.0);
        AssertThat(session.GetAttributeBreakdown(target2Id, "HP").Breakdown!.CurrentValue).IsEqual(200.0);
        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        // =====================================================================
        // Phase 7: Global step +1 (total 3) -> Source B (3-step) expires and
        //          Source A (permanent +12) promotes from suppressed to effective!
        //          Burn ticks its final time (-8 -> 126 HP) and expires!
        // =====================================================================
        AdvanceBothGlobal(session, refCaster, refTarget1, refTarget2, steps: 1);

        GasPlaygroundUnitSnapshot casterAfterPromotion = session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!;
        AssertThat(casterAfterPromotion.SuppressedEffects.Count).IsEqual(0);
        AssertThat(casterAfterPromotion.EffectiveEffects.Any(e => e.EffectId == "effect.empower" && e.Source == sourceA && e.IsInfinite)).IsTrue();
        AssertThat(session.GetAttributeBreakdown(GasPlaygroundSession.CasterUnitId, "ATK").Breakdown!.CurrentValue).IsEqual(32.0);

        GasPlaygroundUnitSnapshot target1AfterBurnExpiry = session.GetUnitSnapshot(target1Id)!;
        AssertThat(target1AfterBurnExpiry.ActiveEffects.Count).IsEqual(0);
        AssertThat(session.GetAttributeBreakdown(target1Id, "HP").Breakdown!.CurrentValue).IsEqual(126.0);

        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        // =====================================================================
        // Phase 8: Also verify revoke-triggered promotion (A permanent first +
        //          B 3-step second -> revoke A by source -> B promotes & steps out)
        // =====================================================================
        EffectApplyResult pgT1A = session.ApplyEffect(target1Id, "effect.empower", sourceA, EffectDurationOverride.Infinite, bonusA);
        EffectApplyResult refT1A = refTarget1.Effects.ApplyEffect("effect.empower", sourceA, new EffectApplyOptions(bonusA, EffectDurationOverride.Infinite));
        AssertEffectApplyParity(pgT1A, refT1A);

        EffectApplyResult pgT1B = session.ApplyEffect(target1Id, "effect.empower", sourceB, EffectDurationOverride.Steps(3), bonusB);
        EffectApplyResult refT1B = refTarget1.Effects.ApplyEffect("effect.empower", sourceB, new EffectApplyOptions(bonusB, EffectDurationOverride.Steps(3)));
        AssertEffectApplyParity(pgT1B, refT1B);
        AssertThat(session.GetAttributeBreakdown(target1Id, "ATK").Breakdown!.CurrentValue).IsEqual(32.0);
        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        AbilitySystemRevocationResult pgRevokeA = session.RevokeBySource(target1Id, sourceA);
        AbilitySystemRevocationResult refRevokeA = refTarget1.RevokeBySource(sourceA);
        AssertThat(pgRevokeA.IsSuccess).IsEqual(refRevokeA.IsSuccess);
        AssertThat(pgRevokeA.TotalRevokedCount).IsEqual(refRevokeA.TotalRevokedCount);
        AssertThat(session.GetAttributeBreakdown(target1Id, "ATK").Breakdown!.CurrentValue).IsEqual(45.0);
        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        AdvanceBothGlobal(session, refCaster, refTarget1, refTarget2, steps: 3);
        AssertThat(session.GetAttributeBreakdown(target1Id, "ATK").Breakdown!.CurrentValue).IsEqual(20.0);
        AssertAllUnitsParity(session, refCaster, refTarget1, refTarget2, target1Id, target2Id);

        // =====================================================================
        // Phase 9: Assert 100% SHA-256 byte-hash invariance of ALL fixture .tres
        // =====================================================================
        AssertHashesUnchanged(BrokenConfigRoot, brokenHashesBefore);
        AssertHashesUnchanged(GoldenConfigRoot, goldenHashesBefore);
    }

    private static AbilitySystemDefinition BuildIndependentPureDotNetDefinition()
    {
        var attributes = new AttributeSetDefinition(
        [
            new AttributeDefinition("MaxHP", defaultBaseValue: 200.0, minValue: 1.0, maxValue: 9999.0, clampBaseValue: true),
            new AttributeDefinition("HP", defaultBaseValue: 200.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("MaxMP", defaultBaseValue: 100.0, minValue: 0.0, clampBaseValue: true),
            new AttributeDefinition("MP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxMP", clampBaseValue: true),
            new AttributeDefinition("ATK", defaultBaseValue: 20.0, minValue: 0.0, clampBaseValue: false),
            new AttributeDefinition("DEF", defaultBaseValue: 10.0, minValue: 0.0, clampBaseValue: false),
        ]);

        var empower = new EffectDefinition(
            effectId: "effect.empower",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [GameplayTag.Parse("Effect.Buff.Empower")],
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.FromParameter("empower_bonus", 15.0))],
            grantedTags: [GameplayTag.Parse("Status.Buff.Empower")],
            maxStacks: 1,
            refreshDuration: false);

        var fireWard = new EffectDefinition(
            effectId: "effect.fire_ward",
            durationType: EffectDurationType.Infinite,
            effectTags: [GameplayTag.Parse("Effect.Buff.FireWard")],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0))],
            grantedTags: [GameplayTag.Parse("Status.Buff.FireWard")],
            immunityQuery: GameplayTagQuery.AnyTags(GameplayTagMatchMode.Hierarchical, GameplayTag.Parse("Effect.Damage.Fire")));

        var fireBlast = new EffectDefinition(
            effectId: "effect.fire_blast",
            durationType: EffectDurationType.Instant,
            effectTags: [GameplayTag.Parse("Effect.Damage.Fire")],
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("blast_damage", -30.0), AttributeModifierOp.Add)]);

        var burnDot = new EffectDefinition(
            effectId: "effect.burn_dot",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [GameplayTag.Parse("Effect.Damage.Fire"), GameplayTag.Parse("Effect.Debuff.Burn")],
            grantedTags: [GameplayTag.Parse("Status.Debuff.Burn")],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-8.0), AttributeModifierOp.Add)],
                executePeriodicOnApplication: false),
            maxStacks: 1,
            refreshDuration: false);

        var sharedCooldown = new EffectDefinition(
            effectId: "effect.cd.fire_school",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [GameplayTag.Parse("Cooldown.School.Fire")]);

        var fireNova = new AbilityDefinition(
            abilityId: "ability.fire_nova",
            activationQuery: GameplayTagQuery.NoTags(GameplayTagMatchMode.Hierarchical, GameplayTag.Parse("Cooldown.School.Fire")),
            costs: [new AbilityCost("MP", 20.0)],
            cooldownEffectId: "effect.cd.fire_school",
            targetEffects: ["effect.fire_blast", "effect.burn_dot"]);

        var flameLance = new AbilityDefinition(
            abilityId: "ability.flame_lance",
            activationQuery: GameplayTagQuery.NoTags(GameplayTagMatchMode.Hierarchical, GameplayTag.Parse("Cooldown.School.Fire")),
            costs: [new AbilityCost("MP", 10.0)],
            cooldownEffectId: "effect.cd.fire_school",
            targetEffects: ["effect.fire_blast"]);

        var registry = new GasDefinitionRegistry(
            [empower, fireWard, fireBlast, burnDot, sharedCooldown],
            [fireNova, flameLance]);

        return new AbilitySystemDefinition(attributes, registry: registry);
    }

    private static void AdvanceBothGlobal(
        GasPlaygroundSession session,
        AbilitySystem refCaster,
        AbilitySystem refTarget1,
        AbilitySystem refTarget2,
        int steps)
    {
        GasPlaygroundStepOutcome pgStep = session.AdvanceStep(steps, GasPlaygroundStepScope.Global);
        EffectStepResult refCasterStep = refCaster.AdvanceStep(steps);
        EffectStepResult refTarget1Step = refTarget1.AdvanceStep(steps);
        EffectStepResult refTarget2Step = refTarget2.AdvanceStep(steps);

        AssertThat(pgStep.IsSuccess).IsTrue();
        AssertThat(pgStep.UnitOutcomes.Count).IsEqual(3);
        AssertStepParity(pgStep.UnitOutcomes[0].Result, refCasterStep);
        AssertStepParity(pgStep.UnitOutcomes[1].Result, refTarget1Step);
        AssertStepParity(pgStep.UnitOutcomes[2].Result, refTarget2Step);
    }

    private static void AssertAllUnitsParity(
        GasPlaygroundSession session,
        AbilitySystem refCaster,
        AbilitySystem refTarget1,
        AbilitySystem refTarget2,
        string target1Id,
        string target2Id)
    {
        AssertUnitParity(session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!, refCaster);
        AssertUnitParity(session.GetUnitSnapshot(target1Id)!, refTarget1);
        AssertUnitParity(session.GetUnitSnapshot(target2Id)!, refTarget2);
    }

    private static void AssertUnitParity(GasPlaygroundUnitSnapshot actual, AbilitySystem expected)
    {
        // 1. Exact AttributeBreakdown parity for every attribute
        IReadOnlyList<AttributeDefinition> defs = expected.Attributes.Definition.Attributes;
        AssertThat(actual.Attributes.Count).IsEqual(defs.Count);
        for (int i = 0; i < defs.Count; i++)
        {
            AttributeBreakdown actualB = actual.Attributes[i];
            AttributeBreakdown expectedB = expected.Attributes.GetBreakdown(defs[i].AttributeId).Breakdown!;

            AssertThat(actualB.AttributeId).IsEqual(expectedB.AttributeId);
            AssertThat(actualB.BaseValue).IsEqual(expectedB.BaseValue);
            AssertThat(actualB.AddSum).IsEqual(expectedB.AddSum);
            AssertThat(actualB.MultiplySum).IsEqual(expectedB.MultiplySum);
            AssertThat(actualB.HasOverride).IsEqual(expectedB.HasOverride);
            AssertNullableEqual(actualB.WinningOverride, expectedB.WinningOverride);
            AssertThat(actualB.RawValue).IsEqual(expectedB.RawValue);
            AssertThat(actualB.CurrentValue).IsEqual(expectedB.CurrentValue);
            AssertThat(actualB.Modifiers.Count).IsEqual(expectedB.Modifiers.Count);
            for (int m = 0; m < expectedB.Modifiers.Count; m++)
            {
                AssertThat(actualB.Modifiers[m]).IsEqual(expectedB.Modifiers[m]);
            }
        }

        // 2. Exact ActiveTags & TagGrants (direct vs derived) parity
        IReadOnlyList<GameplayTag> expectedTags = expected.Tags.GetActiveTags();
        AssertThat(actual.ActiveTags.Count).IsEqual(expectedTags.Count);
        for (int i = 0; i < expectedTags.Count; i++)
        {
            AssertThat(actual.ActiveTags[i]).IsEqual(expectedTags[i]);
        }

        IReadOnlyList<TagGrantRecord> expectedAllTagGrants = expected.Tags.GetActiveGrants();
        HashSet<GrantHandle> expectedDirectTagHandles = expected.GetActiveGrants().TagGrants.Select(g => g.Handle).ToHashSet();
        AssertThat(actual.TagGrants.Count).IsEqual(expectedAllTagGrants.Count);
        for (int i = 0; i < expectedAllTagGrants.Count; i++)
        {
            AssertThat(actual.TagGrants[i].Handle).IsEqual(expectedAllTagGrants[i].Handle);
            AssertThat(actual.TagGrants[i].Tag).IsEqual(expectedAllTagGrants[i].Tag);
            AssertThat(actual.TagGrants[i].Source).IsEqual(expectedAllTagGrants[i].Source);
            AssertThat(actual.TagGrants[i].IsDirectGrant).IsEqual(expectedDirectTagHandles.Contains(expectedAllTagGrants[i].Handle));
        }

        // 3. Exact ActiveEffectInstance parity (both effective and suppressed)
        IReadOnlyList<ActiveEffectInstance> expectedEffects = expected.Effects.GetActiveEffects();
        AssertThat(actual.ActiveEffects.Count).IsEqual(expectedEffects.Count);
        for (int i = 0; i < expectedEffects.Count; i++)
        {
            AssertEffectInstanceParity(actual.ActiveEffects[i], expectedEffects[i]);
        }

        IReadOnlyList<ActiveEffectInstance> expectedEffective = expected.Effects.GetEffectiveEffects();
        AssertThat(actual.EffectiveEffects.Count).IsEqual(expectedEffective.Count);
        for (int i = 0; i < expectedEffective.Count; i++)
        {
            AssertEffectInstanceParity(actual.EffectiveEffects[i], expectedEffective[i]);
        }

        ActiveEffectInstance[] expectedSuppressed = expectedEffects.Where(e => e.IsSuppressed).ToArray();
        AssertThat(actual.SuppressedEffects.Count).IsEqual(expectedSuppressed.Length);
        for (int i = 0; i < expectedSuppressed.Length; i++)
        {
            AssertEffectInstanceParity(actual.SuppressedEffects[i], expectedSuppressed[i]);
        }

        // 4. Exact GrantedAbilities & AbilityGrantRecords parity
        IReadOnlyList<AbilityDefinition> expectedAbilities = expected.Abilities.GetGrantedAbilities();
        AssertThat(actual.GrantedAbilities.Count).IsEqual(expectedAbilities.Count);
        for (int i = 0; i < expectedAbilities.Count; i++)
        {
            AssertThat(actual.GrantedAbilities[i].AbilityId).IsEqual(expectedAbilities[i].AbilityId);
            IReadOnlyList<AbilityGrantRecord> expectedGrants = expected.Abilities.GetAbilityGrants(expectedAbilities[i].AbilityId);
            AssertThat(actual.GrantedAbilities[i].Grants.Count).IsEqual(expectedGrants.Count);
            for (int g = 0; g < expectedGrants.Count; g++)
            {
                AssertThat(actual.GrantedAbilities[i].Grants[g]).IsEqual(expectedGrants[g]);
            }
        }

        IReadOnlyList<AbilityGrantRecord> expectedAllAbilityGrants = expected.Abilities.GetActiveGrants();
        AssertThat(actual.AllAbilityGrants.Count).IsEqual(expectedAllAbilityGrants.Count);
        for (int i = 0; i < expectedAllAbilityGrants.Count; i++)
        {
            AssertThat(actual.AllAbilityGrants[i]).IsEqual(expectedAllAbilityGrants[i]);
        }
    }

    private static void AssertEffectInstanceParity(ActiveEffectInstance actual, ActiveEffectInstance expected)
    {
        AssertThat(actual.Handle).IsEqual(expected.Handle);
        AssertThat(actual.Source).IsEqual(expected.Source);
        AssertThat(actual.EffectId).IsEqual(expected.EffectId);
        AssertThat(actual.IsInfinite).IsEqual(expected.IsInfinite);
        AssertNullableEqual(actual.RemainingSteps, expected.RemainingSteps);
        AssertThat(actual.PeriodElapsedSteps).IsEqual(expected.PeriodElapsedSteps);
        AssertNullableEqual(actual.PeriodSteps, expected.PeriodSteps);
        AssertThat(actual.IsPeriodic).IsEqual(expected.IsPeriodic);
        AssertThat(actual.IsEffective).IsEqual(expected.IsEffective);
        AssertThat(actual.IsSuppressed).IsEqual(expected.IsSuppressed);
        AssertThat(actual.ResolvedModifiers.Count).IsEqual(expected.ResolvedModifiers.Count);
        for (int i = 0; i < expected.ResolvedModifiers.Count; i++)
        {
            AssertThat(actual.ResolvedModifiers[i]).IsEqual(expected.ResolvedModifiers[i]);
        }

        AssertThat(actual.ResolvedPeriodicChanges.Count).IsEqual(expected.ResolvedPeriodicChanges.Count);
        for (int i = 0; i < expected.ResolvedPeriodicChanges.Count; i++)
        {
            AssertThat(actual.ResolvedPeriodicChanges[i]).IsEqual(expected.ResolvedPeriodicChanges[i]);
        }
    }

    private static void AssertEffectApplyParity(EffectApplyResult actual, EffectApplyResult expected)
    {
        AssertThat(actual.IsSuccess).IsEqual(expected.IsSuccess);
        AssertThat(actual.Handle).IsEqual(expected.Handle);
        AssertThat(actual.HasActiveInstance).IsEqual(expected.HasActiveInstance);
        AssertThat(actual.IsEffective).IsEqual(expected.IsEffective);
        AssertThat(actual.WasInstant).IsEqual(expected.WasInstant);
        AssertThat(actual.RefreshedInstanceCount).IsEqual(expected.RefreshedInstanceCount);
        AssertThat(actual.DispelledCount).IsEqual(expected.DispelledCount);
        AssertThat(actual.FailureReason).IsEqual(expected.FailureReason);
    }

    private static void AssertStepParity(EffectStepResult actual, EffectStepResult expected)
    {
        AssertThat(actual.IsSuccess).IsEqual(expected.IsSuccess);
        AssertThat(actual.StepsAdvanced).IsEqual(expected.StepsAdvanced);
        AssertThat(actual.PeriodicExecutionCount).IsEqual(expected.PeriodicExecutionCount);
        AssertThat(actual.ExpiredCount).IsEqual(expected.ExpiredCount);
        AssertThat(actual.FailureReason).IsEqual(expected.FailureReason);
        for (int i = 0; i < expected.ExpiredEffects.Count; i++)
        {
            AssertEffectInstanceParity(actual.ExpiredEffects[i], expected.ExpiredEffects[i]);
        }
    }

    private static void AssertActivationParity(GasPlaygroundActivationOutcome actual, AbilityActivationResult expected)
    {
        AbilityActivationResult raw = actual.RawResult;
        AssertThat(raw.IsSuccess).IsEqual(expected.IsSuccess);
        AssertThat(raw.WasCommitted).IsEqual(expected.WasCommitted);
        AssertThat(raw.AbilityId).IsEqual(expected.AbilityId);
        AssertNullableEqual(raw.ExecutionSource, expected.ExecutionSource);
        AssertThat(raw.CustomExecutionInvoked).IsEqual(expected.CustomExecutionInvoked);
        AssertThat(raw.FailureReason).IsEqual(expected.FailureReason);

        AssertThat(raw.CooldownResult.HasValue).IsEqual(expected.CooldownResult.HasValue);
        if (expected.CooldownResult.HasValue)
        {
            AssertEffectApplyParity(raw.CooldownResult!.Value, expected.CooldownResult.Value);
        }

        AssertThat(raw.SelfEffectResults.Count).IsEqual(expected.SelfEffectResults.Count);
        for (int i = 0; i < expected.SelfEffectResults.Count; i++)
        {
            AssertThat(raw.SelfEffectResults[i].EffectId).IsEqual(expected.SelfEffectResults[i].EffectId);
            AssertEffectApplyParity(raw.SelfEffectResults[i].Result, expected.SelfEffectResults[i].Result);
        }

        AssertThat(raw.TargetResults.Count).IsEqual(expected.TargetResults.Count);
        AssertThat(actual.TargetOutcomes.Count).IsEqual(expected.TargetResults.Count);
        for (int i = 0; i < expected.TargetResults.Count; i++)
        {
            AbilityTargetExecutionResult actualTarget = raw.TargetResults[i];
            AbilityTargetExecutionResult expectedTarget = expected.TargetResults[i];
            AssertThat(actualTarget.TargetIndex).IsEqual(expectedTarget.TargetIndex);
            AssertThat(actualTarget.AppliedCount).IsEqual(expectedTarget.AppliedCount);
            AssertThat(actualTarget.FailedCount).IsEqual(expectedTarget.FailedCount);
            AssertThat(actualTarget.BlockedByImmunityCount).IsEqual(expectedTarget.BlockedByImmunityCount);
            AssertThat(actualTarget.AllSucceeded).IsEqual(expectedTarget.AllSucceeded);
            AssertThat(actualTarget.EffectOutcomes.Count).IsEqual(expectedTarget.EffectOutcomes.Count);
            for (int e = 0; e < expectedTarget.EffectOutcomes.Count; e++)
            {
                AssertThat(actualTarget.EffectOutcomes[e].EffectId).IsEqual(expectedTarget.EffectOutcomes[e].EffectId);
                AssertEffectApplyParity(actualTarget.EffectOutcomes[e].Result, expectedTarget.EffectOutcomes[e].Result);
            }
        }
    }

    private static void AssertNullableEqual<T>(T? actual, T? expected)
        where T : struct
    {
        AssertThat(actual.HasValue).IsEqual(expected.HasValue);
        if (expected.HasValue)
        {
            AssertThat(EqualityComparer<T>.Default.Equals(actual!.Value, expected.Value)).IsTrue();
        }
    }

    private static Dictionary<string, string> ComputeTresHashes(string resRoot)
    {
        string globalRoot = ProjectSettings.GlobalizePath(resRoot);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string filePath in Directory.EnumerateFiles(globalRoot, "*.tres", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            string relative = Path.GetRelativePath(globalRoot, filePath).Replace('\\', '/');
            hashes[relative] = hash;
        }

        return hashes;
    }

    private static void AssertHashesUnchanged(string resRoot, Dictionary<string, string> hashesBefore)
    {
        Dictionary<string, string> hashesAfter = ComputeTresHashes(resRoot);
        AssertThat(hashesAfter.Count).IsEqual(hashesBefore.Count);
        foreach (KeyValuePair<string, string> entry in hashesBefore)
        {
            AssertThat(hashesAfter.ContainsKey(entry.Key)).IsTrue();
            AssertThat(hashesAfter[entry.Key]).IsEqual(entry.Value);
        }
    }
}
