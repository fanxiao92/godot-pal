using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.TurnScheduling;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Rules;

public sealed class BattleSessionMultiActionAndInvariantsTests
{
    [Fact]
    public void DoubleStrike_ExecutesExactlyTwoAttacksInOneRound_WithoutSelfChainingOrMidRoundGasStep()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        // Hero carries State.Buff.DoubleStrike AND a 3-step Poison DoT (10 dmg per GAS step)
        BattlePartyMemberSetup striker = BattleRulesTestFixtures.CreatePartyMember(
            db,
            "hero_striker",
            slot: 0,
            hp: 100,
            maxHp: 100,
            atk: 20,
            def: 10,
            spd: 30,
            initialTags: [BattleTagIds.StateBuffDoubleStrike],
            initialEffectIds: ["effect_poison_dot"]);
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 300, atk: 5, def: 0, spd: 10);

        var session = new BattleSession(
            new RpgBattleSetup([striker], [], enc, 2001UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_striker", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        // Step 1: Primary attack -> schedules 1 follow-up via InsertNext; GAS NOT stepped!
        BattleActionStepResult step1 = session.StepNextAction();
        Assert.False(step1.RoundEnded);
        Assert.Equal(BattleSessionPhase.Executing, step1.Phase);
        Assert.Equal(280, session.GetUnit("enemy_w0_s0").CurrentHp);
        Assert.Empty(session.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(100, session.GetUnit("hero_striker").CurrentHp);

        // Step 2: Follow-up attack (CanTriggerCombo == false) -> no third strike; GAS still NOT stepped!
        BattleActionStepResult step2 = session.StepNextAction();
        Assert.False(step2.RoundEnded);
        Assert.Equal(260, session.GetUnit("enemy_w0_s0").CurrentHp);
        Assert.Empty(session.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(100, session.GetUnit("hero_striker").CurrentHp);
        Assert.Single(session.LogicEvents.OfType<ExtraActionScheduledEvent>());

        // Step 3: Enemy acts, then normal round end steps GAS strictly once!
        BattleActionStepResult step3 = session.StepNextAction();
        Assert.True(step3.RoundEnded);
        Assert.Equal(2, session.CurrentRound);

        GasSteppedEvent gasStep = Assert.Single(session.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(1, gasStep.StepsAdvanced);
        Assert.Equal(1, gasStep.TotalPeriodicExecutions);
        // Poison ticked exactly once at round end (remaining steps went 3 -> 2, NOT 3 -> 1)
        var poisonEffect = Assert.Single(session.GetUnit("hero_striker").ActiveEffects, e => e.EffectId == "effect_poison_dot");
        Assert.Equal(2, poisonEffect.RemainingSteps);
    }

    [Fact]
    public void DualHardCaps_RejectExcessiveInsertionsAndEmitDeterministicCapReachedEvents()
    {
        Assert.Equal(64, BattleSessionOptions.DefaultMaxSlotsPerRound);
        Assert.Equal(4, BattleSessionOptions.DefaultMaxExtraActionsPerActorPerRound);

        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup striker = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_striker", slot: 0, atk: 20, spd: 30,
            initialTags: [BattleTagIds.StateBuffDoubleStrike]);
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(maxHp: 300, atk: 5, def: 0, spd: 10);

        // Cap 1: Per-round total slot cap reached (2 initial slots + MaxSlotsPerRound = 2 -> follow-up rejected)
        var slotCapSession = new BattleSession(
            new RpgBattleSetup([striker], [], enc, 2002UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                MaxSlotsPerRound = 2,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(slotCapSession.TryPlanPartyCommand(BattleCommand.Attack("hero_striker", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, slotCapSession.CommitRoundPlanning());
        slotCapSession.ExecuteCurrentRound();

        ActionCapReachedEvent slotCapEvent = Assert.Single(slotCapSession.LogicEvents.OfType<ActionCapReachedEvent>());
        Assert.Equal("hero_striker", slotCapEvent.ActorUnitId);
        Assert.Equal("PerRoundTotalSlots", slotCapEvent.CapKind);
        Assert.Equal(2, slotCapEvent.Limit);
        Assert.Empty(slotCapSession.LogicEvents.OfType<ExtraActionScheduledEvent>());

        // Cap 2: Per-actor extra-action cap reached (MaxExtraActionsPerActorPerRound = 0 -> follow-up rejected)
        var actorCapSession = new BattleSession(
            new RpgBattleSetup([striker], [], enc, 2003UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                MaxExtraActionsPerActorPerRound = 0,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(actorCapSession.TryPlanPartyCommand(BattleCommand.Attack("hero_striker", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, actorCapSession.CommitRoundPlanning());
        actorCapSession.ExecuteCurrentRound();

        ActionCapReachedEvent actorCapEvent = Assert.Single(actorCapSession.LogicEvents.OfType<ActionCapReachedEvent>());
        Assert.Equal("hero_striker", actorCapEvent.ActorUnitId);
        Assert.Equal("PerActorExtraActions", actorCapEvent.CapKind);
        Assert.Equal(0, actorCapEvent.Limit);
        Assert.Empty(actorCapSession.LogicEvents.OfType<ExtraActionScheduledEvent>());

        // Cap 3: Default 64-slot cap verified directly (60 party + 4 enemies = 64 initial slots -> 65th rejected)
        var party60 = new BattlePartyMemberSetup[60];
        for (int i = 0; i < 60; i++)
        {
            party60[i] = BattleRulesTestFixtures.CreatePartyMember(
                db,
                $"hero_{i:D2}",
                slot: i,
                atk: 10,
                spd: 30,
                initialTags: i == 0 ? [BattleTagIds.StateBuffDoubleStrike] : null);
        }

        BattleEnemySpec dummyEnemy = BattleRulesTestFixtures.CreateEnemy("enemy_tank", maxHp: 5000, atk: 1, def: 0, spd: 5);
        var wave4 = new EncounterWaveSpec(
            0,
            [
                new EncounterEnemyPlacementSpec(0, dummyEnemy, dummyEnemy.Level, dummyEnemy.DefaultAiPolicy),
                new EncounterEnemyPlacementSpec(1, dummyEnemy, dummyEnemy.Level, dummyEnemy.DefaultAiPolicy),
                new EncounterEnemyPlacementSpec(2, dummyEnemy, dummyEnemy.Level, dummyEnemy.DefaultAiPolicy),
                new EncounterEnemyPlacementSpec(3, dummyEnemy, dummyEnemy.Level, dummyEnemy.DefaultAiPolicy),
            ]);
        var enc64 = new BattleEncounterSpec(
            "enc_64", "enc.64", "enc.64.desc", true, 2, "res://bg.tres", null, null, null, [wave4], null);

        var defaultCapSession = new BattleSession(
            new RpgBattleSetup(party60, [], enc64, 2004UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        for (int i = 0; i < 60; i++)
        {
            BattleCommand cmd = i == 0
                ? BattleCommand.Attack("hero_00", "enemy_w0_s0")
                : BattleCommand.Defend($"hero_{i:D2}");
            Assert.True(defaultCapSession.TryPlanPartyCommand(cmd, out _));
        }

        Assert.Equal(BattlePlanError.None, defaultCapSession.CommitRoundPlanning());
        defaultCapSession.StepNextAction(); // hero_00 attacks with DoubleStrike at 64/64 slots

        ActionCapReachedEvent defaultCapEvent = Assert.Single(defaultCapSession.LogicEvents.OfType<ActionCapReachedEvent>());
        Assert.Equal("PerRoundTotalSlots", defaultCapEvent.CapKind);
        Assert.Equal(64, defaultCapEvent.Limit);
    }

    [Fact]
    public void DualTrackEventMode_LogicOnlySkipsPresentationEvents_AndMatchesFullLogicEventsExactly()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 100, maxHp: 100, mp: 50, maxMp: 50, atk: 20, mag: 15, spd: 25,
            abilityIds: ["ability_firebolt"]);
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(maxHp: 200, atk: 12, spd: 10);
        var setup = new RpgBattleSetup([hero], [], enc, 2005UL);

        var fullSession = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = db.ToGasSpec(),
            EventMode = BattleEventMode.Full,
        });
        var logicOnlySession = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = db.ToGasSpec(),
            EventMode = BattleEventMode.LogicOnly,
        });

        Assert.True(fullSession.TryPlanPartyCommand(BattleCommand.Ability("hero_1", "ability_firebolt", "enemy_w0_s0"), out _));
        Assert.True(logicOnlySession.TryPlanPartyCommand(BattleCommand.Ability("hero_1", "ability_firebolt", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, fullSession.CommitRoundPlanning());
        Assert.Equal(BattlePlanError.None, logicOnlySession.CommitRoundPlanning());

        fullSession.ExecuteCurrentRound();
        logicOnlySession.ExecuteCurrentRound();

        Assert.Contains(fullSession.Events, e => e.Track == BattleEventTrack.Presentation);
        Assert.DoesNotContain(logicOnlySession.Events, e => e.Track == BattleEventTrack.Presentation);
        Assert.Equal(logicOnlySession.LogicEvents.Count, logicOnlySession.Events.Count);

        // Authoritative logic event stream & PRNG state must be 100% identical across modes
        Assert.Equal(fullSession.RandomState, logicOnlySession.RandomState);
        Assert.Equal(fullSession.LogicEvents.Count, logicOnlySession.LogicEvents.Count);
        for (int i = 0; i < fullSession.LogicEvents.Count; i++)
        {
            Assert.Equal(fullSession.LogicEvents[i], logicOnlySession.LogicEvents[i]);
        }
    }

    [Fact]
    public void MultiWave_NonFinalWaveClearsThroughNormalRoundEnd_AndFinalWaveTerminatesEarly()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup fastHero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fast", slot: 0, hp: 100, maxHp: 100, atk: 50, spd: 30,
            initialEffectIds: ["effect_poison_dot"]);
        BattlePartyMemberSetup slowHero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_slow", slot: 1, hp: 100, maxHp: 100, atk: 50, spd: 10);

        BattleEnemySpec w0Enemy = BattleRulesTestFixtures.CreateEnemy("enemy_w0", maxHp: 20, atk: 5, def: 0, spd: 5);
        BattleEnemySpec w1Enemy = BattleRulesTestFixtures.CreateEnemy("enemy_w1", maxHp: 20, atk: 5, def: 0, spd: 5);

        var wave0 = new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, w0Enemy, w0Enemy.Level, w0Enemy.DefaultAiPolicy)]);
        var wave1 = new EncounterWaveSpec(1, [new EncounterEnemyPlacementSpec(0, w1Enemy, w1Enemy.Level, w1Enemy.DefaultAiPolicy)]);
        var enc = new BattleEncounterSpec(
            "enc_two_waves", "enc.2w", "enc.2w.desc", true, 2, "res://bg.tres", null, null, null, [wave0, wave1], null);

        var session = new BattleSession(
            new RpgBattleSetup([fastHero, slowHero], [], enc, 2006UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        // Round 1 (Wave 0): hero_fast kills wave 0 enemy -> hero_slow's pending slot cancelled, normal round end runs GAS 1 step, Wave 1 spawns for Round 2!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Planning, session.Phase);
        Assert.Equal(2, session.CurrentRound);
        Assert.Equal(1, session.CurrentWaveIndex);
        Assert.True(session.GetUnit("enemy_w1_s0").IsAlive);
        Assert.Single(session.LogicEvents.OfType<GasSteppedEvent>());
        // Poison ticked once at Wave 0 round end: 100 -> 90
        Assert.Equal(90, session.GetUnit("hero_fast").CurrentHp);
        // hero_slow never executed a wasted swing in Round 1
        Assert.DoesNotContain(session.LogicEvents.OfType<ActionStartedEvent>(), e => e.RoundNumber == 1 && e.ActorUnitId == "hero_slow");

        // Round 2 (Final Wave 1): hero_fast kills final enemy -> TerminateEarly, NO second GasSteppedEvent!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w1_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_slow"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Ended, session.Phase);
        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        Assert.Equal(TurnSchedulerState.Terminated, session.SchedulerState);
        // Still only 1 GasSteppedEvent (from Wave 0 round end; final Wave 1 did NOT step GAS!)
        Assert.Single(session.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(90, session.GetUnit("hero_fast").CurrentHp);
    }

    [Fact]
    public void DoubleStrike_LethalBasicAttackClearingBattleOrWave_DoesNotEmitUnexecutedExtraActionScheduledEvent()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_combo", slot: 0, hp: 100, maxHp: 100, atk: 80, spd: 30,
            initialTags: [BattleTagIds.StateBuffDoubleStrike]);
        BattleEncounterSpec singleWeakEnemy = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 30, atk: 5, def: 0, spd: 10);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], singleWeakEnemy, 2099UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_combo", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        Assert.Empty(session.LogicEvents.OfType<ExtraActionScheduledEvent>());
    }

    [Fact]
    public void SessionExposedCollections_AreReadOnlyWrappersNotCastableToMutableContainers()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(db, "hero_1", slot: 0);
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter();

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 2100UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                RecordLogicChecksums = true,
            });

        Assert.False(session.Events is List<BattleEvent>);
        Assert.False(session.LogicEvents is List<BattleLogicEvent>);
        Assert.False(session.LogicChecksums is List<BattleRoundChecksum>);
        Assert.False(session.BattlefieldRuleTags is HashSet<string>);
        Assert.False(session.RegisteredAiPolicies is Dictionary<string, AiPolicySpec>);
    }
}
