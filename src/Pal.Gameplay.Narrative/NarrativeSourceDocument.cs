namespace Pal.Gameplay.Narrative;

/// <summary>
/// Pure in-memory Yarn source document (document name + text content, zero filesystem I/O).
/// </summary>
public sealed record NarrativeSourceDocument
{
    public NarrativeSourceDocument(string documentName, string content)
    {
        if (string.IsNullOrWhiteSpace(documentName))
        {
            throw new ArgumentException("Document name cannot be null or whitespace.", nameof(documentName));
        }

        ArgumentNullException.ThrowIfNull(content);

        DocumentName = documentName.Trim();
        Content = content;
    }

    public string DocumentName { get; }

    public string Content { get; }
}
