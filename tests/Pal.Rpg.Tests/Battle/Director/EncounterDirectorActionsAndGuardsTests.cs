using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Director;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.TurnScheduling;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Director;

public sealed class EncounterDirectorActionsAndGuardsTests
{
    private static readonly BattleFormulaOptions DeterministicFormulaOptions = new()
    {
        BaseHitChanceBps = 10_000,
        MinHitChanceBps = 10_000,
        BaseCritChanceBps = 0,
        VarianceMinBps = 10_000,
        VarianceMaxBps = 10_000,
    };

    [Fact]
    public void OnHpBelow_UsesExactIntegerInequality_AndNeverFiresOnLethalDamageOrLethalPeriodic()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        // Enemy with MaxHP = 30. Damage = 20 leaves HP = 10 (10/30 = 33.333%).
        // 10 * 100 = 1000 > 30 * 33 = 990  -> MUST NOT trigger threshold 33%
        // 10 * 100 = 1000 <= 30 * 34 = 1020 -> MUST trigger threshold 34%
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 200, maxHp: 200, atk: 20, def: 10, spd: 30);
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_ratio", maxHp: 30, atk: 5, def: 0, spd: 5);

        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_33_pct",
                EncounterHook.OnHpBelow,
                priority: 20,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_ratio", 33)],
                actions: [new ShowBannerTextActionSpec("banner.33")]),
            new EncounterDirectorRuleSpec(
                "r_34_pct",
                EncounterHook.OnHpBelow,
                priority: 10,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_ratio", 34)],
                actions: [new ShowBannerTextActionSpec("banner.34")]),
            new EncounterDirectorRuleSpec(
                "r_defeated",
                EncounterHook.OnUnitDefeated,
                priority: 10,
                once: true,
                conditions: [new TargetEnemyDefeatedConditionSpec("enemy_ratio")],
                actions: [new ShowBannerTextActionSpec("banner.defeated")]),
        ];

        var enc = new BattleEncounterSpec(
            "enc_ratio", "n", "d", true, 1, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)])],
            rules);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 11UL),
            new BattleSessionOptions { GasCatalog = gasCatalog, FormulaOptions = DeterministicFormulaOptions });

        // Round 1: Hit for 20 -> HP becomes 10 / 30 (33.33%)
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(10, session.GetUnit("enemy_w0_s0").CurrentHp);
        Assert.DoesNotContain("r_33_pct", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains("r_34_pct", session.ConsumedDirectorOnceRuleIds);

        // Round 2: Lethal hit for 20 -> HP becomes 0 / 30 -> ONLY OnUnitDefeated fires, r_33_pct MUST NOT fire!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        Assert.DoesNotContain("r_33_pct", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains("r_defeated", session.ConsumedDirectorOnceRuleIds);
    }

    [Fact]
    public void ForceBattleOutcome_EmitsTrailingPresentationInSameRule_SkipsRemainingLogicAndRules_AndTerminatesEarly()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        // hero_1 has poison at 5 HP so if round-end GAS ran it would kill hero_1!
        BattlePartyMemberSetup hero1 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 5, maxHp: 100, atk: 50, def: 10, spd: 30,
            initialEffectIds: ["effect_poison_dot"]);
        BattlePartyMemberSetup hero2 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_2", slot: 1, hp: 100, maxHp: 100, atk: 20, def: 10, spd: 5);

        var bossPolicy = new AiPolicySpec("ai_basic", "ai.basic", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        var boss = new BattleEnemySpec(
            "enemy_boss", "enemy.boss", EnemyRank.Boss, 5, BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 100, maxMp: 20, atk: 10, def: 0, spd: 10, expReward: 100, goldReward: 50,
            abilityIds: null, lootPool: null, hitCueId: null,
            spriteResPath: "res://e.tres", portraitResPath: "res://p.tres", defaultAiPolicy: bossPolicy);

        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_force_victory",
                EncounterHook.OnHpBelow,
                priority: 30,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_boss", 50)],
                actions:
                [
                    new GrantTagActionSpec(EncounterTargetScope.BossUnit, BattleTagIds.StateBuffFocus),
                    new ForceBattleOutcomeActionSpec(EncounterForcedOutcome.Victory),
                    // Logic action AFTER ForceBattleOutcome in same rule MUST be skipped!
                    new GrantTagActionSpec(EncounterTargetScope.BossUnit, BattleTagIds.StateBossEnraged),
                    // Trailing presentation actions in same rule MUST STILL be emitted!
                    new PlayBattleScriptActionSpec("battle.outro.script", "forced_win_node"),
                    new ShowBannerTextActionSpec("banner.forced_win"),
                ]),
            new EncounterDirectorRuleSpec(
                "r_after_force_same_hook",
                EncounterHook.OnHpBelow,
                priority: 20,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_boss", 50)],
                actions:
                [
                    new ShowBannerTextActionSpec("banner.must_not_emit"),
                ]),
        ];

        var enc = new BattleEncounterSpec(
            "enc_force", "n", "d", true, 5, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, boss, boss.Level, boss.DefaultAiPolicy)])],
            rules);

        var session = new BattleSession(
            new RpgBattleSetup([hero1, hero2], [], enc, 77UL),
            new BattleSessionOptions { GasCatalog = gasCatalog, FormulaOptions = DeterministicFormulaOptions });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_2", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Ended, session.Phase);
        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        Assert.Equal(TurnSchedulerState.Terminated, session.SchedulerState);

        // Pre-force logic action applied, post-force logic action skipped!
        BattleUnitSnapshot bossSnap = session.GetUnit("enemy_w0_s0");
        Assert.Contains(BattleTagIds.StateBuffFocus, bossSnap.ActiveTags);
        Assert.DoesNotContain(BattleTagIds.StateBossEnraged, bossSnap.ActiveTags);

        // Trailing presentation actions in the forcing rule WERE emitted!
        Assert.Contains(session.Events, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.outro.script", EntryNode: "forced_win_node" });
        Assert.Contains(session.Events, static e => e is ShowBannerTextPresentationEvent { TextKey: "banner.forced_win" });

        // Subsequent rule in the same hook was skipped!
        Assert.DoesNotContain("r_after_force_same_hook", session.ConsumedDirectorOnceRuleIds);
        Assert.DoesNotContain(session.Events, static e => e is ShowBannerTextPresentationEvent { TextKey: "banner.must_not_emit" });

        // Remaining pending slots (boss & hero_2) were NOT executed and NO normal round-end GAS step occurred!
        Assert.Single(session.LogicEvents.OfType<ActionStartedEvent>());
        Assert.Empty(session.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(5, session.GetUnit("hero_1").CurrentHp);
    }

    [Fact]
    public void ForceBattleOutcome_MapsDefeatAndRetreatCorrectly()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(db, "hero_1", slot: 0);
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy();

        BattleEncounterSpec MakeEnc(EncounterForcedOutcome forced) => new(
            $"enc_force_{forced}", "n", "d", true, 1, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)])],
            [new EncounterDirectorRuleSpec(
                "r_force",
                EncounterHook.OnBattleStart,
                priority: 10,
                once: true,
                conditions: [],
                actions: [new ForceBattleOutcomeActionSpec(forced)])]);

        var defeatSession = new BattleSession(
            new RpgBattleSetup([hero], [], MakeEnc(EncounterForcedOutcome.Defeat), 1UL),
            new BattleSessionOptions { GasCatalog = gasCatalog });
        Assert.Equal(BattleSessionPhase.Ended, defeatSession.Phase);
        Assert.Equal(BattleOutcome.Defeat, defeatSession.Outcome);

        var retreatSession = new BattleSession(
            new RpgBattleSetup([hero], [], MakeEnc(EncounterForcedOutcome.Retreat), 2UL),
            new BattleSessionOptions { GasCatalog = gasCatalog });
        Assert.Equal(BattleSessionPhase.Ended, retreatSession.Phase);
        Assert.Equal(BattleOutcome.Escaped, retreatSession.Outcome);
    }

    [Fact]
    public void SpawnReinforcement_PrefersConfiguredSlot_FallsBackAscending_SkipsWhen6Full_AndDoesNotActInSameRound()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 300, maxHp: 300, atk: 50, def: 20, spd: 30);
        BattleEnemySpec vanguard = BattleRulesTestFixtures.CreateEnemy("enemy_vanguard", maxHp: 100, atk: 5, def: 0, spd: 5);
        BattleEnemySpec add = BattleRulesTestFixtures.CreateEnemy("enemy_add", maxHp: 80, atk: 5, def: 0, spd: 25);

        // Initial wave occupies slots 1, 2, 3, 4 (leaving 0 and 5 free).
        // OnHpBelow for vanguard tries to spawn 3 adds all preferring slot 2:
        //   1st -> slot 2 occupied -> falls back to slot 0
        //   2nd -> slot 2 occupied, 0 occupied -> falls back to slot 5
        //   3rd -> all 6 slots (0..5) full -> gracefully skips & emits DirectorDiagnosticEvent!
        var wave0 = new EncounterWaveSpec(0,
        [
            new EncounterEnemyPlacementSpec(1, vanguard, vanguard.Level, vanguard.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(2, add, add.Level, add.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(3, add, add.Level, add.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(4, add, add.Level, add.DefaultAiPolicy),
        ]);

        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_spawn_three",
                EncounterHook.OnHpBelow,
                priority: 10,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_vanguard", 50)],
                actions:
                [
                    new SpawnReinforcementActionSpec("enemy_add", FormationSlot: 2),
                    new SpawnReinforcementActionSpec("enemy_add", FormationSlot: 2),
                    new SpawnReinforcementActionSpec("enemy_add", FormationSlot: 2),
                ]),
        ];

        var enc = new BattleEncounterSpec("enc_spawn", "n", "d", true, 2, "res://b.tres", null, null, null, [wave0], rules);
        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 55UL),
            new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                Enemies = new Dictionary<string, BattleEnemySpec>(StringComparer.Ordinal) { ["enemy_add"] = add },
                FormulaOptions = DeterministicFormulaOptions,
            });

        // Round 1: hero hits vanguard (100 -> 50) -> triggers r_spawn_three
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        ReinforcementSpawnedEvent[] spawns = session.LogicEvents.OfType<ReinforcementSpawnedEvent>().ToArray();
        Assert.Equal(2, spawns.Length);
        Assert.Equal(2, spawns[0].PreferredFormationSlot);
        Assert.Equal(0, spawns[0].ResolvedFormationSlot);
        Assert.Equal(2, spawns[1].PreferredFormationSlot);
        Assert.Equal(5, spawns[1].ResolvedFormationSlot);

        // 3rd spawn skipped cleanly with deterministic diagnostic event
        Assert.Contains(
            session.LogicEvents.OfType<DirectorDiagnosticEvent>(),
            static d => d.Code == EncounterDirectorRuntime.DiagnosticCodeReinforcementSlotsFull);

        // All 6 enemy slots occupied, no 7th enemy created
        Assert.Equal(6, session.GetEnemyUnits().Count(static u => u.IsAlive));

        // Newly spawned reinforcements (SPD 25) MUST NOT have acted in Round 1!
        string spawnedId0 = spawns[0].UnitId;
        string spawnedId1 = spawns[1].UnitId;
        Assert.DoesNotContain(
            session.LogicEvents.OfType<ActionStartedEvent>(),
            e => e.RoundNumber == 1 && (e.ActorUnitId == spawnedId0 || e.ActorUnitId == spawnedId1));

        // Round 2: newly spawned reinforcements DO participate in normal scheduling!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Contains(
            session.LogicEvents.OfType<ActionStartedEvent>(),
            e => e.RoundNumber == 2 && e.ActorUnitId == spawnedId0);
        Assert.Contains(
            session.LogicEvents.OfType<ActionStartedEvent>(),
            e => e.RoundNumber == 2 && e.ActorUnitId == spawnedId1);
    }

    [Fact]
    public void QueueAbility_InsertsNextWithoutAcceleratingGas_AndEnforcesPerActorExtraActionCap()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 500, maxHp: 500, atk: 50, def: 10, spd: 30,
            initialEffectIds: ["effect_poison_dot"]);

        var bossPolicy = new AiPolicySpec("ai_basic", "ai.basic", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        var boss = new BattleEnemySpec(
            "enemy_boss", "enemy.boss", EnemyRank.Boss, 5, BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 200, maxMp: 200, atk: 10, def: 0, spd: 5, expReward: 100, goldReward: 50,
            abilityIds: ["ability_heal_pulse"], lootPool: null, hitCueId: null,
            spriteResPath: "res://e.tres", portraitResPath: "res://p.tres", defaultAiPolicy: bossPolicy,
            mag: 10);

        // Rule tries to queue 3 extra abilities in one hook when MaxExtraActionsPerActorPerRound = 2.
        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_queue_three",
                EncounterHook.OnHpBelow,
                priority: 10,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_boss", 80)],
                actions:
                [
                    new QueueAbilityActionSpec("enemy_boss", "ability_heal_pulse", EncounterTargetScope.Self),
                    new QueueAbilityActionSpec("enemy_boss", "ability_heal_pulse", EncounterTargetScope.Self),
                    new QueueAbilityActionSpec("enemy_boss", "ability_heal_pulse", EncounterTargetScope.Self),
                ]),
        ];

        var enc = new BattleEncounterSpec(
            "enc_queue", "n", "d", true, 5, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, boss, boss.Level, boss.DefaultAiPolicy)])],
            rules);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 88UL),
            new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                MaxExtraActionsPerActorPerRound = 2,
                FormulaOptions = DeterministicFormulaOptions,
            });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        // Step 1: hero attacks boss -> queues 2 extra actions, 3rd hits cap
        session.StepNextAction();
        Assert.Equal(2, session.LogicEvents.OfType<ExtraActionScheduledEvent>().Count());
        Assert.Contains(
            session.LogicEvents.OfType<ActionCapReachedEvent>(),
            static e => e.CapKind == "PerActorExtraActions" && e.Limit == 2);

        // Step 2 & 3: boss executes the 2 InsertNext queued abilities BEFORE its normal turn; ZERO GAS steps yet!
        session.StepNextAction();
        session.StepNextAction();
        Assert.Empty(session.LogicEvents.OfType<GasSteppedEvent>());

        // Step 4: boss executes its normal scheduled turn -> normal round end steps GAS strictly ONCE!
        session.StepNextAction();
        GasSteppedEvent gasStep = Assert.Single(session.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(1, gasStep.StepsAdvanced);
        Assert.Equal(2, session.CurrentRound);
    }

    [Fact]
    public void ApplyRemoveEffect_GrantRemoveTag_AndSwitchAiPolicy_WorkDeterministicallyWithoutMutatingSetup()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 400, maxHp: 400, atk: 20, def: 10, spd: 30);

        AiPolicySpec basicPolicy = encounterCatalog.GetAiPolicy("ai_basic_raider");
        AiPolicySpec tacticianPolicy = encounterCatalog.GetAiPolicy("ai_priority_tactician");

        var boss = new BattleEnemySpec(
            "enemy_boss", "enemy.boss", EnemyRank.Boss, 5, BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 200, maxMp: 100, atk: 15, def: 0, spd: 10, expReward: 100, goldReward: 50,
            abilityIds: ["ability_firebolt"], lootPool: null, hitCueId: null,
            spriteResPath: "res://e.tres", portraitResPath: "res://p.tres", defaultAiPolicy: basicPolicy);

        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_buff_and_switch",
                EncounterHook.OnBattleStart,
                priority: 20,
                once: true,
                conditions: [],
                actions:
                [
                    new ApplyEffectActionSpec(EncounterTargetScope.BossUnit, "effect_battle_focus"),
                    new GrantTagActionSpec(EncounterTargetScope.BossUnit, BattleTagIds.StateBossEnraged),
                    new SwitchAiPolicyActionSpec(EncounterTargetScope.BossUnit, "enemy_boss", tacticianPolicy.PolicyId),
                ]),
            new EncounterDirectorRuleSpec(
                "r_cleanse_round_end",
                EncounterHook.OnRoundEnd,
                priority: 10,
                once: true,
                conditions: [new UnitHasTagConditionSpec(EncounterTargetScope.BossUnit, BattleTagIds.StateBossEnraged)],
                actions:
                [
                    new RemoveEffectActionSpec(EncounterTargetScope.BossUnit, "effect_battle_focus"),
                    new RemoveTagActionSpec(EncounterTargetScope.BossUnit, BattleTagIds.StateBossEnraged),
                    new SwitchAiPolicyActionSpec(EncounterTargetScope.AllEnemies, null, basicPolicy.PolicyId),
                ]),
        ];

        var enc = new BattleEncounterSpec(
            "enc_state_ops", "n", "d", true, 5, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, boss, boss.Level, basicPolicy)])],
            rules);

        var setup = new RpgBattleSetup([hero], [], enc, 123UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            FormulaOptions = DeterministicFormulaOptions,
        });

        // After OnBattleStart: effect_battle_focus (+20% ATK -> 15 * 1.2 = 18), Enraged tag, AI policy switched
        BattleUnitSnapshot beforeRound = session.GetUnit("enemy_w0_s0");
        Assert.Equal(18, beforeRound.Atk);
        Assert.Contains(BattleTagIds.StateBossEnraged, beforeRound.ActiveTags);
        Assert.Contains(BattleTagIds.StateBuffFocus, beforeRound.ActiveTags);
        Assert.Equal(tacticianPolicy.PolicyId, beforeRound.ActiveAiPolicyId);
        // Frozen setup was NEVER mutated!
        Assert.Equal(basicPolicy.PolicyId, setup.Encounter!.Waves[0].Enemies[0].EffectiveAiPolicy.PolicyId);

        // Execute Round 1: boss uses PriorityRule AI -> casts ability_firebolt, then OnRoundEnd cleanses & reverts AI!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        ActionStartedEvent bossR1 = session.LogicEvents
            .OfType<ActionStartedEvent>()
            .Single(static e => e.RoundNumber == 1 && e.ActorUnitId == "enemy_w0_s0");
        Assert.Equal(BattleCommandKind.Ability, bossR1.Command.Kind);
        Assert.Equal("ability_firebolt", bossR1.Command.AbilityId);

        BattleUnitSnapshot afterRound = session.GetUnit("enemy_w0_s0");
        Assert.Equal(15, afterRound.Atk);
        Assert.DoesNotContain(BattleTagIds.StateBossEnraged, afterRound.ActiveTags);
        Assert.DoesNotContain(BattleTagIds.StateBuffFocus, afterRound.ActiveTags);
        Assert.Equal(basicPolicy.PolicyId, afterRound.ActiveAiPolicyId);
    }

    [Fact]
    public void DirectorReentrancyDepthLimit_TruncatesCleanlyAndEmitsDiagnosticEvent_Default8AndCustom()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec baseGas = db.ToGasSpec();
        AbilitySystemDefinition baseDef = baseGas.CreateAbilitySystemDefinition(BattleAttributeIds.CombatDefaultAttributeSetId);

        // Custom instant -5 HP effect so a repeatable OnHpBelow rule triggers recursive OnHpBelow dispatches!
        var chipDamageEffect = new EffectDefinition(
            "effect_director_chip_5",
            EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange(BattleAttributeIds.Hp, EffectMagnitude.Constant(-5), AttributeModifierOp.Add)]);
        var augmentedRegistry = new GasDefinitionRegistry(
            baseDef.Registry.Effects.Concat([chipDamageEffect]),
            baseDef.Registry.Abilities);
        var augmentedDef = new AbilitySystemDefinition(baseDef.Attributes, registry: augmentedRegistry);

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 200, maxHp: 200, atk: 20, def: 10, spd: 30);
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_reentrant", maxHp: 500, atk: 5, def: 0, spd: 5);

        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_recursive_chip",
                EncounterHook.OnHpBelow,
                priority: 10,
                once: false,
                conditions: [new HpRatioBelowConditionSpec("enemy_reentrant", 99)],
                actions: [new ApplyEffectActionSpec(EncounterTargetScope.TriggeringUnit, "effect_director_chip_5")]),
        ];

        var enc = new BattleEncounterSpec(
            "enc_reentrant", "n", "d", true, 1, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)])],
            rules);

        // 1) Default depth cap = 8
        var defaultSession = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 333UL),
            new BattleSessionOptions
            {
                EnemyAbilitySystemDefinition = augmentedDef,
                FormulaOptions = DeterministicFormulaOptions,
            });

        Assert.Equal(EncounterDirectorRuntime.DefaultMaxReentrancyDepth, defaultSession.Director.MaxReentrancyDepth);
        Assert.True(defaultSession.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, defaultSession.CommitRoundPlanning());
        defaultSession.StepNextAction();

        // Depth 1..8 triggered 8 times, 9th reentrant dispatch truncated cleanly with diagnostic event!
        Assert.Equal(8, defaultSession.LogicEvents.OfType<DirectorRuleTriggeredEvent>().Count(static e => e.RuleId == "r_recursive_chip"));
        Assert.Single(
            defaultSession.LogicEvents.OfType<DirectorDiagnosticEvent>(),
            static d => d.Code == EncounterDirectorRuntime.DiagnosticCodeReentrancyLimit);
        Assert.Equal(0, defaultSession.Director.CurrentReentrancyDepth);
        // 500 - 20 (hero attack) - 8 * 5 (director chip) = 440
        Assert.Equal(440, defaultSession.GetUnit("enemy_w0_s0").CurrentHp);

        // 2) Custom depth cap = 3
        var customSession = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 333UL),
            new BattleSessionOptions
            {
                EnemyAbilitySystemDefinition = augmentedDef,
                MaxDirectorReentrancyDepth = 3,
                FormulaOptions = DeterministicFormulaOptions,
            });

        Assert.True(customSession.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, customSession.CommitRoundPlanning());
        customSession.StepNextAction();

        Assert.Equal(3, customSession.LogicEvents.OfType<DirectorRuleTriggeredEvent>().Count(static e => e.RuleId == "r_recursive_chip"));
        Assert.Single(
            customSession.LogicEvents.OfType<DirectorDiagnosticEvent>(),
            static d => d.Code == EncounterDirectorRuntime.DiagnosticCodeReentrancyLimit);
        Assert.Equal(465, customSession.GetUnit("enemy_w0_s0").CurrentHp);
    }

    [Fact]
    public void PeriodicDamage_TriggersOnHpBelowWhenSurviving_AndOnlyOnUnitDefeatedWhenLethal()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 200, maxHp: 200, mp: 100, maxMp: 100, atk: 5, def: 20, spd: 30,
            abilityIds: ["ability_poison_strike"]);

        // Two enemies:
        // - enemy_survives (HP 20): poison tick (-10) drops to 10/20 (50%) -> MUST trigger OnHpBelow!
        // - enemy_dies (HP 10): poison tick (-10) drops to 0/10 -> MUST trigger ONLY OnUnitDefeated, NOT OnHpBelow!
        BattleEnemySpec eSurvives = BattleRulesTestFixtures.CreateEnemy("enemy_survives", maxHp: 20, atk: 1, def: 0, spd: 5);
        BattleEnemySpec eDies = BattleRulesTestFixtures.CreateEnemy("enemy_dies", maxHp: 10, atk: 1, def: 0, spd: 4);

        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_survives_hp_below",
                EncounterHook.OnHpBelow,
                priority: 10,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_survives", 50)],
                actions: [new ShowBannerTextActionSpec("banner.survives_low")]),
            new EncounterDirectorRuleSpec(
                "r_dies_hp_below_must_not_fire",
                EncounterHook.OnHpBelow,
                priority: 10,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_dies", 50)],
                actions: [new ShowBannerTextActionSpec("banner.dies_low_bad")]),
            new EncounterDirectorRuleSpec(
                "r_dies_defeated",
                EncounterHook.OnUnitDefeated,
                priority: 10,
                once: true,
                conditions: [new TargetEnemyDefeatedConditionSpec("enemy_dies")],
                actions: [new ShowBannerTextActionSpec("banner.dies_defeated")]),
        ];

        var enc = new BattleEncounterSpec(
            "enc_periodic_hooks", "n", "d", true, 1, "res://b.tres", null, null, null,
            [
                new EncounterWaveSpec(0,
                [
                    new EncounterEnemyPlacementSpec(0, eSurvives, eSurvives.Level, eSurvives.DefaultAiPolicy),
                    new EncounterEnemyPlacementSpec(1, eDies, eDies.Level, eDies.DefaultAiPolicy),
                ]),
            ],
            rules);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 404UL),
            new BattleSessionOptions { GasCatalog = gasCatalog, FormulaOptions = DeterministicFormulaOptions });

        // Round 1: Poison enemy_survives (period=1, execOnApp=false -> ticks -10 at round end: 20 -> 10 <= 50%)
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_1", "ability_poison_strike", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(10, session.GetUnit("enemy_w0_s0").CurrentHp);
        Assert.Contains("r_survives_hp_below", session.ConsumedDirectorOnceRuleIds);

        // Wait until poison_strike cooldown expires (CD=3, ticked 1 at R1 end -> 2 more steps at R2 & R3),
        // or use an OnBattleStart poison on enemy_dies in a second session to verify lethal periodic cleanly!
        var lethalEnc = new BattleEncounterSpec(
            "enc_periodic_lethal", "n", "d", true, 1, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, eDies, eDies.Level, eDies.DefaultAiPolicy)])],
            [
                new EncounterDirectorRuleSpec(
                    "r_apply_poison_start",
                    EncounterHook.OnBattleStart,
                    priority: 20,
                    once: true,
                    conditions: [],
                    actions: [new ApplyEffectActionSpec(EncounterTargetScope.AllEnemies, "effect_poison_dot")]),
                rules[1],
                rules[2],
            ]);

        var lethalSession = new BattleSession(
            new RpgBattleSetup([hero], [], lethalEnc, 405UL),
            new BattleSessionOptions { GasCatalog = gasCatalog, FormulaOptions = DeterministicFormulaOptions });

        Assert.True(lethalSession.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, lethalSession.CommitRoundPlanning());
        lethalSession.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Victory, lethalSession.Outcome);
        Assert.Contains("r_dies_defeated", lethalSession.ConsumedDirectorOnceRuleIds);
        Assert.DoesNotContain("r_dies_hp_below_must_not_fire", lethalSession.ConsumedDirectorOnceRuleIds);
    }

    [Fact]
    public void QueueAbility_RespectsPerRoundTotalSlotCap()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 500, maxHp: 500, atk: 50, def: 10, spd: 30);
        var bossPolicy = new AiPolicySpec("ai_basic", "ai.basic", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        var boss = new BattleEnemySpec(
            "enemy_boss", "enemy.boss", EnemyRank.Boss, 5, BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 200, maxMp: 200, atk: 10, def: 0, spd: 5, expReward: 100, goldReward: 50,
            abilityIds: ["ability_heal_pulse"], lootPool: null, hitCueId: null,
            spriteResPath: "res://e.tres", portraitResPath: "res://p.tres", defaultAiPolicy: bossPolicy);

        // MaxSlotsPerRound = 3 (2 initial slots: hero + boss -> only 1 extra slot fits; 2nd QueueAbility hits PerRoundTotalSlots!)
        var enc = new BattleEncounterSpec(
            "enc_slot_cap", "n", "d", true, 5, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, boss, boss.Level, bossPolicy)])],
            [
                new EncounterDirectorRuleSpec(
                    "r_queue_two",
                    EncounterHook.OnHpBelow,
                    priority: 10,
                    once: true,
                    conditions: [new HpRatioBelowConditionSpec("enemy_boss", 80)],
                    actions:
                    [
                        new QueueAbilityActionSpec("enemy_boss", "ability_heal_pulse", EncounterTargetScope.Self),
                        new QueueAbilityActionSpec("enemy_boss", "ability_heal_pulse", EncounterTargetScope.Self),
                    ]),
            ]);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 606UL),
            new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                MaxSlotsPerRound = 3,
                MaxExtraActionsPerActorPerRound = 4,
                FormulaOptions = DeterministicFormulaOptions,
            });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.StepNextAction();

        Assert.Single(session.LogicEvents.OfType<ExtraActionScheduledEvent>());
        Assert.Contains(
            session.LogicEvents.OfType<ActionCapReachedEvent>(),
            static e => e.CapKind == "PerRoundTotalSlots" && e.Limit == 3);
    }
}
