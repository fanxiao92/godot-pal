using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.Simulation;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Simulation;

public sealed class BattleBatchStatisticsAndAnomaliesTests
{
    private static readonly BattleFormulaOptions DeterministicFormulaOptions = new()
    {
        BaseHitChanceBps = 10_000,
        MinHitChanceBps = 10_000,
        BaseCritChanceBps = 0,
        VarianceMinBps = 10_000,
        VarianceMaxBps = 10_000,
        BaseEscapeChanceBps = 10_000,
        MinEscapeChanceBps = 10_000,
        MaxEscapeChanceBps = 10_000,
    };

    [Fact]
    public void Run_ReachingMaxRoundsHardCap_TerminatesGracefullyAndRecordsAllRunsInTimeoutAnomalies()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_turtle", slot: 0, hp: 300, maxHp: 300, mp: 100, maxMp: 100,
            atk: 20, mag: 20, def: 20, spd: 20);
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_turtle", maxHp: 300, atk: 20, def: 20, spd: 15);
        BattleEncounterSpec encounter = CreateSingleWaveEncounter("enc_timeout_stall", enemy, canEscape: true);

        var setup = new RpgBattleSetup([hero], itemStock: null, encounter, battleSeed: 777UL);
        var defendOnly = new DefendOnlyDecisionProvider();

        BattleBatchReport report = BattleBatchSimulator.Run(
            setup,
            masterSeed: 2026089510UL,
            new BattleBatchOptions
            {
                RunCount = 6,
                MaxDegreeOfParallelism = 4,
                MaxRounds = 5,
                TopKOutliers = 3,
                GasCatalog = gasCatalog,
                PartyDecisionProvider = defendOnly,
                EnemyDecisionProvider = defendOnly,
                FormulaOptions = DeterministicFormulaOptions,
            });

        Assert.Equal(6, report.TotalRuns);
        Assert.Equal(0, report.VictoryCount);
        Assert.Equal(0, report.DefeatCount);
        Assert.Equal(0, report.EscapedCount);
        Assert.Equal(6, report.RoundLimitReachedCount);

        Assert.Equal(0.0, report.WinRate);
        Assert.Equal(0.0, report.DefeatRate);
        Assert.Equal(0.0, report.EscapeRate);
        Assert.Equal(1.0, report.TimeoutRate);

        Assert.Equal(new BattleRoundDistribution(Min: 5, Median: 5.0, P90: 5.0, Max: 5, Average: 5.0), report.RoundDistribution);
        Assert.Equal(0.0, report.VictoryAverageRemainingPartyHpPercent);
        Assert.Equal(0.0, report.VictoryAverageRemainingPartyMpPercent);
        Assert.Equal(0, report.TotalAbilityUses);
        Assert.Empty(report.AbilityUsageStats);
        Assert.Equal(0, report.TotalItemUses);
        Assert.Empty(report.ItemUsageStats);

        // All 6 runs appear in TimeoutAnomalies in ascending RunIndex order and NOT in UnexpectedOutcomeAnomalies.
        Assert.Equal(6, report.TimeoutAnomalies.Count);
        Assert.Empty(report.UnexpectedOutcomeAnomalies);
        for (int i = 0; i < 6; i++)
        {
            BattleBatchAnomalyEntry entry = report.TimeoutAnomalies[i];
            Assert.Equal(i, entry.RunIndex);
            Assert.Equal(BattleBatchSimulator.DeriveBattleSeed(2026089510UL, i), entry.BattleSeed);
            Assert.Equal(BattleBatchAnomalyReason.RoundLimitReached, entry.Reason);
            Assert.Equal(5, entry.Rounds);
            Assert.Equal(BattleOutcome.RoundLimitReached, entry.Outcome);
        }

        // Ties in Top-K outliers break deterministically by RunIndex ascending.
        Assert.Equal(3, report.LongestRoundOutliers.Count);
        Assert.Equal([0, 1, 2], report.LongestRoundOutliers.Select(static e => e.RunIndex).ToArray());
        Assert.All(report.LongestRoundOutliers, static e => Assert.Equal(BattleBatchAnomalyReason.LongestRoundsOutlier, e.Reason));

        Assert.Equal(3, report.ShortestRoundOutliers.Count);
        Assert.Equal([0, 1, 2], report.ShortestRoundOutliers.Select(static e => e.RunIndex).ToArray());
        Assert.All(report.ShortestRoundOutliers, static e => Assert.Equal(BattleBatchAnomalyReason.ShortestRoundsOutlier, e.Reason));
    }

    [Fact]
    public void Run_ControlledMixedOutcomesFixture_ComputesExactRatesPercentilesResidualResourcesUsageAndAnomalies()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();

        // Hero: MaxHP=200, MaxMP=100, ATK=150, MAG=150, DEF=0, SPD=50 (always acts first).
        // ability_firebolt costs 12 MP (from committed tabledata) and one-shots 50 HP enemy.
        // item_healing_herb heals 40 HP (effect_heal_pulse).
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_test", slot: 0, hp: 200, maxHp: 200, mp: 100, maxMp: 100,
            atk: 150, mag: 150, def: 0, spd: 50,
            abilityIds: ["ability_firebolt", "ability_poison_strike"]);

        // Enemy: MaxHP=50, ATK=80, DEF=0, SPD=10.
        // Against defending hero (DEF=0, Defending halves damage): 80 / 2 = 40 dmg per hit.
        // Against non-defending hero: 80 dmg per hit (or 150 if enemy has high ATK).
        // Use ATK=100 so:
        // - Defending hero takes 50 dmg (survives 3 rounds, or heals 40 back).
        // - Route D (Defeat): enemy uses attack while hero uses poison_strike? Better: let enemy deal 200 dmg when hero defends?
        // Simpler: Enemy ATK=200.
        // - Route A (Quick Victory, 1 round): Hero casts ability_firebolt (12 MP) -> kills enemy immediately! HP=200/200 (100%), MP=88/100 (88%).
        // - Route B (Item+Ability Victory, 3 rounds):
        //   R1: Hero defends -> enemy deals 100 dmg (HP=100/200).
        //   R2: Hero uses item_healing_herb (+40 HP -> 140/200) -> enemy doesn't defend-halve? Wait, R2 hero didn't defend so enemy deals 200 -> dead!
        // Let's set Enemy ATK=120, Hero MaxHP=200:
        // - Defend hit = 60 dmg; Normal hit = 120 dmg.
        // - Route A (Quick Victory, 1 round): R1 Hero casts ability_firebolt -> kills enemy before enemy acts! HP=200/200 (100%), MP=88/100 (88%), firebolt x1.
        // - Route B (Item+Skill Victory, 2 rounds):
        //   R1: Hero uses item_healing_herb (at full HP, still consumes 1 herb!) -> Enemy hits for 120 (HP=80/200).
        //   R2: Hero casts ability_poison_strike (costs 8 MP -> 92/100, kills 50 HP enemy before enemy acts!) -> Victory in 2 rounds! HP=80/200 (40%), MP=92/100 (92%), herb x1, poison_strike x1.
        // - Route C (Defeat, 2 rounds):
        //   R1: Hero defends? No, if Hero doesn't defend (e.g. casts heal_pulse on self at full HP -> 0 net), Enemy hits 120 -> HP=80.
        //   R2: Enemy hits 120 -> HP=0 -> Defeat in 2 rounds! (Or R1/R2 Hero defends -> 60 dmg/round -> R4 HP=0 -> Defeat in 4 rounds, wait let's check!)
        //   Even cleaner: Enemy ATK=100, Hero MaxHP=200:
        //   - Normal hit = 100 dmg (2 rounds to kill hero!).
        //   - Defend hit = 50 dmg (4 rounds to kill hero!).
        //   - Route 0 (Quick Victory, 1 round): R1 Hero casts ability_firebolt -> kills 50 HP enemy! HP=200/200 (100%), MP=88/100 (88%).
        //   - Route 1 (Item + Poison Strike Victory, 2 rounds):
        //     R1: Hero uses item_healing_herb -> Enemy hits for 100 (HP=100/200).
        //     R2: Hero casts ability_poison_strike -> kills enemy before enemy acts! HP=100/200 (50%), MP=92/100 (92%).
        //   - Route 2 (Escape, 1 round): R1 Hero escapes (100% escape chance) -> Escaped in 1 round!
        //   - Route 3 (Defeat, 3 rounds):
        //     R1: Hero uses item_healing_herb (at full) -> Enemy hits 100 (HP=100).
        //     R2: Hero uses item_healing_herb (+40 -> 140) -> Enemy hits 100 (HP=40).
        //     R3: Hero uses item_healing_herb (+40 -> 80) -> Enemy hits 100 (HP=0) -> Defeat in 3 rounds!
        //   - Route 4 (Timeout, MaxRounds = 4):
        //     Hero defends every round (Enemy is also scripted by SeedRouteProvider to defend on Route 4) -> RoundLimitReached in 4 rounds!
        BattleEnemySpec enemy = BattleRulesTestFixtures.CreateEnemy(
            enemyId: "enemy_controlled", maxHp: 50, atk: 100, def: 0, spd: 10);
        BattleEncounterSpec encounter = CreateSingleWaveEncounter("enc_controlled_mixed", enemy, canEscape: true);

        var setup = new RpgBattleSetup(
            [hero],
            [new BattleItemStockEntry("item_healing_herb", 5, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            encounter,
            battleSeed: 1UL);

        const ulong masterSeed = 2026089520UL;
        const int runCount = 5;

        // Assign exact route per derived seed so we have 5 completely known hand-computed ground-truth runs:
        // Run 0 -> Route 0 (Victory, 1 round, HP 200/200=100%, MP 85/100=85%, ability_firebolt x1)
        // Run 1 -> Route 1 (Victory, 2 rounds, HP 100/200=50%, MP 75/100=75%, ability_poison_strike x1 + ability_firebolt x1)
        // Run 2 -> Route 2 (Escaped, 1 round, no abilities/items)
        // Run 3 -> Route 3 (Defeat, 3 rounds, item_healing_herb x3)
        // Run 4 -> Route 4 (RoundLimitReached, 4 rounds, no abilities/items)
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

        var partyProvider = new ScriptedRouteDecisionProvider(routeByRandomState, isEnemy: false);
        var enemyProvider = new ScriptedRouteDecisionProvider(routeByRandomState, isEnemy: true);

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
                FormulaOptions = DeterministicFormulaOptions,
            });

        // Ground-truth outcome counts & rates:
        // 2 Victory (0.4), 1 Defeat (0.2), 1 Escaped (0.2), 1 RoundLimitReached (0.2)
        Assert.Equal(5, report.TotalRuns);
        Assert.Equal(2, report.VictoryCount);
        Assert.Equal(1, report.DefeatCount);
        Assert.Equal(1, report.EscapedCount);
        Assert.Equal(1, report.RoundLimitReachedCount);

        Assert.Equal(0.4, report.WinRate, precision: 12);
        Assert.Equal(0.2, report.DefeatRate, precision: 12);
        Assert.Equal(0.2, report.EscapeRate, precision: 12);
        Assert.Equal(0.2, report.TimeoutRate, precision: 12);

        // Ground-truth rounds = [1, 2, 1, 3, 4] -> sorted = [1, 1, 2, 3, 4]
        // Min=1, Median=2.0, P90=sorted[ceil(4.5)-1]=sorted[4]=4.0, Max=4, Average=11/5=2.2
        Assert.Equal(1, report.RoundDistribution.Min);
        Assert.Equal(2.0, report.RoundDistribution.Median, precision: 12);
        Assert.Equal(4.0, report.RoundDistribution.P90, precision: 12);
        Assert.Equal(4, report.RoundDistribution.Max);
        Assert.Equal(2.2, report.RoundDistribution.Average, precision: 12);

        // Ground-truth victory residual resources:
        // Run 0: HP=200/200 (100%), MP=85/100 (85%)
        // Run 1: HP=100/200 (50%),  MP=75/100 (75%)
        // Average HP% = (100 + 50) / 2 = 75.0%, Average MP% = (85 + 75) / 2 = 80.0%
        Assert.Equal(75.0, report.VictoryAverageRemainingPartyHpPercent, precision: 12);
        Assert.Equal(80.0, report.VictoryAverageRemainingPartyMpPercent, precision: 12);

        // Ground-truth ability usage (Ordinal sorted): ability_firebolt x2 (2/3), ability_poison_strike x1 (1/3)
        Assert.Equal(3, report.TotalAbilityUses);
        Assert.Equal(2, report.AbilityUsageStats.Count);
        Assert.Equal("ability_firebolt", report.AbilityUsageStats[0].Id);
        Assert.Equal(2, report.AbilityUsageStats[0].UsageCount);
        Assert.Equal(2.0 / 3.0, report.AbilityUsageStats[0].UsageRate, precision: 12);
        Assert.Equal("ability_poison_strike", report.AbilityUsageStats[1].Id);
        Assert.Equal(1, report.AbilityUsageStats[1].UsageCount);
        Assert.Equal(1.0 / 3.0, report.AbilityUsageStats[1].UsageRate, precision: 12);

        // Ground-truth item usage (Ordinal sorted): item_healing_herb x3 (1.0)
        Assert.Equal(3, report.TotalItemUses);
        BattleUsageStatEntry herbStat = Assert.Single(report.ItemUsageStats);
        Assert.Equal(new BattleUsageStatEntry("item_healing_herb", 3, 1.0), herbStat);

        // Ground-truth three anomaly/outlier lists:
        // (a) Timeouts: [Run 4]
        BattleBatchAnomalyEntry timeout = Assert.Single(report.TimeoutAnomalies);
        Assert.Equal(4, timeout.RunIndex);
        Assert.Equal(BattleBatchAnomalyReason.RoundLimitReached, timeout.Reason);
        Assert.Equal(4, timeout.Rounds);
        Assert.Equal(BattleOutcome.RoundLimitReached, timeout.Outcome);

        // (b) Unexpected outcomes (non-timeout, != Victory): [Run 2 (Escaped), Run 3 (Defeat)]
        Assert.Equal(2, report.UnexpectedOutcomeAnomalies.Count);
        Assert.Equal(2, report.UnexpectedOutcomeAnomalies[0].RunIndex);
        Assert.Equal(BattleOutcome.Escaped, report.UnexpectedOutcomeAnomalies[0].Outcome);
        Assert.Equal(BattleBatchAnomalyReason.UnexpectedOutcome, report.UnexpectedOutcomeAnomalies[0].Reason);
        Assert.Equal(3, report.UnexpectedOutcomeAnomalies[1].RunIndex);
        Assert.Equal(BattleOutcome.Defeat, report.UnexpectedOutcomeAnomalies[1].Outcome);
        Assert.Equal(BattleBatchAnomalyReason.UnexpectedOutcome, report.UnexpectedOutcomeAnomalies[1].Reason);

        // (c) Top-2 Longest: [Run 4 (4 rounds), Run 3 (3 rounds)]
        Assert.Equal(2, report.LongestRoundOutliers.Count);
        Assert.Equal(4, report.LongestRoundOutliers[0].RunIndex);
        Assert.Equal(4, report.LongestRoundOutliers[0].Rounds);
        Assert.Equal(3, report.LongestRoundOutliers[1].RunIndex);
        Assert.Equal(3, report.LongestRoundOutliers[1].Rounds);

        // (c) Top-2 Shortest: [Run 0 (1 round), Run 2 (1 round)] — tied at 1 round, broken by RunIndex ascending!
        Assert.Equal(2, report.ShortestRoundOutliers.Count);
        Assert.Equal(0, report.ShortestRoundOutliers[0].RunIndex);
        Assert.Equal(1, report.ShortestRoundOutliers[0].Rounds);
        Assert.Equal(2, report.ShortestRoundOutliers[1].RunIndex);
        Assert.Equal(1, report.ShortestRoundOutliers[1].Rounds);

        // Also verify custom ExpectedOutcome (Defeat) and even-count Median ([1, 2, 1, 3] -> sorted [1, 1, 2, 3], Median = 1.5).
        BattleBatchReport customExpectedReport = BattleBatchSimulator.Run(
            setup,
            masterSeed,
            new BattleBatchOptions
            {
                RunCount = 4,
                MaxDegreeOfParallelism = 2,
                MaxRounds = 4,
                TopKOutliers = 2,
                ExpectedOutcome = BattleOutcome.Defeat,
                GasCatalog = gasCatalog,
                PartyDecisionProvider = partyProvider,
                EnemyDecisionProvider = enemyProvider,
                FormulaOptions = DeterministicFormulaOptions,
            });

        Assert.Equal(1.5, customExpectedReport.RoundDistribution.Median, precision: 12);
        Assert.Equal(3.0, customExpectedReport.RoundDistribution.P90, precision: 12);
        Assert.Empty(customExpectedReport.TimeoutAnomalies);
        // Runs 0 (Victory), 1 (Victory), 2 (Escaped) differ from ExpectedOutcome.Defeat; Run 3 (Defeat) is expected!
        Assert.Equal([0, 1, 2], customExpectedReport.UnexpectedOutcomeAnomalies.Select(static e => e.RunIndex).ToArray());
    }

    [Fact]
    public void Run_CommittedStrongholdGauntlet_ProducesConsistentMultiWaveBossStatistics()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        GasCatalogSpec gasCatalog = db.ToGasSpec();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec gauntlet = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

        BattlePartyMemberSetup vanguard = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_vanguard", slot: 0, hp: 500, maxHp: 500, mp: 120, maxMp: 120,
            atk: 90, mag: 45, def: 26, spd: 32,
            abilityIds: ["ability_firebolt", "ability_heal_pulse"]);
        BattlePartyMemberSetup mage = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_mage", slot: 1, hp: 420, maxHp: 420, mp: 140, maxMp: 140,
            atk: 65, mag: 80, def: 20, spd: 28,
            abilityIds: ["ability_firebolt", "ability_poison_strike"]);

        var setup = new RpgBattleSetup(
            [vanguard, mage],
            [new BattleItemStockEntry("item_healing_herb", 3, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            gauntlet,
            battleSeed: 2026089530UL);

        BattleBatchReport report = BattleBatchSimulator.Run(
            setup,
            new BattleBatchOptions
            {
                RunCount = 20,
                MaxDegreeOfParallelism = 4,
                MaxRounds = 35,
                TopKOutliers = 3,
                GasCatalog = gasCatalog,
                EncounterCatalog = encounterCatalog,
                AiOptions = new DeterministicBattleAiOptions
                {
                    FallbackPolicy = DeterministicBattleAiOptions.DefaultPartyAutoPolicy,
                    AllowPartyHealingItemUsage = true,
                },
            });

        Assert.Equal("encounter_stronghold_gauntlet", report.EncounterId);
        Assert.Equal(2026089530UL, report.MasterSeed);
        Assert.Equal(20, report.TotalRuns);
        Assert.Equal(
            20,
            report.VictoryCount + report.DefeatCount + report.EscapedCount + report.RoundLimitReachedCount);
        Assert.Equal(1.0, report.WinRate + report.DefeatRate + report.EscapeRate + report.TimeoutRate, precision: 12);

        // Director rules must have executed in LogicOnly hot path on every single run.
        Assert.All(report.Runs, static r => Assert.True(r.DirectorTriggerCount > 0));

        // Round distribution invariants.
        Assert.True(report.RoundDistribution.Min >= 1);
        Assert.True(report.RoundDistribution.Min <= report.RoundDistribution.Median);
        Assert.True(report.RoundDistribution.Median <= report.RoundDistribution.P90);
        Assert.True(report.RoundDistribution.P90 <= report.RoundDistribution.Max);
        Assert.True(report.RoundDistribution.Max <= report.MaxRounds);
        Assert.True(report.RoundDistribution.Average >= report.RoundDistribution.Min);
        Assert.True(report.RoundDistribution.Average <= report.RoundDistribution.Max);

        // Abilities used must be Ordinal sorted and rates sum to 1.0.
        Assert.True(report.TotalAbilityUses > 0);
        Assert.NotEmpty(report.AbilityUsageStats);
        Assert.Equal(report.TotalAbilityUses, report.AbilityUsageStats.Sum(static s => s.UsageCount));
        Assert.Equal(1.0, report.AbilityUsageStats.Sum(static s => s.UsageRate), precision: 12);
        for (int i = 1; i < report.AbilityUsageStats.Count; i++)
        {
            Assert.True(
                StringComparer.Ordinal.Compare(report.AbilityUsageStats[i - 1].Id, report.AbilityUsageStats[i].Id) < 0);
        }

        if (report.TotalItemUses > 0)
        {
            Assert.Equal(report.TotalItemUses, report.ItemUsageStats.Sum(static s => s.UsageCount));
            Assert.Equal(1.0, report.ItemUsageStats.Sum(static s => s.UsageRate), precision: 12);
        }

        if (report.VictoryCount > 0)
        {
            Assert.True(report.VictoryAverageRemainingPartyHpPercent is > 0.0 and <= 100.0);
            Assert.True(report.VictoryAverageRemainingPartyMpPercent is >= 0.0 and <= 100.0);
        }

        // Outlier ordering & tie-breaking checks.
        Assert.Equal(3, report.LongestRoundOutliers.Count);
        Assert.Equal(3, report.ShortestRoundOutliers.Count);
        for (int i = 1; i < report.LongestRoundOutliers.Count; i++)
        {
            BattleBatchAnomalyEntry prev = report.LongestRoundOutliers[i - 1];
            BattleBatchAnomalyEntry curr = report.LongestRoundOutliers[i];
            Assert.True(prev.Rounds > curr.Rounds || (prev.Rounds == curr.Rounds && prev.RunIndex < curr.RunIndex));
        }

        for (int i = 1; i < report.ShortestRoundOutliers.Count; i++)
        {
            BattleBatchAnomalyEntry prev = report.ShortestRoundOutliers[i - 1];
            BattleBatchAnomalyEntry curr = report.ShortestRoundOutliers[i];
            Assert.True(prev.Rounds < curr.Rounds || (prev.Rounds == curr.Rounds && prev.RunIndex < curr.RunIndex));
        }
    }

    private static BattleEncounterSpec CreateSingleWaveEncounter(
        string encounterId,
        BattleEnemySpec enemy,
        bool canEscape)
    {
        var wave = new EncounterWaveSpec(
            0,
            [new EncounterEnemyPlacementSpec(0, enemy, enemy.Level, enemy.DefaultAiPolicy)]);

        return new BattleEncounterSpec(
            encounterId,
            $"{encounterId}.name",
            $"{encounterId}.desc",
            canEscape: canEscape,
            recommendedLevel: 1,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: null,
            waves: [wave],
            directorRules: null);
    }

    private sealed class DefendOnlyDecisionProvider : IBattleDecisionProvider
    {
        public BattleCommand DecideCommand(BattleSnapshotView snapshot, string actorUnitId, BattleRandom random)
            => BattleCommand.Defend(actorUnitId);
    }

    private sealed class ScriptedRouteDecisionProvider : IBattleDecisionProvider
    {
        private readonly IReadOnlyDictionary<ulong, int> _routeBySeed;
        private readonly bool _isEnemy;

        public ScriptedRouteDecisionProvider(IReadOnlyDictionary<ulong, int> routeBySeed, bool isEnemy)
        {
            _routeBySeed = routeBySeed;
            _isEnemy = isEnemy;
        }

        public BattleCommand DecideCommand(BattleSnapshotView snapshot, string actorUnitId, BattleRandom random)
        {
            // Determine the route without mutating shared state.
            // Because DeterministicFormulaOptions has 100% hit, 0% crit, 100% variance, 100% escape,
            // BattleRandom.State is never consumed during Round 1..N except if someone calls it;
            // so random.State stays equal to the run's BattleSeed throughout the battle!
            int route = _routeBySeed[random.State];

            if (_isEnemy)
            {
                return route == 4
                    ? BattleCommand.Defend(actorUnitId)
                    : BattleCommand.Attack(actorUnitId, "hero_test");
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
