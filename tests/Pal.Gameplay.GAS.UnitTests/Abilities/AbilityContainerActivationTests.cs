using System.Collections.ObjectModel;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AbilityContainerActivationTests
{
    private static AttributeSetDefinition CreateCombatAttributes() => new(
    [
        new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
        new AttributeDefinition("MaxMP", defaultBaseValue: 50.0, minValue: 0.0),
        new AttributeDefinition("MP", defaultBaseValue: 50.0, minValue: 0.0, maxAttributeId: "MaxMP", clampBaseValue: true),
        new AttributeDefinition("LifeForce", defaultBaseValue: 10.0, minValue: 1.0),
        new AttributeDefinition("Attack", defaultBaseValue: 30.0, minValue: 0.0),
        new AttributeDefinition("Defense", defaultBaseValue: 10.0, minValue: 0.0),
    ]);

    [Fact]
    public void CanActivateAbility_AndActivateAbility_ShareExactPreCheck_WithZeroMutationOnAnyFailure()
    {
        var silenceTag = GameplayTag.Parse("Status.Debuff.Silence");
        var aliveTag = GameplayTag.Parse("State.Alive");
        var cooldownTag = GameplayTag.Parse("Cooldown.Fireball");

        var cooldownEffect = new EffectDefinition(
            effectId: "Effect.Cooldown.Fireball",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [cooldownTag]);

        var fireball = new AbilityDefinition(
            abilityId: "Ability.Fireball",
            activationQuery: GameplayTagQuery.And(
                GameplayTagQuery.AllTags([aliveTag]),
                GameplayTagQuery.NoTags([silenceTag, cooldownTag])),
            costs:
            [
                new AbilityCost("MP", 20.0),
                new AbilityCost("LifeForce", 5.0),
            ],
            cooldownEffectId: "Effect.Cooldown.Fireball");

        var bloodPact = new AbilityDefinition(
            abilityId: "Ability.BloodPact",
            costs: [new AbilityCost("LifeForce", 10.0)]); // LifeForce base is 10, MinValue is 1 -> 10 - 10 = 0 < 1

        var doubleCost = new AbilityDefinition(
            abilityId: "Ability.DoubleMp",
            costs:
            [
                new AbilityCost("MP", 30.0),
                new AbilityCost("MP", 30.0), // Aggregated total 60 > base 50
            ]);

        var registry = new GasDefinitionRegistry(
            effects: [cooldownEffect],
            abilities: [fireball, bloodPact, doubleCost]);

        var tags = new GameplayTagSet();
        var attributes = new AttributeSet(CreateCombatAttributes());
        var effects = new EffectContainer(tags, attributes, registry);
        var abilities = new AbilityContainer(tags, attributes, effects, registry);

        var notifications = 0;
        tags.TagChanged += _ => notifications++;
        attributes.AttributeChanged += _ => notifications++;

        // 1. Unknown ability
        AssertFailureParity(abilities, "Ability.Unknown", GasFailureReason.UnknownAbility);
        AssertFailureParity(abilities, "   ", GasFailureReason.UnknownAbility);

        // 2. Registered but not granted
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.AbilityNotGranted);

        // Grant Fireball, BloodPact, DoubleMp
        var source = new GrantSource("spellbook.fire", "Spellbook");
        var fireballGrant = abilities.GrantAbility("Ability.Fireball", source);
        Assert.True(fireballGrant.IsSuccess);
        Assert.True(abilities.GrantAbility("Ability.BloodPact", source).IsSuccess);
        Assert.True(abilities.GrantAbility("Ability.DoubleMp", source).IsSuccess);

        // 3. Missing prerequisite tag (State.Alive)
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.ActivationRequirementNotMet);

        // Grant State.Alive, then silence caster
        Assert.True(tags.Grant(aliveTag, new GrantSource("state.life", "State")).IsSuccess);
        var silenceGrant = tags.Grant(silenceTag, new GrantSource("debuff.silence", "Debuff"));
        notifications = 0;
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.ActivationRequirementNotMet);
        Assert.Equal(0, notifications);

        // Remove silence, put Cooldown.Fireball tag directly
        Assert.True(tags.Revoke(silenceGrant.Handle).IsSuccess);
        var cdDirect = tags.Grant(cooldownTag, new GrantSource("cd.manual", "Cooldown"));
        notifications = 0;
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.ActivationRequirementNotMet);
        Assert.Equal(0, notifications);
        Assert.True(tags.Revoke(cdDirect.Handle).IsSuccess);

        // 4. Cost checks:
        // 4a. Static MinValue floor (LifeForce base 10, MinValue 1 -> cost 10 leaves 0 < 1 -> InsufficientCost)
        notifications = 0;
        AssertFailureParity(abilities, "Ability.BloodPact", GasFailureReason.InsufficientCost);
        Assert.Equal(10.0, attributes.GetBaseValue("LifeForce").Value);
        Assert.Equal(0, notifications);

        // 4b. Aggregated duplicate attribute cost (30 + 30 = 60 > 50 -> InsufficientCost)
        AssertFailureParity(abilities, "Ability.DoubleMp", GasFailureReason.InsufficientCost);
        Assert.Equal(50.0, attributes.GetBaseValue("MP").Value);
        Assert.Equal(0, notifications);

        // 4c. Cost checks BaseValue, NOT buffed CurrentValue
        Assert.True(attributes.SetBaseValue("MP", 10.0).IsSuccess);
        var mpBuff = attributes.AddModifier("MP", AttributeModifierOp.Add, 40.0, new GrantSource("buff.mp", "Buff"));
        Assert.Equal(10.0, attributes.GetBaseValue("MP").Value);
        Assert.Equal(50.0, attributes.GetCurrentValue("MP").Value);
        notifications = 0;
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.InsufficientCost);
        Assert.Equal(10.0, attributes.GetBaseValue("MP").Value);
        Assert.Equal(10.0, attributes.GetBaseValue("LifeForce").Value);
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Equal(0, notifications);
        Assert.True(attributes.RevokeModifier(mpBuff.Handle).IsSuccess);

        // 4d. Partial cost failure (MP enough, LifeForce not enough) mutates zero MP
        Assert.True(attributes.SetBaseValue("MP", 25.0).IsSuccess);
        Assert.True(attributes.SetBaseValue("LifeForce", 5.0).IsSuccess); // 5 - 5 = 0 < MinValue 1
        notifications = 0;
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.InsufficientCost);
        Assert.Equal(25.0, attributes.GetBaseValue("MP").Value);
        Assert.Equal(5.0, attributes.GetBaseValue("LifeForce").Value);
        Assert.Equal(0, effects.ActiveEffectCount);
        Assert.Equal(0, notifications);

        // 5. Revoking last grant rejects again with AbilityNotGranted
        Assert.True(abilities.Revoke(fireballGrant.Handle).IsSuccess);
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.AbilityNotGranted);
    }

    [Fact]
    public void ActivateAbility_CommitsCostAndCooldownAtomically_EnforcesSharedCooldown_AndUnblocksOnAdvanceStep()
    {
        var fireSchoolCdTag = GameplayTag.Parse("Cooldown.School.Fire");
        var focusBuffTag = GameplayTag.Parse("Status.Buff.SpellFocus");

        var sharedCooldown = new EffectDefinition(
            effectId: "Effect.Cooldown.FireSchool",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [fireSchoolCdTag]);

        var selfFocus = new EffectDefinition(
            effectId: "Effect.SpellFocus",
            durationType: EffectDurationType.Duration,
            durationSteps: 1,
            modifiers: [new EffectModifierSpec("Attack", AttributeModifierOp.Add, EffectMagnitude.Constant(5.0))],
            grantedTags: [focusBuffTag]);

        var fireball = new AbilityDefinition(
            abilityId: "Ability.Fireball",
            activationQuery: GameplayTagQuery.NoTags([fireSchoolCdTag]),
            costs: [new AbilityCost("MP", 20.0)],
            cooldownEffectId: "Effect.Cooldown.FireSchool",
            selfEffects: ["Effect.SpellFocus"]);

        var flameWave = new AbilityDefinition(
            abilityId: "Ability.FlameWave",
            activationQuery: GameplayTagQuery.NoTags([fireSchoolCdTag]),
            costs: [new AbilityCost("MP", 15.0)],
            cooldownEffectId: "Effect.Cooldown.FireSchool");

        var registry = new GasDefinitionRegistry(
            effects: [sharedCooldown, selfFocus],
            abilities: [fireball, flameWave]);

        // Standalone composition test (without AbilitySystem)
        var tags = new GameplayTagSet();
        var attributes = new AttributeSet(CreateCombatAttributes());
        var effects = new EffectContainer(tags, attributes, registry);
        var abilities = new AbilityContainer(tags, attributes, effects, registry);

        var ringA = new GrantSource("equip.ring_a", "Equipment");
        var ringB = new GrantSource("equip.ring_b", "Equipment");
        var gA = abilities.GrantAbility("Ability.Fireball", ringA);
        var gB = abilities.GrantAbility("Ability.Fireball", ringB);
        Assert.True(abilities.GrantAbility("Ability.FlameWave", ringA).IsSuccess);

        // Revoking one of two sources still allows activation
        Assert.True(abilities.Revoke(gA.Handle).IsSuccess);
        Assert.True(abilities.CanActivateAbility("ability.fireball").IsSuccess);

        // Verify commit boundary atomicity: when AttributeChanged fires for MP deduction,
        // the cooldown tag is ALREADY present on tags (both mutated inside the same commit batch)
        var cooldownVisibleWhenMpChanged = false;
        attributes.AttributeChanged += evt =>
        {
            if (evt.AttributeId == "MP")
            {
                cooldownVisibleWhenMpChanged = tags.HasTagExact(fireSchoolCdTag);
            }
        };

        var activation = abilities.ActivateAbility("ability.fireball");

        Assert.True(activation.IsSuccess);
        Assert.True(activation.WasCommitted);
        Assert.Equal("Ability.Fireball", activation.AbilityId);
        Assert.Equal(GasFailureReason.None, activation.FailureReason);
        Assert.True(cooldownVisibleWhenMpChanged);
        Assert.Equal(30.0, attributes.GetBaseValue("MP").Value); // Deducted exactly once (50 -> 30)
        Assert.True(activation.CooldownResult.HasValue);
        Assert.True(activation.CooldownResult.Value.IsSuccess);
        Assert.True(tags.HasTagExact(fireSchoolCdTag));

        // SelfEffect was applied after commit
        var selfOutcome = Assert.Single(activation.SelfEffectResults);
        Assert.Equal("Effect.SpellFocus", selfOutcome.EffectId);
        Assert.True(selfOutcome.IsSuccess);
        Assert.True(tags.HasTagExact(focusBuffTag));
        Assert.Equal(35.0, attributes.GetCurrentValue("Attack").Value);
        Assert.Empty(activation.TargetResults);
        Assert.False(activation.CustomExecutionInvoked);

        // Shared cooldown immediately blocks BOTH Fireball and sibling FlameWave
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.ActivationRequirementNotMet);
        AssertFailureParity(abilities, "Ability.FlameWave", GasFailureReason.ActivationRequirementNotMet);
        Assert.Equal(30.0, attributes.GetBaseValue("MP").Value); // Zero extra deduction

        // Advance 1 step: cooldown still has 1 step remaining -> still blocked
        Assert.True(effects.AdvanceStep(1).IsSuccess);
        Assert.True(tags.HasTagExact(fireSchoolCdTag));
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.ActivationRequirementNotMet);
        AssertFailureParity(abilities, "Ability.FlameWave", GasFailureReason.ActivationRequirementNotMet);

        // Advance 1 more step: cooldown expires -> both Fireball and FlameWave are unlocked!
        Assert.True(effects.AdvanceStep(1).IsSuccess);
        Assert.False(tags.HasTagExact(fireSchoolCdTag));
        Assert.True(abilities.CanActivateAbility("Ability.Fireball").IsSuccess);
        Assert.True(abilities.CanActivateAbility("Ability.FlameWave").IsSuccess);

        var siblingActivation = abilities.ActivateAbility("Ability.FlameWave");
        Assert.True(siblingActivation.IsSuccess);
        Assert.True(siblingActivation.WasCommitted);
        Assert.Equal(15.0, attributes.GetBaseValue("MP").Value); // 30 -> 15
        Assert.True(tags.HasTagExact(fireSchoolCdTag));

        // Revoking last source of Fireball removes it
        Assert.True(abilities.Revoke(gB.Handle).IsSuccess);
        AssertFailureParity(abilities, "Ability.Fireball", GasFailureReason.AbilityNotGranted);
    }

    [Fact]
    public void ActivateAbility_WhenTargetIsDynamicallyImmune_DoesNotRollbackCommit_AndReportsPerTargetOutcomes()
    {
        var fireTag = GameplayTag.Parse("Effect.Element.Fire");
        var cooldownTag = GameplayTag.Parse("Cooldown.Fireball");
        var burnTag = GameplayTag.Parse("Status.Debuff.Burn");

        var cooldownEffect = new EffectDefinition(
            effectId: "Effect.Cooldown.Fireball",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [cooldownTag]);

        var fireDamage = new EffectDefinition(
            effectId: "Effect.FireDamage",
            durationType: EffectDurationType.Instant,
            effectTags: [fireTag],
            instantChanges:
            [
                new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("Damage", defaultValue: -25.0)),
            ]);

        var burnEffect = new EffectDefinition(
            effectId: "Effect.Burn",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            effectTags: [fireTag],
            grantedTags: [burnTag],
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange("HP", EffectMagnitude.Constant(-5.0))]));

        var fireImmunity = new EffectDefinition(
            effectId: "Effect.Immunity.Fire",
            durationType: EffectDurationType.Infinite,
            immunityQuery: GameplayTagQuery.AnyTags([fireTag]));

        var fireball = new AbilityDefinition(
            abilityId: "Ability.Fireball",
            activationQuery: GameplayTagQuery.NoTags([cooldownTag]),
            costs: [new AbilityCost("MP", 20.0)],
            cooldownEffectId: "Effect.Cooldown.Fireball",
            targetEffects: ["Effect.FireDamage", "Effect.Burn"]);

        var registry = new GasDefinitionRegistry(
            effects: [cooldownEffect, fireDamage, burnEffect, fireImmunity],
            abilities: [fireball]);

        var sysDef = new AbilitySystemDefinition(CreateCombatAttributes(), registry: registry);
        var caster = new AbilitySystem("hero.xiaoyao", sysDef);
        var immuneEnemy = new AbilitySystem("enemy.fire_spirit", sysDef);
        var normalEnemy = new AbilitySystem("enemy.slime", sysDef);

        Assert.True(caster.Abilities.GrantAbility("Ability.Fireball", new GrantSource("skill.fire", "Skill")).IsSuccess);
        Assert.True(immuneEnemy.Effects.ApplyEffect("Effect.Immunity.Fire", new GrantSource("trait.fire_immune", "Trait")).IsSuccess);

        var context = new AbilityActivationContext(
            targets: [immuneEnemy, normalEnemy],
            parameters: new Dictionary<string, double> { ["Damage"] = -30.0 });

        var result = caster.Abilities.ActivateAbility("Ability.Fireball", context);

        // Commit succeeded and was NOT rolled back despite immuneEnemy blocking all effects
        Assert.True(result.IsSuccess);
        Assert.True(result.WasCommitted);
        Assert.Equal(30.0, caster.Attributes.GetBaseValue("MP").Value); // 50 -> 30
        Assert.True(caster.Tags.HasTagExact(cooldownTag));

        // Per-target outcomes accurately reflect immunity vs applied
        Assert.IsType<ReadOnlyCollection<AbilityTargetExecutionResult>>(result.TargetResults);
        Assert.Equal(2, result.TargetResults.Count);

        var immuneOutcome = result.TargetResults[0];
        Assert.Equal(0, immuneOutcome.TargetIndex);
        Assert.Same(immuneEnemy, immuneOutcome.Target);
        Assert.False(immuneOutcome.AllSucceeded);
        Assert.Equal(0, immuneOutcome.AppliedCount);
        Assert.Equal(2, immuneOutcome.FailedCount);
        Assert.Equal(2, immuneOutcome.BlockedByImmunityCount);
        Assert.All(immuneOutcome.EffectOutcomes, o => Assert.Equal(GasFailureReason.BlockedByImmunity, o.Result.FailureReason));
        Assert.Equal(100.0, immuneEnemy.Attributes.GetCurrentValue("HP").Value);
        Assert.False(immuneEnemy.Tags.HasTagExact(burnTag));

        var normalOutcome = result.TargetResults[1];
        Assert.Equal(1, normalOutcome.TargetIndex);
        Assert.Same(normalEnemy, normalOutcome.Target);
        Assert.True(normalOutcome.AllSucceeded);
        Assert.Equal(2, normalOutcome.AppliedCount);
        Assert.Equal(0, normalOutcome.FailedCount);
        Assert.Equal(0, normalOutcome.BlockedByImmunityCount);
        Assert.Equal(70.0, normalEnemy.Attributes.GetCurrentValue("HP").Value);
        Assert.True(normalEnemy.Tags.HasTagExact(burnTag));

        // Even when ALL targets are immune, caster commit STILL sticks
        Assert.True(caster.AdvanceStep(2).IsSuccess); // expire cooldown
        var allImmuneResult = caster.Abilities.ActivateAbility(
            "Ability.Fireball",
            new AbilityActivationContext(targets: [immuneEnemy]));
        Assert.True(allImmuneResult.IsSuccess);
        Assert.True(allImmuneResult.WasCommitted);
        Assert.Equal(10.0, caster.Attributes.GetBaseValue("MP").Value); // 30 -> 10
        Assert.True(caster.Tags.HasTagExact(cooldownTag));
        Assert.Equal(2, Assert.Single(allImmuneResult.TargetResults).BlockedByImmunityCount);
    }

    [Fact]
    public void CustomCSharpExecution_ComputesGameSideDamageFormulaWithMultiTargetsParametersAndUserContext_WithoutModifyingLibrary()
    {
        // Pure game-side formula: damage = max(1, (caster.Attack * SkillScale - target.Defense) * (IsCrit ? 2.0 : 1.0))
        // Implemented 100% in consumer/test code via IAbilityExecutionHandler & parameterized Instant effect!
        var parameterizedDamage = new EffectDefinition(
            effectId: "Effect.Damage.Instant",
            durationType: EffectDurationType.Instant,
            instantChanges:
            [
                new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("DeltaHP")),
            ]);

        var recoilSelfBuff = new EffectDefinition(
            effectId: "Effect.BattleSpirit",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            grantedTags: [GameplayTag.Parse("Status.Buff.BattleSpirit")]);

        var handler = new GameSideSwordSlashHandler();
        var slashAbility = new AbilityDefinition(
            abilityId: "Ability.HeavenlySword",
            customExecutionHandler: handler,
            costs: [new AbilityCost("MP", 15.0)]);

        var registry = new GasDefinitionRegistry(
            effects: [parameterizedDamage, recoilSelfBuff],
            abilities: [slashAbility]);

        var sysDef = new AbilitySystemDefinition(CreateCombatAttributes(), registry: registry);
        var hero = new AbilitySystem("hero.xiaoyao", sysDef);
        var slime = new AbilitySystem("enemy.slime", sysDef);
        var golem = new AbilitySystem("enemy.golem", sysDef);

        // Hero Attack = 40, Slime Defense = 10, Golem Defense = 35
        Assert.True(hero.Attributes.SetBaseValue("Attack", 40.0).IsSuccess);
        Assert.True(golem.Attributes.SetBaseValue("Defense", 35.0).IsSuccess);
        Assert.True(hero.Abilities.GrantAbility("Ability.HeavenlySword", new GrantSource("skill.sword", "Skill")).IsSuccess);

        var battleRule = new GameSideBattleRule(IsCritical: true, CritMultiplier: 1.5);
        var customSource = new GrantSource("turn.3.hero_slash", "CombatAction");
        var context = new AbilityActivationContext(
            targets: [slime, golem],
            parameters: new Dictionary<string, double> { ["SkillScale"] = 1.25 },
            userContext: battleRule,
            activationSource: customSource);

        var result = hero.Abilities.ActivateAbility("Ability.HeavenlySword", context);

        Assert.True(result.IsSuccess);
        Assert.True(result.WasCommitted);
        Assert.True(result.CustomExecutionInvoked);
        Assert.Equal(customSource, result.ExecutionSource);
        Assert.Equal(35.0, hero.Attributes.GetBaseValue("MP").Value); // 50 -> 35 (cost deducted before CustomExecution)
        Assert.Equal(1, handler.InvocationCount);
        Assert.Same(hero, handler.LastCaster);
        Assert.Same(hero.Effects, handler.LastCasterEffects);
        Assert.Equal(35.0, handler.ObservedCasterMpDuringExecution);

        // Slime: (40 * 1.25 - 10) * 1.5 = 40 * 1.5 = 60 damage -> HP 100 -> 40
        Assert.Equal(40.0, slime.Attributes.GetCurrentValue("HP").Value);
        // Golem: (40 * 1.25 - 35) * 1.5 = 15 * 1.5 = 22.5 damage -> HP 100 -> 77.5
        Assert.Equal(77.5, golem.Attributes.GetCurrentValue("HP").Value);
        // Custom execution also applied self buff via context.CasterEffects
        Assert.True(hero.Tags.HasTagExact(GameplayTag.Parse("Status.Buff.BattleSpirit")));

        // Verify standalone AbilityContainer also supports CustomExecution (Caster is null, CasterEffects is non-null)
        var standaloneTags = new GameplayTagSet();
        var standaloneAttrs = new AttributeSet(CreateCombatAttributes());
        var standaloneEffects = new EffectContainer(standaloneTags, standaloneAttrs, registry);
        var standaloneAbilities = new AbilityContainer(standaloneTags, standaloneAttrs, standaloneEffects, registry);
        Assert.True(standaloneAbilities.GrantAbility("Ability.HeavenlySword", new GrantSource("standalone", "Skill")).IsSuccess);

        var standaloneResult = standaloneAbilities.ActivateAbility(
            "Ability.HeavenlySword",
            new AbilityActivationContext(
                parameters: new Dictionary<string, double> { ["SkillScale"] = 1.0 },
                userContext: new GameSideBattleRule(IsCritical: false, CritMultiplier: 1.0)));

        Assert.True(standaloneResult.IsSuccess);
        Assert.True(standaloneResult.CustomExecutionInvoked);
        Assert.Null(handler.LastCaster);
        Assert.Same(standaloneEffects, handler.LastCasterEffects);
        Assert.True(standaloneTags.HasTagExact(GameplayTag.Parse("Status.Buff.BattleSpirit")));
    }

    [Fact]
    public void ActivateAbility_EnforcesZeroFloorWhenMinValueNegative_RejectsInvalidCooldownBeforeCost_AndPreventsReentrantDoubleCast()
    {
        var schema = new AttributeSetDefinition(
        [
            new AttributeDefinition("MP", defaultBaseValue: 50.0, minValue: 0.0),
            new AttributeDefinition("Morale", defaultBaseValue: 5.0, minValue: -10.0),
        ]);

        var cdTag = GameplayTag.Parse("Cooldown.Dash");
        var instantEffect = new EffectDefinition(
            effectId: "Effect.InstantNotCooldown",
            durationType: EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange("MP", EffectMagnitude.Constant(-1.0))]);

        var validCd = new EffectDefinition(
            effectId: "Effect.Cooldown.Dash",
            durationType: EffectDurationType.Duration,
            durationSteps: 1,
            grantedTags: [cdTag]);

        var moraleCostTooHigh = new AbilityDefinition(
            abilityId: "Ability.MoraleBurst",
            costs: [new AbilityCost("Morale", 6.0)]); // 5 - 6 = -1 < 0 even though MinValue = -10

        var moraleCostExactZero = new AbilityDefinition(
            abilityId: "Ability.MoraleExact",
            costs: [new AbilityCost("Morale", 5.0)]); // 5 - 5 = 0 >= 0

        var missingCooldownAbility = new AbilityDefinition(
            abilityId: "Ability.BadCdMissing",
            costs: [new AbilityCost("MP", 10.0)],
            cooldownEffectId: "Effect.DoesNotExist");

        var instantCooldownAbility = new AbilityDefinition(
            abilityId: "Ability.BadCdInstant",
            costs: [new AbilityCost("MP", 10.0)],
            cooldownEffectId: "Effect.InstantNotCooldown");

        var dashAbility = new AbilityDefinition(
            abilityId: "Ability.Dash",
            activationQuery: GameplayTagQuery.NoTags([cdTag]),
            costs: [new AbilityCost("MP", 10.0)],
            cooldownEffectId: "Effect.Cooldown.Dash");

        var registry = new GasDefinitionRegistry(
            effects: [instantEffect, validCd],
            abilities: [moraleCostTooHigh, moraleCostExactZero, missingCooldownAbility, instantCooldownAbility, dashAbility]);

        var hero = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(schema, registry: registry));
        var src = new GrantSource("kit.core", "Skill");
        Assert.True(hero.Abilities.GrantAbility("Ability.MoraleBurst", src).IsSuccess);
        Assert.True(hero.Abilities.GrantAbility("Ability.MoraleExact", src).IsSuccess);
        Assert.True(hero.Abilities.GrantAbility("Ability.BadCdMissing", src).IsSuccess);
        Assert.True(hero.Abilities.GrantAbility("Ability.BadCdInstant", src).IsSuccess);
        Assert.True(hero.Abilities.GrantAbility("Ability.Dash", src).IsSuccess);

        // Negative MinValue still enforces 0 floor for costs
        AssertFailureParity(hero.Abilities, "Ability.MoraleBurst", GasFailureReason.InsufficientCost);
        Assert.Equal(5.0, hero.Attributes.GetBaseValue("Morale").Value);

        var exactZero = hero.Abilities.ActivateAbility("Ability.MoraleExact");
        Assert.True(exactZero.IsSuccess);
        Assert.Equal(0.0, hero.Attributes.GetBaseValue("Morale").Value);

        // Invalid/missing CooldownEffectId fails in pre-check before any cost deduction
        AssertFailureParity(hero.Abilities, "Ability.BadCdMissing", GasFailureReason.UnknownEffect);
        AssertFailureParity(hero.Abilities, "Ability.BadCdInstant", GasFailureReason.InvalidDefinition);
        Assert.Equal(50.0, hero.Attributes.GetBaseValue("MP").Value);

        // Reentrant activation inside MP AttributeChanged listener sees cooldown already committed
        AbilityActivationResult? reentrantResult = null;
        hero.Attributes.AttributeChanged += evt =>
        {
            if (evt.AttributeId == "MP" && reentrantResult is null)
            {
                reentrantResult = hero.Abilities.ActivateAbility("Ability.Dash");
            }
        };

        var dashResult = hero.Abilities.ActivateAbility("Ability.Dash");
        Assert.True(dashResult.IsSuccess);
        Assert.NotNull(reentrantResult);
        Assert.True(reentrantResult!.IsFailure);
        Assert.Equal(GasFailureReason.ActivationRequirementNotMet, reentrantResult.FailureReason);
        Assert.Equal(40.0, hero.Attributes.GetBaseValue("MP").Value); // Paid only once!
    }

    private static void AssertFailureParity(
        AbilityContainer abilities,
        string abilityId,
        GasFailureReason expectedReason,
        AbilityActivationContext? context = null)
    {
        var canResult = abilities.CanActivateAbility(abilityId, context);
        Assert.True(canResult.IsFailure);
        Assert.Equal(expectedReason, canResult.FailureReason);

        var actResult = abilities.ActivateAbility(abilityId, context);
        Assert.True(actResult.IsFailure);
        Assert.False(actResult.WasCommitted);
        Assert.Equal(expectedReason, actResult.FailureReason);
        Assert.True(actResult.ToResult().IsFailure);
        Assert.Equal(expectedReason, actResult.ToResult().FailureReason);
    }

    private sealed record GameSideBattleRule(bool IsCritical, double CritMultiplier);

    private sealed class GameSideSwordSlashHandler : IAbilityExecutionHandler
    {
        public int InvocationCount { get; private set; }

        public AbilitySystem? LastCaster { get; private set; }

        public EffectContainer? LastCasterEffects { get; private set; }

        public double ObservedCasterMpDuringExecution { get; private set; }

        public void Execute(AbilityExecutionContext context)
        {
            InvocationCount++;
            LastCaster = context.Caster;
            LastCasterEffects = context.CasterEffects;
            ObservedCasterMpDuringExecution = context.CasterAttributes.GetBaseValue("MP").Value;

            var attack = context.CasterAttributes.GetCurrentValue("Attack").Value;
            var scale = context.ActivationContext.TryGetParameter("SkillScale", out var parsedScale)
                ? parsedScale
                : 1.0;
            var rule = context.UserContext as GameSideBattleRule ?? new GameSideBattleRule(false, 1.0);
            var crit = rule.IsCritical ? rule.CritMultiplier : 1.0;

            for (var i = 0; i < context.Targets.Count; i++)
            {
                var target = context.Targets[i];
                var defense = target.Attributes.GetCurrentValue("Defense").Value;
                var damage = Math.Max(1.0, (attack * scale - defense) * crit);

                var applyResult = target.Effects.ApplyEffect(
                    "Effect.Damage.Instant",
                    context.ExecutionSource,
                    EffectApplyOptions.WithParameters(new Dictionary<string, double> { ["DeltaHP"] = -damage }));
                Assert.True(applyResult.IsSuccess);
            }

            if (context.CasterEffects is not null)
            {
                Assert.True(context.CasterEffects.ApplyEffect("Effect.BattleSpirit", context.ExecutionSource).IsSuccess);
            }
        }
    }
}
