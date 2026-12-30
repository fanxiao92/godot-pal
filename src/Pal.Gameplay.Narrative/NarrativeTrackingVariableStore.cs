using System.Diagnostics.CodeAnalysis;
using Yarn;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Thin wrapper around Yarn's <see cref="MemoryVariableStore"/> that tracks which variables were explicitly
/// provided at runtime (via <see cref="NarrativeStepperOptions.InitialVariables"/> or <c>&lt;&lt;set&gt;&gt;</c>)
/// and preserves strongly typed <see cref="NarrativeValue"/> metadata (such as reference domains and int vs float)
/// so runtime dynamic binding resolution can distinguish missing/invalid bindings from Yarn compiler defaults.
/// </summary>
internal sealed class NarrativeTrackingVariableStore : IVariableStorage
{
    private readonly MemoryVariableStore _inner = new();
    private readonly HashSet<string> _explicitlyBound = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NarrativeValue> _typedValues = new(StringComparer.Ordinal);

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

    public VariableKind GetVariableKind(string name) => _inner.GetVariableKind(name);

    public bool TryGetValue<T>(string variableName, [NotNullWhen(true)] out T? result) =>
        _inner.TryGetValue(variableName, out result);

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

    private static bool HasCompatibleYarnStorageKind(NarrativeValueType actual, NarrativeValueType declared)
    {
        var actualKind = GetYarnStorageKind(actual);
        var declaredKind = GetYarnStorageKind(declared);
        return actualKind == declaredKind;
    }

    private static int GetYarnStorageKind(NarrativeValueType type)
    {
        if (type.IsReferenceDomain)
        {
            return 0; // Yarn string
        }

        return type.ScalarType switch
        {
            NarrativeScalarType.String => 0,
            NarrativeScalarType.Int or NarrativeScalarType.Float => 1, // Yarn number
            NarrativeScalarType.Bool => 2, // Yarn bool
            _ => -1,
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
