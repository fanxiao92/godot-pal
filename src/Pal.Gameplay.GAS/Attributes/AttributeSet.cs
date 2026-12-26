using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Standalone mutable runtime attribute container backed by a shared immutable
/// <see cref="AttributeSetDefinition"/>. Maintains IEEE-754 <see cref="double"/> separation between
/// <c>BaseValue</c> and derived <c>CurrentValue</c>, deterministic three-operation modifier aggregation
/// (<c>Add</c>, additive percentage <c>Multiply</c>, priority/handle <c>Override</c>), static and
/// dynamic upper-bound clamping with topological propagation, provenance tracking, synchronous
/// zero-noise change notifications, nested <see cref="BeginBatch"/> folding, and bounded FIFO
/// reentrancy draining.
/// </summary>
public sealed class AttributeSet : IReadOnlyAttributeSet
{
    private readonly IAttributeClampPolicy? _clampPolicy;
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly IGasDispatchCoordinator _dispatchCoordinator;
    private readonly GasEventHub<AttributeChangedEvent> _eventHub = new();
    private readonly double[] _baseValues;
    private readonly double[] _currentValues;
    private readonly List<ActiveAttributeModifier>[] _modifiersByAttribute;
    private readonly Dictionary<GrantHandle, ModifierSlot> _activeModifiersByHandle = [];
    private readonly HashSet<GrantHandle> _revokedHandles = [];
    private int _directModifierCount;

    private BatchAttributeSnapshot[]? _batchSnapshots;
    private int _batchTouchedCount;
    private int _batchDepth;
    private bool _deferRecalculation;

    public AttributeSet(
        AttributeSetDefinition definition,
        IAttributeClampPolicy? clampPolicy = null,
        int maxReentrancyRounds = GasReentrancyLimitExceededException.DefaultMaxRounds)
        : this(
            ValidateDefinition(definition),
            clampPolicy,
            new GrantHandleGenerator(),
            new FifoGasDispatchCoordinator(maxReentrancyRounds))
    {
    }

    internal AttributeSet(
        AttributeSetDefinition definition,
        IAttributeClampPolicy? clampPolicy,
        GrantHandleGenerator handleGenerator,
        IGasDispatchCoordinator dispatchCoordinator)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(handleGenerator);
        ArgumentNullException.ThrowIfNull(dispatchCoordinator);

        Definition = definition;
        _clampPolicy = clampPolicy;
        _handleGenerator = handleGenerator;
        _dispatchCoordinator = dispatchCoordinator;

        var count = definition.Count;
        _baseValues = new double[count];
        _currentValues = new double[count];
        _modifiersByAttribute = new List<ActiveAttributeModifier>[count];
        for (var i = 0; i < count; i++)
        {
            _modifiersByAttribute[i] = [];
        }

        InitializeValues();
    }

    public event Action<AttributeChangedEvent>? AttributeChanged
    {
        add => _eventHub.Add(value);
        remove => _eventHub.Remove(value);
    }

    public AttributeSetDefinition Definition { get; }

    public int ActiveModifierCount => _activeModifiersByHandle.Count;

    internal int DirectModifierCount => _directModifierCount;

    internal double GetBaseValueByIndex(int index) => _baseValues[index];

    public IDisposable Subscribe(Action<AttributeChangedEvent> handler)
        => _eventHub.Subscribe(handler);

    public IDisposable BeginBatch()
    {
        _batchDepth++;
        return new GasBatchScope(ExitBatchScope);
    }

    internal void EnterExternalBatch()
    {
        _batchDepth++;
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

    public bool Contains(string attributeId)
        => Definition.Contains(attributeId);

    public bool TryGetBaseValue(string attributeId, out double value)
    {
        if (Definition.TryGetIndex(attributeId, out var index))
        {
            value = _baseValues[index];
            return true;
        }

        value = 0.0;
        return false;
    }

    public bool TryGetCurrentValue(string attributeId, out double value)
    {
        if (Definition.TryGetIndex(attributeId, out var index))
        {
            value = _currentValues[index];
            return true;
        }

        value = 0.0;
        return false;
    }

    public AttributeValueResult GetBaseValue(string attributeId)
    {
        if (!Definition.TryGetIndex(attributeId, out var index))
        {
            return AttributeValueResult.Failure(
                GasFailureReason.UnknownAttribute,
                $"Attribute '{attributeId}' is not declared in this AttributeSet.");
        }

        return AttributeValueResult.Success(_baseValues[index]);
    }

    public AttributeValueResult GetCurrentValue(string attributeId)
    {
        if (!Definition.TryGetIndex(attributeId, out var index))
        {
            return AttributeValueResult.Failure(
                GasFailureReason.UnknownAttribute,
                $"Attribute '{attributeId}' is not declared in this AttributeSet.");
        }

        return AttributeValueResult.Success(_currentValues[index]);
    }

    public AttributeBreakdownResult GetBreakdown(string attributeId)
    {
        if (!Definition.TryGetIndex(attributeId, out var index))
        {
            return AttributeBreakdownResult.Failure(
                GasFailureReason.UnknownAttribute,
                $"Attribute '{attributeId}' is not declared in this AttributeSet.");
        }

        var def = Definition.GetDefinitionByIndex(index);
        var baseValue = _baseValues[index];
        var rawValue = EvaluateModifiers(
            index,
            baseValue,
            out var addSum,
            out var multiplySum,
            out var winningOverride);
        var modifiers = _modifiersByAttribute[index];
        var snapshot = modifiers.Count == 0 ? [] : modifiers.ToArray();

        return AttributeBreakdownResult.Success(new AttributeBreakdown(
            def.AttributeId,
            baseValue,
            addSum,
            multiplySum,
            winningOverride,
            rawValue,
            _currentValues[index],
            snapshot));
    }

    public bool TryGetModifier(GrantHandle handle, out ActiveAttributeModifier modifier)
    {
        if (handle.IsValid && _activeModifiersByHandle.TryGetValue(handle, out var slot))
        {
            modifier = slot.ActiveModifier;
            return true;
        }

        modifier = default;
        return false;
    }

    internal bool IsDerivedModifier(GrantHandle handle)
        => handle.IsValid
            && _activeModifiersByHandle.TryGetValue(handle, out var slot)
            && slot.Origin == GasGrantOrigin.Derived;

    internal IReadOnlyList<ActiveAttributeModifier> GetDirectModifiers()
    {
        if (_directModifierCount == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        var list = new List<ActiveAttributeModifier>(_directModifierCount);
        foreach (var slot in _activeModifiersByHandle.Values)
        {
            if (slot.Origin == GasGrantOrigin.Direct)
            {
                list.Add(slot.ActiveModifier);
            }
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return Array.AsReadOnly(list.ToArray());
    }

    internal IReadOnlyList<ActiveAttributeModifier> GetDirectModifiersBySource(GrantSource source)
    {
        if (!source.IsValid || _directModifierCount == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        List<ActiveAttributeModifier>? list = null;
        foreach (var slot in _activeModifiersByHandle.Values)
        {
            if (slot.Origin == GasGrantOrigin.Direct && slot.ActiveModifier.Source == source)
            {
                list ??= [];
                list.Add(slot.ActiveModifier);
            }
        }

        if (list is null || list.Count == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return Array.AsReadOnly(list.ToArray());
    }

    internal IReadOnlyList<ActiveAttributeModifier> GetDirectModifiersByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || _directModifierCount == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        List<ActiveAttributeModifier>? list = null;
        foreach (var slot in _activeModifiersByHandle.Values)
        {
            if (slot.Origin == GasGrantOrigin.Direct
                && string.Equals(slot.ActiveModifier.Source.Category, category, StringComparison.Ordinal))
            {
                list ??= [];
                list.Add(slot.ActiveModifier);
            }
        }

        if (list is null || list.Count == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return Array.AsReadOnly(list.ToArray());
    }

    public IReadOnlyList<ActiveAttributeModifier> GetAllActiveModifiers()
    {
        if (_activeModifiersByHandle.Count == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        var list = new List<ActiveAttributeModifier>(_activeModifiersByHandle.Count);
        foreach (var slot in _activeModifiersByHandle.Values)
        {
            list.Add(slot.ActiveModifier);
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return Array.AsReadOnly(list.ToArray());
    }

    public IReadOnlyList<ActiveAttributeModifier> GetModifiersBySource(GrantSource source)
    {
        if (!source.IsValid || _activeModifiersByHandle.Count == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        var list = new List<ActiveAttributeModifier>();
        foreach (var slot in _activeModifiersByHandle.Values)
        {
            if (slot.ActiveModifier.Source == source)
            {
                list.Add(slot.ActiveModifier);
            }
        }

        if (list.Count == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return Array.AsReadOnly(list.ToArray());
    }

    public IReadOnlyList<ActiveAttributeModifier> GetModifiersByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || _activeModifiersByHandle.Count == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        var list = new List<ActiveAttributeModifier>();
        foreach (var slot in _activeModifiersByHandle.Values)
        {
            if (string.Equals(slot.ActiveModifier.Source.Category, category, StringComparison.Ordinal))
            {
                list.Add(slot.ActiveModifier);
            }
        }

        if (list.Count == 0)
        {
            return ReadOnlyCollection<ActiveAttributeModifier>.Empty;
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return Array.AsReadOnly(list.ToArray());
    }

    public GasResult SetBaseValue(string attributeId, double value)
        => SetBaseValueCore(attributeId, value, triggerSource: null);

    public GasResult SetBaseValue(string attributeId, double value, GrantSource triggerSource)
    {
        if (!triggerSource.IsValid)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        return SetBaseValueCore(attributeId, value, triggerSource);
    }

    private GasResult SetBaseValueCore(string attributeId, double value, GrantSource? triggerSource)
    {
        if (!Definition.TryGetIndex(attributeId, out var index))
        {
            return GasResult.Failure(
                GasFailureReason.UnknownAttribute,
                $"Attribute '{attributeId}' is not declared in this AttributeSet.");
        }

        if (!double.IsFinite(value))
        {
            return GasResult.Failure(
                GasFailureReason.InvalidValue,
                $"Base value for attribute '{Definition.GetDefinitionByIndex(index).AttributeId}' must be finite.");
        }

        var normalized = AttributeDefinition.NormalizeZero(value);
        if (_deferRecalculation)
        {
            _baseValues[index] = normalized;
            return GasResult.Success();
        }

        var oldRootBase = _baseValues[index];
        var oldRootCurrent = _currentValues[index];
        List<AttributeChangeCandidate>? changes = null;

        ExecuteWithClampRollback(() =>
        {
            _baseValues[index] = normalized;
            RecalculateFromSingleIndex(
                index,
                oldRootBase,
                oldRootCurrent,
                AttributeChangeReason.BaseValueChanged,
                ref changes);
        });

        PublishChanges(changes, triggerSource);
        return GasResult.Success();
    }

    public GrantResult AddModifier(AttributeModifier modifier, GrantSource source)
    {
        if (!source.IsValid)
        {
            return GrantResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (!modifier.IsValid)
        {
            return GrantResult.Failure(
                GasFailureReason.InvalidValue,
                "AttributeModifier is uninitialized or contains invalid values.");
        }

        if (!Definition.TryGetIndex(modifier.AttributeId, out var index))
        {
            return GrantResult.Failure(
                GasFailureReason.UnknownAttribute,
                $"Attribute '{modifier.AttributeId}' is not declared in this AttributeSet.");
        }

        return AddModifierCore(index, modifier.Operation, modifier.Magnitude, modifier.Priority, source);
    }

    public GrantResult AddModifier(
        string attributeId,
        AttributeModifierOp operation,
        double magnitude,
        GrantSource source,
        int priority = 0)
    {
        if (!source.IsValid)
        {
            return GrantResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (!Definition.TryGetIndex(attributeId, out var index))
        {
            return GrantResult.Failure(
                GasFailureReason.UnknownAttribute,
                $"Attribute '{attributeId}' is not declared in this AttributeSet.");
        }

        if (!Enum.IsDefined(operation))
        {
            return GrantResult.Failure(
                GasFailureReason.InvalidValue,
                "Modifier operation must be a defined AttributeModifierOp.");
        }

        if (!double.IsFinite(magnitude))
        {
            return GrantResult.Failure(
                GasFailureReason.InvalidValue,
                $"Modifier magnitude for attribute '{Definition.GetDefinitionByIndex(index).AttributeId}' must be finite.");
        }

        return AddModifierCore(index, operation, magnitude, priority, source);
    }

    public GasResult RevokeModifier(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidHandle,
                "GrantHandle is invalid.");
        }

        if (!_activeModifiersByHandle.TryGetValue(handle, out var slot))
        {
            return _revokedHandles.Contains(handle)
                ? GasResult.Failure(
                    GasFailureReason.AlreadyRevoked,
                    $"GrantHandle {handle} has already been revoked.")
                : GasResult.Failure(
                    GasFailureReason.InvalidHandle,
                    $"GrantHandle {handle} does not belong to an active modifier in this AttributeSet.");
        }

        if (slot.Origin != GasGrantOrigin.Direct)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidHandle,
                $"GrantHandle {handle} is managed internally and cannot be revoked directly.");
        }

        if (_deferRecalculation)
        {
            RemoveModifierFromTables(handle, slot);
            _revokedHandles.Add(handle);
            return GasResult.Success();
        }

        var oldRootBase = _baseValues[slot.AttributeIndex];
        var oldRootCurrent = _currentValues[slot.AttributeIndex];
        List<AttributeChangeCandidate>? changes = null;

        ExecuteWithClampRollback(
            () =>
            {
                RemoveModifierFromTables(handle, slot);
                _revokedHandles.Add(handle);
                RecalculateFromSingleIndex(
                    slot.AttributeIndex,
                    oldRootBase,
                    oldRootCurrent,
                    AttributeChangeReason.ModifierRevoked,
                    ref changes);
            },
            () =>
            {
                _revokedHandles.Remove(handle);
                InsertModifierIntoTables(slot.AttributeIndex, slot.ActiveModifier, slot.Origin);
            });

        PublishChanges(changes, slot.ActiveModifier.Source);
        return GasResult.Success();
    }

    public AttributeRevocationResult RevokeBySource(GrantSource source)
    {
        if (!source.IsValid)
        {
            return AttributeRevocationResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        List<ModifierSlot>? toRevoke = null;
        foreach (var slot in _activeModifiersByHandle.Values)
        {
            if (slot.Origin == GasGrantOrigin.Direct && slot.ActiveModifier.Source == source)
            {
                toRevoke ??= [];
                toRevoke.Add(slot);
            }
        }

        if (toRevoke is null || toRevoke.Count == 0)
        {
            return AttributeRevocationResult.Success([]);
        }

        toRevoke.Sort(static (left, right) => left.ActiveModifier.Handle.CompareTo(right.ActiveModifier.Handle));

        var revokedHandles = new GrantHandle[toRevoke.Count];
        if (_deferRecalculation)
        {
            for (var i = 0; i < toRevoke.Count; i++)
            {
                var slot = toRevoke[i];
                var handle = slot.ActiveModifier.Handle;
                revokedHandles[i] = handle;
                RemoveModifierFromTables(handle, slot);
                _revokedHandles.Add(handle);
            }

            return AttributeRevocationResult.Success(revokedHandles);
        }

        var dirty = new bool[Definition.Count];
        var isDirect = new bool[Definition.Count];
        List<AttributeChangeCandidate>? changes = null;

        ExecuteWithClampRollback(
            () =>
            {
                for (var i = 0; i < toRevoke.Count; i++)
                {
                    var slot = toRevoke[i];
                    var handle = slot.ActiveModifier.Handle;
                    revokedHandles[i] = handle;
                    RemoveModifierFromTables(handle, slot);
                    _revokedHandles.Add(handle);
                    dirty[slot.AttributeIndex] = true;
                    isDirect[slot.AttributeIndex] = true;
                }

                RecalculateDirtyAttributes(dirty, isDirect, AttributeChangeReason.SourceRevoked, ref changes);
            },
            () =>
            {
                for (var i = 0; i < toRevoke.Count; i++)
                {
                    var slot = toRevoke[i];
                    _revokedHandles.Remove(slot.ActiveModifier.Handle);
                    InsertModifierIntoTables(slot.AttributeIndex, slot.ActiveModifier, slot.Origin);
                }
            });

        PublishChanges(changes, source);
        return AttributeRevocationResult.Success(revokedHandles);
    }

    internal GasResult ApplyBaseValueChanges(
        ReadOnlySpan<ResolvedBaseValueChange> baseValueChanges,
        GrantSource triggerSource)
    {
        if (!triggerSource.IsValid)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (baseValueChanges.IsEmpty)
        {
            return GasResult.Success();
        }

        var indexedChanges = new (int Index, ResolvedBaseValueChange Change)[baseValueChanges.Length];
        for (var i = 0; i < baseValueChanges.Length; i++)
        {
            var change = baseValueChanges[i];
            if (!change.IsValid)
            {
                return GasResult.Failure(
                    GasFailureReason.InvalidValue,
                    "ResolvedBaseValueChange must contain a valid attribute id, operation, and finite magnitude.");
            }

            if (!Definition.TryGetIndex(change.AttributeId, out var index))
            {
                return GasResult.Failure(
                    GasFailureReason.UnknownAttribute,
                    $"Attribute '{change.AttributeId}' is not declared in this AttributeSet.");
            }

            indexedChanges[i] = (index, change);
        }

        if (_deferRecalculation)
        {
            for (var i = 0; i < indexedChanges.Length; i++)
            {
                var (idx, change) = indexedChanges[i];
                _baseValues[idx] = ComputeModifiedBaseValue(_baseValues[idx], change);
            }

            return GasResult.Success();
        }

        var oldBase = (double[])_baseValues.Clone();
        var oldCurrent = (double[])_currentValues.Clone();
        var dirty = new bool[Definition.Count];
        var isDirect = new bool[Definition.Count];
        List<AttributeChangeCandidate>? changes = null;

        ExecuteWithClampRollback(() =>
        {
            for (var i = 0; i < indexedChanges.Length; i++)
            {
                var (idx, change) = indexedChanges[i];
                _baseValues[idx] = ComputeModifiedBaseValue(_baseValues[idx], change);
                dirty[idx] = true;
                isDirect[idx] = true;
            }

            RecalculateDirtyAttributes(dirty);
            CollectNetChanges(oldBase, oldCurrent, isDirect, AttributeChangeReason.BaseValueChanged, ref changes);
        });

        PublishChanges(changes, triggerSource);
        return GasResult.Success();
    }

    internal GasResult ApplyDerivedModifierDelta(
        ReadOnlySpan<GrantHandle> handlesToRemove,
        ReadOnlySpan<DerivedModifierMount> modifiersToAdd,
        GrantSource? triggerSource,
        out GrantHandle[] addedHandles,
        ReadOnlySpan<ResolvedBaseValueChange> postMountBaseValueChanges = default)
    {
        addedHandles = [];

        var slotsToRemove = handlesToRemove.IsEmpty ? [] : new ModifierSlot[handlesToRemove.Length];
        for (var i = 0; i < handlesToRemove.Length; i++)
        {
            var handle = handlesToRemove[i];
            if (!handle.IsValid || !_activeModifiersByHandle.TryGetValue(handle, out var slot) || slot.Origin != GasGrantOrigin.Derived)
            {
                return GasResult.Failure(
                    GasFailureReason.InvalidHandle,
                    $"GrantHandle {handle} does not belong to an active derived modifier in this AttributeSet.");
            }

            slotsToRemove[i] = slot;
        }

        var addIndices = modifiersToAdd.IsEmpty ? [] : new int[modifiersToAdd.Length];
        for (var i = 0; i < modifiersToAdd.Length; i++)
        {
            var mount = modifiersToAdd[i];
            if (!mount.Source.IsValid)
            {
                return GasResult.Failure(
                    GasFailureReason.InvalidSource,
                    "GrantSource must have a valid non-whitespace id.");
            }

            if (!mount.Modifier.IsValid)
            {
                return GasResult.Failure(
                    GasFailureReason.InvalidValue,
                    "AttributeModifier is uninitialized or contains invalid values.");
            }

            if (!Definition.TryGetIndex(mount.Modifier.AttributeId, out var index))
            {
                return GasResult.Failure(
                    GasFailureReason.UnknownAttribute,
                    $"Attribute '{mount.Modifier.AttributeId}' is not declared in this AttributeSet.");
            }

            addIndices[i] = index;
        }

        var indexedBaseChanges = postMountBaseValueChanges.IsEmpty
            ? []
            : new (int Index, ResolvedBaseValueChange Change)[postMountBaseValueChanges.Length];
        for (var i = 0; i < postMountBaseValueChanges.Length; i++)
        {
            var change = postMountBaseValueChanges[i];
            if (!change.IsValid)
            {
                return GasResult.Failure(
                    GasFailureReason.InvalidValue,
                    "ResolvedBaseValueChange must contain a valid attribute id, operation, and finite magnitude.");
            }

            if (!Definition.TryGetIndex(change.AttributeId, out var index))
            {
                return GasResult.Failure(
                    GasFailureReason.UnknownAttribute,
                    $"Attribute '{change.AttributeId}' is not declared in this AttributeSet.");
            }

            indexedBaseChanges[i] = (index, change);
        }

        if (slotsToRemove.Length == 0 && modifiersToAdd.Length == 0 && indexedBaseChanges.Length == 0)
        {
            return GasResult.Success();
        }

        var addedSlots = modifiersToAdd.IsEmpty ? [] : new ModifierSlot[modifiersToAdd.Length];
        var allocatedHandles = modifiersToAdd.IsEmpty ? [] : new GrantHandle[modifiersToAdd.Length];
        for (var i = 0; i < modifiersToAdd.Length; i++)
        {
            var mount = modifiersToAdd[i];
            var idx = addIndices[i];
            var canonicalId = Definition.GetDefinitionByIndex(idx).AttributeId;
            var canonicalModifier = new AttributeModifier(
                canonicalId,
                mount.Modifier.Operation,
                mount.Modifier.Magnitude,
                mount.Modifier.Priority);
            var handle = _handleGenerator.Next();
            allocatedHandles[i] = handle;
            addedSlots[i] = new ModifierSlot(
                idx,
                new ActiveAttributeModifier(handle, mount.Source, canonicalModifier),
                GasGrantOrigin.Derived);
        }

        if (_deferRecalculation)
        {
            for (var i = 0; i < slotsToRemove.Length; i++)
            {
                var slot = slotsToRemove[i];
                RemoveModifierFromTables(slot.ActiveModifier.Handle, slot);
            }

            for (var i = 0; i < addedSlots.Length; i++)
            {
                var slot = addedSlots[i];
                InsertModifierIntoTables(slot.AttributeIndex, slot.ActiveModifier, GasGrantOrigin.Derived);
            }

            for (var i = 0; i < indexedBaseChanges.Length; i++)
            {
                var (idx, change) = indexedBaseChanges[i];
                _baseValues[idx] = ComputeModifiedBaseValue(_baseValues[idx], change);
            }

            addedHandles = allocatedHandles;
            return GasResult.Success();
        }

        var oldBase = (double[])_baseValues.Clone();
        var oldCurrent = (double[])_currentValues.Clone();
        var modifierDirect = new bool[Definition.Count];
        var baseDirect = new bool[Definition.Count];
        List<AttributeChangeCandidate>? changes = null;

        var removedCount = 0;
        var addedCount = 0;

        ExecuteWithClampRollback(
            () =>
            {
                if (slotsToRemove.Length > 0 || addedSlots.Length > 0)
                {
                    var dirtyModifiers = new bool[Definition.Count];
                    for (var i = 0; i < slotsToRemove.Length; i++)
                    {
                        var slot = slotsToRemove[i];
                        RemoveModifierFromTables(slot.ActiveModifier.Handle, slot);
                        removedCount++;
                        dirtyModifiers[slot.AttributeIndex] = true;
                        modifierDirect[slot.AttributeIndex] = true;
                    }

                    for (var i = 0; i < addedSlots.Length; i++)
                    {
                        var slot = addedSlots[i];
                        InsertModifierIntoTables(slot.AttributeIndex, slot.ActiveModifier, GasGrantOrigin.Derived);
                        addedCount++;
                        dirtyModifiers[slot.AttributeIndex] = true;
                        modifierDirect[slot.AttributeIndex] = true;
                    }

                    RecalculateDirtyAttributes(dirtyModifiers);
                }

                if (indexedBaseChanges.Length > 0)
                {
                    var dirtyBase = new bool[Definition.Count];
                    for (var i = 0; i < indexedBaseChanges.Length; i++)
                    {
                        var (idx, change) = indexedBaseChanges[i];
                        _baseValues[idx] = ComputeModifiedBaseValue(_baseValues[idx], change);
                        dirtyBase[idx] = true;
                        baseDirect[idx] = true;
                    }

                    RecalculateDirtyAttributes(dirtyBase);
                }

                var primaryModifierReason = addedSlots.Length > 0
                    ? AttributeChangeReason.ModifierAdded
                    : AttributeChangeReason.ModifierRevoked;
                CollectNetDeltaChanges(oldBase, oldCurrent, modifierDirect, baseDirect, primaryModifierReason, ref changes);
            },
            () =>
            {
                for (var i = addedCount - 1; i >= 0; i--)
                {
                    var slot = addedSlots[i];
                    RemoveModifierFromTables(slot.ActiveModifier.Handle, slot);
                }

                for (var i = removedCount - 1; i >= 0; i--)
                {
                    var slot = slotsToRemove[i];
                    InsertModifierIntoTables(slot.AttributeIndex, slot.ActiveModifier, slot.Origin);
                }
            });

        addedHandles = allocatedHandles;
        PublishChanges(changes, triggerSource);
        return GasResult.Success();
    }

    private GrantResult AddModifierCore(
        int attributeIndex,
        AttributeModifierOp operation,
        double magnitude,
        int priority,
        GrantSource source)
    {
        var canonicalId = Definition.GetDefinitionByIndex(attributeIndex).AttributeId;
        var canonicalModifier = new AttributeModifier(canonicalId, operation, magnitude, priority);
        var handle = _handleGenerator.Next();
        var active = new ActiveAttributeModifier(handle, source, canonicalModifier);
        if (_deferRecalculation)
        {
            InsertModifierIntoTables(attributeIndex, active, GasGrantOrigin.Direct);
            return GrantResult.Success(handle);
        }

        var oldRootBase = _baseValues[attributeIndex];
        var oldRootCurrent = _currentValues[attributeIndex];
        List<AttributeChangeCandidate>? changes = null;

        ExecuteWithClampRollback(
            () =>
            {
                InsertModifierIntoTables(attributeIndex, active, GasGrantOrigin.Direct);
                RecalculateFromSingleIndex(
                    attributeIndex,
                    oldRootBase,
                    oldRootCurrent,
                    AttributeChangeReason.ModifierAdded,
                    ref changes);
            },
            () => RemoveModifierFromTables(handle, new ModifierSlot(attributeIndex, active, GasGrantOrigin.Direct)));

        PublishChanges(changes, source);
        return GrantResult.Success(handle);
    }

    private void ExecuteWithClampRollback(Action mutateAndRecalculate, Action? rollbackExtraState = null)
    {
        if (_clampPolicy is null)
        {
            mutateAndRecalculate();
            return;
        }

        var savedBase = (double[])_baseValues.Clone();
        var savedCurrent = (double[])_currentValues.Clone();
        var committed = false;
        try
        {
            mutateAndRecalculate();
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                rollbackExtraState?.Invoke();
                Array.Copy(savedBase, _baseValues, savedBase.Length);
                Array.Copy(savedCurrent, _currentValues, savedCurrent.Length);
            }
        }
    }

    private void InitializeValues()
    {
        var topo = Definition.GetTopologicalOrderIndices();
        for (var i = 0; i < topo.Length; i++)
        {
            var index = topo[i];
            var def = Definition.GetDefinitionByIndex(index);
            var baseValue = def.DefaultBaseValue;

            if (def.ClampBaseValue)
            {
                baseValue = ApplyClamps(index, AttributeClampTarget.BaseValue, baseValue, baseValue);
            }

            _baseValues[index] = baseValue;
            _currentValues[index] = ApplyClamps(index, AttributeClampTarget.CurrentValue, baseValue, baseValue);
        }
    }

    private void RecalculateFromSingleIndex(
        int rootIndex,
        double oldRootBase,
        double oldRootCurrent,
        AttributeChangeReason primaryReason,
        ref List<AttributeChangeCandidate>? changes)
    {
        if (Definition.GetDirectDependentIndices(rootIndex).IsEmpty)
        {
            RecalculateSingleIndex(rootIndex);
            if (_baseValues[rootIndex] != oldRootBase || _currentValues[rootIndex] != oldRootCurrent)
            {
                changes ??= new List<AttributeChangeCandidate>(1);
                changes.Add(new AttributeChangeCandidate(rootIndex, oldRootBase, oldRootCurrent, primaryReason));
            }

            return;
        }

        var dirty = new bool[Definition.Count];
        var isDirect = new bool[Definition.Count];
        dirty[rootIndex] = true;
        isDirect[rootIndex] = true;
        RecalculateDirtyAttributes(dirty, isDirect, primaryReason, ref changes, rootIndex, oldRootBase, oldRootCurrent);
    }

    private void RecalculateDirtyAttributes(
        bool[] dirty,
        bool[] isDirect,
        AttributeChangeReason primaryReason,
        ref List<AttributeChangeCandidate>? changes,
        int overrideOldIndex = -1,
        double overrideOldBase = 0.0,
        double overrideOldCurrent = 0.0)
    {
        var topo = Definition.GetTopologicalOrderIndices();
        for (var i = 0; i < topo.Length; i++)
        {
            var index = topo[i];
            if (!dirty[index])
            {
                continue;
            }

            var oldBase = index == overrideOldIndex ? overrideOldBase : _baseValues[index];
            var oldCurrent = index == overrideOldIndex ? overrideOldCurrent : _currentValues[index];
            var currentChanged = RecalculateSingleIndex(index);

            if (_baseValues[index] != oldBase || _currentValues[index] != oldCurrent)
            {
                var reason = isDirect[index] ? primaryReason : AttributeChangeReason.DynamicBoundChanged;
                changes ??= [];
                changes.Add(new AttributeChangeCandidate(index, oldBase, oldCurrent, reason));
            }

            if (!currentChanged)
            {
                continue;
            }

            var dependents = Definition.GetDirectDependentIndices(index);
            for (var d = 0; d < dependents.Length; d++)
            {
                dirty[dependents[d]] = true;
            }
        }
    }

    private bool RecalculateSingleIndex(int index)
    {
        var def = Definition.GetDefinitionByIndex(index);
        var baseValue = _baseValues[index];
        if (def.ClampBaseValue)
        {
            baseValue = ApplyClamps(index, AttributeClampTarget.BaseValue, baseValue, baseValue);
            _baseValues[index] = baseValue;
        }

        var previousCurrent = _currentValues[index];
        var rawValue = EvaluateModifiers(index, baseValue, out _, out _, out _);
        var nextCurrent = ApplyClamps(index, AttributeClampTarget.CurrentValue, rawValue, baseValue);
        _currentValues[index] = nextCurrent;

        return !nextCurrent.Equals(previousCurrent);
    }

    private double EvaluateModifiers(
        int index,
        double baseValue,
        out double addSum,
        out double multiplySum,
        out ActiveAttributeModifier? winningOverride)
    {
        var modifiers = _modifiersByAttribute[index];
        addSum = 0.0;
        multiplySum = 0.0;
        winningOverride = null;

        for (var i = 0; i < modifiers.Count; i++)
        {
            var active = modifiers[i];
            var modifier = active.Modifier;
            switch (modifier.Operation)
            {
                case AttributeModifierOp.Add:
                    addSum += modifier.Magnitude;
                    break;
                case AttributeModifierOp.Multiply:
                    multiplySum += modifier.Magnitude;
                    break;
                case AttributeModifierOp.Override:
                    if (!winningOverride.HasValue ||
                        modifier.Priority > winningOverride.Value.Modifier.Priority ||
                        (modifier.Priority == winningOverride.Value.Modifier.Priority &&
                         active.Handle > winningOverride.Value.Handle))
                    {
                        winningOverride = active;
                    }

                    break;
            }
        }

        addSum = AttributeDefinition.NormalizeZero(SaturateFinite(addSum));
        multiplySum = AttributeDefinition.NormalizeZero(SaturateFinite(multiplySum));

        double rawValue;
        if (winningOverride.HasValue)
        {
            rawValue = winningOverride.Value.Modifier.Magnitude;
        }
        else
        {
            var summedBase = SaturateFinite(baseValue + addSum);
            var factor = SaturateFinite(1.0 + multiplySum);
            rawValue = SaturateFinite(summedBase * factor);
        }

        return AttributeDefinition.NormalizeZero(rawValue);
    }

    private static double SaturateFinite(double value)
    {
        if (double.IsPositiveInfinity(value))
        {
            return double.MaxValue;
        }

        if (double.IsNegativeInfinity(value))
        {
            return double.MinValue;
        }

        return value;
    }

    private double ApplyClamps(
        int index,
        AttributeClampTarget target,
        double rawValue,
        double baseValue)
    {
        var def = Definition.GetDefinitionByIndex(index);
        var value = rawValue;

        if (def.MinValue.HasValue && value < def.MinValue.Value)
        {
            value = def.MinValue.Value;
        }

        if (def.MaxValue.HasValue && value > def.MaxValue.Value)
        {
            value = def.MaxValue.Value;
        }

        var maxIndex = Definition.GetMaxAttributeIndex(index);
        if (maxIndex >= 0)
        {
            var dynamicMax = _currentValues[maxIndex];
            if (value > dynamicMax)
            {
                value = dynamicMax;
            }
        }

        value = AttributeDefinition.NormalizeZero(value);

        if (_clampPolicy is not null)
        {
            var context = new AttributeClampContext(def, target, rawValue, value, baseValue, this);
            value = _clampPolicy.Clamp(in context);
            if (!double.IsFinite(value))
            {
                throw new InvalidOperationException(
                    $"IAttributeClampPolicy returned non-finite value ({value}) for attribute '{def.AttributeId}' ({target}).");
            }

            value = AttributeDefinition.NormalizeZero(value);
        }

        return value;
    }

    private void RecalculateDirtyAttributes(bool[] dirty)
    {
        var topo = Definition.GetTopologicalOrderIndices();
        for (var i = 0; i < topo.Length; i++)
        {
            var index = topo[i];
            if (!dirty[index])
            {
                continue;
            }

            if (!RecalculateSingleIndex(index))
            {
                continue;
            }

            var dependents = Definition.GetDirectDependentIndices(index);
            for (var d = 0; d < dependents.Length; d++)
            {
                dirty[dependents[d]] = true;
            }
        }
    }

    private void CollectNetChanges(
        double[] oldBase,
        double[] oldCurrent,
        bool[] isDirect,
        AttributeChangeReason primaryReason,
        ref List<AttributeChangeCandidate>? changes)
    {
        var topo = Definition.GetTopologicalOrderIndices();
        for (var i = 0; i < topo.Length; i++)
        {
            var index = topo[i];
            if (_baseValues[index] == oldBase[index] && _currentValues[index] == oldCurrent[index])
            {
                continue;
            }

            var reason = isDirect[index] ? primaryReason : AttributeChangeReason.DynamicBoundChanged;
            changes ??= [];
            changes.Add(new AttributeChangeCandidate(index, oldBase[index], oldCurrent[index], reason));
        }
    }

    private void CollectNetDeltaChanges(
        double[] oldBase,
        double[] oldCurrent,
        bool[] modifierDirect,
        bool[] baseDirect,
        AttributeChangeReason primaryModifierReason,
        ref List<AttributeChangeCandidate>? changes)
    {
        var topo = Definition.GetTopologicalOrderIndices();
        for (var i = 0; i < topo.Length; i++)
        {
            var index = topo[i];
            if (_baseValues[index] == oldBase[index] && _currentValues[index] == oldCurrent[index])
            {
                continue;
            }

            var reason = baseDirect[index]
                ? AttributeChangeReason.BaseValueChanged
                : modifierDirect[index]
                    ? primaryModifierReason
                    : AttributeChangeReason.DynamicBoundChanged;
            changes ??= [];
            changes.Add(new AttributeChangeCandidate(index, oldBase[index], oldCurrent[index], reason));
        }
    }

    private static double ComputeModifiedBaseValue(double currentBase, ResolvedBaseValueChange change)
    {
        var next = change.Operation switch
        {
            AttributeModifierOp.Add => SaturateFinite(currentBase + change.Magnitude),
            AttributeModifierOp.Multiply => SaturateFinite(currentBase * SaturateFinite(1.0 + change.Magnitude)),
            AttributeModifierOp.Override => change.Magnitude,
            _ => throw new ArgumentOutOfRangeException(nameof(change), change.Operation, "Unsupported AttributeModifierOp."),
        };

        return AttributeDefinition.NormalizeZero(next);
    }

    private void InsertModifierIntoTables(int attributeIndex, ActiveAttributeModifier active, GasGrantOrigin origin)
    {
        _activeModifiersByHandle.Add(active.Handle, new ModifierSlot(attributeIndex, active, origin));
        if (origin == GasGrantOrigin.Direct)
        {
            _directModifierCount++;
        }

        var list = _modifiersByAttribute[attributeIndex];
        var insertAt = list.Count;
        while (insertAt > 0 && list[insertAt - 1].Handle > active.Handle)
        {
            insertAt--;
        }

        list.Insert(insertAt, active);
    }

    private void RemoveModifierFromTables(GrantHandle handle, ModifierSlot slot)
    {
        if (_activeModifiersByHandle.Remove(handle) && slot.Origin == GasGrantOrigin.Direct)
        {
            _directModifierCount--;
        }

        var list = _modifiersByAttribute[slot.AttributeIndex];
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Handle == handle)
            {
                list.RemoveAt(i);
                return;
            }
        }
    }

    private void PublishChanges(List<AttributeChangeCandidate>? changes, GrantSource? triggerSource)
    {
        if (changes is null || changes.Count == 0)
        {
            return;
        }

        if (_batchDepth > 0)
        {
            for (var i = 0; i < changes.Count; i++)
            {
                var candidate = changes[i];
                RecordBatchTouch(candidate.Index, candidate.OldBaseValue, candidate.OldCurrentValue, triggerSource);
            }

            return;
        }

        var items = new GasDispatchItem[changes.Count];
        for (var i = 0; i < changes.Count; i++)
        {
            var candidate = changes[i];
            var attributeId = Definition.GetDefinitionByIndex(candidate.Index).AttributeId;
            var changedEvent = new AttributeChangedEvent(
                attributeId,
                candidate.OldBaseValue,
                _baseValues[candidate.Index],
                candidate.OldCurrentValue,
                _currentValues[candidate.Index],
                triggerSource,
                candidate.Reason);
            items[i] = new GasDispatchItem(attributeId, () => _eventHub.Publish(changedEvent));
        }

        _dispatchCoordinator.EnqueueAndDrain(items);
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

        if (_batchTouchedCount == 0)
        {
            return;
        }

        var items = new List<GasDispatchItem>(_batchTouchedCount);
        CollectPendingBatchDispatchItems(items);
        if (items.Count > 0)
        {
            _dispatchCoordinator.EnqueueAndDrain(items);
        }
    }

    private void CollectPendingBatchDispatchItems(List<GasDispatchItem> destination)
    {
        if (_batchTouchedCount == 0 || _batchSnapshots is null)
        {
            return;
        }

        var snapshots = _batchSnapshots;
        _batchTouchedCount = 0;

        for (var index = 0; index < snapshots.Length; index++)
        {
            if (!snapshots[index].IsTouched)
            {
                continue;
            }

            var snapshot = snapshots[index];
            snapshots[index] = default;

            var finalBase = _baseValues[index];
            var finalCurrent = _currentValues[index];
            if (snapshot.InitialBaseValue == finalBase && snapshot.InitialCurrentValue == finalCurrent)
            {
                continue;
            }

            var attributeId = Definition.GetDefinitionByIndex(index).AttributeId;
            var triggerSource = snapshot.HasMultipleSources ? (GrantSource?)null : snapshot.SingleSource;
            var changedEvent = new AttributeChangedEvent(
                attributeId,
                snapshot.InitialBaseValue,
                finalBase,
                snapshot.InitialCurrentValue,
                finalCurrent,
                triggerSource,
                AttributeChangeReason.BatchCommitted);
            destination.Add(new GasDispatchItem(attributeId, () => _eventHub.Publish(changedEvent)));
        }
    }

    private void RecordBatchTouch(int index, double oldBaseValue, double oldCurrentValue, GrantSource? source)
    {
        _batchSnapshots ??= new BatchAttributeSnapshot[Definition.Count];
        ref var snapshot = ref _batchSnapshots[index];

        if (!snapshot.IsTouched)
        {
            snapshot.IsTouched = true;
            snapshot.InitialBaseValue = oldBaseValue;
            snapshot.InitialCurrentValue = oldCurrentValue;
            snapshot.SingleSource = source;
            snapshot.HasMultipleSources = false;
            _batchTouchedCount++;
            return;
        }

        if (!snapshot.HasMultipleSources && snapshot.SingleSource != source)
        {
            snapshot.HasMultipleSources = true;
            snapshot.SingleSource = null;
        }
    }

    private static AttributeSetDefinition ValidateDefinition(AttributeSetDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition;
    }

    internal RestoreRollbackState CaptureRollbackState()
    {
        var modifiersByAttrCopy = new List<ActiveAttributeModifier>[_modifiersByAttribute.Length];
        for (var i = 0; i < _modifiersByAttribute.Length; i++)
        {
            modifiersByAttrCopy[i] = new List<ActiveAttributeModifier>(_modifiersByAttribute[i]);
        }

        return new RestoreRollbackState(
            (double[])_baseValues.Clone(),
            (double[])_currentValues.Clone(),
            modifiersByAttrCopy,
            new Dictionary<GrantHandle, ModifierSlot>(_activeModifiersByHandle),
            new HashSet<GrantHandle>(_revokedHandles),
            _directModifierCount,
            _batchSnapshots is null ? null : (BatchAttributeSnapshot[])_batchSnapshots.Clone(),
            _batchTouchedCount,
            _deferRecalculation);
    }

    internal void ApplyRollbackState(RestoreRollbackState rollback)
    {
        Array.Copy(rollback.BaseValues, _baseValues, _baseValues.Length);
        Array.Copy(rollback.CurrentValues, _currentValues, _currentValues.Length);

        for (var i = 0; i < _modifiersByAttribute.Length; i++)
        {
            _modifiersByAttribute[i].Clear();
            _modifiersByAttribute[i].AddRange(rollback.ModifiersByAttribute[i]);
        }

        _activeModifiersByHandle.Clear();
        foreach (var pair in rollback.ActiveModifiersByHandle)
        {
            _activeModifiersByHandle.Add(pair.Key, pair.Value);
        }

        _revokedHandles.Clear();
        foreach (var handle in rollback.RevokedHandles)
        {
            _revokedHandles.Add(handle);
        }

        _directModifierCount = rollback.DirectModifierCount;
        _batchSnapshots = rollback.BatchSnapshots is null
            ? null
            : (BatchAttributeSnapshot[])rollback.BatchSnapshots.Clone();
        _batchTouchedCount = rollback.BatchTouchedCount;
        _deferRecalculation = rollback.DeferRecalculation;
    }

    internal void BeginDeferredRestore(
        double[] plannedBaseValues,
        ReadOnlySpan<DirectModifierRestoreItem> directModifiers)
    {
        for (var i = 0; i < _baseValues.Length; i++)
        {
            RecordBatchTouch(i, _baseValues[i], _currentValues[i], source: null);
        }

        _activeModifiersByHandle.Clear();
        for (var i = 0; i < _modifiersByAttribute.Length; i++)
        {
            _modifiersByAttribute[i].Clear();
        }

        _revokedHandles.Clear();
        _directModifierCount = 0;

        Array.Copy(plannedBaseValues, _baseValues, _baseValues.Length);

        for (var i = 0; i < directModifiers.Length; i++)
        {
            var item = directModifiers[i];
            var handle = _handleGenerator.Next();
            var active = new ActiveAttributeModifier(handle, item.Source, item.CanonicalModifier);
            InsertModifierIntoTables(item.AttributeIndex, active, GasGrantOrigin.Direct);
        }

        _deferRecalculation = true;
    }

    internal void EndDeferredRecalculationAndFlush()
    {
        _deferRecalculation = false;

        var topo = Definition.GetTopologicalOrderIndices();
        for (var i = 0; i < topo.Length; i++)
        {
            RecalculateSingleIndex(topo[i]);
        }
    }

    internal readonly record struct DirectModifierRestoreItem(
        int AttributeIndex,
        AttributeModifier CanonicalModifier,
        GrantSource Source);

    internal sealed class RestoreRollbackState
    {
        internal RestoreRollbackState(
            double[] baseValues,
            double[] currentValues,
            List<ActiveAttributeModifier>[] modifiersByAttribute,
            Dictionary<GrantHandle, ModifierSlot> activeModifiersByHandle,
            HashSet<GrantHandle> revokedHandles,
            int directModifierCount,
            BatchAttributeSnapshot[]? batchSnapshots,
            int batchTouchedCount,
            bool deferRecalculation)
        {
            BaseValues = baseValues;
            CurrentValues = currentValues;
            ModifiersByAttribute = modifiersByAttribute;
            ActiveModifiersByHandle = activeModifiersByHandle;
            RevokedHandles = revokedHandles;
            DirectModifierCount = directModifierCount;
            BatchSnapshots = batchSnapshots;
            BatchTouchedCount = batchTouchedCount;
            DeferRecalculation = deferRecalculation;
        }

        internal double[] BaseValues { get; }
        internal double[] CurrentValues { get; }
        internal List<ActiveAttributeModifier>[] ModifiersByAttribute { get; }
        internal Dictionary<GrantHandle, ModifierSlot> ActiveModifiersByHandle { get; }
        internal HashSet<GrantHandle> RevokedHandles { get; }
        internal int DirectModifierCount { get; }
        internal BatchAttributeSnapshot[]? BatchSnapshots { get; }
        internal int BatchTouchedCount { get; }
        internal bool DeferRecalculation { get; }
    }

    internal readonly record struct DerivedModifierMount(AttributeModifier Modifier, GrantSource Source);

    internal readonly record struct ModifierSlot(
        int AttributeIndex,
        ActiveAttributeModifier ActiveModifier,
        GasGrantOrigin Origin);

    private readonly record struct AttributeChangeCandidate(
        int Index,
        double OldBaseValue,
        double OldCurrentValue,
        AttributeChangeReason Reason);

    internal struct BatchAttributeSnapshot
    {
        public bool IsTouched;
        public double InitialBaseValue;
        public double InitialCurrentValue;
        public GrantSource? SingleSource;
        public bool HasMultipleSources;
    }
}