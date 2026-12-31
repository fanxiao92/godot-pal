using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable dialogue line payload surfaced by <see cref="NarrativeStepper"/>.
/// Carries the Stable Text Key (<see cref="LineId"/>), interpolated display text, speaker metadata, and parsed markup attributes.
/// </summary>
public sealed record NarrativeLinePayload
{
    public NarrativeLinePayload(
        string lineId,
        string text,
        string rawText,
        string? speaker,
        IEnumerable<NarrativeMarkupAttribute>? attributes,
        IEnumerable<string>? metadata,
        string nodeTitle,
        string documentName,
        int sourceLine)
    {
        if (string.IsNullOrWhiteSpace(lineId))
        {
            throw new ArgumentException("Line ID cannot be null or whitespace.", nameof(lineId));
        }

        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(rawText);
        ArgumentNullException.ThrowIfNull(nodeTitle);
        ArgumentNullException.ThrowIfNull(documentName);

        if (sourceLine < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceLine), sourceLine, "Source line cannot be negative.");
        }

        LineId = lineId.Trim();
        Text = text;
        RawText = rawText;
        Speaker = string.IsNullOrWhiteSpace(speaker) ? null : speaker.Trim();
        Attributes = new ReadOnlyCollection<NarrativeMarkupAttribute>(
            attributes is null ? [] : attributes.ToArray());
        Metadata = new ReadOnlyCollection<string>(
            metadata is null ? [] : metadata.ToArray());
        NodeTitle = nodeTitle.Trim();
        DocumentName = documentName.Trim();
        SourceLine = sourceLine;
    }

    /// <summary>Yarn Stable Text Key (<c>line:...</c>).</summary>
    public string LineId { get; }

    /// <summary>Interpolated display text with markup tags and implicit <c>"Speaker: "</c> prefix removed.</summary>
    public string Text { get; }

    /// <summary>Interpolated text prior to markup stripping.</summary>
    public string RawText { get; }

    /// <summary>Speaker name extracted from implicit <c>Speaker: ...</c> prefix or <c>[character]</c> attribute, if any.</summary>
    public string? Speaker { get; }

    /// <summary>Parsed markup attributes aligned to <see cref="Text"/> offsets.</summary>
    public IReadOnlyList<NarrativeMarkupAttribute> Attributes { get; }

    /// <summary>Line-level hashtag metadata from the Yarn string table (excluding <c>line:</c>).</summary>
    public IReadOnlyList<string> Metadata { get; }

    public string NodeTitle { get; }

    public string DocumentName { get; }

    /// <summary>1-based source line number, or 0 if unavailable.</summary>
    public int SourceLine { get; }
}
