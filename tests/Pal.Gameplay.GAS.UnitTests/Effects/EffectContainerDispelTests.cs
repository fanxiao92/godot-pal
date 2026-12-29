using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class EffectContainerDispelTests
{
    private static readonly GameplayTag StateAlive = GameplayTag.Parse("State.Alive");
    private static readonly GameplayTag StatePoisoned = GameplayTag.Parse("State.Debuff.Poisoned");
    private static readonly GameplayTag StateBurned = GameplayTag.Parse("State.Debuff.Burned");
    private static readonly GameplayTag StateHaste = GameplayTag.Parse("State.Buff.Haste");
    private static readonly GameplayTag StatePurified = GameplayTag.Parse("State.Buff.Purified");
    private static readonly GameplayTag EffectDebuff = GameplayTag.Parse("Effect.Debuff");
    private static readonly GameplayTag EffectDebuffPoison = GameplayTag.Parse("Effect.Debuff.Poison");
    private static readonly GameplayTag EffectDebuffBurn = GameplayTag.Parse("Effect.Debuff.Burn");
    private static readonly GameplayTag EffectBuff = GameplayTag.Parse("Effect.Buff");
    private static readonly GameplayTag EffectBuffHaste = GameplayTag.Parse("Effect.Buff.Haste");
    private static readonly GameplayTag EffectBuffWard = GameplayTag.Parse("Effect.Buff.Ward");
    private static readonly GameplayTag EffectCleanse = GameplayTag.Parse("Effect.Cleanse");

    private static AttributeSetDefinition CreateStandardAttributes()
        => new([
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 80.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("ATK", defaultBaseValue: 20.0, minValue: 0.0),
            new AttributeDefinition("DEF", defaultBaseValue: 10.0, minValue: 0.0),
        ]);

    [Fact]
    public void DispelEffects_RemovesMatchingActiveAndSuppressedEffectsHierarchically_UnmountsGrants_AndMarksHandlesRevoked()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var attrEvents = new List<AttributeChangedEvent>();
        var tagEvents = new List<TagChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));
        tags.Subscribe(e => tagEvents.Add(e));

        var poisonDef = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffPoison],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-4.0))],
            grantedTags: [StatePoisoned],
            maxStacks: 1);

        var burnDef = new EffectDefinition(
            "Effect.Burn",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffBurn],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-2.0))],
            grantedTags: [StateBurned]);

        var hasteDef = new EffectDefinition(
            "Effect.Haste",
            EffectDurationType.Infinite,
            effectTags: [EffectBuffHaste],
            modifiers: [new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(10.0))],
            grantedTags: [StateHaste]);

        var registry = new GasDefinitionRegistry([poisonDef, burnDef, hasteDef]);
        var effects = new EffectContainer(tags, attrs, registry);

        var poison1 = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.A"));
        var poison2 = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.B")); // suppressed
        var burn = effects.ApplyEffect("Effect.Burn", new GrantSource("Enemy.C"));
        var haste = effects.ApplyEffect("Effect.Haste", new GrantSource("Ally.D"));

        Assert.True(poison1.IsEffective);
        Assert.False(poison2.IsEffective);
        Assert.Equal(4.0, attrs.GetCurrentValue("DEF").Value);
        Assert.Equal(30.0, attrs.GetCurrentValue("ATK").Value);
        attrEvents.Clear();
        tagEvents.Clear();

        // Hierarchical dispel of Effect.Debuff removes both poison instances (effective + suppressed) and burn, leaving haste intact
        var dispel = effects.DispelEffects(
            GameplayTagQuery.AnyTags(EffectDebuff),
            new GrantSource("Item.Antidote", "Item"));

        Assert.True(dispel.IsSuccess);
        Assert.Equal(3, dispel.DispelledCount);
        Assert.Equal([poison1.Handle, poison2.Handle, burn.Handle], dispel.DispelledEffects.Select(static e => e.Handle).ToArray());
        Assert.Equal(1, effects.ActiveEffectCount);
        Assert.Equal(1, effects.EffectiveEffectCount);
        Assert.True(effects.TryGetEffect(haste.Handle, out _));
        Assert.Equal(10.0, attrs.GetCurrentValue("DEF").Value);
        Assert.Equal(30.0, attrs.GetCurrentValue("ATK").Value);
        Assert.False(tags.HasTag(StatePoisoned));
        Assert.False(tags.HasTag(StateBurned));
        Assert.True(tags.HasTag(StateHaste));

        // Combined single batch: one net DEF event instead of two
        Assert.Single(attrEvents);
        Assert.Equal("DEF", attrEvents[0].AttributeId);
        Assert.Equal(4.0, attrEvents[0].OldCurrentValue);
        Assert.Equal(10.0, attrEvents[0].NewCurrentValue);

        // Dispelled handles report AlreadyRevoked on subsequent Revoke
        Assert.Equal(GasFailureReason.AlreadyRevoked, effects.Revoke(poison1.Handle).FailureReason);
        Assert.Equal(GasFailureReason.AlreadyRevoked, effects.Revoke(poison2.Handle).FailureReason);
        Assert.Equal(GasFailureReason.AlreadyRevoked, effects.Revoke(burn.Handle).FailureReason);

        // Second dispel with no matches returns empty with zero events
        attrEvents.Clear();
        tagEvents.Clear();
        var noop = effects.DispelEffects(GameplayTagQuery.AnyTags(EffectDebuff));
        Assert.True(noop.IsSuccess);
        Assert.Equal(0, noop.DispelledCount);
        Assert.Empty(noop.DispelledEffects);
        Assert.Empty(attrEvents);
        Assert.Empty(tagEvents);
    }

    [Fact]
    public void DispelEffects_ValidatesArguments_AndRemovingImmunityImmediatelyLiftsImmunity()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        var wardDef = new EffectDefinition(
            "Effect.DebuffWard",
            EffectDurationType.Infinite,
            effectTags: [EffectBuffWard],
            immunityQuery: GameplayTagQuery.AnyTags(EffectDebuff));

        var poisonDef = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffPoison],
            grantedTags: [StatePoisoned]);

        var registry = new GasDefinitionRegistry([wardDef, poisonDef]);
        var effects = new EffectContainer(tags, attrs, registry);

        Assert.Throws<ArgumentNullException>(() => effects.DispelEffects(null!));

        Assert.True(effects.ApplyEffect("Effect.DebuffWard", new GrantSource("Buff.Ward")).IsSuccess);

        var invalidSourceRes = effects.DispelEffects(GameplayTagQuery.AnyTags(EffectBuff), triggerSource: default(GrantSource));
        Assert.True(invalidSourceRes.IsFailure);
        Assert.Equal(GasFailureReason.InvalidSource, invalidSourceRes.FailureReason);
        Assert.Equal(1, effects.ActiveEffectCount);

        // Poison blocked while ward is active
        Assert.Equal(
            GasFailureReason.BlockedByImmunity,
            effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.1")).FailureReason);

        // Dispel ward by Effect.Buff -> immunity lifted immediately
        var dispelled = effects.DispelEffects(GameplayTagQuery.AnyTags(EffectBuff));
        Assert.True(dispelled.IsSuccess);
        Assert.Equal(1, dispelled.DispelledCount);

        var poisonOk = effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.2"));
        Assert.True(poisonOk.IsSuccess);
        Assert.True(tags.HasTag(StatePoisoned));
    }

    [Fact]
    public void IncomingRemoveEffectsQuery_SupportsInstantPurifyAndCleanseHeal_AndRunsStrictlyAfterAdmissionAndImmunity()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var attrEvents = new List<AttributeChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));

        var poisonDef = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffPoison],
            modifiers: [new EffectModifierSpec("MaxHP", AttributeModifierOp.Add, EffectMagnitude.Constant(-30.0))],
            grantedTags: [StatePoisoned]);

        var cleanseImmunityDef = new EffectDefinition(
            "Effect.BlockCleanse",
            EffectDurationType.Infinite,
            immunityQuery: GameplayTagQuery.AnyTags(EffectCleanse));

        // Pure instant dispel (no InstantChanges, only RemoveEffectsQuery)
        var pureDispelDef = new EffectDefinition(
            "Effect.Purify",
            EffectDurationType.Instant,
            effectTags: [EffectCleanse],
            applicationQuery: GameplayTagQuery.AllTags(StateAlive),
            removeEffectsQuery: GameplayTagQuery.AnyTags(EffectDebuff));

        // Instant dispel + heal in one combined batch
        var cleanseAndHealDef = new EffectDefinition(
            "Effect.CleanseHeal",
            EffectDurationType.Instant,
            effectTags: [EffectCleanse],
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(40.0))],
            removeEffectsQuery: GameplayTagQuery.AnyTags(EffectDebuff));

        var registry = new GasDefinitionRegistry([poisonDef, cleanseImmunityDef, pureDispelDef, cleanseAndHealDef]);
        var effects = new EffectContainer(tags, attrs, registry);

        Assert.True(effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.1")).IsSuccess);
        Assert.Equal(70.0, attrs.GetCurrentValue("MaxHP").Value);
        Assert.Equal(70.0, attrs.GetBaseValue("HP").Value); // clamped by MaxHP=70

        // 1. Rejected by ApplicationQuery -> must NOT dispel Poison
        var failedAdmission = effects.ApplyEffect("Effect.Purify", new GrantSource("Skill.Purify"));
        Assert.Equal(GasFailureReason.ApplicationRequirementNotMet, failedAdmission.FailureReason);
        Assert.True(effects.HasActiveEffect("Effect.Poison"));

        // 2. Grant State.Alive, add immunity to Effect.Cleanse -> BlockedByImmunity must NOT dispel Poison
        tags.Grant(StateAlive, new GrantSource("Actor.Lifecycle"));
        var blockHandle = effects.ApplyEffect("Effect.BlockCleanse", new GrantSource("Boss.Curse")).Handle;
        var blockedCleanse = effects.ApplyEffect("Effect.Purify", new GrantSource("Skill.Purify"));
        Assert.Equal(GasFailureReason.BlockedByImmunity, blockedCleanse.FailureReason);
        Assert.True(effects.HasActiveEffect("Effect.Poison"));

        // 3. Revoke cleanse immunity -> pure instant Purify dispels Poison cleanly
        Assert.True(effects.Revoke(blockHandle).IsSuccess);
        var purifyRes = effects.ApplyEffect("Effect.Purify", new GrantSource("Skill.Purify"));
        Assert.True(purifyRes.IsSuccess);
        Assert.True(purifyRes.WasInstant);
        Assert.False(purifyRes.HasActiveInstance);
        Assert.Equal(1, purifyRes.DispelledCount);
        Assert.False(effects.HasActiveEffect("Effect.Poison"));
        Assert.Equal(100.0, attrs.GetCurrentValue("MaxHP").Value);

        // 4. Re-apply Poison (MaxHP drops to 70, HP clamps to 70), then CleanseHeal (+40 HP)
        // Because dispel runs BEFORE InstantChanges inside one batch, MaxHP returns to 100 first,
        // so HP heals from 70 -> 100 (capped at restored MaxHP=100, NOT capped at 70!)
        Assert.True(effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.2")).IsSuccess);
        Assert.Equal(70.0, attrs.GetCurrentValue("HP").Value);
        attrEvents.Clear();

        var cleanseHealRes = effects.ApplyEffect("Effect.CleanseHeal", new GrantSource("Skill.CleanseHeal"));
        Assert.True(cleanseHealRes.IsSuccess);
        Assert.Equal(1, cleanseHealRes.DispelledCount);
        Assert.False(effects.HasActiveEffect("Effect.Poison"));
        Assert.Equal(100.0, attrs.GetCurrentValue("MaxHP").Value);
        Assert.Equal(100.0, attrs.GetBaseValue("HP").Value);
        Assert.Equal(100.0, attrs.GetCurrentValue("HP").Value);
    }

    [Fact]
    public void OngoingCleansingEffect_NeverDispelsItself_EvenWhenItsOwnEffectTagsMatchRemoveEffectsQuery()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());
        var attrEvents = new List<AttributeChangedEvent>();
        attrs.Subscribe(e => attrEvents.Add(e));

        var oldBuff = new EffectDefinition(
            "Effect.OldHolyBuff",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectBuff],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0))]);

        // Cleansing ongoing effect carries Effect.Buff AND removes Effect.Buff before mounting itself!
        var purifyingAura = new EffectDefinition(
            "Effect.PurifyingAura",
            EffectDurationType.Duration,
            durationSteps: 4,
            effectTags: [EffectBuff, EffectCleanse],
            modifiers: [new EffectModifierSpec("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(12.0))],
            grantedTags: [StatePurified],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(5.0))],
                executePeriodicOnApplication: true),
            removeEffectsQuery: GameplayTagQuery.AnyTags(EffectBuff));

        var registry = new GasDefinitionRegistry([oldBuff, purifyingAura]);
        var effects = new EffectContainer(tags, attrs, registry);

        var oldApply = effects.ApplyEffect("Effect.OldHolyBuff", new GrantSource("Spell.Old"));
        Assert.True(oldApply.IsSuccess);
        Assert.Equal(15.0, attrs.GetCurrentValue("DEF").Value);
        attrEvents.Clear();

        var auraApply = effects.ApplyEffect("Effect.PurifyingAura", new GrantSource("Spell.Aura"));
        Assert.True(auraApply.IsSuccess);
        Assert.True(auraApply.HasActiveInstance);
        Assert.True(auraApply.IsEffective);
        Assert.Equal(1, auraApply.DispelledCount);

        // Old buff dispelled; PurifyingAura itself remains alive, effective, mounted, and ran ExecutePeriodicOnApplication
        Assert.False(effects.HasActiveEffect("Effect.OldHolyBuff"));
        Assert.True(effects.TryGetEffect(auraApply.Handle, out var activeAura));
        Assert.True(activeAura.IsEffective);
        Assert.Equal(1, effects.ActiveEffectCount);
        Assert.Equal(22.0, attrs.GetCurrentValue("DEF").Value);
        Assert.Equal(85.0, attrs.GetBaseValue("HP").Value);
        Assert.True(tags.HasTag(StatePurified));

        // Combined single batch: DEF emitted one net event (15 -> 22) and HP emitted one event (80 -> 85)
        Assert.Equal(2, attrEvents.Count);
        var defEvent = Assert.Single(attrEvents, e => e.AttributeId == "DEF");
        Assert.Equal(15.0, defEvent.OldCurrentValue);
        Assert.Equal(22.0, defEvent.NewCurrentValue);
    }

    [Fact]
    public void IncomingRemoveEffectsQuery_DoesNotDispelWhenParameterResolutionFails()
    {
        var tags = new GameplayTagSet();
        var attrs = new AttributeSet(CreateStandardAttributes());

        var poisonDef = new EffectDefinition(
            "Effect.Poison",
            EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: [EffectDebuffPoison],
            grantedTags: [StatePoisoned]);

        var paramCleanse = new EffectDefinition(
            "Effect.ParamCleanse",
            EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("HealAmount"))],
            removeEffectsQuery: GameplayTagQuery.AnyTags(EffectDebuff));

        var registry = new GasDefinitionRegistry([poisonDef, paramCleanse]);
        var effects = new EffectContainer(tags, attrs, registry);

        Assert.True(effects.ApplyEffect("Effect.Poison", new GrantSource("Enemy.1")).IsSuccess);

        // Missing required parameter fails BEFORE dispel executes -> zero side effects
        var failed = effects.ApplyEffect("Effect.ParamCleanse", new GrantSource("Skill.Cleanse"));
        Assert.Equal(GasFailureReason.MissingParameter, failed.FailureReason);
        Assert.True(effects.HasActiveEffect("Effect.Poison"));
        Assert.True(tags.HasTag(StatePoisoned));
    }
}
