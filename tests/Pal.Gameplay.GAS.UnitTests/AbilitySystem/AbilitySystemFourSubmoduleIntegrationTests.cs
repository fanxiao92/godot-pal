using System.Collections.ObjectModel;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AbilitySystemFourSubmoduleIntegrationTests
{
    private static AttributeSetDefinition CreateCombatAttributes() => new(
    [
        new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
        new AttributeDefinition("Attack", defaultBaseValue: 20.0, minValue: 0.0),
        new AttributeDefinition("Defense", defaultBaseValue: 10.0, minValue: 0.0),
    ]);

    private static GasDefinitionRegistry CreateRegistry()
    {
        var armorAura = new EffectDefinition(
            effectId: "Effect.ArmorAura",
            durationType: EffectDurationType.Infinite,
            modifiers:
            [
                new EffectModifierSpec("Attack", AttributeModifierOp.Add, EffectMagnitude.Constant(10.0)),
                new EffectModifierSpec("Defense", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0)),
            ],
            grantedTags: [GameplayTag.Parse("Status.Buff.ArmorAura")]);

        var poisonDot = new EffectDefinition(
            effectId: "Effect.Poison",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [GameplayTag.Parse("Status.Debuff.Poison")],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-10.0), AttributeModifierOp.Add)]));

        var slash = new AbilityDefinition("Ability.Slash");
        var guard = new AbilityDefinition("Ability.Guard");

        return new GasDefinitionRegistry(
            effects: [armorAura, poisonDot],
            abilities: [slash, guard]);
    }

    [Fact]
    public void AbilitySystemDefinition_DefaultsRegistryToEmpty_AndSharesExplicitRegistryAcrossSubmodules()
    {
        var schema = CreateCombatAttributes();
        var defaultDef = new AbilitySystemDefinition(schema);
        Assert.Same(GasDefinitionRegistry.Empty, defaultDef.Registry);

        var defaultSystem = new AbilitySystem("hero.legacy", defaultDef);
        Assert.Same(GasDefinitionRegistry.Empty, defaultSystem.Registry);
        Assert.Same(GasDefinitionRegistry.Empty, defaultSystem.Effects.Registry);
        Assert.Same(GasDefinitionRegistry.Empty, defaultSystem.Abilities.Registry);
        Assert.Equal(GasFailureReason.UnknownEffect, defaultSystem.Effects.ApplyEffect("Effect.ArmorAura", new GrantSource("src")).FailureReason);
        Assert.Equal(GasFailureReason.UnknownAbility, defaultSystem.Abilities.GrantAbility("Ability.Slash", new GrantSource("src")).FailureReason);

        var registry = CreateRegistry();
        var configuredDef = new AbilitySystemDefinition(schema, registry: registry);
        Assert.Same(registry, configuredDef.Registry);

        var hero = new AbilitySystem("hero.xiaoyao", configuredDef);
        Assert.Same(registry, hero.Registry);
        Assert.Same(registry, hero.Effects.Registry);
        Assert.Same(registry, hero.Abilities.Registry);
    }

    [Fact]
    public void FourSubmodules_ShareSingleHandleGenerator_UnifiedProvenance_DirectOnlyCounting_AndAdvanceStep()
    {
        var registry = CreateRegistry();
        var hero = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes(), registry: registry));

        var weapon = new GrantSource("equip.jade_blade", "Equipment");
        var curse = new GrantSource("debuff.venom", "Debuff");

        var tagGrant = hero.Tags.Grant(GameplayTag.Parse("Equip.Weapon.Sword"), weapon);
        var modGrant = hero.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 5.0, weapon);
        var effectGrant = hero.Effects.ApplyEffect("Effect.ArmorAura", weapon);
        var abilityGrant = hero.Abilities.GrantAbility("Ability.Slash", weapon);
        var poisonGrant = hero.Effects.ApplyEffect("Effect.Poison", curse);

        Assert.True(tagGrant.IsSuccess);
        Assert.True(modGrant.IsSuccess);
        Assert.True(effectGrant.IsSuccess);
        Assert.True(abilityGrant.IsSuccess);
        Assert.True(poisonGrant.IsSuccess);

        // Shared monotonic handle generator: handles are strictly increasing across all 4 containers
        Assert.True(tagGrant.Handle < modGrant.Handle);
        Assert.True(modGrant.Handle < effectGrant.Handle);
        Assert.True(effectGrant.Handle < abilityGrant.Handle);
        Assert.True(abilityGrant.Handle < poisonGrant.Handle);

        // ActiveGrantCount counts only direct tags (1), direct modifiers (1), active effects (2), ability grants (1) = 5
        // (Effect-derived tags and modifiers are NOT double-counted!)
        Assert.Equal(5, hero.ActiveGrantCount);

        // Effect-derived tag & modifier are active on Tags/Attributes
        Assert.True(hero.Tags.HasTagExact(GameplayTag.Parse("Status.Buff.ArmorAura")));
        Assert.Equal(35.0, hero.Attributes.GetCurrentValue("Attack").Value); // 20 + 5 direct + 10 effect

        // TryGetGrant resolves all 4 kinds and does NOT expose effect-derived internal handles
        Assert.True(hero.TryGetGrant(tagGrant.Handle, out var recTag));
        Assert.Equal(AbilitySystemGrantKind.Tag, recTag.Kind);
        Assert.True(recTag.TagGrant.HasValue);

        Assert.True(hero.TryGetGrant(modGrant.Handle, out var recMod));
        Assert.Equal(AbilitySystemGrantKind.AttributeModifier, recMod.Kind);
        Assert.True(recMod.AttributeModifier.HasValue);

        Assert.True(hero.TryGetGrant(effectGrant.Handle, out var recEffect));
        Assert.Equal(AbilitySystemGrantKind.Effect, recEffect.Kind);
        Assert.NotNull(recEffect.Effect);
        Assert.Equal("Effect.ArmorAura", recEffect.Effect!.EffectId);

        Assert.True(hero.TryGetGrant(abilityGrant.Handle, out var recAbility));
        Assert.Equal(AbilitySystemGrantKind.Ability, recAbility.Kind);
        Assert.True(recAbility.AbilityGrant.HasValue);
        Assert.Equal("Ability.Slash", recAbility.AbilityGrant.Value.AbilityId);

        // Derived modifier handle from Effect.ArmorAura is NOT directly queryable/revocable on AbilitySystem
        var derivedModHandle = hero.Attributes.GetAllActiveModifiers()
            .Single(m => m.Modifier.AttributeId == "Defense").Handle;
        Assert.False(hero.TryGetGrant(derivedModHandle, out _));
        Assert.Equal(GasFailureReason.InvalidHandle, hero.Revoke(derivedModHandle).FailureReason);

        // Provenance snapshots across all 4 kinds (by all, source, category)
        var all = hero.GetActiveGrants();
        Assert.Equal(5, all.TotalCount);
        Assert.Single(all.TagGrants);
        Assert.Single(all.AttributeModifiers);
        Assert.Equal(2, all.Effects.Count);
        Assert.Single(all.AbilityGrants);

        var weaponGrants = hero.GetGrantsBySource(weapon);
        Assert.Equal(4, weaponGrants.TotalCount);
        Assert.Equal([tagGrant.Handle], weaponGrants.TagGrants.Select(static g => g.Handle).ToArray());
        Assert.Equal([modGrant.Handle], weaponGrants.AttributeModifiers.Select(static m => m.Handle).ToArray());
        Assert.Equal([effectGrant.Handle], weaponGrants.Effects.Select(static e => e.Handle).ToArray());
        Assert.Equal([abilityGrant.Handle], weaponGrants.AbilityGrants.Select(static a => a.Handle).ToArray());

        var equipCategory = hero.GetGrantsByCategory("Equipment");
        Assert.Equal(4, equipCategory.TotalCount);
        Assert.Single(equipCategory.Effects);
        Assert.Single(equipCategory.AbilityGrants);

        // AbilitySystem.Revoke(handle) revokes effects and abilities directly and reports AlreadyRevoked on repeat
        Assert.True(hero.Revoke(abilityGrant.Handle).IsSuccess);
        Assert.False(hero.Abilities.HasAbility("Ability.Slash"));
        Assert.Equal(GasFailureReason.AlreadyRevoked, hero.Revoke(abilityGrant.Handle).FailureReason);

        // AdvanceStep forwards cleanly to EffectContainer
        var stepResult = hero.AdvanceStep(2);
        Assert.True(stepResult.IsSuccess);
        Assert.Equal(2, stepResult.StepsAdvanced);
        Assert.Equal(2, stepResult.PeriodicExecutionCount);
        Assert.Equal(1, stepResult.ExpiredCount);
        Assert.Equal(80.0, hero.Attributes.GetCurrentValue("HP").Value);
        Assert.False(hero.Tags.HasTag(GameplayTag.Parse("Status.Debuff.Poison")));
        Assert.False(hero.Effects.HasActiveEffect("Effect.Poison"));
    }

    [Fact]
    public void RevokeBySource_AtomicallyClearsAllFourGrantKindsInSingleBatch_WithMergedNetNotifications()
    {
        var registry = CreateRegistry();
        var hero = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes(), registry: registry));

        var relic = new GrantSource("equip.ancient_relic", "Equipment");
        var keep = new GrantSource("buff.permanent_keep", "Buff");

        // Relic grants ALL 4 kinds, including overlapping tag & attribute with Effect.ArmorAura
        var directTag = hero.Tags.Grant(GameplayTag.Parse("Status.Buff.ArmorAura"), relic);
        var directMod = hero.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 5.0, relic);
        var activeEffect = hero.Effects.ApplyEffect("Effect.ArmorAura", relic);
        var ability1 = hero.Abilities.GrantAbility("Ability.Slash", relic);
        var ability2 = hero.Abilities.GrantAbility("Ability.Guard", relic);

        // Unrelated source grants must survive untouched
        var keptAbility = hero.Abilities.GrantAbility("Ability.Slash", keep);
        var keptTag = hero.Tags.Grant(GameplayTag.Parse("Status.Buff.Kept"), keep);

        Assert.Equal(2, hero.Tags.GetExactTagCount(GameplayTag.Parse("Status.Buff.ArmorAura")));
        Assert.Equal(35.0, hero.Attributes.GetCurrentValue("Attack").Value); // 20 + 5 + 10
        Assert.Equal(15.0, hero.Attributes.GetCurrentValue("Defense").Value); // 10 + 5

        var tagEvents = new List<TagChangedEvent>();
        var attrEvents = new List<AttributeChangedEvent>();
        hero.Tags.TagChanged += tagEvents.Add;
        hero.Attributes.AttributeChanged += attrEvents.Add;

        var result = hero.RevokeBySource(relic);

        Assert.True(result.IsSuccess);
        Assert.True(result.ToResult().IsSuccess);
        Assert.Equal(relic, result.Source);
        Assert.Equal(1, result.RevokedTagCount);
        Assert.Equal(1, result.RevokedAttributeModifierCount);
        Assert.Equal(1, result.RevokedEffectCount);
        Assert.Equal(2, result.RevokedAbilityCount);
        Assert.Equal(5, result.TotalRevokedCount);
        Assert.Equal(
            [directTag.Handle, directMod.Handle, activeEffect.Handle, ability1.Handle, ability2.Handle],
            result.RevokedHandles);
        Assert.IsType<ReadOnlyCollection<ActiveEffectInstance>>(result.RevokedEffects);
        Assert.IsType<ReadOnlyCollection<AbilityGrantRecord>>(result.RevokedAbilityGrants);

        // Single merged net notification pass:
        // Status.Buff.ArmorAura went 2 -> 0 in ONE event (not 2->1 then 1->0)
        var auraTagEvent = Assert.Single(tagEvents, e => e.Tag == GameplayTag.Parse("Status.Buff.ArmorAura"));
        Assert.Equal(2, auraTagEvent.OldCount);
        Assert.Equal(0, auraTagEvent.NewCount);

        // Attack went 35 -> 20 in ONE event (not 35->30 then 30->20)
        var attackEvent = Assert.Single(attrEvents, e => e.AttributeId == "Attack");
        Assert.Equal(35.0, attackEvent.OldCurrentValue);
        Assert.Equal(20.0, attackEvent.NewCurrentValue);

        var defenseEvent = Assert.Single(attrEvents, e => e.AttributeId == "Defense");
        Assert.Equal(15.0, defenseEvent.OldCurrentValue);
        Assert.Equal(10.0, defenseEvent.NewCurrentValue);

        // Relic grants are all gone; keep source grants remain intact (Slash still available via keep)
        Assert.Equal(2, hero.ActiveGrantCount);
        Assert.True(hero.Abilities.HasAbility("Ability.Slash"));
        Assert.False(hero.Abilities.HasAbility("Ability.Guard"));
        Assert.True(hero.Tags.HasTag(GameplayTag.Parse("Status.Buff.Kept")));
        Assert.True(hero.TryGetGrant(keptAbility.Handle, out _));
        Assert.True(hero.TryGetGrant(keptTag.Handle, out _));
        Assert.Empty(hero.GetGrantsBySource(relic).TagGrants);
        Assert.True(hero.GetGrantsBySource(relic).IsEmpty);
    }

    [Fact]
    public void RevokeBySource_PreservesClampPolicyRollbackSafety_WhenEffectAndAbilityGrantsExist()
    {
        var policy = new ToggleableFaultyClampPolicy();
        var registry = CreateRegistry();
        var hero = new AbilitySystem(
            "hero.xiaoyao",
            new AbilitySystemDefinition(CreateCombatAttributes(), clampPolicy: policy, registry: registry));

        var relic = new GrantSource("equip.cursed_relic", "Equipment");
        var effectGrant = hero.Effects.ApplyEffect("Effect.ArmorAura", relic);
        var abilityGrant = hero.Abilities.GrantAbility("Ability.Slash", relic);
        var tagGrant = hero.Tags.Grant(GameplayTag.Parse("Status.Curse.Bound"), relic);

        var eventsFired = 0;
        hero.Tags.TagChanged += _ => eventsFired++;
        hero.Attributes.AttributeChanged += _ => eventsFired++;

        policy.ReturnNonFinite = true;
        Assert.Throws<InvalidOperationException>(() => hero.RevokeBySource(relic));
        policy.ReturnNonFinite = false;

        // Zero state mutated across all 4 submodules and zero events dispatched
        Assert.Equal(0, eventsFired);
        Assert.Equal(3, hero.ActiveGrantCount);
        Assert.True(hero.Effects.TryGetEffect(effectGrant.Handle, out _));
        Assert.True(hero.Abilities.TryGetGrant(abilityGrant.Handle, out _));
        Assert.True(hero.Tags.TryGetGrant(tagGrant.Handle, out _));
        Assert.Equal(30.0, hero.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(15.0, hero.Attributes.GetCurrentValue("Defense").Value);
    }

    [Fact]
    public void RevokeBySource_RollsBackDirectAttributeModifiersAtomically_WhenSubsequentEffectRevocationThrowsInClampPolicy()
    {
        var policy = new AttributeTargetedFaultyClampPolicy();
        var registry = CreateRegistry();
        var hero = new AbilitySystem(
            "hero.xiaoyao",
            new AbilitySystemDefinition(CreateCombatAttributes(), clampPolicy: policy, registry: registry));

        var relic = new GrantSource("equip.dual_relic", "Equipment");
        var directMod = hero.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 5.0, relic);
        var effectGrant = hero.Effects.ApplyEffect("Effect.ArmorAura", relic);
        var tagGrant = hero.Tags.Grant(GameplayTag.Parse("Status.Curse.Bound"), relic);
        var abilityGrant = hero.Abilities.GrantAbility("Ability.Slash", relic);

        Assert.True(directMod.IsSuccess);
        Assert.True(effectGrant.IsSuccess);
        Assert.True(tagGrant.IsSuccess);
        Assert.True(abilityGrant.IsSuccess);
        Assert.Equal(35.0, hero.Attributes.GetCurrentValue("Attack").Value); // 20 + 5 direct + 10 effect
        Assert.Equal(15.0, hero.Attributes.GetCurrentValue("Defense").Value); // 10 + 5 effect

        var eventsFired = 0;
        hero.Tags.TagChanged += _ => eventsFired++;
        hero.Attributes.AttributeChanged += _ => eventsFired++;

        // Direct modifier revocation recalculates only Attack (succeeds), then Effect.ArmorAura revocation
        // recalculates Defense and throws — direct Attack modifier MUST roll back atomically.
        policy.ThrowOnAttributeId = "Defense";
        Assert.Throws<InvalidOperationException>(() => hero.RevokeBySource(relic));
        policy.ThrowOnAttributeId = null;

        Assert.Equal(0, eventsFired);
        Assert.Equal(4, hero.ActiveGrantCount);
        Assert.True(hero.Attributes.TryGetModifier(directMod.Handle, out _));
        Assert.True(hero.TryGetGrant(directMod.Handle, out _));
        Assert.True(hero.Effects.TryGetEffect(effectGrant.Handle, out _));
        Assert.True(hero.Tags.TryGetGrant(tagGrant.Handle, out _));
        Assert.True(hero.Abilities.TryGetGrant(abilityGrant.Handle, out _));
        Assert.Equal(35.0, hero.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(15.0, hero.Attributes.GetCurrentValue("Defense").Value);

        // Once clamp policy stops throwing, RevokeBySource succeeds cleanly and removes all 4 grants.
        var retry = hero.RevokeBySource(relic);
        Assert.True(retry.IsSuccess);
        Assert.Equal(4, retry.TotalRevokedCount);
        Assert.Equal(0, hero.ActiveGrantCount);
        Assert.Equal(20.0, hero.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(10.0, hero.Attributes.GetCurrentValue("Defense").Value);
    }

    private sealed class ToggleableFaultyClampPolicy : IAttributeClampPolicy
    {
        public bool ReturnNonFinite { get; set; }

        public double Clamp(in AttributeClampContext context)
            => ReturnNonFinite ? double.NaN : context.ClampedValue;
    }

    private sealed class AttributeTargetedFaultyClampPolicy : IAttributeClampPolicy
    {
        public string? ThrowOnAttributeId { get; set; }

        public double Clamp(in AttributeClampContext context)
        {
            if (ThrowOnAttributeId is not null
                && string.Equals(context.Definition.AttributeId, ThrowOnAttributeId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Simulated clamp failure for {context.Definition.AttributeId}.");
            }

            return context.ClampedValue;
        }
    }
}
