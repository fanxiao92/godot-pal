namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable metadata for a single parsed argument in a command or query invocation,
/// preserving exact 1-based source coordinates for diagnostics and runtime dynamic binding reporting.
/// </summary>
public sealed record NarrativeInvocationArgument
{
    public NarrativeInvocationArgument(
        NarrativeInvocationArgumentKind kind,
        string rawText,
        int line,
        int column,
        string? stringValue = null,
        bool? boolValue = null,
        int? intValue = null,
        float? floatValue = null,
        bool isInterpolated = false)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentException("Argument kind must be a defined NarrativeInvocationArgumentKind.", nameof(kind));
        }

        ArgumentNullException.ThrowIfNull(rawText);
        if (line < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(line), line, "Argument line must be 1-based (>= 1).");
        }

        if (column < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(column), column, "Argument column must be 1-based (>= 1).");
        }

        Kind = kind;
        RawText = rawText;
        Line = line;
        Column = column;
        StringValue = stringValue;
        BoolValue = boolValue;
        IntValue = intValue;
        FloatValue = floatValue;
        IsInterpolated = isInterpolated;
    }

    public NarrativeInvocationArgumentKind Kind { get; }

    public string RawText { get; }

    /// <summary>1-based source line number.</summary>
    public int Line { get; }

    /// <summary>1-based source column number.</summary>
    public int Column { get; }

    /// <summary>
    /// Unquoted string/identifier value when <see cref="Kind"/> is <see cref="NarrativeInvocationArgumentKind.StringLiteral"/>,
    /// or variable name (including leading <c>$</c>) when <see cref="Kind"/> is <see cref="NarrativeInvocationArgumentKind.DynamicBinding"/>.
    /// </summary>
    public string? StringValue { get; }

    public bool? BoolValue { get; }

    public int? IntValue { get; }

    public float? FloatValue { get; }

    /// <summary>True when authored inside Yarn command brace interpolation (<c>{...}</c>).</summary>
    public bool IsInterpolated { get; }
}
