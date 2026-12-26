using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class EffectContainerCoreTests
{
    private static AttributeSetDefinition CreateStandardAttributes()
        => new([
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 80.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("ATK", defaultBaseValue: 20.0, minValue: 0.0),
            new AttributeDefinition("DEF", defaultBaseValue: 10.0, minValue: 0.0),
        ]);

    [Fact]
    public void InstantEffect_ModifiesBaseValuePermanentlyAcrossOperations_AndCreatesNoActiveInstance()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var damage = new EffectDefinition(
            "Effect.Damage",
            EffectDurationType.Instant,
            instantChanges:
            [
                new EffectBaseValueChange("HP", EffectMagnitude.Constant(-25.0), AttributeModifierOp.Add),
                new EffectBaseValueChange("ATK", EffectMagnitude.Constant(0.5), AttributeModifierOp.Multiply),
                new EffectBaseValueChange("DEF", EffectMagnitude.Constant(42.0), AttributeModifierOp.Override),
            ]);
        var registry = new GasDefinitionRegistry([damage]);
        var effects = new EffectContainer(tags, attrs, registry);

        var result = effects.ApplyEffect("effect.damage", new GrantSource("Skill.Slash", "Skill"));

        Assert.True(result.IsSuccess);
        Assert.True(result.WasInstant);
        Assert.False(result.HasActiveInstance);
        Assert.Equal(GrantHandle.Invalid, result.Handle);
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Empty(effects.GetActiveEffects());

        Assert.Equal(55.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(55.0, attrs.GetCurrentValue("HP").Value);
        Assert.Equal(30.0, attrs.GetBaseValue("ATK").Value);
        Assert.Equal(42.0, attrs.GetBaseValue("DEF").Value);
    }

    [Fact]
    public void InstantEffect_RollsBackAllBaseValueChangesWhenClampPolicyThrows()
    {
        var throwingPolicy = new ThrowingClampPolicy("DEF");
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes(), throwingPolicy);
        var multiChange = new EffectDefinition(
            "Effect.MultiInstant",
            EffectDurationType.Instant,
            instantChanges:
            [
                new EffectBaseValueChange("HP", EffectMagnitude.Constant(-30.0)),
                new EffectBaseValueChange("DEF", EffectMagnitude.Constant(5.0)),
            ]);
        var registry = new GasDefinitionRegistry([multiChange]);
        var effects = new EffectContainer(tags, attrs, registry);

        throwingPolicy.ShouldThrow = true;

        Assert.Throws<InvalidOperationException>(() =>
            effects.ApplyEffect("Effect.MultiInstant", new GrantSource("Skill.Boom")));

        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(80.0, attrs.GetCurrentValue("HP").Value);
        Assert.Equal(10.0, attrs.GetBaseValue("DEF").Value);
        Assert.Equal(0, effects.ActiveEffectCount);
    }

    [Fact]
    public void DurationAndInfiniteEffects_MountDerivedModifiersAndTags_WithoutPollutingBaseValue_AndSupportCombinedPeriodicConfig()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var buffTag = GameplayTag.Parse("State.Buff.RegenAura");
        var regenBuff = new EffectDefinition(
            "Effect.RegenAura",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers:
            [
                new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(50.0)),
                new EffectModifierSpec("ATK", AttributeModifierOp.Multiply, EffectMagnitude.Constant(0.25)),
            ],
            grantedTags: [buffTag],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(10.0))],
                executePeriodicOnApplication: false));
        var infiniteGuard = new EffectDefinition(
            "Effect.GuardStance",
            EffectDurationType.Infinite,
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(15.0))],
            grantedTags: [GameplayTag.Parse("State.Buff.Guard")]);
        var registry = new GasDefinitionRegistry([regenBuff, infiniteGuard]);
        var effects = new EffectContainer(tags, attrs, registry);

        var applyRegen = effects.ApplyEffect("Effect.RegenAura", new GrantSource("Spell.Regen", "Spell"));
        var applyGuard = effects.ApplyEffect("Effect.GuardStance", new GrantSource("Armor.Shield", "Equipment"));

        Assert.True(applyRegen.IsSuccess);
        Assert.True(applyRegen.HasActiveInstance);
        Assert.True(applyRegen.IsEffective);
        Assert.False(applyRegen.WasInstant);
        Assert.True(applyGuard.IsSuccess);
        Assert.True(applyGuard.IsEffective);

        // ExecutePeriodicOnApplication = false -> HP base value untouched on application.
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(100.0, attrs.GetBaseValue("MaxHP").Value);
        Assert.Equal(150.0, attrs.GetCurrentValue("MaxHP").Value);
        Assert.Equal(20.0, attrs.GetBaseValue("ATK").Value);
        Assert.Equal(25.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal(10.0, attrs.GetBaseValue("DEF").Value);
        Assert.Equal(25.0, attrs.GetCurrentValue("DEF").Value);
        Assert.True(tags.HasTag(buffTag));
        Assert.True(tags.HasTag(GameplayTag.Parse("State.Buff.Guard")));

        // Verify provenance carries combined ongoing modifiers and periodic changes.
        Assert.True(effects.TryGetEffect(applyRegen.Handle, out var regenInstance));
        Assert.False(regenInstance.IsInfinite);
        Assert.Equal(3, regenInstance.RemainingSteps);
        Assert.Equal(1, regenInstance.PeriodSteps);
        Assert.Equal(0, regenInstance.PeriodElapsedSteps);
        Assert.Equal(2, regenInstance.ResolvedModifiers.Count);
        Assert.Single(regenInstance.ResolvedPeriodicChanges);
        Assert.Equal(10.0, regenInstance.ResolvedPeriodicChanges[0].Magnitude);

        // Revoking removes derived modifiers and tags cleanly without polluting BaseValue.
        var revokeRegen = effects.Revoke(applyRegen.Handle);
        Assert.True(revokeRegen.IsSuccess);
        Assert.Equal(100.0, attrs.GetBaseValue("MaxHP").Value);
        Assert.Equal(100.0, attrs.GetCurrentValue("MaxHP").Value);
        Assert.Equal(20.0, attrs.GetBaseValue("ATK").Value);
        Assert.Equal(20.0, attrs.GetCurrentValue("ATK").Value);
        Assert.False(tags.HasTag(buffTag));
        Assert.True(tags.HasTag(GameplayTag.Parse("State.Buff.Guard")));
        Assert.Equal(1, effects.ActiveEffectCount);
    }

    [Fact]
    public void PeriodicEffect_WithExecutePeriodicOnApplication_TriggersOnceWhenEffective_AndRollsBackAtomicallyOnClampThrow()
    {
        var policy = new ThrowingClampPolicy("HP");
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes(), policy);
        var hotTag = GameplayTag.Parse("State.Hot");
        var hotEffect = new EffectDefinition(
            "Effect.Hot",
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(50.0))],
            grantedTags: [hotTag],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(40.0))],
                executePeriodicOnApplication: true));
        var registry = new GasDefinitionRegistry([hotEffect]);
        var effects = new EffectContainer(tags, attrs, registry);

        // First test rollback when clamp policy throws during application.
        policy.ShouldThrow = true;
        Assert.Throws<InvalidOperationException>(() =>
            effects.ApplyEffect("Effect.Hot", new GrantSource("Potion.A")));
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(100.0, attrs.GetCurrentValue("MaxHP").Value);
        Assert.False(tags.HasTag(hotTag));

        // Now succeed: MaxHP becomes 150 first, then HP +40 raises BaseValue from 80 to 120 (not clamped to 100!).
        policy.ShouldThrow = false;
        var applied = effects.ApplyEffect("Effect.Hot", new GrantSource("Potion.A"));
        Assert.True(applied.IsSuccess);
        Assert.True(applied.IsEffective);
        Assert.Equal(150.0, attrs.GetCurrentValue("MaxHP").Value);
        Assert.Equal(120.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(120.0, attrs.GetCurrentValue("HP").Value);
        Assert.True(tags.HasTag(hotTag));
    }

    [Fact]
    public void DirectAndEffectDerivedGrants_AreIsolatedInUnderlyingContainers()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var sharedSource = new GrantSource("Sword.Excalibur", "Equipment");
        var directTag = GameplayTag.Parse("State.Equipped");
        var derivedTag = GameplayTag.Parse("State.Buff.Holy");

        var aura = new EffectDefinition(
            "Effect.HolyAura",
            EffectDurationType.Infinite,
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(10.0))],
            grantedTags: [derivedTag]);
        var registry = new GasDefinitionRegistry([aura]);
        var effects = new EffectContainer(tags, attrs, registry);

        var directTagGrant = tags.Grant(directTag, sharedSource);
        var directModGrant = attrs.AddModifier("ATK", AttributeModifierOp.Add, 5.0, sharedSource);
        var effectGrant = effects.ApplyEffect("Effect.HolyAura", sharedSource);

        Assert.True(directTagGrant.IsSuccess);
        Assert.True(directModGrant.IsSuccess);
        Assert.True(effectGrant.IsSuccess);
        Assert.Equal(35.0, attrs.GetCurrentValue("ATK").Value);
        Assert.True(tags.HasTag(directTag));
        Assert.True(tags.HasTag(derivedTag));

        // Attempting to revoke derived tag/modifier handles directly on Tags/Attributes must fail safely.
        var derivedTagHandle = tags.GetGrantsBySource(sharedSource).Single(g => g.Tag == derivedTag).Handle;
        var derivedModHandle = attrs.GetModifiersBySource(sharedSource).Single(m => m.Handle != directModGrant.Handle).Handle;
        Assert.Equal(GasFailureReason.InvalidHandle, tags.Revoke(derivedTagHandle).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, attrs.RevokeModifier(derivedModHandle).FailureReason);

        // Revoking by source directly on Tags and Attributes only revokes direct grants; effect-derived stay intact.
        var tagSourceRevoke = tags.RevokeBySource(sharedSource);
        var attrSourceRevoke = attrs.RevokeBySource(sharedSource);

        Assert.True(tagSourceRevoke.IsSuccess);
        Assert.Single(tagSourceRevoke.RevokedGrants);
        Assert.Equal(directTagGrant.Handle, tagSourceRevoke.RevokedGrants[0].Handle);
        Assert.False(tags.HasTag(directTag));
        Assert.True(tags.HasTag(derivedTag));

        Assert.True(attrSourceRevoke.IsSuccess);
        Assert.Single(attrSourceRevoke.RevokedHandles);
        Assert.Equal(directModGrant.Handle, attrSourceRevoke.RevokedHandles[0]);
        Assert.Equal(30.0, attrs.GetCurrentValue("ATK").Value);

        // Revoking the effect cleanly removes its derived modifier and derived tag.
        Assert.True(effects.Revoke(effectGrant.Handle).IsSuccess);
        Assert.Equal(20.0, attrs.GetCurrentValue("ATK").Value);
        Assert.False(tags.HasTag(derivedTag));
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
