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
    private ulong _clearEpoch;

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

        var startClearEpoch = _clearEpoch;
        var deduplicated = DeduplicateCandidates(candidates);
        var nextSnapshot = ComputeSelectionSnapshot(
            interactorId,
            source,
            deduplicated,
            startClearEpoch,
            out var liveCandidates);

        if (_clearEpoch != startClearEpoch)
        {
            return InteractionResult<InteractionSelectionSnapshot>.Success(GetSelection(interactorId, source));
        }

        var key = new SelectionKey(interactorId, source);
        var previousSnapshot = _selections.TryGetValue(key, out var existing)
            ? existing.Snapshot
            : InteractionSelectionSnapshot.Empty(interactorId, source);

        if (liveCandidates.Length == 0 && !nextSnapshot.HasFocus)
        {
            _selections.Remove(key);
        }
        else
        {
            _selections[key] = new SelectionEntry(liveCandidates, nextSnapshot);
        }

        if (!previousSnapshot.Equals(nextSnapshot) && _selectionChangedHub.HasSubscribers)
        {
            var changedEvent = new InteractionSelectionChangedEvent(interactorId, source, previousSnapshot, nextSnapshot);
            _dispatchCoordinator.EnqueueAndDrain(CreateSelectionDispatchItem(interactorId, source, changedEvent));
        }

        return InteractionResult<InteractionSelectionSnapshot>.Success(nextSnapshot);
    }

    private InteractionSelectionSnapshot ComputeSelectionSnapshot(
        InteractorId interactorId,
        InteractionSource source,
        IndexedCandidate[] deduplicatedCandidates,
        ulong expectedClearEpoch,
        out IndexedCandidate[] liveCandidates)
    {
        if (deduplicatedCandidates.Length == 0)
        {
            liveCandidates = [];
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
            if (_clearEpoch != expectedClearEpoch)
            {
                liveCandidates = [];
                return InteractionSelectionSnapshot.Empty(interactorId, source);
            }

            if (options.Count == 0
                || !_interactables.TryGetValue(indexed.Candidate.InteractableId, out var currentRegistered)
                || !ReferenceEquals(currentRegistered, registered))
            {
                continue;
            }

            valid ??= new List<EvaluatedCandidate>();
            valid.Add(new EvaluatedCandidate(indexed.Candidate, indexed.OrderIndex, registered, options));
        }

        // Re-verify liveness of all evaluated candidates in case a later OptionProvider unregistered an earlier one.
        if (valid is not null && valid.Count > 0)
        {
            for (var i = valid.Count - 1; i >= 0; i--)
            {
                var evaluated = valid[i];
                if (!_interactables.TryGetValue(evaluated.Candidate.InteractableId, out var currentRegistered)
                    || !ReferenceEquals(currentRegistered, evaluated.Registered))
                {
                    valid.RemoveAt(i);
                }
            }
        }

        liveCandidates = FilterLiveCandidates(deduplicatedCandidates);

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
        var defaultOption = ResolveDefaultOption(focused.Registered.Spec, focused.AvailableOptions);

        return new InteractionSelectionSnapshot(
            interactorId,
            source,
            Array.AsReadOnly(sortedCandidates),
            focused.AvailableOptions,
            defaultOption);
    }

    private IndexedCandidate[] FilterLiveCandidates(IndexedCandidate[] candidates)
    {
        if (candidates.Length == 0)
        {
            return [];
        }

        var liveCount = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (_interactables.ContainsKey(candidates[i].Candidate.InteractableId))
            {
                liveCount++;
            }
        }

        if (liveCount == candidates.Length)
        {
            return candidates;
        }

        if (liveCount == 0)
        {
            return [];
        }

        var filtered = new IndexedCandidate[liveCount];
        var writeIndex = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (_interactables.ContainsKey(candidates[i].Candidate.InteractableId))
            {
                filtered[writeIndex++] = candidates[i];
            }
        }

        return filtered;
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

    private InteractionDispatchItem CreateSelectionDispatchItem(
        InteractorId interactorId,
        InteractionSource source,
        InteractionSelectionChangedEvent changedEvent)
        => new(
            FormatSelectionTargetName(interactorId, source),
            _selectionChangedHub,
            () => _selectionChangedHub.Publish(changedEvent));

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
        RegisteredInteractable Registered,
        IReadOnlyList<InteractionOption> AvailableOptions);

    private sealed record SelectionEntry(
        IndexedCandidate[] CachedCandidates,
        InteractionSelectionSnapshot Snapshot);
}
