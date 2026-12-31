using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.AI;

public sealed class BattleSnapshotAndProviderTests
{
    [Fact]
    public void CreateSnapshotView_ExposesReadOnlyBattlefieldAbilitiesAndItemStock_AndRemainsImmutableAfterMutation()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db,
            "hero_1",
            slot: 0,
            hp: 90,
            maxHp: 100,
            mp: 15, // Enough for ability_firebolt (15) & ability_poison_strike (10), NOT enough for ability_heal_pulse (20)
            maxMp: 50,
            atk: 25,
            mag: 18,
            def: 12,
            spd: 20,
            abilityIds: ["ability_heal_pulse", "ability_poison_strike", "ability_firebolt"]);

        BattleEncounterSpec encounter = BattleRulesTestFixtures.CreateSingleEnemyEncounter(
            maxHp: 120,
            atk: 14,
            def: 6,
            spd: 10,
            battlefieldRuleTags: [BattleTagIds.BattleRuleBossEncounter]);

        var setup = new RpgBattleSetup(
            [hero],
            [new BattleItemStockEntry("item_heal_herb", 1, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            encounter,
            battleSeed: 101UL);

        var session = new BattleSession(setup, new BattleSessionOptions { GasCatalog = gasCatalog });

        BattleSnapshotView beforePlan = session.CreateSnapshotView();

        Assert.Equal("enc_test", beforePlan.EncounterId);
        Assert.Equal(1, beforePlan.CurrentRound);
        Assert.Equal(0, beforePlan.CurrentWaveIndex);
        Assert.Equal(1, beforePlan.TotalWaveCount);
        Assert.True(beforePlan.CanEscape);
        Assert.True(beforePlan.HasBattlefieldRuleTag(BattleTagIds.BattleRuleBossEncounter));
        Assert.Single(beforePlan.PartyUnits);
        Assert.Single(beforePlan.EnemyUnits);

        BattleUnitView heroView = beforePlan.GetUnit("hero_1");
        Assert.Equal(90, heroView.CurrentHp);
        Assert.Equal(15, heroView.CurrentMp);
        Assert.Equal(90, heroView.HpPercent);

        // GrantedAbilities must be sorted deterministically by ordinal AbilityId.
        Assert.Equal(
            ["ability_firebolt", "ability_heal_pulse", "ability_poison_strike"],
            heroView.GrantedAbilities.Select(static a => a.AbilityId).ToArray());

        // UsableAbilities must be strictly filtered by GAS CanActivateAbility (MP=15 excludes ability_heal_pulse cost=20).
        Assert.Equal(
            ["ability_firebolt", "ability_poison_strike"],
            heroView.UsableAbilities.Select(static a => a.AbilityId).ToArray());

        BattleAbilityCandidateView healCandidate = heroView.GrantedAbilities.Single(static a => a.AbilityId == "ability_heal_pulse");
        Assert.False(healCandidate.CanActivate);
        Assert.Equal(20, healCandidate.MpCost);
        Assert.Equal(BattleAbilityTargetKind.Self, healCandidate.TargetKind);
        Assert.Equal(BattleAbilityCategory.Heal, healCandidate.Category);

        Assert.Single(beforePlan.ItemStocks);
        Assert.Equal(1, beforePlan.ItemStocks[0].AvailableCount);

        // Mutate session via planning an item (soft reservation) and executing a round.
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Item("hero_1", "item_heal_herb", "hero_1"), out BattlePlanError err));
        Assert.Equal(BattlePlanError.None, err);

        BattleSnapshotView afterReserve = session.CreateSnapshotView();
        Assert.Equal(0, afterReserve.ItemStocks[0].AvailableCount);
        Assert.Equal(1, afterReserve.ItemStocks[0].ReservedCount);

        // Prior snapshot remains completely unaffected (immutable value snapshot).
        Assert.Equal(1, beforePlan.ItemStocks[0].AvailableCount);
        Assert.Equal(0, beforePlan.ItemStocks[0].ReservedCount);
    }

    [Fact]
    public void CustomEnemyDecisionProvider_IsInvokedJustInTimeAndControlsEnemyAction()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup heroA = BattleRulesTestFixtures.CreatePartyMember(db, "hero_a", slot: 0, hp: 100, maxHp: 100, spd: 20);
        BattlePartyMemberSetup heroB = BattleRulesTestFixtures.CreatePartyMember(db, "hero_b", slot: 1, hp: 100, maxHp: 100, spd: 18);

        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_mage",
            maxHp: 200,
            maxMp: 50,
            atk: 10,
            mag: 20,
            spd: 10,
            abilityIds: ["ability_firebolt"]);

        var encounter = new BattleEncounterSpec(
            "enc_custom_ai",
            "enc.name",
            "enc.desc",
            canEscape: true,
            recommendedLevel: 2,
            backdropResPath: "res://bg.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, 2, enemy.DefaultAiPolicy)])]);

        var setup = new RpgBattleSetup([heroA, heroB], null, encounter, battleSeed: 202UL);

        var observedRounds = new List<int>();
        var customProvider = new StubDecisionProvider((snapshot, actorId, _) =>
        {
            observedRounds.Add(snapshot.CurrentRound);
            return BattleCommand.Ability(actorId, "ability_firebolt", "hero_b");
        });

        var session = new BattleSession(setup, new BattleSessionOptions
        {
            GasCatalog = gasCatalog,
            EnemyDecisionProvider = customProvider,
        });

        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_a"), out _));
        Assert.True(session.TryPlanPartyCommand(BattleCommand.Defend("hero_b"), out _));
        Assert.Equal(BattlePlanError.None, session.CommitRoundPlanning());

        // Provider must NOT be called before enemy slot executes.
        Assert.Empty(observedRounds);

        session.ExecuteCurrentRound();

        Assert.Equal([1], observedRounds);
        ActionStartedEvent enemyAction = session.LogicEvents
            .OfType<ActionStartedEvent>()
            .Single(e => e.ActorUnitId == "enemy_w0_s0");
        Assert.Equal(BattleCommandKind.Ability, enemyAction.Command.Kind);
        Assert.Equal("ability_firebolt", enemyAction.Command.AbilityId);
        Assert.Equal(["hero_b"], enemyAction.Command.TargetUnitIds);
    }

    private sealed class StubDecisionProvider(Func<BattleSnapshotView, string, BattleRandom, BattleCommand> selector)
        : IBattleDecisionProvider
    {
        public BattleCommand DecideCommand(BattleSnapshotView snapshot, string actorUnitId, BattleRandom random)
            => selector(snapshot, actorUnitId, random);
    }
}
