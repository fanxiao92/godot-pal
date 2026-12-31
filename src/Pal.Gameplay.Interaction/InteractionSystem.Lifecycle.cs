namespace Pal.Gameplay.Interaction;

public sealed partial class InteractionSystem
{
    public InteractionResult UnregisterInteractable(InteractableId interactableId)
    {
        if (!interactableId.IsValid)
        {
            return InteractionResult.Failure(
                InteractionFailureReason.InvalidArgument,
                "InteractableId must be valid.");
        }

        if (!_interactables.Remove(interactableId))
        {
            return InteractionResult.Failure(
                InteractionFailureReason.TargetNotRegistered,
                $"Interactable '{interactableId.Value}' is not registered.");
        }

        _dispatchCoordinator.BeginDeferral();
        try
        {
            var reason = $"Interactable '{interactableId.Value}' was unregistered.";
            InvalidatePendingRequests(targetFilter: interactableId, interactorFilter: null, reason, mutateState: true);
            InvalidateActiveSessions(targetFilter: interactableId, interactorFilter: null, reason, mutateState: true);
            RefreshSelectionsAfterUnregister(interactableId);
        }
        finally
        {
            _dispatchCoordinator.EndDeferralAndDrain();
        }

        return InteractionResult.Success();
    }

    public InteractionResult ClearInteractor(InteractorId interactorId)
    {
        if (!interactorId.IsValid)
        {
            return InteractionResult.Failure(
                InteractionFailureReason.InvalidArgument,
                "InteractorId must be valid.");
        }

        _dispatchCoordinator.BeginDeferral();
        try
        {
            var reason = $"Interactor '{interactorId.Value}' was cleared.";
            InvalidatePendingRequests(targetFilter: null, interactorFilter: interactorId, reason, mutateState: true);
            InvalidateActiveSessions(targetFilter: null, interactorFilter: interactorId, reason, mutateState: true);
            ClearSelectionsForInteractor(interactorId);
        }
        finally
        {
            _dispatchCoordinator.EndDeferralAndDrain();
        }

        return InteractionResult.Success();
    }

    public void Clear()
    {
        _clearEpoch++;
        _dispatchCoordinator.BeginDeferral();
        try
        {
            if (HasAnyEventSubscribers)
            {
                const string reason = "Interaction system was cleared.";
                InvalidatePendingRequests(targetFilter: null, interactorFilter: null, reason, mutateState: false);
                InvalidateActiveSessions(targetFilter: null, interactorFilter: null, reason, mutateState: false);
                EnqueueAllSelectionClearEvents();
            }

            _interactables.Clear();
            _selections.Clear();
            ClearAllRequestAndSessionState();
        }
        finally
        {
            _dispatchCoordinator.EndDeferralAndDrain();
        }
    }

    private void InvalidatePendingRequests(
        InteractableId? targetFilter,
        InteractorId? interactorFilter,
        string reason,
        bool mutateState)
    {
        if (_pendingRequestIdsByKey.Count == 0)
        {
            return;
        }

        List<InteractionRequest>? affected = null;
        foreach (var pair in _pendingRequestIdsByKey)
        {
            if (targetFilter.HasValue && pair.Key.InteractableId != targetFilter.Value)
            {
                continue;
            }

            if (interactorFilter.HasValue && pair.Key.InteractorId != interactorFilter.Value)
            {
                continue;
            }

            if (_requests.TryGetValue(pair.Value, out var request))
            {
                affected ??= new List<InteractionRequest>();
                affected.Add(request);
            }
        }

        if (affected is null)
        {
            return;
        }

        affected.Sort(static (left, right) => left.RequestId.CompareTo(right.RequestId));
        var shouldDispatch = HasAnyEventSubscribers;

        for (var i = 0; i < affected.Count; i++)
        {
            var request = affected[i];
            var invalidated = request with
            {
                Status = InteractionRequestStatus.Invalidated,
                Reason = reason,
            };

            if (mutateState)
            {
                var dedupKey = new PendingRequestKey(request.InteractorId, request.InteractableId, request.OptionId);
                _pendingRequestIdsByKey.Remove(dedupKey);
                _requests[request.RequestId] = invalidated;
            }

            if (shouldDispatch)
            {
                var changedEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, invalidated);
                _dispatchCoordinator.Enqueue(CreateRequestDispatchItem(request.RequestId, changedEvent));
            }
        }
    }

    private void InvalidateActiveSessions(
        InteractableId? targetFilter,
        InteractorId? interactorFilter,
        string reason,
        bool mutateState)
    {
        if (_activeSessionIdsByInteractor.Count == 0)
        {
            return;
        }

        List<InteractionSession>? affected = null;
        if (interactorFilter.HasValue && !targetFilter.HasValue)
        {
            if (_activeSessionIdsByInteractor.TryGetValue(interactorFilter.Value, out var sessionId)
                && _sessions.TryGetValue(sessionId, out var session))
            {
                affected = [session];
            }
        }
        else
        {
            foreach (var pair in _activeSessionIdsByInteractor)
            {
                if (interactorFilter.HasValue && pair.Key != interactorFilter.Value)
                {
                    continue;
                }

                if (_sessions.TryGetValue(pair.Value, out var session)
                    && (!targetFilter.HasValue || session.InteractableId == targetFilter.Value))
                {
                    affected ??= new List<InteractionSession>();
                    affected.Add(session);
                }
            }
        }

        if (affected is null)
        {
            return;
        }

        if (affected.Count > 1)
        {
            affected.Sort(static (left, right) => left.SessionId.CompareTo(right.SessionId));
        }

        var shouldDispatch = HasAnyEventSubscribers;

        for (var i = 0; i < affected.Count; i++)
        {
            var session = affected[i];
            var invalidated = session with
            {
                Status = InteractionSessionStatus.Invalidated,
                Reason = reason,
            };

            if (mutateState)
            {
                _activeSessionIdsByInteractor.Remove(session.InteractorId);
                _sessions[session.SessionId] = invalidated;
            }

            if (shouldDispatch)
            {
                var changedEvent = new InteractionSessionChangedEvent(InteractionSessionStatus.Active, invalidated);
                _dispatchCoordinator.Enqueue(CreateSessionDispatchItem(session.SessionId, changedEvent));
            }
        }
    }

    private void RefreshSelectionsAfterUnregister(InteractableId removedId)
    {
        if (_selections.Count == 0)
        {
            return;
        }

        List<SelectionKey>? affectedKeys = null;
        foreach (var pair in _selections)
        {
            if (ContainsCandidate(pair.Value.CachedCandidates, removedId))
            {
                affectedKeys ??= new List<SelectionKey>();
                affectedKeys.Add(pair.Key);
            }
        }

        if (affectedKeys is null)
        {
            return;
        }

        affectedKeys.Sort(SelectionKey.CompareDeterministic);
        var startClearEpoch = _clearEpoch;

        // Phase 1 (pure, non-throwing): strip the unregistered target from EVERY affected selection
        // entry before invoking any external OptionProvider so partial failures cannot leave stale targets.
        var pendingRefreshes = new List<PendingSelectionRefresh>(affectedKeys.Count);
        for (var i = 0; i < affectedKeys.Count; i++)
        {
            var key = affectedKeys[i];
            if (!_selections.TryGetValue(key, out var entry))
            {
                continue;
            }

            var previousSnapshot = entry.Snapshot;
            var remaining = RemoveCandidate(entry.CachedCandidates, removedId);

            if (remaining.Length == 0)
            {
                _selections.Remove(key);
                pendingRefreshes.Add(new PendingSelectionRefresh(
                    key,
                    previousSnapshot,
                    StrippedEntry: null,
                    FallbackSnapshot: InteractionSelectionSnapshot.Empty(key.InteractorId, key.Source)));
            }
            else
            {
                var strippedSnapshot = StripTargetFromSnapshot(previousSnapshot, removedId);
                var strippedEntry = new SelectionEntry(remaining, strippedSnapshot);
                _selections[key] = strippedEntry;
                pendingRefreshes.Add(new PendingSelectionRefresh(
                    key,
                    previousSnapshot,
                    strippedEntry,
                    strippedSnapshot));
            }
        }

        // Phase 2: recompute remaining candidates via OptionProviders in deterministic key order.
        var nextIndex = 0;
        try
        {
            for (; nextIndex < pendingRefreshes.Count; nextIndex++)
            {
                if (_clearEpoch != startClearEpoch)
                {
                    nextIndex = pendingRefreshes.Count;
                    break;
                }

                var item = pendingRefreshes[nextIndex];
                if (item.StrippedEntry is null)
                {
                    if (!_selections.ContainsKey(item.Key))
                    {
                        TryEnqueueSelectionChanged(item.PreviousSnapshot, item.FallbackSnapshot);
                    }

                    continue;
                }

                if (!_selections.TryGetValue(item.Key, out var currentEntry)
                    || !ReferenceEquals(currentEntry, item.StrippedEntry))
                {
                    continue;
                }

                var nextSnapshot = ComputeSelectionSnapshot(
                    item.Key.InteractorId,
                    item.Key.Source,
                    item.StrippedEntry.CachedCandidates,
                    startClearEpoch,
                    out var liveRemaining);

                if (_clearEpoch != startClearEpoch)
                {
                    nextIndex = pendingRefreshes.Count;
                    break;
                }

                if (!_selections.TryGetValue(item.Key, out currentEntry)
                    || !ReferenceEquals(currentEntry, item.StrippedEntry))
                {
                    continue;
                }

                if (liveRemaining.Length == 0 && !nextSnapshot.HasFocus)
                {
                    _selections.Remove(item.Key);
                }
                else
                {
                    _selections[item.Key] = new SelectionEntry(liveRemaining, nextSnapshot);
                }

                TryEnqueueSelectionChanged(item.PreviousSnapshot, nextSnapshot);
            }
        }
        finally
        {
            // If an external OptionProvider threw partway through, still enqueue SelectionChanged
            // notifications for the already-committed stripped fallback snapshots so subscribers stay aligned.
            if (nextIndex < pendingRefreshes.Count && _clearEpoch == startClearEpoch)
            {
                for (var j = nextIndex; j < pendingRefreshes.Count; j++)
                {
                    var item = pendingRefreshes[j];
                    if (item.StrippedEntry is null)
                    {
                        if (!_selections.ContainsKey(item.Key))
                        {
                            TryEnqueueSelectionChanged(item.PreviousSnapshot, item.FallbackSnapshot);
                        }
                    }
                    else if (_selections.TryGetValue(item.Key, out var currentEntry)
                        && ReferenceEquals(currentEntry, item.StrippedEntry))
                    {
                        TryEnqueueSelectionChanged(item.PreviousSnapshot, currentEntry.Snapshot);
                    }
                }
            }
        }
    }

    private void ClearSelectionsForInteractor(InteractorId interactorId)
    {
        if (_selections.Count == 0)
        {
            return;
        }

        ClearSelectionChannel(interactorId, InteractionSource.Manual);
        ClearSelectionChannel(interactorId, InteractionSource.Contact);
    }

    private void ClearSelectionChannel(InteractorId interactorId, InteractionSource source)
    {
        var key = new SelectionKey(interactorId, source);
        if (!_selections.Remove(key, out var entry))
        {
            return;
        }

        TryEnqueueSelectionClearEvent(entry.Snapshot);
    }

    private void EnqueueAllSelectionClearEvents()
    {
        if (_selections.Count == 0)
        {
            return;
        }

        List<SelectionKey>? nonEmptyKeys = null;
        foreach (var pair in _selections)
        {
            if (HasNonEmptySelection(pair.Value.Snapshot))
            {
                nonEmptyKeys ??= new List<SelectionKey>();
                nonEmptyKeys.Add(pair.Key);
            }
        }

        if (nonEmptyKeys is null)
        {
            return;
        }

        nonEmptyKeys.Sort(SelectionKey.CompareDeterministic);
        for (var i = 0; i < nonEmptyKeys.Count; i++)
        {
            TryEnqueueSelectionClearEvent(_selections[nonEmptyKeys[i]].Snapshot);
        }
    }

    private void TryEnqueueSelectionClearEvent(InteractionSelectionSnapshot previousSnapshot)
    {
        if (!HasAnyEventSubscribers)
        {
            return;
        }

        var emptySnapshot = InteractionSelectionSnapshot.Empty(previousSnapshot.InteractorId, previousSnapshot.Source);
        TryEnqueueSelectionChanged(previousSnapshot, emptySnapshot);
    }

    private void TryEnqueueSelectionChanged(
        InteractionSelectionSnapshot previousSnapshot,
        InteractionSelectionSnapshot nextSnapshot)
    {
        if (!HasAnyEventSubscribers || previousSnapshot.Equals(nextSnapshot))
        {
            return;
        }

        var changedEvent = new InteractionSelectionChangedEvent(
            nextSnapshot.InteractorId,
            nextSnapshot.Source,
            previousSnapshot,
            nextSnapshot);
        _dispatchCoordinator.Enqueue(CreateSelectionDispatchItem(
            nextSnapshot.InteractorId,
            nextSnapshot.Source,
            changedEvent));
    }

    private static bool HasNonEmptySelection(InteractionSelectionSnapshot snapshot)
        => !snapshot.Equals(InteractionSelectionSnapshot.Empty(snapshot.InteractorId, snapshot.Source));

    private static InteractionSelectionSnapshot StripTargetFromSnapshot(
        InteractionSelectionSnapshot snapshot,
        InteractableId removedId)
    {
        if (!snapshot.HasFocus)
        {
            return snapshot;
        }

        if (snapshot.FocusedInteractableId == removedId)
        {
            return InteractionSelectionSnapshot.Empty(snapshot.InteractorId, snapshot.Source);
        }

        var remainingCount = 0;
        for (var i = 0; i < snapshot.Candidates.Count; i++)
        {
            if (snapshot.Candidates[i].InteractableId != removedId)
            {
                remainingCount++;
            }
        }

        if (remainingCount == snapshot.Candidates.Count)
        {
            return snapshot;
        }

        var remainingCandidates = new InteractionCandidate[remainingCount];
        var writeIndex = 0;
        for (var i = 0; i < snapshot.Candidates.Count; i++)
        {
            if (snapshot.Candidates[i].InteractableId != removedId)
            {
                remainingCandidates[writeIndex++] = snapshot.Candidates[i];
            }
        }

        return new InteractionSelectionSnapshot(
            snapshot.InteractorId,
            snapshot.Source,
            Array.AsReadOnly(remainingCandidates),
            snapshot.AvailableOptions,
            snapshot.DefaultOption);
    }

    private void ClearAllRequestAndSessionState()
    {
        _pendingRequestIdsByKey.Clear();
        _activeSessionIdsByInteractor.Clear();
        _requests.Clear();
        _sessions.Clear();
    }

    private static bool ContainsCandidate(IndexedCandidate[] cachedCandidates, InteractableId targetId)
    {
        for (var i = 0; i < cachedCandidates.Length; i++)
        {
            if (cachedCandidates[i].Candidate.InteractableId == targetId)
            {
                return true;
            }
        }

        return false;
    }

    private static IndexedCandidate[] RemoveCandidate(IndexedCandidate[] cachedCandidates, InteractableId targetId)
    {
        var remaining = new List<IndexedCandidate>(cachedCandidates.Length);
        for (var i = 0; i < cachedCandidates.Length; i++)
        {
            if (cachedCandidates[i].Candidate.InteractableId != targetId)
            {
                remaining.Add(cachedCandidates[i]);
            }
        }

        return remaining.Count == 0 ? [] : remaining.ToArray();
    }

    private readonly record struct PendingSelectionRefresh(
        SelectionKey Key,
        InteractionSelectionSnapshot PreviousSnapshot,
        SelectionEntry? StrippedEntry,
        InteractionSelectionSnapshot FallbackSnapshot);
}
