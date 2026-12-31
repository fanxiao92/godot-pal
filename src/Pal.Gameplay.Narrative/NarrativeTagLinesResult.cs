using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Result of pure in-memory line tagging via Yarn Spinner 3's built-in <c>Utility.TagLines</c>.
/// </summary>
public sealed class NarrativeTagLinesResult
{
    public NarrativeTagLinesResult(
        string taggedSource,
        IEnumerable<string> addedLineTags,
        IEnumerable<NarrativeDiagnostic> errors)
    {
        ArgumentNullException.ThrowIfNull(taggedSource);
        ArgumentNullException.ThrowIfNull(addedLineTags);
        ArgumentNullException.ThrowIfNull(errors);

        TaggedSource = taggedSource;
        AddedLineTags = new ReadOnlyCollection<string>(addedLineTags.ToArray());
        Errors = new ReadOnlyCollection<NarrativeDiagnostic>(errors.ToArray());
    }

    public bool IsSuccess => Errors.Count == 0;

    public string TaggedSource { get; }

    /// <summary>Stable Text Keys (<c>line:...</c>) newly generated and inserted by this tagging pass.</summary>
    public IReadOnlyList<string> AddedLineTags { get; }

    public IReadOnlyList<NarrativeDiagnostic> Errors { get; }
}
