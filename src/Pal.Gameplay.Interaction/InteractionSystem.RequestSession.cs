using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.Interaction;

public sealed partial class InteractionSystem
{
    private readonly InteractionEventHub<InteractionRequestChangedEvent> _requestChangedHub = new();
    private readonly InteractionEventHub<InteractionSessionChangedEvent> _sessionChangedHub = new();
    private readonly Dictionary<InteractionRequestId, InteractionRequest> _requests = new();
    private readonly Dictionary<PendingRequestKey, InteractionRequestId> _pendingRequestIdsByKey = new();
    private readonly Dictionary<InteractionSessionId, InteractionSession> _sessions = new();
    private readonly Dictionary<InteractorId, InteractionSessionId> _activeSessionIdsByInteractor = new();
    private ulong _lastRequestId;
    private ulong _lastSessionId;

    public int PendingRequestCount => _pendingRequestIdsByKey.Count;

    public int ActiveSessionCount => _activeSessionIdsByInteractor.Count;

    public event Action<InteractionRequestChangedEvent>? RequestChanged
    {
        add => _requestChangedHub.Add(value);
        remove => _requestChangedHub.Remove(value);
    }

    public IDisposable SubscribeRequestChanged(Action<InteractionRequestChangedEvent> handler)
        => _requestChangedHub.Subscribe(handler);

    public event Action<InteractionSessionChangedEvent>? SessionChanged
    {
        add => _sessionChangedHub.Add(value);
        remove => _sessionChangedHub.Remove(value);
    }

    public IDisposable SubscribeSessionChanged(Action<InteractionSessionChangedEvent> handler)
        => _sessionChangedHub.Subscribe(handler);

    public bool TryGetRequest(InteractionRequestId requestId, [NotNullWhen(true)] out InteractionRequest? request)
    {
        if (requestId.IsValid && _requests.TryGetValue(requestId, out var stored))
        {
            request = stored;
            return true;
        }

        request = null;
        return false;
    }

    public bool TryGetSession(InteractionSessionId sessionId, [NotNullWhen(true)] out InteractionSession? session)
    {
        if (sessionId.IsValid && _sessions.TryGetValue(sessionId, out var stored))
        {
            session = stored;
            return true;
        }

        session = null;
        return false;
    }

    public bool HasActiveSession(InteractorId interactorId)
        => interactorId.IsValid && _activeSessionIdsByInteractor.ContainsKey(interactorId);

    public bool TryGetActiveSession(InteractorId interactorId, [NotNullWhen(true)] out InteractionSession? session)
    {
        if (interactorId.IsValid
            && _activeSessionIdsByInteractor.TryGetValue(interactorId, out var sessionId)
            && _sessions.TryGetValue(sessionId, out var stored))
        {
            session = stored;
            return true;
        }

        session = null;
        return false;
    }

    public IReadOnlyList<InteractionRequest> GetPendingRequests(InteractorId interactorId)
    {
        if (!interactorId.IsValid || _pendingRequestIdsByKey.Count == 0)
        {
            return ReadOnlyCollection<InteractionRequest>.Empty;
        }

        List<InteractionRequest>? matched = null;
        foreach (var pair in _pendingRequestIdsByKey)
        {
            if (pair.Key.InteractorId == interactorId && _requests.TryGetValue(pair.Value, out var request))
            {
                matched ??= new List<InteractionRequest>();
                matched.Add(request);
            }
        }

        if (matched is null || matched.Count == 0)
        {
            return ReadOnlyCollection<InteractionRequest>.Empty;
        }

        matched.Sort(static (left, right) => left.RequestId.CompareTo(right.RequestId));
        return Array.AsReadOnly(matched.ToArray());
    }

    public InteractionRequestResult RequestFocusedInteraction(
        InteractorId interactorId,
        InteractionSource source,
        InteractionOptionId? optionId = null)
    {
        InteractionEnumGuards.ThrowIfInvalidSource(source);

        if (!interactorId.IsValid)
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.InvalidArgument,
                "InteractorId must be valid.");
        }

        if (optionId.HasValue && !optionId.Value.IsValid)
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.InvalidArgument,
                "InteractionOptionId must be valid when specified.");
        }

        var selection = GetSelection(interactorId, source);
        if (!selection.HasFocus || !selection.FocusedInteractableId.HasValue)
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.NoFocus,
                $"Interactor '{interactorId.Value}' has no focused interactable for source '{source}'.");
        }

        InteractionOption selectedOption;
        if (optionId.HasValue)
        {
            if (!TryFindOption(selection.AvailableOptions, optionId.Value, out selectedOption))
            {
                return InteractionRequestResult.Failure(
                    InteractionFailureReason.OptionUnavailable,
                    $"Option '{optionId.Value.Value}' is not available on focused interactable '{selection.FocusedInteractableId.Value.Value}'.");
            }
        }
        else if (selection.DefaultOption.HasValue)
        {
            selectedOption = selection.DefaultOption.Value;
        }
        else
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.OptionUnavailable,
                $"Focused interactable '{selection.FocusedInteractableId.Value.Value}' has no available default option.");
        }

        var targetId = _interactables.TryGetValue(selection.FocusedInteractableId.Value, out var registered)
            ? registered.Spec.InteractableId
            : selection.FocusedInteractableId.Value;

        return CreateOrReusePendingRequest(interactorId, targetId, source, selectedOption);
    }

    public InteractionRequestResult RequestInteraction(
        InteractorId interactorId,
        InteractableId interactableId,
        InteractionSource source,
        InteractionOptionId? optionId = null)
    {
        InteractionEnumGuards.ThrowIfInvalidSource(source);

        if (!interactorId.IsValid)
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.InvalidArgument,
                "InteractorId must be valid.");
        }

        if (!interactableId.IsValid)
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.InvalidArgument,
                "InteractableId must be valid.");
        }

        if (optionId.HasValue && !optionId.Value.IsValid)
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.InvalidArgument,
                "InteractionOptionId must be valid when specified.");
        }

        if (!_interactables.TryGetValue(interactableId, out var registered))
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.TargetNotRegistered,
                $"Interactable '{interactableId.Value}' is not registered.");
        }

        var availableOptions = EvaluateOptionsCore(interactorId, registered, source);
        if (!_interactables.ContainsKey(registered.Spec.InteractableId))
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.TargetNotRegistered,
                $"Interactable '{registered.Spec.InteractableId.Value}' is no longer registered.");
        }

        if (availableOptions.Count == 0)
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.OptionUnavailable,
                $"Interactable '{registered.Spec.InteractableId.Value}' has no available options for source '{source}'.");
        }

        InteractionOption selectedOption;
        if (optionId.HasValue)
        {
            if (!TryFindOption(availableOptions, optionId.Value, out selectedOption))
            {
                return InteractionRequestResult.Failure(
                    InteractionFailureReason.OptionUnavailable,
                    $"Option '{optionId.Value.Value}' is not available on interactable '{registered.Spec.InteractableId.Value}' for source '{source}'.");
            }
        }
        else
        {
            var resolvedDefault = ResolveDefaultOption(registered.Spec, availableOptions);
            if (!resolvedDefault.HasValue)
            {
                return InteractionRequestResult.Failure(
                    InteractionFailureReason.OptionUnavailable,
                    $"Interactable '{registered.Spec.InteractableId.Value}' has no available default option for source '{source}'.");
            }

            selectedOption = resolvedDefault.Value;
        }

        return CreateOrReusePendingRequest(interactorId, registered.Spec.InteractableId, source, selectedOption);
    }

    public InteractionResult<InteractionSession> ApproveRequest(
        InteractionRequestId requestId,
        Func<InteractionRequest, bool>? extraVerify = null)
    {
        if (!requestId.IsValid || !_requests.TryGetValue(requestId, out var request))
        {
            return InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.RequestNotFound,
                $"Interaction request '{requestId}' was not found.");
        }

        if (!request.IsPending)
        {
            return InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.RequestAlreadyResolved,
                $"Interaction request '{requestId}' is already resolved with status '{request.Status}'.");
        }

        if (_activeSessionIdsByInteractor.ContainsKey(request.InteractorId))
        {
            return InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.InteractorBusy,
                $"Interactor '{request.InteractorId.Value}' already has an active interaction session.");
        }

        if (!_interactables.TryGetValue(request.InteractableId, out var registered))
        {
            var reason = $"Interactable '{request.InteractableId.Value}' is no longer registered.";
            RejectPendingRequest(request, reason);
            return InteractionResult<InteractionSession>.Failure(InteractionFailureReason.TargetNotRegistered, reason);
        }

        var availableOptions = EvaluateOptionsCore(request.InteractorId, registered, request.Source);

        // Re-check invariants in case the dynamic option provider mutated system state reentrantly.
        if (!_requests.TryGetValue(requestId, out request) || !request.IsPending)
        {
            return InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.RequestAlreadyResolved,
                $"Interaction request '{requestId}' was already resolved during re-verification.");
        }

        if (_activeSessionIdsByInteractor.ContainsKey(request.InteractorId))
        {
            return InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.InteractorBusy,
                $"Interactor '{request.InteractorId.Value}' already has an active interaction session.");
        }

        if (!_interactables.ContainsKey(request.InteractableId))
        {
            var reason = $"Interactable '{request.InteractableId.Value}' is no longer registered.";
            RejectPendingRequest(request, reason);
            return InteractionResult<InteractionSession>.Failure(InteractionFailureReason.TargetNotRegistered, reason);
        }

        if (!TryFindOption(availableOptions, request.OptionId, out var verifiedOption))
        {
            var reason = $"Option '{request.OptionId.Value}' is no longer available on interactable '{request.InteractableId.Value}' for source '{request.Source}'.";
            RejectPendingRequest(request, reason);
            return InteractionResult<InteractionSession>.Failure(InteractionFailureReason.OptionUnavailable, reason);
        }

        if (extraVerify is not null)
        {
            var verificationSnapshot = request.CompletionMode == verifiedOption.CompletionMode
                ? request
                : request with { CompletionMode = verifiedOption.CompletionMode };

            var verified = extraVerify(verificationSnapshot);

            // Re-check invariants in case extraVerify mutated system state reentrantly.
            if (!_requests.TryGetValue(requestId, out request) || !request.IsPending)
            {
                return InteractionResult<InteractionSession>.Failure(
                    InteractionFailureReason.RequestAlreadyResolved,
                    $"Interaction request '{requestId}' was already resolved during extra verification.");
            }

            if (_activeSessionIdsByInteractor.ContainsKey(request.InteractorId))
            {
                return InteractionResult<InteractionSession>.Failure(
                    InteractionFailureReason.InteractorBusy,
                    $"Interactor '{request.InteractorId.Value}' already has an active interaction session.");
            }

            if (!_interactables.ContainsKey(request.InteractableId))
            {
                var reason = $"Interactable '{request.InteractableId.Value}' is no longer registered.";
                RejectPendingRequest(request, reason);
                return InteractionResult<InteractionSession>.Failure(InteractionFailureReason.TargetNotRegistered, reason);
            }

            if (!verified)
            {
                var reason = $"Extra verification rejected interaction request '{requestId}'.";
                RejectPendingRequest(request, reason);
                return InteractionResult<InteractionSession>.Failure(InteractionFailureReason.VerificationFailed, reason);
            }
        }

        var sessionId = NextSessionId();
        var dedupKey = new PendingRequestKey(request.InteractorId, request.InteractableId, request.OptionId);
        _pendingRequestIdsByKey.Remove(dedupKey);

        var approvedRequest = request with
        {
            CompletionMode = verifiedOption.CompletionMode,
            Status = InteractionRequestStatus.Approved,
            SessionId = sessionId,
            Reason = null,
        };
        _requests[requestId] = approvedRequest;

        var activeSession = new InteractionSession(
            sessionId,
            requestId,
            request.InteractorId,
            request.InteractableId,
            request.OptionId,
            request.Source,
            verifiedOption.CompletionMode,
            InteractionSessionStatus.Active);

        if (verifiedOption.CompletionMode == InteractionCompletionMode.Immediate)
        {
            var completedSession = activeSession with { Status = InteractionSessionStatus.Completed };
            _sessions.Add(sessionId, completedSession);

            if (HasRequestOrSessionSubscribers)
            {
                var requestEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, approvedRequest);
                var startedEvent = new InteractionSessionChangedEvent(PreviousStatus: null, activeSession);
                var completedEvent = new InteractionSessionChangedEvent(InteractionSessionStatus.Active, completedSession);
                var dispatchItems = new List<InteractionDispatchItem>(3)
                {
                    new(FormatRequestTargetName(requestId), () => _requestChangedHub.Publish(requestEvent)),
                    new(FormatSessionTargetName(sessionId), () => _sessionChangedHub.Publish(startedEvent)),
                    new(FormatSessionTargetName(sessionId), () => _sessionChangedHub.Publish(completedEvent)),
                };
                _dispatchCoordinator.EnqueueAndDrain(dispatchItems);
            }

            return InteractionResult<InteractionSession>.Success(completedSession);
        }

        _sessions.Add(sessionId, activeSession);
        _activeSessionIdsByInteractor.Add(request.InteractorId, sessionId);

        if (HasRequestOrSessionSubscribers)
        {
            var requestEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, approvedRequest);
            var startedEvent = new InteractionSessionChangedEvent(PreviousStatus: null, activeSession);
            var dispatchItems = new List<InteractionDispatchItem>(2)
            {
                new(FormatRequestTargetName(requestId), () => _requestChangedHub.Publish(requestEvent)),
                new(FormatSessionTargetName(sessionId), () => _sessionChangedHub.Publish(startedEvent)),
            };
            _dispatchCoordinator.EnqueueAndDrain(dispatchItems);
        }

        return InteractionResult<InteractionSession>.Success(activeSession);
    }

    public InteractionResult<InteractionRequest> DenyRequest(InteractionRequestId requestId, string? reason = null)
        => TerminatePendingRequest(requestId, InteractionRequestStatus.Denied, reason);

    public InteractionResult<InteractionRequest> CancelRequest(InteractionRequestId requestId, string? reason = null)
        => TerminatePendingRequest(requestId, InteractionRequestStatus.Cancelled, reason);

    public InteractionResult<InteractionSession> CompleteSession(InteractionSessionId sessionId)
        => TerminateActiveSession(sessionId, InteractionSessionStatus.Completed, reason: null);

    public InteractionResult<InteractionSession> CancelSession(InteractionSessionId sessionId, string? reason = null)
        => TerminateActiveSession(sessionId, InteractionSessionStatus.Cancelled, reason);

    private InteractionResult<InteractionSession> TerminateActiveSession(
        InteractionSessionId sessionId,
        InteractionSessionStatus terminalStatus,
        string? reason)
    {
        if (!sessionId.IsValid || !_sessions.TryGetValue(sessionId, out var session))
        {
            return InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.SessionNotFound,
                $"Interaction session '{sessionId}' was not found.");
        }

        if (!session.IsActive)
        {
            return InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.SessionAlreadyEnded,
                $"Interaction session '{sessionId}' has already ended with status '{session.Status}'.");
        }

        _activeSessionIdsByInteractor.Remove(session.InteractorId);

        var updated = session with
        {
            Status = terminalStatus,
            Reason = reason,
        };
        _sessions[sessionId] = updated;

        if (_sessionChangedHub.HasSubscribers)
        {
            var changedEvent = new InteractionSessionChangedEvent(InteractionSessionStatus.Active, updated);
            _dispatchCoordinator.EnqueueAndDrain(new InteractionDispatchItem(
                FormatSessionTargetName(sessionId),
                () => _sessionChangedHub.Publish(changedEvent)));
        }

        return InteractionResult<InteractionSession>.Success(updated);
    }

    private InteractionResult<InteractionRequest> TerminatePendingRequest(
        InteractionRequestId requestId,
        InteractionRequestStatus terminalStatus,
        string? reason)
    {
        if (!requestId.IsValid || !_requests.TryGetValue(requestId, out var request))
        {
            return InteractionResult<InteractionRequest>.Failure(
                InteractionFailureReason.RequestNotFound,
                $"Interaction request '{requestId}' was not found.");
        }

        if (!request.IsPending)
        {
            return InteractionResult<InteractionRequest>.Failure(
                InteractionFailureReason.RequestAlreadyResolved,
                $"Interaction request '{requestId}' is already resolved with status '{request.Status}'.");
        }

        var dedupKey = new PendingRequestKey(request.InteractorId, request.InteractableId, request.OptionId);
        _pendingRequestIdsByKey.Remove(dedupKey);

        var updated = request with
        {
            Status = terminalStatus,
            Reason = reason,
        };
        _requests[requestId] = updated;

        if (_requestChangedHub.HasSubscribers)
        {
            var changedEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, updated);
            _dispatchCoordinator.EnqueueAndDrain(new InteractionDispatchItem(
                FormatRequestTargetName(requestId),
                () => _requestChangedHub.Publish(changedEvent)));
        }

        return InteractionResult<InteractionRequest>.Success(updated);
    }

    private void RejectPendingRequest(InteractionRequest request, string reason)
    {
        var dedupKey = new PendingRequestKey(request.InteractorId, request.InteractableId, request.OptionId);
        _pendingRequestIdsByKey.Remove(dedupKey);

        var rejected = request with
        {
            Status = InteractionRequestStatus.Rejected,
            Reason = reason,
        };
        _requests[request.RequestId] = rejected;

        if (_requestChangedHub.HasSubscribers)
        {
            var changedEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, rejected);
            _dispatchCoordinator.EnqueueAndDrain(new InteractionDispatchItem(
                FormatRequestTargetName(request.RequestId),
                () => _requestChangedHub.Publish(changedEvent)));
        }
    }

    private bool HasRequestOrSessionSubscribers
        => _requestChangedHub.HasSubscribers || _sessionChangedHub.HasSubscribers;

    private bool HasAnyEventSubscribers
        => _selectionChangedHub.HasSubscribers || _requestChangedHub.HasSubscribers || _sessionChangedHub.HasSubscribers;

    private void InvalidatePendingRequestsForTarget(
        InteractableId removedId,
        ref List<InteractionDispatchItem>? dispatchItems)
    {
        if (_pendingRequestIdsByKey.Count == 0)
        {
            return;
        }

        List<InteractionRequest>? affected = null;
        foreach (var pair in _pendingRequestIdsByKey)
        {
            if (pair.Key.InteractableId == removedId && _requests.TryGetValue(pair.Value, out var request))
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

        var reason = $"Interactable '{removedId.Value}' was unregistered.";
        var shouldDispatch = HasAnyEventSubscribers;

        for (var i = 0; i < affected.Count; i++)
        {
            var request = affected[i];
            var dedupKey = new PendingRequestKey(request.InteractorId, request.InteractableId, request.OptionId);
            _pendingRequestIdsByKey.Remove(dedupKey);

            var invalidated = request with
            {
                Status = InteractionRequestStatus.Invalidated,
                Reason = reason,
            };
            _requests[request.RequestId] = invalidated;

            if (shouldDispatch)
            {
                dispatchItems ??= new List<InteractionDispatchItem>();
                var changedEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, invalidated);
                var targetName = FormatRequestTargetName(request.RequestId);
                dispatchItems.Add(new InteractionDispatchItem(
                    targetName,
                    () => _requestChangedHub.Publish(changedEvent)));
            }
        }
    }

    private void InvalidateActiveSessionsForTarget(
        InteractableId removedId,
        ref List<InteractionDispatchItem>? dispatchItems)
    {
        if (_activeSessionIdsByInteractor.Count == 0)
        {
            return;
        }

        List<InteractionSession>? affected = null;
        foreach (var pair in _activeSessionIdsByInteractor)
        {
            if (_sessions.TryGetValue(pair.Value, out var session) && session.InteractableId == removedId)
            {
                affected ??= new List<InteractionSession>();
                affected.Add(session);
            }
        }

        if (affected is null)
        {
            return;
        }

        affected.Sort(static (left, right) => left.SessionId.CompareTo(right.SessionId));

        var reason = $"Interactable '{removedId.Value}' was unregistered.";
        var shouldDispatch = HasAnyEventSubscribers;

        for (var i = 0; i < affected.Count; i++)
        {
            var session = affected[i];
            _activeSessionIdsByInteractor.Remove(session.InteractorId);

            var invalidated = session with
            {
                Status = InteractionSessionStatus.Invalidated,
                Reason = reason,
            };
            _sessions[session.SessionId] = invalidated;

            if (shouldDispatch)
            {
                dispatchItems ??= new List<InteractionDispatchItem>();
                var changedEvent = new InteractionSessionChangedEvent(InteractionSessionStatus.Active, invalidated);
                var targetName = FormatSessionTargetName(session.SessionId);
                dispatchItems.Add(new InteractionDispatchItem(
                    targetName,
                    () => _sessionChangedHub.Publish(changedEvent)));
            }
        }
    }

    private void InvalidatePendingRequestsForInteractor(
        InteractorId interactorId,
        ref List<InteractionDispatchItem>? dispatchItems)
    {
        if (_pendingRequestIdsByKey.Count == 0)
        {
            return;
        }

        List<InteractionRequest>? affected = null;
        foreach (var pair in _pendingRequestIdsByKey)
        {
            if (pair.Key.InteractorId == interactorId && _requests.TryGetValue(pair.Value, out var request))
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

        var reason = $"Interactor '{interactorId.Value}' was cleared.";
        var shouldDispatch = HasAnyEventSubscribers;

        for (var i = 0; i < affected.Count; i++)
        {
            var request = affected[i];
            var dedupKey = new PendingRequestKey(request.InteractorId, request.InteractableId, request.OptionId);
            _pendingRequestIdsByKey.Remove(dedupKey);

            var invalidated = request with
            {
                Status = InteractionRequestStatus.Invalidated,
                Reason = reason,
            };
            _requests[request.RequestId] = invalidated;

            if (shouldDispatch)
            {
                dispatchItems ??= new List<InteractionDispatchItem>();
                var changedEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, invalidated);
                var targetName = FormatRequestTargetName(request.RequestId);
                dispatchItems.Add(new InteractionDispatchItem(
                    targetName,
                    () => _requestChangedHub.Publish(changedEvent)));
            }
        }
    }

    private void InvalidateActiveSessionForInteractor(
        InteractorId interactorId,
        ref List<InteractionDispatchItem>? dispatchItems)
    {
        if (!_activeSessionIdsByInteractor.Remove(interactorId, out var sessionId)
            || !_sessions.TryGetValue(sessionId, out var session))
        {
            return;
        }

        var invalidated = session with
        {
            Status = InteractionSessionStatus.Invalidated,
            Reason = $"Interactor '{interactorId.Value}' was cleared.",
        };
        _sessions[sessionId] = invalidated;

        if (HasAnyEventSubscribers)
        {
            dispatchItems ??= new List<InteractionDispatchItem>();
            var changedEvent = new InteractionSessionChangedEvent(InteractionSessionStatus.Active, invalidated);
            var targetName = FormatSessionTargetName(sessionId);
            dispatchItems.Add(new InteractionDispatchItem(
                targetName,
                () => _sessionChangedHub.Publish(changedEvent)));
        }
    }

    private void CollectAllPendingRequestInvalidations(ref List<InteractionDispatchItem>? dispatchItems)
    {
        if (_pendingRequestIdsByKey.Count == 0)
        {
            return;
        }

        var pending = new List<InteractionRequest>(_pendingRequestIdsByKey.Count);
        foreach (var pair in _pendingRequestIdsByKey)
        {
            if (_requests.TryGetValue(pair.Value, out var request))
            {
                pending.Add(request);
            }
        }

        if (pending.Count == 0)
        {
            return;
        }

        pending.Sort(static (left, right) => left.RequestId.CompareTo(right.RequestId));
        dispatchItems ??= new List<InteractionDispatchItem>();

        const string reason = "Interaction system was cleared.";
        for (var i = 0; i < pending.Count; i++)
        {
            var request = pending[i];
            var invalidated = request with
            {
                Status = InteractionRequestStatus.Invalidated,
                Reason = reason,
            };
            var changedEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, invalidated);
            var targetName = FormatRequestTargetName(request.RequestId);
            dispatchItems.Add(new InteractionDispatchItem(
                targetName,
                () => _requestChangedHub.Publish(changedEvent)));
        }
    }

    private void CollectAllActiveSessionInvalidations(ref List<InteractionDispatchItem>? dispatchItems)
    {
        if (_activeSessionIdsByInteractor.Count == 0)
        {
            return;
        }

        var active = new List<InteractionSession>(_activeSessionIdsByInteractor.Count);
        foreach (var pair in _activeSessionIdsByInteractor)
        {
            if (_sessions.TryGetValue(pair.Value, out var session))
            {
                active.Add(session);
            }
        }

        if (active.Count == 0)
        {
            return;
        }

        active.Sort(static (left, right) => left.SessionId.CompareTo(right.SessionId));
        dispatchItems ??= new List<InteractionDispatchItem>();

        const string reason = "Interaction system was cleared.";
        for (var i = 0; i < active.Count; i++)
        {
            var session = active[i];
            var invalidated = session with
            {
                Status = InteractionSessionStatus.Invalidated,
                Reason = reason,
            };
            var changedEvent = new InteractionSessionChangedEvent(InteractionSessionStatus.Active, invalidated);
            var targetName = FormatSessionTargetName(session.SessionId);
            dispatchItems.Add(new InteractionDispatchItem(
                targetName,
                () => _sessionChangedHub.Publish(changedEvent)));
        }
    }

    private void ClearAllRequestAndSessionState()
    {
        _pendingRequestIdsByKey.Clear();
        _activeSessionIdsByInteractor.Clear();
        _requests.Clear();
        _sessions.Clear();
    }

    private InteractionSessionId NextSessionId()
    {
        if (_lastSessionId == ulong.MaxValue)
        {
            throw new OverflowException(
                "InteractionSessionId sequence has reached ulong.MaxValue and cannot allocate more handles.");
        }

        _lastSessionId++;
        return new InteractionSessionId(_lastSessionId);
    }

    private static string FormatSessionTargetName(InteractionSessionId sessionId)
        => $"Session:{sessionId.Value}";

    private InteractionRequestResult CreateOrReusePendingRequest(
        InteractorId interactorId,
        InteractableId targetId,
        InteractionSource source,
        InteractionOption selectedOption)
    {
        var key = new PendingRequestKey(interactorId, targetId, selectedOption.OptionId);
        if (_pendingRequestIdsByKey.TryGetValue(key, out var existingId)
            && _requests.TryGetValue(existingId, out var existingRequest))
        {
            return InteractionRequestResult.Success(existingRequest, wasDeduplicated: true);
        }

        var requestId = NextRequestId();
        var request = new InteractionRequest(
            requestId,
            interactorId,
            targetId,
            selectedOption.OptionId,
            source,
            selectedOption.CompletionMode,
            InteractionRequestStatus.Pending);

        _requests.Add(requestId, request);
        _pendingRequestIdsByKey.Add(key, requestId);

        if (_requestChangedHub.HasSubscribers)
        {
            var changedEvent = new InteractionRequestChangedEvent(PreviousStatus: null, request);
            _dispatchCoordinator.EnqueueAndDrain(new InteractionDispatchItem(
                FormatRequestTargetName(requestId),
                () => _requestChangedHub.Publish(changedEvent)));
        }

        return InteractionRequestResult.Success(request, wasDeduplicated: false);
    }

    private InteractionRequestId NextRequestId()
    {
        if (_lastRequestId == ulong.MaxValue)
        {
            throw new OverflowException(
                "InteractionRequestId sequence has reached ulong.MaxValue and cannot allocate more handles.");
        }

        _lastRequestId++;
        return new InteractionRequestId(_lastRequestId);
    }

    private static bool TryFindOption(
        IReadOnlyList<InteractionOption> availableOptions,
        InteractionOptionId optionId,
        out InteractionOption matched)
    {
        for (var i = 0; i < availableOptions.Count; i++)
        {
            if (availableOptions[i].OptionId == optionId)
            {
                matched = availableOptions[i];
                return true;
            }
        }

        matched = default;
        return false;
    }

    private static string FormatRequestTargetName(InteractionRequestId requestId)
        => $"Request:{requestId.Value}";

    private readonly record struct PendingRequestKey(
        InteractorId InteractorId,
        InteractableId InteractableId,
        InteractionOptionId OptionId);
}