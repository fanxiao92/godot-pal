using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable string-table entry exported from compiled Yarn documents, keyed by Stable Text Key (<c>line:...</c>).
/// </summary>
public sealed record NarrativeStringEntry
{
    public NarrativeStringEntry(
        string lineId,
        string text,
        string nodeTitle,
        string documentName,
        int line,
        bool isImplicitTag,
        IEnumerable<string>? metadata = null,
        string? shadowLineId = null)
    {
        if (string.IsNullOrWhiteSpace(lineId))
        {
            throw new ArgumentException("Line ID cannot be null or whitespace.", nameof(lineId));
        }

        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(nodeTitle);
        ArgumentNullException.ThrowIfNull(documentName);

        if (line < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(line), line, "Line number cannot be negative.");
        }

        LineId = lineId.Trim();
        Text = text;
        NodeTitle = nodeTitle.Trim();
        DocumentName = documentName.Trim();
        Line = line;
        IsImplicitTag = isImplicitTag;
        Metadata = new ReadOnlyCollection<string>(
            metadata is null
                ? []
                : metadata.Where(static m => !string.IsNullOrWhiteSpace(m)).Select(static m => m.Trim()).ToArray());
        ShadowLineId = string.IsNullOrWhiteSpace(shadowLineId) ? null : shadowLineId.Trim();
    }

    public string LineId { get; }

    public string Text { get; }

    public string NodeTitle { get; }

    public string DocumentName { get; }

    /// <summary>1-based source line number.</summary>
    public int Line { get; }

    public bool IsImplicitTag { get; }

    public IReadOnlyList<string> Metadata { get; }

    public string? ShadowLineId { get; }
}
