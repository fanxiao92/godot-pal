using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Standalone mutable multi-source reference-counted gameplay tag container with O(1) hierarchical
/// and exact queries, per-handle provenance tracking, nested batching, and FIFO reentrancy protection.
/// </summary>
public sealed class GameplayTagSet
{
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly ITagDispatchCoordinator _dispatchCoordinator;

    private readonly Dictionary<GameplayTag, int> _exactCounts = new();
    private readonly Dictionary<GameplayTag, int> _hierarchicalCounts = new();
    private readonly Dictionary<GameplayTag, GameplayTag> _canonicalTags = new();
    private readonly Dictionary<GrantHandle, TagGrantRecord> _activeGrants = new();
    private readonly Dictionary<GrantSource, List<GrantHandle>> _handlesBySource = new();
    private readonly HashSet<GrantHandle> _revokedHandles = new();

    private readonly Dictionary<GameplayTag, BatchTagSnapshot> _batchSnapshots = new();
    private int _batchDepth;

    private readonly List<SubscriberEntry> _subscribers = new();
    private Action<TagChangedEvent>[] _subscriberSnapshot = [];
    private bool _subscriberSnapshotDirty;
    private ulong _nextSubscriptionId;

    public GameplayTagSet(int maxReentrancyRounds = GasReentrancyLimitExceededException.DefaultMaxRounds)
        : this(new GrantHandleGenerator(), new StandaloneTagDispatchCoordinator(maxReentrancyRounds))
    {
    }

    internal GameplayTagSet(GrantHandleGenerator handleGenerator, ITagDispatchCoordinator dispatchCoordinator)
    {
        ArgumentNullException.ThrowIfNull(handleGenerator);
        ArgumentNullException.ThrowIfNull(dispatchCoordinator);

        _handleGenerator = handleGenerator;
        _dispatchCoordinator = dispatchCoordinator;
    }

    public event Action<TagChangedEvent>? TagChanged
    {
        add
        {
            if (value is null)
            {
                return;
            }

            _nextSubscriptionId++;
            _subscribers.Add(new SubscriberEntry(_nextSubscriptionId, value));
            _subscriberSnapshotDirty = true;
        }
        remove
        {
            if (value is null)
            {
                return;
            }

            for (var i = _subscribers.Count - 1; i >= 0; i--)
            {
                if (_subscribers[i].Handler == value)
                {
                    _subscribers.RemoveAt(i);
                    _subscriberSnapshotDirty = true;
                    break;
                }
            }
        }
    }

    public int ActiveGrantCount => _activeGrants.Count;

    public IDisposable Subscribe(Action<TagChangedEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        _nextSubscriptionId++;
        var id = _nextSubscriptionId;
        _subscribers.Add(new SubscriberEntry(id, handler));
        _subscriberSnapshotDirty = true;
        return new SubscriptionScope(this, id);
    }

    public GrantResult Grant(GameplayTag tag, GrantSource source)
    {
        if (!tag.IsValid)
        {
            return GrantResult.Failure(GasFailureReason.InvalidValue, "GameplayTag must be valid.");
        }

        if (!source.IsValid)
        {
            return GrantResult.Failure(GasFailureReason.InvalidSource, "GrantSource must be valid.");
        }

        var handle = _handleGenerator.Next();
        var record = new TagGrantRecord(handle, tag, source);
        _activeGrants.Add(handle, record);

        if (!_handlesBySource.TryGetValue(source, out var sourceHandles))
        {
            sourceHandles = new List<GrantHandle>();
            _handlesBySource.Add(source, sourceHandles);
        }

        sourceHandles.Add(handle);

        var hierarchy = tag.HierarchySpan;
        TagDispatchItem[]? immediateItems = _batchDepth == 0 ? new TagDispatchItem[hierarchy.Length] : null;

        _exactCounts.TryGetValue(tag, out var oldExact);
        _exactCounts[tag] = oldExact + 1;

        for (var i = 0; i < hierarchy.Length; i++)
        {
            var node = hierarchy[i];
            var canonical = ResolveOrTrackCanonicalTag(node);
            _hierarchicalCounts.TryGetValue(canonical, out var oldCount);
            var newCount = oldCount + 1;
            _hierarchicalCounts[canonical] = newCount;

            if (_batchDepth > 0)
            {
                RecordBatchTouch(canonical, oldCount, source);
            }
            else
            {
                var changedEvent = new TagChangedEvent(canonical, oldCount, newCount, source);
                immediateItems![i] = new TagDispatchItem(canonical.Value, () => DeliverEvent(changedEvent));
            }
        }

        if (immediateItems is not null)
        {
            _dispatchCoordinator.EnqueueAndDrain(immediateItems);
        }

        return GrantResult.Success(handle);
    }

    public GasResult Revoke(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            return GasResult.Failure(GasFailureReason.InvalidHandle, "GrantHandle must be valid.");
        }

        if (!_activeGrants.Remove(handle, out var record))
        {
            return _revokedHandles.Contains(handle)
                ? GasResult.Failure(GasFailureReason.AlreadyRevoked, $"GrantHandle {handle} was already revoked.")
                : GasResult.Failure(GasFailureReason.InvalidHandle, $"GrantHandle {handle} is not recognized by this GameplayTagSet.");
        }

        _revokedHandles.Add(handle);
        RemoveHandleFromSourceIndex(record.Source, handle);

        var hierarchy = record.Tag.HierarchySpan;
        TagDispatchItem[]? immediateItems = _batchDepth == 0 ? new TagDispatchItem[hierarchy.Length] : null;

        DecrementExactCount(record.Tag);

        for (var i = 0; i < hierarchy.Length; i++)
        {
            var node = hierarchy[i];
            var canonical = GetCanonicalTag(node);
            var oldCount = _hierarchicalCounts[canonical];
            var newCount = oldCount - 1;

            if (newCount == 0)
            {
                _hierarchicalCounts.Remove(canonical);
                _canonicalTags.Remove(canonical);
            }
            else
            {
                _hierarchicalCounts[canonical] = newCount;
            }

            if (_batchDepth > 0)
            {
                RecordBatchTouch(canonical, oldCount, record.Source);
            }
            else
            {
                var changedEvent = new TagChangedEvent(canonical, oldCount, newCount, record.Source);
                immediateItems![i] = new TagDispatchItem(canonical.Value, () => DeliverEvent(changedEvent));
            }
        }

        if (immediateItems is not null)
        {
            _dispatchCoordinator.EnqueueAndDrain(immediateItems);
        }

        return GasResult.Success();
    }

    public TagRevokeBySourceResult RevokeBySource(GrantSource source)
    {
        if (!source.IsValid)
        {
            return TagRevokeBySourceResult.Failure(GasFailureReason.InvalidSource, "GrantSource must be valid.");
        }

        if (!_handlesBySource.TryGetValue(source, out var sourceHandles) || sourceHandles.Count == 0)
        {
            return TagRevokeBySourceResult.Success(source, ReadOnlyCollection<TagGrantRecord>.Empty);
        }

        var revokedRecords = new TagGrantRecord[sourceHandles.Count];
        using (BeginBatch())
        {
            // Snapshot handles before revoking so iteration is unaffected by mutations.
            var handlesSnapshot = sourceHandles.ToArray();
            for (var i = 0; i < handlesSnapshot.Length; i++)
            {
                var handle = handlesSnapshot[i];
                revokedRecords[i] = _activeGrants[handle];
                Revoke(handle);
            }
        }

        return TagRevokeBySourceResult.Success(source, revokedRecords);
    }

    public IDisposable BeginBatch()
    {
        _batchDepth++;
        return new BatchScope(this);
    }

    public bool HasTag(GameplayTag tag)
        => tag.IsValid && _hierarchicalCounts.ContainsKey(tag);

    public bool HasTagExact(GameplayTag tag)
        => tag.IsValid && _exactCounts.ContainsKey(tag);

    public int GetTagCount(GameplayTag tag)
        => tag.IsValid && _hierarchicalCounts.TryGetValue(tag, out var count) ? count : 0;

    public int GetExactTagCount(GameplayTag tag)
        => tag.IsValid && _exactCounts.TryGetValue(tag, out var count) ? count : 0;

    public bool HasAny(ReadOnlySpan<GameplayTag> tags)
    {
        for (var i = 0; i < tags.Length; i++)
        {
            if (HasTag(tags[i]))
            {
                return true;
            }
        }

        return false;
    }

    public bool HasAny(IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);

        foreach (var tag in tags)
        {
            if (HasTag(tag))
            {
                return true;
            }
        }

        return false;
    }

    public bool HasAnyExact(ReadOnlySpan<GameplayTag> tags)
    {
        for (var i = 0; i < tags.Length; i++)
        {
            if (HasTagExact(tags[i]))
            {
                return true;
            }
        }

        return false;
    }

    public bool HasAnyExact(IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);

        foreach (var tag in tags)
        {
            if (HasTagExact(tag))
            {
                return true;
            }
        }

        return false;
    }

    public bool HasAll(ReadOnlySpan<GameplayTag> tags)
    {
        for (var i = 0; i < tags.Length; i++)
        {
            if (!HasTag(tags[i]))
            {
                return false;
            }
        }

        return true;
    }

    public bool HasAll(IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);

        foreach (var tag in tags)
        {
            if (!HasTag(tag))
            {
                return false;
            }
        }

        return true;
    }

    public bool HasAllExact(ReadOnlySpan<GameplayTag> tags)
    {
        for (var i = 0; i < tags.Length; i++)
        {
            if (!HasTagExact(tags[i]))
            {
                return false;
            }
        }

        return true;
    }

    public bool HasAllExact(IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);

        foreach (var tag in tags)
        {
            if (!HasTagExact(tag))
            {
                return false;
            }
        }

        return true;
    }

    public bool HasNone(ReadOnlySpan<GameplayTag> tags) => !HasAny(tags);

    public bool HasNone(IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        return !HasAny(tags);
    }

    public bool HasNoneExact(ReadOnlySpan<GameplayTag> tags) => !HasAnyExact(tags);

    public bool HasNoneExact(IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        return !HasAnyExact(tags);
    }

    public bool Matches(GameplayTagQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.Matches(this);
    }

    public bool TryGetGrant(GrantHandle handle, out TagGrantRecord grant)
    {
        if (!handle.IsValid)
        {
            grant = default;
            return false;
        }

        return _activeGrants.TryGetValue(handle, out grant);
    }

    public IReadOnlyList<TagGrantRecord> GetActiveGrants()
    {
        if (_activeGrants.Count == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        var result = new TagGrantRecord[_activeGrants.Count];
        var index = 0;
        foreach (var record in _activeGrants.Values)
        {
            result[index++] = record;
        }

        Array.Sort(result, static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(result);
    }

    public IReadOnlyList<TagGrantRecord> GetGrantsBySource(GrantSource source)
    {
        if (!source.IsValid || !_handlesBySource.TryGetValue(source, out var handles) || handles.Count == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        var result = new TagGrantRecord[handles.Count];
        for (var i = 0; i < handles.Count; i++)
        {
            result[i] = _activeGrants[handles[i]];
        }

        Array.Sort(result, static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(result);
    }

    public IReadOnlyList<TagGrantRecord> GetGrantsByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || _activeGrants.Count == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        List<TagGrantRecord>? matches = null;
        foreach (var record in _activeGrants.Values)
        {
            if (string.Equals(record.Source.Category, category, StringComparison.Ordinal))
            {
                matches ??= new List<TagGrantRecord>();
                matches.Add(record);
            }
        }

        if (matches is null || matches.Count == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        matches.Sort(static (a, b) => a.Handle.CompareTo(b.Handle));
        return matches.AsReadOnly();
    }

    public IReadOnlyList<GameplayTag> GetActiveTags()
    {
        if (_exactCounts.Count == 0)
        {
            return ReadOnlyCollection<GameplayTag>.Empty;
        }

        var result = new GameplayTag[_exactCounts.Count];
        var index = 0;
        foreach (var tag in _exactCounts.Keys)
        {
            result[index++] = GetCanonicalTag(tag);
        }

        Array.Sort(result);
        return Array.AsReadOnly(result);
    }

    internal void EnterExternalBatch()
    {
        _batchDepth++;
    }

    internal void ExitExternalBatch(List<TagDispatchItem> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        if (_batchDepth == 0)
        {
            return;
        }

        _batchDepth--;
        if (_batchDepth > 0)
        {
            return;
        }

        CollectPendingBatchDispatchItems(destination);
    }

    private void ExitBatchScope()
    {
        if (_batchDepth == 0)
        {
            return;
        }

        _batchDepth--;
        if (_batchDepth > 0)
        {
            return;
        }

        if (_batchSnapshots.Count == 0)
        {
            return;
        }

        var items = new List<TagDispatchItem>(_batchSnapshots.Count);
        CollectPendingBatchDispatchItems(items);
        if (items.Count > 0)
        {
            _dispatchCoordinator.EnqueueAndDrain(items.ToArray());
        }
    }

    private void CollectPendingBatchDispatchItems(List<TagDispatchItem> destination)
    {
        if (_batchSnapshots.Count == 0)
        {
            return;
        }

        var changedTags = new List<TagChangedEvent>(_batchSnapshots.Count);
        foreach (var pair in _batchSnapshots)
        {
            var snapshot = pair.Value;
            _hierarchicalCounts.TryGetValue(snapshot.CanonicalTag, out var newCount);
            if (snapshot.InitialCount == newCount)
            {
                continue;
            }

            var triggerSource = snapshot.HasMultipleSources ? (GrantSource?)null : snapshot.SingleSource;
            changedTags.Add(new TagChangedEvent(snapshot.CanonicalTag, snapshot.InitialCount, newCount, triggerSource));
        }

        _batchSnapshots.Clear();

        if (changedTags.Count == 0)
        {
            return;
        }

        changedTags.Sort(static (a, b) => a.Tag.CompareTo(b.Tag));

        for (var i = 0; i < changedTags.Count; i++)
        {
            var changedEvent = changedTags[i];
            destination.Add(new TagDispatchItem(changedEvent.Tag.Value, () => DeliverEvent(changedEvent)));
        }
    }

    private void RecordBatchTouch(GameplayTag canonicalTag, int countBeforeMutation, GrantSource source)
    {
        if (!_batchSnapshots.TryGetValue(canonicalTag, out var snapshot))
        {
            _batchSnapshots.Add(
                canonicalTag,
                new BatchTagSnapshot(canonicalTag, countBeforeMutation, source, HasMultipleSources: false));
            return;
        }

        if (!snapshot.HasMultipleSources && snapshot.SingleSource != source)
        {
            _batchSnapshots[canonicalTag] = snapshot with { HasMultipleSources = true };
        }
    }

    private GameplayTag ResolveOrTrackCanonicalTag(GameplayTag tag)
    {
        if (_canonicalTags.TryGetValue(tag, out var existing))
        {
            return existing;
        }

        _canonicalTags.Add(tag, tag);
        return tag;
    }

    private GameplayTag GetCanonicalTag(GameplayTag tag)
        => _canonicalTags.TryGetValue(tag, out var existing) ? existing : tag;

    private void DecrementExactCount(GameplayTag tag)
    {
        var remaining = _exactCounts[tag] - 1;
        if (remaining == 0)
        {
            _exactCounts.Remove(tag);
        }
        else
        {
            _exactCounts[tag] = remaining;
        }
    }

    private void RemoveHandleFromSourceIndex(GrantSource source, GrantHandle handle)
    {
        if (!_handlesBySource.TryGetValue(source, out var handles))
        {
            return;
        }

        handles.Remove(handle);
        if (handles.Count == 0)
        {
            _handlesBySource.Remove(source);
        }
    }

    private void UnsubscribeById(ulong subscriptionId)
    {
        for (var i = 0; i < _subscribers.Count; i++)
        {
            if (_subscribers[i].Id == subscriptionId)
            {
                _subscribers.RemoveAt(i);
                _subscriberSnapshotDirty = true;
                break;
            }
        }
    }

    private void DeliverEvent(TagChangedEvent changedEvent)
    {
        if (_subscriberSnapshotDirty)
        {
            _subscriberSnapshot = _subscribers.Count == 0
                ? []
                : _subscribers.Select(static s => s.Handler).ToArray();
            _subscriberSnapshotDirty = false;
        }

        var handlers = _subscriberSnapshot;
        for (var i = 0; i < handlers.Length; i++)
        {
            handlers[i](changedEvent);
        }
    }

    private readonly record struct BatchTagSnapshot(
        GameplayTag CanonicalTag,
        int InitialCount,
        GrantSource SingleSource,
        bool HasMultipleSources);

    private readonly record struct SubscriberEntry(ulong Id, Action<TagChangedEvent> Handler);

    private sealed class BatchScope : IDisposable
    {
        private GameplayTagSet? _owner;

        public BatchScope(GameplayTagSet owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            var owner = _owner;
            if (owner is null)
            {
                return;
            }

            _owner = null;
            owner.ExitBatchScope();
        }
    }

    private sealed class SubscriptionScope : IDisposable
    {
        private GameplayTagSet? _owner;
        private readonly ulong _subscriptionId;

        public SubscriptionScope(GameplayTagSet owner, ulong subscriptionId)
        {
            _owner = owner;
            _subscriptionId = subscriptionId;
        }

        public void Dispose()
        {
            var owner = _owner;
            if (owner is null)
            {
                return;
            }

            _owner = null;
            owner.UnsubscribeById(_subscriptionId);
        }
    }
}