using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.TurnScheduling;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Director;

public sealed class StrongholdGauntletEndToEndTests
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
    public void CommittedStrongholdGauntlet_EndToEnd_TriggersAllSixDirectorRules_TransitionsWavesViaRoundEnd_AndSettlesLoot()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

        // Strong deterministic party designed to:
        // - Clear Wave 0 in Round 1 (triggers normal round-end GAS step -> Wave 1 spawns for Round 2)
        // - Trigger firebolt telegraph (OnBeforeAction) & drop Boss <= 50% HP in Round 2/3 (Once phase2: Enraged + Focus + ai_priority_tactician + boss_roar)
        // - Hold through Round 4 end to trigger gauntlet_wave1_round_end_cleanse
        // - Defeat Boss in Round 5 while wave1 bandit is still alive -> ForceBattleOutcome(Victory) + trailing PlayBattleScript outro + deterministic loot!
        BattlePartyMemberSetup vanguard = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_vanguard", slot: 0, hp: 900, maxHp: 900, mp: 200, maxMp: 200,
            atk: 260, mag: 60, def: 40, spd: 40,
            abilityIds: ["ability_firebolt", "ability_heal_pulse"]);
        BattlePartyMemberSetup mage = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_mage", slot: 1, hp: 800, maxHp: 800, mp: 200, maxMp: 200,
            atk: 220, mag: 70, def: 35, spd: 35,
            abilityIds: ["ability_firebolt", "ability_poison_strike"]);

        var setup = new RpgBattleSetup(
            [vanguard, mage],
            [new BattleItemStockEntry("item_healing_herb", 2, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            gauntlet,
            battleSeed: 202608931UL);

        BattleSession RunScriptedGauntlet(BattleEventMode mode)
        {
            var session = new BattleSession(setup, new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                EventMode = mode,
                FormulaOptions = DeterministicFormulaOptions,
            });

            // Opening rule fired at Wave 0 BattleStart
            Assert.Contains("gauntlet_wave0_opening", session.ConsumedDirectorOnceRuleIds);
            Assert.Contains(BattleTagIds.StateBuffFocus, session.GetUnit("enemy_w0_s0").ActiveTags);
            Assert.Contains(BattleTagIds.StateBuffFocus, session.GetUnit("enemy_w0_s1").ActiveTags);

            // Round 1 (Wave 0): defeat both Wave 0 enemies -> non-final wave clear goes through normal round-end GAS 1 step -> spawns Wave 1 for Round 2
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w0_s0"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_mage", "enemy_w0_s1"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            Assert.Equal(BattleSessionPhase.Planning, session.Phase);
            Assert.Equal(2, session.CurrentRound);
            Assert.Equal(1, session.CurrentWaveIndex);
            Assert.Single(session.LogicEvents.OfType<GasSteppedEvent>());
            Assert.Contains("gauntlet_wave1_boss_entry", session.ConsumedDirectorOnceRuleIds);

            // Wave 1 boss is enemy_w1_s1 (enemy_bandit_chief, scaled MaxHP = 450, DEF ~ 19)
            BattleUnitSnapshot bossAtStart = session.GetUnit("enemy_w1_s1");
            Assert.Equal("enemy_bandit_chief", bossAtStart.EnemyId);
            Assert.Equal("ai_boss_chieftain", bossAtStart.ActiveAiPolicyId);

            // Round 2 (Wave 1): vanguard attacks boss (~250 dmg -> drops below 50% HP!), mage casts firebolt on boss -> triggers telegraph & phase 2!
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w1_s1"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_mage", "ability_firebolt", "enemy_w1_s1"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            Assert.Contains("gauntlet_wave1_boss_phase2", session.ConsumedDirectorOnceRuleIds);
            BattleUnitSnapshot bossPhase2 = session.GetUnit("enemy_w1_s1");
            Assert.True(bossPhase2.IsAlive);
            Assert.Contains(BattleTagIds.StateBossEnraged, bossPhase2.ActiveTags);
            Assert.Contains(BattleTagIds.StateBuffFocus, bossPhase2.ActiveTags);
            Assert.Equal("ai_priority_tactician", bossPhase2.ActiveAiPolicyId);

            // Round 3 (Wave 1): defend to verify Once phase2 does NOT re-trigger and advance toward Round 4
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_vanguard"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_mage"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            Assert.Equal(4, session.CurrentRound);
            Assert.Contains(BattleTagIds.StateBossEnraged, session.GetUnit("enemy_w1_s1").ActiveTags);

            // Round 4 (Wave 1): defend -> Round 4 end triggers gauntlet_wave1_round_end_cleanse!
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_vanguard"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_mage"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            Assert.Equal(5, session.CurrentRound);
            BattleUnitSnapshot bossAfterCleanse = session.GetUnit("enemy_w1_s1");
            Assert.DoesNotContain(BattleTagIds.StateBossEnraged, bossAfterCleanse.ActiveTags);
            Assert.DoesNotContain(BattleTagIds.StateBuffFocus, bossAfterCleanse.ActiveTags);
            Assert.Equal("ai_basic_raider", bossAfterCleanse.ActiveAiPolicyId);
            Assert.Equal("ai_basic_raider", session.GetUnit("enemy_w1_s0").ActiveAiPolicyId);

            int gasStepsBeforeFinalKill = session.LogicEvents.OfType<GasSteppedEvent>().Count();

            // Round 5 (Wave 1): vanguard kills boss while enemy_w1_s0 (bandit) is STILL ALIVE!
            // Rule gauntlet_wave1_chief_defeated_victory forces Victory + emits victory_cutscene PlayBattleScript + TerminateEarly!
            Assert.True(session.GetUnit("enemy_w1_s0").IsAlive);
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w1_s1"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_mage"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            Assert.Equal(BattleSessionPhase.Ended, session.Phase);
            Assert.Equal(BattleOutcome.Victory, session.Outcome);
            Assert.Equal(TurnSchedulerState.Terminated, session.SchedulerState);
            Assert.True(session.GetUnit("enemy_w1_s0").IsAlive);
            // Terminated early: NO extra round-end GAS step on the final kill round!
            Assert.Equal(gasStepsBeforeFinalKill, session.LogicEvents.OfType<GasSteppedEvent>().Count());

            return session;
        }

        BattleSession full = RunScriptedGauntlet(BattleEventMode.Full);
        BattleSession logicOnly = RunScriptedGauntlet(BattleEventMode.LogicOnly);

        // All 6 authored director rules of encounter_stronghold_gauntlet fired!
        string[] triggeredIds = full.LogicEvents
            .OfType<DirectorRuleTriggeredEvent>()
            .Select(static e => e.RuleId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.Contains("gauntlet_wave0_opening", triggeredIds);
        Assert.Contains("gauntlet_wave1_boss_entry", triggeredIds);
        Assert.Contains("gauntlet_wave1_boss_phase2", triggeredIds);
        Assert.Contains("gauntlet_before_firebolt_script", triggeredIds);
        Assert.Contains("gauntlet_wave1_round_end_cleanse", triggeredIds);
        Assert.Contains("gauntlet_wave1_chief_defeated_victory", triggeredIds);

        // Once rule gauntlet_wave1_boss_phase2 fired strictly once
        Assert.Single(full.LogicEvents.OfType<DirectorRuleTriggeredEvent>(), static e => e.RuleId == "gauntlet_wave1_boss_phase2");

        // Full mode emitted all 3 battle scripts (opening, wave1_boss, victory_cutscene outro) + BGM + banners + boss roar cue
        Assert.Contains(full.Events, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.stronghold_gauntlet.opening", EntryNode: "wave0_entry" });
        Assert.Contains(full.Events, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.stronghold_gauntlet.wave1_boss", EntryNode: null });
        Assert.Contains(full.Events, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.stronghold_gauntlet.outro", EntryNode: "victory_cutscene" });
        Assert.Contains(full.Events, static e => e is ChangeBgmPresentationEvent { BgmCueId: "cue.bgm.boss_theme" });
        Assert.Contains(full.Events, static e => e is ShowBannerTextPresentationEvent { TextKey: "encounter.banner.boss_firebolt_telegraph" });
        Assert.Contains(full.Events, static e => e is PlayCuePresentationEvent { CueId: "cue.encounter.boss_roar", TargetUnitId: "enemy_w1_s1" });

        // LogicOnly mode emitted zero presentation events while matching LogicEvents, Once rules, RandomState & OutcomeSnapshot 100%!
        Assert.DoesNotContain(logicOnly.Events, static e => e is BattlePresentationEvent);
        Assert.Equal(full.LogicEvents.Count, logicOnly.LogicEvents.Count);
        for (int i = 0; i < full.LogicEvents.Count; i++)
        {
            Assert.Equal(full.LogicEvents[i], logicOnly.LogicEvents[i]);
        }

        Assert.Equal(full.ConsumedDirectorOnceRuleIds, logicOnly.ConsumedDirectorOnceRuleIds);
        Assert.Equal(full.RandomState, logicOnly.RandomState);

        // Verify OutcomeSnapshot rewards (Wave 0 bandit + Wave 0 viper + Wave 1 chief + bonus loot_bandit_chief)
        BattleOutcomeSnapshot snapFull = full.GetOutcomeSnapshot();
        BattleOutcomeSnapshot snapLogic = logicOnly.GetOutcomeSnapshot();
        Assert.Equal(BattleOutcome.Victory, snapFull.Outcome);
        Assert.Equal(5, snapFull.TotalRounds);
        Assert.True(snapFull.ExpReward > 0);
        Assert.True(snapFull.GoldReward > 0);
        Assert.NotEmpty(snapFull.LootDrops);
        Assert.Equal(snapFull.ExpReward, snapLogic.ExpReward);
        Assert.Equal(snapFull.GoldReward, snapLogic.GoldReward);
        Assert.Equal(snapFull.LootDrops, snapLogic.LootDrops);
    }

    [Fact]
    public void CommittedBanditChiefBoss_EndToEnd_ExercisesReinforcement_QueuedAbility_PoisonAura_AndRewardUpgrade()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec bossEncounter = encounterCatalog.GetEncounter("encounter_bandit_chief_boss");

        BattlePartyMemberSetup knight = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_knight", slot: 0, hp: 900, maxHp: 900, mp: 120, maxMp: 120,
            atk: 240, mag: 40, def: 30, spd: 40);
        BattlePartyMemberSetup sage = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_sage", slot: 1, hp: 900, maxHp: 900, mp: 120, maxMp: 120,
            atk: 240, mag: 40, def: 30, spd: 35);

        var setup = new RpgBattleSetup([knight, sage], [], bossEncounter, battleSeed: 202608932UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            FormulaOptions = DeterministicFormulaOptions,
        });

        // Opening rule: boss_opening_focus applied focus to enemy_w0_s1 (Boss)
        Assert.Contains("boss_opening_focus", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains(BattleTagIds.StateBuffFocus, session.GetUnit("enemy_w0_s1").ActiveTags);

        // Round 1: knight kills bandit (slot 0), sage hits boss to <= 50% HP!
        // -> boss_phase2_enrage triggers (Enraged + QueueAbility firebolt on AllAllies via InsertNext + boss_before_action_firebolt_warning)!
        // -> Round 1 end triggers boss_round_end_poison_aura (applies poison to AllAllies)!
        // -> Round 2 start sees AliveEnemyCount == 1 & Round >= 2 -> boss_round_start_reinforcement spawns enemy_venom_viper at slot 2!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_knight", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_sage", "enemy_w0_s1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(2, session.CurrentRound);
        Assert.Contains("boss_phase2_enrage", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains("boss_round_start_reinforcement", session.ConsumedDirectorOnceRuleIds);
        Assert.Contains(session.LogicEvents.OfType<ExtraActionScheduledEvent>(), static e => e.SourceReason == "Director:boss_phase2_enrage");
        Assert.Contains(session.LogicEvents.OfType<DirectorRuleTriggeredEvent>(), static e => e.RuleId == "boss_before_action_firebolt_warning");
        Assert.Contains(session.LogicEvents.OfType<DirectorRuleTriggeredEvent>(), static e => e.RuleId == "boss_round_end_poison_aura");
        Assert.Contains(BattleTagIds.StateStatusPoison, session.GetUnit("hero_knight").ActiveTags);
        Assert.Contains(BattleTagIds.StateStatusPoison, session.GetUnit("hero_sage").ActiveTags);

        ReinforcementSpawnedEvent reinforcement = Assert.Single(session.LogicEvents.OfType<ReinforcementSpawnedEvent>());
        Assert.Equal("enemy_venom_viper", reinforcement.EnemyId);
        Assert.Equal(2, reinforcement.ResolvedFormationSlot);

        // Round 2: kill boss (triggers boss_defeated_reward_upgrade: GrantBonusItem item_bandit_emblem x1 + SwapBonusLootPool loot_bandit_chief)
        // and kill the spawned viper -> Victory!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_knight", "enemy_w0_s1"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_sage", reinforcement.UnitId), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Ended, session.Phase);
        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        Assert.Contains("boss_defeated_reward_upgrade", session.ConsumedDirectorOnceRuleIds);

        // OutcomeSnapshot must contain the guaranteed GrantBonusItem item_bandit_emblem (>= 1) plus deterministic loot!
        BattleOutcomeSnapshot snapshot = session.GetOutcomeSnapshot();
        Assert.Contains(snapshot.LootDrops, static d => d.ItemId == "item_bandit_emblem" && d.Quantity >= 1);
        Assert.True(snapshot.ExpReward > 0);
        Assert.True(snapshot.GoldReward > 0);
    }
}
