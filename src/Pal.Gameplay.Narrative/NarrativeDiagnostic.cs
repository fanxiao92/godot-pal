namespace Pal.Gameplay.Narrative;

/// <summary>
/// Single structured diagnostic emitted by Yarn compilation, static validation, or line tagging.
/// Line and column numbers are 1-based when available (0 when location is not applicable).
/// </summary>
public sealed record NarrativeDiagnostic
{
    public NarrativeDiagnostic(
        NarrativeDiagnosticSeverity severity,
        string code,
        string message,
        string documentName = "",
        int line = 0,
        int column = 0,
        string? nodeTitle = null)
    {
        if (!Enum.IsDefined(severity))
        {
            throw new ArgumentException("Diagnostic severity must be a defined NarrativeDiagnosticSeverity.", nameof(severity));
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Diagnostic code cannot be null or whitespace.", nameof(code));
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("Diagnostic message cannot be null or whitespace.", nameof(message));
        }

        if (line < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(line), line, "Diagnostic line cannot be negative.");
        }

        if (column < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(column), column, "Diagnostic column cannot be negative.");
        }

        Severity = severity;
        Code = code.Trim();
        Message = message.Trim();
        DocumentName = documentName?.Trim() ?? string.Empty;
        Line = line;
        Column = column;
        NodeTitle = string.IsNullOrWhiteSpace(nodeTitle) ? null : nodeTitle.Trim();
    }

    public NarrativeDiagnosticSeverity Severity { get; }

    public string Code { get; }

    public string Message { get; }

    public string DocumentName { get; }

    /// <summary>1-based source line number, or 0 if unavailable.</summary>
    public int Line { get; }

    /// <summary>1-based source column number, or 0 if unavailable.</summary>
    public int Column { get; }

    public string? NodeTitle { get; }
}
