using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GasRuntimeStateExportTests
{
    private static readonly GameplayTag TagDirectBuff = GameplayTag.Parse("Status.Buff.Direct");
    private static readonly GameplayTag TagEffectBuff = GameplayTag.Parse("Status.Buff.Fury");
    private static readonly GameplayTag TagEquipTag = GameplayTag.Parse("Equip.Armor.Plate");

    private static AbilitySystem CreateSystem()
    {
        var attrs = new AttributeSetDefinition(
        [
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("Attack", defaultBaseValue: 20.0, minValue: 0.0),
        ]);

        var fury = new EffectDefinition(
            effectId: "Effect.Fury",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("Attack", AttributeModifierOp.Add, EffectMagnitude.FromParameter("bonus", defaultValue: 10.0))],
            grantedTags: [TagEffectBuff],
            periodic: new EffectPeriodicSpec(
                periodSteps: 2,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-5.0), AttributeModifierOp.Add)]),
            maxStacks: 1,
            refreshDuration: false);

        var armorAura = new EffectDefinition(
            effectId: "Effect.ArmorAura",
            durationType: EffectDurationType.Infinite,
            modifiers: [new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(50.0))],
            grantedTags: [TagEquipTag]);

        var slash = new AbilityDefinition("Ability.Slash");
        var guard = new AbilityDefinition("Ability.Guard");

        Assert.True(GasDefinitionRegistry.TryCreate([fury, armorAura], [slash, guard], out var registry, out _));
        return new AbilitySystem("hero.1", new AbilitySystemDefinition(attrs, registry: registry));
    }

    [Fact]
    public void ExportState_CapturesMinimalNonDerivableStateInOriginalOrder_WithoutDerivedGrantsOrHandles()
    {
        var system = CreateSystem();
        var srcBuff1 = new GrantSource("buff.1", "Buff");
        var srcBuff2 = new GrantSource("buff.2", "Buff");
        var srcSkill = new GrantSource("level.unlock", "Progression");

        // Equip/direct grants + effect grants (with derived modifiers and tags)
        Assert.True(system.Attributes.SetBaseValue("Attack", 25.0).IsSuccess);
        Assert.True(system.Tags.Grant(TagDirectBuff, srcBuff1).IsSuccess);
        Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 5.0, srcBuff1).IsSuccess);
        Assert.True(system.Effects.ApplyEffect(
            "Effect.Fury",
            srcBuff1,
            new EffectApplyOptions(
                parameters: [new KeyValuePair<string, double>("bonus", 12.0)],
                durationOverride: EffectDurationOverride.Steps(3))).IsSuccess);
        Assert.True(system.Effects.ApplyEffect(
            "Effect.Fury",
            srcBuff2,
            EffectApplyOptions.WithDuration(EffectDurationOverride.Infinite)).IsSuccess);
        Assert.True(system.Abilities.GrantAbility("Ability.Slash", srcSkill).IsSuccess);
        Assert.True(system.AdvanceStep(1).IsSuccess);

        var snapshot = system.ExportState();

        // Attribute BaseValues in schema order (no CurrentValue persisted)
        Assert.Equal(3, snapshot.AttributeBaseValues.Count);
        Assert.Equal(new AttributeBaseValueSnapshot("MaxHP", 100.0), snapshot.AttributeBaseValues[0]);
        Assert.Equal(new AttributeBaseValueSnapshot("HP", 100.0), snapshot.AttributeBaseValues[1]);
        Assert.Equal(new AttributeBaseValueSnapshot("Attack", 25.0), snapshot.AttributeBaseValues[2]);

        // Direct tags ONLY (Effect.Fury's derived TagEffectBuff must NOT appear in DirectTagGrants)
        var directTag = Assert.Single(snapshot.DirectTagGrants);
        Assert.Equal(TagDirectBuff, directTag.Tag);
        Assert.Equal(srcBuff1, directTag.Source);

        // Direct modifiers ONLY (Effect.Fury's derived Attack+12 must NOT appear in DirectAttributeModifiers)
        var directMod = Assert.Single(snapshot.DirectAttributeModifiers);
        Assert.Equal("Attack", directMod.AttributeId);
        Assert.Equal(AttributeModifierOp.Add, directMod.Operation);
        Assert.Equal(5.0, directMod.Magnitude);
        Assert.Equal(0, directMod.Priority);
        Assert.Equal(srcBuff1, directMod.Source);

        // Alive effects in original grant order with remaining steps, period progress, and locked magnitudes
        Assert.Equal(2, snapshot.ActiveEffects.Count);
        var firstEffect = snapshot.ActiveEffects[0];
        Assert.Equal(srcBuff1, firstEffect.Source);
        Assert.Equal("Effect.Fury", firstEffect.EffectId);
        Assert.False(firstEffect.IsInfinite);
        Assert.Equal(2, firstEffect.RemainingSteps);
        Assert.Equal(1, firstEffect.PeriodElapsedSteps);
        var lockedMod = Assert.Single(firstEffect.ResolvedModifiers);
        Assert.Equal(new AttributeModifier("Attack", AttributeModifierOp.Add, 12.0), lockedMod);
        var lockedPeriodic = Assert.Single(firstEffect.ResolvedPeriodicChanges);
        Assert.Equal(new ResolvedBaseValueChange("HP", AttributeModifierOp.Add, -5.0), lockedPeriodic);

        var secondEffect = snapshot.ActiveEffects[1];
        Assert.Equal(srcBuff2, secondEffect.Source);
        Assert.Equal("Effect.Fury", secondEffect.EffectId);
        Assert.True(secondEffect.IsInfinite);
        Assert.Null(secondEffect.RemainingSteps);
        Assert.Equal(0, secondEffect.PeriodElapsedSteps);

        // Ability grants in original order
        var abilityGrant = Assert.Single(snapshot.AbilityGrants);
        Assert.Equal("Ability.Slash", abilityGrant.AbilityId);
        Assert.Equal(srcSkill, abilityGrant.Source);
    }

    [Fact]
    public void ExportState_WithExcludedSourceCategories_ExcludesAllFourGrantKindsCaseInsensitively()
    {
        var system = CreateSystem();
        var equip = new GrantSource("equip.armor", "Equipment");
        var equipLower = new GrantSource("equip.ring", "equipment");
        var buff = new GrantSource("buff.potion", "Buff");
        var progression = new GrantSource("level.5", "Progression");

        Assert.True(system.Tags.Grant(TagEquipTag, equip).IsSuccess);
        Assert.True(system.Tags.Grant(TagDirectBuff, buff).IsSuccess);
        Assert.True(system.Attributes.AddModifier("MaxHP", AttributeModifierOp.Add, 50.0, equip).IsSuccess);
        Assert.True(system.Attributes.SetBaseValue("HP", 140.0).IsSuccess);
        Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 4.0, buff).IsSuccess);
        Assert.True(system.Effects.ApplyEffect("Effect.ArmorAura", equipLower).IsSuccess);
        Assert.True(system.Effects.ApplyEffect("Effect.Fury", buff).IsSuccess);
        Assert.True(system.Abilities.GrantAbility("Ability.Guard", equip).IsSuccess);
        Assert.True(system.Abilities.GrantAbility("Ability.Slash", progression).IsSuccess);

        var options = new GasStateExportOptions(["EQUIPMENT"]);
        var snapshot = system.ExportState(options);

        // BaseValues preserved (including HP = 140)
        Assert.Equal(new AttributeBaseValueSnapshot("HP", 140.0), snapshot.AttributeBaseValues[1]);

        // All 4 grant kinds excluded "Equipment"/"equipment", retaining non-excluded grants
        var tag = Assert.Single(snapshot.DirectTagGrants);
        Assert.Equal(buff, tag.Source);

        var mod = Assert.Single(snapshot.DirectAttributeModifiers);
        Assert.Equal(buff, mod.Source);

        var effect = Assert.Single(snapshot.ActiveEffects);
        Assert.Equal(buff, effect.Source);
        Assert.Equal("Effect.Fury", effect.EffectId);

        var ability = Assert.Single(snapshot.AbilityGrants);
        Assert.Equal(progression, ability.Source);
        Assert.Equal("Ability.Slash", ability.AbilityId);
    }

    [Fact]
    public void ExportState_SnapshotAndOptionsAreImmutable_AndUnaffectedBySubsequentRuntimeMutations()
    {
        var categories = new List<string> { " Equipment ", "equipment", "Aura" };
        var options = new GasStateExportOptions(categories);
        categories.Add("Buff");

        Assert.Equal(["Equipment", "Aura"], options.ExcludedSourceCategories);
        Assert.True(options.IsCategoryExcluded("EQUIPMENT"));
        Assert.True(options.IsCategoryExcluded("aura"));
        Assert.False(options.IsCategoryExcluded("Buff"));
        Assert.False(options.IsCategoryExcluded(null));
        Assert.False(options.IsCategoryExcluded(" "));
        Assert.Throws<ArgumentException>(() => new GasStateExportOptions(["Valid", " "]));

        var system = CreateSystem();
        var uncategorized = new GrantSource("innate.1");
        Assert.True(system.Tags.Grant(TagDirectBuff, uncategorized).IsSuccess);
        Assert.True(system.Effects.ApplyEffect("Effect.Fury", uncategorized).IsSuccess);

        var snapshot = system.ExportState(options);

        // Mutate live system after export; previously exported snapshot must remain unchanged
        Assert.True(system.Attributes.SetBaseValue("Attack", 99.0).IsSuccess);
        Assert.True(system.RevokeBySource(uncategorized).IsSuccess);

        Assert.Equal(new AttributeBaseValueSnapshot("Attack", 20.0), snapshot.AttributeBaseValues[2]);
        Assert.Single(snapshot.DirectTagGrants);
        Assert.Single(snapshot.ActiveEffects);
        Assert.Equal(3, snapshot.ActiveEffects[0].RemainingSteps);

        // Defensive copying on manual DTO construction
        var mutableMods = new List<AttributeModifier> { new("Attack", AttributeModifierOp.Add, 5.0) };
        var mutablePeriodic = new List<ResolvedBaseValueChange> { new("HP", AttributeModifierOp.Add, -2.0) };
        var effectSnap = new ActiveEffectInstanceSnapshot(
            uncategorized,
            "Effect.Fury",
            isInfinite: false,
            remainingSteps: 2,
            periodElapsedSteps: 1,
            resolvedModifiers: mutableMods,
            resolvedPeriodicChanges: mutablePeriodic);
        mutableMods.Clear();
        mutablePeriodic.Clear();

        Assert.Single(effectSnap.ResolvedModifiers);
        Assert.Single(effectSnap.ResolvedPeriodicChanges);
        Assert.Contains("Effect.Fury", effectSnap.ToString());
    }

    [Fact]
    public void ExportState_PreservesOriginalGrantOrderAcrossMultipleDirectAndEffectGrants()
    {
        var system = CreateSystem();
        var src1 = new GrantSource("src.1", "Buff");
        var src2 = new GrantSource("src.2", "Buff");
        var src3 = new GrantSource("src.3", "Buff");

        Assert.True(system.Tags.Grant(TagDirectBuff, src3).IsSuccess);
        Assert.True(system.Tags.Grant(TagEquipTag, src1).IsSuccess);

        Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 3.0, src2).IsSuccess);
        Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 7.0, src1).IsSuccess);

        Assert.True(system.Effects.ApplyEffect("Effect.Fury", src2).IsSuccess);
        Assert.True(system.Effects.ApplyEffect("Effect.Fury", src1).IsSuccess);

        Assert.True(system.Abilities.GrantAbility("Ability.Guard", src3).IsSuccess);
        Assert.True(system.Abilities.GrantAbility("Ability.Slash", src1).IsSuccess);

        var snapshot = system.ExportState();

        Assert.Equal([src3, src1], snapshot.DirectTagGrants.Select(x => x.Source));
        Assert.Equal([src2, src1], snapshot.DirectAttributeModifiers.Select(x => x.Source));
        Assert.Equal([src2, src1], snapshot.ActiveEffects.Select(x => x.Source));
        Assert.Equal(["Ability.Guard", "Ability.Slash"], snapshot.AbilityGrants.Select(x => x.AbilityId));
    }
}
