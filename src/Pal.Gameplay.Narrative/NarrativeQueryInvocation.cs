using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable metadata for a single registered query function invocation extracted from a Yarn node.
/// </summary>
public sealed record NarrativeQueryInvocation
{
    public NarrativeQueryInvocation(
        string queryName,
        string documentName,
        int line,
        int column,
        IEnumerable<NarrativeInvocationArgument>? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(queryName))
        {
            throw new ArgumentException("Query name cannot be null or whitespace.", nameof(queryName));
        }

        if (string.IsNullOrWhiteSpace(documentName))
        {
            throw new ArgumentException("Document name cannot be null or whitespace.", nameof(documentName));
        }

        if (line < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(line), line, "Query line must be 1-based (>= 1).");
        }

        if (column < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(column), column, "Query column must be 1-based (>= 1).");
        }

        QueryName = queryName.Trim();
        DocumentName = documentName.Trim();
        Line = line;
        Column = column;
        Arguments = new ReadOnlyCollection<NarrativeInvocationArgument>(
            arguments is null ? [] : arguments.ToArray());
    }

    public string QueryName { get; }

    public string DocumentName { get; }

    /// <summary>1-based source line number.</summary>
    public int Line { get; }

    /// <summary>1-based source column number.</summary>
    public int Column { get; }

    public IReadOnlyList<NarrativeInvocationArgument> Arguments { get; }
}
