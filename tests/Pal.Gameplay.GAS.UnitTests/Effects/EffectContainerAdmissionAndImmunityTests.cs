using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class EffectContainerAdmissionAndImmunityTests
{
    private static readonly GameplayTag StateAlive = GameplayTag.Parse("State.Alive");
    private static readonly GameplayTag StateStunned = GameplayTag.Parse("State.Debuff.Stunned");
    private static readonly GameplayTag StatePoisoned = GameplayTag.Parse("State.Debuff.Poisoned");
    private static readonly GameplayTag StateImmuneDebuff = GameplayTag.Parse("State.Immune.Debuff");
    private static readonly GameplayTag EffectDebuff = GameplayTag.Parse("Effect.Debuff");
    private static readonly GameplayTag EffectDebuffPoison = GameplayTag.Parse("Effect.Debuff.Poison");
    private static readonly GameplayTag EffectDebuffBurn = GameplayTag.Parse("Effect.Debuff.Burn");
    private static readonly GameplayTag EffectMagic = GameplayTag.Parse("Effect.Magic");
    private static readonly GameplayTag EffectBuffHaste = GameplayTag.Parse("Effect.Buff.Haste");

    private static AttributeSetDefinition CreateStandardAttributes()
        => new([
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 80.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("ATK", defaultBaseValue: 20.0, minValue: 0.0),
            new AttributeDefinition("DEF", defaultBaseValue: 10.0, minValue: 0.0),
        ]);

    [Fact]
    public void ApplicationQuery_RejectsUnmetInstantAndOngoingEffects_WithZeroSideEffects_AndAdmitsWhenSatisfied()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));
        tags.Subscribe(e => tagEvents.Add(e));

        var healOnlyAlive = new EffectDefinition(
            "Effect.HealAlive",
            EffectDurationType.Instant,
            applicationQuery: GameplayTagQuery.AllTags(StateAlive),
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(15.0))]);

        var hasteNoStun = new EffectDefinition(
            "Effect.HasteNoStun",
            EffectDurationType.Duration,
            durationSteps: 3,
            applicationQuery: GameplayTagQuery.And(
                GameplayTagQuery.AllTags(StateAlive),
                GameplayTagQuery.NoTags(StateStunned)),
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(10.0))],
            grantedTags: [GameplayTag.Parse("State.Buff.Haste")]);

        var registry = new GasDefinitionRegistry([healOnlyAlive, hasteNoStun]);
        var effects = new EffectContainer(tags, attrs, registry);

        // Missing State.Alive -> both instant and ongoing rejected with zero side effects
        var instantFail = effects.ApplyEffect("Effect.HealAlive", new GrantSource("Skill.Heal"));
        Assert.True(instantFail.IsFailure);
        Assert.Equal(GasFailureReason.ApplicationRequirementNotMet, instantFail.FailureReason);
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);

        var ongoingFail = effects.ApplyEffect("Effect.HasteNoStun", new GrantSource("Skill.Haste"));
        Assert.True(ongoingFail.IsFailure);
        Assert.Equal(GasFailureReason.ApplicationRequirementNotMet, ongoingFail.FailureReason);
        Assert.Equal(20.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);

        // Grant State.Alive -> both now pass admission
        tags.Grant(StateAlive, new GrantSource("Actor.Lifecycle"));
        tagEvents.Clear();

        var instantOk = effects.ApplyEffect("Effect.HealAlive", new GrantSource("Skill.Heal"));
        Assert.True(instantOk.IsSuccess);
        Assert.True(instantOk.WasInstant);
        Assert.Equal(95.0, attrs.GetBaseValue("HP").Value);
        Assert.Single(attrEvents);

        var ongoingOk = effects.ApplyEffect("Effect.HasteNoStun", new GrantSource("Skill.Haste"));
        Assert.True(ongoingOk.IsSuccess);
        Assert.True(ongoingOk.IsEffective);
        Assert.Equal(30.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal(1, effects.ActiveEffectCount);

        // Adding State.Debuff.Stunned blocks subsequent application of HasteNoStun
        tags.Grant(StateStunned, new GrantSource("Enemy.Bash"));
        attrEvents.Clear();
        tagEvents.Clear();

        var blockedByStun = effects.ApplyEffect("Effect.HasteNoStun", new GrantSource("Skill.Haste.2"));
        Assert.True(blockedByStun.IsFailure);
        Assert.Equal(GasFailureReason.ApplicationRequirementNotMet, blockedByStun.FailureReason);
        Assert.Equal(1, effects.ActiveEffectCount);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);
    }

    [Fact]
    public void DynamicImmunity_BlocksMatchingIncomingInstantAndOngoingEffectsHierarchically_WithZeroSideEffects()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));
        tags.Subscribe(e => tagEvents.Add(e));

        var debuffImmunity = new EffectDefinition(
            "Effect.DebuffBarrier",
            EffectDurationType.Infinite,
            grantedTags: [StateImmuneDebuff],
            immunityQuery: GameplayTagQuery.AnyTags(EffectDebuff));

        var poisonOngoing = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffPoison],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-5.0))],
            grantedTags: [StatePoisoned]);

        var poisonInstant = new EffectDefinition(
            "Effect.VenomBurst",
            EffectDurationType.Instant,
            effectTags: [EffectDebuffPoison],
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-25.0))]);

        var hasteBuff = new EffectDefinition(
            "Effect.Haste",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectBuffHaste],
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(8.0))]);

        var registry = new GasDefinitionRegistry([debuffImmunity, poisonOngoing, poisonInstant, hasteBuff]);
        var effects = new EffectContainer(tags, attrs, registry);

        var barrierApply = effects.ApplyEffect("Effect.DebuffBarrier", new GrantSource("Accessory.Amulet", "Equipment"));
        Assert.True(barrierApply.IsSuccess);
        attrEvents.Clear();
        tagEvents.Clear();

        // Effect.Debuff.Poison matches hierarchical ImmunityQuery AnyTags(Effect.Debuff)
        var poisonRes = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.Spider"));
        Assert.True(poisonRes.IsFailure);
        Assert.Equal(GasFailureReason.BlockedByImmunity, poisonRes.FailureReason);
        Assert.Equal(10.0, attrs.GetCurrentValue("DEF").Value);
        Assert.False(tags.HasTag(StatePoisoned));
        Assert.Equal(1, effects.ActiveEffectCount);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);

        // Instant effect tagged with Effect.Debuff.Poison is also blocked with zero HP change
        var burstRes = effects.ApplyEffect("Effect.VenomBurst", new GrantSource("Enemy.Spider"));
        Assert.True(burstRes.IsFailure);
        Assert.Equal(GasFailureReason.BlockedByImmunity, burstRes.FailureReason);
        Assert.Equal(80.0, attrs.GetBaseValue("HP").Value);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);

        // Non-matching buff effect is admitted normally
        var hasteRes = effects.ApplyEffect("Effect.Haste", new GrantSource("Ally.Spell"));
        Assert.True(hasteRes.IsSuccess);
        Assert.Equal(28.0, attrs.GetCurrentValue("ATK").Value);
        Assert.Equal(2, effects.ActiveEffectCount);

        // Revoking immunity source immediately allows previously blocked debuffs
        var revokeRes = effects.Revoke(barrierApply.Handle);
        Assert.True(revokeRes.IsSuccess);

        var poisonAfterRevoke = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.Spider.2"));
        Assert.True(poisonAfterRevoke.IsSuccess);
        Assert.Equal(5.0, attrs.GetCurrentValue("DEF").Value);
        Assert.True(tags.HasTag(StatePoisoned));
    }

    [Fact]
    public void DynamicImmunity_HonorsExactAndCompositeQueries_AndApplicationQueryTakesPrecedenceOverImmunity()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        // Immune only to effects that are BOTH Effect.Debuff AND Effect.Magic (exact match on Burn not required)
        var magicDebuffWard = new EffectDefinition(
            "Effect.MagicDebuffWard",
            EffectDurationType.Infinite,
            immunityQuery: GameplayTagQuery.And(
                GameplayTagQuery.AllTags(EffectDebuff, EffectMagic),
                GameplayTagQuery.NoTagsExact(EffectDebuffBurn)));

        var magicPoison = new EffectDefinition(
            "Effect.MagicPoison",
            EffectDurationType.Duration,
            durationSteps: 2,
            effectTags: [EffectDebuffPoison, EffectMagic],
            applicationQuery: GameplayTagQuery.AllTags(StateAlive),
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-3.0))]);

        var magicBurn = new EffectDefinition(
            "Effect.MagicBurn",
            EffectDurationType.Duration,
            durationSteps: 2,
            effectTags: [EffectDebuffBurn, EffectMagic],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-4.0))]);

        var physicalPoison = new EffectDefinition(
            "Effect.PhysicalPoison",
            EffectDurationType.Duration,
            durationSteps: 2,
            effectTags: [EffectDebuffPoison],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-2.0))]);

        var registry = new GasDefinitionRegistry([magicDebuffWard, magicPoison, magicBurn, physicalPoison]);
        var effects = new EffectContainer(tags, attrs, registry);
        Assert.True(effects.ApplyEffect("Effect.MagicDebuffWard", new GrantSource("Buff.Ward")).IsSuccess);

        // ApplicationQuery fails BEFORE ImmunityQuery check
        var missingAlive = effects.ApplyEffect("Effect.MagicPoison", new GrantSource("Enemy.Mage"));
        Assert.Equal(GasFailureReason.ApplicationRequirementNotMet, missingAlive.FailureReason);

        // Once State.Alive is present, ImmunityQuery blocks MagicPoison
        tags.Grant(StateAlive, new GrantSource("Actor.Lifecycle"));
        var blockedMagicPoison = effects.ApplyEffect("Effect.MagicPoison", new GrantSource("Enemy.Mage"));
        Assert.Equal(GasFailureReason.BlockedByImmunity, blockedMagicPoison.FailureReason);

        // MagicBurn excluded by NoTagsExact(Effect.Debuff.Burn) -> allowed
        Assert.True(effects.ApplyEffect("Effect.MagicBurn", new GrantSource("Enemy.Pyro")).IsSuccess);

        // PhysicalPoison lacks Effect.Magic -> allowed
        Assert.True(effects.ApplyEffect("Effect.PhysicalPoison", new GrantSource("Enemy.Viper")).IsSuccess);
        Assert.Equal(4.0, attrs.GetCurrentValue("DEF").Value);
    }

    [Fact]
    public void StackedImmunityInstances_PromoteSuppressedInstanceOnIncumbentRevoke_AndLiftImmunityWhenLastRemoved()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        var immunityDef = new EffectDefinition(
            "Effect.PoisonWard",
            EffectDurationType.Infinite,
            grantedTags: [StateImmuneDebuff],
            immunityQuery: GameplayTagQuery.AnyTags(EffectDebuffPoison),
            maxStacks: 1,
            refreshDuration: false);

        var poisonDef = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffPoison],
            grantedTags: [StatePoisoned]);

        var registry = new GasDefinitionRegistry([immunityDef, poisonDef]);
        var effects = new EffectContainer(tags, attrs, registry);

        var first = effects.ApplyEffect("Effect.PoisonWard", new GrantSource("Equip.RingA", "Equipment"));
        var second = effects.ApplyEffect("Effect.PoisonWard", new GrantSource("Spell.WardB", "Spell"));
        Assert.True(first.IsEffective);
        Assert.False(second.IsEffective);

        // Blocked while first is effective
        Assert.Equal(
            GasFailureReason.BlockedByImmunity,
            effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.1")).FailureReason);

        // Revoking first promotes second to effective -> immunity seamlessly preserved
        Assert.True(effects.Revoke(first.Handle).IsSuccess);
        Assert.True(effects.TryGetEffect(second.Handle, out var promoted));
        Assert.True(promoted.IsEffective);
        Assert.Equal(
            GasFailureReason.BlockedByImmunity,
            effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.2")).FailureReason);

        // Revoking second removes the last immunity source -> poison now succeeds
        Assert.True(effects.Revoke(second.Handle).IsSuccess);
        var admitted = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.3"));
        Assert.True(admitted.IsSuccess);
        Assert.True(tags.HasTag(StatePoisoned));
    }
}
