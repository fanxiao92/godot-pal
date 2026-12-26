using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Standalone mutable gameplay effect runtime container following ADR-0024: stores each ongoing
/// grant as an independent <see cref="ActiveEffectInstance"/> and projects effective vs suppressed
/// stacks through <see cref="EffectStackResolver"/>, mounting only effective derived modifiers and
/// tags onto <see cref="AttributeSet"/> and <see cref="GameplayTagSet"/>.
/// </summary>
public sealed class EffectContainer
{
    private readonly GameplayTagSet _tags;
    private readonly AttributeSet _attributes;
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly IGasDispatchCoordinator? _sharedDispatchCoordinator;

    private readonly Dictionary<GrantHandle, EffectInstanceEntry> _instancesByHandle = [];
    private readonly Dictionary<string, List<EffectInstanceEntry>> _entriesByEffectId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<GrantSource, List<GrantHandle>> _handlesBySource = [];
    private readonly HashSet<GrantHandle> _revokedHandles = [];
    private int _effectiveEffectCount;

    public EffectContainer(
        GameplayTagSet tags,
        AttributeSet attributes,
        GasDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(registry);

        _tags = tags;
        _attributes = attributes;
        Registry = registry;
        _handleGenerator = new GrantHandleGenerator();
        _sharedDispatchCoordinator = null;
    }

    internal EffectContainer(
        GameplayTagSet tags,
        AttributeSet attributes,
        GasDefinitionRegistry registry,
        GrantHandleGenerator handleGenerator,
        IGasDispatchCoordinator dispatchCoordinator)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(handleGenerator);
        ArgumentNullException.ThrowIfNull(dispatchCoordinator);

        _tags = tags;
        _attributes = attributes;
        Registry = registry;
        _handleGenerator = handleGenerator;
        _sharedDispatchCoordinator = dispatchCoordinator;
    }

    public GasDefinitionRegistry Registry { get; }

    public int ActiveEffectCount => _instancesByHandle.Count;

    public int EffectiveEffectCount => _effectiveEffectCount;

    internal GasResult CanApplyEffect(
        string effectId,
        EffectApplyOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(effectId) || !Registry.TryGetEffect(effectId, out var definition))
        {
            return GasResult.Failure(
                GasFailureReason.UnknownEffect,
                $"Effect '{effectId}' is not registered in this GasDefinitionRegistry.");
        }

        var effectiveOptions = options ?? EffectApplyOptions.Empty;
        if (effectiveOptions.ParameterValidationError != GasFailureReason.None)
        {
            return GasResult.Failure(
                effectiveOptions.ParameterValidationError,
                effectiveOptions.ParameterValidationMessage);
        }

        if (definition.ApplicationQuery is not null && !definition.ApplicationQuery.Matches(_tags))
        {
            return GasResult.Failure(
                GasFailureReason.ApplicationRequirementNotMet,
                $"Target tags do not satisfy ApplicationQuery for effect '{definition.EffectId}'.");
        }

        if (TryFindBlockingImmunity(definition, out var blockingEntry))
        {
            return GasResult.Failure(
                GasFailureReason.BlockedByImmunity,
                $"Effect '{definition.EffectId}' was blocked by active immunity from effect '{blockingEntry.Definition.EffectId}' ({blockingEntry.Handle}).");
        }

        if (definition.DurationType == EffectDurationType.Instant)
        {
            if (definition.InstantChanges.Count == 0 && definition.RemoveEffectsQuery is null)
            {
                return GasResult.Failure(
                    GasFailureReason.InvalidDefinition,
                    $"Instant effect '{definition.EffectId}' must declare at least one instant base-value change or RemoveEffectsQuery.");
            }

            if (definition.InstantChanges.Count > 0
                && !TryResolveBaseValueChanges(
                    definition.InstantChanges,
                    effectiveOptions,
                    out _,
                    out var instantFailureReason,
                    out var instantFailureMessage))
            {
                return GasResult.Failure(instantFailureReason, instantFailureMessage);
            }

            return GasResult.Success();
        }

        if (definition.InstantChanges.Count > 0)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Ongoing effect '{definition.EffectId}' cannot declare InstantChanges.");
        }

        if (definition.MaxStacks.HasValue && definition.MaxStacks.Value <= 0)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Effect '{definition.EffectId}' declares invalid MaxStacks ({definition.MaxStacks.Value}).");
        }

        if (definition.Periodic is not null
            && (definition.Periodic.PeriodSteps <= 0 || definition.Periodic.Changes.Count == 0))
        {
            return GasResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Effect '{definition.EffectId}' declares invalid Periodic configuration.");
        }

        if (!TryResolveDuration(
                definition,
                effectiveOptions.DurationOverride,
                out _,
                out _,
                out var durationFailureReason,
                out var durationFailureMessage))
        {
            return GasResult.Failure(durationFailureReason, durationFailureMessage);
        }

        for (var i = 0; i < definition.GrantedTags.Count; i++)
        {
            if (!definition.GrantedTags[i].IsValid)
            {
                return GasResult.Failure(
                    GasFailureReason.InvalidDefinition,
                    $"Effect '{definition.EffectId}' contains an invalid GrantedTag at index {i}.");
            }
        }

        if (!TryResolveModifiers(
                definition.Modifiers,
                effectiveOptions,
                out _,
                out var modFailureReason,
                out var modFailureMessage))
        {
            return GasResult.Failure(modFailureReason, modFailureMessage);
        }

        if (definition.Periodic is not null
            && !TryResolveBaseValueChanges(
                definition.Periodic.Changes,
                effectiveOptions,
                out _,
                out var periodicFailureReason,
                out var periodicFailureMessage))
        {
            return GasResult.Failure(periodicFailureReason, periodicFailureMessage);
        }

        return GasResult.Success();
    }

    public EffectApplyResult ApplyEffect(
        string effectId,
        GrantSource source,
        EffectApplyOptions? options = null)
    {
        if (!source.IsValid)
        {
            return EffectApplyResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (string.IsNullOrWhiteSpace(effectId) || !Registry.TryGetEffect(effectId, out var definition))
        {
            return EffectApplyResult.Failure(
                GasFailureReason.UnknownEffect,
                $"Effect '{effectId}' is not registered in this GasDefinitionRegistry.");
        }

        var effectiveOptions = options ?? EffectApplyOptions.Empty;
        if (effectiveOptions.ParameterValidationError != GasFailureReason.None)
        {
            return EffectApplyResult.Failure(
                effectiveOptions.ParameterValidationError,
                effectiveOptions.ParameterValidationMessage);
        }

        if (definition.ApplicationQuery is not null && !definition.ApplicationQuery.Matches(_tags))
        {
            return EffectApplyResult.Failure(
                GasFailureReason.ApplicationRequirementNotMet,
                $"Target tags do not satisfy ApplicationQuery for effect '{definition.EffectId}'.");
        }

        if (TryFindBlockingImmunity(definition, out var blockingEntry))
        {
            return EffectApplyResult.Failure(
                GasFailureReason.BlockedByImmunity,
                $"Effect '{definition.EffectId}' was blocked by active immunity from effect '{blockingEntry.Definition.EffectId}' ({blockingEntry.Handle}).");
        }

        if (definition.DurationType == EffectDurationType.Instant)
        {
            return ApplyInstantEffect(definition, source, effectiveOptions);
        }

        return ApplyOngoingEffect(definition, source, effectiveOptions);
    }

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

        RemoveEntriesCore([entry], triggerSource: entry.Source, recordRevokedHistory: true);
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

        RemoveEntriesCore(entriesToRemove, triggerSource: source, recordRevokedHistory: true);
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

        RemoveEntriesCore(entriesToRemove, triggerSource, recordRevokedHistory: true);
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

    public bool TryGetEffect(GrantHandle handle, [NotNullWhen(true)] out ActiveEffectInstance? instance)
    {
        if (handle.IsValid && _instancesByHandle.TryGetValue(handle, out var entry))
        {
            instance = entry.ToSnapshot();
            return true;
        }

        instance = null;
        return false;
    }

    public IReadOnlyList<ActiveEffectInstance> GetActiveEffects()
    {
        if (_instancesByHandle.Count == 0)
        {
            return ReadOnlyCollection<ActiveEffectInstance>.Empty;
        }

        var list = new ActiveEffectInstance[_instancesByHandle.Count];
        var index = 0;
        foreach (var entry in _instancesByHandle.Values)
        {
            list[index++] = entry.ToSnapshot();
        }

        Array.Sort(list, static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(list);
    }

    public IReadOnlyList<ActiveEffectInstance> GetEffectiveEffects()
    {
        if (_effectiveEffectCount == 0)
        {
            return ReadOnlyCollection<ActiveEffectInstance>.Empty;
        }

        var list = new ActiveEffectInstance[_effectiveEffectCount];
        var index = 0;
        foreach (var entry in _instancesByHandle.Values)
        {
            if (entry.IsEffective)
            {
                list[index++] = entry.ToSnapshot();
            }
        }

        Array.Sort(list, static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(list);
    }

    public IReadOnlyList<ActiveEffectInstance> GetEffectsBySource(GrantSource source)
    {
        if (!source.IsValid || !_handlesBySource.TryGetValue(source, out var handles) || handles.Count == 0)
        {
            return ReadOnlyCollection<ActiveEffectInstance>.Empty;
        }

        var list = new ActiveEffectInstance[handles.Count];
        for (var i = 0; i < handles.Count; i++)
        {
            list[i] = _instancesByHandle[handles[i]].ToSnapshot();
        }

        Array.Sort(list, static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(list);
    }

    public IReadOnlyList<ActiveEffectInstance> GetEffectsByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || _instancesByHandle.Count == 0)
        {
            return ReadOnlyCollection<ActiveEffectInstance>.Empty;
        }

        List<ActiveEffectInstance>? matches = null;
        foreach (var entry in _instancesByHandle.Values)
        {
            if (string.Equals(entry.Source.Category, category, StringComparison.Ordinal))
            {
                matches ??= [];
                matches.Add(entry.ToSnapshot());
            }
        }

        if (matches is null || matches.Count == 0)
        {
            return ReadOnlyCollection<ActiveEffectInstance>.Empty;
        }

        matches.Sort(static (a, b) => a.Handle.CompareTo(b.Handle));
        return Array.AsReadOnly(matches.ToArray());
    }

    public IReadOnlyList<ActiveEffectInstance> GetEffectsByDefinition(string effectId)
    {
        if (string.IsNullOrWhiteSpace(effectId)
            || !_entriesByEffectId.TryGetValue(effectId, out var group)
            || group.Count == 0)
        {
            return ReadOnlyCollection<ActiveEffectInstance>.Empty;
        }

        var list = new ActiveEffectInstance[group.Count];
        for (var i = 0; i < group.Count; i++)
        {
            list[i] = group[i].ToSnapshot();
        }

        return Array.AsReadOnly(list);
    }

    public bool HasActiveEffect(string effectId)
        => !string.IsNullOrWhiteSpace(effectId)
            && _entriesByEffectId.TryGetValue(effectId, out var group)
            && group.Count > 0;

    public bool HasEffectiveEffect(string effectId)
    {
        if (string.IsNullOrWhiteSpace(effectId) || !_entriesByEffectId.TryGetValue(effectId, out var group))
        {
            return false;
        }

        for (var i = 0; i < group.Count; i++)
        {
            if (group[i].IsEffective)
            {
                return true;
            }
        }

        return false;
    }

    private bool TryFindBlockingImmunity(
        EffectDefinition incomingDefinition,
        [NotNullWhen(true)] out EffectInstanceEntry? blockingEntry)
    {
        blockingEntry = null;
        if (_effectiveEffectCount == 0)
        {
            return false;
        }

        foreach (var entry in _instancesByHandle.Values)
        {
            if (!entry.IsEffective || entry.Definition.ImmunityQuery is null)
            {
                continue;
            }

            if (entry.Definition.ImmunityQuery.MatchesTags(incomingDefinition.EffectTags)
                && (blockingEntry is null || entry.Handle < blockingEntry.Handle))
            {
                blockingEntry = entry;
            }
        }

        return blockingEntry is not null;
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

                RemoveEntriesCore(expiredEntries, triggerSource: null, recordRevokedHistory: true);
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

    private EffectApplyResult ApplyInstantEffect(
        EffectDefinition definition,
        GrantSource source,
        EffectApplyOptions options)
    {
        if (options.DurationOverride.HasValue)
        {
            return EffectApplyResult.Failure(
                GasFailureReason.InvalidDuration,
                $"Instant effect '{definition.EffectId}' cannot accept a duration override.");
        }

        if (definition.DurationSteps.HasValue
            || definition.Modifiers.Count > 0
            || definition.GrantedTags.Count > 0
            || definition.ImmunityQuery is not null
            || definition.Periodic is not null
            || definition.MaxStacks.HasValue
            || definition.RefreshDuration)
        {
            return EffectApplyResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Instant effect '{definition.EffectId}' declares ongoing-only configuration fields.");
        }

        if (definition.InstantChanges.Count == 0 && definition.RemoveEffectsQuery is null)
        {
            return EffectApplyResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Instant effect '{definition.EffectId}' must declare at least one instant base-value change or RemoveEffectsQuery.");
        }

        ResolvedBaseValueChange[] resolvedChanges = [];
        if (definition.InstantChanges.Count > 0
            && !TryResolveBaseValueChanges(
                definition.InstantChanges,
                options,
                out resolvedChanges,
                out var failureReason,
                out var failureMessage))
        {
            return EffectApplyResult.Failure(failureReason, failureMessage);
        }

        var dispelledCount = 0;
        using (BeginCombinedBatch())
        {
            if (definition.RemoveEffectsQuery is not null)
            {
                var entriesToDispel = CollectMatchingActiveEntries(definition.RemoveEffectsQuery);
                if (entriesToDispel is not null && entriesToDispel.Count > 0)
                {
                    dispelledCount = entriesToDispel.Count;
                    RemoveEntriesCore(entriesToDispel, triggerSource: source, recordRevokedHistory: true);
                }
            }

            if (resolvedChanges.Length > 0)
            {
                var applyResult = _attributes.ApplyBaseValueChanges(resolvedChanges, source);
                if (applyResult.IsFailure)
                {
                    return EffectApplyResult.Failure(applyResult.FailureReason, applyResult.Message);
                }
            }
        }

        return EffectApplyResult.InstantApplied(dispelledCount);
    }

    private EffectApplyResult ApplyOngoingEffect(
        EffectDefinition definition,
        GrantSource source,
        EffectApplyOptions options)
    {
        if (definition.InstantChanges.Count > 0)
        {
            return EffectApplyResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Ongoing effect '{definition.EffectId}' cannot declare InstantChanges.");
        }

        if (definition.MaxStacks.HasValue && definition.MaxStacks.Value <= 0)
        {
            return EffectApplyResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Effect '{definition.EffectId}' declares invalid MaxStacks ({definition.MaxStacks.Value}).");
        }

        if (definition.Periodic is not null
            && (definition.Periodic.PeriodSteps <= 0 || definition.Periodic.Changes.Count == 0))
        {
            return EffectApplyResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Effect '{definition.EffectId}' declares invalid Periodic configuration.");
        }

        if (!TryResolveDuration(
                definition,
                options.DurationOverride,
                out var isInfinite,
                out var resolvedDurationSteps,
                out var durationFailureReason,
                out var durationFailureMessage))
        {
            return EffectApplyResult.Failure(durationFailureReason, durationFailureMessage);
        }

        for (var i = 0; i < definition.GrantedTags.Count; i++)
        {
            if (!definition.GrantedTags[i].IsValid)
            {
                return EffectApplyResult.Failure(
                    GasFailureReason.InvalidDefinition,
                    $"Effect '{definition.EffectId}' contains an invalid GrantedTag at index {i}.");
            }
        }

        if (!TryResolveModifiers(
                definition.Modifiers,
                options,
                out var resolvedModifiers,
                out var modFailureReason,
                out var modFailureMessage))
        {
            return EffectApplyResult.Failure(modFailureReason, modFailureMessage);
        }

        ResolvedBaseValueChange[] resolvedPeriodicChanges = [];
        if (definition.Periodic is not null
            && !TryResolveBaseValueChanges(
                definition.Periodic.Changes,
                options,
                out resolvedPeriodicChanges,
                out var periodicFailureReason,
                out var periodicFailureMessage))
        {
            return EffectApplyResult.Failure(periodicFailureReason, periodicFailureMessage);
        }

        var dispelledCount = 0;
        var refreshedCount = 0;
        GrantHandle newHandle;
        bool willBeEffective;

        using (BeginCombinedBatch())
        {
            if (definition.RemoveEffectsQuery is not null)
            {
                var entriesToDispel = CollectMatchingActiveEntries(definition.RemoveEffectsQuery);
                if (entriesToDispel is not null && entriesToDispel.Count > 0)
                {
                    dispelledCount = entriesToDispel.Count;
                    RemoveEntriesCore(entriesToDispel, triggerSource: source, recordRevokedHistory: true);
                }
            }

            _entriesByEffectId.TryGetValue(definition.EffectId, out var existingGroup);
            var existingCount = existingGroup?.Count ?? 0;

            if (definition.RefreshDuration
                && definition.MaxStacks.HasValue
                && existingCount >= definition.MaxStacks.Value)
            {
                var refreshedOnlyCount = RefreshFiniteGroupInstances(existingGroup, isInfinite, resolvedDurationSteps);
                return EffectApplyResult.RefreshedExisting(refreshedOnlyCount, dispelledCount);
            }

            newHandle = _handleGenerator.Next();
            var candidateHandles = new GrantHandle[existingCount + 1];
            for (var i = 0; i < existingCount; i++)
            {
                candidateHandles[i] = existingGroup![i].Handle;
            }

            candidateHandles[existingCount] = newHandle;
            var projection = EffectStackResolver.ResolveGroup(candidateHandles, definition.MaxStacks);
            willBeEffective = projection.IsEffective(newHandle);

            GrantHandle[] mountedModifierHandles = [];
            GrantHandle[] mountedTagHandles = [];

            if (willBeEffective)
            {
                var mounts = resolvedModifiers.Length == 0
                    ? []
                    : new AttributeSet.DerivedModifierMount[resolvedModifiers.Length];
                for (var i = 0; i < resolvedModifiers.Length; i++)
                {
                    mounts[i] = new AttributeSet.DerivedModifierMount(resolvedModifiers[i], source);
                }

                ReadOnlySpan<ResolvedBaseValueChange> immediatePeriodic =
                    definition.Periodic is { ExecutePeriodicOnApplication: true }
                        ? resolvedPeriodicChanges
                        : default;

                if (mounts.Length > 0 || !immediatePeriodic.IsEmpty)
                {
                    var deltaResult = _attributes.ApplyDerivedModifierDelta(
                        handlesToRemove: default,
                        modifiersToAdd: mounts,
                        triggerSource: source,
                        out mountedModifierHandles,
                        postMountBaseValueChanges: immediatePeriodic);
                    if (deltaResult.IsFailure)
                    {
                        return EffectApplyResult.Failure(deltaResult.FailureReason, deltaResult.Message);
                    }
                }

                if (definition.GrantedTags.Count > 0)
                {
                    mountedTagHandles = new GrantHandle[definition.GrantedTags.Count];
                    for (var i = 0; i < definition.GrantedTags.Count; i++)
                    {
                        var tagGrant = _tags.GrantDerived(definition.GrantedTags[i], source);
                        mountedTagHandles[i] = tagGrant.Handle;
                    }
                }
            }

            if (definition.RefreshDuration)
            {
                refreshedCount = RefreshFiniteGroupInstances(existingGroup, isInfinite, resolvedDurationSteps);
            }

            var entry = new EffectInstanceEntry(
                newHandle,
                source,
                definition,
                isInfinite,
                resolvedDurationSteps,
                resolvedModifiers,
                resolvedPeriodicChanges)
            {
                IsEffective = willBeEffective,
                MountedModifierHandles = mountedModifierHandles,
                MountedTagHandles = mountedTagHandles,
            };

            InsertEntry(entry);
            if (willBeEffective)
            {
                _effectiveEffectCount++;
            }
        }

        return EffectApplyResult.InstanceApplied(newHandle, willBeEffective, refreshedCount, dispelledCount);
    }

    private void RemoveEntriesCore(
        List<EffectInstanceEntry> entriesToRemove,
        GrantSource? triggerSource,
        bool recordRevokedHistory)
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

                GrantHandle[] promotedTags = promoted.Definition.GrantedTags.Count == 0
                    ? []
                    : new GrantHandle[promoted.Definition.GrantedTags.Count];
                for (var t = 0; t < promoted.Definition.GrantedTags.Count; t++)
                {
                    promotedTags[t] = _tags.GrantDerived(promoted.Definition.GrantedTags[t], promoted.Source).Handle;
                }

                promoted.IsEffective = true;
                promoted.MountedModifierHandles = promotedMods;
                promoted.MountedTagHandles = promotedTags;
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
                RemoveEntryFromIndices(removed, recordRevokedHistory);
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

    private static bool TryResolveDuration(
        EffectDefinition definition,
        EffectDurationOverride? durationOverride,
        out bool isInfinite,
        out int? durationSteps,
        out GasFailureReason failureReason,
        out string? failureMessage)
    {
        if (durationOverride.HasValue)
        {
            var value = durationOverride.Value;
            if (!value.IsValid)
            {
                isInfinite = false;
                durationSteps = null;
                failureReason = GasFailureReason.InvalidDuration;
                failureMessage = "EffectDurationOverride must be Infinite or specify a positive step count.";
                return false;
            }

            if (value.Kind == EffectDurationOverrideKind.Infinite)
            {
                isInfinite = true;
                durationSteps = null;
            }
            else
            {
                isInfinite = false;
                durationSteps = value.DurationSteps!.Value;
            }

            failureReason = GasFailureReason.None;
            failureMessage = null;
            return true;
        }

        if (definition.DurationType == EffectDurationType.Infinite)
        {
            if (definition.DurationSteps.HasValue)
            {
                isInfinite = false;
                durationSteps = null;
                failureReason = GasFailureReason.InvalidDefinition;
                failureMessage = $"Infinite effect '{definition.EffectId}' cannot specify DurationSteps.";
                return false;
            }

            isInfinite = true;
            durationSteps = null;
            failureReason = GasFailureReason.None;
            failureMessage = null;
            return true;
        }

        if (!definition.DurationSteps.HasValue || definition.DurationSteps.Value <= 0)
        {
            isInfinite = false;
            durationSteps = null;
            failureReason = GasFailureReason.InvalidDuration;
            failureMessage = $"Duration effect '{definition.EffectId}' must specify positive DurationSteps.";
            return false;
        }

        isInfinite = false;
        durationSteps = definition.DurationSteps.Value;
        failureReason = GasFailureReason.None;
        failureMessage = null;
        return true;
    }

    private bool TryResolveModifiers(
        IReadOnlyList<EffectModifierSpec> specs,
        EffectApplyOptions options,
        out AttributeModifier[] resolved,
        out GasFailureReason failureReason,
        out string? failureMessage)
    {
        if (specs.Count == 0)
        {
            resolved = [];
            failureReason = GasFailureReason.None;
            failureMessage = null;
            return true;
        }

        var buffer = new AttributeModifier[specs.Count];
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (!spec.IsValid)
            {
                resolved = [];
                failureReason = GasFailureReason.InvalidDefinition;
                failureMessage = $"Effect modifier spec at index {i} is invalid.";
                return false;
            }

            if (!_attributes.Definition.TryGetIndex(spec.AttributeId, out var attrIndex))
            {
                resolved = [];
                failureReason = GasFailureReason.UnknownAttribute;
                failureMessage = $"Attribute '{spec.AttributeId}' is not declared in this AttributeSet.";
                return false;
            }

            if (!TryResolveMagnitude(spec.Magnitude, options, out var magnitude, out failureReason, out failureMessage))
            {
                resolved = [];
                return false;
            }

            var canonicalId = _attributes.Definition.GetDefinitionByIndex(attrIndex).AttributeId;
            buffer[i] = new AttributeModifier(canonicalId, spec.Operation, magnitude, spec.Priority);
        }

        resolved = buffer;
        failureReason = GasFailureReason.None;
        failureMessage = null;
        return true;
    }

    private bool TryResolveBaseValueChanges(
        IReadOnlyList<EffectBaseValueChange> specs,
        EffectApplyOptions options,
        out ResolvedBaseValueChange[] resolved,
        out GasFailureReason failureReason,
        out string? failureMessage)
    {
        if (specs.Count == 0)
        {
            resolved = [];
            failureReason = GasFailureReason.None;
            failureMessage = null;
            return true;
        }

        var buffer = new ResolvedBaseValueChange[specs.Count];
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (!spec.IsValid)
            {
                resolved = [];
                failureReason = GasFailureReason.InvalidDefinition;
                failureMessage = $"Effect base-value change spec at index {i} is invalid.";
                return false;
            }

            if (!_attributes.Definition.TryGetIndex(spec.AttributeId, out var attrIndex))
            {
                resolved = [];
                failureReason = GasFailureReason.UnknownAttribute;
                failureMessage = $"Attribute '{spec.AttributeId}' is not declared in this AttributeSet.";
                return false;
            }

            if (!TryResolveMagnitude(spec.Magnitude, options, out var magnitude, out failureReason, out failureMessage))
            {
                resolved = [];
                return false;
            }

            var canonicalId = _attributes.Definition.GetDefinitionByIndex(attrIndex).AttributeId;
            buffer[i] = new ResolvedBaseValueChange(canonicalId, spec.Operation, magnitude);
        }

        resolved = buffer;
        failureReason = GasFailureReason.None;
        failureMessage = null;
        return true;
    }

    private static bool TryResolveMagnitude(
        EffectMagnitude spec,
        EffectApplyOptions options,
        out double value,
        out GasFailureReason failureReason,
        out string? failureMessage)
    {
        if (!spec.IsValid)
        {
            value = 0.0;
            failureReason = GasFailureReason.InvalidDefinition;
            failureMessage = "EffectMagnitude specification is invalid.";
            return false;
        }

        if (spec.Kind == EffectMagnitudeKind.Constant)
        {
            value = spec.ConstantValue;
            failureReason = GasFailureReason.None;
            failureMessage = null;
            return true;
        }

        if (options.TryGetParameter(spec.ParameterKey, out var supplied))
        {
            if (!double.IsFinite(supplied))
            {
                value = 0.0;
                failureReason = GasFailureReason.InvalidValue;
                failureMessage = $"Effect parameter '{spec.ParameterKey}' must be a finite double.";
                return false;
            }

            value = AttributeDefinition.NormalizeZero(supplied);
            failureReason = GasFailureReason.None;
            failureMessage = null;
            return true;
        }

        if (spec.DefaultValue.HasValue)
        {
            value = spec.DefaultValue.Value;
            failureReason = GasFailureReason.None;
            failureMessage = null;
            return true;
        }

        value = 0.0;
        failureReason = GasFailureReason.MissingParameter;
        failureMessage = $"Required effect parameter '{spec.ParameterKey}' was not supplied.";
        return false;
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

    private void RemoveEntryFromIndices(EffectInstanceEntry entry, bool recordRevokedHistory)
    {
        _instancesByHandle.Remove(entry.Handle);
        if (recordRevokedHistory)
        {
            _revokedHandles.Add(entry.Handle);
        }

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

    private IDisposable BeginCombinedBatch()
    {
        if (_sharedDispatchCoordinator is not null)
        {
            _tags.EnterExternalBatch();
            _attributes.EnterExternalBatch();
            return new GasBatchScope(ExitCombinedExternalBatch);
        }

        var tagBatch = _tags.BeginBatch();
        var attributeBatch = _attributes.BeginBatch();
        return new GasBatchScope(() =>
        {
            attributeBatch.Dispose();
            tagBatch.Dispose();
        });
    }

    private void ExitCombinedExternalBatch()
    {
        var items = new List<GasDispatchItem>();
        _tags.ExitExternalBatch(items);
        _attributes.ExitExternalBatch(items);
        if (items.Count > 0)
        {
            _sharedDispatchCoordinator!.EnqueueAndDrain(items);
        }
    }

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

            InsertEntry(entry);
        }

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
                var entry = group[i];
                if (!projection.IsEffective(entry.Handle))
                {
                    continue;
                }

                GrantHandle[] mountedModifierHandles = [];
                if (entry.ResolvedModifiers.Length > 0)
                {
                    var mounts = new AttributeSet.DerivedModifierMount[entry.ResolvedModifiers.Length];
                    for (var m = 0; m < entry.ResolvedModifiers.Length; m++)
                    {
                        mounts[m] = new AttributeSet.DerivedModifierMount(entry.ResolvedModifiers[m], entry.Source);
                    }

                    var deltaResult = _attributes.ApplyDerivedModifierDelta(
                        handlesToRemove: default,
                        modifiersToAdd: mounts,
                        triggerSource: entry.Source,
                        out mountedModifierHandles);
                    if (deltaResult.IsFailure)
                    {
                        throw new InvalidOperationException(
                            $"Internal derived modifier restore failed ({deltaResult.FailureReason}): {deltaResult.Message}");
                    }
                }

                GrantHandle[] mountedTagHandles = entry.Definition.GrantedTags.Count == 0
                    ? []
                    : new GrantHandle[entry.Definition.GrantedTags.Count];
                for (var t = 0; t < entry.Definition.GrantedTags.Count; t++)
                {
                    mountedTagHandles[t] = _tags.GrantDerived(entry.Definition.GrantedTags[t], entry.Source).Handle;
                }

                entry.IsEffective = true;
                entry.MountedModifierHandles = mountedModifierHandles;
                entry.MountedTagHandles = mountedTagHandles;
                _effectiveEffectCount++;
            }
        }
    }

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
