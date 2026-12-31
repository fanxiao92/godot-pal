using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Replay;

public sealed class BattleReplayTamperingTests
{
    [Fact]
    public void TamperingExternalPartyCommand_ImmediatelyTriggersChecksumMismatch()
    {
        (BattleReplayLog validLog, GasCatalogSpec gasCatalog) = CaptureWaitResumeTwoEnemyLog();

        // Tamper Round 1 hero_fast command from Attack -> Defend
        var tamperedPlans = new List<BattleReplayRoundPlan>
        {
            new(1, [BattleCommand.Defend("hero_fast"), BattleCommand.Attack("hero_slow", "enemy_w0_s0")]),
        };
        for (int i = 1; i < validLog.RoundPlans.Count; i++)
        {
            tamperedPlans.Add(validLog.RoundPlans[i]);
        }

        BattleReplayLog tampered = validLog.WithRoundPlans(tamperedPlans);
        var player = new BattleReplayPlayer(tampered, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
        });

        // Stepping just Round 1 immediately catches the SHA-256 mismatch at Round 1 end!
        BattleReplayStepView afterRound1 = player.StepRound();

        Assert.Equal(BattleChecksumVerificationStatus.Mismatch, afterRound1.ChecksumVerification.Status);
        Assert.True(afterRound1.ChecksumVerification.HasMismatch);
        Assert.NotNull(afterRound1.ChecksumVerification.FirstMismatch);
        Assert.Equal(1, afterRound1.ChecksumVerification.FirstMismatch!.RoundNumber);
        Assert.False(afterRound1.ChecksumVerification.FirstMismatch.IsMatch);
        Assert.NotEqual(
            afterRound1.ChecksumVerification.FirstMismatch.ExpectedSha256Hex,
            afterRound1.ChecksumVerification.FirstMismatch.ActualSha256Hex);
    }

    [Fact]
    public void TamperingExternalWaitResumeDecision_RetargetToSkip_ImmediatelyTriggersChecksumMismatch()
    {
        (BattleReplayLog validLog, GasCatalogSpec gasCatalog) = CaptureWaitResumeTwoEnemyLog();

        BattleReplayExternalDecisionEntry orig = Assert.Single(validLog.ExternalTargetDecisions);
        Assert.Equal(ExternalTargetDecisionKind.Retarget, orig.Decision.Kind);

        BattleReplayLog tampered = validLog.WithExternalTargetDecisions([
            orig with { Decision = BattleExternalTargetDecision.Skip() },
        ]);

        var player = new BattleReplayPlayer(tampered, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
        });

        BattleReplayStepView afterRound1 = player.StepRound();

        Assert.Equal(BattleChecksumVerificationStatus.Mismatch, afterRound1.ChecksumVerification.Status);
        Assert.True(afterRound1.ChecksumVerification.HasMismatch);
        Assert.NotNull(afterRound1.ChecksumVerification.FirstMismatch);
        Assert.Equal(1, afterRound1.ChecksumVerification.FirstMismatch!.RoundNumber);
        Assert.NotEqual(
            afterRound1.ChecksumVerification.FirstMismatch.ExpectedSha256Hex,
            afterRound1.ChecksumVerification.FirstMismatch.ActualSha256Hex);
    }

    [Fact]
    public void TamperingExternalWaitResumeDecision_RetargetToDifferentEnemy_ImmediatelyTriggersChecksumMismatch()
    {
        (BattleReplayLog validLog, GasCatalogSpec gasCatalog) = CaptureWaitResumeThreeEnemyLog();

        BattleReplayExternalDecisionEntry orig = Assert.Single(validLog.ExternalTargetDecisions);
        Assert.Equal(["enemy_w0_s1"], orig.Decision.TargetUnitIds);

        // Tamper retarget target from enemy_w0_s1 to enemy_w0_s2
        BattleReplayLog tampered = validLog.WithExternalTargetDecisions([
            orig with { Decision = BattleExternalTargetDecision.Retarget("enemy_w0_s2") },
        ]);

        var player = new BattleReplayPlayer(tampered, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
        });

        BattleReplayStepView afterRound1 = player.StepRound();

        Assert.Equal(BattleChecksumVerificationStatus.Mismatch, afterRound1.ChecksumVerification.Status);
        Assert.True(afterRound1.ChecksumVerification.HasMismatch);
        Assert.NotNull(afterRound1.ChecksumVerification.FirstMismatch);
        Assert.Equal(1, afterRound1.ChecksumVerification.FirstMismatch!.RoundNumber);
    }

    [Fact]
    public void ReplayPlayer_BeforeFirstChecksumBoundary_ReportsPendingInsteadOfVerified()
    {
        (BattleReplayLog validLog, GasCatalogSpec gasCatalog) = CaptureWaitResumeTwoEnemyLog();
        Assert.NotEmpty(validLog.LogicChecksums);

        var player = new BattleReplayPlayer(validLog, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
        });

        // Initial view (action 0, no boundary reached yet) must be Pending, not Verified.
        Assert.Equal(BattleChecksumVerificationStatus.Pending, player.CurrentView.ChecksumVerification.Status);
        Assert.False(player.CurrentView.ChecksumVerification.HasMismatch);
        Assert.Empty(player.CurrentView.ChecksumVerification.Entries);

        // First action does not complete Round 1 -> still Pending.
        BattleReplayStepView afterAction1 = player.StepAction();
        Assert.False(afterAction1.RoundEnded);
        Assert.Equal(BattleChecksumVerificationStatus.Pending, afterAction1.ChecksumVerification.Status);
        Assert.False(afterAction1.ChecksumVerification.HasMismatch);

        // Completing Round 1 reaches the first checksum boundary -> Verified.
        BattleReplayStepView afterRound1 = player.StepRound();
        Assert.Equal(BattleChecksumVerificationStatus.Verified, afterRound1.ChecksumVerification.Status);
        Assert.NotEmpty(afterRound1.ChecksumVerification.Entries);
    }

    [Fact]
    public void TamperingBattleSeed_ImmediatelyTriggersChecksumMismatch()
    {
        (BattleReplayLog validLog, GasCatalogSpec gasCatalog) = CaptureWaitResumeTwoEnemyLog();

        RpgBattleSetup origSetup = validLog.Setup;
        var tamperedSetup = new RpgBattleSetup(
            origSetup.PartyMembers,
            origSetup.ItemStock,
            origSetup.Encounter,
            battleSeed: origSetup.BattleSeed + 1UL,
            origSetup.AdditionalBattlefieldRuleTags);

        BattleReplayLog tampered = validLog.WithSetup(tamperedSetup);
        var player = new BattleReplayPlayer(tampered, new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
        });

        BattleReplayStepView afterRound1 = player.StepRound();

        Assert.Equal(BattleChecksumVerificationStatus.Mismatch, afterRound1.ChecksumVerification.Status);
        Assert.True(afterRound1.ChecksumVerification.HasMismatch);
        Assert.NotNull(afterRound1.ChecksumVerification.FirstMismatch);
        Assert.Equal(1, afterRound1.ChecksumVerification.FirstMismatch!.RoundNumber);
    }

    [Fact]
    public void TamperingExpectedChecksumsCount_DetectsMissingOrExtraBoundaryAtEnd()
    {
        (BattleReplayLog validLog, GasCatalogSpec gasCatalog) = CaptureWaitResumeTwoEnemyLog();
        Assert.True(validLog.LogicChecksums.Count >= 2);

        // Append an extra bogus expected boundary
        var extraChecksums = new List<BattleRoundChecksum>(validLog.LogicChecksums)
        {
            new(99, BattleChecksumBoundaryKind.BattleEnd, 0, 1, new string('0', 64)),
        };

        var playerExtra = new BattleReplayPlayer(
            validLog.WithLogicChecksums(extraChecksums),
            new BattleReplayPlayerOptions { GasCatalog = gasCatalog });

        BattleReplayStepView endExtra = playerExtra.RunToEnd();
        Assert.Equal(BattleChecksumVerificationStatus.Mismatch, endExtra.ChecksumVerification.Status);
        Assert.NotNull(endExtra.ChecksumVerification.FirstMismatch);
        Assert.Null(endExtra.ChecksumVerification.FirstMismatch!.ActualSha256Hex);

        // Truncate expected checksums so an actual boundary exceeds expected count
        var truncatedChecksums = new[] { validLog.LogicChecksums[0] };
        var playerTrunc = new BattleReplayPlayer(
            validLog.WithLogicChecksums(truncatedChecksums),
            new BattleReplayPlayerOptions { GasCatalog = gasCatalog });

        BattleReplayStepView endTrunc = playerTrunc.RunToEnd();
        Assert.Equal(BattleChecksumVerificationStatus.Mismatch, endTrunc.ChecksumVerification.Status);
        Assert.NotNull(endTrunc.ChecksumVerification.FirstMismatch);
        Assert.Null(endTrunc.ChecksumVerification.FirstMismatch!.ExpectedSha256Hex);
    }

    private static (BattleReplayLog Log, GasCatalogSpec GasCatalog) CaptureWaitResumeTwoEnemyLog()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroFast = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fast", slot: 0, hp: 200, maxHp: 200, mp: 60, maxMp: 60, atk: 120, mag: 20, def: 15, spd: 30);
        BattlePartyMemberSetup heroSlow = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_slow", slot: 1, hp: 200, maxHp: 200, mp: 60, maxMp: 60, atk: 90, mag: 20, def: 15, spd: 15);

        BattleEnemySpec enemyA = BattleRulesTestFixtures.CreateEnemy(enemyId: "enemy_a", maxHp: 60, atk: 12, def: 5, spd: 20);
        BattleEnemySpec enemyB = BattleRulesTestFixtures.CreateEnemy(enemyId: "enemy_b", maxHp: 200, atk: 12, def: 5, spd: 10);
        var wave = new EncounterWaveSpec(0, [
            new EncounterEnemyPlacementSpec(0, enemyA, enemyA.Level, enemyA.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(1, enemyB, enemyB.Level, enemyB.DefaultAiPolicy),
        ]);
        var encounter = new BattleEncounterSpec(
            "enc_tamper_two",
            "enc.tamper.name",
            "enc.tamper.desc",
            canEscape: false,
            recommendedLevel: 2,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: null);

        var setup = new RpgBattleSetup([heroFast, heroSlow], itemStock: null, encounter, battleSeed: 31415926UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            DeadTargetPolicy = DeadTargetPolicy.PauseForExternalDecision,
            FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            RecordLogicChecksums = true,
        });

        // Round 1: hero_fast kills enemy_w0_s0; hero_slow pauses -> external Retarget to enemy_w0_s1
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();
        session.SubmitExternalTargetDecision(BattleExternalTargetDecision.Retarget("enemy_w0_s1"));
        session.ExecuteCurrentRound();

        // Round 2: finish enemy_w0_s1
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s1"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        return (session.CreateReplayLog(), gasCatalog);
    }

    private static (BattleReplayLog Log, GasCatalogSpec GasCatalog) CaptureWaitResumeThreeEnemyLog()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroFast = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fast", slot: 0, hp: 300, maxHp: 300, mp: 60, maxMp: 60, atk: 120, mag: 20, def: 15, spd: 30);
        BattlePartyMemberSetup heroSlow = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_slow", slot: 1, hp: 300, maxHp: 300, mp: 60, maxMp: 60, atk: 90, mag: 20, def: 15, spd: 15);

        BattleEnemySpec enemyA = BattleRulesTestFixtures.CreateEnemy(enemyId: "enemy_a", maxHp: 60, atk: 10, def: 5, spd: 20);
        BattleEnemySpec enemyB = BattleRulesTestFixtures.CreateEnemy(enemyId: "enemy_b", maxHp: 220, atk: 10, def: 5, spd: 10);
        BattleEnemySpec enemyC = BattleRulesTestFixtures.CreateEnemy(enemyId: "enemy_c", maxHp: 220, atk: 10, def: 5, spd: 9);
        var wave = new EncounterWaveSpec(0, [
            new EncounterEnemyPlacementSpec(0, enemyA, enemyA.Level, enemyA.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(1, enemyB, enemyB.Level, enemyB.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(2, enemyC, enemyC.Level, enemyC.DefaultAiPolicy),
        ]);
        var encounter = new BattleEncounterSpec(
            "enc_tamper_three",
            "enc.tamper3.name",
            "enc.tamper3.desc",
            canEscape: false,
            recommendedLevel: 2,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: null);

        var setup = new RpgBattleSetup([heroFast, heroSlow], itemStock: null, encounter, battleSeed: 27182818UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            DeadTargetPolicy = DeadTargetPolicy.PauseForExternalDecision,
            FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            MaxRounds = 2,
            RecordLogicChecksums = true,
        });

        // Round 1: hero_fast kills enemy_w0_s0; hero_slow pauses -> Retarget enemy_w0_s1
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();
        session.SubmitExternalTargetDecision(BattleExternalTargetDecision.Retarget("enemy_w0_s1"));
        session.ExecuteCurrentRound();

        // Round 2: defend to MaxRoundsReached
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_fast"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_slow"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        return (session.CreateReplayLog(), gasCatalog);
    }
}
