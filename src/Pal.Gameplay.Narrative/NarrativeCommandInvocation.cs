using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

internal readonly record struct NarrativeCommandTemplatePart(
    string? LiteralText,
    string? DynamicBindingName,
    bool IsExpressionSlot)
{
    public static NarrativeCommandTemplatePart Literal(string text) => new(text, null, false);

    public static NarrativeCommandTemplatePart DynamicBinding(string variableName) => new(null, variableName, true);

    public static NarrativeCommandTemplatePart Expression() => new(null, null, true);
}

/// <summary>
/// Immutable metadata for a single command invocation (<c>&lt;&lt;...&gt;&gt;</c>) extracted from a Yarn node.
/// </summary>
public sealed record NarrativeCommandInvocation
{
    public NarrativeCommandInvocation(
        string commandName,
        string rawText,
        string documentName,
        int line,
        int column,
        IEnumerable<string>? tags = null,
        IEnumerable<NarrativeInvocationArgument>? arguments = null)
        : this(commandName, rawText, documentName, line, column, tags, arguments, templateParts: null)
    {
    }

    internal NarrativeCommandInvocation(
        string commandName,
        string rawText,
        string documentName,
        int line,
        int column,
        IEnumerable<string>? tags,
        IEnumerable<NarrativeInvocationArgument>? arguments,
        IReadOnlyList<NarrativeCommandTemplatePart>? templateParts)
    {
        ArgumentNullException.ThrowIfNull(commandName);
        ArgumentNullException.ThrowIfNull(rawText);
        if (string.IsNullOrWhiteSpace(documentName))
        {
            throw new ArgumentException("Document name cannot be null or whitespace.", nameof(documentName));
        }

        if (line < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(line), line, "Command line must be 1-based (>= 1).");
        }

        if (column < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(column), column, "Command column must be 1-based (>= 1).");
        }

        CommandName = commandName.Trim();
        RawText = rawText.Trim();
        DocumentName = documentName.Trim();
        Line = line;
        Column = column;
        Tags = new ReadOnlyCollection<string>(
            tags is null
                ? []
                : tags.Where(static t => !string.IsNullOrWhiteSpace(t)).Select(static t => t.Trim()).ToArray());
        Arguments = new ReadOnlyCollection<NarrativeInvocationArgument>(
            arguments is null ? [] : arguments.ToArray());
        TemplateParts = templateParts is null
            ? Array.Empty<NarrativeCommandTemplatePart>()
            : new ReadOnlyCollection<NarrativeCommandTemplatePart>(templateParts.ToArray());
    }

    public string CommandName { get; }

    public string RawText { get; }

    public string DocumentName { get; }

    /// <summary>1-based source line number.</summary>
    public int Line { get; }

    /// <summary>1-based source column number.</summary>
    public int Column { get; }

    public IReadOnlyList<string> Tags { get; }

    /// <summary>Parsed command arguments with exact 1-based source locations.</summary>
    public IReadOnlyList<NarrativeInvocationArgument> Arguments { get; }

    /// <summary>
    /// Internal ordered literal/interpolation segments preserved from the Yarn parse tree so runtime
    /// command resolution can match braced interpolations accurately without re-splitting arbitrary strings.
    /// </summary>
    internal IReadOnlyList<NarrativeCommandTemplatePart> TemplateParts { get; }
}
