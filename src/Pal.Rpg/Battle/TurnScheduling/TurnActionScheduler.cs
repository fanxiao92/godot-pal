namespace Pal.Rpg.Battle.TurnScheduling;

public sealed class TurnActionScheduler<TActionPayload>
{
    public const int DefaultMaxSlotsPerRound = 64;

    private readonly List<TurnActionSlot<TActionPayload>> _slots = [];
    private int _nextSlotId = 1;
    private int _activeIndex = -1;
    private int _nextSearchIndex;
    private int _insertAfterIndex = -1;

    public TurnActionScheduler(int maxSlotsPerRound = DefaultMaxSlotsPerRound)
    {
        if (maxSlotsPerRound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSlotsPerRound), maxSlotsPerRound, "Maximum slots per round must be positive.");
        }

        MaxSlotsPerRound = maxSlotsPerRound;
    }

    public int MaxSlotsPerRound { get; }

    public TurnSchedulerState State { get; private set; } = TurnSchedulerState.Idle;

    public int RoundNumber { get; private set; }

    public TurnActionSlot<TActionPayload>? ActiveSlot =>
        State is TurnSchedulerState.Running or TurnSchedulerState.Waiting && _activeIndex >= 0
            ? _slots[_activeIndex]
            : null;

    public int TotalEnqueuedSlotsInRound { get; private set; }

    public int PendingCount { get; private set; }

    public IReadOnlyList<TurnActionSlot<TActionPayload>> GetSlots() => _slots.ToArray();

    public bool TryGetSlot(int slotId, out TurnActionSlot<TActionPayload> slot)
    {
        if (slotId >= 1)
        {
            for (var i = 0; i < _slots.Count; i++)
            {
                if (_slots[i].SlotId == slotId)
                {
                    slot = _slots[i];
                    return true;
                }
            }
        }

        slot = default;
        return false;
    }

    public TurnScheduleError BeginRound(int roundNumber, IReadOnlyList<TurnActionRequest<TActionPayload>> initialActions)
    {
        if (State is not (TurnSchedulerState.Idle or TurnSchedulerState.RoundCompleted or TurnSchedulerState.Terminated))
        {
            return TurnScheduleError.InvalidState;
        }

        if (roundNumber < 1)
        {
            return TurnScheduleError.InvalidRoundNumber;
        }

        if (initialActions is null || initialActions.Count == 0)
        {
            return TurnScheduleError.EmptyInitialSlots;
        }

        if (initialActions.Count > MaxSlotsPerRound)
        {
            return TurnScheduleError.SlotLimitExceeded;
        }

        for (var i = 0; i < initialActions.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(initialActions[i].ActorId))
            {
                return TurnScheduleError.EmptyActorId;
            }
        }

        _slots.Clear();
        _nextSlotId = 1;
        _activeIndex = -1;
        _nextSearchIndex = 0;
        _insertAfterIndex = -1;

        for (var i = 0; i < initialActions.Count; i++)
        {
            var request = initialActions[i];
            _slots.Add(new TurnActionSlot<TActionPayload>(
                _nextSlotId++,
                request.ActorId,
                request.Payload,
                TurnActionSlotStatus.Pending));
        }

        RoundNumber = roundNumber;
        TotalEnqueuedSlotsInRound = initialActions.Count;
        PendingCount = initialActions.Count;
        State = TurnSchedulerState.Running;
        return TurnScheduleError.None;
    }

    public bool TryTakeNextAction(out TurnActionSlot<TActionPayload> slot, out TurnScheduleError error)
    {
        slot = default;
        if (State != TurnSchedulerState.Running || _activeIndex >= 0)
        {
            error = TurnScheduleError.InvalidState;
            return false;
        }

        for (var i = _nextSearchIndex; i < _slots.Count; i++)
        {
            if (_slots[i].Status != TurnActionSlotStatus.Pending)
            {
                continue;
            }

            var active = _slots[i] with { Status = TurnActionSlotStatus.Active };
            _slots[i] = active;
            _activeIndex = i;
            _insertAfterIndex = i;
            _nextSearchIndex = i + 1;
            PendingCount--;
            slot = active;
            error = TurnScheduleError.None;
            return true;
        }

        _nextSearchIndex = _slots.Count;
        State = TurnSchedulerState.RoundEndPending;
        error = TurnScheduleError.None;
        return false;
    }

    public TurnScheduleError CompleteCurrent() => FinishCurrent(TurnActionSlotStatus.Completed);

    public TurnScheduleError SkipCurrent() => FinishCurrent(TurnActionSlotStatus.Skipped);

    public TurnScheduleError InsertNext(TurnActionRequest<TActionPayload> action) => InsertNext(action, out _);

    public TurnScheduleError InsertNext(TurnActionRequest<TActionPayload> action, out int slotId)
    {
        var validationError = ValidateEnqueue(action);
        if (validationError != TurnScheduleError.None)
        {
            slotId = 0;
            return validationError;
        }

        slotId = _nextSlotId++;
        var insertIndex = _insertAfterIndex + 1;
        _slots.Insert(insertIndex, new TurnActionSlot<TActionPayload>(
            slotId,
            action.ActorId,
            action.Payload,
            TurnActionSlotStatus.Pending));
        _insertAfterIndex = insertIndex;
        TotalEnqueuedSlotsInRound++;
        PendingCount++;
        return TurnScheduleError.None;
    }

    public TurnScheduleError Append(TurnActionRequest<TActionPayload> action) => Append(action, out _);

    public TurnScheduleError Append(TurnActionRequest<TActionPayload> action, out int slotId)
    {
        var validationError = ValidateEnqueue(action);
        if (validationError != TurnScheduleError.None)
        {
            slotId = 0;
            return validationError;
        }

        slotId = _nextSlotId++;
        _slots.Add(new TurnActionSlot<TActionPayload>(
            slotId,
            action.ActorId,
            action.Payload,
            TurnActionSlotStatus.Pending));
        TotalEnqueuedSlotsInRound++;
        PendingCount++;
        return TurnScheduleError.None;
    }

    public TurnScheduleError Cancel(int slotId)
    {
        if (State is not (TurnSchedulerState.Running or TurnSchedulerState.Waiting))
        {
            return TurnScheduleError.InvalidState;
        }

        if (slotId < 1)
        {
            return TurnScheduleError.SlotNotFound;
        }

        for (var i = 0; i < _slots.Count; i++)
        {
            if (_slots[i].SlotId != slotId)
            {
                continue;
            }

            if (_slots[i].Status != TurnActionSlotStatus.Pending)
            {
                return TurnScheduleError.SlotNotPending;
            }

            _slots[i] = _slots[i] with { Status = TurnActionSlotStatus.Cancelled };
            PendingCount--;
            return TurnScheduleError.None;
        }

        return TurnScheduleError.SlotNotFound;
    }

    public TurnScheduleError CancelPendingByActor(string actorId, out int cancelledCount)
    {
        cancelledCount = 0;
        if (State is not (TurnSchedulerState.Running or TurnSchedulerState.Waiting))
        {
            return TurnScheduleError.InvalidState;
        }

        if (string.IsNullOrWhiteSpace(actorId))
        {
            return TurnScheduleError.EmptyActorId;
        }

        for (var i = 0; i < _slots.Count; i++)
        {
            if (_slots[i].Status == TurnActionSlotStatus.Pending &&
                string.Equals(_slots[i].ActorId, actorId, StringComparison.Ordinal))
            {
                _slots[i] = _slots[i] with { Status = TurnActionSlotStatus.Cancelled };
                PendingCount--;
                cancelledCount++;
            }
        }

        return TurnScheduleError.None;
    }

    public TurnScheduleError Wait()
    {
        if (State == TurnSchedulerState.Waiting)
        {
            return TurnScheduleError.AlreadyWaiting;
        }

        if (State != TurnSchedulerState.Running)
        {
            return TurnScheduleError.InvalidState;
        }

        State = TurnSchedulerState.Waiting;
        return TurnScheduleError.None;
    }

    public TurnScheduleError Resume()
    {
        if (State != TurnSchedulerState.Waiting)
        {
            return TurnScheduleError.NotWaiting;
        }

        State = TurnSchedulerState.Running;
        return TurnScheduleError.None;
    }

    public TurnScheduleError AcknowledgeRoundEnd()
    {
        if (State == TurnSchedulerState.RoundCompleted)
        {
            return TurnScheduleError.RoundEndAlreadyAcknowledged;
        }

        if (State != TurnSchedulerState.RoundEndPending)
        {
            return TurnScheduleError.InvalidState;
        }

        State = TurnSchedulerState.RoundCompleted;
        return TurnScheduleError.None;
    }

    public TurnScheduleError TerminateEarly()
    {
        if (State is not (TurnSchedulerState.Running or TurnSchedulerState.Waiting or TurnSchedulerState.RoundEndPending))
        {
            return TurnScheduleError.InvalidState;
        }

        if (_activeIndex >= 0)
        {
            _slots[_activeIndex] = _slots[_activeIndex] with { Status = TurnActionSlotStatus.Cancelled };
            _activeIndex = -1;
        }

        State = TurnSchedulerState.Terminated;
        return TurnScheduleError.None;
    }

    private TurnScheduleError ValidateEnqueue(TurnActionRequest<TActionPayload> action)
    {
        if (State is not (TurnSchedulerState.Running or TurnSchedulerState.Waiting))
        {
            return TurnScheduleError.InvalidState;
        }

        if (string.IsNullOrWhiteSpace(action.ActorId))
        {
            return TurnScheduleError.EmptyActorId;
        }

        if (TotalEnqueuedSlotsInRound >= MaxSlotsPerRound)
        {
            return TurnScheduleError.SlotLimitExceeded;
        }

        return TurnScheduleError.None;
    }

    private TurnScheduleError FinishCurrent(TurnActionSlotStatus terminalStatus)
    {
        if (State != TurnSchedulerState.Running)
        {
            return TurnScheduleError.InvalidState;
        }

        if (_activeIndex < 0)
        {
            return TurnScheduleError.NoActiveSlot;
        }

        _slots[_activeIndex] = _slots[_activeIndex] with { Status = terminalStatus };
        _activeIndex = -1;
        return TurnScheduleError.None;
    }
}
