using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Director;

public sealed class EncounterDirectorCoreTests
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
    public void Director_EvaluatesPriorityDescendingThenAuthoringOrder_TracksOnceRules_AndMatchesFullVsLogicOnly()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 150, maxHp: 150, atk: 20, def: 10, spd: 20);
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_alpha", maxHp: 200, atk: 10, def: 5, spd: 10);

        EncounterDirectorRuleSpec[] rules =
        [
            new EncounterDirectorRuleSpec(
                "r_low_pri",
                EncounterHook.OnBattleStart,
                priority: 10,
                once: true,
                conditions: [],
                actions: [new ShowBannerTextActionSpec("banner.low")]),
            new EncounterDirectorRuleSpec(
                "r_high_first",
                EncounterHook.OnBattleStart,
                priority: 30,
                once: true,
                conditions: [],
                actions: [new ChangeBgmActionSpec("cue.bgm.boss_theme")]),
            new EncounterDirectorRuleSpec(
                "r_high_second",
                EncounterHook.OnBattleStart,
                priority: 30,
                once: false,
                conditions: [],
                actions: [new PlayBattleScriptActionSpec("script.opening", "entry_1")]),
            new EncounterDirectorRuleSpec(
                "r_round_once",
                EncounterHook.OnRoundStart,
                priority: 20,
                once: true,
                conditions: [new RoundAtLeastConditionSpec(1)],
                actions: [new PlayCueActionSpec("cue.encounter.boss_roar", EncounterTargetScope.AllEnemies)]),
            new EncounterDirectorRuleSpec(
                "r_round_repeat",
                EncounterHook.OnRoundStart,
                priority: 15,
                once: false,
                conditions: [new RoundAtLeastConditionSpec(1)],
                actions: [new ShowBannerTextActionSpec("banner.round_repeat")]),
        ];

        var encounter = new BattleEncounterSpec(
            "enc_priority_once",
            "enc.name",
            "enc.desc",
            canEscape: true,
            recommendedLevel: 2,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)])],
            directorRules: rules);

        var setup = new RpgBattleSetup([hero], [], encounter, battleSeed: 9001UL);

        BattleSession RunTwoRounds(BattleEventMode mode)
        {
            var session = new BattleSession(setup, new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                EventMode = mode,
                FormulaOptions = DeterministicFormulaOptions,
            });

            // Round 1
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            // Round 2
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();
            return session;
        }

        BattleSession full = RunTwoRounds(BattleEventMode.Full);
        BattleSession logicOnly = RunTwoRounds(BattleEventMode.LogicOnly);

        // Verify OnBattleStart priority descending + authoring tie-break: r_high_first -> r_high_second -> r_low_pri
        string[] battleStartRuleOrder = full.LogicEvents
            .OfType<DirectorRuleTriggeredEvent>()
            .Where(static e => e.HookName == nameof(EncounterHook.OnBattleStart))
            .Select(static e => e.RuleId)
            .ToArray();
        Assert.Equal(["r_high_first", "r_high_second", "r_low_pri"], battleStartRuleOrder);

        // Verify OnRoundStart Once rule fires strictly once (Round 1), repeatable fires on Rounds 1, 2, 3 (start of Round 3)
        DirectorRuleTriggeredEvent[] roundOnceTriggers = full.LogicEvents
            .OfType<DirectorRuleTriggeredEvent>()
            .Where(static e => e.RuleId == "r_round_once")
            .ToArray();
        Assert.Single(roundOnceTriggers);
        Assert.Equal(1, roundOnceTriggers[0].RoundNumber);

        DirectorRuleTriggeredEvent[] roundRepeatTriggers = full.LogicEvents
            .OfType<DirectorRuleTriggeredEvent>()
            .Where(static e => e.RuleId == "r_round_repeat")
            .ToArray();
        Assert.Equal(3, roundRepeatTriggers.Length);

        // Verify consumed Once rule IDs are exposed in sorted deterministic order
        Assert.Equal(["r_high_first", "r_low_pri", "r_round_once"], full.ConsumedDirectorOnceRuleIds);
        Assert.Equal(full.ConsumedDirectorOnceRuleIds, logicOnly.ConsumedDirectorOnceRuleIds);

        // Verify all 4 presentation event types were emitted in Full mode
        Assert.Contains(full.Events, static e => e is ChangeBgmPresentationEvent { BgmCueId: "cue.bgm.boss_theme" });
        Assert.Contains(full.Events, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "script.opening", EntryNode: "entry_1" });
        Assert.Contains(full.Events, static e => e is ShowBannerTextPresentationEvent { TextKey: "banner.low" });
        Assert.Contains(full.Events, static e => e is PlayCuePresentationEvent { CueId: "cue.encounter.boss_roar", TargetUnitId: "enemy_w0_s0" });

        // Verify LogicOnly mode emits ZERO presentation events while keeping LogicEvents 100% identical
        Assert.DoesNotContain(logicOnly.Events, static e => e is BattlePresentationEvent);
        Assert.Equal(full.LogicEvents.Count, logicOnly.LogicEvents.Count);
        for (int i = 0; i < full.LogicEvents.Count; i++)
        {
            Assert.Equal(full.LogicEvents[i], logicOnly.LogicEvents[i]);
        }

        Assert.Equal(full.RandomState, logicOnly.RandomState);
    }

    [Fact]
    public void Director_EvaluatesAllSixHooksAndAllSevenConditionsDeterministically()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 300, maxHp: 300, mp: 100, maxMp: 100, atk: 60, mag: 30, def: 20, spd: 30,
            abilityIds: ["ability_firebolt"]);

        var bossPolicy = new AiPolicySpec("ai_basic", "ai.basic", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        var boss = new BattleEnemySpec(
            "enemy_boss", "enemy.boss", EnemyRank.Boss, 5, BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp: 100, maxMp: 40, atk: 10, def: 0, spd: 5, expReward: 100, goldReward: 50,
            abilityIds: ["ability_firebolt"], lootPool: null, hitCueId: null,
            spriteResPath: "res://e.tres", portraitResPath: "res://p.tres", defaultAiPolicy: bossPolicy);
        var minion = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_minion", maxHp: 20, atk: 5, def: 0, spd: 1);

        EncounterDirectorRuleSpec[] rules =
        [
            // Hook 1: OnBattleStart + Condition 7: WaveIndexIs
            new EncounterDirectorRuleSpec(
                "h1_start_wave0",
                EncounterHook.OnBattleStart,
                priority: 10,
                once: true,
                conditions: [new WaveIndexIsConditionSpec(0)],
                actions: [new GrantTagActionSpec(EncounterTargetScope.BossUnit, BattleTagIds.StateBuffFocus)]),

            // Hook 2: OnRoundStart + Condition 1: RoundAtLeast + Condition 4: AliveEnemyCountAtMost
            new EncounterDirectorRuleSpec(
                "h2_round2_lone_boss",
                EncounterHook.OnRoundStart,
                priority: 10,
                once: true,
                conditions:
                [
                    new RoundAtLeastConditionSpec(2),
                    new AliveEnemyCountAtMostConditionSpec(1),
                ],
                actions: [new ShowBannerTextActionSpec("banner.lone_boss")]),

            // Hook 5: OnBeforeAction + Condition 6: ActionUsesAbility
            new EncounterDirectorRuleSpec(
                "h5_before_firebolt",
                EncounterHook.OnBeforeAction,
                priority: 10,
                once: false,
                conditions: [new ActionUsesAbilityConditionSpec("ability_firebolt")],
                actions: [new ShowBannerTextActionSpec("banner.firebolt_cast")]),

            // Hook 4: OnHpBelow + Condition 2: HpRatioBelow
            new EncounterDirectorRuleSpec(
                "h4_boss_half_hp",
                EncounterHook.OnHpBelow,
                priority: 10,
                once: true,
                conditions: [new HpRatioBelowConditionSpec("enemy_boss", 50)],
                actions: [new GrantTagActionSpec(EncounterTargetScope.BossUnit, BattleTagIds.StateBossEnraged)]),

            // Hook 3: OnRoundEnd + Condition 3: UnitHasTag
            new EncounterDirectorRuleSpec(
                "h3_round_end_enraged",
                EncounterHook.OnRoundEnd,
                priority: 10,
                once: true,
                conditions: [new UnitHasTagConditionSpec(EncounterTargetScope.BossUnit, BattleTagIds.StateBossEnraged)],
                actions: [new ShowBannerTextActionSpec("banner.enraged_round_end")]),

            // Hook 6: OnUnitDefeated + Condition 5: TargetEnemyDefeated
            new EncounterDirectorRuleSpec(
                "h6_minion_defeated",
                EncounterHook.OnUnitDefeated,
                priority: 10,
                once: true,
                conditions: [new TargetEnemyDefeatedConditionSpec("enemy_minion")],
                actions: [new ShowBannerTextActionSpec("banner.minion_down")]),
        ];

        var wave0 = new EncounterWaveSpec(0,
        [
            new EncounterEnemyPlacementSpec(0, minion, minion.Level, minion.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(1, boss, boss.Level, boss.DefaultAiPolicy),
        ]);

        var encounter = new BattleEncounterSpec(
            "enc_all_hooks", "n", "d", true, 3, "res://b.tres", null, null, null, [wave0], rules);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], encounter, 42UL),
            new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                FormulaOptions = DeterministicFormulaOptions,
            });

        // After battle start: h1_start_wave0 fired
        Assert.Contains("h1_start_wave0", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains(BattleTagIds.StateBuffFocus, session.GetUnit("enemy_w0_s1").ActiveTags);

        // Round 1: hero casts Firebolt on minion -> h5_before_firebolt + h6_minion_defeated fire.
        // Round 2 start: AliveEnemyCount == 1 & Round >= 2 -> h2_round2_lone_boss fires!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_1", "ability_firebolt", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Contains("h6_minion_defeated", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains("h2_round2_lone_boss", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains(session.LogicEvents, static e => e is DirectorRuleTriggeredEvent { RuleId: "h5_before_firebolt" });

        // Round 2: hero attacks boss (60 dmg -> boss HP 100 -> 40 <= 50%) -> h4_boss_half_hp fires (grants Enraged)
        // Round 2 end: Boss has Enraged tag -> h3_round_end_enraged fires!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Contains("h4_boss_half_hp", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains("h3_round_end_enraged", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains(BattleTagIds.StateBossEnraged, session.GetUnit("enemy_w0_s1").ActiveTags);
    }
}
