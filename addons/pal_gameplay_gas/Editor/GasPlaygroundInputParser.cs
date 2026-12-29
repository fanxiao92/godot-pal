#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// UI selector modes for optional duration override when manually applying an effect in the playground.
/// </summary>
public enum GasEffectDurationOverrideMode
{
    Default = 0,
    Infinite = 1,
    PositiveSteps = 2,
}

/// <summary>
/// Pure UI input parsing and display formatting helpers for the GAS bottom panel.
/// Contains zero GAS numerical formulas or gameplay rule logic.
/// </summary>
public static class GasPlaygroundInputParser
{
    private static readonly char[] ParameterSeparators = { ',', ';', '\r', '\n' };

    public static bool TryParseNamedParameters(
        string? rawText,
        out IReadOnlyDictionary<string, double>? parameters,
        out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            parameters = null;
            errorMessage = null;
            return true;
        }

        string[] entries = rawText.Split(ParameterSeparators, StringSplitOptions.RemoveEmptyEntries);
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < entries.Length; i++)
        {
            string trimmed = entries[i].Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            int eqIndex = trimmed.IndexOf('=');
            if (eqIndex <= 0 || eqIndex == trimmed.Length - 1)
            {
                parameters = null;
                errorMessage = $"Invalid parameter entry '{trimmed}'. Expected 'key=number' pairs.";
                return false;
            }

            string key = trimmed[..eqIndex].Trim();
            string valueText = trimmed[(eqIndex + 1)..].Trim();
            if (key.Length == 0)
            {
                parameters = null;
                errorMessage = $"Parameter key cannot be empty in '{trimmed}'.";
                return false;
            }

            if (!double.TryParse(
                    valueText,
                    NumberStyles.Float | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out double number) ||
                !double.IsFinite(number))
            {
                parameters = null;
                errorMessage = $"Parameter '{key}' value '{valueText}' must be a finite number.";
                return false;
            }

            if (!result.TryAdd(key, number))
            {
                parameters = null;
                errorMessage = $"Duplicate parameter key '{key}'.";
                return false;
            }
        }

        parameters = result.Count == 0 ? null : result;
        errorMessage = null;
        return true;
    }

    public static bool TryParseGrantSource(
        string? sourceIdText,
        string? categoryText,
        out GrantSource source,
        out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(sourceIdText))
        {
            source = default;
            errorMessage = "GrantSource Id cannot be empty.";
            return false;
        }

        string id = sourceIdText.Trim();
        string? category = string.IsNullOrWhiteSpace(categoryText) ? null : categoryText.Trim();
        source = new GrantSource(id, category);
        errorMessage = null;
        return true;
    }

    public static bool TryParseFiniteNumber(string? rawText, out double value, out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            value = 0.0;
            errorMessage = "Numeric value cannot be empty.";
            return false;
        }

        if (!double.TryParse(
                rawText.Trim(),
                NumberStyles.Float | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out value) ||
            !double.IsFinite(value))
        {
            value = 0.0;
            errorMessage = $"'{rawText}' is not a valid finite number.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    public static string FormatNumber(double value)
        => value.ToString("G", CultureInfo.InvariantCulture);

    public static string FormatGrantSource(GrantSource source)
        => string.IsNullOrWhiteSpace(source.Category)
            ? source.Id
            : $"{source.Id} ({source.Category})";

    public static string FormatDuration(ActiveEffectInstance instance)
        => instance.IsInfinite
            ? "Permanent"
            : $"{instance.RemainingSteps} step(s)";

    public static string FormatPeriod(ActiveEffectInstance instance)
        => instance.IsPeriodic
            ? $"{instance.PeriodElapsedSteps}/{instance.PeriodSteps}"
            : "-";

    public static string FormatAttributeModifiers(IReadOnlyList<ActiveAttributeModifier> modifiers)
    {
        if (modifiers.Count == 0)
        {
            return "-";
        }

        var sb = new StringBuilder();
        for (int i = 0; i < modifiers.Count; i++)
        {
            if (i > 0)
            {
                sb.Append("; ");
            }

            ActiveAttributeModifier active = modifiers[i];
            sb.Append('#')
              .Append(active.Handle.Value)
              .Append('@')
              .Append(FormatGrantSource(active.Source))
              .Append(": ")
              .Append(active.Modifier.Operation)
              .Append(' ')
              .Append(FormatNumber(active.Modifier.Magnitude));
        }

        return sb.ToString();
    }

    public static string FormatResolvedModifiers(IReadOnlyList<AttributeModifier> modifiers)
    {
        if (modifiers.Count == 0)
        {
            return "-";
        }

        var sb = new StringBuilder();
        for (int i = 0; i < modifiers.Count; i++)
        {
            if (i > 0)
            {
                sb.Append("; ");
            }

            AttributeModifier mod = modifiers[i];
            sb.Append(mod.AttributeId)
              .Append(' ')
              .Append(mod.Operation)
              .Append(' ')
              .Append(FormatNumber(mod.Magnitude));
        }

        return sb.ToString();
    }
}

/// <summary>
/// Shared Godot <see cref="Tree"/> selection lookup helper for GAS Editor panel views.
/// </summary>
internal static class GasEditorTreeHelpers
{
    public static bool TryGetSelectedRowIndex(Tree? tree, int itemCount, out int rowIndex)
    {
        rowIndex = -1;
        if (tree is null || itemCount <= 0)
        {
            return false;
        }

        TreeItem? selected = tree.GetSelected();
        if (selected is null)
        {
            return false;
        }

        Variant meta = selected.GetMetadata(0);
        if (meta.VariantType != Variant.Type.Int)
        {
            return false;
        }

        int index = meta.AsInt32();
        if (index < 0 || index >= itemCount)
        {
            return false;
        }

        rowIndex = index;
        return true;
    }
}
