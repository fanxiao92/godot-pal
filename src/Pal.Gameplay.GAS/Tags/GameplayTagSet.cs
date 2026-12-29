using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Standalone mutable multi-source reference-counted gameplay tag container with O(1) hierarchical
/// and exact queries, per-handle provenance tracking, nested batching, and FIFO reentrancy protection.
/// </summary>
public sealed class GameplayTagSet
{
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly IGasDispatchCoordinator _dispatchCoordinator;
    private readonly GasEventHub<TagChangedEvent> _eventHub = new();

    private readonly Dictionary<GameplayTag, int> _exactCounts = new();
    private readonly Dictionary<GameplayTag, int> _hierarchicalCounts = new();
    private readonly Dictionary<GameplayTag, GameplayTag> _canonicalTags = new();
    private readonly Dictionary<GrantHandle, TagGrantEntry> _activeGrants = new();
    private readonly Dictionary<GrantSource, List<GrantHandle>> _handlesBySource = new();
    private readonly HashSet<GrantHandle> _revokedHandles = new();
    private int _directGrantCount;

    private readonly Dictionary<GameplayTag, BatchTagSnapshot> _batchSnapshots = new();
    private int _batchDepth;

    public GameplayTagSet(int maxReentrancyRounds = GasReentrancyLimitExceededException.DefaultMaxRounds)
        : this(new GrantHandleGenerator(), new FifoGasDispatchCoordinator(maxReentrancyRounds))
    {
    }

    internal GameplayTagSet(GrantHandleGenerator handleGenerator, IGasDispatchCoordinator dispatchCoordinator)
    {
        ArgumentNullException.ThrowIfNull(handleGenerator);
        ArgumentNullException.ThrowIfNull(dispatchCoordinator);

        _handleGenerator = handleGenerator;
        _dispatchCoordinator = dispatchCoordinator;
    }

    public event Action<TagChangedEvent>? TagChanged
    {
        add => _eventHub.Add(value);
        remove => _eventHub.Remove(value);
    }

    public int ActiveGrantCount => _activeGrants.Count;

    internal int DirectGrantCount => _directGrantCount;

    public IDisposable Subscribe(Action<TagChangedEvent> handler)
        => _eventHub.Subscribe(handler);

    public GrantResult Grant(GameplayTag tag, GrantSource source)
        => GrantCore(tag, source, GasGrantOrigin.Direct);

    internal GrantResult GrantDerived(GameplayTag tag, GrantSource source)
        => GrantCore(tag, source, GasGrantOrigin.Derived);

    private GrantResult GrantCore(GameplayTag tag, GrantSource source, GasGrantOrigin origin)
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
        _activeGrants.Add(handle, new TagGrantEntry(record, origin));
        if (origin == GasGrantOrigin.Direct)
        {
            _directGrantCount++;
        }

        if (!_handlesBySource.TryGetValue(source, out var sourceHandles))
        {
            sourceHandles = new List<GrantHandle>();
            _handlesBySource.Add(source, sourceHandles);
        }

        sourceHandles.Add(handle);

        var hierarchy = tag.HierarchySpan;
        GasDispatchItem[]? immediateItems = _batchDepth == 0 ? new GasDispatchItem[hierarchy.Length] : null;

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
                immediateItems![i] = new GasDispatchItem(canonical.Value, () => _eventHub.Publish(changedEvent));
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

        if (!_activeGrants.TryGetValue(handle, out var entry))
        {
            return _revokedHandles.Contains(handle)
                ? GasResult.Failure(GasFailureReason.AlreadyRevoked, $"GrantHandle {handle} was already revoked.")
                : GasResult.Failure(GasFailureReason.InvalidHandle, $"GrantHandle {handle} is not recognized by this GameplayTagSet.");
        }

        if (entry.Origin != GasGrantOrigin.Direct)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidHandle,
                $"GrantHandle {handle} is managed internally and cannot be revoked directly.");
        }

        RevokeCore(handle, entry, recordRevokedHistory: true);
        return GasResult.Success();
    }

    internal GasResult RevokeDerived(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            return GasResult.Failure(GasFailureReason.InvalidHandle, "GrantHandle must be valid.");
        }

        if (!_activeGrants.TryGetValue(handle, out var entry) || entry.Origin != GasGrantOrigin.Derived)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidHandle,
                $"GrantHandle {handle} does not belong to an active derived grant in this GameplayTagSet.");
        }

        RevokeCore(handle, entry, recordRevokedHistory: false);
        return GasResult.Success();
    }

    private void RevokeCore(GrantHandle handle, TagGrantEntry entry, bool recordRevokedHistory)
    {
        _activeGrants.Remove(handle);
        if (entry.Origin == GasGrantOrigin.Direct)
        {
            _directGrantCount--;
        }

        if (recordRevokedHistory)
        {
            _revokedHandles.Add(handle);
        }

        var record = entry.Record;
        RemoveHandleFromSourceIndex(record.Source, handle);

        var hierarchy = record.Tag.HierarchySpan;
        GasDispatchItem[]? immediateItems = _batchDepth == 0 ? new GasDispatchItem[hierarchy.Length] : null;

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
                immediateItems![i] = new GasDispatchItem(canonical.Value, () => _eventHub.Publish(changedEvent));
            }
        }

        if (immediateItems is not null)
        {
            _dispatchCoordinator.EnqueueAndDrain(immediateItems);
        }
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

        List<GrantHandle>? directHandles = null;
        for (var i = 0; i < sourceHandles.Count; i++)
        {
            var handle = sourceHandles[i];
            if (_activeGrants[handle].Origin == GasGrantOrigin.Direct)
            {
                directHandles ??= new List<GrantHandle>();
                directHandles.Add(handle);
            }
        }

        if (directHandles is null || directHandles.Count == 0)
        {
            return TagRevokeBySourceResult.Success(source, ReadOnlyCollection<TagGrantRecord>.Empty);
        }

        directHandles.Sort(static (a, b) => a.CompareTo(b));
        var revokedRecords = new TagGrantRecord[directHandles.Count];
        using (BeginBatch())
        {
            for (var i = 0; i < directHandles.Count; i++)
            {
                var handle = directHandles[i];
                var entry = _activeGrants[handle];
                revokedRecords[i] = entry.Record;
                RevokeCore(handle, entry, recordRevokedHistory: true);
            }
        }

        return TagRevokeBySourceResult.Success(source, revokedRecords);
    }

    public IDisposable BeginBatch()
    {
        _batchDepth++;
        return new GasBatchScope(ExitBatchScope);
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
        if (handle.IsValid && _activeGrants.TryGetValue(handle, out var entry))
        {
            grant = entry.Record;
            return true;
        }

        grant = default;
        return false;
    }

    internal bool IsDerivedGrant(GrantHandle handle)
        => handle.IsValid && _activeGrants.TryGetValue(handle, out var entry) && entry.Origin == GasGrantOrigin.Derived;

    internal IReadOnlyList<TagGrantRecord> GetDirectGrants()
    {
        if (_directGrantCount == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        var result = new TagGrantRecord[_directGrantCount];
        var index = 0;
        foreach (var entry in _activeGrants.Values)
        {
            if (entry.Origin == GasGrantOrigin.Direct)
            {
                result[index++] = entry.Record;
            }
        }

        Array.Sort(result, static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(result);
    }

    internal IReadOnlyList<TagGrantRecord> GetDirectGrantsBySource(GrantSource source)
    {
        if (!source.IsValid
            || _directGrantCount == 0
            || !_handlesBySource.TryGetValue(source, out var handles)
            || handles.Count == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        List<TagGrantRecord>? matches = null;
        for (var i = 0; i < handles.Count; i++)
        {
            var entry = _activeGrants[handles[i]];
            if (entry.Origin == GasGrantOrigin.Direct)
            {
                matches ??= [];
                matches.Add(entry.Record);
            }
        }

        if (matches is null || matches.Count == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        matches.Sort(static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(matches.ToArray());
    }

    internal IReadOnlyList<TagGrantRecord> GetDirectGrantsByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || _directGrantCount == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        List<TagGrantRecord>? matches = null;
        foreach (var entry in _activeGrants.Values)
        {
            if (entry.Origin == GasGrantOrigin.Direct
                && string.Equals(entry.Record.Source.Category, category, StringComparison.Ordinal))
            {
                matches ??= [];
                matches.Add(entry.Record);
            }
        }

        if (matches is null || matches.Count == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        matches.Sort(static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(matches.ToArray());
    }

    public IReadOnlyList<TagGrantRecord> GetActiveGrants()
    {
        if (_activeGrants.Count == 0)
        {
            return ReadOnlyCollection<TagGrantRecord>.Empty;
        }

        var result = new TagGrantRecord[_activeGrants.Count];
        var index = 0;
        foreach (var entry in _activeGrants.Values)
        {
            result[index++] = entry.Record;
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
            result[i] = _activeGrants[handles[i]].Record;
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
        foreach (var entry in _activeGrants.Values)
        {
            var record = entry.Record;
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

    internal RestoreRollbackState CaptureRollbackState()
    {
        var handlesBySourceCopy = new Dictionary<GrantSource, List<GrantHandle>>(_handlesBySource.Count);
        foreach (var pair in _handlesBySource)
        {
            handlesBySourceCopy.Add(pair.Key, new List<GrantHandle>(pair.Value));
        }

        return new RestoreRollbackState(
            new Dictionary<GameplayTag, int>(_exactCounts),
            new Dictionary<GameplayTag, int>(_hierarchicalCounts),
            new Dictionary<GameplayTag, GameplayTag>(_canonicalTags),
            new Dictionary<GrantHandle, TagGrantEntry>(_activeGrants),
            handlesBySourceCopy,
            new HashSet<GrantHandle>(_revokedHandles),
            _directGrantCount,
            new Dictionary<GameplayTag, BatchTagSnapshot>(_batchSnapshots));
    }

    internal void ApplyRollbackState(RestoreRollbackState rollback)
    {
        _exactCounts.Clear();
        foreach (var pair in rollback.ExactCounts)
        {
            _exactCounts.Add(pair.Key, pair.Value);
        }

        _hierarchicalCounts.Clear();
        foreach (var pair in rollback.HierarchicalCounts)
        {
            _hierarchicalCounts.Add(pair.Key, pair.Value);
        }

        _canonicalTags.Clear();
        foreach (var pair in rollback.CanonicalTags)
        {
            _canonicalTags.Add(pair.Key, pair.Value);
        }

        _activeGrants.Clear();
        foreach (var pair in rollback.ActiveGrants)
        {
            _activeGrants.Add(pair.Key, pair.Value);
        }

        _handlesBySource.Clear();
        foreach (var pair in rollback.HandlesBySource)
        {
            _handlesBySource.Add(pair.Key, new List<GrantHandle>(pair.Value));
        }

        _revokedHandles.Clear();
        foreach (var handle in rollback.RevokedHandles)
        {
            _revokedHandles.Add(handle);
        }

        _directGrantCount = rollback.DirectGrantCount;

        _batchSnapshots.Clear();
        foreach (var pair in rollback.BatchSnapshots)
        {
            _batchSnapshots.Add(pair.Key, pair.Value);
        }
    }

    internal void RestoreDirectGrants(ReadOnlySpan<DirectTagGrantSnapshot> directGrants)
    {
        foreach (var pair in _hierarchicalCounts)
        {
            if (!_batchSnapshots.TryGetValue(pair.Key, out var existing))
            {
                _batchSnapshots.Add(
                    pair.Key,
                    new BatchTagSnapshot(pair.Key, pair.Value, default, HasMultipleSources: true));
            }
            else if (!existing.HasMultipleSources)
            {
                _batchSnapshots[pair.Key] = existing with { HasMultipleSources = true };
            }
        }

        _exactCounts.Clear();
        _hierarchicalCounts.Clear();
        _canonicalTags.Clear();
        _activeGrants.Clear();
        _handlesBySource.Clear();
        _revokedHandles.Clear();
        _directGrantCount = 0;

        for (var i = 0; i < directGrants.Length; i++)
        {
            var grant = directGrants[i];
            GrantCore(grant.Tag, grant.Source, GasGrantOrigin.Direct);
        }
    }

    internal sealed class RestoreRollbackState
    {
        internal RestoreRollbackState(
            Dictionary<GameplayTag, int> exactCounts,
            Dictionary<GameplayTag, int> hierarchicalCounts,
            Dictionary<GameplayTag, GameplayTag> canonicalTags,
            Dictionary<GrantHandle, TagGrantEntry> activeGrants,
            Dictionary<GrantSource, List<GrantHandle>> handlesBySource,
            HashSet<GrantHandle> revokedHandles,
            int directGrantCount,
            Dictionary<GameplayTag, BatchTagSnapshot> batchSnapshots)
        {
            ExactCounts = exactCounts;
            HierarchicalCounts = hierarchicalCounts;
            CanonicalTags = canonicalTags;
            ActiveGrants = activeGrants;
            HandlesBySource = handlesBySource;
            RevokedHandles = revokedHandles;
            DirectGrantCount = directGrantCount;
            BatchSnapshots = batchSnapshots;
        }

        internal Dictionary<GameplayTag, int> ExactCounts { get; }
        internal Dictionary<GameplayTag, int> HierarchicalCounts { get; }
        internal Dictionary<GameplayTag, GameplayTag> CanonicalTags { get; }
        internal Dictionary<GrantHandle, TagGrantEntry> ActiveGrants { get; }
        internal Dictionary<GrantSource, List<GrantHandle>> HandlesBySource { get; }
        internal HashSet<GrantHandle> RevokedHandles { get; }
        internal int DirectGrantCount { get; }
        internal Dictionary<GameplayTag, BatchTagSnapshot> BatchSnapshots { get; }
    }

    internal void ExitExternalBatch(List<GasDispatchItem> destination)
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

        var items = new List<GasDispatchItem>(_batchSnapshots.Count);
        CollectPendingBatchDispatchItems(items);
        if (items.Count > 0)
        {
            _dispatchCoordinator.EnqueueAndDrain(items);
        }
    }

    private void CollectPendingBatchDispatchItems(List<GasDispatchItem> destination)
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
            destination.Add(new GasDispatchItem(changedEvent.Tag.Value, () => _eventHub.Publish(changedEvent)));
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

    internal readonly record struct TagGrantEntry(TagGrantRecord Record, GasGrantOrigin Origin);

    internal readonly record struct BatchTagSnapshot(
        GameplayTag CanonicalTag,
        int InitialCount,
        GrantSource SingleSource,
        bool HasMultipleSources);
}