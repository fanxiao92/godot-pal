using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Rpg.Battle.Rules;

namespace Pal.Rpg.Battle.Replay;

/// <summary>
/// Read-only diagnostic projection of a single live GAS effect instance on a combatant,
/// explicitly surfacing effective vs suppressed projection state (ADR-0024), remaining steps,
/// group stack counts, and provenance source.
/// </summary>
public sealed record BattleReplayActiveEffectView(
    string EffectId,
    bool IsEffective,
    bool IsInfinite,
    int? RemainingSteps,
    int? PeriodSteps,
    int PeriodElapsedSteps,
    int StackCount,
    int EffectiveStackCount,
    string SourceId,
    string? SourceCategory)
{
    public bool IsSuppressed => !IsEffective;
}

/// <summary>Read-only diagnostic snapshot of a single combatant at a replay step.</summary>
public sealed record BattleReplayUnitView(
    string UnitId,
    BattleTeam Team,
    int FormationSlot,
    string DisplayNameKey,
    string? EnemyId,
    int EffectiveLevel,
    string? ActiveAiPolicyId,
    bool IsAlive,
    int CurrentHp,
    int MaxHp,
    int CurrentMp,
    int MaxMp,
    int Atk,
    int Mag,
    int Def,
    int Spd,
    int Flee,
    int ResWind,
    int ResThunder,
    int ResWater,
    int ResFire,
    int ResEarth,
    int ResPoison,
    IReadOnlyList<string> ActiveTags,
    IReadOnlyList<BattleReplayActiveEffectView> ActiveEffects)
{
    internal static BattleReplayUnitView FromSnapshot(BattleUnitSnapshot snapshot)
    {
        IReadOnlyList<BattleReplayActiveEffectView> effectViews = BuildEffectViews(snapshot.ActiveEffects);
        return new BattleReplayUnitView(
            snapshot.UnitId,
            snapshot.Team,
            snapshot.FormationSlot,
            snapshot.DisplayNameKey,
            snapshot.EnemyId,
            snapshot.EffectiveLevel,
            snapshot.ActiveAiPolicyId,
            snapshot.IsAlive,
            snapshot.CurrentHp,
            snapshot.MaxHp,
            snapshot.CurrentMp,
            snapshot.MaxMp,
            snapshot.Atk,
            snapshot.Mag,
            snapshot.Def,
            snapshot.Spd,
            snapshot.Flee,
            snapshot.ResWind,
            snapshot.ResThunder,
            snapshot.ResWater,
            snapshot.ResFire,
            snapshot.ResEarth,
            snapshot.ResPoison,
            snapshot.ActiveTags,
            effectViews);
    }

    private static IReadOnlyList<BattleReplayActiveEffectView> BuildEffectViews(IReadOnlyList<ActiveEffectInstance> activeEffects)
    {
        if (activeEffects.Count == 0)
        {
            return ReadOnlyCollection<BattleReplayActiveEffectView>.Empty;
        }

        // Count total and effective stacks per EffectId (matching EffectStackResolver's OrdinalIgnoreCase grouping).
        var totalStacksByEffectId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var effectiveStacksByEffectId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < activeEffects.Count; i++)
        {
            ActiveEffectInstance inst = activeEffects[i];
            totalStacksByEffectId.TryGetValue(inst.EffectId, out int total);
            totalStacksByEffectId[inst.EffectId] = total + 1;

            if (inst.IsEffective)
            {
                effectiveStacksByEffectId.TryGetValue(inst.EffectId, out int effCount);
                effectiveStacksByEffectId[inst.EffectId] = effCount + 1;
            }
        }

        var sorted = new ActiveEffectInstance[activeEffects.Count];
        for (int i = 0; i < activeEffects.Count; i++)
        {
            sorted[i] = activeEffects[i];
        }

        Array.Sort(sorted, BattleLogicChecksum.CompareActiveEffects);

        var views = new BattleReplayActiveEffectView[sorted.Length];
        for (int i = 0; i < sorted.Length; i++)
        {
            ActiveEffectInstance inst = sorted[i];
            totalStacksByEffectId.TryGetValue(inst.EffectId, out int totalStacks);
            effectiveStacksByEffectId.TryGetValue(inst.EffectId, out int effectiveStacks);

            views[i] = new BattleReplayActiveEffectView(
                inst.EffectId,
                inst.IsEffective,
                inst.IsInfinite,
                inst.RemainingSteps,
                inst.PeriodSteps,
                inst.PeriodElapsedSteps,
                totalStacks,
                effectiveStacks,
                inst.Source.Id,
                inst.Source.Category);
        }

        return Array.AsReadOnly(views);
    }
}

/// <summary>Structured damage breakdown record produced during a replay action step.</summary>
public sealed record BattleReplayDamageEntry(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    string TargetUnitId,
    string SourceId,
    DamageBreakdown Breakdown,
    int TargetHpBefore,
    int TargetHpAfter);

/// <summary>Overall verification status of replay logic checksums against expected log checksums.</summary>
public enum BattleChecksumVerificationStatus
{
    /// <summary>The replay log did not carry expected logic checksums.</summary>
    NotProvided = 0,

    /// <summary>All reached checksum boundaries matched expected SHA-256 digests.</summary>
    Verified = 1,

    /// <summary>At least one boundary digest or boundary count diverged from expected checksums.</summary>
    Mismatch = 2,

    /// <summary>Expected checksums were provided, but no checksum boundary has been reached yet and the battle has not ended.</summary>
    Pending = 3,
}

/// <summary>Per-boundary expected vs actual SHA-256 logic checksum comparison result.</summary>
public sealed record BattleChecksumEntryResult(
    int RoundNumber,
    BattleChecksumBoundaryKind BoundaryKind,
    string? ExpectedSha256Hex,
    string? ActualSha256Hex,
    bool IsMatch,
    string? MismatchDetail);

/// <summary>Immutable checksum verification summary attached to every <see cref="BattleReplayStepView"/>.</summary>
public sealed class BattleChecksumVerificationReport
{
    public BattleChecksumVerificationReport(
        BattleChecksumVerificationStatus status,
        IReadOnlyList<BattleRoundChecksum> expectedChecksums,
        IReadOnlyList<BattleRoundChecksum> actualChecksums,
        IReadOnlyList<BattleChecksumEntryResult> entries)
    {
        Status = status;
        ExpectedChecksums = expectedChecksums;
        ActualChecksums = actualChecksums;
        Entries = entries;

        for (int i = 0; i < entries.Count; i++)
        {
            if (!entries[i].IsMatch)
            {
                FirstMismatch = entries[i];
                break;
            }
        }
    }

    public BattleChecksumVerificationStatus Status { get; }

    public bool HasMismatch => Status == BattleChecksumVerificationStatus.Mismatch;

    public IReadOnlyList<BattleRoundChecksum> ExpectedChecksums { get; }

    public IReadOnlyList<BattleRoundChecksum> ActualChecksums { get; }

    public IReadOnlyList<BattleChecksumEntryResult> Entries { get; }

    public BattleChecksumEntryResult? FirstMismatch { get; }

    internal static BattleChecksumVerificationReport Evaluate(
        IReadOnlyList<BattleRoundChecksum> expected,
        IReadOnlyList<BattleRoundChecksum> actual,
        bool isBattleEnded)
    {
        IReadOnlyList<BattleRoundChecksum> frozenActual = actual.Count == 0
            ? ReadOnlyCollection<BattleRoundChecksum>.Empty
            : Array.AsReadOnly(actual.ToArray());

        if (expected.Count == 0)
        {
            return new BattleChecksumVerificationReport(
                BattleChecksumVerificationStatus.NotProvided,
                expected,
                frozenActual,
                ReadOnlyCollection<BattleChecksumEntryResult>.Empty);
        }

        if (frozenActual.Count == 0 && !isBattleEnded)
        {
            return new BattleChecksumVerificationReport(
                BattleChecksumVerificationStatus.Pending,
                expected,
                frozenActual,
                ReadOnlyCollection<BattleChecksumEntryResult>.Empty);
        }

        var results = new List<BattleChecksumEntryResult>(Math.Max(expected.Count, frozenActual.Count));
        bool anyMismatch = false;

        int compareCount = isBattleEnded
            ? Math.Max(expected.Count, frozenActual.Count)
            : frozenActual.Count;

        for (int i = 0; i < compareCount; i++)
        {
            bool hasExpected = i < expected.Count;
            bool hasActual = i < frozenActual.Count;

            if (hasExpected && hasActual)
            {
                BattleRoundChecksum exp = expected[i];
                BattleRoundChecksum act = frozenActual[i];
                bool boundaryMatches = exp.RoundNumber == act.RoundNumber
                    && exp.BoundaryKind == act.BoundaryKind;
                bool hashMatches = string.Equals(exp.Sha256Hex, act.Sha256Hex, StringComparison.Ordinal);
                bool isMatch = boundaryMatches && hashMatches;
                string? detail = isMatch
                    ? null
                    : !boundaryMatches
                        ? $"Boundary mismatch at index {i}: expected ({exp.RoundNumber}, {exp.BoundaryKind}) but got ({act.RoundNumber}, {act.BoundaryKind})."
                        : $"SHA-256 mismatch at round {act.RoundNumber} ({act.BoundaryKind}): expected {exp.Sha256Hex}, actual {act.Sha256Hex}.";

                if (!isMatch)
                {
                    anyMismatch = true;
                }

                results.Add(new BattleChecksumEntryResult(
                    act.RoundNumber,
                    act.BoundaryKind,
                    exp.Sha256Hex,
                    act.Sha256Hex,
                    isMatch,
                    detail));
            }
            else if (hasActual)
            {
                BattleRoundChecksum act = frozenActual[i];
                anyMismatch = true;
                results.Add(new BattleChecksumEntryResult(
                    act.RoundNumber,
                    act.BoundaryKind,
                    ExpectedSha256Hex: null,
                    act.Sha256Hex,
                    IsMatch: false,
                    MismatchDetail: $"Unexpected extra checksum boundary at round {act.RoundNumber} ({act.BoundaryKind})."));
            }
            else
            {
                BattleRoundChecksum exp = expected[i];
                anyMismatch = true;
                results.Add(new BattleChecksumEntryResult(
                    exp.RoundNumber,
                    exp.BoundaryKind,
                    exp.Sha256Hex,
                    ActualSha256Hex: null,
                    IsMatch: false,
                    MismatchDetail: $"Expected checksum boundary at round {exp.RoundNumber} ({exp.BoundaryKind}) was not reached before battle end."));
            }
        }

        BattleChecksumVerificationStatus status = anyMismatch
            ? BattleChecksumVerificationStatus.Mismatch
            : BattleChecksumVerificationStatus.Verified;

        return new BattleChecksumVerificationReport(
            status,
            expected,
            frozenActual,
            results.Count == 0
                ? ReadOnlyCollection<BattleChecksumEntryResult>.Empty
                : Array.AsReadOnly(results.ToArray()));
    }
}

/// <summary>
/// Complete immutable diagnostic snapshot exposed at every step of <see cref="BattleReplayPlayer"/>.
/// </summary>
public sealed class BattleReplayStepView
{
    public BattleReplayStepView(
        int actionIndex,
        int executedRoundNumber,
        int currentRound,
        int currentWaveIndex,
        BattleSessionPhase phase,
        BattleOutcome outcome,
        int? executedSlotId,
        string? actorUnitId,
        bool roundEnded,
        ulong randomState,
        IReadOnlyList<string> battlefieldRuleTags,
        IReadOnlyList<string> consumedDirectorOnceRuleIds,
        IReadOnlyList<BattleReplayUnitView> units,
        IReadOnlyList<BattleItemStockState> itemStocks,
        IReadOnlyList<BattleLogicEvent> stepLogicEvents,
        IReadOnlyList<BattlePresentationEvent> stepPresentationEvents,
        IReadOnlyList<BattleReplayDamageEntry> stepDamageBreakdowns,
        IReadOnlyList<DirectorRuleTriggeredEvent> stepDirectorTriggers,
        IReadOnlyList<DirectorRuleTriggeredEvent> cumulativeDirectorTriggers,
        IReadOnlyList<BattlePresentationEvent> cumulativePresentationTimeline,
        BattleOutcomeSnapshot? outcomeSnapshot,
        BattleChecksumVerificationReport checksumVerification)
    {
        ActionIndex = actionIndex;
        ExecutedRoundNumber = executedRoundNumber;
        CurrentRound = currentRound;
        CurrentWaveIndex = currentWaveIndex;
        Phase = phase;
        Outcome = outcome;
        ExecutedSlotId = executedSlotId;
        ActorUnitId = actorUnitId;
        RoundEnded = roundEnded;
        RandomState = randomState;
        BattlefieldRuleTags = battlefieldRuleTags;
        ConsumedDirectorOnceRuleIds = consumedDirectorOnceRuleIds;
        Units = units;
        ItemStocks = itemStocks;
        StepLogicEvents = stepLogicEvents;
        StepPresentationEvents = stepPresentationEvents;
        StepDamageBreakdowns = stepDamageBreakdowns;
        StepDirectorTriggers = stepDirectorTriggers;
        CumulativeDirectorTriggers = cumulativeDirectorTriggers;
        CumulativePresentationTimeline = cumulativePresentationTimeline;
        OutcomeSnapshot = outcomeSnapshot;
        ChecksumVerification = checksumVerification;
    }

    public int ActionIndex { get; }

    public int ExecutedRoundNumber { get; }

    public int CurrentRound { get; }

    public int CurrentWaveIndex { get; }

    public BattleSessionPhase Phase { get; }

    public BattleOutcome Outcome { get; }

    public int? ExecutedSlotId { get; }

    public string? ActorUnitId { get; }

    public bool RoundEnded { get; }

    public ulong RandomState { get; }

    public IReadOnlyList<string> BattlefieldRuleTags { get; }

    public IReadOnlyList<string> ConsumedDirectorOnceRuleIds { get; }

    public IReadOnlyList<BattleReplayUnitView> Units { get; }

    public IReadOnlyList<BattleItemStockState> ItemStocks { get; }

    public IReadOnlyList<BattleLogicEvent> StepLogicEvents { get; }

    public IReadOnlyList<BattlePresentationEvent> StepPresentationEvents { get; }

    public IReadOnlyList<BattleReplayDamageEntry> StepDamageBreakdowns { get; }

    public IReadOnlyList<DirectorRuleTriggeredEvent> StepDirectorTriggers { get; }

    public IReadOnlyList<DirectorRuleTriggeredEvent> CumulativeDirectorTriggers { get; }

    public IReadOnlyList<BattlePresentationEvent> CumulativePresentationTimeline { get; }

    public BattleOutcomeSnapshot? OutcomeSnapshot { get; }

    public BattleChecksumVerificationReport ChecksumVerification { get; }

    public bool TryGetUnit(string unitId, out BattleReplayUnitView? unit)
    {
        if (!string.IsNullOrWhiteSpace(unitId))
        {
            for (int i = 0; i < Units.Count; i++)
            {
                if (string.Equals(Units[i].UnitId, unitId, StringComparison.Ordinal))
                {
                    unit = Units[i];
                    return true;
                }
            }
        }

        unit = null;
        return false;
    }

    public BattleReplayUnitView GetUnit(string unitId)
    {
        if (TryGetUnit(unitId, out BattleReplayUnitView? unit) && unit is not null)
        {
            return unit;
        }

        throw new KeyNotFoundException($"Unit '{unitId}' does not exist in replay step {ActionIndex}.");
    }
}
