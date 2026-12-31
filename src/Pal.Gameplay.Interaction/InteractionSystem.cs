using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.Interaction;

/// <summary>
/// Non-static single-instance runtime facade coordinating interactable registration, dynamic option
/// evaluation, deterministic dual-source target selection, two-step interaction requests with forced
/// re-verification, managed session lifecycles, and FIFO post-commit event dispatch.
/// </summary>
public sealed partial class InteractionSystem
{
    private readonly InteractionDispatchCoordinator _dispatchCoordinator;
    private readonly InteractionEventHub<InteractionSelectionChangedEvent> _selectionChangedHub = new();
    private readonly Dictionary<InteractableId, RegisteredInteractable> _interactables = new();
    private readonly Dictionary<SelectionKey, SelectionEntry> _selections = new();

    public InteractionSystem(int maxReentrancyRounds = InteractionReentrancyLimitExceededException.DefaultMaxRounds)
    {
        _dispatchCoordinator = new InteractionDispatchCoordinator(maxReentrancyRounds);
    }

    public int MaxReentrancyRounds => _dispatchCoordinator.MaxReentrancyRounds;

    public int RegisteredInteractableCount => _interactables.Count;

    public event Action<InteractionSelectionChangedEvent>? SelectionChanged
    {
        add => _selectionChangedHub.Add(value);
        remove => _selectionChangedHub.Remove(value);
    }

    public IDisposable SubscribeSelectionChanged(Action<InteractionSelectionChangedEvent> handler)
        => _selectionChangedHub.Subscribe(handler);

    public bool IsRegistered(InteractableId interactableId)
        => interactableId.IsValid && _interactables.ContainsKey(interactableId);

    public bool TryGetInteractableSpec(InteractableId interactableId, [NotNullWhen(true)] out InteractableSpec? spec)
    {
        if (interactableId.IsValid && _interactables.TryGetValue(interactableId, out var entry))
        {
            spec = entry.Spec;
            return true;
        }

        spec = null;
        return false;
    }

    public InteractionSelectionSnapshot GetSelection(InteractorId interactorId, InteractionSource source)
    {
        InteractionEnumGuards.ThrowIfInvalidSource(source);

        if (interactorId.IsValid && _selections.TryGetValue(new SelectionKey(interactorId, source), out var entry))
        {
            return entry.Snapshot;
        }

        return InteractionSelectionSnapshot.Empty(interactorId, source);
    }

    public InteractionResult RegisterInteractable(
        InteractableSpec spec,
        InteractionOptionProvider? optionProvider = null)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var validationReport = InteractableSpecValidator.Validate(spec);
        if (!validationReport.IsValid)
        {
            var reason = validationReport.Diagnostics.Count > 0
                ? validationReport.Diagnostics[0].Message
                : "InteractableSpec failed static validation.";
            return InteractionResult.Failure(InteractionFailureReason.InvalidSpec, reason);
        }

        if (_interactables.ContainsKey(spec.InteractableId))
        {
            return InteractionResult.Failure(
                InteractionFailureReason.DuplicateInteractable,
                $"Interactable '{spec.InteractableId.Value}' is already registered.");
        }

        _interactables.Add(spec.InteractableId, new RegisteredInteractable(spec, optionProvider));
        return InteractionResult.Success();
    }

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

        List<InteractionDispatchItem>? dispatchItems = null;
        InvalidatePendingRequestsForTarget(interactableId, ref dispatchItems);
        InvalidateActiveSessionsForTarget(interactableId, ref dispatchItems);
        RefreshSelectionsAfterUnregister(interactableId, ref dispatchItems);

        if (dispatchItems is not null)
        {
            _dispatchCoordinator.EnqueueAndDrain(dispatchItems);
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

        List<InteractionDispatchItem>? dispatchItems = null;
        InvalidatePendingRequestsForInteractor(interactorId, ref dispatchItems);
        InvalidateActiveSessionForInteractor(interactorId, ref dispatchItems);
        ClearSelectionsForInteractor(interactorId, ref dispatchItems);

        if (dispatchItems is not null)
        {
            _dispatchCoordinator.EnqueueAndDrain(dispatchItems);
        }

        return InteractionResult.Success();
    }

    public void Clear()
    {
        List<InteractionDispatchItem>? dispatchItems = null;

        if (HasAnyEventSubscribers)
        {
            CollectAllPendingRequestInvalidations(ref dispatchItems);
            CollectAllActiveSessionInvalidations(ref dispatchItems);
            CollectAllSelectionClearEvents(ref dispatchItems);
        }

        _interactables.Clear();
        _selections.Clear();
        ClearAllRequestAndSessionState();

        if (dispatchItems is not null)
        {
            _dispatchCoordinator.EnqueueAndDrain(dispatchItems);
        }
    }

    public InteractionResult<InteractionSelectionSnapshot> UpdateSelection(
        InteractorId interactorId,
        InteractionSource source,
        IReadOnlyList<InteractionCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        InteractionEnumGuards.ThrowIfInvalidSource(source);

        if (!interactorId.IsValid)
        {
            return InteractionResult<InteractionSelectionSnapshot>.Failure(
                InteractionFailureReason.InvalidArgument,
                "InteractorId must be valid.");
        }

        var deduplicated = DeduplicateCandidates(candidates);
        var nextSnapshot = ComputeSelectionSnapshot(interactorId, source, deduplicated);

        var key = new SelectionKey(interactorId, source);
        var previousSnapshot = _selections.TryGetValue(key, out var existing)
            ? existing.Snapshot
            : InteractionSelectionSnapshot.Empty(interactorId, source);

        if (deduplicated.Length == 0 && !nextSnapshot.HasFocus)
        {
            _selections.Remove(key);
        }
        else
        {
            _selections[key] = new SelectionEntry(deduplicated, nextSnapshot);
        }

        if (!previousSnapshot.Equals(nextSnapshot) && _selectionChangedHub.HasSubscribers)
        {
            var changedEvent = new InteractionSelectionChangedEvent(interactorId, source, previousSnapshot, nextSnapshot);
            var targetName = FormatSelectionTargetName(interactorId, source);
            _dispatchCoordinator.EnqueueAndDrain(new InteractionDispatchItem(
                targetName,
                () => _selectionChangedHub.Publish(changedEvent)));
        }

        return InteractionResult<InteractionSelectionSnapshot>.Success(nextSnapshot);
    }

    private void RefreshSelectionsAfterUnregister(
        InteractableId removedId,
        ref List<InteractionDispatchItem>? dispatchItems)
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

        for (var i = 0; i < affectedKeys.Count; i++)
        {
            var key = affectedKeys[i];
            if (!_selections.TryGetValue(key, out var entry))
            {
                continue;
            }

            var remaining = RemoveCandidate(entry.CachedCandidates, removedId);
            var nextSnapshot = ComputeSelectionSnapshot(key.InteractorId, key.Source, remaining);
            var previousSnapshot = entry.Snapshot;

            if (remaining.Length == 0 && !nextSnapshot.HasFocus)
            {
                _selections.Remove(key);
            }
            else
            {
                _selections[key] = new SelectionEntry(remaining, nextSnapshot);
            }

            if (!previousSnapshot.Equals(nextSnapshot) && HasAnyEventSubscribers)
            {
                dispatchItems ??= new List<InteractionDispatchItem>();
                var changedEvent = new InteractionSelectionChangedEvent(
                    key.InteractorId,
                    key.Source,
                    previousSnapshot,
                    nextSnapshot);
                var targetName = FormatSelectionTargetName(key.InteractorId, key.Source);
                dispatchItems.Add(new InteractionDispatchItem(
                    targetName,
                    () => _selectionChangedHub.Publish(changedEvent)));
            }
        }
    }

    private void ClearSelectionsForInteractor(
        InteractorId interactorId,
        ref List<InteractionDispatchItem>? dispatchItems)
    {
        if (_selections.Count == 0)
        {
            return;
        }

        ClearSelectionChannel(interactorId, InteractionSource.Manual, ref dispatchItems);
        ClearSelectionChannel(interactorId, InteractionSource.Contact, ref dispatchItems);
    }

    private void ClearSelectionChannel(
        InteractorId interactorId,
        InteractionSource source,
        ref List<InteractionDispatchItem>? dispatchItems)
    {
        var key = new SelectionKey(interactorId, source);
        if (!_selections.Remove(key, out var entry))
        {
            return;
        }

        var previousSnapshot = entry.Snapshot;
        var emptySnapshot = InteractionSelectionSnapshot.Empty(previousSnapshot.InteractorId, source);
        if (!previousSnapshot.Equals(emptySnapshot) && HasAnyEventSubscribers)
        {
            dispatchItems ??= new List<InteractionDispatchItem>();
            var changedEvent = new InteractionSelectionChangedEvent(
                previousSnapshot.InteractorId,
                source,
                previousSnapshot,
                emptySnapshot);
            var targetName = FormatSelectionTargetName(previousSnapshot.InteractorId, source);
            dispatchItems.Add(new InteractionDispatchItem(
                targetName,
                () => _selectionChangedHub.Publish(changedEvent)));
        }
    }

    private void CollectAllSelectionClearEvents(ref List<InteractionDispatchItem>? dispatchItems)
    {
        if (_selections.Count == 0)
        {
            return;
        }

        List<SelectionKey>? nonEmptyKeys = null;
        foreach (var pair in _selections)
        {
            var previousSnapshot = pair.Value.Snapshot;
            var emptySnapshot = InteractionSelectionSnapshot.Empty(previousSnapshot.InteractorId, pair.Key.Source);
            if (!previousSnapshot.Equals(emptySnapshot))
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
        dispatchItems ??= new List<InteractionDispatchItem>();

        for (var i = 0; i < nonEmptyKeys.Count; i++)
        {
            var key = nonEmptyKeys[i];
            var previousSnapshot = _selections[key].Snapshot;
            var emptySnapshot = InteractionSelectionSnapshot.Empty(previousSnapshot.InteractorId, key.Source);
            var changedEvent = new InteractionSelectionChangedEvent(
                previousSnapshot.InteractorId,
                key.Source,
                previousSnapshot,
                emptySnapshot);
            var targetName = FormatSelectionTargetName(previousSnapshot.InteractorId, key.Source);
            dispatchItems.Add(new InteractionDispatchItem(
                targetName,
                () => _selectionChangedHub.Publish(changedEvent)));
        }
    }

    private InteractionSelectionSnapshot ComputeSelectionSnapshot(
        InteractorId interactorId,
        InteractionSource source,
        IndexedCandidate[] deduplicatedCandidates)
    {
        if (deduplicatedCandidates.Length == 0)
        {
            return InteractionSelectionSnapshot.Empty(interactorId, source);
        }

        List<EvaluatedCandidate>? valid = null;

        for (var i = 0; i < deduplicatedCandidates.Length; i++)
        {
            var indexed = deduplicatedCandidates[i];
            if (!_interactables.TryGetValue(indexed.Candidate.InteractableId, out var registered))
            {
                continue;
            }

            var options = EvaluateOptionsCore(interactorId, registered, source);
            if (options.Count == 0)
            {
                continue;
            }

            valid ??= new List<EvaluatedCandidate>();
            valid.Add(new EvaluatedCandidate(indexed.Candidate, indexed.OrderIndex, registered.Spec, options));
        }

        if (valid is null || valid.Count == 0)
        {
            return InteractionSelectionSnapshot.Empty(interactorId, source);
        }

        valid.Sort(static (left, right) =>
        {
            var priorityCompare = right.Candidate.Priority.CompareTo(left.Candidate.Priority);
            return priorityCompare != 0 ? priorityCompare : left.OrderIndex.CompareTo(right.OrderIndex);
        });

        var sortedCandidates = new InteractionCandidate[valid.Count];
        for (var i = 0; i < valid.Count; i++)
        {
            sortedCandidates[i] = valid[i].Candidate;
        }

        var focused = valid[0];
        var defaultOption = ResolveDefaultOption(focused.Spec, focused.AvailableOptions);

        return new InteractionSelectionSnapshot(
            interactorId,
            source,
            Array.AsReadOnly(sortedCandidates),
            focused.AvailableOptions,
            defaultOption);
    }

    private IReadOnlyList<InteractionOption> EvaluateOptionsCore(
        InteractorId interactorId,
        RegisteredInteractable registered,
        InteractionSource source)
    {
        if (registered.OptionProvider is null)
        {
            return ProjectStaticOptions(registered.Spec, source);
        }

        var query = new InteractionOptionQuery(interactorId, registered.Spec.InteractableId, source, registered.Spec);
        var rawOptions = registered.OptionProvider(query);
        if (rawOptions is null || rawOptions.Count == 0)
        {
            return ReadOnlyCollection<InteractionOption>.Empty;
        }

        return NormalizeDynamicOptions(rawOptions);
    }

    private static IReadOnlyList<InteractionOption> ProjectStaticOptions(
        InteractableSpec spec,
        InteractionSource source)
    {
        var sourceMask = source == InteractionSource.Manual
            ? InteractionTriggerSources.Manual
            : InteractionTriggerSources.Contact;

        var staticOptions = spec.Options;
        List<IndexedOption>? matched = null;

        for (var i = 0; i < staticOptions.Count; i++)
        {
            var optionSpec = staticOptions[i];
            if ((optionSpec.AllowedSources & sourceMask) == 0)
            {
                continue;
            }

            matched ??= new List<IndexedOption>();
            matched.Add(new IndexedOption(
                new InteractionOption(optionSpec.OptionId, optionSpec.Priority, optionSpec.CompletionMode),
                i));
        }

        if (matched is null || matched.Count == 0)
        {
            return ReadOnlyCollection<InteractionOption>.Empty;
        }

        return SortOptions(matched);
    }

    private static IReadOnlyList<InteractionOption> NormalizeDynamicOptions(
        IReadOnlyList<InteractionOption> rawOptions)
    {
        Dictionary<InteractionOptionId, int>? indexById = null;
        List<IndexedOption>? deduplicated = null;

        for (var i = 0; i < rawOptions.Count; i++)
        {
            var option = rawOptions[i];
            if (!option.OptionId.IsValid || !Enum.IsDefined(option.CompletionMode))
            {
                continue;
            }

            indexById ??= new Dictionary<InteractionOptionId, int>();
            deduplicated ??= new List<IndexedOption>();

            if (indexById.TryGetValue(option.OptionId, out var existingSlot))
            {
                if (option.Priority > deduplicated[existingSlot].Option.Priority)
                {
                    deduplicated[existingSlot] = new IndexedOption(option, i);
                }
            }
            else
            {
                indexById.Add(option.OptionId, deduplicated.Count);
                deduplicated.Add(new IndexedOption(option, i));
            }
        }

        if (deduplicated is null || deduplicated.Count == 0)
        {
            return ReadOnlyCollection<InteractionOption>.Empty;
        }

        return SortOptions(deduplicated);
    }

    private static IReadOnlyList<InteractionOption> SortOptions(List<IndexedOption> options)
    {
        options.Sort(static (left, right) =>
        {
            var priorityCompare = right.Option.Priority.CompareTo(left.Option.Priority);
            return priorityCompare != 0 ? priorityCompare : left.OrderIndex.CompareTo(right.OrderIndex);
        });

        var result = new InteractionOption[options.Count];
        for (var i = 0; i < options.Count; i++)
        {
            result[i] = options[i].Option;
        }

        return Array.AsReadOnly(result);
    }

    private static InteractionOption? ResolveDefaultOption(
        InteractableSpec spec,
        IReadOnlyList<InteractionOption> availableOptions)
    {
        if (availableOptions.Count == 0)
        {
            return null;
        }

        if (spec.DefaultOptionId.HasValue)
        {
            var preferredId = spec.DefaultOptionId.Value;
            for (var i = 0; i < availableOptions.Count; i++)
            {
                if (availableOptions[i].OptionId == preferredId)
                {
                    return availableOptions[i];
                }
            }
        }

        // AvailableOptions is already sorted by Priority descending, then stable input order.
        return availableOptions[0];
    }

    private IndexedCandidate[] DeduplicateCandidates(IReadOnlyList<InteractionCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        Dictionary<InteractableId, int>? indexById = null;
        List<IndexedCandidate>? deduplicated = null;

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!candidate.InteractableId.IsValid || !_interactables.ContainsKey(candidate.InteractableId))
            {
                continue;
            }

            indexById ??= new Dictionary<InteractableId, int>();
            deduplicated ??= new List<IndexedCandidate>();

            if (indexById.TryGetValue(candidate.InteractableId, out var existingSlot))
            {
                if (candidate.Priority > deduplicated[existingSlot].Candidate.Priority)
                {
                    deduplicated[existingSlot] = new IndexedCandidate(candidate, i);
                }
            }
            else
            {
                indexById.Add(candidate.InteractableId, deduplicated.Count);
                deduplicated.Add(new IndexedCandidate(candidate, i));
            }
        }

        return deduplicated is null || deduplicated.Count == 0
            ? []
            : deduplicated.ToArray();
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

    private static string FormatSelectionTargetName(InteractorId interactorId, InteractionSource source)
        => $"Selection:{interactorId.Value}:{source}";

    private sealed record RegisteredInteractable(
        InteractableSpec Spec,
        InteractionOptionProvider? OptionProvider);

    private readonly record struct SelectionKey(InteractorId InteractorId, InteractionSource Source)
    {
        public static int CompareDeterministic(SelectionKey left, SelectionKey right)
        {
            var interactorCompare = left.InteractorId.CompareTo(right.InteractorId);
            return interactorCompare != 0 ? interactorCompare : left.Source.CompareTo(right.Source);
        }
    }

    private readonly record struct IndexedCandidate(InteractionCandidate Candidate, int OrderIndex);

    private readonly record struct IndexedOption(InteractionOption Option, int OrderIndex);

    private readonly record struct EvaluatedCandidate(
        InteractionCandidate Candidate,
        int OrderIndex,
        InteractableSpec Spec,
        IReadOnlyList<InteractionOption> AvailableOptions);

    private sealed record SelectionEntry(
        IndexedCandidate[] CachedCandidates,
        InteractionSelectionSnapshot Snapshot);
}