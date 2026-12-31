using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Rules;

public sealed class BattleSessionItemReservationTests
{
    private static readonly BattleFormulaOptions DeterministicFormulaOptions = new()
    {
        BaseHitChanceBps = 10_000,
        BaseCritChanceBps = 0,
        SpeedCritFactorBps = 0,
        VarianceMinBps = 10_000,
        VarianceMaxBps = 10_000,
    };

    [Fact]
    public void LastHealingHerb_ContentionReplaceCancelAndSingleDeduction_WorksEndToEnd()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup hero1 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_1", slot: 0, hp: 50, maxHp: 100, spd: 30);
        BattlePartyMemberSetup hero2 = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_2", slot: 1, hp: 60, maxHp: 100, spd: 20);
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 200, atk: 5, def: 5, spd: 5);

        var stock = new[]
        {
            new BattleItemStockEntry("item_healing_herb", Quantity: 1, IsBattleUsable: true, UseEffectId: "effect_heal_pulse"),
        };
        var setup = new RpgBattleSetup([hero1, hero2], stock, encounter, battleSeed: 101UL);
        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = db.ToGasSpec(),
            FormulaOptions = DeterministicFormulaOptions,
        });

        Assert.Equal(BattleSessionPhase.Planning, session.Phase);
        Assert.Equal(1, session.GetRemainingItemCount("item_healing_herb"));
        Assert.Equal(0, session.GetReservedItemCount("item_healing_herb"));
        Assert.Equal(1, session.GetAvailableItemCount("item_healing_herb"));

        // Hero 1 plans the last herb -> soft reservation increments, real stock untouched
        Assert.True(session.TryPlanPartyCommand(
            BattleCommand.Item("hero_1", "item_healing_herb", "hero_1"),
            out BattlePlanError err1));
        Assert.Equal(BattlePlanError.None, err1);
        Assert.Equal(1, session.GetRemainingItemCount("item_healing_herb"));
        Assert.Equal(1, session.GetReservedItemCount("item_healing_herb"));
        Assert.Equal(0, session.GetAvailableItemCount("item_healing_herb"));
        Assert.Equal(1, setup.ItemStock[0].Quantity);

        // Hero 2 competes for the last herb -> rejected immediately in planning
        Assert.False(session.TryPlanPartyCommand(
            BattleCommand.Item("hero_2", "item_healing_herb", "hero_2"),
            out BattlePlanError err2));
        Assert.Equal(BattlePlanError.InsufficientAvailableItemStock, err2);
        Assert.Equal(1, session.GetReservedItemCount("item_healing_herb"));
        Assert.Equal(0, session.GetAvailableItemCount("item_healing_herb"));

        // Hero 1 retargets the same item to hero_2 -> succeeds without false self-blocking
        Assert.True(session.TryPlanPartyCommand(
            BattleCommand.Item("hero_1", "item_healing_herb", "hero_2"),
            out BattlePlanError errRetarget));
        Assert.Equal(BattlePlanError.None, errRetarget);
        Assert.Equal(1, session.GetReservedItemCount("item_healing_herb"));

        // Hero 1 cancels plan -> soft reservation immediately released
        Assert.True(session.CancelPlannedCommand("hero_1"));
        Assert.Equal(0, session.GetReservedItemCount("item_healing_herb"));
        Assert.Equal(1, session.GetAvailableItemCount("item_healing_herb"));

        // Hero 2 can now legally claim the last herb
        Assert.True(session.TryPlanPartyCommand(
            BattleCommand.Item("hero_2", "item_healing_herb", "hero_1"),
            out BattlePlanError errClaim));
        Assert.Equal(BattlePlanError.None, errClaim);
        Assert.Equal(1, session.GetReservedItemCount("item_healing_herb"));

        // Hero 1 plans Defend, then commit & execute round
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        session.ExecuteCurrentRound();

        // Real stock deducted strictly once, reservation fully released, hero_1 healed by 40 (50 -> 90)
        Assert.Equal(0, session.GetRemainingItemCount("item_healing_herb"));
        Assert.Equal(0, session.GetReservedItemCount("item_healing_herb"));
        Assert.Equal(0, session.GetAvailableItemCount("item_healing_herb"));
        Assert.Equal(1, setup.ItemStock[0].Quantity);

        // Hero 1 healed 50 -> 90 by herb before enemy (SPD 5) acts; enemy AI (LowestHp) reads live state and targets hero_2 (HP 60 -> 59).
        var healEvent = Assert.Single(session.LogicEvents.OfType<HealResolvedEvent>());
        Assert.Equal("hero_1", healEvent.TargetUnitId);
        Assert.Equal(40, healEvent.ActualHealAmount);
        Assert.Equal(50, healEvent.TargetHpBefore);
        Assert.Equal(90, healEvent.TargetHpAfter);

        BattleUnitSnapshot hero1After = session.GetUnit("hero_1");
        BattleUnitSnapshot hero2After = session.GetUnit("hero_2");
        Assert.Equal(90, hero1After.CurrentHp);
        Assert.Equal(59, hero2After.CurrentHp);

        var consumedEvents = session.LogicEvents.OfType<ItemConsumedEvent>().ToList();
        Assert.Single(consumedEvents);
        Assert.Equal("hero_2", consumedEvents[0].ActorUnitId);
        Assert.Equal("item_healing_herb", consumedEvents[0].ItemId);
        Assert.Equal(0, consumedEvents[0].RemainingCount);
    }

    [Fact]
    public void ItemPlanReplacedByNonItem_ImmediatelyReleasesSoftReservation()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup hero1 = BattleRulesTestFixtures.CreatePartyMember(db, "hero_1", slot: 0, hp: 50, maxHp: 100);
        BattlePartyMemberSetup hero2 = BattleRulesTestFixtures.CreatePartyMember(db, "hero_2", slot: 1, hp: 50, maxHp: 100);
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter();
        var stock = new[]
        {
            new BattleItemStockEntry("item_healing_herb", 1, true, "effect_heal_pulse"),
        };

        var session = new BattleSession(
            new RpgBattleSetup([hero1, hero2], stock, encounter, 202UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec() });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Item("hero_1", "item_healing_herb", "hero_1"), out _));
        Assert.Equal(1, session.GetReservedItemCount("item_healing_herb"));

        // Overwriting hero_1's item plan with Defend releases reservation immediately
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_1"), out _));
        Assert.Equal(0, session.GetReservedItemCount("item_healing_herb"));
        Assert.Equal(1, session.GetAvailableItemCount("item_healing_herb"));

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Item("hero_2", "item_healing_herb", "hero_2"), out _));
        Assert.Equal(1, session.GetReservedItemCount("item_healing_herb"));
    }

    [Fact]
    public void ItemExecution_WhenActorStunnedOrDefeatedBeforeTurn_ReleasesReservationWithoutDeductingStock()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();

        // Scenario A: Hero starts stunned -> planning accepts, execution skips and never deducts stock
        BattlePartyMemberSetup stunnedHero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_stunned", slot: 0, hp: 50, maxHp: 100, spd: 20, initialEffectIds: ["effect_stun_debuff"]);
        BattleEncounterSpec slowEnemyEnc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(maxHp: 200, atk: 5, spd: 5);
        var stockA = new[] { new BattleItemStockEntry("item_healing_herb", 1, true, "effect_heal_pulse") };

        var sessionA = new BattleSession(
            new RpgBattleSetup([stunnedHero], stockA, slowEnemyEnc, 303UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = DeterministicFormulaOptions });

        Assert.True(sessionA.TryPlanPartyCommand(BattleCommand.Item("hero_stunned", "item_healing_herb", "hero_stunned"), out _));
        Assert.Equal(1, sessionA.GetReservedItemCount("item_healing_herb"));
        Assert.Equal(BattlePlanError.None, sessionA.CommitRoundPlanning());
        sessionA.ExecuteCurrentRound();

        Assert.Equal(1, sessionA.GetRemainingItemCount("item_healing_herb"));
        Assert.Equal(0, sessionA.GetReservedItemCount("item_healing_herb"));
        Assert.Empty(sessionA.LogicEvents.OfType<ItemConsumedEvent>());
        Assert.Contains(
            sessionA.LogicEvents.OfType<ActionSkippedEvent>(),
            e => e.ActorUnitId == "hero_stunned");

        // Scenario B: Hero is killed by faster enemy before item slot executes -> reservation released, stock untouched
        BattlePartyMemberSetup fragileHero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_fragile", slot: 0, hp: 10, maxHp: 100, def: 0, spd: 5);
        BattlePartyMemberSetup tankHero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_tank", slot: 1, hp: 500, maxHp: 500, def: 0, spd: 4);
        BattleEncounterSpec fastKillerEnc = BattleRulesTestFixtures.CreateSingleEnemyEncounter(maxHp: 200, atk: 50, spd: 50);
        var stockB = new[] { new BattleItemStockEntry("item_healing_herb", 1, true, "effect_heal_pulse") };

        var sessionB = new BattleSession(
            new RpgBattleSetup([fragileHero, tankHero], stockB, fastKillerEnc, 404UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec(), FormulaOptions = DeterministicFormulaOptions });

        Assert.True(sessionB.TryPlanPartyCommand(BattleCommand.Item("hero_fragile", "item_healing_herb", "hero_fragile"), out _));
        Assert.True(sessionB.TryPlanPartyCommand(BattleCommand.Defend("hero_tank"), out _));
        Assert.Equal(BattlePlanError.None, sessionB.CommitRoundPlanning());
        sessionB.ExecuteCurrentRound();

        Assert.False(sessionB.GetUnit("hero_fragile").IsAlive);
        Assert.Equal(1, sessionB.GetRemainingItemCount("item_healing_herb"));
        Assert.Equal(0, sessionB.GetReservedItemCount("item_healing_herb"));
        Assert.Empty(sessionB.LogicEvents.OfType<ItemConsumedEvent>());
    }

    [Fact]
    public void ItemPlanning_WhenNoItemBattlefieldRuleActive_IsRejectedAndStockUntouched()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(db, "hero_1", slot: 0, hp: 50, maxHp: 100);
        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            battlefieldRuleTags: [BattleTagIds.BattleRuleNoItem]);
        var stock = new[] { new BattleItemStockEntry("item_healing_herb", 1, true, "effect_heal_pulse") };

        var session = new BattleSession(
            new RpgBattleSetup([hero], stock, encounter, 505UL),
            new BattleSessionOptions { GasCatalog = db.ToGasSpec() });

        Assert.False(session.TryPlanPartyCommand(
            BattleCommand.Item("hero_1", "item_healing_herb", "hero_1"),
            out BattlePlanError error));
        Assert.Equal(BattlePlanError.ItemsDisabledByBattlefieldRule, error);
        Assert.Equal(1, session.GetRemainingItemCount("item_healing_herb"));
        Assert.Equal(0, session.GetReservedItemCount("item_healing_herb"));
    }
}
