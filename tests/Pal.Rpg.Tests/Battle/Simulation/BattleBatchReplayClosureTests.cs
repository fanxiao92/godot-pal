using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.Simulation;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Simulation;

public sealed class BattleBatchReplayClosureTests
{
    [Fact]
    public void StrongholdGauntlet_OutlierAndSeedLookup_ZeroGlueToReplayLog_ReproducesChecksumsDirectorTriggersAndFullPresentationTimeline()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

        BattlePartyMemberSetup vanguard = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_vanguard", slot: 0, hp: 520, maxHp: 520, mp: 120, maxMp: 120,
            atk: 95, mag: 45, def: 28, spd: 32,
            abilityIds: ["ability_firebolt", "ability_heal_pulse"]);
        BattlePartyMemberSetup mage = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_mage", slot: 1, hp: 440, maxHp: 440, mp: 150, maxMp: 150,
            atk: 70, mag: 85, def: 22, spd: 28,
            abilityIds: ["ability_firebolt", "ability_poison_strike"]);

        var templateSetup = new RpgBattleSetup(
            [vanguard, mage],
            [new BattleItemStockEntry("item_healing_herb", 3, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            gauntlet,
            battleSeed: 1UL);

        var aiOptions = new DeterministicBattleAiOptions
        {
            FallbackPolicy = DeterministicBattleAiOptions.DefaultPartyAutoPolicy,
            AllowPartyHealingItemUsage = true,
        };

        BattleBatchReport report = BattleBatchSimulator.Run(
            templateSetup,
            masterSeed: 2026089540UL,
            new BattleBatchOptions
            {
                RunCount = 12,
                MaxDegreeOfParallelism = 4,
                MaxRounds = 30,
                TopKOutliers = 3,
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                AiOptions = aiOptions,
                RuleProfileId = "stronghold_batch_profile_v1",
                RecordLogicChecksums = true,
            });

        // 1. Pick longest & shortest outliers and verify zero-glue ToReplayLog() into BattleReplayPlayer
        //    WITHOUT passing PartyDecisionProvider or AiOptions (resolved automatically from RuleConfig!).
        BattleBatchAnomalyEntry longest = report.LongestRoundOutliers[0];
        BattleBatchAnomalyEntry shortest = report.ShortestRoundOutliers[0];

        var minimalPlayerOptions = new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
        };

        foreach (BattleBatchAnomalyEntry outlier in new[] { longest, shortest })
        {
            BattleReplayLog replayLog = outlier.ToReplayLog();

            Assert.Equal(outlier.BattleSeed, replayLog.Setup.BattleSeed);
            Assert.Equal(DeterministicBattleAiOptions.DefaultPartyAutoPolicy.PolicyId, replayLog.RuleConfig.PartyAutoPolicyId);
            Assert.Equal("stronghold_batch_profile_v1", replayLog.RuleConfig.RuleProfileId);
            Assert.Empty(replayLog.RoundPlans);
            Assert.Empty(replayLog.ExternalTargetDecisions);
            Assert.NotEmpty(replayLog.LogicChecksums);

            var player = new BattleReplayPlayer(replayLog, minimalPlayerOptions);
            BattleReplayStepView finalView = player.RunToEnd();

            Assert.Equal(outlier.Outcome, finalView.Outcome);
            Assert.Equal(outlier.Rounds, finalView.OutcomeSnapshot!.TotalRounds);
            Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
            Assert.False(finalView.ChecksumVerification.HasMismatch);
            Assert.Equal(replayLog.LogicChecksums, finalView.ChecksumVerification.ActualChecksums);
            Assert.All(finalView.ChecksumVerification.Entries, static e => Assert.True(e.IsMatch));

            // Batch hot path skipped presentation allocation (LogicOnly), yet full replay recovers every director trigger & presentation event!
            BattleBatchRunSummary runSummary = report.Runs[outlier.RunIndex];
            Assert.Equal(runSummary.DirectorTriggerCount, finalView.CumulativeDirectorTriggers.Count);
            Assert.NotEmpty(finalView.CumulativeDirectorTriggers);
            Assert.NotEmpty(finalView.CumulativePresentationTimeline);

            // Cross-check against an independent full-presentation BattleSession using the exact same BattleSeed.
            var fullReference = new BattleSession(
                templateSetup.WithBattleSeed(outlier.BattleSeed),
                new BattleSessionOptions
                {
                    EventMode = BattleEventMode.Full,
                    MaxRounds = 30,
                    GasCatalog = gasCatalog,
                    EncounterCatalog = encounterCatalog,
                    PartyDecisionProvider = DeterministicBattleAiProvider.ForFixedPolicy(
                        DeterministicBattleAiOptions.DefaultPartyAutoPolicy,
                        aiOptions),
                    AiOptions = aiOptions,
                    RecordLogicChecksums = true,
                });
            fullReference.RunAutoBattle();

            Assert.Equal(fullReference.LogicChecksums, replayLog.LogicChecksums);
            Assert.Equal(fullReference.Events.Count, player.AllEvents.Count);
            for (int i = 0; i < fullReference.Events.Count; i++)
            {
                Assert.Equal(fullReference.Events[i], player.AllEvents[i]);
            }

            Assert.Equal(fullReference.OutcomeSnapshot!.ExpReward, finalView.OutcomeSnapshot.ExpReward);
            Assert.Equal(fullReference.OutcomeSnapshot.GoldReward, finalView.OutcomeSnapshot.GoldReward);
            Assert.Equal(fullReference.OutcomeSnapshot.LootDrops, finalView.OutcomeSnapshot.LootDrops);
        }

        // 2. Verify lookup by RunIndex and BattleSeed & one-click CreateReplayPlayer entry points.
        BattleBatchRunSummary targetRun = report.Runs[5];
        Assert.True(report.TryGetRunBySeed(targetRun.BattleSeed, out BattleBatchRunSummary? foundRun));
        Assert.Equal(targetRun, foundRun);
        Assert.False(report.TryGetRunBySeed(0xDEAD_BEEF_CAFE_BABEUL, out _));

        BattleReplayLog byIndexLog = report.CreateReplayLog(targetRun.RunIndex);
        BattleReplayLog bySeedLog = report.CreateReplayLogBySeed(targetRun.BattleSeed);
        Assert.Equal(targetRun.BattleSeed, byIndexLog.Setup.BattleSeed);
        Assert.Equal(byIndexLog.LogicChecksums, bySeedLog.LogicChecksums);

        BattleReplayPlayer directPlayer = report.CreateReplayPlayerBySeed(targetRun.BattleSeed);
        BattleReplayStepView directFinal = directPlayer.RunToEnd();
        Assert.Equal(targetRun.Outcome, directFinal.Outcome);
        Assert.Equal(targetRun.Rounds, directFinal.OutcomeSnapshot!.TotalRounds);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, directFinal.ChecksumVerification.Status);

        Assert.Throws<ArgumentOutOfRangeException>(() => report.CreateReplayLog(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => report.CreateReplayLog(report.TotalRuns));
        Assert.Throws<KeyNotFoundException>(() => report.CreateReplayLogBySeed(0xDEAD_BEEF_CAFE_BABEUL));
        Assert.Throws<KeyNotFoundException>(() => report.CreateReplayPlayerBySeed(0xDEAD_BEEF_CAFE_BABEUL));
    }

    [Fact]
    public void ControlledAnomalies_TimeoutDefeatEscapeAndOutliers_ZeroGlueReplayMatchesChecksumsDirectorTriggersAndOutcomes()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_anomaly", slot: 0, hp: 200, maxHp: 200, mp: 100, maxMp: 100,
            atk: 150, mag: 150, def: 0, spd: 50,
            abilityIds: ["ability_firebolt", "ability_poison_strike"]);
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_anomaly", maxHp: 50, atk: 100, def: 0, spd: 10);

        // Attach EncounterDirector rules (logic + presentation) to verify LogicOnly batch vs Full replay parity on anomalies.
        var directorRules = new EncounterDirectorRuleSpec[]
        {
            new(
                "anomaly_opening_banner",
                EncounterHook.OnBattleStart,
                priority: 10,
                once: true,
                conditions: [],
                actions:
                [
                    new ApplyEffectActionSpec(EncounterTargetScope.AllEnemies, "effect_battle_focus"),
                    new ShowBannerTextActionSpec("banner.anomaly.opening"),
                    new PlayCueActionSpec("cue.anomaly.start", EncounterTargetScope.AllEnemies),
                ]),
            new(
                "anomaly_round_end_cue",
                EncounterHook.OnRoundEnd,
                priority: 5,
                once: false,
                conditions: [],
                actions:
                [
                    new PlayCueActionSpec("cue.anomaly.round_end", EncounterTargetScope.AllAllies),
                ]),
        };

        var wave = new EncounterWaveSpec(
            0,
            [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)],
            introBannerTextKey: "wave.anomaly.intro",
            introCueId: "cue.wave.anomaly");

        var encounter = new BattleEncounterSpec(
            "enc_anomaly_replay_closure",
            "enc.anomaly.name",
            "enc.anomaly.desc",
            canEscape: true,
            recommendedLevel: 1,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: "cue.bgm.anomaly",
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: directorRules);

        var setup = new RpgBattleSetup(
            [hero],
            [new BattleItemStockEntry("item_healing_herb", 5, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            encounter,
            battleSeed: 1UL);

        const ulong masterSeed = 2026089550UL;
        const int runCount = 5;
        const ulong splitMixIncrement = 0x9E3779B97F4A7C15UL;

        var routeByRandomState = new Dictionary<ulong, int>();
        for (int i = 0; i < runCount; i++)
        {
            ulong seed = BattleBatchSimulator.DeriveBattleSeed(masterSeed, i);
            for (int step = 0; step <= 24; step++)
            {
                routeByRandomState[unchecked(seed + ((ulong)step * splitMixIncrement))] = i;
            }
        }

        var partyProvider = new AnomalyFixtureDecisionProvider(routeByRandomState, isEnemy: false);
        var enemyProvider = new AnomalyFixtureDecisionProvider(routeByRandomState, isEnemy: true);

        BattleBatchReport report = BattleBatchSimulator.Run(
            setup,
            masterSeed,
            new BattleBatchOptions
            {
                RunCount = runCount,
                MaxDegreeOfParallelism = 4,
                MaxRounds = 4,
                TopKOutliers = 2,
                ExpectedOutcome = BattleOutcome.Victory,
                GasCatalog = gasCatalog,
                PartyDecisionProvider = partyProvider,
                EnemyDecisionProvider = enemyProvider,
                FormulaOptions = BattleRulesTestFixtures.DeterministicGuaranteedEscapeFormulaOptions,
                RecordLogicChecksums = true,
            });

        // Pick one representative from EVERY anomaly/outlier category:
        // - Timeout (Run 4, RoundLimitReached, 4 rounds)
        // - Defeat (Run 3, Defeat, 3 rounds)
        // - Escaped (Run 2, Escaped, 1 round)
        // - Longest outlier (Run 4, 4 rounds)
        // - Shortest outlier (Run 0, Victory, 1 round)
        BattleBatchAnomalyEntry timeoutEntry = Assert.Single(report.TimeoutAnomalies);
        BattleBatchAnomalyEntry escapeEntry = Assert.Single(report.UnexpectedOutcomeAnomalies, static e => e.Outcome == BattleOutcome.Escaped);
        BattleBatchAnomalyEntry defeatEntry = Assert.Single(report.UnexpectedOutcomeAnomalies, static e => e.Outcome == BattleOutcome.Defeat);
        BattleBatchAnomalyEntry longestEntry = report.LongestRoundOutliers[0];
        BattleBatchAnomalyEntry shortestEntry = report.ShortestRoundOutliers[0];

        Assert.Equal(BattleOutcome.RoundLimitReached, timeoutEntry.Outcome);
        Assert.Equal(4, timeoutEntry.Rounds);
        Assert.Equal(BattleOutcome.Defeat, defeatEntry.Outcome);
        Assert.Equal(BattleOutcome.Escaped, escapeEntry.Outcome);
        Assert.Equal(BattleOutcome.Victory, shortestEntry.Outcome);

        BattleBatchAnomalyEntry[] sampledEntries =
        [
            timeoutEntry,
            defeatEntry,
            escapeEntry,
            longestEntry,
            shortestEntry,
        ];

        for (int i = 0; i < sampledEntries.Length; i++)
        {
            BattleBatchAnomalyEntry entry = sampledEntries[i];
            BattleReplayLog log = entry.ToReplayLog();

            // Verify direct CreateReplayPlayer() and manual new BattleReplayPlayer(log, report.CreateReplayPlayerOptions())
            BattleReplayPlayer player = entry.CreateReplayPlayer();
            BattleReplayStepView finalView = player.RunToEnd();

            Assert.Equal(entry.Outcome, finalView.Outcome);
            Assert.Equal(entry.Rounds, finalView.OutcomeSnapshot!.TotalRounds);
            Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
            Assert.False(finalView.ChecksumVerification.HasMismatch);
            Assert.Equal(log.LogicChecksums, finalView.ChecksumVerification.ActualChecksums);
            Assert.All(finalView.ChecksumVerification.Entries, static e => Assert.True(e.IsMatch));

            // Opening director rule triggered in every run, plus round-end rule on completed rounds.
            BattleBatchRunSummary summary = report.Runs[entry.RunIndex];
            Assert.Equal(summary.DirectorTriggerCount, finalView.CumulativeDirectorTriggers.Count);
            Assert.Contains(finalView.CumulativeDirectorTriggers, static d => d.RuleId == "anomaly_opening_banner");
            Assert.Contains(finalView.CumulativePresentationTimeline, static p => p is ShowBannerTextPresentationEvent b && b.TextKey == "banner.anomaly.opening");
            Assert.Contains(finalView.CumulativePresentationTimeline, static p => p is ChangeBgmPresentationEvent bgm && bgm.BgmCueId == "cue.bgm.anomaly");
        }
    }

    [Fact]
    public void ExplicitPartyAutoPolicyId_AndDisabledChecksumsMode_ZeroGlueReplayMatchesReferenceSession()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

        BattlePartyMemberSetup vanguard = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_vanguard", slot: 0, hp: 600, maxHp: 600, mp: 140, maxMp: 140,
            atk: 110, mag: 60, def: 30, spd: 32,
            abilityIds: ["ability_firebolt", "ability_heal_pulse"]);
        var templateSetup = new RpgBattleSetup([vanguard], itemStock: null, gauntlet, battleSeed: 1UL);

        BattleBatchReport report = BattleBatchSimulator.Run(
            templateSetup,
            masterSeed: 2026089560UL,
            new BattleBatchOptions
            {
                RunCount = 4,
                MaxDegreeOfParallelism = 2,
                MaxRounds = 25,
                TopKOutliers = 0,
                PartyAutoPolicyId = "ai_priority_tactician",
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                RecordLogicChecksums = false,
            });

        Assert.Equal("ai_priority_tactician", report.RuleConfig.PartyAutoPolicyId);
        Assert.Empty(report.LongestRoundOutliers);
        Assert.Empty(report.ShortestRoundOutliers);
        Assert.All(report.Runs, static r => Assert.Empty(r.LogicChecksums));

        BattleBatchRunSummary run = report.Runs[2];
        BattleReplayLog replayLog = run.ToReplayLog();
        Assert.Empty(replayLog.LogicChecksums);
        Assert.Equal("ai_priority_tactician", replayLog.RuleConfig.PartyAutoPolicyId);

        // Zero-glue replay without passing PartyDecisionProvider resolves ai_priority_tactician from EncounterCatalog.
        var player = new BattleReplayPlayer(
            replayLog,
            new BattleReplayPlayerOptions
            {
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
            });
        BattleReplayStepView finalView = player.RunToEnd();

        Assert.Equal(run.Outcome, finalView.Outcome);
        Assert.Equal(run.Rounds, finalView.OutcomeSnapshot!.TotalRounds);
        Assert.Equal(BattleChecksumVerificationStatus.NotProvided, finalView.ChecksumVerification.Status);
        Assert.NotEmpty(finalView.ChecksumVerification.ActualChecksums);

        // Compare against independent full-mode reference session using the exact same policy.
        AiPolicySpec policy = encounterCatalog.AiPolicies["ai_priority_tactician"];
        var reference = new BattleSession(
            templateSetup.WithBattleSeed(run.BattleSeed),
            new BattleSessionOptions
            {
                EventMode = BattleEventMode.Full,
                MaxRounds = 25,
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                PartyDecisionProvider = DeterministicBattleAiProvider.ForFixedPolicy(policy),
                RecordLogicChecksums = true,
            });
        reference.RunAutoBattle();

        Assert.Equal(reference.LogicChecksums, finalView.ChecksumVerification.ActualChecksums);
    }

    [Fact]
    public void BatchRun_WithCustomAiOptionsWithoutExplicitPolicy_UsesDefaultPartyAutoPolicyAndReplaysZeroGlue()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

        BattlePartyMemberSetup vanguard = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_vanguard", slot: 0, hp: 520, maxHp: 520, mp: 120, maxMp: 120,
            atk: 95, mag: 45, def: 28, spd: 32,
            abilityIds: ["ability_firebolt", "ability_heal_pulse"]);
        var templateSetup = new RpgBattleSetup(
            [vanguard],
            [new BattleItemStockEntry("item_healing_herb", 2, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            gauntlet,
            battleSeed: 1UL);

        // Pass AiOptions without setting FallbackPolicy (FallbackPolicy stays DefaultFallbackPolicy).
        var aiOptions = new DeterministicBattleAiOptions
        {
            AllowPartyHealingItemUsage = true,
        };

        BattleBatchReport report = BattleBatchSimulator.Run(
            templateSetup,
            masterSeed: 2026089570UL,
            new BattleBatchOptions
            {
                RunCount = 4,
                MaxDegreeOfParallelism = 2,
                MaxRounds = 25,
                TopKOutliers = 2,
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                AiOptions = aiOptions,
                RecordLogicChecksums = true,
            });

        Assert.Equal(DeterministicBattleAiOptions.DefaultPartyAutoPolicy.PolicyId, report.RuleConfig.PartyAutoPolicyId);

        BattleBatchAnomalyEntry outlier = report.LongestRoundOutliers[0];
        BattleReplayLog replayLog = outlier.ToReplayLog();
        Assert.Equal(DeterministicBattleAiOptions.DefaultPartyAutoPolicy.PolicyId, replayLog.RuleConfig.PartyAutoPolicyId);

        var player = new BattleReplayPlayer(
            replayLog,
            new BattleReplayPlayerOptions
            {
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                AiOptions = aiOptions,
            });
        BattleReplayStepView finalView = player.RunToEnd();

        Assert.Equal(outlier.Outcome, finalView.Outcome);
        Assert.Equal(outlier.Rounds, finalView.OutcomeSnapshot!.TotalRounds);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
        Assert.Equal(replayLog.LogicChecksums, finalView.ChecksumVerification.ActualChecksums);
    }

    [Fact]
    public void ReplayPlayer_RecognizesDefaultFallbackPolicyIdAndCustomAiOptionsFallbackPolicyId()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

        BattlePartyMemberSetup vanguard = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_vanguard", slot: 0, hp: 560, maxHp: 560, mp: 100, maxMp: 100,
            atk: 110, mag: 50, def: 30, spd: 32,
            abilityIds: ["ability_firebolt"]);
        var setup = new RpgBattleSetup([vanguard], itemStock: null, gauntlet, battleSeed: 99887766UL);

        // Case 1: DefaultFallbackPolicy.PolicyId
        var defaultFallbackSession = new BattleSession(
            setup,
            new BattleSessionOptions
            {
                EventMode = BattleEventMode.LogicOnly,
                MaxRounds = 25,
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                PartyDecisionProvider = DeterministicBattleAiProvider.ForFixedPolicy(
                    DeterministicBattleAiOptions.DefaultFallbackPolicy),
                RecordLogicChecksums = true,
            });
        defaultFallbackSession.RunAutoBattle();

        var defaultFallbackLog = new BattleReplayLog(
            setup,
            new BattleReplayRuleConfig
            {
                MaxRounds = 25,
                PartyAutoPolicyId = DeterministicBattleAiOptions.DefaultFallbackPolicy.PolicyId,
            },
            roundPlans: null,
            externalTargetDecisions: null,
            logicChecksums: defaultFallbackSession.LogicChecksums);

        var player1 = new BattleReplayPlayer(
            defaultFallbackLog,
            new BattleReplayPlayerOptions
            {
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
            });
        BattleReplayStepView final1 = player1.RunToEnd();
        Assert.Equal(defaultFallbackSession.Outcome, final1.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, final1.ChecksumVerification.Status);

        // Case 2: Custom aiOptions.FallbackPolicy.PolicyId
        var customFallback = new AiPolicySpec(
            "ai.custom.fallback_test",
            "ai.custom.fallback_test.name",
            AiArchetype.PriorityRule,
            AiTargetPreference.HighestThreat);
        var customAiOptions = new DeterministicBattleAiOptions
        {
            FallbackPolicy = customFallback,
        };

        var customFallbackSession = new BattleSession(
            setup,
            new BattleSessionOptions
            {
                EventMode = BattleEventMode.LogicOnly,
                MaxRounds = 25,
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                PartyDecisionProvider = DeterministicBattleAiProvider.ForFixedPolicy(customFallback, customAiOptions),
                AiOptions = customAiOptions,
                RecordLogicChecksums = true,
            });
        customFallbackSession.RunAutoBattle();

        var customFallbackLog = new BattleReplayLog(
            setup,
            new BattleReplayRuleConfig
            {
                MaxRounds = 25,
                PartyAutoPolicyId = customFallback.PolicyId,
                AiOptions = customAiOptions,
            },
            roundPlans: null,
            externalTargetDecisions: null,
            logicChecksums: customFallbackSession.LogicChecksums);

        var player2 = new BattleReplayPlayer(
            customFallbackLog,
            new BattleReplayPlayerOptions
            {
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                AiOptions = customAiOptions,
            });
        BattleReplayStepView final2 = player2.RunToEnd();
        Assert.Equal(customFallbackSession.Outcome, final2.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, final2.ChecksumVerification.Status);
    }

    private sealed class AnomalyFixtureDecisionProvider : IBattleDecisionProvider
    {
        private readonly IReadOnlyDictionary<ulong, int> _routeByState;
        private readonly bool _isEnemy;

        public AnomalyFixtureDecisionProvider(IReadOnlyDictionary<ulong, int> routeByState, bool isEnemy)
        {
            _routeByState = routeByState;
            _isEnemy = isEnemy;
        }

        public BattleCommand DecideCommand(BattleSnapshotView snapshot, string actorUnitId, BattleRandom random)
        {
            int route = _routeByState[random.State];

            if (_isEnemy)
            {
                return route == 4
                    ? BattleCommand.Defend(actorUnitId)
                    : BattleCommand.Attack(actorUnitId, "hero_anomaly");
            }

            return route switch
            {
                0 => BattleCommand.Ability(actorUnitId, "ability_firebolt", "enemy_w0_s0"),
                1 => snapshot.CurrentRound == 1
                    ? BattleCommand.Ability(actorUnitId, "ability_poison_strike", "enemy_w0_s0")
                    : BattleCommand.Ability(actorUnitId, "ability_firebolt", "enemy_w0_s0"),
                2 => BattleCommand.Escape(actorUnitId),
                3 => BattleCommand.Item(actorUnitId, "item_healing_herb", actorUnitId),
                4 => BattleCommand.Defend(actorUnitId),
                _ => BattleCommand.Defend(actorUnitId),
            };
        }
    }
}
