using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Standalone mutable gameplay ability container supporting multi-source ability granting with
/// deduplicated exposure by canonical <c>AbilityId</c>, provenance queries, deterministic handle
/// and source revocation, and synchronous activation across an atomic commit boundary.
/// </summary>
public sealed class AbilityContainer
{
    private readonly GameplayTagSet _tags;
    private readonly AttributeSet _attributes;
    private readonly EffectContainer _effects;
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly IGasDispatchCoordinator? _sharedDispatchCoordinator;
    private readonly AbilitySystem? _caster;

    private readonly Dictionary<GrantHandle, AbilityGrantRecord> _grantsByHandle = [];
    private readonly Dictionary<string, List<GrantHandle>> _handlesByAbilityId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<GrantSource, List<GrantHandle>> _handlesBySource = [];
    private readonly HashSet<GrantHandle> _revokedHandles = [];

    public AbilityContainer(
        GameplayTagSet tags,
        AttributeSet attributes,
        EffectContainer effects,
        GasDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(registry);

        _tags = tags;
        _attributes = attributes;
        _effects = effects;
        Registry = registry;
        _handleGenerator = new GrantHandleGenerator();
        _sharedDispatchCoordinator = null;
        _caster = null;
    }

    internal AbilityContainer(
        GameplayTagSet tags,
        AttributeSet attributes,
        EffectContainer effects,
        GasDefinitionRegistry registry,
        GrantHandleGenerator handleGenerator,
        IGasDispatchCoordinator dispatchCoordinator,
        AbilitySystem? caster)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(handleGenerator);
        ArgumentNullException.ThrowIfNull(dispatchCoordinator);

        _tags = tags;
        _attributes = attributes;
        _effects = effects;
        Registry = registry;
        _handleGenerator = handleGenerator;
        _sharedDispatchCoordinator = dispatchCoordinator;
        _caster = caster;
    }

    public GasDefinitionRegistry Registry { get; }

    public int ActiveGrantCount => _grantsByHandle.Count;

    public int GrantedAbilityCount => _handlesByAbilityId.Count;

    public GrantResult GrantAbility(string abilityId, GrantSource source)
    {
        if (!source.IsValid)
        {
            return GrantResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (string.IsNullOrWhiteSpace(abilityId) || !Registry.TryGetAbility(abilityId, out var definition))
        {
            return GrantResult.Failure(
                GasFailureReason.UnknownAbility,
                $"Ability '{abilityId}' is not registered in this GasDefinitionRegistry.");
        }

        var handle = _handleGenerator.Next();
        var record = new AbilityGrantRecord(handle, definition.AbilityId, source);
        InsertRecord(record);
        return GrantResult.Success(handle);
    }

    public GasResult Revoke(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            return GasResult.Failure(GasFailureReason.InvalidHandle, "GrantHandle must be valid.");
        }

        if (!_grantsByHandle.TryGetValue(handle, out var record))
        {
            return _revokedHandles.Contains(handle)
                ? GasResult.Failure(GasFailureReason.AlreadyRevoked, $"GrantHandle {handle} was already revoked.")
                : GasResult.Failure(GasFailureReason.InvalidHandle, $"GrantHandle {handle} is not recognized by this AbilityContainer.");
        }

        RemoveRecord(record);
        return GasResult.Success();
    }

    public AbilityRevokeBySourceResult RevokeBySource(GrantSource source)
    {
        if (!source.IsValid)
        {
            return AbilityRevokeBySourceResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (!_handlesBySource.TryGetValue(source, out var sourceHandles) || sourceHandles.Count == 0)
        {
            return AbilityRevokeBySourceResult.Success(source, ReadOnlyCollection<AbilityGrantRecord>.Empty);
        }

        var revoked = new AbilityGrantRecord[sourceHandles.Count];
        for (var i = 0; i < sourceHandles.Count; i++)
        {
            revoked[i] = _grantsByHandle[sourceHandles[i]];
        }

        Array.Sort(revoked, static (left, right) => left.Handle.CompareTo(right.Handle));
        for (var i = 0; i < revoked.Length; i++)
        {
            RemoveRecord(revoked[i]);
        }

        return AbilityRevokeBySourceResult.Success(source, revoked);
    }

    public GasResult CanActivateAbility(string abilityId, AbilityActivationContext? context = null)
    {
        var effectiveContext = context ?? AbilityActivationContext.Empty;
        var effectOptions = CreateEffectApplyOptions(effectiveContext);
        return EvaluateActivationEligibility(
            abilityId,
            effectOptions,
            out _,
            out _,
            out _);
    }

    public AbilityActivationResult ActivateAbility(string abilityId, AbilityActivationContext? context = null)
    {
        var effectiveContext = context ?? AbilityActivationContext.Empty;
        var effectOptions = CreateEffectApplyOptions(effectiveContext);

        var check = EvaluateActivationEligibility(
            abilityId,
            effectOptions,
            out var definition,
            out var costChanges,
            out var cooldownEffect);
        if (check.IsFailure)
        {
            return AbilityActivationResult.Failure(
                definition?.AbilityId ?? abilityId,
                check.FailureReason,
                check.Message);
        }

        var executionSource = effectiveContext.ActivationSource
            ?? new GrantSource(definition!.AbilityId, "Ability");

        EffectApplyResult? cooldownResult = null;

        // Atomic Commit Boundary: deduct declarative Costs via Instant BaseValue path
        // and apply optional Duration CooldownEffect inside one combined batch scope.
        using (BeginCombinedBatch())
        {
            if (costChanges.Length > 0)
            {
                var costApply = _attributes.ApplyBaseValueChanges(costChanges, executionSource);
                if (costApply.IsFailure)
                {
                    return AbilityActivationResult.Failure(
                        definition!.AbilityId,
                        costApply.FailureReason,
                        costApply.Message);
                }
            }

            if (cooldownEffect is not null)
            {
                cooldownResult = _effects.ApplyEffect(cooldownEffect.EffectId, executionSource, effectOptions);
            }
        }

        // Post-Commit Execution: once committed, cost & cooldown are never rolled back
        // even if self/target effects are blocked by dynamic immunity or fail.
        AbilityEffectOutcome[] selfResults = definition!.SelfEffects.Count == 0
            ? []
            : new AbilityEffectOutcome[definition.SelfEffects.Count];
        for (var i = 0; i < definition.SelfEffects.Count; i++)
        {
            var selfEffectId = definition.SelfEffects[i];
            var applyResult = _effects.ApplyEffect(selfEffectId, executionSource, effectOptions);
            selfResults[i] = new AbilityEffectOutcome(selfEffectId, applyResult);
        }

        AbilityTargetExecutionResult[] targetResults;
        if (definition.TargetEffects.Count == 0 || effectiveContext.Targets.Count == 0)
        {
            targetResults = [];
        }
        else
        {
            targetResults = new AbilityTargetExecutionResult[effectiveContext.Targets.Count];
            for (var targetIndex = 0; targetIndex < effectiveContext.Targets.Count; targetIndex++)
            {
                var target = effectiveContext.Targets[targetIndex];
                var outcomes = new AbilityEffectOutcome[definition.TargetEffects.Count];
                for (var effectIndex = 0; effectIndex < definition.TargetEffects.Count; effectIndex++)
                {
                    var targetEffectId = definition.TargetEffects[effectIndex];
                    var applyResult = target.Effects.ApplyEffect(targetEffectId, executionSource, effectOptions);
                    outcomes[effectIndex] = new AbilityEffectOutcome(targetEffectId, applyResult);
                }

                targetResults[targetIndex] = new AbilityTargetExecutionResult(targetIndex, target, outcomes);
            }
        }

        var customExecutionInvoked = false;
        if (definition.CustomExecution is not null)
        {
            var executionContext = new AbilityExecutionContext(
                definition,
                executionSource,
                effectiveContext,
                _tags,
                _attributes,
                _caster,
                _effects);
            definition.CustomExecution(executionContext);
            customExecutionInvoked = true;
        }

        return AbilityActivationResult.Committed(
            definition.AbilityId,
            executionSource,
            cooldownResult,
            selfResults,
            targetResults,
            customExecutionInvoked);
    }

    public bool HasAbility(string abilityId)
        => !string.IsNullOrWhiteSpace(abilityId)
            && _handlesByAbilityId.TryGetValue(abilityId, out var handles)
            && handles.Count > 0;

    public bool TryGetGrant(GrantHandle handle, out AbilityGrantRecord grant)
    {
        if (handle.IsValid && _grantsByHandle.TryGetValue(handle, out grant))
        {
            return true;
        }

        grant = default;
        return false;
    }

    public IReadOnlyList<AbilityDefinition> GetGrantedAbilities()
    {
        if (_handlesByAbilityId.Count == 0)
        {
            return ReadOnlyCollection<AbilityDefinition>.Empty;
        }

        var definitions = new AbilityDefinition[_handlesByAbilityId.Count];
        var index = 0;
        foreach (var abilityId in _handlesByAbilityId.Keys)
        {
            definitions[index++] = Registry.GetAbility(abilityId);
        }

        if (definitions.Length > 1)
        {
            Array.Sort(
                definitions,
                static (left, right) =>
                {
                    var cmp = StringComparer.OrdinalIgnoreCase.Compare(left.AbilityId, right.AbilityId);
                    return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.AbilityId, right.AbilityId);
                });
        }

        return Array.AsReadOnly(definitions);
    }

    public IReadOnlyList<AbilityGrantRecord> GetActiveGrants()
    {
        if (_grantsByHandle.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        var records = new AbilityGrantRecord[_grantsByHandle.Count];
        var index = 0;
        foreach (var record in _grantsByHandle.Values)
        {
            records[index++] = record;
        }

        if (records.Length > 1)
        {
            Array.Sort(records, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        return Array.AsReadOnly(records);
    }

    public IReadOnlyList<AbilityGrantRecord> GetAbilityGrants(string abilityId)
    {
        if (string.IsNullOrWhiteSpace(abilityId)
            || !_handlesByAbilityId.TryGetValue(abilityId, out var handles)
            || handles.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        var records = new AbilityGrantRecord[handles.Count];
        for (var i = 0; i < handles.Count; i++)
        {
            records[i] = _grantsByHandle[handles[i]];
        }

        if (records.Length > 1)
        {
            Array.Sort(records, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        return Array.AsReadOnly(records);
    }

    public IReadOnlyList<AbilityGrantRecord> GetGrantsBySource(GrantSource source)
    {
        if (!source.IsValid
            || !_handlesBySource.TryGetValue(source, out var handles)
            || handles.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        var records = new AbilityGrantRecord[handles.Count];
        for (var i = 0; i < handles.Count; i++)
        {
            records[i] = _grantsByHandle[handles[i]];
        }

        if (records.Length > 1)
        {
            Array.Sort(records, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        return Array.AsReadOnly(records);
    }

    public IReadOnlyList<AbilityGrantRecord> GetGrantsByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || _grantsByHandle.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        List<AbilityGrantRecord>? matches = null;
        foreach (var record in _grantsByHandle.Values)
        {
            if (string.Equals(record.Source.Category, category, StringComparison.Ordinal))
            {
                matches ??= [];
                matches.Add(record);
            }
        }

        if (matches is null || matches.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        matches.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return Array.AsReadOnly(matches.ToArray());
    }

    private GasResult EvaluateActivationEligibility(
        string abilityId,
        EffectApplyOptions effectOptions,
        out AbilityDefinition? definition,
        out ResolvedBaseValueChange[] costChanges,
        out EffectDefinition? cooldownEffect)
    {
        costChanges = [];
        cooldownEffect = null;

        // Step 1: Registry resolution and granted check
        if (string.IsNullOrWhiteSpace(abilityId) || !Registry.TryGetAbility(abilityId, out definition))
        {
            definition = null;
            return GasResult.Failure(
                GasFailureReason.UnknownAbility,
                $"Ability '{abilityId}' is not registered in this GasDefinitionRegistry.");
        }

        if (!_handlesByAbilityId.TryGetValue(definition.AbilityId, out var grants) || grants.Count == 0)
        {
            return GasResult.Failure(
                GasFailureReason.AbilityNotGranted,
                $"Ability '{definition.AbilityId}' is not currently granted.");
        }

        // Step 2: Single caster ActivationQuery (state prerequisites, silence/stun blockers, cooldown tags)
        if (definition.ActivationQuery is not null && !definition.ActivationQuery.Matches(_tags))
        {
            return GasResult.Failure(
                GasFailureReason.ActivationRequirementNotMet,
                $"Caster tags do not satisfy ActivationQuery for ability '{definition.AbilityId}'.");
        }

        // Step 3: Declarative Costs pre-check (aggregate per canonical attribute; BaseValue must stay >= max(0, MinValue))
        if (definition.Costs.Count > 0)
        {
            var aggregated = new List<(int AttrIndex, double TotalCost)>(definition.Costs.Count);
            for (var i = 0; i < definition.Costs.Count; i++)
            {
                var cost = definition.Costs[i];
                if (!cost.IsValid)
                {
                    return GasResult.Failure(
                        GasFailureReason.InvalidDefinition,
                        $"Ability '{definition.AbilityId}' declares an invalid cost at index {i}.");
                }

                if (!_attributes.Definition.TryGetIndex(cost.AttributeId, out var attrIndex))
                {
                    return GasResult.Failure(
                        GasFailureReason.UnknownAttribute,
                        $"Ability '{definition.AbilityId}' cost references unknown attribute '{cost.AttributeId}'.");
                }

                var existingSlot = -1;
                for (var j = 0; j < aggregated.Count; j++)
                {
                    if (aggregated[j].AttrIndex == attrIndex)
                    {
                        existingSlot = j;
                        break;
                    }
                }

                if (existingSlot >= 0)
                {
                    var summed = aggregated[existingSlot].TotalCost + cost.Amount;
                    if (!double.IsFinite(summed))
                    {
                        return GasResult.Failure(
                            GasFailureReason.InsufficientCost,
                            $"Aggregated cost for attribute '{cost.AttributeId}' overflowed.");
                    }

                    aggregated[existingSlot] = (attrIndex, summed);
                }
                else
                {
                    aggregated.Add((attrIndex, cost.Amount));
                }
            }

            var resolved = new ResolvedBaseValueChange[aggregated.Count];
            for (var i = 0; i < aggregated.Count; i++)
            {
                var (attrIndex, totalCost) = aggregated[i];
                var attrDef = _attributes.Definition.GetDefinitionByIndex(attrIndex);
                _attributes.TryGetBaseValue(attrDef.AttributeId, out var currentBase);
                var remaining = currentBase - totalCost;
                var effectiveFloor = attrDef.MinValue.HasValue
                    ? Math.Max(0.0, attrDef.MinValue.Value)
                    : 0.0;
                if (!double.IsFinite(remaining) || remaining < effectiveFloor)
                {
                    return GasResult.Failure(
                        GasFailureReason.InsufficientCost,
                        $"Insufficient '{attrDef.AttributeId}' BaseValue ({currentBase}) to pay cost {totalCost} (floor: {effectiveFloor}).");
                }

                resolved[i] = new ResolvedBaseValueChange(
                    attrDef.AttributeId,
                    AttributeModifierOp.Add,
                    -totalCost);
            }

            costChanges = resolved;
        }

        // Cooldown effect pre-check so commit boundary cannot fail mid-commit after deducting costs
        if (definition.CooldownEffectId is not null)
        {
            if (string.IsNullOrWhiteSpace(definition.CooldownEffectId)
                || !_effects.Registry.TryGetEffect(definition.CooldownEffectId, out var resolvedCooldown))
            {
                return GasResult.Failure(
                    GasFailureReason.UnknownEffect,
                    $"Cooldown effect '{definition.CooldownEffectId}' for ability '{definition.AbilityId}' is not registered.");
            }

            if (resolvedCooldown.DurationType != EffectDurationType.Duration)
            {
                return GasResult.Failure(
                    GasFailureReason.InvalidDefinition,
                    $"Cooldown effect '{resolvedCooldown.EffectId}' for ability '{definition.AbilityId}' must have DurationType.Duration.");
            }

            var cooldownCheck = _effects.CanApplyEffect(resolvedCooldown.EffectId, effectOptions);
            if (cooldownCheck.IsFailure)
            {
                return cooldownCheck;
            }

            cooldownEffect = resolvedCooldown;
        }

        return GasResult.Success();
    }

    private static EffectApplyOptions CreateEffectApplyOptions(AbilityActivationContext context)
        => context.Parameters.Count == 0
            ? EffectApplyOptions.Empty
            : new EffectApplyOptions(parameters: context.Parameters);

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
        var handlesByAbilityIdCopy = new Dictionary<string, List<GrantHandle>>(
            _handlesByAbilityId.Count,
            StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _handlesByAbilityId)
        {
            handlesByAbilityIdCopy.Add(pair.Key, new List<GrantHandle>(pair.Value));
        }

        var handlesBySourceCopy = new Dictionary<GrantSource, List<GrantHandle>>(_handlesBySource.Count);
        foreach (var pair in _handlesBySource)
        {
            handlesBySourceCopy.Add(pair.Key, new List<GrantHandle>(pair.Value));
        }

        return new RestoreRollbackState(
            new Dictionary<GrantHandle, AbilityGrantRecord>(_grantsByHandle),
            handlesByAbilityIdCopy,
            handlesBySourceCopy,
            new HashSet<GrantHandle>(_revokedHandles));
    }

    internal void ApplyRollbackState(RestoreRollbackState rollback)
    {
        _grantsByHandle.Clear();
        foreach (var pair in rollback.GrantsByHandle)
        {
            _grantsByHandle.Add(pair.Key, pair.Value);
        }

        _handlesByAbilityId.Clear();
        foreach (var pair in rollback.HandlesByAbilityId)
        {
            _handlesByAbilityId.Add(pair.Key, new List<GrantHandle>(pair.Value));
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
    }

    internal void RestoreGrants(ReadOnlySpan<AbilityGrantRestoreItem> items)
    {
        _grantsByHandle.Clear();
        _handlesByAbilityId.Clear();
        _handlesBySource.Clear();
        _revokedHandles.Clear();

        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var handle = _handleGenerator.Next();
            InsertRecord(new AbilityGrantRecord(handle, item.CanonicalAbilityId, item.Source));
        }
    }

    internal readonly record struct AbilityGrantRestoreItem(string CanonicalAbilityId, GrantSource Source);

    internal sealed record RestoreRollbackState(
        Dictionary<GrantHandle, AbilityGrantRecord> GrantsByHandle,
        Dictionary<string, List<GrantHandle>> HandlesByAbilityId,
        Dictionary<GrantSource, List<GrantHandle>> HandlesBySource,
        HashSet<GrantHandle> RevokedHandles);

    private void InsertRecord(AbilityGrantRecord record)
    {
        _grantsByHandle.Add(record.Handle, record);

        if (!_handlesByAbilityId.TryGetValue(record.AbilityId, out var abilityHandles))
        {
            abilityHandles = [];
            _handlesByAbilityId.Add(record.AbilityId, abilityHandles);
        }

        abilityHandles.Add(record.Handle);

        if (!_handlesBySource.TryGetValue(record.Source, out var sourceHandles))
        {
            sourceHandles = [];
            _handlesBySource.Add(record.Source, sourceHandles);
        }

        sourceHandles.Add(record.Handle);
    }

    private void RemoveRecord(AbilityGrantRecord record)
    {
        _grantsByHandle.Remove(record.Handle);
        _revokedHandles.Add(record.Handle);

        if (_handlesByAbilityId.TryGetValue(record.AbilityId, out var abilityHandles))
        {
            abilityHandles.Remove(record.Handle);
            if (abilityHandles.Count == 0)
            {
                _handlesByAbilityId.Remove(record.AbilityId);
            }
        }

        if (_handlesBySource.TryGetValue(record.Source, out var sourceHandles))
        {
            sourceHandles.Remove(record.Handle);
            if (sourceHandles.Count == 0)
            {
                _handlesBySource.Remove(record.Source);
            }
        }
    }
}
