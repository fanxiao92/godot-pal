using System.Collections.ObjectModel;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Battle.Replay;

/// <summary>Logical boundary at which a canonical SHA-256 battle checksum is computed.</summary>
public enum BattleChecksumBoundaryKind
{
    /// <summary>Computed right after a logical round completes normal round-end settlement.</summary>
    RoundEnd = 0,

    /// <summary>Computed right after the battle terminates and settles its <see cref="BattleOutcomeSnapshot"/>.</summary>
    BattleEnd = 1,
}

/// <summary>Canonical 64-character lowercase hexadecimal SHA-256 logic checksum at a deterministic boundary.</summary>
public sealed record BattleRoundChecksum(
    int RoundNumber,
    BattleChecksumBoundaryKind BoundaryKind,
    int WaveIndex,
    int LogicEventCount,
    string Sha256Hex);

/// <summary>
/// Immutable rule and policy configuration identifiers captured in a <see cref="BattleReplayLog"/>
/// so replay and server-side verification reproduce the exact same session rules.
/// </summary>
public sealed record BattleReplayRuleConfig
{
    public static BattleReplayRuleConfig Default { get; } = new();

    public DeadTargetPolicy DeadTargetPolicy { get; init; } = DeadTargetPolicy.AutoRetarget;

    public int MaxRounds { get; init; } = BattleSessionOptions.DefaultMaxRounds;

    public int MaxSlotsPerRound { get; init; } = BattleSessionOptions.DefaultMaxSlotsPerRound;

    public int MaxExtraActionsPerActorPerRound { get; init; } = BattleSessionOptions.DefaultMaxExtraActionsPerActorPerRound;

    public int MaxDirectorReentrancyDepth { get; init; } = BattleSessionOptions.DefaultMaxDirectorReentrancyDepth;

    public string? PartyAutoPolicyId { get; init; }

    public string? RuleProfileId { get; init; }

    public BattleFormulaOptions FormulaOptions { get; init; } = BattleFormulaOptions.Default;

    public DeterministicBattleAiOptions? AiOptions { get; init; }

    public static BattleReplayRuleConfig FromSessionOptions(
        BattleSessionOptions options,
        string? partyAutoPolicyId = null,
        string? ruleProfileId = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new BattleReplayRuleConfig
        {
            DeadTargetPolicy = options.DeadTargetPolicy,
            MaxRounds = options.MaxRounds,
            MaxSlotsPerRound = options.MaxSlotsPerRound,
            MaxExtraActionsPerActorPerRound = options.MaxExtraActionsPerActorPerRound,
            MaxDirectorReentrancyDepth = options.MaxDirectorReentrancyDepth,
            PartyAutoPolicyId = string.IsNullOrWhiteSpace(partyAutoPolicyId) ? null : partyAutoPolicyId,
            RuleProfileId = string.IsNullOrWhiteSpace(ruleProfileId) ? null : ruleProfileId,
            FormulaOptions = options.FormulaOptions ?? BattleFormulaOptions.Default,
            AiOptions = options.AiOptions,
        };
    }
}

/// <summary>
/// External player-planned party commands committed at the start of a single logical round.
/// Never stores enemy or auto-party AI decisions.
/// </summary>
public sealed class BattleReplayRoundPlan : IEquatable<BattleReplayRoundPlan>
{
    public BattleReplayRoundPlan(int roundNumber, IEnumerable<BattleCommand> partyCommands)
    {
        if (roundNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(roundNumber), roundNumber, "RoundNumber must be positive.");
        }

        ArgumentNullException.ThrowIfNull(partyCommands);

        var commands = new List<BattleCommand>();
        var seenActors = new HashSet<string>(StringComparer.Ordinal);
        foreach (BattleCommand command in partyCommands)
        {
            if (command is null)
            {
                throw new ArgumentException("PartyCommands cannot contain null entries.", nameof(partyCommands));
            }

            if (!seenActors.Add(command.ActorUnitId))
            {
                throw new ArgumentException(
                    $"Duplicate external command for actor '{command.ActorUnitId}' in round {roundNumber}.",
                    nameof(partyCommands));
            }

            commands.Add(command);
        }

        commands.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.ActorUnitId, right.ActorUnitId));

        RoundNumber = roundNumber;
        PartyCommands = commands.Count == 0
            ? ReadOnlyCollection<BattleCommand>.Empty
            : Array.AsReadOnly(commands.ToArray());
    }

    public int RoundNumber { get; }

    public IReadOnlyList<BattleCommand> PartyCommands { get; }

    public bool Equals(BattleReplayRoundPlan? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || RoundNumber != other.RoundNumber || PartyCommands.Count != other.PartyCommands.Count)
        {
            return false;
        }

        for (int i = 0; i < PartyCommands.Count; i++)
        {
            if (!PartyCommands[i].Equals(other.PartyCommands[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is BattleReplayRoundPlan other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(RoundNumber);
        for (int i = 0; i < PartyCommands.Count; i++)
        {
            hash.Add(PartyCommands[i]);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Recorded external retarget or skip decision supplied to resume a <see cref="DeadTargetPolicy.PauseForExternalDecision"/> pause.
/// </summary>
public sealed record BattleReplayExternalDecisionEntry(
    int RoundNumber,
    int SlotId,
    string ActorUnitId,
    BattleExternalTargetDecision Decision);

/// <summary>
/// Minimal authoritative battle replay contract. Stores ONLY the frozen <see cref="RpgBattleSetup"/>
/// (including <see cref="RpgBattleSetup.BattleSeed"/>), rule/policy configuration, external player
/// decision sequences (empty for full-AI battles), and optional round-by-round SHA-256 logic checksums.
/// Never stores animation frames, presentation payloads, or AI-generated commands.
/// </summary>
public sealed class BattleReplayLog
{
    private readonly Dictionary<int, BattleReplayRoundPlan> _roundPlansByRound;

    public BattleReplayLog(
        RpgBattleSetup setup,
        BattleReplayRuleConfig? ruleConfig = null,
        IEnumerable<BattleReplayRoundPlan>? roundPlans = null,
        IEnumerable<BattleReplayExternalDecisionEntry>? externalTargetDecisions = null,
        IEnumerable<BattleRoundChecksum>? logicChecksums = null)
    {
        ArgumentNullException.ThrowIfNull(setup);

        Setup = setup;
        RuleConfig = ruleConfig ?? BattleReplayRuleConfig.Default;

        var planList = new List<BattleReplayRoundPlan>();
        _roundPlansByRound = new Dictionary<int, BattleReplayRoundPlan>();
        if (roundPlans is not null)
        {
            foreach (BattleReplayRoundPlan plan in roundPlans)
            {
                if (plan is null)
                {
                    throw new ArgumentException("RoundPlans cannot contain null entries.", nameof(roundPlans));
                }

                if (!_roundPlansByRound.TryAdd(plan.RoundNumber, plan))
                {
                    throw new ArgumentException(
                        $"Duplicate round plan entry for round {plan.RoundNumber}.",
                        nameof(roundPlans));
                }

                planList.Add(plan);
            }

            planList.Sort(static (left, right) => left.RoundNumber.CompareTo(right.RoundNumber));
        }

        RoundPlans = planList.Count == 0
            ? ReadOnlyCollection<BattleReplayRoundPlan>.Empty
            : Array.AsReadOnly(planList.ToArray());

        ExternalTargetDecisions = FreezeNonNullList(externalTargetDecisions, nameof(externalTargetDecisions));
        LogicChecksums = FreezeNonNullList(logicChecksums, nameof(logicChecksums));
    }

    public RpgBattleSetup Setup { get; }

    public BattleReplayRuleConfig RuleConfig { get; }

    /// <summary>External player-planned party commands per round (empty for full-AI battles).</summary>
    public IReadOnlyList<BattleReplayRoundPlan> RoundPlans { get; }

    /// <summary>External Wait/Resume retarget or skip decisions (empty when none occurred).</summary>
    public IReadOnlyList<BattleReplayExternalDecisionEntry> ExternalTargetDecisions { get; }

    /// <summary>Optional canonical SHA-256 logic checksums per completed round and terminal battle boundary.</summary>
    public IReadOnlyList<BattleRoundChecksum> LogicChecksums { get; }

    /// <summary>
    /// Creates a minimal replay log for a full-AI battle (zero external commands and zero external target decisions),
    /// suitable for direct loading into <see cref="BattleReplayPlayer"/> from batch simulation outlier entries.
    /// </summary>
    public static BattleReplayLog CreateAutoBattleLog(
        RpgBattleSetup setup,
        BattleReplayRuleConfig? ruleConfig = null,
        IEnumerable<BattleRoundChecksum>? logicChecksums = null)
        => new(
            setup,
            ruleConfig,
            roundPlans: null,
            externalTargetDecisions: null,
            logicChecksums: logicChecksums);

    public bool TryGetRoundPlan(int roundNumber, out BattleReplayRoundPlan? plan)
        => _roundPlansByRound.TryGetValue(roundNumber, out plan);

    public BattleReplayLog WithSetup(RpgBattleSetup setup)
        => new(setup, RuleConfig, RoundPlans, ExternalTargetDecisions, LogicChecksums);

    public BattleReplayLog WithRuleConfig(BattleReplayRuleConfig ruleConfig)
        => new(Setup, ruleConfig, RoundPlans, ExternalTargetDecisions, LogicChecksums);

    public BattleReplayLog WithRoundPlans(IEnumerable<BattleReplayRoundPlan>? roundPlans)
        => new(Setup, RuleConfig, roundPlans, ExternalTargetDecisions, LogicChecksums);

    public BattleReplayLog WithExternalTargetDecisions(IEnumerable<BattleReplayExternalDecisionEntry>? externalTargetDecisions)
        => new(Setup, RuleConfig, RoundPlans, externalTargetDecisions, LogicChecksums);

    public BattleReplayLog WithLogicChecksums(IEnumerable<BattleRoundChecksum>? logicChecksums)
        => new(Setup, RuleConfig, RoundPlans, ExternalTargetDecisions, logicChecksums);

    private static IReadOnlyList<T> FreezeNonNullList<T>(IEnumerable<T>? source, string paramName)
        where T : class
    {
        if (source is null)
        {
            return ReadOnlyCollection<T>.Empty;
        }

        var list = new List<T>();
        foreach (T item in source)
        {
            if (item is null)
            {
                throw new ArgumentException($"{paramName} cannot contain null entries.", paramName);
            }

            list.Add(item);
        }

        return list.Count == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(list.ToArray());
    }
}
