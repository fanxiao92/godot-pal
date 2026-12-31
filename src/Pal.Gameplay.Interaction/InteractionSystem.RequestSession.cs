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

        if (!_interactables.TryGetValue(selection.FocusedInteractableId.Value, out var registered))
        {
            return InteractionRequestResult.Failure(
                InteractionFailureReason.TargetNotRegistered,
                $"Focused interactable '{selection.FocusedInteractableId.Value.Value}' is no longer registered.");
        }

        InteractionOption selectedOption;
        if (optionId.HasValue)
        {
            if (!TryFindOption(selection.AvailableOptions, optionId.Value, out selectedOption))
            {
                return InteractionRequestResult.Failure(
                    InteractionFailureReason.OptionUnavailable,
                    $"Option '{optionId.Value.Value}' is not available on focused interactable '{registered.Spec.InteractableId.Value}'.");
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
                $"Focused interactable '{registered.Spec.InteractableId.Value}' has no available default option.");
        }

        return CreateOrReusePendingRequest(interactorId, registered.Spec.InteractableId, source, selectedOption);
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
        if (!TryValidatePendingRequestAfterCallback(requestId, "re-verification", out request, out var callbackFailure))
        {
            return callbackFailure;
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
            if (!TryValidatePendingRequestAfterCallback(requestId, "extra verification", out request, out callbackFailure))
            {
                return callbackFailure;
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

        var isImmediate = verifiedOption.CompletionMode == InteractionCompletionMode.Immediate;
        var resultSession = isImmediate
            ? activeSession with { Status = InteractionSessionStatus.Completed }
            : activeSession;

        _sessions.Add(sessionId, resultSession);
        if (!isImmediate)
        {
            _activeSessionIdsByInteractor.Add(request.InteractorId, sessionId);
        }

        if (HasRequestOrSessionSubscribers)
        {
            var dispatchItems = new List<InteractionDispatchItem>(isImmediate ? 3 : 2)
            {
                CreateRequestDispatchItem(
                    requestId,
                    new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, approvedRequest)),
                CreateSessionDispatchItem(
                    sessionId,
                    new InteractionSessionChangedEvent(PreviousStatus: null, activeSession)),
            };

            if (isImmediate)
            {
                dispatchItems.Add(CreateSessionDispatchItem(
                    sessionId,
                    new InteractionSessionChangedEvent(InteractionSessionStatus.Active, resultSession)));
            }

            _dispatchCoordinator.EnqueueAndDrain(dispatchItems);
        }

        return InteractionResult<InteractionSession>.Success(resultSession);
    }

    public InteractionResult<InteractionRequest> DenyRequest(InteractionRequestId requestId, string? reason = null)
        => TerminatePendingRequest(requestId, InteractionRequestStatus.Denied, reason);

    public InteractionResult<InteractionRequest> CancelRequest(InteractionRequestId requestId, string? reason = null)
        => TerminatePendingRequest(requestId, InteractionRequestStatus.Cancelled, reason);

    public InteractionResult<InteractionSession> CompleteSession(InteractionSessionId sessionId)
        => TerminateActiveSession(sessionId, InteractionSessionStatus.Completed, reason: null);

    public InteractionResult<InteractionSession> CancelSession(InteractionSessionId sessionId, string? reason = null)
        => TerminateActiveSession(sessionId, InteractionSessionStatus.Cancelled, reason);

    private bool TryValidatePendingRequestAfterCallback(
        InteractionRequestId requestId,
        string callbackPhase,
        [NotNullWhen(true)] out InteractionRequest? request,
        out InteractionResult<InteractionSession> failure)
    {
        if (!_requests.TryGetValue(requestId, out var currentRequest) || !currentRequest.IsPending)
        {
            request = null;
            failure = InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.RequestAlreadyResolved,
                $"Interaction request '{requestId}' was already resolved during {callbackPhase}.");
            return false;
        }

        if (_activeSessionIdsByInteractor.ContainsKey(currentRequest.InteractorId))
        {
            request = null;
            failure = InteractionResult<InteractionSession>.Failure(
                InteractionFailureReason.InteractorBusy,
                $"Interactor '{currentRequest.InteractorId.Value}' already has an active interaction session.");
            return false;
        }

        if (!_interactables.ContainsKey(currentRequest.InteractableId))
        {
            var reason = $"Interactable '{currentRequest.InteractableId.Value}' is no longer registered.";
            RejectPendingRequest(currentRequest, reason);
            request = null;
            failure = InteractionResult<InteractionSession>.Failure(InteractionFailureReason.TargetNotRegistered, reason);
            return false;
        }

        request = currentRequest;
        failure = default;
        return true;
    }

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
            _dispatchCoordinator.EnqueueAndDrain(CreateSessionDispatchItem(sessionId, changedEvent));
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

        var updated = TransitionPendingRequest(request, terminalStatus, reason);
        return InteractionResult<InteractionRequest>.Success(updated);
    }

    private void RejectPendingRequest(InteractionRequest request, string reason)
        => TransitionPendingRequest(request, InteractionRequestStatus.Rejected, reason);

    private InteractionRequest TransitionPendingRequest(
        InteractionRequest request,
        InteractionRequestStatus terminalStatus,
        string? reason)
    {
        var dedupKey = new PendingRequestKey(request.InteractorId, request.InteractableId, request.OptionId);
        _pendingRequestIdsByKey.Remove(dedupKey);

        var updated = request with
        {
            Status = terminalStatus,
            Reason = reason,
        };
        _requests[request.RequestId] = updated;

        if (_requestChangedHub.HasSubscribers)
        {
            var changedEvent = new InteractionRequestChangedEvent(InteractionRequestStatus.Pending, updated);
            _dispatchCoordinator.EnqueueAndDrain(CreateRequestDispatchItem(request.RequestId, changedEvent));
        }

        return updated;
    }

    private bool HasRequestOrSessionSubscribers
        => _requestChangedHub.HasSubscribers || _sessionChangedHub.HasSubscribers;

    private bool HasAnyEventSubscribers
        => _selectionChangedHub.HasSubscribers || _requestChangedHub.HasSubscribers || _sessionChangedHub.HasSubscribers;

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
            _dispatchCoordinator.EnqueueAndDrain(CreateRequestDispatchItem(requestId, changedEvent));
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

    private InteractionDispatchItem CreateRequestDispatchItem(
        InteractionRequestId requestId,
        InteractionRequestChangedEvent changedEvent)
        => new(
            FormatRequestTargetName(requestId),
            _requestChangedHub,
            () => _requestChangedHub.Publish(changedEvent));

    private InteractionDispatchItem CreateSessionDispatchItem(
        InteractionSessionId sessionId,
        InteractionSessionChangedEvent changedEvent)
        => new(
            FormatSessionTargetName(sessionId),
            _sessionChangedHub,
            () => _sessionChangedHub.Publish(changedEvent));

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

    private static string FormatSessionTargetName(InteractionSessionId sessionId)
        => $"Session:{sessionId.Value}";

    private readonly record struct PendingRequestKey(
        InteractorId InteractorId,
        InteractableId InteractableId,
        InteractionOptionId OptionId);
}
