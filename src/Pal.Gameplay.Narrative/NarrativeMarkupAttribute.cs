using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable markup attribute parsed from a Yarn dialogue line or option (for example <c>[b]...[/b]</c> or <c>[wave amp=2]</c>).
/// </summary>
public sealed record NarrativeMarkupAttribute
{
    public NarrativeMarkupAttribute(
        string name,
        int position,
        int length,
        IReadOnlyDictionary<string, NarrativeValue>? properties = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Markup attribute name cannot be null or whitespace.", nameof(name));
        }

        if (position < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(position), position, "Position cannot be negative.");
        }

        if (length < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "Length cannot be negative.");
        }

        Name = name.Trim();
        Position = position;
        Length = length;
        Properties = new ReadOnlyDictionary<string, NarrativeValue>(
            properties is null
                ? new Dictionary<string, NarrativeValue>(StringComparer.Ordinal)
                : new Dictionary<string, NarrativeValue>(properties, StringComparer.Ordinal));
    }

    public string Name { get; }

    /// <summary>0-based character start offset in the stripped display text.</summary>
    public int Position { get; }

    /// <summary>Character length spanned by this attribute in the stripped display text.</summary>
    public int Length { get; }

    public IReadOnlyDictionary<string, NarrativeValue> Properties { get; }
}
