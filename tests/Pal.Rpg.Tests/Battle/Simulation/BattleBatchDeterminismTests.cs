using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.Simulation;
using Pal.Rpg.Tests.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Simulation;

public sealed class BattleBatchDeterminismTests
{
    [Fact]
    public void DeriveBattleSeed_MatchesCanonicalSplitMix64Formula_AndRejectsNegativeIndex()
    {
        const ulong masterSeed = 0x1234_5678_9ABC_DEF0UL;

        for (int i = 0; i < 16; i++)
        {
            ulong expected = BattleRandom.SplitMix64(masterSeed ^ BattleRandom.SplitMix64((ulong)i));
            ulong actual = BattleBatchSimulator.DeriveBattleSeed(masterSeed, i);
            Assert.Equal(expected, actual);
        }

        Assert.NotEqual(
            BattleBatchSimulator.DeriveBattleSeed(masterSeed, 0),
            BattleBatchSimulator.DeriveBattleSeed(masterSeed, 1));
        Assert.NotEqual(
            BattleBatchSimulator.DeriveBattleSeed(masterSeed, 0),
            BattleBatchSimulator.DeriveBattleSeed(masterSeed + 1, 0));

        Assert.Throws<ArgumentOutOfRangeException>(() => BattleBatchSimulator.DeriveBattleSeed(masterSeed, -1));
    }

    [Fact]
    public void RpgBattleSetup_WithBattleSeed_PreservesFrozenDataAndReplacesSeedOnly()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec encounter = encounterCatalog.GetEncounter("encounter_stronghold_gauntlet");

        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_vanguard", slot: 0, hp: 500, maxHp: 500, mp: 100, maxMp: 100,
            atk: 120, mag: 50, def: 30, spd: 30, abilityIds: ["ability_firebolt"]);
        var items = new[] { new BattleItemStockEntry("item_healing_herb", 2, true, "effect_heal_pulse") };
        var original = new RpgBattleSetup([hero], items, encounter, battleSeed: 42UL, ["Battle.Rule.NoEscape"]);

        RpgBattleSetup derived = original.WithBattleSeed(9999UL);

        Assert.NotSame(original, derived);
        Assert.Equal(42UL, original.BattleSeed);
        Assert.Equal(9999UL, derived.BattleSeed);
        Assert.Same(original.Encounter, derived.Encounter);
        Assert.Equal(original.PartyMembers.Count, derived.PartyMembers.Count);
        Assert.Same(original.PartyMembers[0], derived.PartyMembers[0]);
        Assert.Equal(original.ItemStock.Count, derived.ItemStock.Count);
        Assert.Equal(original.AdditionalBattlefieldRuleTags, derived.AdditionalBattlefieldRuleTags);
    }

    [Fact]
    public void Run_SameMasterSeedAcrossParallelismLevelsAndRepeatedRuns_ProducesBitIdenticalReports()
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

        const ulong masterSeed = 2026089501UL;
        const int runCount = 24;

        BattleBatchReport RunWithParallelism(int maxDop)
            => BattleBatchSimulator.Run(
                templateSetup,
                masterSeed,
                new BattleBatchOptions
                {
                    RunCount = runCount,
                    MaxDegreeOfParallelism = maxDop,
                    MaxRounds = 30,
                    TopKOutliers = 4,
                    GasCatalog = gasCatalog,
                    EncounterCatalog = encounterCatalog,
                    AiOptions = new DeterministicBattleAiOptions
                    {
                        FallbackPolicy = DeterministicBattleAiOptions.DefaultPartyAutoPolicy,
                        AllowPartyHealingItemUsage = true,
                    },
                    RecordLogicChecksums = true,
                });

        BattleBatchReport baseline = RunWithParallelism(1);
        BattleBatchReport dop2 = RunWithParallelism(2);
        BattleBatchReport dop4 = RunWithParallelism(4);
        BattleBatchReport dop8 = RunWithParallelism(8);
        BattleBatchReport repeatDop8 = RunWithParallelism(8);

        AssertReportsIdentical(baseline, dop2);
        AssertReportsIdentical(baseline, dop4);
        AssertReportsIdentical(baseline, dop8);
        AssertReportsIdentical(baseline, repeatDop8);

        // Verify each run slot received its exact derived BattleSeed in ascending RunIndex order.
        Assert.Equal(runCount, baseline.Runs.Count);
        for (int i = 0; i < runCount; i++)
        {
            Assert.Equal(i, baseline.Runs[i].RunIndex);
            Assert.Equal(BattleBatchSimulator.DeriveBattleSeed(masterSeed, i), baseline.Runs[i].BattleSeed);
            Assert.NotEmpty(baseline.Runs[i].LogicChecksums);
        }
    }

    [Fact]
    public void Run_InvalidArgumentsAndPreCancelledToken_FailFast()
    {
        TableDatabase db = BattleRulesTestFixtures.LoadCommittedTableDatabase();
        BattleEncounterSpec gauntlet = db.ToBattleEncounterCatalog().GetEncounter("encounter_stronghold_gauntlet");
        BattlePartyMemberSetup hero = BattleRulesTestFixtures.CreatePartyMember(
            db, "hero_solo", slot: 0, hp: 300, maxHp: 300, mp: 50, maxMp: 50, atk: 50, mag: 20, def: 15, spd: 20);
        var setup = new RpgBattleSetup([hero], null, gauntlet, battleSeed: 1UL);

        Assert.Throws<ArgumentNullException>(() => BattleBatchSimulator.Run(null!, 1UL));
        Assert.Throws<ArgumentOutOfRangeException>(() => BattleBatchSimulator.Run(setup, 1UL, new BattleBatchOptions { RunCount = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => BattleBatchSimulator.Run(setup, 1UL, new BattleBatchOptions { MaxRounds = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => BattleBatchSimulator.Run(setup, 1UL, new BattleBatchOptions { MaxDegreeOfParallelism = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => BattleBatchSimulator.Run(setup, 1UL, new BattleBatchOptions { TopKOutliers = -1 }));
        Assert.Throws<ArgumentException>(() => BattleBatchSimulator.Run(setup, 1UL, new BattleBatchOptions { RunCount = 1, PartyAutoPolicyId = "nonexistent_policy" }));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => BattleBatchSimulator.Run(setup, 1UL, new BattleBatchOptions { RunCount = 4 }, cts.Token));
    }

    private static void AssertReportsIdentical(BattleBatchReport expected, BattleBatchReport actual)
    {
        Assert.Equal(expected.MasterSeed, actual.MasterSeed);
        Assert.Equal(expected.EncounterId, actual.EncounterId);
        Assert.Equal(expected.TotalRuns, actual.TotalRuns);
        Assert.Equal(expected.VictoryCount, actual.VictoryCount);
        Assert.Equal(expected.DefeatCount, actual.DefeatCount);
        Assert.Equal(expected.EscapedCount, actual.EscapedCount);
        Assert.Equal(expected.RoundLimitReachedCount, actual.RoundLimitReachedCount);

        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.WinRate), BitConverter.DoubleToInt64Bits(actual.WinRate));
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.DefeatRate), BitConverter.DoubleToInt64Bits(actual.DefeatRate));
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.EscapeRate), BitConverter.DoubleToInt64Bits(actual.EscapeRate));
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.TimeoutRate), BitConverter.DoubleToInt64Bits(actual.TimeoutRate));

        Assert.Equal(expected.RoundDistribution.Min, actual.RoundDistribution.Min);
        Assert.Equal(expected.RoundDistribution.Max, actual.RoundDistribution.Max);
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.RoundDistribution.Median), BitConverter.DoubleToInt64Bits(actual.RoundDistribution.Median));
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.RoundDistribution.P90), BitConverter.DoubleToInt64Bits(actual.RoundDistribution.P90));
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.RoundDistribution.Average), BitConverter.DoubleToInt64Bits(actual.RoundDistribution.Average));

        Assert.Equal(
            BitConverter.DoubleToInt64Bits(expected.VictoryAverageRemainingPartyHpPercent),
            BitConverter.DoubleToInt64Bits(actual.VictoryAverageRemainingPartyHpPercent));
        Assert.Equal(
            BitConverter.DoubleToInt64Bits(expected.VictoryAverageRemainingPartyMpPercent),
            BitConverter.DoubleToInt64Bits(actual.VictoryAverageRemainingPartyMpPercent));

        Assert.Equal(expected.TotalAbilityUses, actual.TotalAbilityUses);
        Assert.Equal(expected.AbilityUsageStats, actual.AbilityUsageStats);
        Assert.Equal(expected.TotalItemUses, actual.TotalItemUses);
        Assert.Equal(expected.ItemUsageStats, actual.ItemUsageStats);

        Assert.Equal(expected.TimeoutAnomalies, actual.TimeoutAnomalies);
        Assert.Equal(expected.UnexpectedOutcomeAnomalies, actual.UnexpectedOutcomeAnomalies);
        Assert.Equal(expected.LongestRoundOutliers, actual.LongestRoundOutliers);
        Assert.Equal(expected.ShortestRoundOutliers, actual.ShortestRoundOutliers);
        Assert.Equal(expected.AllAnomaliesAndOutliers, actual.AllAnomaliesAndOutliers);
        Assert.Equal(expected.Runs, actual.Runs);
    }
}
