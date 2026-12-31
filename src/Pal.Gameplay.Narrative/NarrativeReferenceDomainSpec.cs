namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable specification for a host-declared external reference domain.
/// </summary>
public sealed record NarrativeReferenceDomainSpec
{
    private NarrativeReferenceDomainSpec(
        NarrativeReferenceDomainId id,
        NarrativeReferenceScopeMode scopeMode,
        string? scopeHeaderKey)
    {
        if (!id.IsValid)
        {
            throw new ArgumentException("Reference domain id must be valid.", nameof(id));
        }

        if (!Enum.IsDefined(scopeMode))
        {
            throw new ArgumentException("Scope mode must be a defined NarrativeReferenceScopeMode.", nameof(scopeMode));
        }

        if (scopeMode == NarrativeReferenceScopeMode.ScopedByHeader)
        {
            if (string.IsNullOrWhiteSpace(scopeHeaderKey))
            {
                throw new ArgumentException("ScopedByHeader requires a non-empty scope header key.", nameof(scopeHeaderKey));
            }

            var trimmedKey = scopeHeaderKey.Trim();
            if (trimmedKey.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException("Scope header key cannot contain whitespace.", nameof(scopeHeaderKey));
            }

            ScopeHeaderKey = trimmedKey;
        }
        else
        {
            ScopeHeaderKey = null;
        }

        Id = id;
        ScopeMode = scopeMode;
    }

    public NarrativeReferenceDomainId Id { get; }

    public NarrativeReferenceScopeMode ScopeMode { get; }

    /// <summary>
    /// Node header key scoping lookups when <see cref="ScopeMode"/> is <see cref="NarrativeReferenceScopeMode.ScopedByHeader"/>;
    /// otherwise <see langword="null"/>.
    /// </summary>
    public string? ScopeHeaderKey { get; }

    public static NarrativeReferenceDomainSpec Global(NarrativeReferenceDomainId id) =>
        new(id, NarrativeReferenceScopeMode.Global, scopeHeaderKey: null);

    public static NarrativeReferenceDomainSpec ScopedByHeader(NarrativeReferenceDomainId id, string headerKey) =>
        new(id, NarrativeReferenceScopeMode.ScopedByHeader, headerKey);
}
