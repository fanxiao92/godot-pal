namespace Pal.Gameplay.GAS;

/// <summary>
/// Stable semantic provenance identifying the origin of a granted tag or attribute modifier,
/// with an optional category for grouped filtering or revocation.
/// </summary>
public readonly record struct GrantSource
{
    public GrantSource(string id, string? category = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Grant source id cannot be null or whitespace.", nameof(id));
        }

        if (category is not null && string.IsNullOrWhiteSpace(category))
        {
            throw new ArgumentException("Grant source category cannot be empty or whitespace when specified.", nameof(category));
        }

        Id = id;
        Category = category;
    }

    public string Id { get; }

    public string? Category { get; }

    public bool IsValid => !string.IsNullOrWhiteSpace(Id);

    public override string ToString()
    {
        if (!IsValid)
        {
            return "<invalid>";
        }

        return Category is null ? Id : $"{Category}:{Id}";
    }
}
