using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Standalone mutable gameplay effect runtime container following ADR-0024: stores each ongoing
/// grant as an independent <see cref="ActiveEffectInstance"/> and projects effective vs suppressed
/// stacks through <see cref="EffectStackResolver"/>, mounting only effective derived modifiers and
/// tags onto <see cref="AttributeSet"/> and <see cref="GameplayTagSet"/>.
/// </summary>
public sealed partial class EffectContainer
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
        => TryPrepareApply(effectId, options, out _, out var failureReason, out var failureMessage)
            ? GasResult.Success()
            : GasResult.Failure(failureReason, failureMessage);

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

        if (!TryPrepareApply(effectId, options, out var prepared, out var failureReason, out var failureMessage))
        {
            return EffectApplyResult.Failure(failureReason, failureMessage);
        }

        return prepared.IsInstant
            ? ApplyPreparedInstantEffect(prepared, source)
            : ApplyPreparedOngoingEffect(prepared, source);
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

    private bool TryPrepareApply(
        string effectId,
        EffectApplyOptions? options,
        out PreparedEffectApplication prepared,
        out GasFailureReason failureReason,
        out string? failureMessage)
    {
        prepared = default;

        if (string.IsNullOrWhiteSpace(effectId) || !Registry.TryGetEffect(effectId, out var definition))
        {
            failureReason = GasFailureReason.UnknownEffect;
            failureMessage = $"Effect '{effectId}' is not registered in this GasDefinitionRegistry.";
            return false;
        }

        var effectiveOptions = options ?? EffectApplyOptions.Empty;
        if (effectiveOptions.ParameterValidationError != GasFailureReason.None)
        {
            failureReason = effectiveOptions.ParameterValidationError;
            failureMessage = effectiveOptions.ParameterValidationMessage;
            return false;
        }

        if (definition.ApplicationQuery is not null && !definition.ApplicationQuery.Matches(_tags))
        {
            failureReason = GasFailureReason.ApplicationRequirementNotMet;
            failureMessage = $"Target tags do not satisfy ApplicationQuery for effect '{definition.EffectId}'.";
            return false;
        }

        if (TryFindBlockingImmunity(definition, out var blockingEntry))
        {
            failureReason = GasFailureReason.BlockedByImmunity;
            failureMessage = $"Effect '{definition.EffectId}' was blocked by active immunity from effect '{blockingEntry.Definition.EffectId}' ({blockingEntry.Handle}).";
            return false;
        }

        if (definition.DurationType == EffectDurationType.Instant)
        {
            if (effectiveOptions.DurationOverride.HasValue)
            {
                failureReason = GasFailureReason.InvalidDuration;
                failureMessage = $"Instant effect '{definition.EffectId}' cannot accept a duration override.";
                return false;
            }

            if (definition.DurationSteps.HasValue
                || definition.Modifiers.Count > 0
                || definition.GrantedTags.Count > 0
                || definition.ImmunityQuery is not null
                || definition.Periodic is not null
                || definition.MaxStacks.HasValue
                || definition.RefreshDuration)
            {
                failureReason = GasFailureReason.InvalidDefinition;
                failureMessage = $"Instant effect '{definition.EffectId}' declares ongoing-only configuration fields.";
                return false;
            }

            ResolvedBaseValueChange[] resolvedInstantChanges = [];
            if (definition.InstantChanges.Count > 0
                && !TryResolveBaseValueChanges(
                    definition.InstantChanges,
                    effectiveOptions,
                    out resolvedInstantChanges,
                    out failureReason,
                    out failureMessage))
            {
                return false;
            }

            prepared = new PreparedEffectApplication(
                definition,
                IsInstant: true,
                IsInfinite: false,
                DurationSteps: null,
                ResolvedInstantChanges: resolvedInstantChanges,
                ResolvedModifiers: [],
                ResolvedPeriodicChanges: []);
            failureReason = GasFailureReason.None;
            failureMessage = null;
            return true;
        }

        if (definition.InstantChanges.Count > 0)
        {
            failureReason = GasFailureReason.InvalidDefinition;
            failureMessage = $"Ongoing effect '{definition.EffectId}' cannot declare InstantChanges.";
            return false;
        }

        if (definition.MaxStacks.HasValue && definition.MaxStacks.Value <= 0)
        {
            failureReason = GasFailureReason.InvalidDefinition;
            failureMessage = $"Effect '{definition.EffectId}' declares invalid MaxStacks ({definition.MaxStacks.Value}).";
            return false;
        }

        if (definition.Periodic is not null
            && (definition.Periodic.PeriodSteps <= 0 || definition.Periodic.Changes.Count == 0))
        {
            failureReason = GasFailureReason.InvalidDefinition;
            failureMessage = $"Effect '{definition.EffectId}' declares invalid Periodic configuration.";
            return false;
        }

        if (!TryResolveDuration(
                definition,
                effectiveOptions.DurationOverride,
                out var isInfinite,
                out var resolvedDurationSteps,
                out failureReason,
                out failureMessage))
        {
            return false;
        }

        for (var i = 0; i < definition.GrantedTags.Count; i++)
        {
            if (!definition.GrantedTags[i].IsValid)
            {
                failureReason = GasFailureReason.InvalidDefinition;
                failureMessage = $"Effect '{definition.EffectId}' contains an invalid GrantedTag at index {i}.";
                return false;
            }
        }

        if (!TryResolveModifiers(
                definition.Modifiers,
                effectiveOptions,
                out var resolvedModifiers,
                out failureReason,
                out failureMessage))
        {
            return false;
        }

        ResolvedBaseValueChange[] resolvedPeriodicChanges = [];
        if (definition.Periodic is not null
            && !TryResolveBaseValueChanges(
                definition.Periodic.Changes,
                effectiveOptions,
                out resolvedPeriodicChanges,
                out failureReason,
                out failureMessage))
        {
            return false;
        }

        prepared = new PreparedEffectApplication(
            definition,
            IsInstant: false,
            IsInfinite: isInfinite,
            DurationSteps: resolvedDurationSteps,
            ResolvedInstantChanges: [],
            ResolvedModifiers: resolvedModifiers,
            ResolvedPeriodicChanges: resolvedPeriodicChanges);
        failureReason = GasFailureReason.None;
        failureMessage = null;
        return true;
    }

    private EffectApplyResult ApplyPreparedInstantEffect(
        in PreparedEffectApplication prepared,
        GrantSource source)
    {
        var definition = prepared.Definition;
        var resolvedChanges = prepared.ResolvedInstantChanges;

        if (definition.RemoveEffectsQuery is null && resolvedChanges.Length == 0)
        {
            return EffectApplyResult.InstantApplied(0);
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
                    RemoveEntriesCore(entriesToDispel, triggerSource: source);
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

    private EffectApplyResult ApplyPreparedOngoingEffect(
        in PreparedEffectApplication prepared,
        GrantSource source)
    {
        var definition = prepared.Definition;
        var isInfinite = prepared.IsInfinite;
        var resolvedDurationSteps = prepared.DurationSteps;
        var resolvedModifiers = prepared.ResolvedModifiers;
        var resolvedPeriodicChanges = prepared.ResolvedPeriodicChanges;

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
                    RemoveEntriesCore(entriesToDispel, triggerSource: source);
                }
            }

            _entriesByEffectId.TryGetValue(definition.EffectId, out var existingGroup);
            var existingCount = existingGroup?.Count ?? 0;

            // When RefreshDuration is enabled and the stack group is already at MaxStacks,
            // refresh existing finite instances without creating a new instance (when the incoming
            // override is Infinite, RefreshFiniteGroupInstances returns 0 -> RefreshedExisting(0)).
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
                ReadOnlySpan<ResolvedBaseValueChange> immediatePeriodic =
                    definition.Periodic is { ExecutePeriodicOnApplication: true }
                        ? resolvedPeriodicChanges
                        : default;

                var mountResult = TryMountDerivedModifiers(
                    resolvedModifiers,
                    source,
                    immediatePeriodic,
                    out mountedModifierHandles);
                if (mountResult.IsFailure)
                {
                    return EffectApplyResult.Failure(mountResult.FailureReason, mountResult.Message);
                }

                mountedTagHandles = MountDerivedTags(definition.GrantedTags, source);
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
            if (!TryResolveAttributeAndMagnitude(
                    spec.IsValid,
                    spec.AttributeId,
                    spec.Magnitude,
                    options,
                    "modifier",
                    i,
                    out var canonicalId,
                    out var magnitude,
                    out failureReason,
                    out failureMessage))
            {
                resolved = [];
                return false;
            }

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
            if (!TryResolveAttributeAndMagnitude(
                    spec.IsValid,
                    spec.AttributeId,
                    spec.Magnitude,
                    options,
                    "base-value change",
                    i,
                    out var canonicalId,
                    out var magnitude,
                    out failureReason,
                    out failureMessage))
            {
                resolved = [];
                return false;
            }

            buffer[i] = new ResolvedBaseValueChange(canonicalId, spec.Operation, magnitude);
        }

        resolved = buffer;
        failureReason = GasFailureReason.None;
        failureMessage = null;
        return true;
    }

    private bool TryResolveAttributeAndMagnitude(
        bool isValid,
        string attributeId,
        EffectMagnitude magnitudeSpec,
        EffectApplyOptions options,
        string specKindLabel,
        int index,
        out string canonicalId,
        out double magnitude,
        out GasFailureReason failureReason,
        out string? failureMessage)
    {
        if (!isValid)
        {
            canonicalId = string.Empty;
            magnitude = 0.0;
            failureReason = GasFailureReason.InvalidDefinition;
            failureMessage = $"Effect {specKindLabel} spec at index {index} is invalid.";
            return false;
        }

        if (!_attributes.Definition.TryGetIndex(attributeId, out var attrIndex))
        {
            canonicalId = string.Empty;
            magnitude = 0.0;
            failureReason = GasFailureReason.UnknownAttribute;
            failureMessage = $"Attribute '{attributeId}' is not declared in this AttributeSet.";
            return false;
        }

        if (!TryResolveMagnitude(magnitudeSpec, options, out magnitude, out failureReason, out failureMessage))
        {
            canonicalId = string.Empty;
            return false;
        }

        canonicalId = _attributes.Definition.GetDefinitionByIndex(attrIndex).AttributeId;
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

            value = GasValueGuards.NormalizeZero(supplied);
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

    private GasResult TryMountDerivedModifiers(
        AttributeModifier[] resolvedModifiers,
        GrantSource source,
        ReadOnlySpan<ResolvedBaseValueChange> postMountBaseValueChanges,
        out GrantHandle[] mountedModifierHandles)
    {
        if (resolvedModifiers.Length == 0 && postMountBaseValueChanges.IsEmpty)
        {
            mountedModifierHandles = [];
            return GasResult.Success();
        }

        var mounts = BuildDerivedModifierMounts(resolvedModifiers, source);
        return _attributes.ApplyDerivedModifierDelta(
            handlesToRemove: default,
            modifiersToAdd: mounts,
            triggerSource: source,
            out mountedModifierHandles,
            postMountBaseValueChanges: postMountBaseValueChanges);
    }

    private static AttributeSet.DerivedModifierMount[] BuildDerivedModifierMounts(
        AttributeModifier[] resolvedModifiers,
        GrantSource source)
    {
        if (resolvedModifiers.Length == 0)
        {
            return [];
        }

        var mounts = new AttributeSet.DerivedModifierMount[resolvedModifiers.Length];
        for (var i = 0; i < resolvedModifiers.Length; i++)
        {
            mounts[i] = new AttributeSet.DerivedModifierMount(resolvedModifiers[i], source);
        }

        return mounts;
    }

    private GrantHandle[] MountDerivedTags(
        IReadOnlyList<GameplayTag> grantedTags,
        GrantSource source)
    {
        if (grantedTags.Count == 0)
        {
            return [];
        }

        var handles = new GrantHandle[grantedTags.Count];
        for (var i = 0; i < grantedTags.Count; i++)
        {
            handles[i] = _tags.GrantDerived(grantedTags[i], source).Handle;
        }

        return handles;
    }

    private IDisposable BeginCombinedBatch()
        => GasBatchCoordinator.BeginCombinedBatch(_tags, _attributes, _sharedDispatchCoordinator);
}
