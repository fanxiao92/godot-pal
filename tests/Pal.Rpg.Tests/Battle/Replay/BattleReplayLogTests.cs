using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Replay;

public sealed class BattleReplayLogTests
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
    public void CreateReplayLog_ManualAndWaitResumeDecisions_ExcludesAiCommands_AndReplaysEventForEventIdentically()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroFast = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fast", slot: 0, hp: 200, maxHp: 200, mp: 60, maxMp: 60, atk: 120, mag: 20, def: 15, spd: 30);
        BattlePartyMemberSetup heroSlow = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_slow", slot: 1, hp: 200, maxHp: 200, mp: 60, maxMp: 60, atk: 90, mag: 20, def: 15, spd: 15);

        BattleEnemySpec enemyA = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_a", maxHp: 60, atk: 12, def: 5, spd: 20);
        BattleEnemySpec enemyB = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_b", maxHp: 180, atk: 12, def: 5, spd: 10);

        var wave = new EncounterWaveSpec(
            0,
            [
                new EncounterEnemyPlacementSpec(0, enemyA, enemyA.Level, enemyA.DefaultAiPolicy),
                new EncounterEnemyPlacementSpec(1, enemyB, enemyB.Level, enemyB.DefaultAiPolicy),
            ],
            introBannerTextKey: "wave.0.banner",
            introCueId: "cue.wave.0");

        var encounter = new BattleEncounterSpec(
            "enc_replay_wait_resume",
            "enc.replay.name",
            "enc.replay.desc",
            canEscape: true,
            recommendedLevel: 2,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: "cue.bgm.battle",
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: null);

        var setup = new RpgBattleSetup([heroFast, heroSlow], itemStock: null, encounter, battleSeed: 900101UL);

        var sessionOptions = new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            DeadTargetPolicy = DeadTargetPolicy.PauseForExternalDecision,
            EventMode = BattleEventMode.Full,
            FormulaOptions = DeterministicFormulaOptions,
            RecordLogicChecksums = true,
        };

        var original = new BattleSession(setup, sessionOptions);

        // Round 1: Both heroes target enemy_w0_s0; hero_fast kills it -> hero_slow pauses -> external Retarget to enemy_w0_s1!
        Assert.True(original.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s0"), out _));
        Assert.True(original.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, original.CommitRoundPlanning());

        BattleActionStepResult round1Pause = original.ExecuteCurrentRound();
        Assert.True(round1Pause.WaitingForExternalDecision);
        Assert.Equal(BattleSessionPhase.WaitingForExternalDecision, original.Phase);
        Assert.Equal("hero_slow", original.PendingExternalDecision!.ActorUnitId);

        original.SubmitExternalTargetDecision(BattleExternalTargetDecision.Retarget("enemy_w0_s1"));
        original.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Planning, original.Phase);
        Assert.Equal(2, original.CurrentRound);

        // Round 2: finish enemy_w0_s1
        Assert.True(original.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s1"), out _));
        Assert.True(original.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s1"), out _));
        Assert.Equal(BattlePlanError.None, original.CommitRoundPlanning());
        original.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Ended, original.Phase);
        Assert.Equal(BattleOutcome.Victory, original.Outcome);

        BattleReplayLog log = original.CreateReplayLog(ruleProfileId: "test_profile_v1");

        // Minimal authoritative invariants: frozen setup, external party plans only, external Wait/Resume decision only, ZERO AI commands!
        Assert.Same(setup, log.Setup);
        Assert.Equal(DeadTargetPolicy.PauseForExternalDecision, log.RuleConfig.DeadTargetPolicy);
        Assert.Equal("test_profile_v1", log.RuleConfig.RuleProfileId);
        Assert.Equal(2, log.RoundPlans.Count);
        Assert.All(log.RoundPlans, plan =>
        {
            Assert.All(plan.PartyCommands, cmd => Assert.StartsWith("hero_", cmd.ActorUnitId, StringComparison.Ordinal));
            Assert.DoesNotContain(plan.PartyCommands, cmd => cmd.ActorUnitId.StartsWith("enemy_", StringComparison.Ordinal));
        });

        BattleReplayExternalDecisionEntry extDecision = Assert.Single(log.ExternalTargetDecisions);
        Assert.Equal(1, extDecision.RoundNumber);
        Assert.Equal("hero_slow", extDecision.ActorUnitId);
        Assert.Equal(ExternalTargetDecisionKind.Retarget, extDecision.Decision.Kind);
        Assert.Equal(["enemy_w0_s1"], extDecision.Decision.TargetUnitIds);
        Assert.NotEmpty(log.LogicChecksums);

        // Replay through BattleReplayPlayer and assert 100% event-for-event equality!
        var player = new BattleReplayPlayer(log, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
        });

        BattleReplayStepView finalView = player.RunToEnd();

        Assert.Equal(BattleOutcome.Victory, finalView.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
        Assert.Equal(original.Events.Count, player.AllEvents.Count);
        for (int i = 0; i < original.Events.Count; i++)
        {
            Assert.Equal(original.Events[i], player.AllEvents[i]);
        }

        Assert.Equal(original.LogicEvents.Count, player.LogicEvents.Count);
        for (int i = 0; i < original.LogicEvents.Count; i++)
        {
            Assert.Equal(original.LogicEvents[i], player.LogicEvents[i]);
        }
    }

    [Fact]
    public void CreateReplayLog_FullAutoBattle_WritesZeroAiCommands_AndAutoReplayMatchesOriginalEventForEvent()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            encounterId: "enc_full_ai_replay",
            maxHp: 120,
            atk: 14,
            def: 6,
            spd: 12);

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_auto", slot: 0, hp: 180, maxHp: 180, mp: 50, maxMp: 50, atk: 45, mag: 20, def: 12, spd: 18,
            abilityIds: ["ability_firebolt"]);

        var setup = new RpgBattleSetup([hero], itemStock: null, encounter, battleSeed: 424242UL);
        IBattleDecisionProvider partyAi = DeterministicBattleAiProvider.CreateDefaultPartyAutoProvider();

        var original = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            PartyDecisionProvider = partyAi,
            EventMode = BattleEventMode.Full,
            RecordLogicChecksums = true,
        });

        BattleOutcome outcome = original.RunAutoBattle();
        Assert.Equal(BattleOutcome.Victory, outcome);

        BattleReplayLog captured = original.CreateReplayLog(
            partyAutoPolicyId: DeterministicBattleAiOptions.DefaultPartyAutoPolicy.PolicyId);

        // Full-AI battle MUST write zero external commands and zero external target decisions!
        Assert.Empty(captured.RoundPlans);
        Assert.Empty(captured.ExternalTargetDecisions);
        Assert.NotEmpty(captured.LogicChecksums);

        // Also test the #895-style zero-glue BattleReplayLog.CreateAutoBattleLog factory
        BattleReplayLog autoLog = BattleReplayLog.CreateAutoBattleLog(
            setup,
            captured.RuleConfig,
            captured.LogicChecksums);

        var player = new BattleReplayPlayer(autoLog, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            PartyDecisionProvider = partyAi,
        });

        BattleReplayStepView finalView = player.RunToEnd();

        Assert.Equal(BattleOutcome.Victory, finalView.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
        Assert.Equal(original.Events.Count, player.AllEvents.Count);
        for (int i = 0; i < original.Events.Count; i++)
        {
            Assert.Equal(original.Events[i], player.AllEvents[i]);
        }
    }

    [Fact]
    public void CreateReplayLog_MixedManualAndAutoParty_RecordsOnlyExternalHero_AndResolvesPartyAutoPolicyId()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            encounterId: "enc_mixed_party_replay",
            maxHp: 220,
            atk: 12,
            def: 6,
            spd: 10);

        BattlePartyMemberSetup manualHero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_manual", slot: 0, hp: 200, maxHp: 200, mp: 50, maxMp: 50, atk: 55, mag: 20, def: 12, spd: 22);
        BattlePartyMemberSetup autoHero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_auto", slot: 1, hp: 200, maxHp: 200, mp: 50, maxMp: 50, atk: 50, mag: 20, def: 12, spd: 18,
            abilityIds: ["ability_firebolt"]);

        var setup = new RpgBattleSetup([manualHero, autoHero], itemStock: null, encounter, battleSeed: 515051UL);
        string policyId = DeterministicBattleAiOptions.DefaultPartyAutoPolicy.PolicyId;
        IBattleDecisionProvider partyAi = DeterministicBattleAiProvider.ForFixedPolicy(
            DeterministicBattleAiOptions.DefaultPartyAutoPolicy);

        var original = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            PartyDecisionProvider = partyAi,
            EventMode = BattleEventMode.Full,
            RecordLogicChecksums = true,
        });

        // Each round: hero_manual is manually planned, hero_auto is planned via PlanPartyFromProvider!
        while (original.Phase == BattleSessionPhase.Planning)
        {
            Assert.True(original.TryPlanPartyCommand(BattleCommand.Attack("hero_manual", "enemy_w0_s0"), out _));
            Assert.Equal(BattlePlanError.None, original.PlanPartyFromProvider());
            Assert.Equal(BattlePlanError.None, original.CommitRoundPlanning());
            original.ExecuteCurrentRound();
        }

        Assert.Equal(BattleOutcome.Victory, original.Outcome);
        BattleReplayLog log = original.CreateReplayLog(partyAutoPolicyId: policyId);

        // Every round plan records ONLY hero_manual — hero_auto (AI) is NEVER stored in RoundPlans!
        Assert.NotEmpty(log.RoundPlans);
        Assert.All(log.RoundPlans, plan =>
        {
            BattleCommand onlyManual = Assert.Single(plan.PartyCommands);
            Assert.Equal("hero_manual", onlyManual.ActorUnitId);
        });

        // Replay WITHOUT explicitly passing PartyDecisionProvider — BattleReplayPlayer resolves PartyAutoPolicyId!
        var player = new BattleReplayPlayer(log, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
        });

        BattleReplayStepView finalView = player.RunToEnd();
        Assert.Equal(BattleOutcome.Victory, finalView.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
        Assert.Equal(original.Events.Count, player.AllEvents.Count);
        for (int i = 0; i < original.Events.Count; i++)
        {
            Assert.Equal(original.Events[i], player.AllEvents[i]);
        }
    }
}
