using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Replay;

public sealed class BattleLogicChecksumTests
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
    public void MinimalFixture_FullLogicOnlyAndReplay_ProduceByteIdenticalRoundAndEndSha256Checksums()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 160, maxHp: 160, mp: 80, maxMp: 80, atk: 45, mag: 30, def: 12, spd: 20,
            abilityIds: ["ability_firebolt", "ability_poison_strike"]);
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            encounterId: "enc_checksum_minimal",
            maxHp: 180,
            atk: 25,
            def: 8,
            spd: 14);

        var setup = new RpgBattleSetup(
            [hero],
            [new BattleItemStockEntry("item_healing_herb", 2, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            encounter,
            battleSeed: 777001UL);

        BattleSession RunScripted(BattleEventMode mode)
        {
            var session = new BattleSession(setup, new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                EventMode = mode,
                RecordLogicChecksums = true,
            });

            // Round 1: Poison Strike
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_1", "ability_poison_strike", "enemy_w0_s0"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            // Round 2: Defend
            if (session.Phase == BattleSessionPhase.Planning)
            {
                Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
                Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
                session.ExecuteCurrentRound();
            }

            // Round 3: Healing Herb
            if (session.Phase == BattleSessionPhase.Planning)
            {
                Assert.True(session.TryPlanPartyCommand(BattleCommand.Item("hero_1", "item_healing_herb", "hero_1"), out _));
                Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
                session.ExecuteCurrentRound();
            }

            // Finish with basic attacks
            while (session.Phase == BattleSessionPhase.Planning)
            {
                Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
                Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
                session.ExecuteCurrentRound();
            }

            return session;
        }

        BattleSession full = RunScripted(BattleEventMode.Full);
        BattleSession logicOnly = RunScripted(BattleEventMode.LogicOnly);

        Assert.Equal(BattleOutcome.Victory, full.Outcome);
        Assert.Contains(full.Events, static e => e is BattlePresentationEvent);
        Assert.DoesNotContain(logicOnly.Events, static e => e is BattlePresentationEvent);

        // Verify valid 64-char lowercase hex SHA-256 format on every boundary
        Assert.True(full.LogicChecksums.Count >= 3);
        Assert.Equal(BattleChecksumBoundaryKind.BattleEnd, full.LogicChecksums[^1].BoundaryKind);
        foreach (BattleRoundChecksum entry in full.LogicChecksums)
        {
            AssertValidLowercaseSha256(entry.Sha256Hex);
        }

        // Full vs LogicOnly byte-identical across every round and terminal boundary
        AssertChecksumsEqual(full.LogicChecksums, logicOnly.LogicChecksums);

        // Replay log captured from LogicOnly -> replayed in BattleReplayPlayer (Full mode)
        BattleReplayLog logFromLogicOnly = logicOnly.CreateReplayLog();
        var player = new BattleReplayPlayer(logFromLogicOnly, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
            EventMode = BattleEventMode.Full,
        });

        BattleReplayStepView finalView = player.RunToEnd();
        Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
        Assert.False(finalView.ChecksumVerification.HasMismatch);
        AssertChecksumsEqual(full.LogicChecksums, finalView.ChecksumVerification.ActualChecksums);
        Assert.NotEmpty(finalView.CumulativePresentationTimeline);
    }

    [Fact]
    public void StrongholdGauntlet_ScriptedManual_FullLogicOnlyAndReplay_MatchChecksumsByteForByte()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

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
            battleSeed: 202608941UL);

        BattleSession RunGauntlet(BattleEventMode mode)
        {
            var session = new BattleSession(setup, new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                EventMode = mode,
                FormulaOptions = DeterministicFormulaOptions,
                RecordLogicChecksums = true,
            });

            // Round 1 (Wave 0): clear Wave 0 -> triggers normal round-end + Wave 1 boss spawn
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w0_s0"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_mage", "enemy_w0_s1"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            // Round 2 (Wave 1): drop Boss <= 50% + firebolt telegraph + Phase 2 Once rule
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w1_s1"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_mage", "ability_firebolt", "enemy_w1_s1"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            // Rounds 3 & 4: Defend so Round 4 end triggers gauntlet_wave1_round_end_cleanse
            for (int r = 3; r <= 4; r++)
            {
                Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_vanguard"), out _));
                Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_mage"), out _));
                Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
                session.ExecuteCurrentRound();
            }

            // Round 5: Finish Boss -> ForceBattleOutcome(Victory) + outro script
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w1_s1"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_mage", "enemy_w1_s1"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();

            return session;
        }

        BattleSession full = RunGauntlet(BattleEventMode.Full);
        BattleSession logicOnly = RunGauntlet(BattleEventMode.LogicOnly);

        Assert.Equal(BattleOutcome.Victory, full.Outcome);
        Assert.Equal(5, full.CurrentRound);
        Assert.Equal(5, full.LogicChecksums.Count); // Rounds 1, 2, 3, 4 RoundEnd + Round 5 BattleEnd
        Assert.Equal(BattleChecksumBoundaryKind.RoundEnd, full.LogicChecksums[0].BoundaryKind);
        Assert.Equal(1, full.LogicChecksums[0].RoundNumber);
        Assert.Equal(BattleChecksumBoundaryKind.RoundEnd, full.LogicChecksums[3].BoundaryKind);
        Assert.Equal(4, full.LogicChecksums[3].RoundNumber);
        Assert.Equal(BattleChecksumBoundaryKind.BattleEnd, full.LogicChecksums[4].BoundaryKind);
        Assert.Equal(5, full.LogicChecksums[4].RoundNumber);

        AssertChecksumsEqual(full.LogicChecksums, logicOnly.LogicChecksums);

        // Replay log captured from LogicOnly into BattleReplayPlayer (default Full mode)
        BattleReplayLog replayLog = logicOnly.CreateReplayLog();
        var player = new BattleReplayPlayer(replayLog, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
        });

        BattleReplayStepView finalView = player.RunToEnd();

        Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
        AssertChecksumsEqual(full.LogicChecksums, finalView.ChecksumVerification.ActualChecksums);

        // Even though log was captured from LogicOnly, BattleReplayPlayer runs Full and recovers ALL scripts/cues/BGM!
        Assert.Contains(finalView.CumulativePresentationTimeline, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.stronghold_gauntlet.opening" });
        Assert.Contains(finalView.CumulativePresentationTimeline, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.stronghold_gauntlet.wave1_boss" });
        Assert.Contains(finalView.CumulativePresentationTimeline, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.stronghold_gauntlet.outro", EntryNode: "victory_cutscene" });
        Assert.Contains(finalView.CumulativePresentationTimeline, static e => e is ChangeBgmPresentationEvent { BgmCueId: "cue.bgm.boss_theme" });
        Assert.Contains(finalView.CumulativePresentationTimeline, static e => e is PlayCuePresentationEvent { CueId: "cue.encounter.boss_roar" });
    }

    [Fact]
    public void StrongholdGauntlet_FullAutoBattle_LogicOnlyToAutoReplay_MatchesChecksumsAndOutcomeByteForByte()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

        BattlePartyMemberSetup vanguard = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_vanguard", slot: 0, hp: 700, maxHp: 700, mp: 120, maxMp: 120,
            atk: 110, mag: 40, def: 30, spd: 28,
            abilityIds: ["ability_firebolt", "ability_heal_pulse"]);
        BattlePartyMemberSetup mage = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_mage", slot: 1, hp: 600, maxHp: 600, mp: 140, maxMp: 140,
            atk: 80, mag: 90, def: 24, spd: 26,
            abilityIds: ["ability_firebolt", "ability_poison_strike"]);

        var setup = new RpgBattleSetup(
            [vanguard, mage],
            [new BattleItemStockEntry("item_healing_herb", 3, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            gauntlet,
            battleSeed: 202608942UL);

        IBattleDecisionProvider partyAi = DeterministicBattleAiProvider.CreateDefaultPartyAutoProvider(
            allowHealingItemUsage: true);

        var fullSession = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            PartyDecisionProvider = partyAi,
            EventMode = BattleEventMode.Full,
            RecordLogicChecksums = true,
        });
        fullSession.RunAutoBattle();

        var logicOnlySession = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            PartyDecisionProvider = partyAi,
            EventMode = BattleEventMode.LogicOnly,
            RecordLogicChecksums = true,
        });
        logicOnlySession.RunAutoBattle();

        Assert.NotEqual(BattleOutcome.None, fullSession.Outcome);
        AssertChecksumsEqual(fullSession.LogicChecksums, logicOnlySession.LogicChecksums);

        BattleReplayLog autoLog = BattleReplayLog.CreateAutoBattleLog(
            setup,
            BattleReplayRuleConfig.FromSessionOptions(logicOnlySession.Options),
            logicOnlySession.LogicChecksums);

        Assert.Empty(autoLog.RoundPlans);
        Assert.Empty(autoLog.ExternalTargetDecisions);

        var player = new BattleReplayPlayer(autoLog, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            PartyDecisionProvider = partyAi,
        });

        BattleReplayStepView finalView = player.RunToEnd();

        Assert.Equal(fullSession.Outcome, finalView.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
        AssertChecksumsEqual(fullSession.LogicChecksums, finalView.ChecksumVerification.ActualChecksums);
        Assert.Equal(fullSession.GetOutcomeSnapshot().ExpReward, finalView.OutcomeSnapshot!.ExpReward);
        Assert.Equal(fullSession.GetOutcomeSnapshot().GoldReward, finalView.OutcomeSnapshot.GoldReward);
        Assert.Equal(fullSession.GetOutcomeSnapshot().LootDrops, finalView.OutcomeSnapshot.LootDrops);
    }

    [Fact]
    public void MaxRoundsReached_FullLogicOnlyAndReplay_MatchRoundEndAndBattleEndChecksums()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_tank", slot: 0, hp: 500, maxHp: 500, mp: 20, maxMp: 20, atk: 5, mag: 5, def: 80, spd: 15);
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            encounterId: "enc_round_limit_checksum",
            maxHp: 500,
            atk: 10,
            def: 80,
            spd: 12);

        var setup = new RpgBattleSetup([hero], itemStock: null, encounter, battleSeed: 12345UL);

        BattleSession RunToCap(BattleEventMode mode)
        {
            var session = new BattleSession(setup, new BattleSessionOptions
            {
                GasCatalog = gasCatalog,
                EventMode = mode,
                MaxRounds = 3,
                RecordLogicChecksums = true,
            });

            while (session.Phase == BattleSessionPhase.Planning)
            {
                Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_tank"), out _));
                Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
                session.ExecuteCurrentRound();
            }

            return session;
        }

        BattleSession full = RunToCap(BattleEventMode.Full);
        BattleSession logicOnly = RunToCap(BattleEventMode.LogicOnly);

        Assert.Equal(BattleOutcome.RoundLimitReached, full.Outcome);
        // 3 RoundEnd boundaries + 1 terminal BattleEnd boundary at round 3
        Assert.Equal(4, full.LogicChecksums.Count);
        Assert.Equal(BattleChecksumBoundaryKind.RoundEnd, full.LogicChecksums[2].BoundaryKind);
        Assert.Equal(3, full.LogicChecksums[2].RoundNumber);
        Assert.Equal(BattleChecksumBoundaryKind.BattleEnd, full.LogicChecksums[3].BoundaryKind);
        Assert.Equal(3, full.LogicChecksums[3].RoundNumber);

        AssertChecksumsEqual(full.LogicChecksums, logicOnly.LogicChecksums);

        var player = new BattleReplayPlayer(full.CreateReplayLog(), new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
        });

        BattleReplayStepView finalView = player.RunToEnd();
        Assert.Equal(BattleOutcome.RoundLimitReached, finalView.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, finalView.ChecksumVerification.Status);
        AssertChecksumsEqual(full.LogicChecksums, finalView.ChecksumVerification.ActualChecksums);
    }

    private static void AssertValidLowercaseSha256(string hex)
    {
        Assert.NotNull(hex);
        Assert.Equal(64, hex.Length);
        for (int i = 0; i < hex.Length; i++)
        {
            char c = hex[i];
            bool valid = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            Assert.True(valid, $"Expected lowercase hex char at index {i}, got '{c}' in '{hex}'.");
        }
    }

    private static void AssertChecksumsEqual(
        IReadOnlyList<BattleRoundChecksum> expected,
        IReadOnlyList<BattleRoundChecksum> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i], actual[i]);
        }
    }
}
