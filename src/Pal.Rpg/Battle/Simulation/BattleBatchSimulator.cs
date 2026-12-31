using System.Collections.ObjectModel;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Battle.Simulation;

/// <summary>
/// Stateless, zero-shared-mutable-state multi-threaded batch balance simulator.
/// Derives independent per-run seeds deterministically from a single <c>masterSeed</c>,
/// executes each run in complete isolation using the <see cref="BattleEventMode.LogicOnly"/>
/// hot path, and reduces all statistics and anomaly/outlier feeds strictly in ascending
/// <c>RunIndex</c> order so outputs are 100% independent of thread scheduling.
/// </summary>
public static class BattleBatchSimulator
{
    /// <summary>
    /// Deterministically derives the independent battle seed for <paramref name="runIndex"/>:
    /// <c>SplitMix64(masterSeed ^ SplitMix64((ulong)runIndex))</c>.
    /// </summary>
    public static ulong DeriveBattleSeed(ulong masterSeed, int runIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(runIndex);
        return BattleRandom.SplitMix64(masterSeed ^ BattleRandom.SplitMix64(unchecked((ulong)runIndex)));
    }

    /// <summary>
    /// Runs a batch simulation using <see cref="RpgBattleSetup.BattleSeed"/> as the master seed.
    /// </summary>
    public static BattleBatchReport Run(
        RpgBattleSetup templateSetup,
        BattleBatchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(templateSetup);
        return Run(templateSetup, templateSetup.BattleSeed, options, cancellationToken);
    }

    /// <summary>
    /// Runs <see cref="BattleBatchOptions.RunCount"/> completely isolated headless battles in parallel
    /// and returns a deterministic, thread-scheduling-independent <see cref="BattleBatchReport"/>.
    /// </summary>
    public static BattleBatchReport Run(
        RpgBattleSetup templateSetup,
        ulong masterSeed,
        BattleBatchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(templateSetup);
        BattleBatchOptions effectiveOptions = options ?? BattleBatchOptions.Default;

        ValidateOptions(templateSetup, effectiveOptions);
        cancellationToken.ThrowIfCancellationRequested();

        (IBattleDecisionProvider partyProvider, string? effectivePartyAutoPolicyId) =
            ResolvePartyDecisionProvider(effectiveOptions);

        BattleSessionOptions sharedSessionOptions = BuildHotPathSessionOptions(effectiveOptions, partyProvider);
        BattleReplayRuleConfig ruleConfig = BattleReplayRuleConfig.FromSessionOptions(
            sharedSessionOptions,
            effectivePartyAutoPolicyId,
            effectiveOptions.RuleProfileId);

        var fullModePlayerOptions = new BattleReplayPlayerOptions
        {
            EventMode = BattleEventMode.Full,
            GasCatalog = effectiveOptions.GasCatalog,
            EnemyAbilitySystemDefinition = effectiveOptions.EnemyAbilitySystemDefinition,
            ScriptCatalog = effectiveOptions.ScriptCatalog,
            EncounterCatalog = effectiveOptions.EncounterCatalog,
            AiPolicies = effectiveOptions.AiPolicies,
            Enemies = effectiveOptions.Enemies,
            LootPools = effectiveOptions.LootPools,
            EnemyDecisionProvider = effectiveOptions.EnemyDecisionProvider,
            PartyDecisionProvider = partyProvider,
            AiOptions = effectiveOptions.AiOptions,
            FormulaOptionsOverride = ruleConfig.FormulaOptions,
        };

        var replayContext = new BattleBatchReplayContext(templateSetup, ruleConfig, fullModePlayerOptions);

        int runCount = effectiveOptions.RunCount;
        var rawRuns = new RawRunRecord[runCount];

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = effectiveOptions.MaxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        };

        // Each worker writes exclusively to its own pre-allocated slot rawRuns[runIndex].
        // Zero shared mutable state, zero locks, zero presentation event allocation, zero hot-path logging.
        Parallel.For(0, runCount, parallelOptions, runIndex =>
        {
            rawRuns[runIndex] = ExecuteSingleRun(
                templateSetup,
                masterSeed,
                runIndex,
                sharedSessionOptions,
                effectiveOptions.RecordLogicChecksums);
        });

        return ReduceReport(
            masterSeed,
            templateSetup.Encounter!.EncounterId,
            effectiveOptions,
            ruleConfig,
            rawRuns,
            replayContext);
    }

    private static RawRunRecord ExecuteSingleRun(
        RpgBattleSetup templateSetup,
        ulong masterSeed,
        int runIndex,
        BattleSessionOptions sharedSessionOptions,
        bool recordLogicChecksums)
    {
        ulong battleSeed = DeriveBattleSeed(masterSeed, runIndex);
        RpgBattleSetup runSetup = templateSetup.WithBattleSeed(battleSeed);

        var session = new BattleSession(runSetup, sharedSessionOptions);
        session.RunAutoBattle();

        if (session.Phase != BattleSessionPhase.Ended || session.OutcomeSnapshot is null)
        {
            throw new InvalidOperationException(
                $"Batch run {runIndex} (seed {battleSeed}) did not reach BattleSessionPhase.Ended (phase={session.Phase}).");
        }

        BattleOutcomeSnapshot snapshot = session.OutcomeSnapshot;

        Dictionary<string, int>? abilityCounts = null;
        Dictionary<string, int>? itemCounts = null;
        int directorTriggerCount = 0;

        IReadOnlyList<BattleLogicEvent> logicEvents = session.LogicEvents;
        for (int i = 0; i < logicEvents.Count; i++)
        {
            BattleLogicEvent evt = logicEvents[i];
            if (evt is ActionCompletedEvent completed)
            {
                if (completed.Command.Kind == BattleCommandKind.Ability
                    && !string.IsNullOrWhiteSpace(completed.Command.AbilityId))
                {
                    abilityCounts ??= new Dictionary<string, int>(StringComparer.Ordinal);
                    abilityCounts.TryGetValue(completed.Command.AbilityId, out int count);
                    abilityCounts[completed.Command.AbilityId] = checked(count + 1);
                }
            }
            else if (evt is ItemConsumedEvent itemConsumed)
            {
                if (!string.IsNullOrWhiteSpace(itemConsumed.ItemId))
                {
                    itemCounts ??= new Dictionary<string, int>(StringComparer.Ordinal);
                    itemCounts.TryGetValue(itemConsumed.ItemId, out int count);
                    itemCounts[itemConsumed.ItemId] = checked(count + 1);
                }
            }
            else if (evt is DirectorRuleTriggeredEvent)
            {
                directorTriggerCount++;
            }
        }

        (double remainingHpPercent, double remainingMpPercent) = ComputeRemainingPartyResourcePercents(snapshot);

        IReadOnlyList<BattleRoundChecksum> checksums = recordLogicChecksums && session.LogicChecksums.Count > 0
            ? Array.AsReadOnly(session.LogicChecksums.ToArray())
            : ReadOnlyCollection<BattleRoundChecksum>.Empty;

        return new RawRunRecord(
            runIndex,
            battleSeed,
            snapshot.Outcome,
            snapshot.TotalRounds,
            snapshot.FinalWaveIndex,
            remainingHpPercent,
            remainingMpPercent,
            directorTriggerCount,
            ToSortedPairs(abilityCounts),
            ToSortedPairs(itemCounts),
            checksums);
    }

    private static BattleBatchReport ReduceReport(
        ulong masterSeed,
        string encounterId,
        BattleBatchOptions options,
        BattleReplayRuleConfig ruleConfig,
        RawRunRecord[] rawRuns,
        BattleBatchReplayContext replayContext)
    {
        int runCount = rawRuns.Length;
        var runSummaries = new BattleBatchRunSummary[runCount];
        var sortedRounds = new int[runCount];

        int victoryCount = 0;
        int defeatCount = 0;
        int escapedCount = 0;
        int roundLimitReachedCount = 0;
        long totalRoundsSum = 0;
        double victoryHpPercentSum = 0.0;
        double victoryMpPercentSum = 0.0;

        var totalAbilityCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var totalItemCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        int totalAbilityUses = 0;
        int totalItemUses = 0;

        var timeoutAnomalies = new List<BattleBatchAnomalyEntry>();
        var unexpectedAnomalies = new List<BattleBatchAnomalyEntry>();

        // Strictly ascending RunIndex reduction guarantees bit-identical results regardless of thread scheduling.
        for (int i = 0; i < runCount; i++)
        {
            RawRunRecord raw = rawRuns[i];
            var summary = new BattleBatchRunSummary(
                raw.RunIndex,
                raw.BattleSeed,
                raw.Outcome,
                raw.Rounds,
                raw.FinalWaveIndex,
                raw.RemainingPartyHpPercent,
                raw.RemainingPartyMpPercent,
                raw.DirectorTriggerCount,
                raw.LogicChecksums,
                replayContext);

            runSummaries[i] = summary;
            sortedRounds[i] = raw.Rounds;
            totalRoundsSum = checked(totalRoundsSum + raw.Rounds);

            switch (raw.Outcome)
            {
                case BattleOutcome.Victory:
                    victoryCount++;
                    victoryHpPercentSum += raw.RemainingPartyHpPercent;
                    victoryMpPercentSum += raw.RemainingPartyMpPercent;
                    break;
                case BattleOutcome.Defeat:
                    defeatCount++;
                    break;
                case BattleOutcome.Escaped:
                    escapedCount++;
                    break;
                case BattleOutcome.RoundLimitReached:
                    roundLimitReachedCount++;
                    break;
            }

            if (raw.Outcome == BattleOutcome.RoundLimitReached)
            {
                timeoutAnomalies.Add(new BattleBatchAnomalyEntry(summary, BattleBatchAnomalyReason.RoundLimitReached));
            }
            else if (raw.Outcome != options.ExpectedOutcome)
            {
                unexpectedAnomalies.Add(new BattleBatchAnomalyEntry(summary, BattleBatchAnomalyReason.UnexpectedOutcome));
            }

            for (int a = 0; a < raw.AbilityCounts.Length; a++)
            {
                (string id, int count) = raw.AbilityCounts[a];
                totalAbilityCounts.TryGetValue(id, out int existing);
                totalAbilityCounts[id] = checked(existing + count);
                totalAbilityUses = checked(totalAbilityUses + count);
            }

            for (int m = 0; m < raw.ItemCounts.Length; m++)
            {
                (string id, int count) = raw.ItemCounts[m];
                totalItemCounts.TryGetValue(id, out int existing);
                totalItemCounts[id] = checked(existing + count);
                totalItemUses = checked(totalItemUses + count);
            }
        }

        BattleRoundDistribution roundDistribution = ComputeRoundDistribution(sortedRounds, totalRoundsSum);
        double avgVictoryHpPercent = victoryCount > 0 ? victoryHpPercentSum / victoryCount : 0.0;
        double avgVictoryMpPercent = victoryCount > 0 ? victoryMpPercentSum / victoryCount : 0.0;

        IReadOnlyList<BattleUsageStatEntry> abilityUsageStats = BuildSortedUsageStats(totalAbilityCounts, totalAbilityUses);
        IReadOnlyList<BattleUsageStatEntry> itemUsageStats = BuildSortedUsageStats(totalItemCounts, totalItemUses);

        IReadOnlyList<BattleBatchAnomalyEntry> longestOutliers = BuildRoundOutliers(
            runSummaries,
            options.TopKOutliers,
            longestFirst: true);
        IReadOnlyList<BattleBatchAnomalyEntry> shortestOutliers = BuildRoundOutliers(
            runSummaries,
            options.TopKOutliers,
            longestFirst: false);

        IReadOnlyList<BattleBatchAnomalyEntry> frozenTimeouts = FreezeList(timeoutAnomalies);
        IReadOnlyList<BattleBatchAnomalyEntry> frozenUnexpected = FreezeList(unexpectedAnomalies);

        var combinedAnomalies = new List<BattleBatchAnomalyEntry>(
            frozenTimeouts.Count + frozenUnexpected.Count + longestOutliers.Count + shortestOutliers.Count);
        combinedAnomalies.AddRange(frozenTimeouts);
        combinedAnomalies.AddRange(frozenUnexpected);
        combinedAnomalies.AddRange(longestOutliers);
        combinedAnomalies.AddRange(shortestOutliers);

        return new BattleBatchReport(
            masterSeed,
            encounterId,
            options.MaxRounds,
            options.TopKOutliers,
            options.ExpectedOutcome,
            ruleConfig,
            victoryCount,
            defeatCount,
            escapedCount,
            roundLimitReachedCount,
            roundDistribution,
            avgVictoryHpPercent,
            avgVictoryMpPercent,
            totalAbilityUses,
            abilityUsageStats,
            totalItemUses,
            itemUsageStats,
            frozenTimeouts,
            frozenUnexpected,
            longestOutliers,
            shortestOutliers,
            FreezeList(combinedAnomalies),
            Array.AsReadOnly(runSummaries),
            replayContext);
    }

    private static BattleRoundDistribution ComputeRoundDistribution(int[] rounds, long totalRoundsSum)
    {
        Array.Sort(rounds);
        int n = rounds.Length;
        int min = rounds[0];
        int max = rounds[n - 1];
        double average = (double)totalRoundsSum / n;

        double median = (n & 1) == 1
            ? rounds[n / 2]
            : (rounds[(n / 2) - 1] + rounds[n / 2]) / 2.0;

        // Nearest-rank 90th percentile: deterministic across platforms without interpolation drift.
        int p90Index = Math.Clamp((int)Math.Ceiling(0.9 * n) - 1, 0, n - 1);
        double p90 = rounds[p90Index];

        return new BattleRoundDistribution(min, median, p90, max, average);
    }

    private static IReadOnlyList<BattleUsageStatEntry> BuildSortedUsageStats(
        Dictionary<string, int> countsById,
        int totalUses)
    {
        if (countsById.Count == 0 || totalUses <= 0)
        {
            return ReadOnlyCollection<BattleUsageStatEntry>.Empty;
        }

        var keys = new string[countsById.Count];
        int idx = 0;
        foreach (string key in countsById.Keys)
        {
            keys[idx++] = key;
        }

        Array.Sort(keys, StringComparer.Ordinal);

        var stats = new BattleUsageStatEntry[keys.Length];
        double denom = totalUses;
        for (int i = 0; i < keys.Length; i++)
        {
            string id = keys[i];
            int count = countsById[id];
            stats[i] = new BattleUsageStatEntry(id, count, count / denom);
        }

        return Array.AsReadOnly(stats);
    }

    private static IReadOnlyList<BattleBatchAnomalyEntry> BuildRoundOutliers(
        BattleBatchRunSummary[] runs,
        int topK,
        bool longestFirst)
    {
        if (topK <= 0 || runs.Length == 0)
        {
            return ReadOnlyCollection<BattleBatchAnomalyEntry>.Empty;
        }

        var ordered = new BattleBatchRunSummary[runs.Length];
        Array.Copy(runs, ordered, runs.Length);

        if (longestFirst)
        {
            Array.Sort(ordered, static (left, right) =>
            {
                int roundCmp = right.Rounds.CompareTo(left.Rounds);
                return roundCmp != 0 ? roundCmp : left.RunIndex.CompareTo(right.RunIndex);
            });
        }
        else
        {
            Array.Sort(ordered, static (left, right) =>
            {
                int roundCmp = left.Rounds.CompareTo(right.Rounds);
                return roundCmp != 0 ? roundCmp : left.RunIndex.CompareTo(right.RunIndex);
            });
        }

        int take = Math.Min(topK, ordered.Length);
        BattleBatchAnomalyReason reason = longestFirst
            ? BattleBatchAnomalyReason.LongestRoundsOutlier
            : BattleBatchAnomalyReason.ShortestRoundsOutlier;

        var result = new BattleBatchAnomalyEntry[take];
        for (int i = 0; i < take; i++)
        {
            result[i] = new BattleBatchAnomalyEntry(ordered[i], reason);
        }

        return Array.AsReadOnly(result);
    }

    private static (double HpPercent, double MpPercent) ComputeRemainingPartyResourcePercents(BattleOutcomeSnapshot snapshot)
    {
        long totalCurrentHp = 0;
        long totalMaxHp = 0;
        long totalCurrentMp = 0;
        long totalMaxMp = 0;

        IReadOnlyList<BattlePartyMemberOutcome> members = snapshot.PartyMembers;
        for (int i = 0; i < members.Count; i++)
        {
            BattlePartyMemberOutcome member = members[i];
            int maxHp = Math.Max(0, member.MaxHp);
            int maxMp = Math.Max(0, member.MaxMp);
            totalMaxHp += maxHp;
            totalMaxMp += maxMp;
            totalCurrentHp += Math.Clamp(member.CurrentHp, 0, maxHp);
            totalCurrentMp += Math.Clamp(member.CurrentMp, 0, maxMp);
        }

        double hpPercent = totalMaxHp > 0 ? totalCurrentHp * 100.0 / totalMaxHp : 0.0;
        double mpPercent = totalMaxMp > 0 ? totalCurrentMp * 100.0 / totalMaxMp : 0.0;
        return (hpPercent, mpPercent);
    }

    private static (string Id, int Count)[] ToSortedPairs(Dictionary<string, int>? counts)
    {
        if (counts is null || counts.Count == 0)
        {
            return [];
        }

        var pairs = new (string Id, int Count)[counts.Count];
        int idx = 0;
        foreach (KeyValuePair<string, int> kv in counts)
        {
            pairs[idx++] = (kv.Key, kv.Value);
        }

        Array.Sort(pairs, static (left, right) => StringComparer.Ordinal.Compare(left.Id, right.Id));
        return pairs;
    }

    private static void ValidateOptions(RpgBattleSetup templateSetup, BattleBatchOptions options)
    {
        if (options.RunCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.RunCount,
                "BattleBatchOptions.RunCount must be positive.");
        }

        if (options.MaxDegreeOfParallelism == 0 || options.MaxDegreeOfParallelism < -1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxDegreeOfParallelism,
                "BattleBatchOptions.MaxDegreeOfParallelism must be -1 or >= 1.");
        }

        if (options.MaxRounds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxRounds,
                "BattleBatchOptions.MaxRounds must be positive.");
        }

        if (options.MaxSlotsPerRound <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxSlotsPerRound,
                "BattleBatchOptions.MaxSlotsPerRound must be positive.");
        }

        if (options.MaxExtraActionsPerActorPerRound < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxExtraActionsPerActorPerRound,
                "BattleBatchOptions.MaxExtraActionsPerActorPerRound cannot be negative.");
        }

        if (options.MaxDirectorReentrancyDepth <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxDirectorReentrancyDepth,
                "BattleBatchOptions.MaxDirectorReentrancyDepth must be positive.");
        }

        if (options.TopKOutliers < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.TopKOutliers,
                "BattleBatchOptions.TopKOutliers cannot be negative.");
        }

        IReadOnlyList<BattleSetupError> setupErrors = templateSetup.Validate(options.ScriptCatalog);
        if (setupErrors.Count > 0)
        {
            List<BattleSetupError>? blocking = null;
            for (int i = 0; i < setupErrors.Count; i++)
            {
                BattleSetupError err = setupErrors[i];
                if (options.ScriptCatalog is null && err.Code == BattleSetupErrorCode.BattleScriptCatalogMissing)
                {
                    continue;
                }

                blocking ??= new List<BattleSetupError>();
                blocking.Add(err);
            }

            if (blocking is { Count: > 0 })
            {
                BattleSetupError first = blocking[0];
                throw new ArgumentException(
                    $"Invalid template RpgBattleSetup ({blocking.Count} error(s); first: {first.Code} at '{first.FieldPath}').",
                    nameof(templateSetup));
            }
        }
    }

    private static (IBattleDecisionProvider Provider, string? EffectivePartyAutoPolicyId) ResolvePartyDecisionProvider(
        BattleBatchOptions options)
    {
        if (options.PartyDecisionProvider is not null)
        {
            string? policyId = string.IsNullOrWhiteSpace(options.PartyAutoPolicyId)
                ? null
                : options.PartyAutoPolicyId;
            return (options.PartyDecisionProvider, policyId);
        }

        if (!string.IsNullOrWhiteSpace(options.PartyAutoPolicyId))
        {
            AiPolicySpec? policy = TryFindPolicy(options.PartyAutoPolicyId, options);
            if (policy is null)
            {
                throw new ArgumentException(
                    $"PartyAutoPolicyId '{options.PartyAutoPolicyId}' could not be resolved from AiPolicies or EncounterCatalog.",
                    nameof(options));
            }

            return (DeterministicBattleAiProvider.ForFixedPolicy(policy, options.AiOptions), policy.PolicyId);
        }

        AiPolicySpec defaultPolicy = options.AiOptions?.FallbackPolicy ?? DeterministicBattleAiOptions.DefaultPartyAutoPolicy;
        return (DeterministicBattleAiProvider.ForFixedPolicy(defaultPolicy, options.AiOptions), defaultPolicy.PolicyId);
    }

    private static AiPolicySpec? TryFindPolicy(string policyId, BattleBatchOptions options)
    {
        if (options.AiPolicies is not null && options.AiPolicies.TryGetValue(policyId, out AiPolicySpec? explicitPolicy))
        {
            return explicitPolicy;
        }

        if (options.EncounterCatalog is not null
            && options.EncounterCatalog.AiPolicies.TryGetValue(policyId, out AiPolicySpec? catalogPolicy))
        {
            return catalogPolicy;
        }

        if (string.Equals(
            policyId,
            DeterministicBattleAiOptions.DefaultPartyAutoPolicy.PolicyId,
            StringComparison.Ordinal))
        {
            return DeterministicBattleAiOptions.DefaultPartyAutoPolicy;
        }

        return null;
    }

    private static BattleSessionOptions BuildHotPathSessionOptions(
        BattleBatchOptions options,
        IBattleDecisionProvider partyProvider)
        => new()
        {
            DeadTargetPolicy = DeadTargetPolicy.AutoRetarget,
            EventMode = BattleEventMode.LogicOnly,
            MaxSlotsPerRound = options.MaxSlotsPerRound,
            MaxExtraActionsPerActorPerRound = options.MaxExtraActionsPerActorPerRound,
            MaxRounds = options.MaxRounds,
            MaxDirectorReentrancyDepth = options.MaxDirectorReentrancyDepth,
            GasCatalog = options.GasCatalog,
            EnemyAbilitySystemDefinition = options.EnemyAbilitySystemDefinition,
            ScriptCatalog = options.ScriptCatalog,
            EncounterCatalog = options.EncounterCatalog,
            AiPolicies = options.AiPolicies,
            Enemies = options.Enemies,
            LootPools = options.LootPools,
            EnemyDecisionProvider = options.EnemyDecisionProvider,
            PartyDecisionProvider = partyProvider,
            AiOptions = options.AiOptions,
            FormulaOptions = options.FormulaOptions ?? BattleFormulaOptions.Default,
            RecordLogicChecksums = options.RecordLogicChecksums,
        };

    private static IReadOnlyList<T> FreezeList<T>(List<T> list)
        => list.Count == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(list.ToArray());

    private readonly record struct RawRunRecord(
        int RunIndex,
        ulong BattleSeed,
        BattleOutcome Outcome,
        int Rounds,
        int FinalWaveIndex,
        double RemainingPartyHpPercent,
        double RemainingPartyMpPercent,
        int DirectorTriggerCount,
        (string Id, int Count)[] AbilityCounts,
        (string Id, int Count)[] ItemCounts,
        IReadOnlyList<BattleRoundChecksum> LogicChecksums);
}
