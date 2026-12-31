using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.AI;

public sealed class BattleAiRuntimeIntegrationTests
{
    [Fact]
    public void EnemyAi_ReactsJustInTimeToMidRoundHealAndSwitchesTarget()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroA = BattleRulesTestFixtures.CreatePartyMember(db, "hero_a", slot: 0, hp: 30, maxHp: 100, spd: 5);
        BattlePartyMemberSetup heroB = BattleRulesTestFixtures.CreatePartyMember(db, "hero_b", slot: 1, hp: 50, maxHp: 100, spd: 5);
        BattlePartyMemberSetup heroHealer = BattleRulesTestFixtures.CreatePartyMember(db, "hero_healer", slot: 2, hp: 100, maxHp: 100, spd: 40);

        var lowestHpPolicy = new AiPolicySpec("ai_low", "ai.low", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        BattleEnemySpec enemy = new(
            "enemy_raider",
            "enemy.raider",
            EnemyRank.Normal,
            2,
            BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 200,
            maxMp: 20,
            atk: 18,
            def: 8,
            spd: 15,
            expReward: 20,
            goldReward: 10,
            abilityIds: null,
            lootPool: null,
            hitCueId: null,
            spriteResPath: "res://e.tres",
            portraitResPath: "res://p.tres",
            defaultAiPolicy: lowestHpPolicy);

        var encounter = new BattleEncounterSpec(
            "enc_jit_heal",
            "enc.name",
            "enc.desc",
            canEscape: true,
            recommendedLevel: 2,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, 2, lowestHpPolicy)])]);

        var setup = new RpgBattleSetup(
            [heroA, heroB, heroHealer],
            [new BattleItemStockEntry("item_herb", 1, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            encounter,
            battleSeed: 301UL);

        var session = new BattleSession(setup, new BattleSessionOptions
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

        // At round start, hero_a has the lowest HP (30 < 50 < 100).
        // hero_healer acts before enemy (SPD 40 > 15) and heals hero_a (30 -> 70), making hero_b (50) the lowest.
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_a"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_b"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Item("hero_healer", "item_herb", "hero_a"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        session.ExecuteCurrentRound();

        ActionStartedEvent enemyAction = session.LogicEvents
            .OfType<ActionStartedEvent>()
            .Single(static e => e.ActorUnitId == "enemy_w0_s0");
        Assert.Equal(["hero_b"], enemyAction.Command.TargetUnitIds);
    }

    [Fact]
    public void StunnedEnemy_SkipsBeforeInvokingDecisionProviderAndDoesNotConsumeRandom()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        AbilitySystemDefinition baseDef = gasCatalog.CreateAbilitySystemDefinition(BattleAttributeIds.CombatDefaultAttributeSetId);
        var stunAbility = new AbilityDefinition("ability_stun_hit", targetEffects: ["effect_stun_debuff"]);
        var customRegistry = new GasDefinitionRegistry(
            baseDef.Registry.Effects,
            baseDef.Registry.Abilities.Concat([stunAbility]));
        var customDef = new AbilitySystemDefinition(baseDef.Attributes, registry: customRegistry);

        var heroGas = new AbilitySystem("hero_stunner", customDef);
        using (heroGas.BeginBatch())
        {
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.MaxHp, 120);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Hp, 120);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Spd, 40);
        }

        heroGas.Abilities.GrantAbility("ability_stun_hit", new GrantSource("test", "Innate"));
        var hero = new BattlePartyMemberSetup("hero_stunner", "hero.name", 0, customDef, heroGas.ExportState());

        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(maxHp: 200, spd: 10);
        var setup = new RpgBattleSetup([hero], null, encounter, battleSeed: 404UL);

        int providerCalls = 0;
        var probeProvider = new CountingDecisionProvider((snapshot, actorId, rng) =>
        {
            providerCalls++;
            _ = rng.NextUInt64();
            return BattleCommand.Attack(actorId, "hero_stunner");
        });

        var session = new BattleSession(setup, new BattleSessionOptions
        {
            EnemyAbilitySystemDefinition = customDef,
            EnemyDecisionProvider = probeProvider,
        });

        ulong seedBefore = session.RandomState;
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_stunner", "ability_stun_hit", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        session.ExecuteCurrentRound();

        Assert.Equal(0, providerCalls);
        Assert.Equal(seedBefore, session.RandomState);
        ActionSkippedEvent skipped = Assert.Single(session.LogicEvents.OfType<ActionSkippedEvent>(), static e => e.ActorUnitId == "enemy_w0_s0");
        Assert.Equal(BattleTagIds.StateStatusStun, skipped.Reason);
    }

    [Fact]
    public void SwitchUnitAiPolicy_TakesEffectImmediatelyWithoutMutatingFrozenSetup()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(db, "hero_tank", slot: 0, hp: 500, maxHp: 500, atk: 5, def: 15, spd: 5);

        AiPolicySpec initialPolicy = encounterCatalog.AiPolicies["ai_basic_raider"];
        BattleEnemySpec enemy = new(
            "enemy_adapt",
            "enemy.adapt",
            EnemyRank.Elite,
            3,
            BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 300,
            maxMp: 100,
            atk: 15,
            def: 10,
            spd: 25,
            expReward: 50,
            goldReward: 20,
            abilityIds: ["ability_firebolt", "ability_poison_strike"],
            lootPool: null,
            hitCueId: null,
            spriteResPath: "res://e.tres",
            portraitResPath: "res://p.tres",
            defaultAiPolicy: initialPolicy,
            mag: 25);

        var encounter = new BattleEncounterSpec(
            "enc_switch_ai",
            "enc.name",
            "enc.desc",
            canEscape: true,
            recommendedLevel: 3,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, 3, initialPolicy)])]);

        var setup = new RpgBattleSetup([hero], null, encounter, battleSeed: 505UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
        });

        // Round 1 under ai_basic_raider (BasicAttackOnly) -> basic attack.
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_tank"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        ActionStartedEvent r1Action = session.LogicEvents
            .OfType<ActionStartedEvent>()
            .Single(static e => e.RoundNumber == 1 && e.ActorUnitId == "enemy_w0_s0");
        Assert.Equal(BattleCommandKind.Attack, r1Action.Command.Kind);

        // Runtime switch to ai_priority_tactician (PriorityRule) must NOT mutate frozen RpgBattleSetup.
        session.SwitchUnitAiPolicy("enemy_w0_s0", "ai_priority_tactician");

        Assert.Equal("ai_priority_tactician", session.GetUnit("enemy_w0_s0").ActiveAiPolicyId);
        Assert.Equal("ai_basic_raider", setup.Encounter!.Waves[0].Enemies[0].EffectiveAiPolicy.PolicyId);
        Assert.Equal("ai_basic_raider", setup.Encounter.Waves[0].Enemies[0].Enemy.DefaultAiPolicy.PolicyId);

        // Invalid unit or unknown policy fails cleanly.
        Assert.False(session.TrySwitchUnitAiPolicy("missing_unit", "ai_priority_tactician"));
        Assert.False(session.TrySwitchUnitAiPolicy("enemy_w0_s0", "nonexistent_policy"));
        Assert.Throws<KeyNotFoundException>(() => session.SwitchUnitAiPolicy("enemy_w0_s0", "nonexistent_policy"));
        Assert.Throws<KeyNotFoundException>(() => session.SwitchUnitAiPolicy("missing_unit", "ai_priority_tactician"));

        // Round 2 under ai_priority_tactician -> immediately casts ability (ability_poison_strike on clean target).
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_tank"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        ActionStartedEvent r2Action = session.LogicEvents
            .OfType<ActionStartedEvent>()
            .Single(static e => e.RoundNumber == 2 && e.ActorUnitId == "enemy_w0_s0");
        Assert.Equal(BattleCommandKind.Ability, r2Action.Command.Kind);
        Assert.Equal("ability_poison_strike", r2Action.Command.AbilityId);
    }

    [Fact]
    public void BossScripted_EmergencyHealsWhenLowHp_AndPrioritizesDamageWhenEnraged()
    {
        var bossPolicy = new AiPolicySpec("ai_boss", "ai.boss", AiArchetype.BossScripted, AiTargetPreference.HighestThreat);
        var provider = DeterministicBattleAiProvider.ForFixedPolicy(bossPolicy);

        BattleAbilityCandidateView[] abilities =
        [
            new("ability_firebolt", true, null, 15, 0, BattleAbilityTargetKind.Enemy, BattleAbilityCategory.Damage, 35, [BattleTagIds.AbilityElementFire]),
            new("ability_heal_pulse", true, null, 20, 0, BattleAbilityTargetKind.Self, BattleAbilityCategory.Heal, 40, [BattleTagIds.AbilityElementHeal]),
            new("ability_poison_strike", true, null, 10, 0, BattleAbilityTargetKind.Enemy, BattleAbilityCategory.Debuff, 0, [BattleTagIds.StateStatusPoison]),
        ];

        var heroSnap = new BattleUnitSnapshot(
            "hero_1", BattleTeam.Party, 0, "hero.name", null, 5, null, true,
            100, 100, 50, 50, 25, 20, 10, 15, 10, 0, 0, 0, 0, 0, 0, [], []);

        // Non-enraged boss at 35% HP on Round 1 -> triggers emergency heal override.
        var woundedBossSnap = new BattleUnitSnapshot(
            "boss_1", BattleTeam.Enemy, 0, "boss.name", "enemy_bandit_chief", 5, "ai_boss", true,
            140, 400, 80, 100, 40, 30, 16, 15, 15, 0, 0, 0, 0, 0, 0, [], []);
        var calmView = new BattleSnapshotView(
            "enc_boss", currentRound: 1, currentWaveIndex: 0, totalWaveCount: 1, canEscape: false,
            battlefieldRuleTags: [],
            partyUnits: [new BattleUnitView(heroSnap, [])],
            enemyUnits: [new BattleUnitView(woundedBossSnap, abilities)],
            itemStocks: []);

        BattleCommand calmDecision = provider.DecideCommand(calmView, "boss_1", new BattleRandom(1UL));
        Assert.Equal(BattleCommandKind.Ability, calmDecision.Kind);
        Assert.Equal("ability_heal_pulse", calmDecision.AbilityId);

        // Enraged boss at 35% HP on Round 2 -> prioritizes highest-power damage (ability_firebolt).
        var enragedBossSnap = woundedBossSnap with { ActiveTags = [BattleTagIds.StateBossEnraged] };
        var enragedView = new BattleSnapshotView(
            "enc_boss", currentRound: 2, currentWaveIndex: 0, totalWaveCount: 1, canEscape: false,
            battlefieldRuleTags: [],
            partyUnits: [new BattleUnitView(heroSnap, [])],
            enemyUnits: [new BattleUnitView(enragedBossSnap, abilities)],
            itemStocks: []);

        BattleCommand enragedDecision = provider.DecideCommand(enragedView, "boss_1", new BattleRandom(1UL));
        Assert.Equal(BattleCommandKind.Ability, enragedDecision.Kind);
        Assert.Equal("ability_firebolt", enragedDecision.AbilityId);
        Assert.Equal(["hero_1"], enragedDecision.TargetUnitIds);
    }

    [Fact]
    public void AutoPartyProvider_RespectsLastItemSoftReservation_AndReplaysAutoBattleDeterministicallyAcrossThreads()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = db.ToBattleEncounterSpec("encounter_stronghold_gauntlet");

        // 1) Verify two injured allies with only 1 healing herb never collide during PlanPartyFromProvider.
        BattlePartyMemberSetup injuredA = BattleRulesTestFixtures.CreatePartyMember(db, "hero_a", slot: 0, hp: 30, maxHp: 100, atk: 30, spd: 20);
        BattlePartyMemberSetup injuredB = BattleRulesTestFixtures.CreatePartyMember(db, "hero_b", slot: 1, hp: 35, maxHp: 100, atk: 28, spd: 18);
        BattleEncounterSpec simpleEnc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(maxHp: 200);
        var herbSetup = new RpgBattleSetup(
            [injuredA, injuredB],
            [new BattleItemStockEntry("item_heal_herb", 1, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            simpleEnc,
            battleSeed: 808UL);

        IBattleDecisionProvider healingAutoParty = DeterministicBattleAiProvider.CreateDefaultPartyAutoProvider(allowHealingItemUsage: true);
        var herbSession = new BattleSession(herbSetup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            PartyDecisionProvider = healingAutoParty,
        });

        Assert.Equal(BattlePlanError.None, herbSession.PlanPartyFromProvider());
        Assert.True(herbSession.AreAllAlivePartyMembersPlanned);
        Assert.True(herbSession.TryGetPlannedCommand("hero_a", out BattleCommand? cmdA));
        Assert.True(herbSession.TryGetPlannedCommand("hero_b", out BattleCommand? cmdB));
        Assert.Equal(BattleCommandKind.Item, cmdA!.Kind);
        Assert.NotEqual(BattleCommandKind.Item, cmdB!.Kind);
        Assert.Equal(1, herbSession.GetReservedItemCount("item_heal_herb"));
        Assert.Equal(0, herbSession.GetAvailableItemCount("item_heal_herb"));

        // 2) Full auto-battle on committed two-wave encounter_stronghold_gauntlet must be 100% deterministic
        //    both sequentially and under concurrent multi-threaded execution.
        BattlePartyMemberSetup paladin = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_paladin", slot: 0, hp: 320, maxHp: 320, mp: 100, maxMp: 100, atk: 46, mag: 22, def: 18, spd: 20,
            abilityIds: ["ability_firebolt", "ability_heal_pulse"]);
        BattlePartyMemberSetup rogue = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_rogue", slot: 1, hp: 260, maxHp: 260, mp: 90, maxMp: 90, atk: 42, mag: 26, def: 14, spd: 24,
            abilityIds: ["ability_poison_strike", "ability_firebolt"]);

        var gauntletSetup = new RpgBattleSetup(
            [paladin, rogue],
            [new BattleItemStockEntry("item_heal_herb", 2, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            gauntlet,
            battleSeed: 20260892UL);

        BattleSession RunOnce()
        {
            var s = new BattleSession(gauntletSetup, new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                PartyDecisionProvider = DeterministicBattleAiProvider.CreateDefaultPartyAutoProvider(allowHealingItemUsage: true),
            });
            s.RunAutoBattle();
            return s;
        }

        BattleSession baseline = RunOnce();
        Assert.Equal(BattleSessionPhase.Ended, baseline.Phase);
        Assert.NotEqual(BattleOutcome.None, baseline.Outcome);
        Assert.True(baseline.CurrentRound >= 2);

        const int workerCount = 6;
        var concurrentRuns = new BattleSession[workerCount];
        Parallel.For(0, workerCount, i =>
        {
            concurrentRuns[i] = RunOnce();
        });

        for (int i = 0; i < workerCount; i++)
        {
            BattleSession other = concurrentRuns[i];
            Assert.Equal(baseline.Outcome, other.Outcome);
            Assert.Equal(baseline.CurrentRound, other.CurrentRound);
            Assert.Equal(baseline.CurrentWaveIndex, other.CurrentWaveIndex);
            Assert.Equal(baseline.RandomState, other.RandomState);
            Assert.Equal(baseline.LogicEvents.Count, other.LogicEvents.Count);
            Assert.Equal(baseline.Events.Count, other.Events.Count);
            for (int e = 0; e < baseline.Events.Count; e++)
            {
                Assert.Equal(baseline.Events[e], other.Events[e]);
            }
        }
    }

    private sealed class CountingDecisionProvider(Func<BattleSnapshotView, string, BattleRandom, BattleCommand> selector)
        : IBattleDecisionProvider
    {
        public BattleCommand DecideCommand(BattleSnapshotView snapshot, string actorUnitId, BattleRandom random)
            => selector(snapshot, actorUnitId, random);
    }
}
