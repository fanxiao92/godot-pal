using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable strongly typed command payload dispatched by <see cref="NarrativeStepper"/>.
/// Carries resolved typed arguments, schema skip semantics, monotonic receipt token, and source location metadata.
/// </summary>
public sealed record NarrativeCommandPayload
{
    public NarrativeCommandPayload(
        NarrativeCommandToken token,
        string commandName,
        string rawText,
        IEnumerable<NarrativeValue> arguments,
        IReadOnlyDictionary<string, NarrativeValue>? namedArguments,
        NarrativeSkipBehavior skipBehavior,
        bool stopsSkip,
        bool isSkipMode,
        string nodeTitle,
        string documentName,
        int sourceLine,
        int sourceColumn)
    {
        if (!token.IsValid)
        {
            throw new ArgumentException("Command token must be valid.", nameof(token));
        }

        if (string.IsNullOrWhiteSpace(commandName))
        {
            throw new ArgumentException("Command name cannot be null or whitespace.", nameof(commandName));
        }

        ArgumentNullException.ThrowIfNull(rawText);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(nodeTitle);
        ArgumentNullException.ThrowIfNull(documentName);

        if (!Enum.IsDefined(skipBehavior))
        {
            throw new ArgumentException("SkipBehavior must be a defined NarrativeSkipBehavior.", nameof(skipBehavior));
        }

        if (sourceLine < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceLine), sourceLine, "Source line cannot be negative.");
        }

        if (sourceColumn < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceColumn), sourceColumn, "Source column cannot be negative.");
        }

        Token = token;
        CommandName = commandName.Trim();
        RawText = rawText.Trim();
        Arguments = new ReadOnlyCollection<NarrativeValue>(arguments.ToArray());
        NamedArguments = new ReadOnlyDictionary<string, NarrativeValue>(
            namedArguments is null
                ? new Dictionary<string, NarrativeValue>(StringComparer.Ordinal)
                : new Dictionary<string, NarrativeValue>(namedArguments, StringComparer.Ordinal));
        SkipBehavior = skipBehavior;
        StopsSkip = stopsSkip;
        IsSkipMode = isSkipMode;
        NodeTitle = nodeTitle.Trim();
        DocumentName = documentName.Trim();
        SourceLine = sourceLine;
        SourceColumn = sourceColumn;
    }

    public NarrativeCommandToken Token { get; }

    public string CommandName { get; }

    public string RawText { get; }

    public IReadOnlyList<NarrativeValue> Arguments { get; }

    public IReadOnlyDictionary<string, NarrativeValue> NamedArguments { get; }

    public NarrativeSkipBehavior SkipBehavior { get; }

    public bool StopsSkip { get; }

    public bool IsSkipMode { get; }

    public string NodeTitle { get; }

    public string DocumentName { get; }

    /// <summary>1-based source line number, or 0 if unavailable.</summary>
    public int SourceLine { get; }

    /// <summary>1-based source column number, or 0 if unavailable.</summary>
    public int SourceColumn { get; }

    public NarrativeValue GetArgument(int index) => Arguments[index];

    public bool TryGetArgument(string parameterName, out NarrativeValue value)
    {
        if (string.IsNullOrEmpty(parameterName))
        {
            value = NarrativeValue.Invalid;
            return false;
        }

        return NamedArguments.TryGetValue(parameterName, out value);
    }

    internal NarrativeCommandPayload WithSkipSnap(NarrativeCommandToken newToken) =>
        new(
            token: newToken,
            commandName: CommandName,
            rawText: RawText,
            arguments: Arguments,
            namedArguments: NamedArguments,
            skipBehavior: SkipBehavior,
            stopsSkip: StopsSkip,
            isSkipMode: true,
            nodeTitle: NodeTitle,
            documentName: DocumentName,
            sourceLine: SourceLine,
            sourceColumn: SourceColumn);
}
