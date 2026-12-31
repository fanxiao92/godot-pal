using System.Diagnostics.CodeAnalysis;
using Yarn;

namespace Pal.Gameplay.Narrative;

internal readonly record struct VariableReadRecord(string VariableName, object? Value);

/// <summary>
/// Thin wrapper around Yarn's <see cref="MemoryVariableStore"/> that tracks which variables were explicitly
/// provided at runtime (via <see cref="NarrativeStepperOptions.InitialVariables"/> or <c>&lt;&lt;set&gt;&gt;</c>),
/// records Yarn VM variable reads for accurate branch disambiguation, and preserves strongly typed
/// <see cref="NarrativeValue"/> metadata (such as reference domains and int vs float).
/// </summary>
internal sealed class NarrativeTrackingVariableStore : IVariableStorage
{
    private enum YarnStorageKind
    {
        Unknown = -1,
        String = 0,
        Number = 1,
        Bool = 2,
    }

    private readonly MemoryVariableStore _inner = new();
    private readonly HashSet<string> _explicitlyBound = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NarrativeValue> _typedValues = new(StringComparer.Ordinal);
    private readonly List<VariableReadRecord> _recentReads = [];

    public Program? Program
    {
        get => _inner.Program;
        set => _inner.Program = value;
    }

    public ISmartVariableEvaluator? SmartVariableEvaluator
    {
        get => _inner.SmartVariableEvaluator;
        set => _inner.SmartVariableEvaluator = value;
    }

    public IReadOnlyList<VariableReadRecord> RecentReads => _recentReads;

    public VariableKind GetVariableKind(string name) => _inner.GetVariableKind(name);

    /// <summary>
    /// Called by the Yarn VM during expression and command interpolation evaluation; records successful reads
    /// so runtime query/command call-site disambiguation knows the exact variables evaluated in the taken branch.
    /// </summary>
    public bool TryGetValue<T>(string variableName, [NotNullWhen(true)] out T? result)
    {
        var found = _inner.TryGetValue(variableName, out result);
        if (found)
        {
            _recentReads.Add(new VariableReadRecord(variableName, result));
        }

        return found;
    }

    /// <summary>
    /// Internal read helper that bypasses Yarn VM read-history tracking.
    /// </summary>
    public bool TryGetStoredValue<T>(string variableName, [NotNullWhen(true)] out T? result) =>
        _inner.TryGetValue(variableName, out result);

    public void ClearRecentReads() => _recentReads.Clear();

    public void ConsumeTrailingReads(int count)
    {
        if (count <= 0 || _recentReads.Count == 0)
        {
            return;
        }

        var removeCount = Math.Min(count, _recentReads.Count);
        _recentReads.RemoveRange(_recentReads.Count - removeCount, removeCount);
    }

    public void SetValue(string variableName, string stringValue)
    {
        _inner.SetValue(variableName, stringValue);
        _explicitlyBound.Add(variableName);
        _typedValues[variableName] = NarrativeValue.FromString(stringValue ?? string.Empty);
    }

    public void SetValue(string variableName, float floatValue)
    {
        _inner.SetValue(variableName, floatValue);
        _explicitlyBound.Add(variableName);
        _typedValues[variableName] = float.IsFinite(floatValue)
            ? NarrativeValue.FromFloat(floatValue)
            : NarrativeValue.Invalid;
    }

    public void SetValue(string variableName, bool boolValue)
    {
        _inner.SetValue(variableName, boolValue);
        _explicitlyBound.Add(variableName);
        _typedValues[variableName] = NarrativeValue.FromBool(boolValue);
    }

    public void Clear()
    {
        _inner.Clear();
        _explicitlyBound.Clear();
        _typedValues.Clear();
        _recentReads.Clear();
    }

    public void SetInitialVariable(
        string variableName,
        NarrativeValue value,
        NarrativeDynamicBindingSchema? registeredBinding)
    {
        _explicitlyBound.Add(variableName);
        _typedValues[variableName] = value;

        // If the host supplied an incompatible Yarn primitive type for a registered dynamic binding,
        // store a Yarn-type-compatible placeholder in the underlying VM store so the Yarn VM reaches
        // our command/query handler cleanly and applies FailLoud/SafeFallback with exact source coordinates.
        if (registeredBinding is not null && !HasCompatibleYarnStorageKind(value.ValueType, registeredBinding.ValueType))
        {
            SeedYarnCompatiblePlaceholder(variableName, registeredBinding.ValueType);
            return;
        }

        if (value.ValueType.IsReferenceDomain)
        {
            _inner.SetValue(variableName, value.AsString());
            return;
        }

        switch (value.ValueType.ScalarType)
        {
            case NarrativeScalarType.Bool:
                _inner.SetValue(variableName, value.AsBool());
                break;
            case NarrativeScalarType.Int:
                _inner.SetValue(variableName, (float)value.AsInt());
                break;
            case NarrativeScalarType.Float:
                _inner.SetValue(variableName, value.AsFloat());
                break;
            case NarrativeScalarType.String:
                _inner.SetValue(variableName, value.AsString());
                break;
        }
    }

    public bool IsExplicitlyBound(string variableName) => _explicitlyBound.Contains(variableName);

    public bool TryGetTypedValue(string variableName, out NarrativeValue value) =>
        _typedValues.TryGetValue(variableName, out value);

    private static bool HasCompatibleYarnStorageKind(NarrativeValueType actual, NarrativeValueType declared) =>
        GetYarnStorageKind(actual) == GetYarnStorageKind(declared);

    private static YarnStorageKind GetYarnStorageKind(NarrativeValueType type)
    {
        if (type.IsReferenceDomain)
        {
            return YarnStorageKind.String;
        }

        return type.ScalarType switch
        {
            NarrativeScalarType.String => YarnStorageKind.String,
            NarrativeScalarType.Int or NarrativeScalarType.Float => YarnStorageKind.Number,
            NarrativeScalarType.Bool => YarnStorageKind.Bool,
            _ => YarnStorageKind.Unknown,
        };
    }

    private void SeedYarnCompatiblePlaceholder(string variableName, NarrativeValueType declaredType)
    {
        if (declaredType.IsReferenceDomain || declaredType.ScalarType == NarrativeScalarType.String)
        {
            _inner.SetValue(variableName, string.Empty);
            return;
        }

        switch (declaredType.ScalarType)
        {
            case NarrativeScalarType.Bool:
                _inner.SetValue(variableName, false);
                break;
            case NarrativeScalarType.Int:
            case NarrativeScalarType.Float:
                _inner.SetValue(variableName, 0f);
                break;
            default:
                _inner.SetValue(variableName, string.Empty);
                break;
        }
    }
}
