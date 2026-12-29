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
        => GasRuntimeStateCoordinator.ExportState(this, options);

    public GasResult RestoreState(
        GasRuntimeStateSnapshot snapshot,
        Action<AbilitySystem>? rebuildExternalGrants = null)
        => GasRuntimeStateCoordinator.RestoreState(this, snapshot, rebuildExternalGrants);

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

    private void ExitBatchScope()
    {
        if (_batchDepth == 0)
        {
            return;
        }

        _batchDepth--;
        GasBatchCoordinator.ExitCombinedExternalBatch(Tags, Attributes, _dispatchCoordinator);
    }
}
