using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.TurnScheduling;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Rules;

public sealed class BattleSessionDeadTargetTests
{
    private static BattleEncounterSpec CreateThreeEnemyEncounter(int hp0, int hp1, int hp2, int spd = 5)
    {
        BattleEnemySpec e0 = BattleRulesTestFixtures.CreateEnemy("enemy_0", maxHp: hp0, atk: 5, def: 0, spd: spd);
        BattleEnemySpec e1 = BattleRulesTestFixtures.CreateEnemy("enemy_1", maxHp: hp1, atk: 5, def: 0, spd: spd);
        BattleEnemySpec e2 = BattleRulesTestFixtures.CreateEnemy("enemy_2", maxHp: hp2, atk: 5, def: 0, spd: spd);

        var wave = new EncounterWaveSpec(
            0,
            [
                new EncounterEnemyPlacementSpec(0, e0, e0.Level, e0.DefaultAiPolicy),
                new EncounterEnemyPlacementSpec(1, e1, e1.Level, e1.DefaultAiPolicy),
                new EncounterEnemyPlacementSpec(2, e2, e2.Level, e2.DefaultAiPolicy),
            ]);
        return new BattleEncounterSpec(
            "enc_three",
            "enc.three.name",
            "enc.three.desc",
            canEscape: true,
            recommendedLevel: 2,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: null);
    }

    [Fact]
    public void AutoRetarget_OffensiveAttack_PicksLowestAliveEnemyFormationSlot()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup fastKiller = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fast", slot: 0, atk: 50, spd: 30);
        BattlePartyMemberSetup slowAttacker = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_slow", slot: 1, atk: 20, spd: 20);
        BattleEncounterSpec enc = CreateThreeEnemyEncounter(hp0: 20, hp1: 100, hp2: 100, spd: 5);

        var session = new BattleSession(
            new RpgBattleSetup([fastKiller, slowAttacker], [], enc, 1001UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                DeadTargetPolicy = DeadTargetPolicy.AutoRetarget,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        // Both target enemy_w0_s0; hero_fast kills it, hero_slow must auto-retarget to enemy_w0_s1 (lowest alive slot)
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        session.ExecuteCurrentRound();

        Assert.False(session.GetUnit("enemy_w0_s0").IsAlive);
        Assert.Equal(80, session.GetUnit("enemy_w0_s1").CurrentHp);
        Assert.Equal(100, session.GetUnit("enemy_w0_s2").CurrentHp);

        TargetRetargetedEvent retarget = Assert.Single(session.LogicEvents.OfType<TargetRetargetedEvent>());
        Assert.Equal("hero_slow", retarget.ActorUnitId);
        Assert.False(retarget.WasExternalDecision);
        Assert.Equal(["enemy_w0_s0"], retarget.OriginalTargetUnitIds);
        Assert.Equal(["enemy_w0_s1"], retarget.ResolvedTargetUnitIds);
    }

    [Fact]
    public void AutoRetarget_AllyHeal_PicksLowestExactIntegerHpRatioAndTieBreaksByUnitId()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();

        // ally_fragile (slot 0, HP 10/100) dies to fast enemy (ATK 50, SPD 50)
        // ally_high_abs_low_ratio: 60/100 = 60%
        // ally_low_abs_high_ratio: 45/50 = 90%
        // healer: 100/100 = 100%
        // Expected retarget: ally_high_abs_low_ratio (60% < 90%, even though 60 > 45!)
        BattlePartyMemberSetup fragile = BattleRulesTestFixtures.CreatePartyMember(
            db, "ally_fragile", slot: 0, hp: 10, maxHp: 100, def: 0, spd: 5);
        BattlePartyMemberSetup lowAbsHighRatio = BattleRulesTestFixtures.CreatePartyMember(
            db, "ally_a_low_abs", slot: 1, hp: 45, maxHp: 50, spd: 5);
        BattlePartyMemberSetup highAbsLowRatio = BattleRulesTestFixtures.CreatePartyMember(
            db, "ally_z_low_ratio", slot: 2, hp: 60, maxHp: 100, spd: 5);
        BattlePartyMemberSetup healer = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_healer", slot: 3, hp: 100, maxHp: 100, spd: 20);
        BattleEncounterSpec fastKiller = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 300, atk: 50, def: 0, spd: 50);

        var stock = new[] { new BattleItemStockEntry("item_healing_herb", 1, true, "effect_heal_pulse") };
        var session = new BattleSession(
            new RpgBattleSetup([fragile, lowAbsHighRatio, highAbsLowRatio, healer], stock, fastKiller, 1002UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                DeadTargetPolicy = DeadTargetPolicy.AutoRetarget,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("ally_fragile"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("ally_a_low_abs"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("ally_z_low_ratio"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Item("hero_healer", "item_healing_herb", "ally_fragile"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.False(session.GetUnit("ally_fragile").IsAlive);
        Assert.Equal(100, session.GetUnit("ally_z_low_ratio").CurrentHp);
        Assert.Equal(45, session.GetUnit("ally_a_low_abs").CurrentHp);

        // Now verify exact ratio tie-break by UnitId ordinal: 50/100 == 100/200 -> "ally_alpha" beats "ally_beta"
        BattlePartyMemberSetup fragile2 = BattleRulesTestFixtures.CreatePartyMember(
            db, "ally_0_fragile", slot: 0, hp: 10, maxHp: 100, def: 0, spd: 5);
        BattlePartyMemberSetup tieBeta = BattleRulesTestFixtures.CreatePartyMember(
            db, "ally_beta", slot: 1, hp: 50, maxHp: 100, spd: 5);
        BattlePartyMemberSetup tieAlpha = BattleRulesTestFixtures.CreatePartyMember(
            db, "ally_alpha", slot: 2, hp: 100, maxHp: 200, spd: 5);
        BattlePartyMemberSetup healer2 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_healer", slot: 3, hp: 100, maxHp: 100, spd: 20);

        var sessionTie = new BattleSession(
            new RpgBattleSetup([fragile2, tieBeta, tieAlpha, healer2], stock, fastKiller, 1003UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                DeadTargetPolicy = DeadTargetPolicy.AutoRetarget,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(sessionTie.TryPlanPartyCommand(BattleCommand.Defend("ally_0_fragile"), out _));
        Assert.True(sessionTie.TryPlanPartyCommand(BattleCommand.Defend("ally_beta"), out _));
        Assert.True(sessionTie.TryPlanPartyCommand(BattleCommand.Defend("ally_alpha"), out _));
        Assert.True(sessionTie.TryPlanPartyCommand(BattleCommand.Item("hero_healer", "item_healing_herb", "ally_0_fragile"), out _));
        Assert.Equal(BattlePlanError.None, sessionTie.CommitRoundPlanning());
        sessionTie.ExecuteCurrentRound();

        Assert.Equal(140, sessionTie.GetUnit("ally_alpha").CurrentHp);
        Assert.Equal(50, sessionTie.GetUnit("ally_beta").CurrentHp);
    }

    [Fact]
    public void PauseForExternalDecision_Retarget_WaitsAndResumesWithoutRedoingCompletedSlots()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup fastKiller = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fast", slot: 0, atk: 50, spd: 30);
        BattlePartyMemberSetup slowAttacker = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_slow", slot: 1, atk: 25, spd: 20);
        BattleEncounterSpec enc = CreateThreeEnemyEncounter(hp0: 20, hp1: 100, hp2: 100, spd: 5);

        var session = new BattleSession(
            new RpgBattleSetup([fastKiller, slowAttacker], [], enc, 1004UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                DeadTargetPolicy = DeadTargetPolicy.PauseForExternalDecision,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        BattleActionStepResult pauseResult = session.ExecuteCurrentRound();

        Assert.True(pauseResult.WaitingForExternalDecision);
        Assert.Equal(BattleSessionPhase.WaitingForExternalDecision, session.Phase);
        Assert.Equal(TurnSchedulerState.Waiting, session.SchedulerState);
        Assert.NotNull(session.PendingExternalDecision);
        Assert.Equal("hero_slow", session.PendingExternalDecision!.ActorUnitId);
        Assert.Equal(["enemy_w0_s1", "enemy_w0_s2"], session.PendingExternalDecision.ValidTargetUnitIds);

        // External caller chooses slot 2 (not default slot 1)
        BattleActionStepResult resumeResult = session.SubmitExternalTargetDecision(
            BattleExternalTargetDecision.Retarget("enemy_w0_s2"));
        Assert.False(resumeResult.WaitingForExternalDecision);

        // Finish remaining enemy actions in round
        if (session.Phase == BattleSessionPhase.Executing)
        {
            session.ExecuteCurrentRound();
        }

        Assert.Equal(2, session.CurrentRound);
        Assert.Equal(100, session.GetUnit("enemy_w0_s1").CurrentHp);
        Assert.Equal(75, session.GetUnit("enemy_w0_s2").CurrentHp);

        // Verify hero_fast's completed slot was NEVER redone
        int heroFastCompletions = session.LogicEvents
            .OfType<ActionCompletedEvent>()
            .Count(e => e.ActorUnitId == "hero_fast");
        Assert.Equal(1, heroFastCompletions);

        TargetRetargetedEvent externalRetarget = Assert.Single(session.LogicEvents.OfType<TargetRetargetedEvent>());
        Assert.True(externalRetarget.WasExternalDecision);
        Assert.Equal(["enemy_w0_s2"], externalRetarget.ResolvedTargetUnitIds);
    }

    [Fact]
    public void PauseForExternalDecision_ExternalSkipOnItem_ReleasesReservationWithoutDeductingStock()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup fragile = BattleRulesTestFixtures.CreatePartyMember(
            db, "ally_fragile", slot: 0, hp: 10, maxHp: 100, def: 0, spd: 5);
        BattlePartyMemberSetup healer = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_healer", slot: 1, hp: 80, maxHp: 100, spd: 20);
        BattleEncounterSpec fastKiller = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 300, atk: 50, def: 0, spd: 50);

        var stock = new[] { new BattleItemStockEntry("item_healing_herb", 1, true, "effect_heal_pulse") };
        var session = new BattleSession(
            new RpgBattleSetup([fragile, healer], stock, fastKiller, 1005UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                DeadTargetPolicy = DeadTargetPolicy.PauseForExternalDecision,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("ally_fragile"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Item("hero_healer", "item_healing_herb", "ally_fragile"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        BattleActionStepResult pauseResult = session.ExecuteCurrentRound();
        Assert.True(pauseResult.WaitingForExternalDecision);
        Assert.Equal(TurnSchedulerState.Waiting, session.SchedulerState);
        // While waiting, soft reservation is still held and real stock is still 1
        Assert.Equal(1, session.GetRemainingItemCount("item_healing_herb"));
        Assert.Equal(1, session.GetReservedItemCount("item_healing_herb"));

        // External caller decides to Skip
        session.SubmitExternalTargetDecision(BattleExternalTargetDecision.Skip());
        if (session.Phase == BattleSessionPhase.Executing)
        {
            session.ExecuteCurrentRound();
        }

        Assert.Equal(2, session.CurrentRound);
        Assert.Equal(1, session.GetRemainingItemCount("item_healing_herb"));
        Assert.Equal(0, session.GetReservedItemCount("item_healing_herb"));
        Assert.Empty(session.LogicEvents.OfType<ItemConsumedEvent>());
        Assert.Contains(
            session.LogicEvents.OfType<ActionSkippedEvent>(),
            e => e.ActorUnitId == "hero_healer" && e.Reason == "ExternalSkip");
    }

    [Fact]
    public void TargetValidation_RejectsDuplicateAndMultiTargetAttackItemAndExternalRetarget()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup fast = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fast", slot: 0, hp: 100, maxHp: 100, atk: 50, spd: 30,
            abilityIds: ["ability_firebolt"]);
        BattlePartyMemberSetup slow = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_slow", slot: 1, hp: 100, maxHp: 100, atk: 25, spd: 15);

        BattleEnemySpec enemy0 = BattleRulesTestFixtures.CreateEnemy("e0", maxHp: 20, atk: 5, def: 0, spd: 5);
        BattleEnemySpec enemy1 = BattleRulesTestFixtures.CreateEnemy("e1", maxHp: 100, atk: 5, def: 0, spd: 5);
        BattleEnemySpec enemy2 = BattleRulesTestFixtures.CreateEnemy("e2", maxHp: 100, atk: 5, def: 0, spd: 5);
        var wave = new EncounterWaveSpec(0, [
            new EncounterEnemyPlacementSpec(0, enemy0, enemy0.Level, enemy0.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(1, enemy1, enemy1.Level, enemy1.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(2, enemy2, enemy2.Level, enemy2.DefaultAiPolicy),
        ]);
        var enc = new BattleEncounterSpec(
            "enc_target_cap", "enc.tc", "enc.tc.desc", true, 2, "res://bg.tres", null, null, null, [wave], null);

        var stock = new[] { new BattleItemStockEntry("item_healing_herb", 2, true, "effect_heal_pulse") };
        var session = new BattleSession(
            new RpgBattleSetup([fast, slow], stock, enc, 1099UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                DeadTargetPolicy = DeadTargetPolicy.PauseForExternalDecision,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        // 1. Planning rejects duplicate / multi-target Attack, Item, and duplicate-target Ability.
        Assert.False(session.TryPlanPartyCommand(
            new BattleCommand("hero_fast", BattleCommandKind.Attack, targetUnitIds: ["enemy_w0_s0", "enemy_w0_s0"]),
            out BattlePlanError dupAttackErr));
        Assert.Equal(BattlePlanError.InvalidTargets, dupAttackErr);

        Assert.False(session.TryPlanPartyCommand(
            new BattleCommand("hero_fast", BattleCommandKind.Attack, targetUnitIds: ["enemy_w0_s0", "enemy_w0_s1"]),
            out BattlePlanError multiAttackErr));
        Assert.Equal(BattlePlanError.InvalidTargets, multiAttackErr);

        Assert.False(session.TryPlanPartyCommand(
            new BattleCommand("hero_fast", BattleCommandKind.Item, itemId: "item_healing_herb", targetUnitIds: ["hero_fast", "hero_slow"]),
            out BattlePlanError multiItemErr));
        Assert.Equal(BattlePlanError.InvalidTargets, multiItemErr);

        Assert.False(session.TryPlanPartyCommand(
            new BattleCommand("hero_fast", BattleCommandKind.Ability, abilityId: "ability_firebolt", targetUnitIds: ["enemy_w0_s1", "enemy_w0_s1"]),
            out BattlePlanError dupAbilityErr));
        Assert.Equal(BattlePlanError.InvalidTargets, dupAbilityErr);

        // Item stock must remain unreserved after rejected Item plan.
        Assert.Equal(0, session.GetReservedItemCount("item_healing_herb"));

        // 2. Pause on dead target and verify SubmitExternalTargetDecision rejects duplicate or multi-target Retarget for single-target Attack.
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        BattleActionStepResult paused = session.ExecuteCurrentRound();
        Assert.True(paused.WaitingForExternalDecision);

        Assert.Throws<ArgumentException>(() =>
            session.SubmitExternalTargetDecision(BattleExternalTargetDecision.Retarget(["enemy_w0_s1", "enemy_w0_s1"])));
        Assert.Throws<ArgumentException>(() =>
            session.SubmitExternalTargetDecision(BattleExternalTargetDecision.Retarget(["enemy_w0_s1", "enemy_w0_s2"])));

        // Still paused and accepts valid single target.
        Assert.Equal(BattleSessionPhase.WaitingForExternalDecision, session.Phase);
        session.SubmitExternalTargetDecision(BattleExternalTargetDecision.Retarget("enemy_w0_s1"));
        if (session.Phase == BattleSessionPhase.Executing)
        {
            session.ExecuteCurrentRound();
        }

        Assert.Equal(75, session.GetUnit("enemy_w0_s1").CurrentHp);
        Assert.Equal(100, session.GetUnit("enemy_w0_s2").CurrentHp);
    }
}
