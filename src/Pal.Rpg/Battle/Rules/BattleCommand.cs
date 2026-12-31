using System.Collections.ObjectModel;

namespace Pal.Rpg.Battle.Rules;

/// <summary>Side affiliation of a combatant in a battle session.</summary>
public enum BattleTeam
{
    Party = 0,
    Enemy = 1,
}

/// <summary>Terminal outcome of a battle session.</summary>
public enum BattleOutcome
{
    None = 0,
    Victory = 1,
    Defeat = 2,
    Escaped = 3,
    RoundLimitReached = 4,
}

/// <summary>High-level lifecycle phase of a <see cref="BattleSession"/>.</summary>
public enum BattleSessionPhase
{
    Planning = 0,
    Executing = 1,
    WaitingForExternalDecision = 2,
    Ended = 3,
}

/// <summary>Unified command kinds shared by player planning and pluggable AI decision providers.</summary>
public enum BattleCommandKind
{
    Attack = 0,
    Ability = 1,
    Item = 2,
    Defend = 3,
    Escape = 4,
}

/// <summary>Planning validation and submission errors.</summary>
public enum BattlePlanError
{
    None = 0,
    InvalidPhase = 1,
    NullCommand = 2,
    UnknownUnit = 3,
    UnitNotPartyMember = 4,
    UnitNotAlive = 5,
    InvalidCommandKind = 6,
    MissingAbilityId = 7,
    MissingItemId = 8,
    UnknownItem = 9,
    ItemNotBattleUsable = 10,
    ItemsDisabledByBattlefieldRule = 11,
    InsufficientAvailableItemStock = 12,
    IncompletePartyPlan = 13,
    SchedulerError = 14,
}

/// <summary>
/// Serializable, immutable, stable-ID battle command shared by players, AI, replay logs,
/// and future server verification. Holds zero live object references.
/// </summary>
public sealed class BattleCommand : IEquatable<BattleCommand>
{
    public BattleCommand(
        string actorUnitId,
        BattleCommandKind kind,
        string? abilityId = null,
        string? itemId = null,
        IEnumerable<string>? targetUnitIds = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorUnitId);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Invalid BattleCommandKind.");
        }

        ActorUnitId = actorUnitId;
        Kind = kind;
        AbilityId = string.IsNullOrWhiteSpace(abilityId) ? null : abilityId;
        ItemId = string.IsNullOrWhiteSpace(itemId) ? null : itemId;
        TargetUnitIds = FreezeTargets(targetUnitIds);
    }

    public string ActorUnitId { get; }

    public BattleCommandKind Kind { get; }

    public string? AbilityId { get; }

    public string? ItemId { get; }

    public IReadOnlyList<string> TargetUnitIds { get; }

    public static BattleCommand Attack(string actorUnitId, string targetUnitId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetUnitId);
        return new BattleCommand(actorUnitId, BattleCommandKind.Attack, targetUnitIds: [targetUnitId]);
    }

    public static BattleCommand Ability(string actorUnitId, string abilityId, params string[] targetUnitIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(abilityId);
        return new BattleCommand(actorUnitId, BattleCommandKind.Ability, abilityId: abilityId, targetUnitIds: targetUnitIds);
    }

    public static BattleCommand Ability(string actorUnitId, string abilityId, IEnumerable<string>? targetUnitIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(abilityId);
        return new BattleCommand(actorUnitId, BattleCommandKind.Ability, abilityId: abilityId, targetUnitIds: targetUnitIds);
    }

    public static BattleCommand Item(string actorUnitId, string itemId, string? targetUnitId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        string[]? targets = string.IsNullOrWhiteSpace(targetUnitId) ? null : [targetUnitId];
        return new BattleCommand(actorUnitId, BattleCommandKind.Item, itemId: itemId, targetUnitIds: targets);
    }

    public static BattleCommand Defend(string actorUnitId)
        => new(actorUnitId, BattleCommandKind.Defend);

    public static BattleCommand Escape(string actorUnitId)
        => new(actorUnitId, BattleCommandKind.Escape);

    public BattleCommand WithTargets(IEnumerable<string>? targetUnitIds)
        => new(ActorUnitId, Kind, AbilityId, ItemId, targetUnitIds);

    public bool Equals(BattleCommand? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        if (Kind != other.Kind
            || !string.Equals(ActorUnitId, other.ActorUnitId, StringComparison.Ordinal)
            || !string.Equals(AbilityId, other.AbilityId, StringComparison.Ordinal)
            || !string.Equals(ItemId, other.ItemId, StringComparison.Ordinal)
            || TargetUnitIds.Count != other.TargetUnitIds.Count)
        {
            return false;
        }

        for (int i = 0; i < TargetUnitIds.Count; i++)
        {
            if (!string.Equals(TargetUnitIds[i], other.TargetUnitIds[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is BattleCommand other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ActorUnitId, StringComparer.Ordinal);
        hash.Add(Kind);
        hash.Add(AbilityId, StringComparer.Ordinal);
        hash.Add(ItemId, StringComparer.Ordinal);
        for (int i = 0; i < TargetUnitIds.Count; i++)
        {
            hash.Add(TargetUnitIds[i], StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    private static IReadOnlyList<string> FreezeTargets(IEnumerable<string>? source)
    {
        if (source is null)
        {
            return ReadOnlyCollection<string>.Empty;
        }

        var list = new List<string>();
        foreach (string target in source)
        {
            if (!string.IsNullOrWhiteSpace(target))
            {
                list.Add(target);
            }
        }

        return list.Count == 0
            ? ReadOnlyCollection<string>.Empty
            : Array.AsReadOnly(list.ToArray());
    }
}

/// <summary>External caller decision kind when a session pauses on an invalidated target.</summary>
public enum ExternalTargetDecisionKind
{
    Retarget = 0,
    Skip = 1,
}

/// <summary>Immutable external decision supplied to resume a paused target-invalidation wait.</summary>
public sealed class BattleExternalTargetDecision : IEquatable<BattleExternalTargetDecision>
{
    public BattleExternalTargetDecision(ExternalTargetDecisionKind kind, IEnumerable<string>? targetUnitIds = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Invalid ExternalTargetDecisionKind.");
        }

        Kind = kind;
        if (targetUnitIds is null)
        {
            TargetUnitIds = ReadOnlyCollection<string>.Empty;
        }
        else
        {
            var list = new List<string>();
            foreach (string id in targetUnitIds)
            {
                if (!string.IsNullOrWhiteSpace(id))
                {
                    list.Add(id);
                }
            }

            TargetUnitIds = list.Count == 0
                ? ReadOnlyCollection<string>.Empty
                : Array.AsReadOnly(list.ToArray());
        }
    }

    public ExternalTargetDecisionKind Kind { get; }

    public IReadOnlyList<string> TargetUnitIds { get; }

    public static BattleExternalTargetDecision Retarget(string targetUnitId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetUnitId);
        return new BattleExternalTargetDecision(ExternalTargetDecisionKind.Retarget, [targetUnitId]);
    }

    public static BattleExternalTargetDecision Retarget(IEnumerable<string> targetUnitIds)
    {
        ArgumentNullException.ThrowIfNull(targetUnitIds);
        return new BattleExternalTargetDecision(ExternalTargetDecisionKind.Retarget, targetUnitIds);
    }

    public static BattleExternalTargetDecision Skip()
        => new(ExternalTargetDecisionKind.Skip);

    public bool Equals(BattleExternalTargetDecision? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || Kind != other.Kind || TargetUnitIds.Count != other.TargetUnitIds.Count)
        {
            return false;
        }

        for (int i = 0; i < TargetUnitIds.Count; i++)
        {
            if (!string.Equals(TargetUnitIds[i], other.TargetUnitIds[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is BattleExternalTargetDecision other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        for (int i = 0; i < TargetUnitIds.Count; i++)
        {
            hash.Add(TargetUnitIds[i], StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Read-only description of the active pause waiting for external target resolution.</summary>
public sealed record BattlePendingExternalDecision(
    int RoundNumber,
    int SlotId,
    string ActorUnitId,
    BattleCommand OriginalCommand,
    IReadOnlyList<string> ValidTargetUnitIds);
