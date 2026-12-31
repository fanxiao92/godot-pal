using System.Collections.ObjectModel;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Battle.Simulation;

/// <summary>Classification reason for an anomalous or outlier run surfaced by <see cref="BattleBatchReport"/>.</summary>
public enum BattleBatchAnomalyReason
{
    /// <summary>Run terminated by reaching the configured <see cref="BattleBatchOptions.MaxRounds"/> hard cap.</summary>
    RoundLimitReached = 0,

    /// <summary>Run ended with defeat or another non-timeout outcome differing from <see cref="BattleBatchOptions.ExpectedOutcome"/>.</summary>
    UnexpectedOutcome = 1,

    /// <summary>Run ranked among the Top-K longest battles by round count.</summary>
    LongestRoundsOutlier = 2,

    /// <summary>Run ranked among the Top-K shortest battles by round count.</summary>
    ShortestRoundsOutlier = 3,
}

/// <summary>
/// Deterministic summary of battle round counts across a batch.
/// <see cref="P90"/> uses nearest-rank order statistic <c>sorted[Clamp(Ceiling(0.9 * N) - 1, 0, N - 1)]</c>.
/// </summary>
public sealed record BattleRoundDistribution(
    int Min,
    double Median,
    double P90,
    int Max,
    double Average);

/// <summary>Deterministic aggregated usage count and share (<c>[0.0, 1.0]</c>) for a single ability or item ID.</summary>
public sealed record BattleUsageStatEntry(
    string Id,
    int UsageCount,
    double UsageRate);

/// <summary>
/// Immutable per-run summary retained in <see cref="BattleBatchReport.Runs"/> in ascending
/// <see cref="RunIndex"/> order, with one-click zero-glue replay export.
/// </summary>
public sealed class BattleBatchRunSummary : IEquatable<BattleBatchRunSummary>
{
    private readonly BattleBatchReplayContext _replayContext;

    internal BattleBatchRunSummary(
        int runIndex,
        ulong battleSeed,
        BattleOutcome outcome,
        int rounds,
        int finalWaveIndex,
        double remainingPartyHpPercent,
        double remainingPartyMpPercent,
        int directorTriggerCount,
        IReadOnlyList<BattleRoundChecksum> logicChecksums,
        BattleBatchReplayContext replayContext)
    {
        RunIndex = runIndex;
        BattleSeed = battleSeed;
        Outcome = outcome;
        Rounds = rounds;
        FinalWaveIndex = finalWaveIndex;
        RemainingPartyHpPercent = remainingPartyHpPercent;
        RemainingPartyMpPercent = remainingPartyMpPercent;
        DirectorTriggerCount = directorTriggerCount;
        LogicChecksums = logicChecksums;
        _replayContext = replayContext;
    }

    public int RunIndex { get; }

    public ulong BattleSeed { get; }

    public BattleOutcome Outcome { get; }

    public int Rounds { get; }

    public int FinalWaveIndex { get; }

    /// <summary>Remaining party aggregate HP percentage in <c>[0.0, 100.0]</c> at battle end.</summary>
    public double RemainingPartyHpPercent { get; }

    /// <summary>Remaining party aggregate MP percentage in <c>[0.0, 100.0]</c> at battle end.</summary>
    public double RemainingPartyMpPercent { get; }

    /// <summary>Total number of <see cref="DirectorRuleTriggeredEvent"/> instances fired during this run.</summary>
    public int DirectorTriggerCount { get; }

    /// <summary>
    /// Per-round and terminal SHA-256 logic checksums recorded for this run (empty unless
    /// <see cref="BattleBatchOptions.RecordLogicChecksums"/> was enabled).
    /// </summary>
    public IReadOnlyList<BattleRoundChecksum> LogicChecksums { get; }

    /// <summary>
    /// Builds a minimal authoritative <see cref="BattleReplayLog"/> for this run's exact
    /// <see cref="BattleSeed"/> and rule configuration, ready for direct loading into <see cref="BattleReplayPlayer"/>.
    /// </summary>
    public BattleReplayLog ToReplayLog(bool includeLogicChecksums = true)
        => _replayContext.CreateReplayLog(BattleSeed, LogicChecksums, includeLogicChecksums);

    /// <summary>
    /// Directly constructs a <see cref="BattleReplayPlayer"/> (defaulting to <see cref="BattleEventMode.Full"/>)
    /// reproducing this run's exact logic checksums, director triggers, outcome, and full presentation timeline.
    /// </summary>
    public BattleReplayPlayer CreateReplayPlayer(
        BattleReplayPlayerOptions? optionsOverride = null,
        bool includeLogicChecksums = true)
        => _replayContext.CreateReplayPlayer(BattleSeed, LogicChecksums, optionsOverride, includeLogicChecksums);

    public bool Equals(BattleBatchRunSummary? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null
            || RunIndex != other.RunIndex
            || BattleSeed != other.BattleSeed
            || Outcome != other.Outcome
            || Rounds != other.Rounds
            || FinalWaveIndex != other.FinalWaveIndex
            || BitConverter.DoubleToInt64Bits(RemainingPartyHpPercent) != BitConverter.DoubleToInt64Bits(other.RemainingPartyHpPercent)
            || BitConverter.DoubleToInt64Bits(RemainingPartyMpPercent) != BitConverter.DoubleToInt64Bits(other.RemainingPartyMpPercent)
            || DirectorTriggerCount != other.DirectorTriggerCount
            || LogicChecksums.Count != other.LogicChecksums.Count)
        {
            return false;
        }

        for (int i = 0; i < LogicChecksums.Count; i++)
        {
            if (!EqualityComparer<BattleRoundChecksum>.Default.Equals(LogicChecksums[i], other.LogicChecksums[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is BattleBatchRunSummary other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(RunIndex);
        hash.Add(BattleSeed);
        hash.Add(Outcome);
        hash.Add(Rounds);
        hash.Add(FinalWaveIndex);
        hash.Add(BitConverter.DoubleToInt64Bits(RemainingPartyHpPercent));
        hash.Add(BitConverter.DoubleToInt64Bits(RemainingPartyMpPercent));
        hash.Add(DirectorTriggerCount);
        for (int i = 0; i < LogicChecksums.Count; i++)
        {
            hash.Add(LogicChecksums[i]);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Immutable anomaly or outlier record produced by <see cref="BattleBatchSimulator"/>.
/// Carries deterministic identification fields and one-click zero-glue replay conversion.
/// </summary>
public sealed class BattleBatchAnomalyEntry : IEquatable<BattleBatchAnomalyEntry>
{
    private readonly BattleBatchRunSummary _run;

    internal BattleBatchAnomalyEntry(BattleBatchRunSummary run, BattleBatchAnomalyReason reason)
    {
        _run = run;
        Reason = reason;
    }

    public int RunIndex => _run.RunIndex;

    public ulong BattleSeed => _run.BattleSeed;

    public BattleBatchAnomalyReason Reason { get; }

    public int Rounds => _run.Rounds;

    public BattleOutcome Outcome => _run.Outcome;

    /// <summary>
    /// Converts this anomaly/outlier entry directly into a minimal authoritative <see cref="BattleReplayLog"/>
    /// with zero manual glue.
    /// </summary>
    public BattleReplayLog ToReplayLog(bool includeLogicChecksums = true)
        => _run.ToReplayLog(includeLogicChecksums);

    /// <summary>
    /// Directly constructs a <see cref="BattleReplayPlayer"/> reproducing this anomaly/outlier run
    /// with full presentation timeline and SHA-256 logic checksum verification.
    /// </summary>
    public BattleReplayPlayer CreateReplayPlayer(
        BattleReplayPlayerOptions? optionsOverride = null,
        bool includeLogicChecksums = true)
        => _run.CreateReplayPlayer(optionsOverride, includeLogicChecksums);

    public bool Equals(BattleBatchAnomalyEntry? other)
        => other is not null
            && RunIndex == other.RunIndex
            && BattleSeed == other.BattleSeed
            && Reason == other.Reason
            && Rounds == other.Rounds
            && Outcome == other.Outcome;

    public override bool Equals(object? obj) => obj is BattleBatchAnomalyEntry other && Equals(other);

    public override int GetHashCode()
        => HashCode.Combine(RunIndex, BattleSeed, Reason, Rounds, Outcome);
}

/// <summary>
/// Thread-scheduling-independent, immutable statistical report produced by <see cref="BattleBatchSimulator"/>.
/// All metrics, usage distributions, and anomaly/outlier lists are reduced strictly in ascending
/// <see cref="BattleBatchRunSummary.RunIndex"/> order.
/// </summary>
public sealed class BattleBatchReport
{
    private readonly BattleBatchReplayContext _replayContext;
    private readonly Dictionary<ulong, BattleBatchRunSummary> _runsBySeed;

    internal BattleBatchReport(
        ulong masterSeed,
        string encounterId,
        int maxRounds,
        int topKOutliers,
        BattleOutcome expectedOutcome,
        BattleReplayRuleConfig ruleConfig,
        int victoryCount,
        int defeatCount,
        int escapedCount,
        int roundLimitReachedCount,
        BattleRoundDistribution roundDistribution,
        double victoryAverageRemainingPartyHpPercent,
        double victoryAverageRemainingPartyMpPercent,
        int totalAbilityUses,
        IReadOnlyList<BattleUsageStatEntry> abilityUsageStats,
        int totalItemUses,
        IReadOnlyList<BattleUsageStatEntry> itemUsageStats,
        IReadOnlyList<BattleBatchAnomalyEntry> timeoutAnomalies,
        IReadOnlyList<BattleBatchAnomalyEntry> unexpectedOutcomeAnomalies,
        IReadOnlyList<BattleBatchAnomalyEntry> longestRoundOutliers,
        IReadOnlyList<BattleBatchAnomalyEntry> shortestRoundOutliers,
        IReadOnlyList<BattleBatchAnomalyEntry> allAnomaliesAndOutliers,
        IReadOnlyList<BattleBatchRunSummary> runs,
        BattleBatchReplayContext replayContext)
    {
        MasterSeed = masterSeed;
        EncounterId = encounterId;
        TotalRuns = runs.Count;
        MaxRounds = maxRounds;
        TopKOutliers = topKOutliers;
        ExpectedOutcome = expectedOutcome;
        RuleConfig = ruleConfig;

        VictoryCount = victoryCount;
        DefeatCount = defeatCount;
        EscapedCount = escapedCount;
        RoundLimitReachedCount = roundLimitReachedCount;

        double total = TotalRuns;
        WinRate = total > 0.0 ? victoryCount / total : 0.0;
        DefeatRate = total > 0.0 ? defeatCount / total : 0.0;
        EscapeRate = total > 0.0 ? escapedCount / total : 0.0;
        TimeoutRate = total > 0.0 ? roundLimitReachedCount / total : 0.0;

        RoundDistribution = roundDistribution;
        VictoryAverageRemainingPartyHpPercent = victoryAverageRemainingPartyHpPercent;
        VictoryAverageRemainingPartyMpPercent = victoryAverageRemainingPartyMpPercent;

        TotalAbilityUses = totalAbilityUses;
        AbilityUsageStats = abilityUsageStats;
        TotalItemUses = totalItemUses;
        ItemUsageStats = itemUsageStats;

        TimeoutAnomalies = timeoutAnomalies;
        UnexpectedOutcomeAnomalies = unexpectedOutcomeAnomalies;
        LongestRoundOutliers = longestRoundOutliers;
        ShortestRoundOutliers = shortestRoundOutliers;
        AllAnomaliesAndOutliers = allAnomaliesAndOutliers;
        Runs = runs;

        _replayContext = replayContext;
        _runsBySeed = new Dictionary<ulong, BattleBatchRunSummary>(runs.Count);
        for (int i = 0; i < runs.Count; i++)
        {
            _runsBySeed[runs[i].BattleSeed] = runs[i];
        }
    }

    public ulong MasterSeed { get; }

    public string EncounterId { get; }

    public int TotalRuns { get; }

    public int MaxRounds { get; }

    public int TopKOutliers { get; }

    public BattleOutcome ExpectedOutcome { get; }

    public BattleReplayRuleConfig RuleConfig { get; }

    public int VictoryCount { get; }

    public int DefeatCount { get; }

    public int EscapedCount { get; }

    public int RoundLimitReachedCount { get; }

    /// <summary>Fraction of runs ending in <see cref="BattleOutcome.Victory"/> in <c>[0.0, 1.0]</c>.</summary>
    public double WinRate { get; }

    /// <summary>Fraction of runs ending in <see cref="BattleOutcome.Defeat"/> in <c>[0.0, 1.0]</c>.</summary>
    public double DefeatRate { get; }

    /// <summary>Fraction of runs ending in <see cref="BattleOutcome.Escaped"/> in <c>[0.0, 1.0]</c>.</summary>
    public double EscapeRate { get; }

    /// <summary>Fraction of runs ending in <see cref="BattleOutcome.RoundLimitReached"/> in <c>[0.0, 1.0]</c>.</summary>
    public double TimeoutRate { get; }

    public BattleRoundDistribution RoundDistribution { get; }

    /// <summary>Average remaining aggregate party HP percentage (<c>[0.0, 100.0]</c>) across victory runs (0 when none won).</summary>
    public double VictoryAverageRemainingPartyHpPercent { get; }

    /// <summary>Average remaining aggregate party MP percentage (<c>[0.0, 100.0]</c>) across victory runs (0 when none won).</summary>
    public double VictoryAverageRemainingPartyMpPercent { get; }

    public int TotalAbilityUses { get; }

    /// <summary>Ability usage statistics sorted deterministically by <see cref="BattleUsageStatEntry.Id"/> (Ordinal).</summary>
    public IReadOnlyList<BattleUsageStatEntry> AbilityUsageStats { get; }

    public int TotalItemUses { get; }

    /// <summary>Item usage statistics sorted deterministically by <see cref="BattleUsageStatEntry.Id"/> (Ordinal).</summary>
    public IReadOnlyList<BattleUsageStatEntry> ItemUsageStats { get; }

    /// <summary>All runs that terminated with <see cref="BattleOutcome.RoundLimitReached"/>, ordered by <see cref="BattleBatchAnomalyEntry.RunIndex"/> ascending.</summary>
    public IReadOnlyList<BattleBatchAnomalyEntry> TimeoutAnomalies { get; }

    /// <summary>All non-timeout runs whose outcome differed from <see cref="ExpectedOutcome"/>, ordered by <see cref="BattleBatchAnomalyEntry.RunIndex"/> ascending.</summary>
    public IReadOnlyList<BattleBatchAnomalyEntry> UnexpectedOutcomeAnomalies { get; }

    /// <summary>Top-K longest runs by round count (descending rounds, ascending RunIndex tie-break).</summary>
    public IReadOnlyList<BattleBatchAnomalyEntry> LongestRoundOutliers { get; }

    /// <summary>Top-K shortest runs by round count (ascending rounds, ascending RunIndex tie-break).</summary>
    public IReadOnlyList<BattleBatchAnomalyEntry> ShortestRoundOutliers { get; }

    /// <summary>Combined deterministic anomaly/outlier feed: timeouts, unexpected outcomes, longest outliers, then shortest outliers.</summary>
    public IReadOnlyList<BattleBatchAnomalyEntry> AllAnomaliesAndOutliers { get; }

    /// <summary>All per-run summaries in ascending <see cref="BattleBatchRunSummary.RunIndex"/> order.</summary>
    public IReadOnlyList<BattleBatchRunSummary> Runs { get; }

    public bool TryGetRunBySeed(ulong battleSeed, out BattleBatchRunSummary? run)
        => _runsBySeed.TryGetValue(battleSeed, out run);

    public BattleReplayLog CreateReplayLog(int runIndex, bool includeLogicChecksums = true)
    {
        if (runIndex < 0 || runIndex >= Runs.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(runIndex),
                runIndex,
                $"RunIndex must be within [0, {Runs.Count - 1}].");
        }

        return Runs[runIndex].ToReplayLog(includeLogicChecksums);
    }

    public BattleReplayLog CreateReplayLogBySeed(ulong battleSeed, bool includeLogicChecksums = true)
    {
        if (!_runsBySeed.TryGetValue(battleSeed, out BattleBatchRunSummary? run))
        {
            throw new KeyNotFoundException($"BattleSeed '{battleSeed}' was not found in this batch report.");
        }

        return run.ToReplayLog(includeLogicChecksums);
    }

    /// <summary>
    /// Creates <see cref="BattleReplayPlayerOptions"/> matching the exact catalogs, AI providers,
    /// and formula configuration used during this batch run.
    /// </summary>
    public BattleReplayPlayerOptions CreateReplayPlayerOptions(BattleEventMode eventMode = BattleEventMode.Full)
        => _replayContext.CreateReplayPlayerOptions(eventMode);

    public BattleReplayPlayer CreateReplayPlayer(
        int runIndex,
        BattleReplayPlayerOptions? optionsOverride = null,
        bool includeLogicChecksums = true)
    {
        if (runIndex < 0 || runIndex >= Runs.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(runIndex),
                runIndex,
                $"RunIndex must be within [0, {Runs.Count - 1}].");
        }

        return Runs[runIndex].CreateReplayPlayer(optionsOverride, includeLogicChecksums);
    }

    public BattleReplayPlayer CreateReplayPlayerBySeed(
        ulong battleSeed,
        BattleReplayPlayerOptions? optionsOverride = null,
        bool includeLogicChecksums = true)
    {
        if (!_runsBySeed.TryGetValue(battleSeed, out BattleBatchRunSummary? run))
        {
            throw new KeyNotFoundException($"BattleSeed '{battleSeed}' was not found in this batch report.");
        }

        return run.CreateReplayPlayer(optionsOverride, includeLogicChecksums);
    }
}

internal sealed class BattleBatchReplayContext
{
    private readonly BattleReplayPlayerOptions _fullModePlayerOptions;

    public BattleBatchReplayContext(
        RpgBattleSetup templateSetup,
        BattleReplayRuleConfig ruleConfig,
        BattleReplayPlayerOptions fullModePlayerOptions)
    {
        TemplateSetup = templateSetup;
        RuleConfig = ruleConfig;
        _fullModePlayerOptions = fullModePlayerOptions;
    }

    public RpgBattleSetup TemplateSetup { get; }

    public BattleReplayRuleConfig RuleConfig { get; }

    public BattleReplayLog CreateReplayLog(
        ulong battleSeed,
        IReadOnlyList<BattleRoundChecksum>? logicChecksums,
        bool includeLogicChecksums)
    {
        RpgBattleSetup runSetup = TemplateSetup.WithBattleSeed(battleSeed);
        IReadOnlyList<BattleRoundChecksum>? checksumsToAttach =
            includeLogicChecksums && logicChecksums is { Count: > 0 }
                ? logicChecksums
                : null;

        return BattleReplayLog.CreateAutoBattleLog(runSetup, RuleConfig, checksumsToAttach);
    }

    public BattleReplayPlayerOptions CreateReplayPlayerOptions(BattleEventMode eventMode)
    {
        if (eventMode == _fullModePlayerOptions.EventMode)
        {
            return _fullModePlayerOptions;
        }

        return new BattleReplayPlayerOptions
        {
            EventMode = eventMode,
            GasCatalog = _fullModePlayerOptions.GasCatalog,
            EnemyAbilitySystemDefinition = _fullModePlayerOptions.EnemyAbilitySystemDefinition,
            ScriptCatalog = _fullModePlayerOptions.ScriptCatalog,
            EncounterCatalog = _fullModePlayerOptions.EncounterCatalog,
            AiPolicies = _fullModePlayerOptions.AiPolicies,
            Enemies = _fullModePlayerOptions.Enemies,
            LootPools = _fullModePlayerOptions.LootPools,
            EnemyDecisionProvider = _fullModePlayerOptions.EnemyDecisionProvider,
            PartyDecisionProvider = _fullModePlayerOptions.PartyDecisionProvider,
            AiOptions = _fullModePlayerOptions.AiOptions,
            FormulaOptionsOverride = _fullModePlayerOptions.FormulaOptionsOverride,
        };
    }

    public BattleReplayPlayer CreateReplayPlayer(
        ulong battleSeed,
        IReadOnlyList<BattleRoundChecksum>? logicChecksums,
        BattleReplayPlayerOptions? optionsOverride,
        bool includeLogicChecksums)
    {
        BattleReplayLog log = CreateReplayLog(battleSeed, logicChecksums, includeLogicChecksums);
        return new BattleReplayPlayer(log, optionsOverride ?? _fullModePlayerOptions);
    }
}
