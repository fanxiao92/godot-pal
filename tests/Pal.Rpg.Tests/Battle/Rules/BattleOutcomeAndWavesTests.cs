using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.TurnScheduling;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Rules;

public sealed class BattleOutcomeAndWavesTests
{
    [Fact]
    public void NonFinalWaveClear_WhenRoundEndPeriodicKillsParty_EndsInDefeatAndNeverSpawnsNextWave()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        // Hero has 5 HP and active poison (-10 HP/step) — kills Wave 0 enemy, then dies to round-end poison!
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 5, maxHp: 100, atk: 50, def: 10, spd: 30,
            initialEffectIds: ["effect_poison_dot"]);
        BattleEnemySpec w0Enemy = BattleRulesTestFixtures.CreateEnemy("enemy_w0", maxHp: 20, atk: 5, def: 0, spd: 5);
        BattleEnemySpec w1Enemy = BattleRulesTestFixtures.CreateEnemy("enemy_w1", maxHp: 80, atk: 10, def: 0, spd: 10);

        var wave0 = new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, w0Enemy, w0Enemy.Level, w0Enemy.DefaultAiPolicy)]);
        var wave1 = new EncounterWaveSpec(
            1,
            [new EncounterEnemyPlacementSpec(0, w1Enemy, w1Enemy.Level, w1Enemy.DefaultAiPolicy)],
            introBannerTextKey: "banner.wave1_should_not_appear",
            introCueId: "cue.wave1_should_not_appear");

        var enc = new BattleEncounterSpec(
            "enc_wave0_poison_wipe", "n", "d", true, 2, "res://b.tres", null, null, null, [wave0, wave1],
            [
                new EncounterDirectorRuleSpec(
                    "r_wave1_start_should_not_fire",
                    EncounterHook.OnRoundStart,
                    priority: 10,
                    once: true,
                    conditions: [new WaveIndexIsConditionSpec(1)],
                    actions: [new ShowBannerTextActionSpec("banner.wave1_director_should_not_fire")]),
            ]);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 101UL),
            new BattleSessionOptions { GasCatalog = gasCatalog, FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        Assert.Null(session.OutcomeSnapshot);
        Assert.Throws<InvalidOperationException>(() => session.GetOutcomeSnapshot());

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Ended, session.Phase);
        Assert.Equal(BattleOutcome.Defeat, session.Outcome);
        Assert.Equal(0, session.CurrentWaveIndex);

        // Normal round end DID step GAS once for Wave 0 clear, which killed hero_1
        Assert.Single(session.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(0, session.GetUnit("hero_1").CurrentHp);

        // Wave 1 MUST NEVER have spawned!
        Assert.Single(session.LogicEvents.OfType<WaveSpawnedEvent>());
        Assert.DoesNotContain(session.Events, static e => e is ShowBannerTextPresentationEvent { TextKey: "banner.wave1_should_not_appear" });
        Assert.DoesNotContain(session.Events, static e => e is PlayCuePresentationEvent { CueId: "cue.wave1_should_not_appear" });
        Assert.DoesNotContain("r_wave1_start_should_not_fire", session.ConsumedDirectorOnceRuleIds);

        // OutcomeSnapshot reflects Defeat with zero rewards
        BattleOutcomeSnapshot snapshot = session.GetOutcomeSnapshot();
        Assert.Same(snapshot, session.OutcomeSnapshot);
        Assert.Equal(BattleOutcome.Defeat, snapshot.Outcome);
        Assert.Equal(0, snapshot.ExpReward);
        Assert.Equal(0, snapshot.GoldReward);
        Assert.Empty(snapshot.LootDrops);
        Assert.Single(snapshot.PartyMembers);
        Assert.False(snapshot.PartyMembers[0].IsAlive);
        Assert.Equal(0, snapshot.PartyMembers[0].CurrentHp);
    }

    [Fact]
    public void VictoryOutcomeSnapshot_SettlesDeterministicExpGoldSortedLootPools_SwapPool_GrantBonus_GasAndStock()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        var enemyLoot = new LootPoolSpec(
            "loot_enemy_a", "loot.a", rollCount: 2, guaranteedGold: 25,
            [
                new LootDropEntrySpec("item_z_trophy", Weight: 70, MinQuantity: 1, MaxQuantity: 2),
                new LootDropEntrySpec("item_a_herb", Weight: 30, MinQuantity: 1, MaxQuantity: 3),
            ]);
        var initialBonusPool = new LootPoolSpec(
            "loot_bonus_initial", "loot.init", rollCount: 1, guaranteedGold: 10,
            [new LootDropEntrySpec("item_initial_only", Weight: 100, MinQuantity: 1, MaxQuantity: 1)]);
        var swappedBonusPool = new LootPoolSpec(
            "loot_bonus_swapped", "loot.swapped", rollCount: 2, guaranteedGold: 100,
            [
                new LootDropEntrySpec("item_m_relic", Weight: 50, MinQuantity: 1, MaxQuantity: 2),
                new LootDropEntrySpec("item_a_herb", Weight: 50, MinQuantity: 2, MaxQuantity: 2),
            ]);

        var ai = new AiPolicySpec("ai_basic", "ai.basic", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        var enemy = new BattleEnemySpec(
            "enemy_rewarder", "enemy.rewarder", EnemyRank.Boss, 4, BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 40, maxMp: 10, atk: 5, def: 0, spd: 5, expReward: 120, goldReward: 60,
            abilityIds: null, lootPool: enemyLoot, hitCueId: null,
            spriteResPath: "res://e.tres", portraitResPath: "res://p.tres", defaultAiPolicy: ai);

        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_upgrade_rewards",
                EncounterHook.OnUnitDefeated,
                priority: 20,
                once: true,
                conditions: [new TargetEnemyDefeatedConditionSpec("enemy_rewarder")],
                actions:
                [
                    new GrantBonusItemActionSpec("item_b_medal", 2),
                    new GrantBonusItemActionSpec("item_a_herb", 1),
                    new SwapBonusLootPoolActionSpec("loot_bonus_swapped"),
                ]),
        ];

        var enc = new BattleEncounterSpec(
            "enc_rewards", "n", "d", true, 4, "res://b.tres", null, initialBonusPool, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, ai)])],
            rules);

        BattlePartyMemberSetup hero1 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 70, maxHp: 100, mp: 40, maxMp: 50, atk: 50, def: 10, spd: 20);
        BattlePartyMemberSetup hero2 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_2", slot: 1, hp: 90, maxHp: 100, mp: 30, maxMp: 50, atk: 10, def: 10, spd: 30);

        var setup = new RpgBattleSetup(
            [hero1, hero2],
            [new BattleItemStockEntry("item_healing_herb", 3, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            enc,
            battleSeed: 20260893UL);

        BattleSession RunBattle(BattleEventMode mode)
        {
            var s = new BattleSession(setup, new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                EventMode = mode,
                LootPools = new Dictionary<string, LootPoolSpec>(StringComparer.Ordinal)
                {
                    [swappedBonusPool.LootPoolId] = swappedBonusPool,
                },
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

            // hero_2 (SPD 30) uses 1 healing herb on hero_1, then hero_1 (SPD 20) kills enemy_rewarder
            Assert.True(s.TryPlanPartyCommand(BattleCommand.Item("hero_2", "item_healing_herb", "hero_1"), out _));
            Assert.True(s.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
            Assert.Equal(BattlePlanError.None, s.CommitRoundPlanning());
            s.ExecuteCurrentRound();
            return s;
        }

        BattleSession full = RunBattle(BattleEventMode.Full);
        BattleSession logicOnly = RunBattle(BattleEventMode.LogicOnly);

        BattleOutcomeSnapshot snapFull = full.GetOutcomeSnapshot();
        BattleOutcomeSnapshot snapLogic = logicOnly.GetOutcomeSnapshot();

        Assert.Same(snapFull, full.OutcomeSnapshot);
        Assert.Equal(BattleOutcome.Victory, snapFull.Outcome);
        Assert.Equal("enc_rewards", snapFull.EncounterId);
        Assert.Equal(1, snapFull.TotalRounds);
        Assert.Equal(0, snapFull.FinalWaveIndex);
        Assert.Equal(full.RandomState, snapFull.FinalRandomState);

        // Exp = 120; Gold = 60 (enemy) + 25 (enemyLoot guaranteed) + 100 (swappedBonusPool guaranteed) = 185
        Assert.Equal(120, snapFull.ExpReward);
        Assert.Equal(185, snapFull.GoldReward);

        // Initial bonus pool was swapped out, so item_initial_only MUST NOT appear
        Assert.DoesNotContain(snapFull.LootDrops, static d => d.ItemId == "item_initial_only");

        // GrantBonusItem grants MUST be present (merged cleanly with pool drops)
        Assert.Contains(snapFull.LootDrops, static d => d.ItemId == "item_b_medal" && d.Quantity == 2);
        Assert.Contains(snapFull.LootDrops, static d => d.ItemId == "item_a_herb" && d.Quantity >= 1);

        // LootDrops MUST be strictly sorted by ItemId ordinal ascending with no duplicate ItemIds
        string[] dropIds = snapFull.LootDrops.Select(static d => d.ItemId).ToArray();
        string[] sortedDropIds = dropIds.OrderBy(static id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(sortedDropIds, dropIds);
        Assert.Equal(dropIds.Length, dropIds.Distinct(StringComparer.Ordinal).Count());

        // Remaining item stock reflects 1 herb consumed, 0 reserved
        BattleItemStockState herbStock = Assert.Single(snapFull.RemainingItemStock);
        Assert.Equal("item_healing_herb", herbStock.ItemId);
        Assert.Equal(2, herbStock.RemainingCount);
        Assert.Equal(0, herbStock.ReservedCount);
        Assert.Equal(2, herbStock.AvailableCount);

        // Exported party GAS snapshots are restorable and reflect post-heal HP (70 + 40 = 100 clamped)
        Assert.Equal(2, snapFull.PartyMembers.Count);
        Assert.True(snapFull.TryGetPartyMemberGasState("hero_1", out GasRuntimeStateSnapshot? hero1Gas));
        Assert.NotNull(hero1Gas);
        var restoredHero1 = new AbilitySystem("hero_1", hero1.AbilitySystemDefinition!);
        Assert.True(restoredHero1.RestoreState(hero1Gas!).IsSuccess);
        Assert.Equal(100, BattleFormulas.ReadIntAttribute(restoredHero1, BattleAttributeIds.Hp, 0));

        // 100% deterministic equality between Full and LogicOnly
        Assert.Equal(snapFull.ExpReward, snapLogic.ExpReward);
        Assert.Equal(snapFull.GoldReward, snapLogic.GoldReward);
        Assert.Equal(snapFull.FinalRandomState, snapLogic.FinalRandomState);
        Assert.Equal(snapFull.LootDrops, snapLogic.LootDrops);
        Assert.Equal(snapFull.RemainingItemStock, snapLogic.RemainingItemStock);
    }

    [Fact]
    public void NonVictoryOutcomes_EscapeAndRoundLimit_ProduceOutcomeSnapshotWithZeroRewards()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 200, maxHp: 200, atk: 10, def: 10, spd: 30, flee: 100);
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_tank", maxHp: 500, atk: 1, def: 20, spd: 5, flee: 0);

        BattleEncounterSpec enc = new(
            "enc_non_win", "n", "d", canEscape: true, recommendedLevel: 1, "res://b.tres", null, null, null,
            [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)])]);

        // 1) Escaped (terminates early, no GAS step, zero rewards)
        var escapeSession = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 7UL),
            new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                FormulaOptions = new BattleFormulaOptions
                {
                    BaseEscapeChanceBps = 10_000,
                    MinEscapeChanceBps = 10_000,
                    MaxEscapeChanceBps = 10_000,
                },
            });
        Assert.True(escapeSession.TryPlanPartyCommand(BattleCommand.Escape("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, escapeSession.CommitRoundPlanning());
        escapeSession.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Escaped, escapeSession.Outcome);
        Assert.Equal(TurnSchedulerState.Terminated, escapeSession.SchedulerState);
        Assert.Empty(escapeSession.LogicEvents.OfType<GasSteppedEvent>());
        BattleOutcomeSnapshot escapeSnap = escapeSession.GetOutcomeSnapshot();
        Assert.Equal(BattleOutcome.Escaped, escapeSnap.Outcome);
        Assert.Equal(0, escapeSnap.ExpReward);
        Assert.Equal(0, escapeSnap.GoldReward);
        Assert.Empty(escapeSnap.LootDrops);

        // 2) RoundLimitReached (MaxRounds = 1, still settles OutcomeSnapshot cleanly)
        var timeoutSession = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 8UL),
            new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                MaxRounds = 1,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });
        Assert.True(timeoutSession.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, timeoutSession.CommitRoundPlanning());
        timeoutSession.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Ended, timeoutSession.Phase);
        Assert.Equal(BattleOutcome.RoundLimitReached, timeoutSession.Outcome);
        BattleOutcomeSnapshot timeoutSnap = timeoutSession.GetOutcomeSnapshot();
        Assert.Equal(BattleOutcome.RoundLimitReached, timeoutSnap.Outcome);
        Assert.Equal(1, timeoutSnap.TotalRounds);
        Assert.Equal(0, timeoutSnap.ExpReward);
        Assert.Equal(0, timeoutSnap.GoldReward);
        Assert.Empty(timeoutSnap.LootDrops);
    }

    [Fact]
    public void Director_ClearingNonFinalWaveOnBattleStartOrRoundStart_AdvancesImmediatelyToNextWaveBeforePlanning()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec baseCatalog = db.ToGasSpec();
        AttributeSetDefinition combatAttrs = baseCatalog.GetAttributeSet(BattleAttributeIds.CombatDefaultAttributeSetId);

        var wipeEffect = new EffectDefinition(
            effectId: "effect_test_wipe_wave",
            durationType: EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange(BattleAttributeIds.Hp, EffectMagnitude.Constant(-999))]);
        var customDef = new AbilitySystemDefinition(combatAttrs, registry: new GasDefinitionRegistry(effects: [wipeEffect]));

        var heroGas = new AbilitySystem("hero_1", customDef);
        using (heroGas.BeginBatch())
        {
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.MaxHp, 200);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Hp, 200);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.MaxMp, 50);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Mp, 50);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Atk, 30);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Mag, 10);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Def, 10);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Spd, 20);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Flee, 10);
        }

        var hero = new BattlePartyMemberSetup("hero_1", "hero.name", 0, customDef, heroGas.ExportState());
        BattleEnemySpec w0Enemy = BattleRulesTestFixtures.CreateEnemy("e_w0", maxHp: 50, atk: 5, def: 0, spd: 10);
        BattleEnemySpec w1Enemy = BattleRulesTestFixtures.CreateEnemy("e_w1", maxHp: 80, atk: 5, def: 0, spd: 10);
        var wave0 = new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, w0Enemy, w0Enemy.Level, w0Enemy.DefaultAiPolicy)]);
        var wave1 = new EncounterWaveSpec(1, [new EncounterEnemyPlacementSpec(0, w1Enemy, w1Enemy.Level, w1Enemy.DefaultAiPolicy)]);

        // Case A: OnBattleStart clears Wave 0 -> session must advance to Wave 1 before entering Planning!
        var encBattleStart = new BattleEncounterSpec(
            "enc_clear_w0_start", "enc.n", "enc.d", true, 1, "res://bg.tres", null, null, null,
            waves: [wave0, wave1],
            directorRules:
            [
                new EncounterDirectorRuleSpec(
                    "r_wipe_w0_battle_start",
                    EncounterHook.OnBattleStart,
                    priority: 10,
                    once: true,
                    conditions: [],
                    actions: [new ApplyEffectActionSpec(EncounterTargetScope.AllEnemies, "effect_test_wipe_wave")]),
            ]);

        var sessionA = new BattleSession(
            new RpgBattleSetup([hero], [], encBattleStart, 4101UL),
            new BattleSessionOptions
            {
                EnemyAbilitySystemDefinition = customDef,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.Equal(BattleSessionPhase.Planning, sessionA.Phase);
        Assert.Equal(1, sessionA.CurrentWaveIndex);
        Assert.Equal(2, sessionA.CurrentRound);
        Assert.True(sessionA.GetUnit("enemy_w1_s0").IsAlive);
        Assert.Single(sessionA.LogicEvents.OfType<GasSteppedEvent>());

        // Case B: OnRoundStart clears Wave 0 -> session must advance to Wave 1 before entering Planning!
        var encRoundStart = new BattleEncounterSpec(
            "enc_clear_w0_round_start", "enc.n", "enc.d", true, 1, "res://bg.tres", null, null, null,
            waves: [wave0, wave1],
            directorRules:
            [
                new EncounterDirectorRuleSpec(
                    "r_wipe_w0_round_start",
                    EncounterHook.OnRoundStart,
                    priority: 10,
                    once: true,
                    conditions: [new RoundAtLeastConditionSpec(1)],
                    actions: [new ApplyEffectActionSpec(EncounterTargetScope.AllEnemies, "effect_test_wipe_wave")]),
            ]);

        var sessionB = new BattleSession(
            new RpgBattleSetup([hero], [], encRoundStart, 4102UL),
            new BattleSessionOptions
            {
                EnemyAbilitySystemDefinition = customDef,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.Equal(BattleSessionPhase.Planning, sessionB.Phase);
        Assert.Equal(1, sessionB.CurrentWaveIndex);
        Assert.Equal(2, sessionB.CurrentRound);
        Assert.True(sessionB.GetUnit("enemy_w1_s0").IsAlive);
        Assert.Single(sessionB.LogicEvents.OfType<GasSteppedEvent>());
    }
}
