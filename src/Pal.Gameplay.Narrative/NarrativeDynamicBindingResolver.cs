using System.Globalization;

namespace Pal.Gameplay.Narrative;

internal readonly record struct RuntimeResolutionContext(
    NarrativeSchemaRegistry? Schema,
    NarrativeTrackingVariableStore VariableStorage,
    NarrativeNodeMetadata? NodeMetadata,
    IReferenceCatalog? ReferenceCatalog);

/// <summary>
/// Resolves runtime dynamic bindings and validates runtime <see cref="IReferenceCatalog"/> membership
/// for both narrative commands and read-only queries.
/// </summary>
internal static class NarrativeDynamicBindingResolver
{
    public static bool TryResolveDynamicBinding(
        string variableName,
        NarrativeValueType expectedType,
        in RuntimeResolutionContext context,
        out NarrativeValue value,
        out string errorMessage)
    {
        value = NarrativeValue.Invalid;
        errorMessage = string.Empty;

        var isRegisteredBinding = context.Schema?.TryGetDynamicBinding(variableName, out _) == true;
        if (isRegisteredBinding && !context.VariableStorage.IsExplicitlyBound(variableName))
        {
            errorMessage = $"dynamic binding '{variableName}' is missing.";
            return false;
        }

        if (context.VariableStorage.TryGetTypedValue(variableName, out var typedVal))
        {
            if (!typedVal.IsValid)
            {
                errorMessage = $"dynamic binding '{variableName}' has an invalid value.";
                return false;
            }

            if (expectedType.IsReferenceDomain)
            {
                string refId;
                if (typedVal.ValueType.IsReferenceDomain)
                {
                    if (typedVal.ValueType.ReferenceDomain != expectedType.ReferenceDomain)
                    {
                        errorMessage = $"dynamic binding '{variableName}' has reference domain '{typedVal.ValueType.ReferenceDomain.Value}', expected '{expectedType.ReferenceDomain.Value}'.";
                        return false;
                    }

                    refId = typedVal.AsString();
                }
                else if (typedVal.ValueType == NarrativeValueType.String)
                {
                    refId = typedVal.AsString();
                    if (string.IsNullOrWhiteSpace(refId))
                    {
                        errorMessage = $"dynamic binding '{variableName}' for domain '{expectedType.ReferenceDomain.Value}' is empty or whitespace.";
                        return false;
                    }
                }
                else
                {
                    errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected reference domain '{expectedType.ReferenceDomain.Value}'.";
                    return false;
                }

                if (!TryValidateRuntimeReferenceCatalog(variableName, expectedType.ReferenceDomain, refId, in context, out errorMessage))
                {
                    return false;
                }

                value = NarrativeValue.FromReference(expectedType.ReferenceDomain, refId);
                return true;
            }

            return TryConvertTypedScalarBinding(variableName, typedVal, expectedType, out value, out errorMessage);
        }

        if (!context.VariableStorage.TryGetStoredValue<object>(variableName, out var raw) || raw is null)
        {
            errorMessage = $"dynamic binding '{variableName}' is missing.";
            return false;
        }

        if (expectedType.IsReferenceDomain)
        {
            if (raw is string refId && !string.IsNullOrWhiteSpace(refId))
            {
                if (!TryValidateRuntimeReferenceCatalog(variableName, expectedType.ReferenceDomain, refId, in context, out errorMessage))
                {
                    return false;
                }

                value = NarrativeValue.FromReference(expectedType.ReferenceDomain, refId);
                return true;
            }

            errorMessage = $"dynamic binding '{variableName}' for domain '{expectedType.ReferenceDomain.Value}' is missing or empty.";
            return false;
        }

        if (NarrativeValue.TryFromRuntimeObject(raw, expectedType, out value, allowStringCoercion: false))
        {
            return true;
        }

        errorMessage = expectedType.ScalarType switch
        {
            NarrativeScalarType.Bool => $"dynamic binding '{variableName}' is not a Bool.",
            NarrativeScalarType.Int => $"dynamic binding '{variableName}' is not an integral number.",
            NarrativeScalarType.Float => $"dynamic binding '{variableName}' is not a finite number.",
            NarrativeScalarType.String => $"dynamic binding '{variableName}' is not a String.",
            _ => $"unsupported dynamic binding type '{expectedType}'.",
        };
        return false;
    }

    public static bool TryConvertTypedScalarBinding(
        string variableName,
        NarrativeValue typedVal,
        NarrativeValueType expectedType,
        out NarrativeValue value,
        out string errorMessage)
    {
        value = NarrativeValue.Invalid;
        errorMessage = string.Empty;

        switch (expectedType.ScalarType)
        {
            case NarrativeScalarType.Bool:
                if (typedVal.TryGetBool(out var b))
                {
                    value = NarrativeValue.FromBool(b);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected Bool.";
                return false;

            case NarrativeScalarType.Int:
                if (typedVal.TryGetInt(out var i))
                {
                    value = NarrativeValue.FromInt(i);
                    return true;
                }

                if (typedVal.ValueType == NarrativeValueType.Float
                    && typedVal.TryGetFloat(out var fInt)
                    && NarrativeValue.TryConvertFloatToInt(fInt, out var convertedInt))
                {
                    value = NarrativeValue.FromInt(convertedInt);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected Int.";
                return false;

            case NarrativeScalarType.Float:
                if (typedVal.TryGetFloat(out var f) && float.IsFinite(f))
                {
                    value = NarrativeValue.FromFloat(f);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected Float.";
                return false;

            case NarrativeScalarType.String:
                if (typedVal.ValueType == NarrativeValueType.String && typedVal.TryGetString(out var s))
                {
                    value = NarrativeValue.FromString(s);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected String.";
                return false;

            default:
                errorMessage = $"unsupported dynamic binding type '{expectedType}'.";
                return false;
        }
    }

    public static bool TryValidateRuntimeReferenceCatalog(
        string variableName,
        NarrativeReferenceDomainId domainId,
        string referenceId,
        in RuntimeResolutionContext context,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        if (context.ReferenceCatalog is null
            || context.Schema is null
            || !context.Schema.TryGetReferenceDomain(domainId, out var domainSpec))
        {
            return true;
        }

        var trimmedId = referenceId.Trim();
        if (domainSpec.ScopeMode == NarrativeReferenceScopeMode.Global)
        {
            if (!context.ReferenceCatalog.ContainsGlobal(domainId, trimmedId))
            {
                errorMessage = $"dynamic binding '{variableName}' resolved to unknown global reference '{trimmedId}' in domain '{domainId.Value}'.";
                return false;
            }

            return true;
        }

        if (domainSpec.ScopeMode == NarrativeReferenceScopeMode.ScopedByHeader && domainSpec.ScopeHeaderKey is not null)
        {
            if (context.NodeMetadata is null
                || !context.NodeMetadata.ScopeHeaders.TryGetValue(domainSpec.ScopeHeaderKey, out var scopeValue))
            {
                errorMessage = $"dynamic binding '{variableName}' cannot be verified in scoped domain '{domainId.Value}' because node header '{domainSpec.ScopeHeaderKey}' is missing.";
                return false;
            }

            if (!context.ReferenceCatalog.ContainsScoped(domainId, domainSpec.ScopeHeaderKey, scopeValue, trimmedId))
            {
                errorMessage = $"dynamic binding '{variableName}' resolved to unknown scoped reference '{trimmedId}' in domain '{domainId.Value}' ({domainSpec.ScopeHeaderKey}='{scopeValue}').";
                return false;
            }
        }

        return true;
    }

    public static bool MatchesRuntimeYarnValue(object? left, object? right)
    {
        var a = NarrativeValue.UnwrapRuntimeValue(left);
        var b = NarrativeValue.UnwrapRuntimeValue(right);

        if (a is null && b is null)
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        if (a is string sa && b is string sb)
        {
            return string.Equals(sa, sb, StringComparison.Ordinal);
        }

        if (a is bool ba && b is bool bb)
        {
            return ba == bb;
        }

        if (TryAsDouble(a, out var da) && TryAsDouble(b, out var db))
        {
            if (double.IsNaN(da) || double.IsNaN(db))
            {
                return false;
            }

            return Math.Abs(da - db) <= 1e-5;
        }

        return Equals(a, b);
    }

    public static string FormatYarnCommandInterpolation(object? rawValue)
    {
        var unwrapped = NarrativeValue.UnwrapRuntimeValue(rawValue);
        return unwrapped switch
        {
            null => string.Empty,
            string s => s,
            bool b => b ? "True" : "False",
            int i => i.ToString(CultureInfo.InvariantCulture),
            float f => f.ToString(CultureInfo.InvariantCulture),
            double d => d.ToString(CultureInfo.InvariantCulture),
            _ => Convert.ToString(unwrapped, CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    private static bool TryAsDouble(object value, out double number)
    {
        switch (value)
        {
            case int i:
                number = i;
                return true;
            case float f:
                number = f;
                return true;
            case double d:
                number = d;
                return true;
            default:
                number = 0;
                return false;
        }
    }
}
