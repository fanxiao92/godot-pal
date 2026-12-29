namespace Pal.Gameplay.GAS;

public sealed partial class EffectContainer
{
    internal RestoreRollbackState CaptureRollbackState()
    {
        var entriesByEffectIdCopy = new Dictionary<string, List<EffectInstanceEntry>>(
            _entriesByEffectId.Count,
            StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _entriesByEffectId)
        {
            entriesByEffectIdCopy.Add(pair.Key, new List<EffectInstanceEntry>(pair.Value));
        }

        var handlesBySourceCopy = new Dictionary<GrantSource, List<GrantHandle>>(_handlesBySource.Count);
        foreach (var pair in _handlesBySource)
        {
            handlesBySourceCopy.Add(pair.Key, new List<GrantHandle>(pair.Value));
        }

        return new RestoreRollbackState(
            new Dictionary<GrantHandle, EffectInstanceEntry>(_instancesByHandle),
            entriesByEffectIdCopy,
            handlesBySourceCopy,
            new HashSet<GrantHandle>(_revokedHandles),
            _effectiveEffectCount);
    }

    internal void ApplyRollbackState(RestoreRollbackState rollback)
    {
        _instancesByHandle.Clear();
        foreach (var pair in rollback.InstancesByHandle)
        {
            _instancesByHandle.Add(pair.Key, pair.Value);
        }

        _entriesByEffectId.Clear();
        foreach (var pair in rollback.EntriesByEffectId)
        {
            _entriesByEffectId.Add(pair.Key, new List<EffectInstanceEntry>(pair.Value));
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

        _effectiveEffectCount = rollback.EffectiveEffectCount;
    }

    internal void RestoreInstances(ReadOnlySpan<EffectRestoreItem> items)
    {
        _instancesByHandle.Clear();
        _entriesByEffectId.Clear();
        _handlesBySource.Clear();
        _revokedHandles.Clear();
        _effectiveEffectCount = 0;

        if (items.Length == 0)
        {
            return;
        }

        var restoredEntries = new EffectInstanceEntry[items.Length];
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var handle = _handleGenerator.Next();
            var entry = new EffectInstanceEntry(
                handle,
                item.Source,
                item.Definition,
                item.IsInfinite,
                item.RemainingSteps,
                item.ResolvedModifiers,
                item.ResolvedPeriodicChanges)
            {
                PeriodElapsedSteps = item.PeriodElapsedSteps,
            };

            restoredEntries[i] = entry;
            InsertEntry(entry);
        }

        var effectiveHandles = new HashSet<GrantHandle>();
        foreach (var group in _entriesByEffectId.Values)
        {
            if (group.Count == 0)
            {
                continue;
            }

            var groupHandles = new GrantHandle[group.Count];
            for (var i = 0; i < group.Count; i++)
            {
                groupHandles[i] = group[i].Handle;
            }

            var projection = EffectStackResolver.ResolveGroup(groupHandles, group[0].Definition.MaxStacks);
            for (var i = 0; i < group.Count; i++)
            {
                var handle = group[i].Handle;
                if (projection.IsEffective(handle))
                {
                    effectiveHandles.Add(handle);
                }
            }
        }

        // Mount derived modifiers and tags strictly in original snapshot order so cross-effect
        // tie-breaking (such as same-priority Override modifiers) matches uninterrupted execution.
        for (var i = 0; i < restoredEntries.Length; i++)
        {
            var entry = restoredEntries[i];
            if (!effectiveHandles.Contains(entry.Handle))
            {
                continue;
            }

            var mountResult = TryMountDerivedModifiers(
                entry.ResolvedModifiers,
                entry.Source,
                postMountBaseValueChanges: default,
                out var mountedModifierHandles);
            if (mountResult.IsFailure)
            {
                throw new InvalidOperationException(
                    $"Internal derived modifier restore failed ({mountResult.FailureReason}): {mountResult.Message}");
            }

            entry.IsEffective = true;
            entry.MountedModifierHandles = mountedModifierHandles;
            entry.MountedTagHandles = MountDerivedTags(entry.Definition.GrantedTags, entry.Source);
            _effectiveEffectCount++;
        }
    }

    private readonly record struct PreparedEffectApplication(
        EffectDefinition Definition,
        bool IsInstant,
        bool IsInfinite,
        int? DurationSteps,
        ResolvedBaseValueChange[] ResolvedInstantChanges,
        AttributeModifier[] ResolvedModifiers,
        ResolvedBaseValueChange[] ResolvedPeriodicChanges);

    internal readonly record struct EffectRestoreItem(
        GrantSource Source,
        EffectDefinition Definition,
        bool IsInfinite,
        int? RemainingSteps,
        int PeriodElapsedSteps,
        AttributeModifier[] ResolvedModifiers,
        ResolvedBaseValueChange[] ResolvedPeriodicChanges);

    internal sealed record RestoreRollbackState(
        Dictionary<GrantHandle, EffectInstanceEntry> InstancesByHandle,
        Dictionary<string, List<EffectInstanceEntry>> EntriesByEffectId,
        Dictionary<GrantSource, List<GrantHandle>> HandlesBySource,
        HashSet<GrantHandle> RevokedHandles,
        int EffectiveEffectCount);

    internal sealed class EffectInstanceEntry
    {
        public EffectInstanceEntry(
            GrantHandle handle,
            GrantSource source,
            EffectDefinition definition,
            bool isInfinite,
            int? remainingSteps,
            AttributeModifier[] resolvedModifiers,
            ResolvedBaseValueChange[] resolvedPeriodicChanges)
        {
            Handle = handle;
            Source = source;
            Definition = definition;
            IsInfinite = isInfinite;
            RemainingSteps = remainingSteps;
            ResolvedModifiers = resolvedModifiers;
            ResolvedPeriodicChanges = resolvedPeriodicChanges;
        }

        public GrantHandle Handle { get; }

        public GrantSource Source { get; }

        public EffectDefinition Definition { get; }

        public bool IsInfinite { get; }

        public int? RemainingSteps { get; set; }

        public int PeriodElapsedSteps { get; set; }

        public bool IsEffective { get; set; }

        public AttributeModifier[] ResolvedModifiers { get; }

        public ResolvedBaseValueChange[] ResolvedPeriodicChanges { get; }

        public GrantHandle[] MountedModifierHandles { get; set; } = [];

        public GrantHandle[] MountedTagHandles { get; set; } = [];

        public ActiveEffectInstance ToSnapshot()
            => new(
                Handle,
                Source,
                Definition.EffectId,
                IsInfinite,
                RemainingSteps,
                PeriodElapsedSteps,
                Definition.Periodic?.PeriodSteps,
                IsEffective,
                ResolvedModifiers,
                ResolvedPeriodicChanges);
    }
}
