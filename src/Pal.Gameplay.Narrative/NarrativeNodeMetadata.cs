using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable metadata exported for a single compiled Yarn node, enabling downstream static validation,
/// battle-script auditing, and read-only flowchart preview without re-parsing source text.
/// </summary>
public sealed class NarrativeNodeMetadata
{
    public NarrativeNodeMetadata(
        string title,
        string documentName,
        int titleLine,
        int headerStartLine,
        int bodyStartLine,
        int bodyEndLine,
        IEnumerable<KeyValuePair<string, string>> headerEntries,
        IEnumerable<string> tags,
        IEnumerable<NarrativeCommandInvocation> commands,
        IEnumerable<string> jumpTargets)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Node title cannot be null or whitespace.", nameof(title));
        }

        if (string.IsNullOrWhiteSpace(documentName))
        {
            throw new ArgumentException("Document name cannot be null or whitespace.", nameof(documentName));
        }

        ArgumentNullException.ThrowIfNull(headerEntries);
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(jumpTargets);

        Title = title.Trim();
        DocumentName = documentName.Trim();
        TitleLine = titleLine;
        HeaderStartLine = headerStartLine;
        BodyStartLine = bodyStartLine;
        BodyEndLine = bodyEndLine;

        var entriesList = headerEntries.ToArray();
        HeaderEntries = new ReadOnlyCollection<KeyValuePair<string, string>>(entriesList);

        var headersDict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entriesList)
        {
            headersDict[entry.Key] = entry.Value;
        }

        Headers = new ReadOnlyDictionary<string, string>(headersDict);
        Tags = new ReadOnlyCollection<string>(tags.ToArray());
        Commands = new ReadOnlyCollection<NarrativeCommandInvocation>(commands.ToArray());
        JumpTargets = new ReadOnlyCollection<string>(jumpTargets.ToArray());
    }

    public string Title { get; }

    public string DocumentName { get; }

    /// <summary>1-based line number of the node title header.</summary>
    public int TitleLine { get; }

    /// <summary>1-based line number where the node header block starts.</summary>
    public int HeaderStartLine { get; }

    /// <summary>1-based line number where the node body starts.</summary>
    public int BodyStartLine { get; }

    /// <summary>1-based line number where the node body ends.</summary>
    public int BodyEndLine { get; }

    /// <summary>Ordered header key-value pairs as authored on the node.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> HeaderEntries { get; }

    /// <summary>Read-only map of node header keys (e.g. <c>title</c>, <c>context</c>, <c>scene</c>, <c>map</c>, <c>tags</c>) to values.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>Parsed tag tokens from the node's <c>tags</c> header(s).</summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>Ordered command invocations extracted from the node body with exact source locations.</summary>
    public IReadOnlyList<NarrativeCommandInvocation> Commands { get; }

    /// <summary>Static destination node titles referenced by <c>&lt;&lt;jump&gt;&gt;</c> or <c>&lt;&lt;detour&gt;&gt;</c> statements.</summary>
    public IReadOnlyList<string> JumpTargets { get; }

    /// <summary>Convenience accessor for the <c>context</c> header value, if present.</summary>
    public string? Context => Headers.TryGetValue("context", out var value) ? value : null;

    public bool TryGetHeader(string key, [NotNullWhen(true)] out string? value)
    {
        if (string.IsNullOrEmpty(key))
        {
            value = null;
            return false;
        }

        return Headers.TryGetValue(key, out value);
    }
}
