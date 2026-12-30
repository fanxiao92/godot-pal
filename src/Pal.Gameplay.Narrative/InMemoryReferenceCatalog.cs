using System.Collections.Frozen;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable in-memory implementation of <see cref="IReferenceCatalog"/> suitable for offline validation,
/// tests, and host adapters projecting static tables or scene indices.
/// </summary>
public sealed class InMemoryReferenceCatalog : IReferenceCatalog
{
    private readonly FrozenDictionary<NarrativeReferenceDomainId, FrozenSet<string>> _globalEntries;
    private readonly FrozenDictionary<ScopedCatalogKey, FrozenSet<string>> _scopedEntries;

    internal InMemoryReferenceCatalog(
        FrozenDictionary<NarrativeReferenceDomainId, FrozenSet<string>> globalEntries,
        FrozenDictionary<ScopedCatalogKey, FrozenSet<string>> scopedEntries)
    {
        _globalEntries = globalEntries;
        _scopedEntries = scopedEntries;
    }

    public bool ContainsGlobal(NarrativeReferenceDomainId domainId, string referenceId)
    {
        if (!domainId.IsValid || string.IsNullOrEmpty(referenceId))
        {
            return false;
        }

        return _globalEntries.TryGetValue(domainId, out var ids) && ids.Contains(referenceId);
    }

    public bool ContainsScoped(
        NarrativeReferenceDomainId domainId,
        string scopeHeaderKey,
        string scopeHeaderValue,
        string referenceId)
    {
        if (!domainId.IsValid
            || string.IsNullOrEmpty(scopeHeaderKey)
            || string.IsNullOrEmpty(scopeHeaderValue)
            || string.IsNullOrEmpty(referenceId))
        {
            return false;
        }

        var key = new ScopedCatalogKey(domainId, scopeHeaderKey, scopeHeaderValue);
        return _scopedEntries.TryGetValue(key, out var ids) && ids.Contains(referenceId);
    }

    internal readonly record struct ScopedCatalogKey(
        NarrativeReferenceDomainId DomainId,
        string ScopeHeaderKey,
        string ScopeHeaderValue);
}

/// <summary>
/// Fluent builder for creating an immutable <see cref="InMemoryReferenceCatalog"/>.
/// </summary>
public sealed class InMemoryReferenceCatalogBuilder
{
    private readonly Dictionary<NarrativeReferenceDomainId, HashSet<string>> _globalEntries = [];
    private readonly Dictionary<InMemoryReferenceCatalog.ScopedCatalogKey, HashSet<string>> _scopedEntries = [];

    public InMemoryReferenceCatalogBuilder AddGlobal(NarrativeReferenceDomainId domainId, string referenceId)
    {
        if (!domainId.IsValid)
        {
            throw new ArgumentException("Reference domain id must be valid.", nameof(domainId));
        }

        if (string.IsNullOrWhiteSpace(referenceId))
        {
            throw new ArgumentException("Reference id cannot be null or whitespace.", nameof(referenceId));
        }

        if (!_globalEntries.TryGetValue(domainId, out var set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            _globalEntries[domainId] = set;
        }

        set.Add(referenceId.Trim());
        return this;
    }

    public InMemoryReferenceCatalogBuilder AddGlobalRange(
        NarrativeReferenceDomainId domainId,
        IEnumerable<string> referenceIds)
    {
        ArgumentNullException.ThrowIfNull(referenceIds);
        foreach (var id in referenceIds)
        {
            AddGlobal(domainId, id);
        }

        return this;
    }

    public InMemoryReferenceCatalogBuilder AddScoped(
        NarrativeReferenceDomainId domainId,
        string scopeHeaderKey,
        string scopeHeaderValue,
        string referenceId)
    {
        if (!domainId.IsValid)
        {
            throw new ArgumentException("Reference domain id must be valid.", nameof(domainId));
        }

        if (string.IsNullOrWhiteSpace(scopeHeaderKey))
        {
            throw new ArgumentException("Scope header key cannot be null or whitespace.", nameof(scopeHeaderKey));
        }

        if (string.IsNullOrWhiteSpace(scopeHeaderValue))
        {
            throw new ArgumentException("Scope header value cannot be null or whitespace.", nameof(scopeHeaderValue));
        }

        if (string.IsNullOrWhiteSpace(referenceId))
        {
            throw new ArgumentException("Reference id cannot be null or whitespace.", nameof(referenceId));
        }

        var key = new InMemoryReferenceCatalog.ScopedCatalogKey(
            domainId,
            scopeHeaderKey.Trim(),
            scopeHeaderValue.Trim());

        if (!_scopedEntries.TryGetValue(key, out var set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            _scopedEntries[key] = set;
        }

        set.Add(referenceId.Trim());
        return this;
    }

    public InMemoryReferenceCatalogBuilder AddScopedRange(
        NarrativeReferenceDomainId domainId,
        string scopeHeaderKey,
        string scopeHeaderValue,
        IEnumerable<string> referenceIds)
    {
        ArgumentNullException.ThrowIfNull(referenceIds);
        foreach (var id in referenceIds)
        {
            AddScoped(domainId, scopeHeaderKey, scopeHeaderValue, id);
        }

        return this;
    }

    public InMemoryReferenceCatalog Build()
    {
        var globalFrozen = _globalEntries.ToFrozenDictionary(
            static kv => kv.Key,
            static kv => kv.Value.ToFrozenSet(StringComparer.Ordinal));

        var scopedFrozen = _scopedEntries.ToFrozenDictionary(
            static kv => kv.Key,
            static kv => kv.Value.ToFrozenSet(StringComparer.Ordinal));

        return new InMemoryReferenceCatalog(globalFrozen, scopedFrozen);
    }
}
