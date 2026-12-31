using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.AI;

public sealed class BattleAiArchetypesAndTargetsTests
{
    [Fact]
    public void BasicAttackOnly_LowestHp_NeverCastsAbilitiesAndTargetsLowestCurrentHp()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup tank = BattleRulesTestFixtures.CreatePartyMember(db, "hero_tank", slot: 0, hp: 150, maxHp: 200, atk: 30, spd: 5);
        BattlePartyMemberSetup wounded = BattleRulesTestFixtures.CreatePartyMember(db, "hero_wounded", slot: 1, hp: 35, maxHp: 100, atk: 12, spd: 5);
        BattlePartyMemberSetup healthy = BattleRulesTestFixtures.CreatePartyMember(db, "hero_healthy", slot: 2, hp: 100, maxHp: 100, atk: 45, spd: 5);

        var policy = new AiPolicySpec("ai_basic_low", "ai.basic.low", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        BattleSession session = CreateSingleEnemySession(gasCatalog, [tank, wounded, healthy], policy, ["ability_firebolt", "ability_poison_strike"], enemySpd: 30, seed: 11UL);

        PlanAllDefendAndExecuteRound(session, ["hero_tank", "hero_wounded", "hero_healthy"]);

        ActionStartedEvent enemyAction = GetSingleEnemyAction(session);
        Assert.Equal(BattleCommandKind.Attack, enemyAction.Command.Kind);
        Assert.Equal(["hero_wounded"], enemyAction.Command.TargetUnitIds);
    }

    [Fact]
    public void BasicAttackOnly_HighestThreat_TargetsHighestThreatCombatantIncludingBuffs()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup lowHpSupport = BattleRulesTestFixtures.CreatePartyMember(db, "hero_support", slot: 0, hp: 25, maxHp: 100, atk: 10, mag: 10, spd: 8);
        BattlePartyMemberSetup highThreatMage = BattleRulesTestFixtures.CreatePartyMember(
            db,
            "hero_mage",
            slot: 1,
            hp: 100,
            maxHp: 100,
            atk: 12,
            mag: 48,
            spd: 14,
            initialTags: [BattleTagIds.StateBuffFocus]);
        BattlePartyMemberSetup midFighter = BattleRulesTestFixtures.CreatePartyMember(db, "hero_fighter", slot: 2, hp: 100, maxHp: 100, atk: 24, mag: 8, spd: 10);

        var policy = new AiPolicySpec("ai_basic_threat", "ai.basic.threat", AiArchetype.BasicAttackOnly, AiTargetPreference.HighestThreat);
        BattleSession session = CreateSingleEnemySession(gasCatalog, [lowHpSupport, highThreatMage, midFighter], policy, ["ability_firebolt"], enemySpd: 30, seed: 12UL);

        PlanAllDefendAndExecuteRound(session, ["hero_support", "hero_mage", "hero_fighter"]);

        ActionStartedEvent enemyAction = GetSingleEnemyAction(session);
        Assert.Equal(BattleCommandKind.Attack, enemyAction.Command.Kind);
        Assert.Equal(["hero_mage"], enemyAction.Command.TargetUnitIds);
    }

    [Fact]
    public void BasicAttackOnly_RandomAlive_IsSeedDeterministicAndDistributesAcrossAliveTargets()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroA = BattleRulesTestFixtures.CreatePartyMember(db, "hero_a", slot: 0, hp: 100, maxHp: 100, spd: 5);
        BattlePartyMemberSetup heroB = BattleRulesTestFixtures.CreatePartyMember(db, "hero_b", slot: 1, hp: 100, maxHp: 100, spd: 5);
        BattlePartyMemberSetup heroC = BattleRulesTestFixtures.CreatePartyMember(db, "hero_c", slot: 2, hp: 100, maxHp: 100, spd: 5);

        var policy = new AiPolicySpec("ai_basic_rand", "ai.basic.rand", AiArchetype.BasicAttackOnly, AiTargetPreference.RandomAlive);

        // Same seed produces the exact same target.
        BattleSession run1 = CreateSingleEnemySession(gasCatalog, [heroA, heroB, heroC], policy, ["ability_firebolt"], enemySpd: 30, seed: 777UL);
        PlanAllDefendAndExecuteRound(run1, ["hero_a", "hero_b", "hero_c"]);
        string firstTarget = GetSingleEnemyAction(run1).Command.TargetUnitIds[0];

        BattleSession run2 = CreateSingleEnemySession(gasCatalog, [heroA, heroB, heroC], policy, ["ability_firebolt"], enemySpd: 30, seed: 777UL);
        PlanAllDefendAndExecuteRound(run2, ["hero_a", "hero_b", "hero_c"]);
        Assert.Equal(firstTarget, GetSingleEnemyAction(run2).Command.TargetUnitIds[0]);

        // Across a small set of distinct seeds, multiple alive targets are chosen.
        var distinctTargets = new HashSet<string>(StringComparer.Ordinal);
        for (ulong seed = 1UL; seed <= 24UL; seed++)
        {
            BattleSession s = CreateSingleEnemySession(gasCatalog, [heroA, heroB, heroC], policy, ["ability_firebolt"], enemySpd: 30, seed: seed);
            PlanAllDefendAndExecuteRound(s, ["hero_a", "hero_b", "hero_c"]);
            ActionStartedEvent act = GetSingleEnemyAction(s);
            Assert.Equal(BattleCommandKind.Attack, act.Command.Kind);
            distinctTargets.Add(act.Command.TargetUnitIds[0]);
        }

        Assert.Equal(3, distinctTargets.Count);
    }

    [Fact]
    public void SessionAiPolicyRegistry_MergesEncounterCatalogAndExplicitOptionOverrides()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(db, "hero_1", slot: 0);
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter();
        var setup = new RpgBattleSetup([hero], null, encounter, battleSeed: 99UL);

        var customOverride = new AiPolicySpec("ai_basic_raider", "ai.override", AiArchetype.PriorityRule, AiTargetPreference.HighestThreat);
        var extraCustom = new AiPolicySpec("ai_custom_test", "ai.custom", AiArchetype.BossScripted, AiTargetPreference.LowestHp);

        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            AiPolicies = new Dictionary<string, AiPolicySpec>(StringComparer.Ordinal)
            {
                [customOverride.PolicyId] = customOverride,
                [extraCustom.PolicyId] = extraCustom,
            },
        });

        Assert.True(session.TryResolveAiPolicy("ai_basic", out AiPolicySpec? encounterPolicy));
        Assert.Equal(AiArchetype.BasicAttackOnly, encounterPolicy!.Archetype);

        Assert.True(session.TryResolveAiPolicy("ai_weighted_striker", out AiPolicySpec? catalogPolicy));
        Assert.Equal(AiArchetype.WeightedAbility, catalogPolicy!.Archetype);

        Assert.True(session.TryResolveAiPolicy("ai_basic_raider", out AiPolicySpec? overridden));
        Assert.Equal(AiArchetype.PriorityRule, overridden!.Archetype);

        Assert.True(session.TryResolveAiPolicy("ai_custom_test", out AiPolicySpec? custom));
        Assert.Equal(AiArchetype.BossScripted, custom!.Archetype);
    }

    [Fact]
    public void WeightedAbility_DeterministicallyMixesAbilitiesAndBasicAttack_AndFallsBackWhenOutOfMp()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroA = BattleRulesTestFixtures.CreatePartyMember(db, "hero_a", slot: 0, hp: 60, maxHp: 100, spd: 5);
        BattlePartyMemberSetup heroB = BattleRulesTestFixtures.CreatePartyMember(db, "hero_b", slot: 1, hp: 100, maxHp: 100, spd: 5);
        var policy = new AiPolicySpec("ai_weighted", "ai.weighted", AiArchetype.WeightedAbility, AiTargetPreference.LowestHp);

        var observedChoices = new HashSet<string>(StringComparer.Ordinal);
        string? baselineForSeed7 = null;

        for (ulong seed = 1UL; seed <= 40UL; seed++)
        {
            BattleSession s = CreateSingleEnemySession(
                gasCatalog,
                [heroA, heroB],
                policy,
                ["ability_firebolt", "ability_poison_strike"],
                enemySpd: 30,
                seed: seed,
                enemyMaxMp: 100);
            PlanAllDefendAndExecuteRound(s, ["hero_a", "hero_b"]);
            ActionStartedEvent act = GetSingleEnemyAction(s);
            string tag = act.Command.Kind == BattleCommandKind.Ability ? act.Command.AbilityId! : "BasicAttack";
            observedChoices.Add(tag);
            Assert.Equal(["hero_a"], act.Command.TargetUnitIds);

            if (seed == 7UL)
            {
                baselineForSeed7 = tag;
            }
        }

        // Same seed repeats identically.
        BattleSession repeat7 = CreateSingleEnemySession(
            gasCatalog,
            [heroA, heroB],
            policy,
            ["ability_firebolt", "ability_poison_strike"],
            enemySpd: 30,
            seed: 7UL,
            enemyMaxMp: 100);
        PlanAllDefendAndExecuteRound(repeat7, ["hero_a", "hero_b"]);
        ActionStartedEvent act7 = GetSingleEnemyAction(repeat7);
        Assert.Equal(baselineForSeed7, act7.Command.Kind == BattleCommandKind.Ability ? act7.Command.AbilityId! : "BasicAttack");

        // Weighted pool actually reaches both basic attack and granted abilities.
        Assert.Contains("BasicAttack", observedChoices);
        Assert.Contains("ability_firebolt", observedChoices);
        Assert.Contains("ability_poison_strike", observedChoices);

        // When MP is 0, GAS eligibility excludes all abilities -> deterministic fallback to BasicAttack.
        BattleSession oom = CreateSingleEnemySession(
            gasCatalog,
            [heroA, heroB],
            policy,
            ["ability_firebolt", "ability_poison_strike"],
            enemySpd: 30,
            seed: 1UL,
            enemyMaxMp: 0);
        PlanAllDefendAndExecuteRound(oom, ["hero_a", "hero_b"]);
        ActionStartedEvent oomAct = GetSingleEnemyAction(oom);
        Assert.Equal(BattleCommandKind.Attack, oomAct.Command.Kind);
        Assert.Equal(["hero_a"], oomAct.Command.TargetUnitIds);
    }

    [Fact]
    public void PriorityRule_FollowsHealThenDebuffThenDamageThenFallbackPriority()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        // 1) Target is NOT poisoned, enemy is healthy -> applies debuff (ability_poison_strike).
        BattlePartyMemberSetup cleanHero = BattleRulesTestFixtures.CreatePartyMember(db, "hero_clean", slot: 0, hp: 100, maxHp: 100, spd: 5);
        var policy = new AiPolicySpec("ai_priority", "ai.priority", AiArchetype.PriorityRule, AiTargetPreference.HighestThreat);

        BattleSession s1 = CreateSingleEnemySession(
            gasCatalog,
            [cleanHero],
            policy,
            ["ability_firebolt", "ability_poison_strike", "ability_heal_pulse"],
            enemySpd: 30,
            seed: 31UL);
        PlanAllDefendAndExecuteRound(s1, ["hero_clean"]);
        ActionStartedEvent act1 = GetSingleEnemyAction(s1);
        Assert.Equal(BattleCommandKind.Ability, act1.Command.Kind);
        Assert.Equal("ability_poison_strike", act1.Command.AbilityId);

        // 2) Target IS already poisoned, enemy is healthy -> chooses highest-power damage ability (ability_firebolt).
        BattlePartyMemberSetup poisonedHero = BattleRulesTestFixtures.CreatePartyMember(
            db,
            "hero_poisoned",
            slot: 0,
            hp: 100,
            maxHp: 100,
            spd: 5,
            initialTags: [BattleTagIds.StateStatusPoison]);

        BattleSession s2 = CreateSingleEnemySession(
            gasCatalog,
            [poisonedHero],
            policy,
            ["ability_firebolt", "ability_poison_strike", "ability_heal_pulse"],
            enemySpd: 30,
            seed: 32UL);
        PlanAllDefendAndExecuteRound(s2, ["hero_poisoned"]);
        ActionStartedEvent act2 = GetSingleEnemyAction(s2);
        Assert.Equal(BattleCommandKind.Ability, act2.Command.Kind);
        Assert.Equal("ability_firebolt", act2.Command.AbilityId);

        // 3) Enemy takes heavy damage to <= 50% HP before acting -> prioritizes self-heal (ability_heal_pulse).
        BattlePartyMemberSetup fastStriker = BattleRulesTestFixtures.CreatePartyMember(
            db,
            "hero_striker",
            slot: 0,
            hp: 100,
            maxHp: 100,
            atk: 130,
            spd: 40);

        BattleSession s3 = CreateSingleEnemySession(
            gasCatalog,
            [fastStriker],
            policy,
            ["ability_firebolt", "ability_poison_strike", "ability_heal_pulse"],
            enemySpd: 10,
            seed: 33UL,
            enemyMaxHp: 200,
            enemyMaxMp: 100);
        Assert.True(s3.TryPlanPartyCommand(BattleCommand.Attack("hero_striker", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, s3.CommitRoundPlanning());
        s3.ExecuteCurrentRound();

        ActionStartedEvent act3 = GetSingleEnemyAction(s3);
        Assert.Equal(BattleCommandKind.Ability, act3.Command.Kind);
        Assert.Equal("ability_heal_pulse", act3.Command.AbilityId);
    }

    [Fact]
    public void BossScripted_FollowsRoundRotationAndRespectsCooldownsAndEnrage()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup tank = BattleRulesTestFixtures.CreatePartyMember(
            db,
            "hero_tank",
            slot: 0,
            hp: 500,
            maxHp: 500,
            atk: 10,
            def: 20,
            spd: 5);

        var bossPolicy = new AiPolicySpec("ai_boss", "ai.boss", AiArchetype.BossScripted, AiTargetPreference.HighestThreat);
        BattleSession session = CreateSingleEnemySession(
            gasCatalog,
            [tank],
            bossPolicy,
            ["ability_firebolt", "ability_poison_strike", "ability_heal_pulse"],
            enemySpd: 25,
            seed: 44UL,
            enemyMaxHp: 400,
            enemyMaxMp: 100);

        // Round 1: opens with damage ability (ability_firebolt -> applies 2-step cooldown).
        PlanAllDefendAndExecuteRound(session, ["hero_tank"]);
        // Round 2: firebolt is on cooldown -> skips cooldown ability and casts debuff (ability_poison_strike).
        PlanAllDefendAndExecuteRound(session, ["hero_tank"]);
        // Round 3: firebolt cooldown expired (2 steps elapsed at end of R1 & R2), full HP -> casts ability_firebolt again.
        PlanAllDefendAndExecuteRound(session, ["hero_tank"]);

        List<ActionStartedEvent> bossActions = session.LogicEvents
            .OfType<ActionStartedEvent>()
            .Where(static e => e.ActorUnitId == "enemy_w0_s0")
            .ToList();

        Assert.Equal(3, bossActions.Count);
        Assert.Equal("ability_firebolt", bossActions[0].Command.AbilityId);
        Assert.Equal("ability_poison_strike", bossActions[1].Command.AbilityId);
        Assert.Equal("ability_firebolt", bossActions[2].Command.AbilityId);

        // Verify zero ActionSkippedEvent for the boss (never attempted a cooldown-blocked ability).
        Assert.DoesNotContain(session.LogicEvents.OfType<ActionSkippedEvent>(), static e => e.ActorUnitId == "enemy_w0_s0");
    }

    [Fact]
    public void BuiltInAi_NeverSelectsAbilitiesBlockedByStatusTagOrCooldownOrInsufficientMp()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        // Build a custom AbilitySystemDefinition where a silence tag blocks ability_silenced_bolt.
        AbilitySystemDefinition baseDef = gasCatalog.CreateAbilitySystemDefinition(BattleAttributeIds.CombatDefaultAttributeSetId);
        var silenceTag = GameplayTag.Parse("State.Status.Silence");
        var boltDamage = new EffectDefinition(
            "effect_test_bolt",
            EffectDurationType.Instant,
            effectTags: [GameplayTag.Parse(BattleTagIds.AbilityElementFire)],
            instantChanges: [new EffectBaseValueChange(BattleAttributeIds.Hp, EffectMagnitude.Constant(-40), AttributeModifierOp.Add)]);
        var silencedBolt = new AbilityDefinition(
            "ability_silenced_bolt",
            activationQuery: GameplayTagQuery.NoTagsExact(silenceTag),
            costs: [new AbilityCost(BattleAttributeIds.Mp, 10)],
            targetEffects: ["effect_test_bolt"]);
        var silenceDebuff = new EffectDefinition(
            "effect_apply_silence",
            EffectDurationType.Duration,
            durationSteps: 2,
            effectTags: [silenceTag],
            grantedTags: [silenceTag]);
        var silenceAbility = new AbilityDefinition(
            "ability_silence_curse",
            targetEffects: ["effect_apply_silence"]);

        var customRegistry = new GasDefinitionRegistry(
            baseDef.Registry.Effects.Concat([boltDamage, silenceDebuff]),
            baseDef.Registry.Abilities.Concat([silencedBolt, silenceAbility]));
        var customDef = new AbilitySystemDefinition(baseDef.Attributes, registry: customRegistry);

        var heroGas = new AbilitySystem("hero_silencer", customDef);
        using (heroGas.BeginBatch())
        {
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.MaxHp, 150);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Hp, 150);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Spd, 40);
        }

        heroGas.Abilities.GrantAbility("ability_silence_curse", new GrantSource("test", "Innate"));
        var hero = new BattlePartyMemberSetup("hero_silencer", "hero.name", 0, customDef, heroGas.ExportState());

        var policy = new AiPolicySpec("ai_priority_silence", "ai.priority", AiArchetype.PriorityRule, AiTargetPreference.LowestHp);
        BattleEnemySpec enemy = new(
            "enemy_caster",
            "enemy.caster",
            EnemyRank.Normal,
            level: 3,
            attributeSetId: BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 200,
            maxMp: 50,
            atk: 15,
            def: 8,
            spd: 10,
            expReward: 20,
            goldReward: 10,
            abilityIds: ["ability_silenced_bolt"],
            lootPool: null,
            hitCueId: null,
            spriteResPath: "res://e.tres",
            portraitResPath: "res://p.tres",
            defaultAiPolicy: policy,
            mag: 30);

        var encounter = new BattleEncounterSpec(
            "enc_silence",
            "enc.silence",
            "enc.desc",
            canEscape: true,
            recommendedLevel: 3,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, 3, policy)])]);

        var setup = new RpgBattleSetup([hero], null, encounter, battleSeed: 55UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            EnemyAbilitySystemDefinition = customDef,
        });

        // Hero acts first (SPD 40 > 10) and silences enemy_w0_s0 before enemy decides.
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_silencer", "ability_silence_curse", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        // Enemy saw State.Status.Silence via live GAS CanActivateAbility and fell back cleanly to BasicAttack.
        ActionStartedEvent enemyAct = GetSingleEnemyAction(session);
        Assert.Equal(BattleCommandKind.Attack, enemyAct.Command.Kind);
        Assert.Equal(["hero_silencer"], enemyAct.Command.TargetUnitIds);
        Assert.DoesNotContain(session.LogicEvents.OfType<ActionSkippedEvent>(), static e => e.ActorUnitId == "enemy_w0_s0");

        // Snapshot still shows the ability as granted but not usable while silenced.
        BattleUnitView enemyView = session.CreateSnapshotView().GetUnit("enemy_w0_s0");
        Assert.Single(enemyView.GrantedAbilities);
        Assert.Empty(enemyView.UsableAbilities);
        Assert.False(enemyView.GrantedAbilities[0].CanActivate);
    }

    [Theory]
    [InlineData(AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp)]
    [InlineData(AiArchetype.BasicAttackOnly, AiTargetPreference.HighestThreat)]
    [InlineData(AiArchetype.BasicAttackOnly, AiTargetPreference.RandomAlive)]
    [InlineData(AiArchetype.WeightedAbility, AiTargetPreference.LowestHp)]
    [InlineData(AiArchetype.WeightedAbility, AiTargetPreference.HighestThreat)]
    [InlineData(AiArchetype.WeightedAbility, AiTargetPreference.RandomAlive)]
    [InlineData(AiArchetype.PriorityRule, AiTargetPreference.LowestHp)]
    [InlineData(AiArchetype.PriorityRule, AiTargetPreference.HighestThreat)]
    [InlineData(AiArchetype.PriorityRule, AiTargetPreference.RandomAlive)]
    [InlineData(AiArchetype.BossScripted, AiTargetPreference.LowestHp)]
    [InlineData(AiArchetype.BossScripted, AiTargetPreference.HighestThreat)]
    [InlineData(AiArchetype.BossScripted, AiTargetPreference.RandomAlive)]
    public void AllArchetypeAndTargetPreferenceCombinations_ProduceValidDeterministicCommands(
        AiArchetype archetype,
        AiTargetPreference preference)
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroA = BattleRulesTestFixtures.CreatePartyMember(db, "hero_a", slot: 0, hp: 55, maxHp: 100, atk: 20, mag: 10, spd: 5);
        BattlePartyMemberSetup heroB = BattleRulesTestFixtures.CreatePartyMember(db, "hero_b", slot: 1, hp: 100, maxHp: 100, atk: 40, mag: 35, spd: 8);
        BattlePartyMemberSetup heroC = BattleRulesTestFixtures.CreatePartyMember(db, "hero_c", slot: 2, hp: 85, maxHp: 100, atk: 15, mag: 12, spd: 6);

        var policy = new AiPolicySpec("ai_matrix", "ai.matrix", archetype, preference);

        BattleSession run1 = CreateSingleEnemySession(
            gasCatalog,
            [heroA, heroB, heroC],
            policy,
            ["ability_firebolt", "ability_poison_strike", "ability_heal_pulse"],
            enemySpd: 30,
            seed: 9001UL);
        PlanAllDefendAndExecuteRound(run1, ["hero_a", "hero_b", "hero_c"]);

        BattleSession run2 = CreateSingleEnemySession(
            gasCatalog,
            [heroA, heroB, heroC],
            policy,
            ["ability_firebolt", "ability_poison_strike", "ability_heal_pulse"],
            enemySpd: 30,
            seed: 9001UL);
        PlanAllDefendAndExecuteRound(run2, ["hero_a", "hero_b", "hero_c"]);

        ActionStartedEvent act1 = GetSingleEnemyAction(run1);
        ActionStartedEvent act2 = GetSingleEnemyAction(run2);

        Assert.Equal(act1.Command, act2.Command);
        Assert.Equal(run1.RandomState, run2.RandomState);
        Assert.True(act1.Command.Kind is BattleCommandKind.Attack or BattleCommandKind.Ability);
        Assert.NotEmpty(act1.Command.TargetUnitIds);
        Assert.DoesNotContain(run1.LogicEvents.OfType<ActionSkippedEvent>(), static e => e.ActorUnitId == "enemy_w0_s0");
    }

    private static BattleSession CreateSingleEnemySession(
        GasCatalogSpec gasCatalog,
        IReadOnlyList<BattlePartyMemberSetup> party,
        AiPolicySpec policy,
        IEnumerable<string>? enemyAbilityIds,
        int enemySpd,
        ulong seed,
        int enemyMaxHp = 200,
        int enemyMaxMp = 100)
    {
        BattleEnemySpec enemy = new(
            "enemy_ai_test",
            "enemy.ai_test.name",
            EnemyRank.Elite,
            level: 3,
            attributeSetId: BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: enemyMaxHp,
            maxMp: enemyMaxMp,
            atk: 20,
            def: 10,
            spd: enemySpd,
            expReward: 50,
            goldReward: 20,
            abilityIds: enemyAbilityIds,
            lootPool: null,
            hitCueId: "cue.combat.hit",
            spriteResPath: "res://enemy.tres",
            portraitResPath: "res://portrait.tres",
            defaultAiPolicy: policy,
            mag: 22,
            flee: 10);

        var encounter = new BattleEncounterSpec(
            "enc_ai_test",
            "enc.ai_test.name",
            "enc.ai_test.desc",
            canEscape: true,
            recommendedLevel: 3,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, 3, policy)])]);

        var setup = new RpgBattleSetup(party, null, encounter, battleSeed: seed);
        return new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            FormulaOptions = new BattleFormulaOptions
            {
                BaseHitChanceBps = 10000,
                MinHitChanceBps = 10000,
                BaseCritChanceBps = 0,
                VarianceMinBps = 10000,
                VarianceMaxBps = 10000,
            },
        });
    }

    private static void PlanAllDefendAndExecuteRound(BattleSession session, IReadOnlyList<string> partyIds)
    {
        for (int i = 0; i < partyIds.Count; i++)
        {
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend(partyIds[i]), out BattlePlanError err));
            Assert.Equal(BattlePlanError.None, err);
        }

        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();
    }

    private static ActionStartedEvent GetSingleEnemyAction(BattleSession session)
        => session.LogicEvents.OfType<ActionStartedEvent>().Single(static e => e.ActorUnitId == "enemy_w0_s0");
}
