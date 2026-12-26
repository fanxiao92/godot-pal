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

        using (BeginBatch())
        {
            // Snapshot and revoke direct attribute modifiers and active effects first so if a custom
            // IAttributeClampPolicy throws, rollback completes before direct tags or abilities mutate.
            revokedModifiers = Attributes.GetDirectModifiersBySource(source);
            var attributeResult = Attributes.RevokeBySource(source);
            if (attributeResult.IsFailure)
            {
                return AbilitySystemRevocationResult.Failure(attributeResult.FailureReason, attributeResult.Message);
            }

            effectResult = Effects.RevokeBySource(source);
            if (effectResult.IsFailure)
            {
                return AbilitySystemRevocationResult.Failure(effectResult.FailureReason, effectResult.Message);
            }

            tagResult = Tags.RevokeBySource(source);
            if (tagResult.IsFailure)
            {
                return AbilitySystemRevocationResult.Failure(tagResult.FailureReason, tagResult.Message);
            }

            abilityResult = Abilities.RevokeBySource(source);
            if (abilityResult.IsFailure)
            {
                return AbilitySystemRevocationResult.Failure(abilityResult.FailureReason, abilityResult.Message);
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