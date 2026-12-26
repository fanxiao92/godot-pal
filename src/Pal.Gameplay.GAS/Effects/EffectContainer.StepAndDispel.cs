using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

public sealed partial class EffectContainer
{
    public GasResult Revoke(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            return GasResult.Failure(GasFailureReason.InvalidHandle, "GrantHandle must be valid.");
        }

        if (!_instancesByHandle.TryGetValue(handle, out var entry))
        {
            return _revokedHandles.Contains(handle)
                ? GasResult.Failure(GasFailureReason.AlreadyRevoked, $"GrantHandle {handle} was already revoked.")
                : GasResult.Failure(GasFailureReason.InvalidHandle, $"GrantHandle {handle} is not recognized by this EffectContainer.");
        }

        RemoveEntriesCore([entry], triggerSource: entry.Source);
        return GasResult.Success();
    }

    public EffectRevokeBySourceResult RevokeBySource(GrantSource source)
    {
        if (!source.IsValid)
        {
            return EffectRevokeBySourceResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (!_handlesBySource.TryGetValue(source, out var sourceHandles) || sourceHandles.Count == 0)
        {
            return EffectRevokeBySourceResult.Success(source, ReadOnlyCollection<ActiveEffectInstance>.Empty);
        }

        var entriesToRemove = new List<EffectInstanceEntry>(sourceHandles.Count);
        for (var i = 0; i < sourceHandles.Count; i++)
        {
            entriesToRemove.Add(_instancesByHandle[sourceHandles[i]]);
        }

        entriesToRemove.Sort(static (a, b) => a.Handle.CompareTo(b.Handle));
        var snapshots = new ActiveEffectInstance[entriesToRemove.Count];
        for (var i = 0; i < entriesToRemove.Count; i++)
        {
            snapshots[i] = entriesToRemove[i].ToSnapshot();
        }

        RemoveEntriesCore(entriesToRemove, triggerSource: source);
        return EffectRevokeBySourceResult.Success(source, snapshots);
    }

    public EffectDispelResult DispelEffects(GameplayTagQuery query, GrantSource? triggerSource = null)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (triggerSource.HasValue && !triggerSource.Value.IsValid)
        {
            return EffectDispelResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        var entriesToRemove = CollectMatchingActiveEntries(query);
        if (entriesToRemove is null || entriesToRemove.Count == 0)
        {
            return EffectDispelResult.Empty;
        }

        var snapshots = new ActiveEffectInstance[entriesToRemove.Count];
        for (var i = 0; i < entriesToRemove.Count; i++)
        {
            snapshots[i] = entriesToRemove[i].ToSnapshot();
        }

        RemoveEntriesCore(entriesToRemove, triggerSource);
        return EffectDispelResult.Success(snapshots);
    }

    public EffectStepResult AdvanceStep(int steps)
    {
        if (steps < 0)
        {
            return EffectStepResult.Failure(
                GasFailureReason.InvalidStepCount,
                $"Discrete logic step count must be non-negative (got {steps}).");
        }

        if (steps == 0)
        {
            return EffectStepResult.Empty;
        }

        var totalPeriodicExecutions = 0;
        List<ActiveEffectInstance>? allExpiredSnapshots = null;

        for (var step = 0; step < steps; step++)
        {
            AdvanceSingleStep(ref totalPeriodicExecutions, ref allExpiredSnapshots);
        }

        return EffectStepResult.Success(
            steps,
            totalPeriodicExecutions,
            allExpiredSnapshots is null
                ? ReadOnlyCollection<ActiveEffectInstance>.Empty
                : allExpiredSnapshots);
    }

    private void AdvanceSingleStep(
        ref int totalPeriodicExecutions,
        ref List<ActiveEffectInstance>? allExpiredSnapshots)
    {
        using (BeginCombinedBatch())
        {
            // Phase 1: Execute periodic triggers on currently effective instances in ascending GrantHandle order.
            List<EffectInstanceEntry>? periodicCandidates = null;
            if (_effectiveEffectCount > 0)
            {
                foreach (var entry in _instancesByHandle.Values)
                {
                    if (entry.IsEffective && entry.Definition.Periodic is not null)
                    {
                        periodicCandidates ??= [];
                        periodicCandidates.Add(entry);
                    }
                }
            }

            if (periodicCandidates is not null && periodicCandidates.Count > 0)
            {
                if (periodicCandidates.Count > 1)
                {
                    periodicCandidates.Sort(static (a, b) => a.Handle.CompareTo(b.Handle));
                }

                for (var i = 0; i < periodicCandidates.Count; i++)
                {
                    var candidate = periodicCandidates[i];
                    if (!_instancesByHandle.TryGetValue(candidate.Handle, out var current)
                        || !ReferenceEquals(current, candidate)
                        || !current.IsEffective
                        || current.Definition.Periodic is null)
                    {
                        continue;
                    }

                    var periodSteps = current.Definition.Periodic.PeriodSteps;
                    var previousElapsed = current.PeriodElapsedSteps;
                    var nextElapsed = previousElapsed + 1;
                    if (nextElapsed < periodSteps)
                    {
                        current.PeriodElapsedSteps = nextElapsed;
                        continue;
                    }

                    current.PeriodElapsedSteps = 0;
                    var committed = false;
                    try
                    {
                        var applyResult = _attributes.ApplyBaseValueChanges(
                            current.ResolvedPeriodicChanges,
                            current.Source);
                        if (applyResult.IsFailure)
                        {
                            throw new InvalidOperationException(
                                $"Internal periodic base-value application failed ({applyResult.FailureReason}): {applyResult.Message}");
                        }

                        committed = true;
                    }
                    finally
                    {
                        if (!committed)
                        {
                            current.PeriodElapsedSteps = previousElapsed;
                        }
                    }

                    totalPeriodicExecutions++;
                }
            }

            // Phase 2: Decrement RemainingSteps for all alive finite-duration instances (including suppressed),
            // remove instances reaching 0, unmount expired derived grants, and promote suppressed survivors.
            List<EffectInstanceEntry>? expiredEntries = null;
            if (_instancesByHandle.Count > 0)
            {
                foreach (var entry in _instancesByHandle.Values)
                {
                    if (entry.IsInfinite || !entry.RemainingSteps.HasValue)
                    {
                        continue;
                    }

                    if (entry.RemainingSteps.Value <= 1)
                    {
                        expiredEntries ??= [];
                        expiredEntries.Add(entry);
                    }
                    else
                    {
                        entry.RemainingSteps = entry.RemainingSteps.Value - 1;
                    }
                }
            }

            if (expiredEntries is not null && expiredEntries.Count > 0)
            {
                if (expiredEntries.Count > 1)
                {
                    expiredEntries.Sort(static (a, b) => a.Handle.CompareTo(b.Handle));
                }

                allExpiredSnapshots ??= new List<ActiveEffectInstance>(expiredEntries.Count);
                for (var i = 0; i < expiredEntries.Count; i++)
                {
                    allExpiredSnapshots.Add(expiredEntries[i].ToSnapshot());
                }

                RemoveEntriesCore(expiredEntries, triggerSource: null);
            }
        }
    }

    private List<EffectInstanceEntry>? CollectMatchingActiveEntries(GameplayTagQuery query)
    {
        if (_instancesByHandle.Count == 0)
        {
            return null;
        }

        List<EffectInstanceEntry>? matches = null;
        foreach (var entry in _instancesByHandle.Values)
        {
            if (query.MatchesTags(entry.Definition.EffectTags))
            {
                matches ??= [];
                matches.Add(entry);
            }
        }

        if (matches is not null && matches.Count > 1)
        {
            matches.Sort(static (a, b) => a.Handle.CompareTo(b.Handle));
        }

        return matches;
    }

    private void RemoveEntriesCore(
        List<EffectInstanceEntry> entriesToRemove,
        GrantSource? triggerSource)
    {
        if (entriesToRemove.Count == 0)
        {
            return;
        }

        var removingSet = new HashSet<GrantHandle>(entriesToRemove.Count);
        var affectedEffectIds = new List<string>();
        var affectedEffectIdSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < entriesToRemove.Count; i++)
        {
            var entry = entriesToRemove[i];
            removingSet.Add(entry.Handle);
            if (affectedEffectIdSet.Add(entry.Definition.EffectId))
            {
                affectedEffectIds.Add(entry.Definition.EffectId);
            }
        }

        var modifierHandlesToRemove = new List<GrantHandle>();
        var tagHandlesToRemove = new List<GrantHandle>();
        var promotedEntries = new List<EffectInstanceEntry>();
        var modifiersToAdd = new List<AttributeSet.DerivedModifierMount>();
        var promotedModifierCounts = new List<int>();

        for (var i = 0; i < entriesToRemove.Count; i++)
        {
            var entry = entriesToRemove[i];
            if (!entry.IsEffective)
            {
                continue;
            }

            for (var m = 0; m < entry.MountedModifierHandles.Length; m++)
            {
                modifierHandlesToRemove.Add(entry.MountedModifierHandles[m]);
            }

            for (var t = 0; t < entry.MountedTagHandles.Length; t++)
            {
                tagHandlesToRemove.Add(entry.MountedTagHandles[t]);
            }
        }

        for (var g = 0; g < affectedEffectIds.Count; g++)
        {
            var effectId = affectedEffectIds[g];
            if (!_entriesByEffectId.TryGetValue(effectId, out var group) || group.Count == 0)
            {
                continue;
            }

            var survivors = new List<EffectInstanceEntry>(group.Count);
            var survivorHandles = new List<GrantHandle>(group.Count);
            for (var i = 0; i < group.Count; i++)
            {
                var candidate = group[i];
                if (!removingSet.Contains(candidate.Handle))
                {
                    survivors.Add(candidate);
                    survivorHandles.Add(candidate.Handle);
                }
            }

            if (survivors.Count == 0)
            {
                continue;
            }

            var groupDefinition = survivors[0].Definition;
            var projection = EffectStackResolver.ResolveGroup(survivorHandles, groupDefinition.MaxStacks);

            for (var i = 0; i < survivors.Count; i++)
            {
                var survivor = survivors[i];
                if (!survivor.IsEffective && projection.IsEffective(survivor.Handle))
                {
                    promotedEntries.Add(survivor);
                    promotedModifierCounts.Add(survivor.ResolvedModifiers.Length);
                    for (var m = 0; m < survivor.ResolvedModifiers.Length; m++)
                    {
                        modifiersToAdd.Add(new AttributeSet.DerivedModifierMount(
                            survivor.ResolvedModifiers[m],
                            survivor.Source));
                    }
                }
            }
        }

        using (BeginCombinedBatch())
        {
            GrantHandle[] addedModifierHandles = [];
            if (modifierHandlesToRemove.Count > 0 || modifiersToAdd.Count > 0)
            {
                var deltaResult = _attributes.ApplyDerivedModifierDelta(
                    modifierHandlesToRemove.ToArray(),
                    modifiersToAdd.ToArray(),
                    triggerSource,
                    out addedModifierHandles);
                if (deltaResult.IsFailure)
                {
                    throw new InvalidOperationException(
                        $"Internal derived modifier synchronization failed ({deltaResult.FailureReason}): {deltaResult.Message}");
                }
            }

            for (var i = 0; i < tagHandlesToRemove.Count; i++)
            {
                _tags.RevokeDerived(tagHandlesToRemove[i]);
            }

            var addedOffset = 0;
            for (var i = 0; i < promotedEntries.Count; i++)
            {
                var promoted = promotedEntries[i];
                var modCount = promotedModifierCounts[i];
                GrantHandle[] promotedMods = modCount == 0 ? [] : new GrantHandle[modCount];
                if (modCount > 0)
                {
                    Array.Copy(addedModifierHandles, addedOffset, promotedMods, 0, modCount);
                    addedOffset += modCount;
                }

                promoted.IsEffective = true;
                promoted.MountedModifierHandles = promotedMods;
                promoted.MountedTagHandles = MountDerivedTags(promoted.Definition.GrantedTags, promoted.Source);
                _effectiveEffectCount++;
            }

            for (var i = 0; i < entriesToRemove.Count; i++)
            {
                var removed = entriesToRemove[i];
                if (removed.IsEffective)
                {
                    _effectiveEffectCount--;
                }

                removed.IsEffective = false;
                removed.MountedModifierHandles = [];
                removed.MountedTagHandles = [];
                RemoveEntryFromIndices(removed);
            }
        }
    }

    private static int RefreshFiniteGroupInstances(
        List<EffectInstanceEntry>? existingGroup,
        bool incomingIsInfinite,
        int? incomingDurationSteps)
    {
        if (existingGroup is null || existingGroup.Count == 0 || incomingIsInfinite || !incomingDurationSteps.HasValue)
        {
            return 0;
        }

        var refreshed = 0;
        var targetSteps = incomingDurationSteps.Value;
        for (var i = 0; i < existingGroup.Count; i++)
        {
            var entry = existingGroup[i];
            if (!entry.IsInfinite)
            {
                entry.RemainingSteps = targetSteps;
                refreshed++;
            }
        }

        return refreshed;
    }

    private void InsertEntry(EffectInstanceEntry entry)
    {
        _instancesByHandle.Add(entry.Handle, entry);

        if (!_entriesByEffectId.TryGetValue(entry.Definition.EffectId, out var group))
        {
            group = [];
            _entriesByEffectId.Add(entry.Definition.EffectId, group);
        }

        var insertAt = group.Count;
        while (insertAt > 0 && group[insertAt - 1].Handle > entry.Handle)
        {
            insertAt--;
        }

        group.Insert(insertAt, entry);

        if (!_handlesBySource.TryGetValue(entry.Source, out var sourceHandles))
        {
            sourceHandles = [];
            _handlesBySource.Add(entry.Source, sourceHandles);
        }

        sourceHandles.Add(entry.Handle);
    }

    private void RemoveEntryFromIndices(EffectInstanceEntry entry)
    {
        _instancesByHandle.Remove(entry.Handle);
        _revokedHandles.Add(entry.Handle);

        if (_entriesByEffectId.TryGetValue(entry.Definition.EffectId, out var group))
        {
            group.Remove(entry);
            if (group.Count == 0)
            {
                _entriesByEffectId.Remove(entry.Definition.EffectId);
            }
        }

        if (_handlesBySource.TryGetValue(entry.Source, out var sourceHandles))
        {
            sourceHandles.Remove(entry.Handle);
            if (sourceHandles.Count == 0)
            {
                _handlesBySource.Remove(entry.Source);
            }
        }
    }
}
