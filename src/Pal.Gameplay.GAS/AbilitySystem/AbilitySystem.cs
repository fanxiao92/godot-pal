namespace Pal.Gameplay.GAS;

/// <summary>
/// Optional owner-scoped composition entry coordinating <see cref="GameplayTagSet"/>,
/// <see cref="AttributeSet"/>, <see cref="EffectContainer"/>, and <see cref="AbilityContainer"/>
/// under a shared immutable <see cref="OwnerId"/>, a shared instance-scoped
/// <see cref="GrantHandleGenerator"/>, unified nested batching, atomic four-kind source revocation,
/// discrete step advancement, and a shared FIFO reentrancy dispatch coordinator.
/// </summary>
public sealed class AbilitySystem
{
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly FifoGasDispatchCoordinator _dispatchCoordinator;
    private int _batchDepth;

    public AbilitySystem(
        string ownerId,
        AbilitySystemDefinition definition,
        int? maxReentrancyRounds = null)
    {
        if (string.IsNullOrWhiteSpace(ownerId))
        {
            throw new ArgumentException("Owner id cannot be null or whitespace.", nameof(ownerId));
        }

        ArgumentNullException.ThrowIfNull(definition);

        var effectiveMaxRounds = maxReentrancyRounds ?? definition.MaxReentrancyRounds;
        if (effectiveMaxRounds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReentrancyRounds),
                effectiveMaxRounds,
                "Maximum reentrancy rounds must be greater than zero.");
        }

        OwnerId = ownerId;
        Definition = definition;
        Registry = definition.Registry;
        _handleGenerator = new GrantHandleGenerator();
        _dispatchCoordinator = new FifoGasDispatchCoordinator(effectiveMaxRounds);
        Tags = new GameplayTagSet(_handleGenerator, _dispatchCoordinator);
        Attributes = new AttributeSet(definition.Attributes, definition.ClampPolicy, _handleGenerator, _dispatchCoordinator);
        Effects = new EffectContainer(Tags, Attributes, Registry, _handleGenerator, _dispatchCoordinator);
        Abilities = new AbilityContainer(Tags, Attributes, Effects, Registry, _handleGenerator, _dispatchCoordinator, caster: this);
    }

    public string OwnerId { get; }

    public AbilitySystemDefinition Definition { get; }

    public GasDefinitionRegistry Registry { get; }

    public GameplayTagSet Tags { get; }

    public AttributeSet Attributes { get; }

    public EffectContainer Effects { get; }

    public AbilityContainer Abilities { get; }

    public int ActiveGrantCount
        => Tags.DirectGrantCount
            + Attributes.DirectModifierCount
            + Effects.ActiveEffectCount
            + Abilities.ActiveGrantCount;

    public EffectStepResult AdvanceStep(int steps)
        => Effects.AdvanceStep(steps);

    public GasRuntimeStateSnapshot ExportState(GasStateExportOptions? options = null)
    {
        var effectiveOptions = options ?? GasStateExportOptions.Default;

        var attrCount = Attributes.Definition.Count;
        var baseValues = attrCount == 0 ? [] : new AttributeBaseValueSnapshot[attrCount];
        for (var i = 0; i < attrCount; i++)
        {
            var attrDef = Attributes.Definition.GetDefinitionByIndex(i);
            baseValues[i] = new AttributeBaseValueSnapshot(attrDef.AttributeId, Attributes.GetBaseValueByIndex(i));
        }

        var directTags = Tags.GetDirectGrants();
        List<DirectTagGrantSnapshot>? exportedTags = null;
        for (var i = 0; i < directTags.Count; i++)
        {
            var grant = directTags[i];
            if (effectiveOptions.IsCategoryExcluded(grant.Source.Category))
            {
                continue;
            }

            exportedTags ??= [];
            exportedTags.Add(new DirectTagGrantSnapshot(grant.Tag, grant.Source));
        }

        var directModifiers = Attributes.GetDirectModifiers();
        List<DirectAttributeModifierSnapshot>? exportedModifiers = null;
        for (var i = 0; i < directModifiers.Count; i++)
        {
            var mod = directModifiers[i];
            if (effectiveOptions.IsCategoryExcluded(mod.Source.Category))
            {
                continue;
            }

            exportedModifiers ??= [];
            exportedModifiers.Add(new DirectAttributeModifierSnapshot(mod.Modifier, mod.Source));
        }

        var activeEffects = Effects.GetActiveEffects();
        List<ActiveEffectInstanceSnapshot>? exportedEffects = null;
        for (var i = 0; i < activeEffects.Count; i++)
        {
            var effect = activeEffects[i];
            if (effectiveOptions.IsCategoryExcluded(effect.Source.Category))
            {
                continue;
            }

            exportedEffects ??= [];
            exportedEffects.Add(new ActiveEffectInstanceSnapshot(
                effect.Source,
                effect.EffectId,
                effect.IsInfinite,
                effect.RemainingSteps,
                effect.PeriodElapsedSteps,
                effect.ResolvedModifiers,
                effect.ResolvedPeriodicChanges));
        }

        var abilityGrants = Abilities.GetActiveGrants();
        List<AbilityGrantSnapshot>? exportedAbilities = null;
        for (var i = 0; i < abilityGrants.Count; i++)
        {
            var grant = abilityGrants[i];
            if (effectiveOptions.IsCategoryExcluded(grant.Source.Category))
            {
                continue;
            }

            exportedAbilities ??= [];
            exportedAbilities.Add(new AbilityGrantSnapshot(grant.AbilityId, grant.Source));
        }

        return new GasRuntimeStateSnapshot(
            baseValues,
            exportedTags,
            exportedModifiers,
            exportedEffects,
            exportedAbilities);
    }

    public GasResult RestoreState(
        GasRuntimeStateSnapshot snapshot,
        Action<AbilitySystem>? rebuildExternalGrants = null)
    {
        if (!TryValidateRestoreSnapshot(snapshot, out var plan, out var failureMessage))
        {
            return GasResult.Failure(GasFailureReason.InvalidSnapshot, failureMessage);
        }

        var attrRollback = Attributes.CaptureRollbackState();
        var tagRollback = Tags.CaptureRollbackState();
        var effectRollback = Effects.CaptureRollbackState();
        var abilityRollback = Abilities.CaptureRollbackState();

        using (BeginBatch())
        {
            try
            {
                Attributes.BeginDeferredRestore(plan.BaseValues, plan.DirectModifiers);
                Tags.RestoreDirectGrants(plan.DirectTags);
                Effects.RestoreInstances(plan.Effects);
                Abilities.RestoreGrants(plan.Abilities);

                rebuildExternalGrants?.Invoke(this);

                Attributes.EndDeferredRecalculationAndFlush();
            }
            catch
            {
                Abilities.ApplyRollbackState(abilityRollback);
                Effects.ApplyRollbackState(effectRollback);
                Tags.ApplyRollbackState(tagRollback);
                Attributes.ApplyRollbackState(attrRollback);
                throw;
            }
        }

        return GasResult.Success();
    }

    public IDisposable BeginBatch()
    {
        _batchDepth++;
        Tags.EnterExternalBatch();
        Attributes.EnterExternalBatch();
        return new GasBatchScope(ExitBatchScope);
    }

    public GasResult Revoke(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            return GasResult.Failure(GasFailureReason.InvalidHandle, "GrantHandle must be valid.");
        }

        var tagResult = Tags.Revoke(handle);
        if (tagResult.IsSuccess || tagResult.FailureReason == GasFailureReason.AlreadyRevoked)
        {
            return tagResult;
        }

        var attributeResult = Attributes.RevokeModifier(handle);
        if (attributeResult.IsSuccess || attributeResult.FailureReason == GasFailureReason.AlreadyRevoked)
        {
            return attributeResult;
        }

        var effectResult = Effects.Revoke(handle);
        if (effectResult.IsSuccess || effectResult.FailureReason == GasFailureReason.AlreadyRevoked)
        {
            return effectResult;
        }

        var abilityResult = Abilities.Revoke(handle);
        if (abilityResult.IsSuccess || abilityResult.FailureReason == GasFailureReason.AlreadyRevoked)
        {
            return abilityResult;
        }

        return GasResult.Failure(
            GasFailureReason.InvalidHandle,
            $"GrantHandle {handle} is not recognized by this AbilitySystem.");
    }

    public AbilitySystemRevocationResult RevokeBySource(GrantSource source)
    {
        if (!source.IsValid)
        {
            return AbilitySystemRevocationResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        IReadOnlyList<ActiveAttributeModifier> revokedModifiers;
        EffectRevokeBySourceResult effectResult;
        TagRevokeBySourceResult tagResult;
        AbilityRevokeBySourceResult abilityResult;

        var attrRollback = Attributes.CaptureRollbackState();
        var tagRollback = Tags.CaptureRollbackState();
        var effectRollback = Effects.CaptureRollbackState();
        var abilityRollback = Abilities.CaptureRollbackState();

        using (BeginBatch())
        {
            try
            {
                revokedModifiers = Attributes.GetDirectModifiersBySource(source);
                var attributeResult = Attributes.RevokeBySource(source);
                if (attributeResult.IsFailure)
                {
                    Attributes.ApplyRollbackState(attrRollback);
                    return AbilitySystemRevocationResult.Failure(attributeResult.FailureReason, attributeResult.Message);
                }

                effectResult = Effects.RevokeBySource(source);
                if (effectResult.IsFailure)
                {
                    Effects.ApplyRollbackState(effectRollback);
                    Tags.ApplyRollbackState(tagRollback);
                    Attributes.ApplyRollbackState(attrRollback);
                    return AbilitySystemRevocationResult.Failure(effectResult.FailureReason, effectResult.Message);
                }

                tagResult = Tags.RevokeBySource(source);
                if (tagResult.IsFailure)
                {
                    Effects.ApplyRollbackState(effectRollback);
                    Tags.ApplyRollbackState(tagRollback);
                    Attributes.ApplyRollbackState(attrRollback);
                    return AbilitySystemRevocationResult.Failure(tagResult.FailureReason, tagResult.Message);
                }

                abilityResult = Abilities.RevokeBySource(source);
                if (abilityResult.IsFailure)
                {
                    Abilities.ApplyRollbackState(abilityRollback);
                    Effects.ApplyRollbackState(effectRollback);
                    Tags.ApplyRollbackState(tagRollback);
                    Attributes.ApplyRollbackState(attrRollback);
                    return AbilitySystemRevocationResult.Failure(abilityResult.FailureReason, abilityResult.Message);
                }
            }
            catch
            {
                Abilities.ApplyRollbackState(abilityRollback);
                Effects.ApplyRollbackState(effectRollback);
                Tags.ApplyRollbackState(tagRollback);
                Attributes.ApplyRollbackState(attrRollback);
                throw;
            }
        }

        return AbilitySystemRevocationResult.Success(
            source,
            tagResult.RevokedGrants,
            revokedModifiers,
            effectResult.RevokedEffects,
            abilityResult.RevokedGrants);
    }

    public bool TryGetGrant(GrantHandle handle, out AbilitySystemGrantRecord grant)
    {
        if (!handle.IsValid)
        {
            grant = default;
            return false;
        }

        if (Tags.TryGetGrant(handle, out var tagGrant) && !Tags.IsDerivedGrant(handle))
        {
            grant = AbilitySystemGrantRecord.FromTag(tagGrant);
            return true;
        }

        if (Attributes.TryGetModifier(handle, out var attributeModifier) && !Attributes.IsDerivedModifier(handle))
        {
            grant = AbilitySystemGrantRecord.FromAttributeModifier(attributeModifier);
            return true;
        }

        if (Effects.TryGetEffect(handle, out var effect))
        {
            grant = AbilitySystemGrantRecord.FromEffect(effect);
            return true;
        }

        if (Abilities.TryGetGrant(handle, out var abilityGrant))
        {
            grant = AbilitySystemGrantRecord.FromAbility(abilityGrant);
            return true;
        }

        grant = default;
        return false;
    }

    public AbilitySystemProvenanceSnapshot GetActiveGrants()
    {
        var tags = Tags.GetDirectGrants();
        var modifiers = Attributes.GetDirectModifiers();
        var effects = Effects.GetActiveEffects();
        var abilities = Abilities.GetActiveGrants();
        return tags.Count == 0 && modifiers.Count == 0 && effects.Count == 0 && abilities.Count == 0
            ? AbilitySystemProvenanceSnapshot.Empty
            : new AbilitySystemProvenanceSnapshot(tags, modifiers, effects, abilities);
    }

    public AbilitySystemProvenanceSnapshot GetGrantsBySource(GrantSource source)
    {
        if (!source.IsValid)
        {
            return AbilitySystemProvenanceSnapshot.Empty;
        }

        var tags = Tags.GetDirectGrantsBySource(source);
        var modifiers = Attributes.GetDirectModifiersBySource(source);
        var effects = Effects.GetEffectsBySource(source);
        var abilities = Abilities.GetGrantsBySource(source);
        return tags.Count == 0 && modifiers.Count == 0 && effects.Count == 0 && abilities.Count == 0
            ? AbilitySystemProvenanceSnapshot.Empty
            : new AbilitySystemProvenanceSnapshot(tags, modifiers, effects, abilities);
    }

    public AbilitySystemProvenanceSnapshot GetGrantsByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return AbilitySystemProvenanceSnapshot.Empty;
        }

        var tags = Tags.GetDirectGrantsByCategory(category);
        var modifiers = Attributes.GetDirectModifiersByCategory(category);
        var effects = Effects.GetEffectsByCategory(category);
        var abilities = Abilities.GetGrantsByCategory(category);
        return tags.Count == 0 && modifiers.Count == 0 && effects.Count == 0 && abilities.Count == 0
            ? AbilitySystemProvenanceSnapshot.Empty
            : new AbilitySystemProvenanceSnapshot(tags, modifiers, effects, abilities);
    }

    private bool TryValidateRestoreSnapshot(
        GasRuntimeStateSnapshot? snapshot,
        out ValidatedRestorePlan plan,
        out string? failureMessage)
    {
        if (snapshot is null)
        {
            plan = default;
            failureMessage = "Snapshot cannot be null.";
            return false;
        }

        var attrDef = Attributes.Definition;
        var attrCount = attrDef.Count;
        var plannedBaseValues = new double[attrCount];
        for (var i = 0; i < attrCount; i++)
        {
            plannedBaseValues[i] = attrDef.GetDefinitionByIndex(i).DefaultBaseValue;
        }

        var seenAttributes = new bool[attrCount];
        var baseValueEntries = snapshot.AttributeBaseValues;
        for (var i = 0; i < baseValueEntries.Count; i++)
        {
            var entry = baseValueEntries[i];
            if (string.IsNullOrWhiteSpace(entry.AttributeId)
                || !attrDef.TryGetIndex(entry.AttributeId, out var attrIndex))
            {
                plan = default;
                failureMessage = $"Snapshot AttributeBaseValues[{i}] references unknown attribute '{entry.AttributeId}'.";
                return false;
            }

            if (seenAttributes[attrIndex])
            {
                plan = default;
                failureMessage = $"Snapshot AttributeBaseValues[{i}] contains duplicate attribute '{entry.AttributeId}'.";
                return false;
            }

            if (!double.IsFinite(entry.BaseValue))
            {
                plan = default;
                failureMessage = $"Snapshot AttributeBaseValues[{i}] for '{entry.AttributeId}' must be finite.";
                return false;
            }

            seenAttributes[attrIndex] = true;
            plannedBaseValues[attrIndex] = AttributeDefinition.NormalizeZero(entry.BaseValue);
        }

        var tagEntries = snapshot.DirectTagGrants;
        var directTags = tagEntries.Count == 0 ? [] : new DirectTagGrantSnapshot[tagEntries.Count];
        for (var i = 0; i < tagEntries.Count; i++)
        {
            var entry = tagEntries[i];
            if (!entry.Tag.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot DirectTagGrants[{i}] contains an invalid GameplayTag.";
                return false;
            }

            if (!entry.Source.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot DirectTagGrants[{i}] contains an invalid GrantSource.";
                return false;
            }

            directTags[i] = entry;
        }

        var modEntries = snapshot.DirectAttributeModifiers;
        var directModifiers = modEntries.Count == 0
            ? []
            : new AttributeSet.DirectModifierRestoreItem[modEntries.Count];
        for (var i = 0; i < modEntries.Count; i++)
        {
            var entry = modEntries[i];
            if (!entry.Source.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot DirectAttributeModifiers[{i}] contains an invalid GrantSource.";
                return false;
            }

            if (!AttributeDefinition.IsValidIdentifier(entry.AttributeId)
                || !attrDef.TryGetIndex(entry.AttributeId, out var attrIndex))
            {
                plan = default;
                failureMessage = $"Snapshot DirectAttributeModifiers[{i}] references unknown attribute '{entry.AttributeId}'.";
                return false;
            }

            if (!Enum.IsDefined(entry.Operation))
            {
                plan = default;
                failureMessage = $"Snapshot DirectAttributeModifiers[{i}] contains an invalid AttributeModifierOp.";
                return false;
            }

            if (!double.IsFinite(entry.Magnitude))
            {
                plan = default;
                failureMessage = $"Snapshot DirectAttributeModifiers[{i}] magnitude must be finite.";
                return false;
            }

            var canonicalId = attrDef.GetDefinitionByIndex(attrIndex).AttributeId;
            var canonicalMod = new AttributeModifier(canonicalId, entry.Operation, entry.Magnitude, entry.Priority);
            directModifiers[i] = new AttributeSet.DirectModifierRestoreItem(attrIndex, canonicalMod, entry.Source);
        }

        var effectEntries = snapshot.ActiveEffects;
        var effects = effectEntries.Count == 0 ? [] : new EffectContainer.EffectRestoreItem[effectEntries.Count];
        for (var i = 0; i < effectEntries.Count; i++)
        {
            var entry = effectEntries[i];
            if (entry is null)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] cannot be null.";
                return false;
            }

            if (!entry.Source.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] contains an invalid GrantSource.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(entry.EffectId)
                || !Registry.TryGetEffect(entry.EffectId, out var effectDef))
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] references unknown effect '{entry.EffectId}'.";
                return false;
            }

            if (effectDef.DurationType == EffectDurationType.Instant)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] cannot contain Instant effect '{effectDef.EffectId}'.";
                return false;
            }

            if (effectDef.MaxStacks.HasValue && effectDef.MaxStacks.Value <= 0)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] references effect '{effectDef.EffectId}' with invalid MaxStacks ({effectDef.MaxStacks.Value}).";
                return false;
            }

            for (var t = 0; t < effectDef.GrantedTags.Count; t++)
            {
                if (!effectDef.GrantedTags[t].IsValid)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] references effect '{effectDef.EffectId}' with an invalid GrantedTag at index {t}.";
                    return false;
                }
            }

            if (entry.IsInfinite)
            {
                if (entry.RemainingSteps.HasValue)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] for infinite effect '{effectDef.EffectId}' cannot specify RemainingSteps.";
                    return false;
                }
            }
            else if (!entry.RemainingSteps.HasValue || entry.RemainingSteps.Value <= 0)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] for finite effect '{effectDef.EffectId}' must specify positive RemainingSteps.";
                return false;
            }

            if (entry.PeriodElapsedSteps < 0)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] PeriodElapsedSteps cannot be negative.";
                return false;
            }

            if (effectDef.Periodic is null)
            {
                if (entry.PeriodElapsedSteps != 0)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] for non-periodic effect '{effectDef.EffectId}' must have PeriodElapsedSteps == 0.";
                    return false;
                }

                if (entry.ResolvedPeriodicChanges.Count > 0)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] for non-periodic effect '{effectDef.EffectId}' cannot contain ResolvedPeriodicChanges.";
                    return false;
                }
            }
            else
            {
                if (effectDef.Periodic.PeriodSteps <= 0 || effectDef.Periodic.Changes.Count == 0)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] references effect '{effectDef.EffectId}' with invalid Periodic configuration.";
                    return false;
                }

                if (entry.PeriodElapsedSteps >= effectDef.Periodic.PeriodSteps)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] PeriodElapsedSteps ({entry.PeriodElapsedSteps}) must be strictly less than PeriodSteps ({effectDef.Periodic.PeriodSteps}).";
                    return false;
                }

                if (entry.ResolvedPeriodicChanges.Count == 0)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] for periodic effect '{effectDef.EffectId}' must provide ResolvedPeriodicChanges.";
                    return false;
                }
            }

            var resolvedMods = entry.ResolvedModifiers.Count == 0
                ? []
                : new AttributeModifier[entry.ResolvedModifiers.Count];
            for (var m = 0; m < entry.ResolvedModifiers.Count; m++)
            {
                var mod = entry.ResolvedModifiers[m];
                if (!mod.IsValid || !attrDef.TryGetIndex(mod.AttributeId, out var modAttrIndex))
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}].ResolvedModifiers[{m}] is invalid or references an unknown attribute.";
                    return false;
                }

                var canonicalModAttrId = attrDef.GetDefinitionByIndex(modAttrIndex).AttributeId;
                resolvedMods[m] = new AttributeModifier(canonicalModAttrId, mod.Operation, mod.Magnitude, mod.Priority);
            }

            var resolvedPeriodic = entry.ResolvedPeriodicChanges.Count == 0
                ? []
                : new ResolvedBaseValueChange[entry.ResolvedPeriodicChanges.Count];
            for (var p = 0; p < entry.ResolvedPeriodicChanges.Count; p++)
            {
                var change = entry.ResolvedPeriodicChanges[p];
                if (!change.IsValid || !attrDef.TryGetIndex(change.AttributeId, out var changeAttrIndex))
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}].ResolvedPeriodicChanges[{p}] is invalid or references an unknown attribute.";
                    return false;
                }

                var canonicalChangeAttrId = attrDef.GetDefinitionByIndex(changeAttrIndex).AttributeId;
                resolvedPeriodic[p] = new ResolvedBaseValueChange(canonicalChangeAttrId, change.Operation, change.Magnitude);
            }

            effects[i] = new EffectContainer.EffectRestoreItem(
                entry.Source,
                effectDef,
                entry.IsInfinite,
                entry.RemainingSteps,
                entry.PeriodElapsedSteps,
                resolvedMods,
                resolvedPeriodic);
        }

        var abilityEntries = snapshot.AbilityGrants;
        var abilities = abilityEntries.Count == 0
            ? []
            : new AbilityContainer.AbilityGrantRestoreItem[abilityEntries.Count];
        for (var i = 0; i < abilityEntries.Count; i++)
        {
            var entry = abilityEntries[i];
            if (!entry.Source.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot AbilityGrants[{i}] contains an invalid GrantSource.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(entry.AbilityId)
                || !Registry.TryGetAbility(entry.AbilityId, out var abilityDef))
            {
                plan = default;
                failureMessage = $"Snapshot AbilityGrants[{i}] references unknown ability '{entry.AbilityId}'.";
                return false;
            }

            abilities[i] = new AbilityContainer.AbilityGrantRestoreItem(abilityDef.AbilityId, entry.Source);
        }

        plan = new ValidatedRestorePlan(plannedBaseValues, directTags, directModifiers, effects, abilities);
        failureMessage = null;
        return true;
    }

    private readonly record struct ValidatedRestorePlan(
        double[] BaseValues,
        DirectTagGrantSnapshot[] DirectTags,
        AttributeSet.DirectModifierRestoreItem[] DirectModifiers,
        EffectContainer.EffectRestoreItem[] Effects,
        AbilityContainer.AbilityGrantRestoreItem[] Abilities);

    private void ExitBatchScope()
    {
        if (_batchDepth == 0)
        {
            return;
        }

        _batchDepth--;

        var items = new List<GasDispatchItem>();
        Tags.ExitExternalBatch(items);
        Attributes.ExitExternalBatch(items);

        if (items.Count > 0)
        {
            _dispatchCoordinator.EnqueueAndDrain(items);
        }
    }
}