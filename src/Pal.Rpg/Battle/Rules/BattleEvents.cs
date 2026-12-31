namespace Pal.Rpg.Battle.Rules;

/// <summary>Explicit semantic partition between authoritative logic events and pure presentation events.</summary>
public enum BattleEventTrack
{
    Logic = 0,
    Presentation = 1,
}

/// <summary>Controls whether pure presentation events are allocated and recorded.</summary>
public enum BattleEventMode
{
    /// <summary>Records both authoritative logic events and pure presentation events.</summary>
    Full = 0,

    /// <summary>
    /// Batch hot-path mode: skips allocating and recording all pure presentation events while
    /// preserving the exact authoritative logic event sequence byte-for-byte.
    /// </summary>
    LogicOnly = 1,
}

/// <summary>Base record for the unidirectional read-only battle event stream.</summary>
public abstract record BattleEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    BattleEventTrack Track);

/// <summary>
/// Base record for authoritative logical state events. Its <see cref="BattleEvent.SequenceNumber"/>
/// is strictly monotonic over logic events alone and is 100% identical between
/// <see cref="BattleEventMode.Full"/> and <see cref="BattleEventMode.LogicOnly"/>.
/// </summary>
public abstract record BattleLogicEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex)
    : BattleEvent(SequenceNumber, RoundNumber, WaveIndex, BattleEventTrack.Logic);

/// <summary>
/// Base record for pure audiovisual presentation events. Never allocated in
/// <see cref="BattleEventMode.LogicOnly"/> mode and excluded from logic checksums.
/// </summary>
public abstract record BattlePresentationEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int AfterLogicSequenceNumber)
    : BattleEvent(SequenceNumber, RoundNumber, WaveIndex, BattleEventTrack.Presentation);

// ----- Logic Events -----

public sealed record BattleStartedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    ulong BattleSeed,
    string EncounterId)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record WaveSpawnedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    IReadOnlyList<string> SpawnedUnitIds)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex)
{
    public bool Equals(WaveSpawnedEvent? other)
        => other is not null
            && SequenceNumber == other.SequenceNumber
            && RoundNumber == other.RoundNumber
            && WaveIndex == other.WaveIndex
            && BattleEventListEquality.SequenceEqual(SpawnedUnitIds, other.SpawnedUnitIds);

    public override int GetHashCode()
        => HashCode.Combine(SequenceNumber, RoundNumber, WaveIndex, BattleEventListEquality.GetSequenceHashCode(SpawnedUnitIds));
}

public sealed record RoundStartedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record ActionStartedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    BattleCommand Command,
    bool IsExtraAction,
    string? SourceReason)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record ActionSkippedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    string Reason,
    BattleCommand? Command)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record ActionCompletedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    BattleCommand Command)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record TargetRetargetedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    IReadOnlyList<string> OriginalTargetUnitIds,
    IReadOnlyList<string> ResolvedTargetUnitIds,
    bool WasExternalDecision)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex)
{
    public bool Equals(TargetRetargetedEvent? other)
        => other is not null
            && SequenceNumber == other.SequenceNumber
            && RoundNumber == other.RoundNumber
            && WaveIndex == other.WaveIndex
            && SlotId == other.SlotId
            && string.Equals(ActorUnitId, other.ActorUnitId, StringComparison.Ordinal)
            && WasExternalDecision == other.WasExternalDecision
            && BattleEventListEquality.SequenceEqual(OriginalTargetUnitIds, other.OriginalTargetUnitIds)
            && BattleEventListEquality.SequenceEqual(ResolvedTargetUnitIds, other.ResolvedTargetUnitIds);

    public override int GetHashCode()
        => HashCode.Combine(
            SequenceNumber,
            RoundNumber,
            WaveIndex,
            SlotId,
            ActorUnitId,
            WasExternalDecision,
            BattleEventListEquality.GetSequenceHashCode(OriginalTargetUnitIds),
            BattleEventListEquality.GetSequenceHashCode(ResolvedTargetUnitIds));
}

public sealed record WaitingForExternalDecisionEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    BattleCommand OriginalCommand,
    IReadOnlyList<string> ValidTargetUnitIds)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex)
{
    public bool Equals(WaitingForExternalDecisionEvent? other)
        => other is not null
            && SequenceNumber == other.SequenceNumber
            && RoundNumber == other.RoundNumber
            && WaveIndex == other.WaveIndex
            && SlotId == other.SlotId
            && string.Equals(ActorUnitId, other.ActorUnitId, StringComparison.Ordinal)
            && EqualityComparer<BattleCommand>.Default.Equals(OriginalCommand, other.OriginalCommand)
            && BattleEventListEquality.SequenceEqual(ValidTargetUnitIds, other.ValidTargetUnitIds);

    public override int GetHashCode()
        => HashCode.Combine(
            SequenceNumber,
            RoundNumber,
            WaveIndex,
            SlotId,
            ActorUnitId,
            OriginalCommand,
            BattleEventListEquality.GetSequenceHashCode(ValidTargetUnitIds));
}

public sealed record DamageResolvedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    string TargetUnitId,
    string SourceId,
    DamageBreakdown Breakdown,
    int TargetHpBefore,
    int TargetHpAfter)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record HealResolvedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    string TargetUnitId,
    string SourceId,
    int RawHealAmount,
    int ActualHealAmount,
    int TargetHpBefore,
    int TargetHpAfter)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record ItemConsumedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    string ItemId,
    string? TargetUnitId,
    int RemainingCount)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record DefendAppliedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    string EffectId,
    int DurationSteps)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record EscapeAttemptedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int SlotId,
    string ActorUnitId,
    bool Succeeded,
    int ChanceBps,
    int RollBps,
    string? FailureReason)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record ExtraActionScheduledEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int InsertedSlotId,
    string ActorUnitId,
    BattleCommand Command,
    string SourceReason,
    int ActorExtraActionCountInRound)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record ActionCapReachedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    string ActorUnitId,
    string CapKind,
    int Limit,
    string SourceReason)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record UnitDefeatedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    string UnitId,
    BattleTeam Team,
    string? DefeatedByUnitId,
    int CancelledPendingSlotCount)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record GasSteppedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int StepsAdvanced,
    int UnitsStepped,
    int TotalPeriodicExecutions,
    int TotalExpiredEffects)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record RoundCompletedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record BattleEndedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    BattleOutcome Outcome,
    int TotalRounds,
    string? Reason)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record DirectorRuleTriggeredEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    string RuleId,
    string HookName,
    bool WasOnce)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record DirectorDiagnosticEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    string Code,
    string Detail)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

public sealed record ReinforcementSpawnedEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    string RuleId,
    string UnitId,
    string EnemyId,
    int PreferredFormationSlot,
    int ResolvedFormationSlot)
    : BattleLogicEvent(SequenceNumber, RoundNumber, WaveIndex);

// ----- Pure Presentation Events -----

public sealed record PlayCuePresentationEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int AfterLogicSequenceNumber,
    string CueId,
    string? TargetUnitId)
    : BattlePresentationEvent(SequenceNumber, RoundNumber, WaveIndex, AfterLogicSequenceNumber);

public sealed record ShowBannerTextPresentationEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int AfterLogicSequenceNumber,
    string TextKey)
    : BattlePresentationEvent(SequenceNumber, RoundNumber, WaveIndex, AfterLogicSequenceNumber);

public sealed record ChangeBgmPresentationEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int AfterLogicSequenceNumber,
    string BgmCueId)
    : BattlePresentationEvent(SequenceNumber, RoundNumber, WaveIndex, AfterLogicSequenceNumber);

public sealed record PlayBattleScriptPresentationEvent(
    int SequenceNumber,
    int RoundNumber,
    int WaveIndex,
    int AfterLogicSequenceNumber,
    string ScriptId,
    string? EntryNode)
    : BattlePresentationEvent(SequenceNumber, RoundNumber, WaveIndex, AfterLogicSequenceNumber);

internal static class BattleEventListEquality
{
    internal static bool SequenceEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    internal static int GetSequenceHashCode(IReadOnlyList<string>? list)
    {
        if (list is null || list.Count == 0)
        {
            return 0;
        }

        var hash = new HashCode();
        for (int i = 0; i < list.Count; i++)
        {
            hash.Add(list[i], StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }
}
