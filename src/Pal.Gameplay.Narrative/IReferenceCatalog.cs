namespace Pal.Gameplay.Narrative;

/// <summary>
/// Pure in-memory read-only catalog used during offline static validation to verify existence of
/// external reference literals across global and header-scoped domains.
/// </summary>
public interface IReferenceCatalog
{
    bool ContainsGlobal(NarrativeReferenceDomainId domainId, string referenceId);

    bool ContainsScoped(
        NarrativeReferenceDomainId domainId,
        string scopeHeaderKey,
        string scopeHeaderValue,
        string referenceId);
}
