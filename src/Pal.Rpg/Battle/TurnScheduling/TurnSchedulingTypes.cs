namespace Pal.Rpg.Battle.TurnScheduling;

public enum TurnSchedulerState
{
    Idle = 0,
    Running = 1,
    Waiting = 2,
    RoundEndPending = 3,
    RoundCompleted = 4,
    Terminated = 5,
}

public enum TurnActionSlotStatus
{
    Pending = 0,
    Active = 1,
    Completed = 2,
    Skipped = 3,
    Cancelled = 4,
}

public enum TurnScheduleError
{
    None = 0,
    InvalidState = 1,
    InvalidRoundNumber = 2,
    EmptyActorId = 3,
    EmptyInitialSlots = 4,
    SlotLimitExceeded = 5,
    SlotNotFound = 6,
    SlotNotPending = 7,
    NoActiveSlot = 8,
    AlreadyWaiting = 9,
    NotWaiting = 10,
    RoundEndAlreadyAcknowledged = 11,
}

public readonly record struct TurnActionRequest<TActionPayload>(string ActorId, TActionPayload Payload);

public readonly record struct TurnActionSlot<TActionPayload>(
    int SlotId,
    string ActorId,
    TActionPayload Payload,
    TurnActionSlotStatus Status);
