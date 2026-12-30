using Yarn.Compiler;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Pure in-memory thin wrapper over Yarn Spinner 3's built-in <see cref="Utility.TagLines(string, HashSet{string}?, ILineTagGenerator?, ILineTagGenerator.TagAbortBehaviour)"/>
/// to add <c>#line:id</c> Stable Text Keys to untagged Yarn drafts without touching the filesystem.
/// </summary>
public static class NarrativeLineTagger
{
    public static NarrativeTagLinesResult TagLines(
        NarrativeSourceDocument document,
        IEnumerable<string>? excludedLineIds = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return TagLines(document.Content, excludedLineIds, document.DocumentName);
    }

    public static NarrativeTagLinesResult TagLines(
        string source,
        IEnumerable<string>? excludedLineIds = null,
        string? documentName = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        var initialExcluded = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? workingExcluded = null;
        if (excludedLineIds is not null)
        {
            workingExcluded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in excludedLineIds)
            {
                if (!string.IsNullOrWhiteSpace(id))
                {
                    var trimmed = id.Trim();
                    initialExcluded.Add(trimmed);
                    workingExcluded.Add(trimmed);
                }
            }
        }

        // Delegate directly to Yarn Spinner 3's built-in line tagger (zero custom ILineTagGenerator, zero disk I/O).
        var (taggedText, returnedTags, exceptions) = Utility.TagLines(
            source,
            excludedLineIDs: workingExcluded,
            lineTagGenerator: null);

        var docName = documentName?.Trim() ?? string.Empty;
        var mappedErrors = new List<NarrativeDiagnostic>();
        if (exceptions is not null)
        {
            foreach (var ex in exceptions)
            {
                if (ex is null)
                {
                    continue;
                }

                var message = string.IsNullOrWhiteSpace(ex.Message)
                    ? "Failed to generate Yarn line tag."
                    : ex.Message.Trim();

                mappedErrors.Add(new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.YarnLineTagError,
                    message,
                    docName));
            }
        }

        // Utility.TagLines returns the union of the passed-in excludedLineIDs and newly generated tags;
        // subtract initialExcluded so callers get the exact tags newly generated in this pass.
        var addedTags = returnedTags is null
            ? Array.Empty<string>()
            : returnedTags
                .Where(static t => !string.IsNullOrWhiteSpace(t))
                .Select(static t => t.Trim())
                .Where(t => !initialExcluded.Contains(t))
                .ToArray();

        return new NarrativeTagLinesResult(
            taggedText ?? source,
            addedTags,
            mappedErrors);
    }
}
