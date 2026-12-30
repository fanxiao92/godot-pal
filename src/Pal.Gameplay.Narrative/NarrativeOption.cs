using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable dialogue option presented by <see cref="NarrativeStepper"/>.
/// Selectable options have <see cref="IsAvailable"/> set to <see langword="true"/> and a 0-based <see cref="OptionIndex"/>
/// matching <see cref="NarrativeStep.Options"/>; unavailable options appear in <see cref="NarrativeStep.AllOptions"/> with <see cref="OptionIndex"/> <c>-1</c>.
/// </summary>
public sealed record NarrativeOption
{
    public NarrativeOption(
        int optionIndex,
        int optionId,
        string lineId,
        string text,
        string rawText,
        string? speaker,
        IEnumerable<NarrativeMarkupAttribute>? attributes,
        IEnumerable<string>? metadata,
        bool isAvailable)
    {
        if (isAvailable && optionIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(optionIndex), optionIndex, "Available option index must be >= 0.");
        }

        if (!isAvailable && optionIndex != -1)
        {
            throw new ArgumentOutOfRangeException(nameof(optionIndex), optionIndex, "Unavailable option index must be -1.");
        }

        if (string.IsNullOrWhiteSpace(lineId))
        {
            throw new ArgumentException("Option line ID cannot be null or whitespace.", nameof(lineId));
        }

        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(rawText);

        OptionIndex = optionIndex;
        OptionId = optionId;
        LineId = lineId.Trim();
        Text = text;
        RawText = rawText;
        Speaker = string.IsNullOrWhiteSpace(speaker) ? null : speaker.Trim();
        Attributes = new ReadOnlyCollection<NarrativeMarkupAttribute>(
            attributes is null ? [] : attributes.ToArray());
        Metadata = new ReadOnlyCollection<string>(
            metadata is null ? [] : metadata.ToArray());
        IsAvailable = isAvailable;
    }

    /// <summary>0-based index into <see cref="NarrativeStep.Options"/>, or <c>-1</c> when <see cref="IsAvailable"/> is <see langword="false"/>.</summary>
    public int OptionIndex { get; }

    /// <summary>Yarn-assigned option identifier usable with <see cref="NarrativeStepper.SelectOptionById"/>.</summary>
    public int OptionId { get; }

    /// <summary>Yarn Stable Text Key (<c>line:...</c>).</summary>
    public string LineId { get; }

    /// <summary>Interpolated display text with markup tags and implicit speaker prefix removed.</summary>
    public string Text { get; }

    /// <summary>Interpolated text prior to markup stripping.</summary>
    public string RawText { get; }

    public string? Speaker { get; }

    public IReadOnlyList<NarrativeMarkupAttribute> Attributes { get; }

    public IReadOnlyList<string> Metadata { get; }

    public bool IsAvailable { get; }
}
