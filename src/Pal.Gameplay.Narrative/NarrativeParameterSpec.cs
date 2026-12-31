namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable parameter specification for a narrative command or query schema.
/// </summary>
public sealed record NarrativeParameterSpec
{
    public NarrativeParameterSpec(string name, NarrativeValueType type)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Parameter name cannot be null or whitespace.", nameof(name));
        }

        if (!type.IsValid)
        {
            throw new ArgumentException("Parameter type must be a valid NarrativeValueType.", nameof(type));
        }

        Name = name.Trim();
        Type = type;
    }

    public string Name { get; }

    public NarrativeValueType Type { get; }
}
