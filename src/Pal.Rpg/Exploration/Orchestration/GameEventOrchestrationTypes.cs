using System.Globalization;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Exploration.Orchestration;

/// <summary>
/// Strongly typed non-empty source key used to deduplicate in-flight and queued exploration game events.
/// </summary>
public readonly record struct GameEventSourceKey : IComparable<GameEventSourceKey>
{
    public GameEventSourceKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Event source key must be non-empty and non-whitespace.", nameof(value));
        }

        Value = value;
    }

    public static GameEventSourceKey Invalid => default;

    public string Value { get; }

    public bool IsValid => !string.IsNullOrWhiteSpace(Value);

    public static bool TryCreate(string? value, out GameEventSourceKey sourceKey)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            sourceKey = Invalid;
            return false;
        }

        sourceKey = new GameEventSourceKey(value);
        return true;
    }

    public int CompareTo(GameEventSourceKey other)
        => StringComparer.Ordinal.Compare(Value, other.Value);

    public static bool operator <(GameEventSourceKey left, GameEventSourceKey right)
        => left.CompareTo(right) < 0;

    public static bool operator <=(GameEventSourceKey left, GameEventSourceKey right)
        => left.CompareTo(right) <= 0;

    public static bool operator >(GameEventSourceKey left, GameEventSourceKey right)
        => left.CompareTo(right) > 0;

    public static bool operator >=(GameEventSourceKey left, GameEventSourceKey right)
        => left.CompareTo(right) >= 0;

    public override string ToString()
        => IsValid ? Value : "GameEventSourceKey(Invalid)";
}

/// <summary>
/// Monotonically increasing identifier assigned to each accepted exploration game event instance.
/// Also defines deterministic FIFO enqueue ordering within the same priority tier.
/// </summary>
public readonly record struct GameEventInstanceId(ulong Value) : IComparable<GameEventInstanceId>
{
    public static GameEventInstanceId Invalid => default;

    public bool IsValid => Value != 0UL;

    public int CompareTo(GameEventInstanceId other)
        => Value.CompareTo(other.Value);

    public static bool operator <(GameEventInstanceId left, GameEventInstanceId right)
        => left.Value < right.Value;

    public static bool operator <=(GameEventInstanceId left, GameEventInstanceId right)
        => left.Value <= right.Value;

    public static bool operator >(GameEventInstanceId left, GameEventInstanceId right)
        => left.Value > right.Value;

    public static bool operator >=(GameEventInstanceId left, GameEventInstanceId right)
        => left.Value >= right.Value;

    public override string ToString()
        => IsValid
            ? string.Create(CultureInfo.InvariantCulture, $"GameEventInstanceId({Value})")
            : "GameEventInstanceId(Invalid)";
}

/// <summary>
/// Explicit synchronous execution phase of <see cref="GameEventOrchestrator"/>.
/// </summary>
public enum GameEventOrchestratorPhase
{
    Idle = 0,
    Running = 1,
}

/// <summary>
/// Outcome of submitting a <see cref="GameEventRequest"/> to <see cref="GameEventOrchestrator"/>.
/// </summary>
public enum GameEventSubmissionOutcome
{
    Started = 0,
    Enqueued = 1,
    Rejected = 2,
}

/// <summary>
/// Structured reason why a submitted event request was rejected before entering the queue or starting.
/// </summary>
public enum GameEventRejectionReason
{
    None = 0,
    InvalidEventId = 1,
    InvalidSourceKey = 2,
    InvalidInteractionRequestId = 3,
    Deduplicated = 4,
    PreStartValidationFailed = 5,
}

/// <summary>
/// Structured reason why a queued event was dropped before starting.
/// </summary>
public enum GameEventDropReason
{
    PreStartValidationFailed = 1,
}

/// <summary>
/// Structured error code for synchronous orchestrator state transition commands.
/// </summary>
public enum GameEventOrchestratorError
{
    None = 0,
    NoActiveEvent = 1,
    ActiveEventMismatch = 2,
    InvalidPendingInput = 3,
}

/// <summary>
/// Kind of pending exploration input staged in the exploration input gate before conversion to an event request.
/// </summary>
public enum PendingExplorationInputKind
{
    None = 0,
    Investigate = 1,
    Menu = 2,
}

/// <summary>
/// Lightweight value object representing a pending exploration input staged before step arrival arbitration.
/// </summary>
public readonly record struct PendingExplorationInput
{
    public PendingExplorationInput(PendingExplorationInputKind kind, string? payload = null)
    {
        Kind = kind;
        Payload = payload;
    }

    public static PendingExplorationInput None => default;

    public PendingExplorationInputKind Kind { get; }

    public string? Payload { get; }

    public bool IsValid => Kind != PendingExplorationInputKind.None;

    public static PendingExplorationInput Investigate(string? payload = null)
        => new(PendingExplorationInputKind.Investigate, payload);

    public static PendingExplorationInput Menu(string? payload = null)
        => new(PendingExplorationInputKind.Menu, payload);
}

/// <summary>
/// Structured reason why a staged pending exploration input was discarded instead of released.
/// </summary>
public enum PendingInputDiscardReason
{
    SupersededByContactEvent = 1,
    SupersededByEvent = 2,
    InputLocked = 3,
    InputLockReleased = 4,
}

/// <summary>
/// Immutable request submitted to <see cref="GameEventOrchestrator"/> for exclusive exploration control.
/// </summary>
public sealed class GameEventRequest
{
    public GameEventRequest(
        string eventId,
        GameEventSourceKey sourceKey,
        int priority = 0,
        InteractionRequestId? interactionRequestId = null,
        Func<bool>? preStartValidator = null)
    {
        EventId = eventId;
        SourceKey = sourceKey;
        Priority = priority;
        InteractionRequestId = interactionRequestId;
        PreStartValidator = preStartValidator;
    }

    public string EventId { get; }

    public GameEventSourceKey SourceKey { get; }

    public int Priority { get; }

    public InteractionRequestId? InteractionRequestId { get; }

    public Func<bool>? PreStartValidator { get; }
}

/// <summary>
/// Immutable snapshot of the currently running exclusive exploration event.
/// </summary>
public sealed record ActiveGameEventSnapshot(
    GameEventInstanceId InstanceId,
    string EventId,
    GameEventSourceKey SourceKey,
    int Priority,
    InteractionRequestId? InteractionRequestId,
    GrantSource GrantSource);

/// <summary>
/// Immutable snapshot of an event waiting in the orchestrator queue.
/// </summary>
public sealed record QueuedGameEventSnapshot(
    GameEventInstanceId InstanceId,
    string EventId,
    GameEventSourceKey SourceKey,
    int Priority,
    InteractionRequestId? InteractionRequestId);