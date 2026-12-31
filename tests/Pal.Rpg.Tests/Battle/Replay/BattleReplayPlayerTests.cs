using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Replay;

public sealed class BattleReplayPlayerTests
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
    public void StrongholdGauntlet_StepRoundSeekToRoundAndSeekToAction_MatchSequentialStepByStepExactly()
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
            battleSeed: 202608943UL);

        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
            EventMode = BattleEventMode.Full,
            FormulaOptions = DeterministicFormulaOptions,
            RecordLogicChecksums = true,
        });

        // Round 1 (Wave 0)
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_mage", "enemy_w0_s1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        // Round 2 (Wave 1)
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w1_s1"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_mage", "ability_firebolt", "enemy_w1_s1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        // Rounds 3 & 4 (Wave 1)
        for (int r = 3; r <= 4; r++)
        {
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_vanguard"), out _));
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_mage"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();
        }

        // Round 5 (Wave 1 Boss kill -> Victory)
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_vanguard", "enemy_w1_s1"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_mage", "enemy_w1_s1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        BattleReplayLog replayLog = session.CreateReplayLog();

        var playerOptions = new BattleReplayPlayerOptions
        {
            GasCatalog = gasCatalog,
            EncounterCatalog = encounterCatalog,
        };

        // 1. Reference sequential walkthrough capturing every single ActionIndex [0..N]
        var referencePlayer = new BattleReplayPlayer(replayLog, playerOptions);
        var sequential = new List<BattleReplayStepView> { referencePlayer.CurrentView };
        while (referencePlayer.TryStepAction(out BattleReplayStepView step))
        {
            sequential.Add(step);
        }

        int totalActions = sequential.Count - 1;
        Assert.True(totalActions >= 8);
        Assert.Equal(BattleOutcome.Victory, sequential[totalActions].Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, sequential[totalActions].ChecksumVerification.Status);

        // Identify the exact ActionIndex where each round (1..5) begins in sequential execution
        var roundStartActionIndex = new Dictionary<int, int> { [1] = 0 };
        for (int k = 1; k <= totalActions; k++)
        {
            BattleReplayStepView view = sequential[k];
            if (view.Phase == BattleSessionPhase.Planning && !roundStartActionIndex.ContainsKey(view.CurrentRound))
            {
                roundStartActionIndex[view.CurrentRound] = k;
            }
        }

        Assert.True(roundStartActionIndex.ContainsKey(2));
        Assert.True(roundStartActionIndex.ContainsKey(3));
        Assert.True(roundStartActionIndex.ContainsKey(4));
        Assert.True(roundStartActionIndex.ContainsKey(5));

        // Verify diagnostics actually contain DamageBreakdown, Director triggers, and Cue/Script timeline
        Assert.Contains(sequential, static v => v.StepDamageBreakdowns.Count > 0);
        Assert.Contains(sequential, static v => v.StepDirectorTriggers.Any(static t => t.RuleId == "gauntlet_wave1_boss_phase2"));
        Assert.Contains(sequential[totalActions].CumulativePresentationTimeline, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.stronghold_gauntlet.outro" });

        // 2. Second player exercising StepRound, forward SeekToRound, rewind SeekToRound, forward & rewind SeekToAction
        var seeker = new BattleReplayPlayer(replayLog, playerOptions);
        AssertStepViewEqual(sequential[0], seeker.CurrentView);

        // StepRound: Round 1 -> start of Round 2
        BattleReplayStepView r2Start = seeker.StepRound();
        AssertStepViewEqual(sequential[roundStartActionIndex[2]], r2Start);

        // SeekToRound forward jump: Round 2 -> Round 5
        BattleReplayStepView r5Start = seeker.SeekToRound(5);
        AssertStepViewEqual(sequential[roundStartActionIndex[5]], r5Start);

        // SeekToAction to end
        BattleReplayStepView atEnd = seeker.SeekToAction(totalActions);
        AssertStepViewEqual(sequential[totalActions], atEnd);

        // Rewind SeekToRound back to Round 2 (Wave 1 entry)
        BattleReplayStepView rewoundR2 = seeker.SeekToRound(2);
        AssertStepViewEqual(sequential[roundStartActionIndex[2]], rewoundR2);

        // StepAction forward from rewound Round 2 into mid-Round 2 and assert exact match
        BattleReplayStepView r2FirstAction = seeker.StepAction();
        AssertStepViewEqual(sequential[roundStartActionIndex[2] + 1], r2FirstAction);

        // Rewind SeekToAction to mid-Round 1 (action index 1)
        BattleReplayStepView rewoundAction1 = seeker.SeekToAction(1);
        AssertStepViewEqual(sequential[1], rewoundAction1);

        // Rewind SeekToAction to 0 (opening)
        BattleReplayStepView rewoundOpening = seeker.SeekToAction(0);
        AssertStepViewEqual(sequential[0], rewoundOpening);

        // SeekToAction forward jump directly to a mid-Round 3 action
        int midRound3 = Math.Min(totalActions, roundStartActionIndex[3] + 1);
        BattleReplayStepView jumpedMidR3 = seeker.SeekToAction(midRound3);
        AssertStepViewEqual(sequential[midRound3], jumpedMidR3);

        // Clamping beyond end of battle stops cleanly at terminal step
        BattleReplayStepView clampedAction = seeker.SeekToAction(totalActions + 25);
        AssertStepViewEqual(sequential[totalActions], clampedAction);

        BattleReplayStepView clampedRound = seeker.SeekToRound(99);
        AssertStepViewEqual(sequential[totalActions], clampedRound);

        // Rewind all the way back to Round 3 after hitting terminal end
        BattleReplayStepView rewoundR3 = seeker.SeekToRound(3);
        AssertStepViewEqual(sequential[roundStartActionIndex[3]], rewoundR3);
    }

    [Fact]
    public void ActiveEffectsDiagnostics_ExposesEffectiveAndSuppressedInstancesWithRemainingSteps_AndSurvivesRewind()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec baseCatalog = db.ToGasSpec();

        // Build a GAS AbilitySystemDefinition containing a MaxStacks = 1, RefreshDuration = false effect
        // so applying it twice creates 1 Effective instance and 1 Suppressed instance with distinct remaining steps!
        const string cappedBuffId = "effect_replay_capped_focus";
        var cappedBuffDef = new EffectDefinition(
            cappedBuffId,
            EffectDurationType.Duration,
            durationSteps: 3,
            modifiers: [new EffectModifierSpec(BattleAttributeIds.Atk, AttributeModifierOp.Add, EffectMagnitude.Constant(15))],
            grantedTags: [GameplayTag.Parse(BattleTagIds.StateBuffFocus)],
            maxStacks: 1,
            refreshDuration: false);

        AbilitySystemDefinition baseSystemDef = baseCatalog.CreateAbilitySystemDefinition(BattleAttributeIds.CombatDefaultAttributeSetId);
        var mergedEffects = new List<EffectDefinition>(baseSystemDef.Registry.Effects.Count + 1);
        for (int i = 0; i < baseSystemDef.Registry.Effects.Count; i++)
        {
            mergedEffects.Add(baseSystemDef.Registry.Effects[i]);
        }

        mergedEffects.Add(cappedBuffDef);

        var mergedRegistry = new GasDefinitionRegistry(
            mergedEffects,
            baseSystemDef.Registry.Abilities);
        var customSystemDef = new AbilitySystemDefinition(
            baseSystemDef.Attributes,
            baseSystemDef.ClampPolicy,
            baseSystemDef.MaxReentrancyRounds,
            mergedRegistry);

        // Pre-apply 1st instance (RemainingSteps = 2 via custom duration override, SourceId = "initial_charm")
        var heroGas = new AbilitySystem("hero_1", customSystemDef);
        using (heroGas.BeginBatch())
        {
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.MaxHp, 400);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Hp, 400);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.MaxMp, 100);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Mp, 100);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Atk, 30);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Mag, 20);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Def, 20);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Spd, 25);
        }

        var initialSource = new GrantSource("initial_charm", "Equipment");
        EffectApplyResult firstApply = heroGas.Effects.ApplyEffect(
            cappedBuffId,
            initialSource,
            new EffectApplyOptions(durationOverride: EffectDurationOverride.Steps(2)));
        Assert.True(firstApply.IsSuccess);

        var heroSetup = new BattlePartyMemberSetup("hero_1", "hero.1.name", 0, customSystemDef, heroGas.ExportState());

        // Director rule at Round 1 OnRoundStart applies a 2nd instance (DurationSteps = 3, SourceId = "rule_apply_second_focus"),
        // which MUST be suppressed while the 1st instance is effective, then auto-promote at Round 2 end when instance 1 expires!
        var applySecondRule = new EncounterDirectorRuleSpec(
            ruleId: "rule_apply_second_focus",
            hook: EncounterHook.OnRoundStart,
            priority: 10,
            once: true,
            conditions: [new RoundAtLeastConditionSpec(1)],
            actions: [new ApplyEffectActionSpec(EncounterTargetScope.AllAllies, cappedBuffId)]);

        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(maxHp: 500, atk: 10, def: 15, spd: 10);
        var wave = new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)]);
        var encounter = new BattleEncounterSpec(
            "enc_suppressed_effect_replay",
            "enc.suppressed.name",
            "enc.suppressed.desc",
            canEscape: false,
            recommendedLevel: 2,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: [applySecondRule]);

        var setup = new RpgBattleSetup([heroSetup], itemStock: null, encounter, battleSeed: 555111UL);

        var session = new BattleSession(setup, new BattleSessionOptions
        {
            EnemyAbilitySystemDefinition = customSystemDef,
            FormulaOptions = DeterministicFormulaOptions,
            MaxRounds = 3,
            RecordLogicChecksums = true,
        });

        // Run 3 rounds of Defend -> ends cleanly at RoundLimitReached (Round 3)
        while (session.Phase == BattleSessionPhase.Planning)
        {
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();
        }

        Assert.Equal(BattleOutcome.RoundLimitReached, session.Outcome);
        BattleReplayLog replayLog = session.CreateReplayLog();

        var player = new BattleReplayPlayer(replayLog, new BattleReplayPlayerOptions
        {
            EnemyAbilitySystemDefinition = customSystemDef,
        });

        // Round 1 opening (ActionIndex == 0): 1 effective (2 steps) + 1 suppressed (3 steps)!
        BattleReplayStepView r1Opening = player.CurrentView;
        BattleReplayUnitView heroR1 = r1Opening.GetUnit("hero_1");
        BattleReplayActiveEffectView[] r1Capped = heroR1.ActiveEffects
            .Where(static e => e.EffectId == cappedBuffId)
            .ToArray();

        Assert.Equal(2, r1Capped.Length);
        BattleReplayActiveEffectView r1Effective = Assert.Single(r1Capped, static e => e.IsEffective);
        BattleReplayActiveEffectView r1Suppressed = Assert.Single(r1Capped, static e => e.IsSuppressed);
        Assert.Equal(2, r1Effective.RemainingSteps);
        Assert.Equal("initial_charm", r1Effective.SourceId);
        Assert.Equal(2, r1Effective.StackCount);
        Assert.Equal(1, r1Effective.EffectiveStackCount);
        Assert.Equal(3, r1Suppressed.RemainingSteps);
        Assert.Equal("rule_apply_second_focus", r1Suppressed.SourceId);
        Assert.Equal(2, r1Suppressed.StackCount);
        Assert.Equal(1, r1Suppressed.EffectiveStackCount);
        Assert.Equal(45, heroR1.Atk); // 30 base + 15 from effective stack only (suppressed does NOT stack ATK!)

        // Round 2 start: 1 step elapsed -> effective has 1 step left, suppressed has 2 steps left!
        BattleReplayStepView r2Start = player.StepRound();
        BattleReplayUnitView heroR2 = r2Start.GetUnit("hero_1");
        BattleReplayActiveEffectView[] r2Capped = heroR2.ActiveEffects
            .Where(static e => e.EffectId == cappedBuffId)
            .ToArray();
        Assert.Equal(2, r2Capped.Length);
        Assert.Equal(1, Assert.Single(r2Capped, static e => e.IsEffective).RemainingSteps);
        Assert.Equal(2, Assert.Single(r2Capped, static e => e.IsSuppressed).RemainingSteps);

        // Round 3 start: initial_charm expired -> suppressed rule_apply_second_focus promoted to Effective with 1 step left!
        BattleReplayStepView r3Start = player.StepRound();
        BattleReplayUnitView heroR3 = r3Start.GetUnit("hero_1");
        BattleReplayActiveEffectView r3Promoted = Assert.Single(heroR3.ActiveEffects, static e => e.EffectId == cappedBuffId);
        Assert.True(r3Promoted.IsEffective);
        Assert.False(r3Promoted.IsSuppressed);
        Assert.Equal(1, r3Promoted.RemainingSteps);
        Assert.Equal("rule_apply_second_focus", r3Promoted.SourceId);
        Assert.Equal(1, r3Promoted.StackCount);
        Assert.Equal(1, r3Promoted.EffectiveStackCount);
        Assert.Equal(45, heroR3.Atk);

        // Finish Round 3 -> Verified!
        BattleReplayStepView endView = player.RunToEnd();
        Assert.Equal(BattleChecksumVerificationStatus.Verified, endView.ChecksumVerification.Status);

        // Rewind to Round 2 and Round 1, then step forward again -> assert suppressed/effective states match 100%!
        BattleReplayStepView rewoundR2 = player.SeekToRound(2);
        AssertStepViewEqual(r2Start, rewoundR2);

        BattleReplayStepView rewoundR1 = player.SeekToRound(1);
        AssertStepViewEqual(r1Opening, rewoundR1);

        // Step from rewound Round 1 all the way to Round 3 start -> promoted effect matches identically!
        player.StepRound();
        BattleReplayStepView replayedR3 = player.StepRound();
        AssertStepViewEqual(r3Start, replayedR3);
    }

    [Fact]
    public void WaitResumeExternalDecision_RewindAcrossPausedSlot_ReplaysDeterministically()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroFast = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fast", slot: 0, hp: 200, maxHp: 200, mp: 50, maxMp: 50, atk: 120, mag: 10, def: 15, spd: 30);
        BattlePartyMemberSetup heroSlow = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_slow", slot: 1, hp: 200, maxHp: 200, mp: 50, maxMp: 50, atk: 90, mag: 10, def: 15, spd: 15);

        BattleEnemySpec enemyA = BattleRulesTestFixtures.CreateEnemy(enemyId: "enemy_a", maxHp: 50, atk: 10, def: 5, spd: 10);
        BattleEnemySpec enemyB = BattleRulesTestFixtures.CreateEnemy(enemyId: "enemy_b", maxHp: 120, atk: 10, def: 5, spd: 8);
        var wave = new EncounterWaveSpec(0, [
            new EncounterEnemyPlacementSpec(0, enemyA, enemyA.Level, enemyA.DefaultAiPolicy),
            new EncounterEnemyPlacementSpec(1, enemyB, enemyB.Level, enemyB.DefaultAiPolicy),
        ]);
        var encounter = new BattleEncounterSpec(
            "enc_wait_rewind",
            "enc.wait.name",
            "enc.wait.desc",
            canEscape: false,
            recommendedLevel: 2,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: null);

        var setup = new RpgBattleSetup([heroFast, heroSlow], itemStock: null, encounter, battleSeed: 98765UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            DeadTargetPolicy = DeadTargetPolicy.PauseForExternalDecision,
            FormulaOptions = DeterministicFormulaOptions,
            RecordLogicChecksums = true,
        });

        // Round 1: hero_fast kills enemy_w0_s0; hero_slow pauses -> external Skip!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s0"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();
        Assert.Equal(BattleSessionPhase.WaitingForExternalDecision, session.Phase);
        session.SubmitExternalTargetDecision(BattleExternalTargetDecision.Skip());
        session.ExecuteCurrentRound();

        // Round 2: kill enemy_w0_s1
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_fast", "enemy_w0_s1"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_slow", "enemy_w0_s1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        BattleReplayLog log = session.CreateReplayLog();

        var player = new BattleReplayPlayer(log, new BattleReplayPlayerOptions { GasCatalog = gasCatalog });
        var sequential = new List<BattleReplayStepView> { player.CurrentView };
        while (player.TryStepAction(out BattleReplayStepView step))
        {
            sequential.Add(step);
        }

        // Action 2 is hero_slow's paused-and-externally-skipped slot
        Assert.Contains(sequential[2].StepLogicEvents, static e => e is WaitingForExternalDecisionEvent);
        Assert.Contains(sequential[2].StepLogicEvents, static e => e is ActionSkippedEvent { Reason: "ExternalSkip" });

        // Rewind to Action 1 (right before the Wait/Resume slot) and step forward through Action 2 to end!
        BattleReplayStepView rewoundTo1 = player.SeekToAction(1);
        AssertStepViewEqual(sequential[1], rewoundTo1);

        BattleReplayStepView replayedAction2 = player.StepAction();
        AssertStepViewEqual(sequential[2], replayedAction2);

        BattleReplayStepView replayedEnd = player.RunToEnd();
        AssertStepViewEqual(sequential[^1], replayedEnd);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, replayedEnd.ChecksumVerification.Status);
    }

    [Fact]
    public void OptionalChecksumsOmitted_ReportsNotProvidedStatus_WhileStillComputingActualChecksums()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 200, maxHp: 200, mp: 50, maxMp: 50, atk: 120, mag: 10, def: 15, spd: 20);
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            encounterId: "enc_optional_checksum",
            maxHp: 80,
            atk: 10,
            def: 5,
            spd: 10);

        var setup = new RpgBattleSetup([hero], itemStock: null, encounter, battleSeed: 4242UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            FormulaOptions = DeterministicFormulaOptions,
            RecordLogicChecksums = false,
        });

        Assert.Empty(session.LogicChecksums);
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        BattleReplayLog logWithoutChecksums = session.CreateReplayLog();
        Assert.Empty(logWithoutChecksums.LogicChecksums);

        var player = new BattleReplayPlayer(logWithoutChecksums, new BattleReplayPlayerOptions { GasCatalog = gasCatalog });
        BattleReplayStepView endView = player.RunToEnd();

        Assert.Equal(BattleOutcome.Victory, endView.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.NotProvided, endView.ChecksumVerification.Status);
        Assert.False(endView.ChecksumVerification.HasMismatch);
        Assert.Null(endView.ChecksumVerification.FirstMismatch);
        Assert.Single(endView.ChecksumVerification.ActualChecksums);
        Assert.Equal(BattleChecksumBoundaryKind.BattleEnd, endView.ChecksumVerification.ActualChecksums[0].BoundaryKind);
    }

    [Fact]
    public void ImmediateBattleStartForcedOutcome_ReplaysAndSeeksOpeningCleanly()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 100, maxHp: 100, mp: 20, maxMp: 20, atk: 20, mag: 10, def: 10, spd: 15);
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(maxHp: 100);
        var wave = new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)]);

        var instantWinRule = new EncounterDirectorRuleSpec(
            ruleId: "rule_instant_opening_victory",
            hook: EncounterHook.OnBattleStart,
            priority: 100,
            once: true,
            conditions: [],
            actions:
            [
                new ForceBattleOutcomeActionSpec(EncounterForcedOutcome.Victory),
                new PlayBattleScriptActionSpec("battle.script.instant_win", "entry_0"),
            ]);

        var encounter = new BattleEncounterSpec(
            "enc_instant_win",
            "enc.instant.name",
            "enc.instant.desc",
            canEscape: false,
            recommendedLevel: 1,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: [instantWinRule]);

        var setup = new RpgBattleSetup([hero], itemStock: null, encounter, battleSeed: 10101UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            RecordLogicChecksums = true,
        });

        Assert.Equal(BattleSessionPhase.Ended, session.Phase);
        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        BattleReplayLog log = session.CreateReplayLog();
        Assert.Empty(log.RoundPlans);
        Assert.Single(log.LogicChecksums);

        var player = new BattleReplayPlayer(log, new BattleReplayPlayerOptions { GasCatalog = gasCatalog });
        Assert.True(player.IsEnded);
        Assert.Equal(0, player.CurrentActionIndex);
        Assert.Equal(BattleOutcome.Victory, player.Outcome);
        Assert.Equal(BattleChecksumVerificationStatus.Verified, player.ChecksumVerification.Status);
        Assert.Contains(player.CurrentView.CumulativePresentationTimeline, static e => e is PlayBattleScriptPresentationEvent { ScriptId: "battle.script.instant_win" });

        // Idempotent step and seek at terminal opening state
        Assert.False(player.TryStepAction(out BattleReplayStepView same));
        AssertStepViewEqual(player.CurrentView, same);
        AssertStepViewEqual(player.CurrentView, player.SeekToAction(0));
        AssertStepViewEqual(player.CurrentView, player.SeekToRound(1));
    }

    private static void AssertStepViewEqual(BattleReplayStepView expected, BattleReplayStepView actual)
    {
        Assert.Equal(expected.ActionIndex, actual.ActionIndex);
        Assert.Equal(expected.ExecutedRoundNumber, actual.ExecutedRoundNumber);
        Assert.Equal(expected.CurrentRound, actual.CurrentRound);
        Assert.Equal(expected.CurrentWaveIndex, actual.CurrentWaveIndex);
        Assert.Equal(expected.Phase, actual.Phase);
        Assert.Equal(expected.Outcome, actual.Outcome);
        Assert.Equal(expected.ExecutedSlotId, actual.ExecutedSlotId);
        Assert.Equal(expected.ActorUnitId, actual.ActorUnitId);
        Assert.Equal(expected.RoundEnded, actual.RoundEnded);
        Assert.Equal(expected.RandomState, actual.RandomState);
        Assert.Equal(expected.BattlefieldRuleTags, actual.BattlefieldRuleTags);
        Assert.Equal(expected.ConsumedDirectorOnceRuleIds, actual.ConsumedDirectorOnceRuleIds);
        Assert.Equal(expected.ItemStocks, actual.ItemStocks);

        // Units (all 15 stats, tags, active GAS effects including effective/suppressed and remaining steps)
        Assert.Equal(expected.Units.Count, actual.Units.Count);
        for (int i = 0; i < expected.Units.Count; i++)
        {
            BattleReplayUnitView eu = expected.Units[i];
            BattleReplayUnitView au = actual.Units[i];
            Assert.Equal(eu.UnitId, au.UnitId);
            Assert.Equal(eu.Team, au.Team);
            Assert.Equal(eu.FormationSlot, au.FormationSlot);
            Assert.Equal(eu.EnemyId, au.EnemyId);
            Assert.Equal(eu.EffectiveLevel, au.EffectiveLevel);
            Assert.Equal(eu.ActiveAiPolicyId, au.ActiveAiPolicyId);
            Assert.Equal(eu.IsAlive, au.IsAlive);
            Assert.Equal(eu.CurrentHp, au.CurrentHp);
            Assert.Equal(eu.MaxHp, au.MaxHp);
            Assert.Equal(eu.CurrentMp, au.CurrentMp);
            Assert.Equal(eu.MaxMp, au.MaxMp);
            Assert.Equal(eu.Atk, au.Atk);
            Assert.Equal(eu.Mag, au.Mag);
            Assert.Equal(eu.Def, au.Def);
            Assert.Equal(eu.Spd, au.Spd);
            Assert.Equal(eu.Flee, au.Flee);
            Assert.Equal(eu.ResWind, au.ResWind);
            Assert.Equal(eu.ResThunder, au.ResThunder);
            Assert.Equal(eu.ResWater, au.ResWater);
            Assert.Equal(eu.ResFire, au.ResFire);
            Assert.Equal(eu.ResEarth, au.ResEarth);
            Assert.Equal(eu.ResPoison, au.ResPoison);
            Assert.Equal(eu.ActiveTags, au.ActiveTags);
            Assert.Equal(eu.ActiveEffects, au.ActiveEffects);
        }

        // Step & cumulative diagnostics
        Assert.Equal(expected.StepLogicEvents, actual.StepLogicEvents);
        Assert.Equal(expected.StepPresentationEvents, actual.StepPresentationEvents);
        Assert.Equal(expected.StepDamageBreakdowns, actual.StepDamageBreakdowns);
        Assert.Equal(expected.StepDirectorTriggers, actual.StepDirectorTriggers);
        Assert.Equal(expected.CumulativeDirectorTriggers, actual.CumulativeDirectorTriggers);
        Assert.Equal(expected.CumulativePresentationTimeline, actual.CumulativePresentationTimeline);

        // OutcomeSnapshot & ChecksumVerification
        Assert.Equal(expected.OutcomeSnapshot?.Outcome, actual.OutcomeSnapshot?.Outcome);
        Assert.Equal(expected.OutcomeSnapshot?.ExpReward, actual.OutcomeSnapshot?.ExpReward);
        Assert.Equal(expected.OutcomeSnapshot?.GoldReward, actual.OutcomeSnapshot?.GoldReward);
        Assert.Equal(expected.OutcomeSnapshot?.LootDrops, actual.OutcomeSnapshot?.LootDrops);
        Assert.Equal(expected.ChecksumVerification.Status, actual.ChecksumVerification.Status);
        Assert.Equal(expected.ChecksumVerification.ActualChecksums, actual.ChecksumVerification.ActualChecksums);
        Assert.Equal(expected.ChecksumVerification.Entries, actual.ChecksumVerification.Entries);
    }
}
