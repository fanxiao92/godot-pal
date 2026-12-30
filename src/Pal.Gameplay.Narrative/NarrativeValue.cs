using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Yarn;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable strongly typed runtime value used for narrative command arguments, query arguments/results,
/// initial variables, and markup attribute properties.
/// </summary>
public readonly struct NarrativeValue : IEquatable<NarrativeValue>
{
    private readonly bool _boolValue;
    private readonly int _intValue;
    private readonly float _floatValue;
    private readonly string? _stringValue;

    private NarrativeValue(
        NarrativeValueType valueType,
        bool boolValue = false,
        int intValue = 0,
        float floatValue = 0f,
        string? stringValue = null)
    {
        ValueType = valueType;
        _boolValue = boolValue;
        _intValue = intValue;
        _floatValue = floatValue;
        _stringValue = stringValue;
    }

    public static NarrativeValue Invalid => default;

    public NarrativeValueType ValueType { get; }

    public bool IsValid => ValueType.IsValid;

    public static NarrativeValue FromBool(bool value) =>
        new(NarrativeValueType.Bool, boolValue: value);

    public static NarrativeValue FromInt(int value) =>
        new(NarrativeValueType.Int, intValue: value, floatValue: value);

    public static NarrativeValue FromFloat(float value)
    {
        if (!float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Narrative float value must be finite.");
        }

        return new(NarrativeValueType.Float, floatValue: value);
    }

    public static NarrativeValue FromString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(NarrativeValueType.String, stringValue: value);
    }

    public static NarrativeValue FromReference(NarrativeReferenceDomainId domainId, string referenceId)
    {
        if (!domainId.IsValid)
        {
            throw new ArgumentException("Reference domain id must be valid.", nameof(domainId));
        }

        if (string.IsNullOrWhiteSpace(referenceId))
        {
            throw new ArgumentException("Reference id cannot be null or whitespace.", nameof(referenceId));
        }

        return new(NarrativeValueType.Reference(domainId), stringValue: referenceId.Trim());
    }

    public bool TryGetBool(out bool value)
    {
        if (ValueType == NarrativeValueType.Bool)
        {
            value = _boolValue;
            return true;
        }

        value = false;
        return false;
    }

    public bool TryGetInt(out int value)
    {
        if (ValueType == NarrativeValueType.Int)
        {
            value = _intValue;
            return true;
        }

        value = 0;
        return false;
    }

    public bool TryGetFloat(out float value)
    {
        if (ValueType == NarrativeValueType.Float)
        {
            value = _floatValue;
            return true;
        }

        if (ValueType == NarrativeValueType.Int)
        {
            value = _intValue;
            return true;
        }

        value = 0f;
        return false;
    }

    public bool TryGetString([NotNullWhen(true)] out string? value)
    {
        if (ValueType == NarrativeValueType.String || ValueType.IsReferenceDomain)
        {
            value = _stringValue ?? string.Empty;
            return true;
        }

        value = null;
        return false;
    }

    public bool AsBool() =>
        TryGetBool(out var value)
            ? value
            : throw new InvalidOperationException($"Expected narrative Bool value, but value has type '{ValueType}'.");

    public int AsInt() =>
        TryGetInt(out var value)
            ? value
            : throw new InvalidOperationException($"Expected narrative Int value, but value has type '{ValueType}'.");

    public float AsFloat() =>
        TryGetFloat(out var value)
            ? value
            : throw new InvalidOperationException($"Expected narrative Float/Int value, but value has type '{ValueType}'.");

    public string AsString() =>
        TryGetString(out var value)
            ? value
            : throw new InvalidOperationException($"Expected narrative String/Reference value, but value has type '{ValueType}'.");

    internal IConvertible ToYarnValue()
    {
        if (!IsValid)
        {
            throw new InvalidOperationException("Cannot convert an invalid NarrativeValue to a Yarn runtime value.");
        }

        if (ValueType.IsReferenceDomain)
        {
            return _stringValue ?? string.Empty;
        }

        return ValueType.ScalarType switch
        {
            NarrativeScalarType.Bool => _boolValue,
            NarrativeScalarType.Int => (float)_intValue,
            NarrativeScalarType.Float => _floatValue,
            NarrativeScalarType.String => _stringValue ?? string.Empty,
            _ => throw new InvalidOperationException($"Unsupported NarrativeValue type '{ValueType}'."),
        };
    }

    internal static bool TryConvertFloatToInt(float value, out int result)
    {
        if (float.IsFinite(value)
            && MathF.Truncate(value) == value
            && (double)value >= int.MinValue
            && (double)value <= int.MaxValue)
        {
            result = (int)value;
            return true;
        }

        result = 0;
        return false;
    }

    internal static bool TryConvertDoubleToInt(double value, out int result)
    {
        if (double.IsFinite(value)
            && Math.Truncate(value) == value
            && value >= int.MinValue
            && value <= int.MaxValue)
        {
            result = (int)value;
            return true;
        }

        result = 0;
        return false;
    }

    internal static bool TryFromYarnValue(
        IConvertible? yarnValue,
        NarrativeValueType expectedType,
        out NarrativeValue value) =>
        TryFromRuntimeObject(yarnValue, expectedType, out value, allowStringCoercion: true);

    internal static bool TryFromRuntimeObject(
        object? rawValue,
        NarrativeValueType expectedType,
        out NarrativeValue value,
        bool allowStringCoercion = true)
    {
        value = Invalid;
        if (rawValue is null || !expectedType.IsValid)
        {
            return false;
        }

        var unwrapped = UnwrapRuntimeValue(rawValue);
        if (unwrapped is null)
        {
            return false;
        }

        if (expectedType.IsReferenceDomain)
        {
            if (unwrapped is not string str || string.IsNullOrWhiteSpace(str))
            {
                return false;
            }

            value = FromReference(expectedType.ReferenceDomain, str);
            return true;
        }

        switch (expectedType.ScalarType)
        {
            case NarrativeScalarType.Bool:
                if (unwrapped is bool b)
                {
                    value = FromBool(b);
                    return true;
                }

                return false;

            case NarrativeScalarType.Int:
                if (unwrapped is int i)
                {
                    value = FromInt(i);
                    return true;
                }

                if (unwrapped is float f && TryConvertFloatToInt(f, out var fInt))
                {
                    value = FromInt(fInt);
                    return true;
                }

                if (unwrapped is double d && TryConvertDoubleToInt(d, out var dInt))
                {
                    value = FromInt(dInt);
                    return true;
                }

                return false;

            case NarrativeScalarType.Float:
                if (unwrapped is float fv && float.IsFinite(fv))
                {
                    value = FromFloat(fv);
                    return true;
                }

                if (unwrapped is int iv)
                {
                    value = FromFloat(iv);
                    return true;
                }

                if (unwrapped is double dv && double.IsFinite(dv))
                {
                    var converted = (float)dv;
                    if (float.IsFinite(converted))
                    {
                        value = FromFloat(converted);
                        return true;
                    }
                }

                return false;

            case NarrativeScalarType.String:
                if (unwrapped is string s)
                {
                    value = FromString(s);
                    return true;
                }

                if (allowStringCoercion)
                {
                    value = FromString(Convert.ToString(unwrapped, CultureInfo.InvariantCulture) ?? string.Empty);
                    return true;
                }

                return false;

            default:
                return false;
        }
    }

    internal static bool TryFromRuntimeObjectInferred(object? rawValue, out NarrativeValue value)
    {
        var unwrapped = UnwrapRuntimeValue(rawValue);
        switch (unwrapped)
        {
            case bool b:
                value = FromBool(b);
                return true;
            case int i:
                value = FromInt(i);
                return true;
            case float f when float.IsFinite(f):
                value = FromFloat(f);
                return true;
            case double d when double.IsFinite(d) && float.IsFinite((float)d):
                value = FromFloat((float)d);
                return true;
            case string s:
                value = FromString(s);
                return true;
            default:
                value = Invalid;
                return false;
        }
    }

    internal static NarrativeValue FromYarnValueInferred(IConvertible? yarnValue)
    {
        var unwrapped = UnwrapRuntimeValue(yarnValue);
        if (unwrapped is null)
        {
            return FromString(string.Empty);
        }

        if (TryFromRuntimeObjectInferred(unwrapped, out var inferred))
        {
            return inferred;
        }

        return FromString(Convert.ToString(unwrapped, CultureInfo.InvariantCulture) ?? string.Empty);
    }

    internal static object? UnwrapRuntimeValue(object? rawValue)
    {
        if (rawValue is null)
        {
            return null;
        }

        if (rawValue is Value yv)
        {
            if (ReferenceEquals(yv.Type, Types.Boolean))
            {
                return yv.ToBoolean(CultureInfo.InvariantCulture);
            }

            if (ReferenceEquals(yv.Type, Types.Number))
            {
                return yv.ToSingle(CultureInfo.InvariantCulture);
            }

            if (ReferenceEquals(yv.Type, Types.String))
            {
                return yv.ToString(CultureInfo.InvariantCulture);
            }

            return yv.GetTypeCode() switch
            {
                TypeCode.Boolean => yv.ToBoolean(CultureInfo.InvariantCulture),
                TypeCode.Single or TypeCode.Double or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Decimal =>
                    yv.ToSingle(CultureInfo.InvariantCulture),
                _ => yv.ToString(CultureInfo.InvariantCulture),
            };
        }

        return rawValue;
    }

    public bool Equals(NarrativeValue other)
    {
        if (ValueType != other.ValueType)
        {
            return false;
        }

        if (!IsValid)
        {
            return true;
        }

        if (ValueType.IsReferenceDomain)
        {
            return StringComparer.Ordinal.Equals(_stringValue, other._stringValue);
        }

        return ValueType.ScalarType switch
        {
            NarrativeScalarType.Bool => _boolValue == other._boolValue,
            NarrativeScalarType.Int => _intValue == other._intValue,
            NarrativeScalarType.Float => BitConverter.SingleToInt32Bits(_floatValue) == BitConverter.SingleToInt32Bits(other._floatValue),
            NarrativeScalarType.String => StringComparer.Ordinal.Equals(_stringValue, other._stringValue),
            _ => false,
        };
    }

    public override bool Equals(object? obj) => obj is NarrativeValue other && Equals(other);

    public override int GetHashCode()
    {
        if (!IsValid)
        {
            return 0;
        }

        if (ValueType.IsReferenceDomain)
        {
            return HashCode.Combine(ValueType, StringComparer.Ordinal.GetHashCode(_stringValue ?? string.Empty));
        }

        return ValueType.ScalarType switch
        {
            NarrativeScalarType.Bool => HashCode.Combine(ValueType, _boolValue),
            NarrativeScalarType.Int => HashCode.Combine(ValueType, _intValue),
            NarrativeScalarType.Float => HashCode.Combine(ValueType, BitConverter.SingleToInt32Bits(_floatValue)),
            NarrativeScalarType.String => HashCode.Combine(ValueType, StringComparer.Ordinal.GetHashCode(_stringValue ?? string.Empty)),
            _ => ValueType.GetHashCode(),
        };
    }

    public static bool operator ==(NarrativeValue left, NarrativeValue right) => left.Equals(right);

    public static bool operator !=(NarrativeValue left, NarrativeValue right) => !left.Equals(right);

    public override string ToString()
    {
        if (!IsValid)
        {
            return "<invalid>";
        }

        if (ValueType.IsReferenceDomain)
        {
            return $"{ValueType.ReferenceDomain.Value}:{_stringValue}";
        }

        return ValueType.ScalarType switch
        {
            NarrativeScalarType.Bool => _boolValue ? "true" : "false",
            NarrativeScalarType.Int => _intValue.ToString(CultureInfo.InvariantCulture),
            NarrativeScalarType.Float => _floatValue.ToString(CultureInfo.InvariantCulture),
            NarrativeScalarType.String => _stringValue ?? string.Empty,
            _ => "<invalid>",
        };
    }
}
