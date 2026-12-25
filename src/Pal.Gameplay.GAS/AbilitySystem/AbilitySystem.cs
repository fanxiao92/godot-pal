namespace Pal.Gameplay.GAS;

/// <summary>
/// Optional owner-scoped composition entry coordinating a <see cref="GameplayTagSet"/> and an
/// <see cref="AttributeSet"/> under a shared immutable <see cref="OwnerId"/>, a shared instance-scoped
/// <see cref="GrantHandleGenerator"/>, unified nested batching, atomic source revocation, and a
/// shared FIFO reentrancy dispatch coordinator.
/// </summary>
public sealed class AbilitySystem
{
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly AbilitySystemDispatchCoordinator _dispatchCoordinator;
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
        _handleGenerator = new GrantHandleGenerator();
        _dispatchCoordinator = new AbilitySystemDispatchCoordinator(effectiveMaxRounds);
        Tags = new GameplayTagSet(_handleGenerator, _dispatchCoordinator);
        Attributes = new AttributeSet(definition.Attributes, definition.ClampPolicy, _handleGenerator, _dispatchCoordinator);
    }

    public string OwnerId { get; }

    public AbilitySystemDefinition Definition { get; }

    public GameplayTagSet Tags { get; }

    public AttributeSet Attributes { get; }

    public int ActiveGrantCount => Tags.ActiveGrantCount + Attributes.ActiveModifierCount;

    public IDisposable BeginBatch()
    {
        _batchDepth++;
        Tags.EnterExternalBatch();
        Attributes.EnterExternalBatch();
        return new BatchScope(this);
    }

    public GasResult Revoke(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            return GasResult.Failure(GasFailureReason.InvalidHandle, "GrantHandle must be valid.");
        }

        if (Tags.TryGetGrant(handle, out _))
        {
            return Tags.Revoke(handle);
        }

        if (Attributes.TryGetModifier(handle, out _))
        {
            return Attributes.RevokeModifier(handle);
        }

        var tagProbe = Tags.Revoke(handle);
        if (tagProbe.FailureReason == GasFailureReason.AlreadyRevoked)
        {
            return tagProbe;
        }

        var attributeProbe = Attributes.RevokeModifier(handle);
        if (attributeProbe.FailureReason == GasFailureReason.AlreadyRevoked)
        {
            return attributeProbe;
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
        TagRevokeBySourceResult tagResult;

        using (BeginBatch())
        {
            // Snapshot and revoke attribute modifiers first so if a custom IAttributeClampPolicy throws,
            // AttributeSet rolls back cleanly before Tags are mutated at all.
            revokedModifiers = Attributes.GetModifiersBySource(source);
            var attributeResult = Attributes.RevokeBySource(source);
            if (attributeResult.IsFailure)
            {
                return AbilitySystemRevocationResult.Failure(attributeResult.FailureReason, attributeResult.Message);
            }

            tagResult = Tags.RevokeBySource(source);
            if (tagResult.IsFailure)
            {
                return AbilitySystemRevocationResult.Failure(tagResult.FailureReason, tagResult.Message);
            }
        }

        return AbilitySystemRevocationResult.Success(source, tagResult.RevokedGrants, revokedModifiers);
    }

    public bool TryGetGrant(GrantHandle handle, out AbilitySystemGrantRecord grant)
    {
        if (!handle.IsValid)
        {
            grant = default;
            return false;
        }

        if (Tags.TryGetGrant(handle, out var tagGrant))
        {
            grant = AbilitySystemGrantRecord.FromTag(tagGrant);
            return true;
        }

        if (Attributes.TryGetModifier(handle, out var attributeModifier))
        {
            grant = AbilitySystemGrantRecord.FromAttributeModifier(attributeModifier);
            return true;
        }

        grant = default;
        return false;
    }

    public AbilitySystemProvenanceSnapshot GetActiveGrants()
    {
        var tags = Tags.GetActiveGrants();
        var modifiers = Attributes.GetAllActiveModifiers();
        return tags.Count == 0 && modifiers.Count == 0
            ? AbilitySystemProvenanceSnapshot.Empty
            : new AbilitySystemProvenanceSnapshot(tags, modifiers);
    }

    public AbilitySystemProvenanceSnapshot GetGrantsBySource(GrantSource source)
    {
        if (!source.IsValid)
        {
            return AbilitySystemProvenanceSnapshot.Empty;
        }

        var tags = Tags.GetGrantsBySource(source);
        var modifiers = Attributes.GetModifiersBySource(source);
        return tags.Count == 0 && modifiers.Count == 0
            ? AbilitySystemProvenanceSnapshot.Empty
            : new AbilitySystemProvenanceSnapshot(tags, modifiers);
    }

    public AbilitySystemProvenanceSnapshot GetGrantsByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return AbilitySystemProvenanceSnapshot.Empty;
        }

        var tags = Tags.GetGrantsByCategory(category);
        var modifiers = Attributes.GetModifiersByCategory(category);
        return tags.Count == 0 && modifiers.Count == 0
            ? AbilitySystemProvenanceSnapshot.Empty
            : new AbilitySystemProvenanceSnapshot(tags, modifiers);
    }

    private void ExitBatchScope()
    {
        if (_batchDepth == 0)
        {
            return;
        }

        _batchDepth--;

        var tagItems = new List<TagDispatchItem>();
        var attributeItems = new List<AttributeDispatchItem>();
        Tags.ExitExternalBatch(tagItems);
        Attributes.ExitExternalBatch(attributeItems);

        if (tagItems.Count > 0 || attributeItems.Count > 0)
        {
            _dispatchCoordinator.EnqueueAndDrain(tagItems, attributeItems);
        }
    }

    private sealed class BatchScope : IDisposable
    {
        private AbilitySystem? _owner;

        public BatchScope(AbilitySystem owner)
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
}