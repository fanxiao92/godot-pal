namespace Pal.Gameplay.GAS;

/// <summary>
/// Standalone mutable runtime attribute container backed by a shared immutable
/// <see cref="AttributeSetDefinition"/>. Maintains IEEE-754 <see cref="double"/> separation between
/// <c>BaseValue</c> and derived <c>CurrentValue</c>, deterministic three-operation modifier aggregation
/// (<c>Add</c>, additive percentage <c>Multiply</c>, priority/handle <c>Override</c>), static and
/// dynamic upper-bound clamping with topological propagation, and provenance tracking.
/// </summary>
public sealed class AttributeSet : IReadOnlyAttributeSet
{
    private readonly IAttributeClampPolicy? _clampPolicy;
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly double[] _baseValues;
    private readonly double[] _currentValues;
    private readonly List<ActiveAttributeModifier>[] _modifiersByAttribute;
    private readonly Dictionary<GrantHandle, ModifierSlot> _activeModifiersByHandle = [];
    private readonly HashSet<GrantHandle> _revokedHandles = [];

    public AttributeSet(
        AttributeSetDefinition definition,
        IAttributeClampPolicy? clampPolicy = null,
        GrantHandleGenerator? handleGenerator = null)
    {
        ArgumentNullException.ThrowIfNull(definition);

        Definition = definition;
        _clampPolicy = clampPolicy;
        _handleGenerator = handleGenerator ?? new GrantHandleGenerator();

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

    public AttributeSetDefinition Definition { get; }

    public int ActiveModifierCount => _activeModifiersByHandle.Count;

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

    public IReadOnlyList<ActiveAttributeModifier> GetAllActiveModifiers()
    {
        if (_activeModifiersByHandle.Count == 0)
        {
            return [];
        }

        var list = new List<ActiveAttributeModifier>(_activeModifiersByHandle.Count);
        foreach (var slot in _activeModifiersByHandle.Values)
        {
            list.Add(slot.ActiveModifier);
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return list.ToArray();
    }

    public IReadOnlyList<ActiveAttributeModifier> GetModifiersBySource(GrantSource source)
    {
        if (!source.IsValid || _activeModifiersByHandle.Count == 0)
        {
            return [];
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
            return [];
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return list.ToArray();
    }

    public IReadOnlyList<ActiveAttributeModifier> GetModifiersByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || _activeModifiersByHandle.Count == 0)
        {
            return [];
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
            return [];
        }

        list.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return list.ToArray();
    }

    public GasResult SetBaseValue(string attributeId, double value)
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
        if (_clampPolicy is null)
        {
            _baseValues[index] = normalized;
            RecalculateFromSingleIndex(index);
            return GasResult.Success();
        }

        var savedBase = (double[])_baseValues.Clone();
        var savedCurrent = (double[])_currentValues.Clone();
        var committed = false;
        try
        {
            _baseValues[index] = normalized;
            RecalculateFromSingleIndex(index);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                Array.Copy(savedBase, _baseValues, savedBase.Length);
                Array.Copy(savedCurrent, _currentValues, savedCurrent.Length);
            }
        }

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

        if (_clampPolicy is null)
        {
            RemoveModifierFromTables(handle, slot);
            _revokedHandles.Add(handle);
            RecalculateFromSingleIndex(slot.AttributeIndex);
            return GasResult.Success();
        }

        var savedBase = (double[])_baseValues.Clone();
        var savedCurrent = (double[])_currentValues.Clone();
        var committed = false;
        try
        {
            RemoveModifierFromTables(handle, slot);
            _revokedHandles.Add(handle);
            RecalculateFromSingleIndex(slot.AttributeIndex);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                _revokedHandles.Remove(handle);
                InsertModifierIntoTables(slot.AttributeIndex, slot.ActiveModifier);
                Array.Copy(savedBase, _baseValues, savedBase.Length);
                Array.Copy(savedCurrent, _currentValues, savedCurrent.Length);
            }
        }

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
            if (slot.ActiveModifier.Source == source)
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
        var dirty = new bool[Definition.Count];

        if (_clampPolicy is null)
        {
            for (var i = 0; i < toRevoke.Count; i++)
            {
                var slot = toRevoke[i];
                var handle = slot.ActiveModifier.Handle;
                revokedHandles[i] = handle;
                RemoveModifierFromTables(handle, slot);
                _revokedHandles.Add(handle);
                dirty[slot.AttributeIndex] = true;
            }

            RecalculateDirtyAttributes(dirty);
            return AttributeRevocationResult.Success(revokedHandles);
        }

        var savedBase = (double[])_baseValues.Clone();
        var savedCurrent = (double[])_currentValues.Clone();
        var committed = false;
        try
        {
            for (var i = 0; i < toRevoke.Count; i++)
            {
                var slot = toRevoke[i];
                var handle = slot.ActiveModifier.Handle;
                revokedHandles[i] = handle;
                RemoveModifierFromTables(handle, slot);
                _revokedHandles.Add(handle);
                dirty[slot.AttributeIndex] = true;
            }

            RecalculateDirtyAttributes(dirty);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                for (var i = 0; i < toRevoke.Count; i++)
                {
                    var slot = toRevoke[i];
                    _revokedHandles.Remove(slot.ActiveModifier.Handle);
                    InsertModifierIntoTables(slot.AttributeIndex, slot.ActiveModifier);
                }

                Array.Copy(savedBase, _baseValues, savedBase.Length);
                Array.Copy(savedCurrent, _currentValues, savedCurrent.Length);
            }
        }

        return AttributeRevocationResult.Success(revokedHandles);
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

        if (_clampPolicy is null)
        {
            InsertModifierIntoTables(attributeIndex, active);
            RecalculateFromSingleIndex(attributeIndex);
            return GrantResult.Success(handle);
        }

        var savedBase = (double[])_baseValues.Clone();
        var savedCurrent = (double[])_currentValues.Clone();
        var committed = false;
        try
        {
            InsertModifierIntoTables(attributeIndex, active);
            RecalculateFromSingleIndex(attributeIndex);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                RemoveModifierFromTables(handle, new ModifierSlot(attributeIndex, active));
                Array.Copy(savedBase, _baseValues, savedBase.Length);
                Array.Copy(savedCurrent, _currentValues, savedCurrent.Length);
            }
        }

        return GrantResult.Success(handle);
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

    private void RecalculateFromSingleIndex(int rootIndex)
    {
        if (Definition.GetDirectDependentIndices(rootIndex).IsEmpty)
        {
            RecalculateSingleIndex(rootIndex);
            return;
        }

        var dirty = new bool[Definition.Count];
        dirty[rootIndex] = true;
        RecalculateDirtyAttributes(dirty);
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

            var currentChanged = RecalculateSingleIndex(index);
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

    private void InsertModifierIntoTables(int attributeIndex, ActiveAttributeModifier active)
    {
        _activeModifiersByHandle.Add(active.Handle, new ModifierSlot(attributeIndex, active));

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
        _activeModifiersByHandle.Remove(handle);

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

    private readonly record struct ModifierSlot(int AttributeIndex, ActiveAttributeModifier ActiveModifier);
}