using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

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
}
