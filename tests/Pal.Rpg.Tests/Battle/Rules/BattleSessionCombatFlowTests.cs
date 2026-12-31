using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.TurnScheduling;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Rules;

public sealed class BattleSessionCombatFlowTests
{
    [Fact]
    public void TurnOrder_SortsByEffectiveSpdDescending_AndTieBreaksByUnitIdOrdinal()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup heroZ = BattleRulesTestFixtures.CreatePartyMember(db, "hero_z", slot: 0, spd: 20);
        BattlePartyMemberSetup heroA = BattleRulesTestFixtures.CreatePartyMember(db, "hero_a", slot: 1, spd: 20);
        BattlePartyMemberSetup heroFast = BattleRulesTestFixtures.CreatePartyMember(db, "hero_fast", slot: 2, spd: 35);
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(maxHp: 300, spd: 20);

        var session = new BattleSession(
            new RpgBattleSetup([heroZ, heroA, heroFast], [], enc, 11UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_z"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_a"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_fast"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        session.ExecuteCurrentRound();

        string[] order = session.LogicEvents
            .OfType<ActionStartedEvent>()
            .Select(static e => e.ActorUnitId)
            .ToArray();

        // SPD 35 first, then SPD 20 tie-broken ordinal: "enemy_w0_s0" < "hero_a" < "hero_z"
        Assert.Equal(["hero_fast", "enemy_w0_s0", "hero_a", "hero_z"], order);
    }

    [Fact]
    public void EffectiveLevel_ScalesEnemyStatsDeterministically_AndLeavesEqualLevelUntouched()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(db, "hero_1", slot: 0);

        BattleEnemySpec enemySpec = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_bandit",
            level: 2,
            maxHp: 100,
            atk: 16,
            mag: 8,
            def: 8,
            spd: 12);

        var wave = new EncounterWaveSpec(
            0,
            [
                new EncounterEnemyPlacementSpec(0, enemySpec, 2, enemySpec.DefaultAiPolicy),
                new EncounterEnemyPlacementSpec(1, enemySpec, 4, enemySpec.DefaultAiPolicy),
                new EncounterEnemyPlacementSpec(2, enemySpec, 1, enemySpec.DefaultAiPolicy),
            ]);
        var enc = new BattleEncounterSpec(
            "enc_scale",
            "enc.name",
            "enc.desc",
            canEscape: true,
            recommendedLevel: 2,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: null);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 22UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec() });

        BattleUnitSnapshot equalLvl = session.GetUnit("enemy_w0_s0");
        Assert.Equal(100, equalLvl.MaxHp);
        Assert.Equal(16, equalLvl.Atk);
        Assert.Equal(8, equalLvl.Mag);
        Assert.Equal(8, equalLvl.Def);
        Assert.Equal(12, equalLvl.Spd);

        BattleUnitSnapshot doubleLvl = session.GetUnit("enemy_w0_s1");
        Assert.Equal(200, doubleLvl.MaxHp);
        Assert.Equal(32, doubleLvl.Atk);
        Assert.Equal(16, doubleLvl.Mag);
        Assert.Equal(16, doubleLvl.Def);
        Assert.Equal(24, doubleLvl.Spd);

        BattleUnitSnapshot halfLvl = session.GetUnit("enemy_w0_s2");
        Assert.Equal(50, halfLvl.MaxHp);
        Assert.Equal(8, halfLvl.Atk);
        Assert.Equal(4, halfLvl.Mag);
        Assert.Equal(4, halfLvl.Def);
        Assert.Equal(6, halfLvl.Spd);
    }

    [Fact]
    public void FireboltAbility_CommitsGasCostAndCooldown_AndRoutesInstantDamageThroughIntegerBreakdown()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup mage = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_mage", slot: 0, hp: 100, maxHp: 100, mp: 50, maxMp: 50, mag: 20, spd: 30,
            abilityIds: ["ability_firebolt"]);
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 200, atk: 10, def: 8, spd: 10, resFire: 25);

        var session = new BattleSession(
            new RpgBattleSetup([mage], [], enc, 33UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        Assert.True(session.TryPlanPartyCommand(
            BattleCommand.Ability("hero_mage", "ability_firebolt", "enemy_w0_s0"),
            out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        // Firebolt: MP 50 -> 35 (cost 15), cooldown effect_cd_firebolt (2 steps -> after round 1 end, 1 step left)
        BattleUnitSnapshot mageAfterR1 = session.GetUnit("hero_mage");
        Assert.Equal(35, mageAfterR1.CurrentMp);
        Assert.Contains("Cooldown.Ability.Firebolt", mageAfterR1.ActiveTags);

        // Damage: MAG 20 + Firebolt 35 - DEF 8 / 4 = 53; RES_FIRE 25% -> 7500 bps -> 40
        DamageResolvedEvent fireboltDmg = session.LogicEvents
            .OfType<DamageResolvedEvent>()
            .First(e => e.SourceId == "ability_firebolt");
        Assert.Equal(BattleDamageKind.Magical, fireboltDmg.Breakdown.DamageKind);
        Assert.Equal(BattleElement.Fire, fireboltDmg.Breakdown.Element);
        Assert.Equal(25, fireboltDmg.Breakdown.AttributeResistancePercent);
        Assert.Equal(7_500, fireboltDmg.Breakdown.CombinedElementMultiplierBps);
        Assert.Equal(40, fireboltDmg.Breakdown.FinalDamage);
        Assert.Equal(160, session.GetUnit("enemy_w0_s0").CurrentHp);

        // Round 2: Trying to cast ability_firebolt while on cooldown skips without deducting MP
        Assert.True(session.TryPlanPartyCommand(
            BattleCommand.Ability("hero_mage", "ability_firebolt", "enemy_w0_s0"),
            out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        BattleUnitSnapshot mageAfterR2 = session.GetUnit("hero_mage");
        Assert.Equal(35, mageAfterR2.CurrentMp);
        Assert.DoesNotContain("Cooldown.Ability.Firebolt", mageAfterR2.ActiveTags);
        Assert.Contains(
            session.LogicEvents.OfType<ActionSkippedEvent>(),
            e => e.RoundNumber == 2 && e.ActorUnitId == "hero_mage");
    }

    [Fact]
    public void Defend_HalvesDamageInCurrentRound_AndExpiresNaturallyAtRoundEnd()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 200, maxHp: 200, def: 10, spd: 30);
        // Enemy ATK 45 vs DEF 10/2 = 40 base damage; Defend -> 20, non-Defend -> 40
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 300, atk: 45, def: 10, spd: 10);

        var session = new BattleSession(
            new RpgBattleSetup([hero], [], enc, 44UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        // Round 1: Defend
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        // Step hero's Defend action -> State.Buff.Defending active mid-round
        session.StepNextAction();
        Assert.Contains(BattleTagIds.StateBuffDefending, session.GetUnit("hero_1").ActiveTags);

        // Step enemy's Attack -> halved to 20, then round ends and Defending expires!
        session.StepNextAction();
        Assert.Equal(2, session.CurrentRound);
        Assert.DoesNotContain(BattleTagIds.StateBuffDefending, session.GetUnit("hero_1").ActiveTags);

        DamageResolvedEvent r1Hit = session.LogicEvents.OfType<DamageResolvedEvent>().Single();
        Assert.True(r1Hit.Breakdown.TargetWasDefending);
        Assert.Equal(5_000, r1Hit.Breakdown.DefendMultiplierBps);
        Assert.Equal(20, r1Hit.Breakdown.FinalDamage);

        // Round 2: Hero attacks instead of defending -> enemy deals full 40
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        DamageResolvedEvent r2EnemyHit = session.LogicEvents
            .OfType<DamageResolvedEvent>()
            .Last(e => e.ActorUnitId == "enemy_w0_s0");
        Assert.False(r2EnemyHit.Breakdown.TargetWasDefending);
        Assert.Equal(10_000, r2EnemyHit.Breakdown.DefendMultiplierBps);
        Assert.Equal(40, r2EnemyHit.Breakdown.FinalDamage);
    }

    [Fact]
    public void Escape_BlockedWhenDisallowed_AndTerminatesEarlyWithoutGasStepOnSuccess()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();

        // Case 1: CanEscape == false -> fails immediately, battle continues
        BattlePartyMemberSetup heroBlocked = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 100, maxHp: 100, spd: 50, flee: 500);
        BattleEncounterSpec noEscapeEnc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            canEscape: false, maxHp: 200, atk: 5, spd: 5, flee: 1);

        var blockedSession = new BattleSession(
            new RpgBattleSetup([heroBlocked], [], noEscapeEnc, 55UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        Assert.True(blockedSession.TryPlanPartyCommand(BattleCommand.Escape("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, blockedSession.CommitRoundPlanning());
        blockedSession.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Planning, blockedSession.Phase);
        Assert.Equal(BattleOutcome.None, blockedSession.Outcome);
        EscapeAttemptedEvent failedEscape = Assert.Single(blockedSession.LogicEvents.OfType<EscapeAttemptedEvent>());
        Assert.False(failedEscape.Succeeded);
        Assert.Equal(0, failedEscape.ChanceBps);

        // Case 2: Escape allowed with high FLEE/SPD -> succeeds, TerminateEarly without GAS step!
        BattlePartyMemberSetup poisonedHero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 5, maxHp: 100, spd: 200, flee: 500,
            initialEffectIds: ["effect_poison_dot"]);
        BattleEncounterSpec escapableEnc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            canEscape: true, maxHp: 200, atk: 5, spd: 5, flee: 1);

        var escapeSession = new BattleSession(
            new RpgBattleSetup([poisonedHero], [], escapableEnc, 1UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                FormulaOptions = new BattleFormulaOptions
                {
                    BaseEscapeChanceBps = 10_000,
                    MaxEscapeChanceBps = 10_000,
                },
            });

        Assert.True(escapeSession.TryPlanPartyCommand(BattleCommand.Escape("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, escapeSession.CommitRoundPlanning());
        escapeSession.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Ended, escapeSession.Phase);
        Assert.Equal(BattleOutcome.Escaped, escapeSession.Outcome);
        Assert.Equal(TurnSchedulerState.Terminated, escapeSession.SchedulerState);
        // Poison tick (10 dmg) must NOT fire because TerminateEarly skips normal round end!
        Assert.Empty(escapeSession.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(5, escapeSession.GetUnit("hero_1").CurrentHp);
    }

    [Fact]
    public void Victory_TerminatesEarlyWithoutNormalRoundEndGasStep_AndExportsRestorablePartyState()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        // Hero starts poisoned with 5 HP (a round-end poison tick of 10 would kill them!)
        BattlePartyMemberSetup hero1 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 5, maxHp: 100, atk: 50, spd: 30,
            initialEffectIds: ["effect_poison_dot"]);
        BattlePartyMemberSetup hero2 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_2", slot: 1, hp: 100, maxHp: 100, atk: 10, spd: 40);
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 20, atk: 10, def: 0, spd: 5);

        var session = new BattleSession(
            new RpgBattleSetup([hero1, hero2], [], enc, 66UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        // Hero 2 defends first (gaining built-in Defend effect), Hero 1 one-shots the enemy
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_2"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Attack("hero_1", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.Equal(BattleSessionPhase.Ended, session.Phase);
        Assert.Equal(BattleOutcome.Victory, session.Outcome);
        Assert.Equal(TurnSchedulerState.Terminated, session.SchedulerState);
        Assert.Empty(session.LogicEvents.OfType<GasSteppedEvent>());
        Assert.Equal(5, session.GetUnit("hero_1").CurrentHp);
        Assert.True(session.GetUnit("hero_1").IsAlive);

        // Exported GAS state for hero_2 (who was defending when battle ended) must cleanly restore
        // into the original AbilitySystemDefinition without battle-internal Defend effect leakage.
        GasRuntimeStateSnapshot exportedHero2 = session.ExportPartyMemberGasState("hero_2");
        var restored = new AbilitySystem("hero_2", hero2.AbilitySystemDefinition!);
        GasResult restoreResult = restored.RestoreState(exportedHero2);
        Assert.True(restoreResult.IsSuccess);
        Assert.DoesNotContain(exportedHero2.ActiveEffects, e => e.EffectId == BattleSession.DefendEffectId);
    }

    [Fact]
    public void PoisonStrikeAndHealPulseAndFullElementImmunity_WorkEndToEndThroughGasAndIntegerPipeline()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup mage = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_mage", slot: 0, hp: 50, maxHp: 100, mp: 80, maxMp: 80, mag: 20, spd: 30,
            abilityIds: ["ability_firebolt", "ability_poison_strike", "ability_heal_pulse"],
            initialEffectIds: ["effect_poison_dot"]);
        BattleEncounterSpec fireImmuneEnc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 200, atk: 5, def: 8, spd: 10, resFire: 100);

        var session = new BattleSession(
            new RpgBattleSetup([mage], [], fireImmuneEnc, 77UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions });

        // Round 1: Cast Firebolt on 100% fire-resistant enemy -> immune 0 damage, MP still committed!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_mage", "ability_firebolt", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        DamageResolvedEvent immuneHit = session.LogicEvents
            .OfType<DamageResolvedEvent>()
            .First(e => e.SourceId == "ability_firebolt");
        Assert.True(immuneHit.Breakdown.IsImmune);
        Assert.Equal(0, immuneHit.Breakdown.FinalDamage);
        Assert.Equal(200, session.GetUnit("enemy_w0_s0").CurrentHp);
        Assert.Equal(65, session.GetUnit("hero_mage").CurrentMp);

        // Round 2: Cast ability_heal_pulse -> heals self (40 + MAG 20 * 5000 bps = 50) and dispels Poison via GAS!
        Assert.Contains(BattleTagIds.StateStatusPoison, session.GetUnit("hero_mage").ActiveTags);
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_mage", "ability_heal_pulse"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        Assert.DoesNotContain(BattleTagIds.StateStatusPoison, session.GetUnit("hero_mage").ActiveTags);
        HealResolvedEvent selfHeal = Assert.Single(session.LogicEvents.OfType<HealResolvedEvent>());
        Assert.Equal("ability_heal_pulse", selfHeal.SourceId);
        Assert.Equal(50, selfHeal.RawHealAmount);

        // Round 3: Cast ability_poison_strike -> delegates sustained DoT to GAS, ticks 10 dmg at round end!
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Ability("hero_mage", "ability_poison_strike", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
        session.ExecuteCurrentRound();

        BattleUnitSnapshot enemyAfterR3 = session.GetUnit("enemy_w0_s0");
        Assert.Contains(BattleTagIds.StateStatusPoison, enemyAfterR3.ActiveTags);
        Assert.Equal(190, enemyAfterR3.CurrentHp);
    }

    [Fact]
    public void MaxRoundsLimit_TerminatesCleanlyWithRoundLimitReached()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup tank = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_tank", slot: 0, hp: 500, maxHp: 500, def: 100, spd: 20);
        BattleEncounterSpec enc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(maxHp: 500, atk: 5, spd: 10);

        var session = new BattleSession(
            new RpgBattleSetup([tank], [], enc, 88UL),
            new BattleSessionOptions
            {
                GasCatalog = db.ToGasSpec(),
                MaxRounds = 2,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        for (int round = 1; round <= 2; round++)
        {
            Assert.Equal(BattleSessionPhase.Planning, session.Phase);
            Assert.Equal(round, session.CurrentRound);
            Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_tank"), out _));
            Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());
            session.ExecuteCurrentRound();
        }

        Assert.Equal(BattleSessionPhase.Ended, session.Phase);
        Assert.Equal(BattleOutcome.RoundLimitReached, session.Outcome);
        Assert.Equal(2, session.CurrentRound);
    }

    [Fact]
    public void GasDelegatedPeriodicExecuteOnApplicationDamage_TriggersStep5HpLossAndDefeatAndDirectorHooks()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec baseCatalog = db.ToGasSpec();
        AttributeSetDefinition combatAttrs = baseCatalog.GetAttributeSet(BattleAttributeIds.CombatDefaultAttributeSetId);

        // Custom effect: Durational periodic effect with ExecutePeriodicOnApplication = true dealing 40 HP damage immediately.
        var instantTickDot = new EffectDefinition(
            effectId: "effect_test_instant_tick_dot",
            durationType: EffectDurationType.Duration,
            durationSteps: 2,
            periodic: new EffectPeriodicSpec(
                periodSteps: 1,
                changes: [new EffectBaseValueChange(BattleAttributeIds.Hp, EffectMagnitude.Constant(-40))],
                executePeriodicOnApplication: true));
        var castInstantTickAbility = new AbilityDefinition(
            abilityId: "ability_test_instant_tick",
            targetEffects: ["effect_test_instant_tick_dot"]);

        // Custom ability with constant-magnitude SelfEffects instant heal (25 HP, no SetByCaller) + self-damage variant.
        var constSelfHealEffect = new EffectDefinition(
            effectId: "effect_test_const_self_heal",
            durationType: EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange(BattleAttributeIds.Hp, EffectMagnitude.Constant(25))]);
        var constSelfHealAbility = new AbilityDefinition(
            abilityId: "ability_test_const_self_heal",
            selfEffects: ["effect_test_const_self_heal"]);

        var selfRecoilEffect = new EffectDefinition(
            effectId: "effect_test_self_recoil",
            durationType: EffectDurationType.Instant,
            instantChanges: [new EffectBaseValueChange(BattleAttributeIds.Hp, EffectMagnitude.Constant(-50))]);
        var selfRecoilAbility = new AbilityDefinition(
            abilityId: "ability_test_self_recoil",
            selfEffects: ["effect_test_self_recoil"]);

        var registry = new GasDefinitionRegistry(
            effects: [instantTickDot, constSelfHealEffect, selfRecoilEffect],
            abilities: [castInstantTickAbility, constSelfHealAbility, selfRecoilAbility]);
        var customDef = new AbilitySystemDefinition(combatAttrs, registry: registry);

        var heroGas = new AbilitySystem("hero_tester", customDef);
        using (heroGas.BeginBatch())
        {
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.MaxHp, 100);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Hp, 40);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.MaxMp, 50);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Mp, 50);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Atk, 20);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Mag, 80); // High MAG to expose Constant vs MAG-scaled mismatch!
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Def, 10);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Spd, 30);
            heroGas.Attributes.SetBaseValue(BattleAttributeIds.Flee, 10);
        }

        var grantSrc = new GrantSource("test.innate", "Innate");
        heroGas.Abilities.GrantAbility("ability_test_instant_tick", grantSrc);
        heroGas.Abilities.GrantAbility("ability_test_const_self_heal", grantSrc);
        heroGas.Abilities.GrantAbility("ability_test_self_recoil", grantSrc);

        var heroSetup = new BattlePartyMemberSetup("hero_tester", "hero.name", 0, customDef, heroGas.ExportState());

        // Case 1: Periodic.ExecuteOnApplication damage kills enemy -> must emit UnitDefeatedEvent, fire OnUnitDefeated, and settle Victory with rewards!
        BattleEnemySpec fragileEnemy = BattleRulesTestFixtures.CreateEnemy("enemy_fragile", maxHp: 30, atk: 5, def: 0, spd: 5);
        var onDefeatBannerRule = new EncounterDirectorRuleSpec(
            "r_on_defeat",
            EncounterHook.OnUnitDefeated,
            priority: 10,
            once: true,
            conditions: [],
            actions: [new ShowBannerTextActionSpec("banner.dot_kill")]);
        var enc1 = new BattleEncounterSpec(
            "enc_periodic_app",
            "enc.name",
            "enc.desc",
            canEscape: true,
            recommendedLevel: 1,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, fragileEnemy, fragileEnemy.Level, fragileEnemy.DefaultAiPolicy)])],
            directorRules: [onDefeatBannerRule]);

        var session1 = new BattleSession(
            new RpgBattleSetup([heroSetup], [], enc1, 3001UL),
            new BattleSessionOptions
            {
                EnemyAbilitySystemDefinition = customDef,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(session1.TryPlanPartyCommand(BattleCommand.Ability("hero_tester", "ability_test_instant_tick", "enemy_w0_s0"), out _));
        Assert.Equal(BattlePlanError.None, session1.CommitRoundPlanning());
        session1.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Victory, session1.Outcome);
        Assert.Contains(session1.LogicEvents.OfType<UnitDefeatedEvent>(), e => e.UnitId == "enemy_w0_s0");
        Assert.Contains(session1.LogicEvents.OfType<DirectorRuleTriggeredEvent>(), e => e.RuleId == "r_on_defeat");
        Assert.Equal(fragileEnemy.ExpReward, session1.GetOutcomeSnapshot().ExpReward);

        // Case 2: ConstantMagnitude SelfEffects instant heal (25 HP) -> RawHealAmount must be 25 (matching GAS), NOT MAG-scaled 65!
        BattleEnemySpec dummyEnemy = BattleRulesTestFixtures.CreateEnemy("enemy_dummy", maxHp: 500, atk: 1, def: 0, spd: 5);
        var enc2 = new BattleEncounterSpec(
            "enc_const_self_heal",
            "enc.name",
            "enc.desc",
            canEscape: true,
            recommendedLevel: 1,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, dummyEnemy, dummyEnemy.Level, dummyEnemy.DefaultAiPolicy)])],
            directorRules: null);

        var session2 = new BattleSession(
            new RpgBattleSetup([heroSetup], [], enc2, 3002UL),
            new BattleSessionOptions
            {
                EnemyAbilitySystemDefinition = customDef,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(session2.TryPlanPartyCommand(BattleCommand.Ability("hero_tester", "ability_test_const_self_heal"), out _));
        Assert.Equal(BattlePlanError.None, session2.CommitRoundPlanning());
        session2.ExecuteCurrentRound();

        HealResolvedEvent healEvt = Assert.Single(session2.LogicEvents.OfType<HealResolvedEvent>());
        Assert.Equal(25, healEvt.RawHealAmount);
        Assert.Equal(25, healEvt.ActualHealAmount);
        Assert.Equal(40, healEvt.TargetHpBefore);
        Assert.Equal(65, healEvt.TargetHpAfter);

        // Case 3: SelfEffects self-damage kills caster -> must emit UnitDefeatedEvent and terminate in Defeat!
        var session3 = new BattleSession(
            new RpgBattleSetup([heroSetup], [], enc2, 3003UL),
            new BattleSessionOptions
            {
                EnemyAbilitySystemDefinition = customDef,
                FormulaOptions = BattleRulesTestFixtures.DeterministicFormulaOptions,
            });

        Assert.True(session3.TryPlanPartyCommand(BattleCommand.Ability("hero_tester", "ability_test_self_recoil"), out _));
        Assert.Equal(BattlePlanError.None, session3.CommitRoundPlanning());
        session3.ExecuteCurrentRound();

        Assert.Equal(BattleOutcome.Defeat, session3.Outcome);
        Assert.Contains(session3.LogicEvents.OfType<UnitDefeatedEvent>(), e => e.UnitId == "hero_tester");
    }
}
