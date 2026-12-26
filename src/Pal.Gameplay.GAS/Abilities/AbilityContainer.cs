using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Standalone mutable gameplay ability container supporting multi-source ability granting with
/// deduplicated exposure by canonical <c>AbilityId</c>, provenance queries, deterministic handle
/// and source revocation, and synchronous activation across an atomic commit boundary.
/// </summary>
public sealed class AbilityContainer
{
    private readonly GameplayTagSet _tags;
    private readonly AttributeSet _attributes;
    private readonly EffectContainer _effects;
    private readonly GrantHandleGenerator _handleGenerator;
    private readonly IGasDispatchCoordinator? _sharedDispatchCoordinator;
    private readonly AbilitySystem? _caster;

    private readonly Dictionary<GrantHandle, AbilityGrantRecord> _grantsByHandle = [];
    private readonly Dictionary<string, List<GrantHandle>> _handlesByAbilityId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<GrantSource, List<GrantHandle>> _handlesBySource = [];
    private readonly HashSet<GrantHandle> _revokedHandles = [];

    public AbilityContainer(
        GameplayTagSet tags,
        AttributeSet attributes,
        EffectContainer effects,
        GasDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(registry);

        _tags = tags;
        _attributes = attributes;
        _effects = effects;
        Registry = registry;
        _handleGenerator = new GrantHandleGenerator();
        _sharedDispatchCoordinator = null;
        _caster = null;
    }

    internal AbilityContainer(
        GameplayTagSet tags,
        AttributeSet attributes,
        EffectContainer effects,
        GasDefinitionRegistry registry,
        GrantHandleGenerator handleGenerator,
        IGasDispatchCoordinator dispatchCoordinator,
        AbilitySystem? caster)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(handleGenerator);
        ArgumentNullException.ThrowIfNull(dispatchCoordinator);

        _tags = tags;
        _attributes = attributes;
        _effects = effects;
        Registry = registry;
        _handleGenerator = handleGenerator;
        _sharedDispatchCoordinator = dispatchCoordinator;
        _caster = caster;
    }

    public GasDefinitionRegistry Registry { get; }

    public int ActiveGrantCount => _grantsByHandle.Count;

    public int GrantedAbilityCount => _handlesByAbilityId.Count;

    public GrantResult GrantAbility(string abilityId, GrantSource source)
    {
        if (!source.IsValid)
        {
            return GrantResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (string.IsNullOrWhiteSpace(abilityId) || !Registry.TryGetAbility(abilityId, out var definition))
        {
            return GrantResult.Failure(
                GasFailureReason.UnknownAbility,
                $"Ability '{abilityId}' is not registered in this GasDefinitionRegistry.");
        }

        var handle = _handleGenerator.Next();
        var record = new AbilityGrantRecord(handle, definition.AbilityId, source);
        InsertRecord(record);
        return GrantResult.Success(handle);
    }

    public GasResult Revoke(GrantHandle handle)
    {
        if (!handle.IsValid)
        {
            return GasResult.Failure(GasFailureReason.InvalidHandle, "GrantHandle must be valid.");
        }

        if (!_grantsByHandle.TryGetValue(handle, out var record))
        {
            return _revokedHandles.Contains(handle)
                ? GasResult.Failure(GasFailureReason.AlreadyRevoked, $"GrantHandle {handle} was already revoked.")
                : GasResult.Failure(GasFailureReason.InvalidHandle, $"GrantHandle {handle} is not recognized by this AbilityContainer.");
        }

        RemoveRecord(record);
        return GasResult.Success();
    }

    public AbilityRevokeBySourceResult RevokeBySource(GrantSource source)
    {
        if (!source.IsValid)
        {
            return AbilityRevokeBySourceResult.Failure(
                GasFailureReason.InvalidSource,
                "GrantSource must have a valid non-whitespace id.");
        }

        if (!_handlesBySource.TryGetValue(source, out var sourceHandles) || sourceHandles.Count == 0)
        {
            return AbilityRevokeBySourceResult.Success(source, ReadOnlyCollection<AbilityGrantRecord>.Empty);
        }

        var revoked = new AbilityGrantRecord[sourceHandles.Count];
        for (var i = 0; i < sourceHandles.Count; i++)
        {
            revoked[i] = _grantsByHandle[sourceHandles[i]];
        }

        Array.Sort(revoked, static (left, right) => left.Handle.CompareTo(right.Handle));
        for (var i = 0; i < revoked.Length; i++)
        {
            RemoveRecord(revoked[i]);
        }

        return AbilityRevokeBySourceResult.Success(source, revoked);
    }

    public bool HasAbility(string abilityId)
        => !string.IsNullOrWhiteSpace(abilityId)
            && _handlesByAbilityId.TryGetValue(abilityId, out var handles)
            && handles.Count > 0;

    public bool TryGetGrant(GrantHandle handle, out AbilityGrantRecord grant)
    {
        if (handle.IsValid && _grantsByHandle.TryGetValue(handle, out grant))
        {
            return true;
        }

        grant = default;
        return false;
    }

    public IReadOnlyList<AbilityDefinition> GetGrantedAbilities()
    {
        if (_handlesByAbilityId.Count == 0)
        {
            return ReadOnlyCollection<AbilityDefinition>.Empty;
        }

        var definitions = new AbilityDefinition[_handlesByAbilityId.Count];
        var index = 0;
        foreach (var abilityId in _handlesByAbilityId.Keys)
        {
            definitions[index++] = Registry.GetAbility(abilityId);
        }

        if (definitions.Length > 1)
        {
            Array.Sort(
                definitions,
                static (left, right) =>
                {
                    var cmp = StringComparer.OrdinalIgnoreCase.Compare(left.AbilityId, right.AbilityId);
                    return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.AbilityId, right.AbilityId);
                });
        }

        return Array.AsReadOnly(definitions);
    }

    public IReadOnlyList<AbilityGrantRecord> GetActiveGrants()
    {
        if (_grantsByHandle.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        var records = new AbilityGrantRecord[_grantsByHandle.Count];
        var index = 0;
        foreach (var record in _grantsByHandle.Values)
        {
            records[index++] = record;
        }

        if (records.Length > 1)
        {
            Array.Sort(records, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        return Array.AsReadOnly(records);
    }

    public IReadOnlyList<AbilityGrantRecord> GetAbilityGrants(string abilityId)
    {
        if (string.IsNullOrWhiteSpace(abilityId)
            || !_handlesByAbilityId.TryGetValue(abilityId, out var handles)
            || handles.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        var records = new AbilityGrantRecord[handles.Count];
        for (var i = 0; i < handles.Count; i++)
        {
            records[i] = _grantsByHandle[handles[i]];
        }

        if (records.Length > 1)
        {
            Array.Sort(records, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        return Array.AsReadOnly(records);
    }

    public IReadOnlyList<AbilityGrantRecord> GetGrantsBySource(GrantSource source)
    {
        if (!source.IsValid
            || !_handlesBySource.TryGetValue(source, out var handles)
            || handles.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        var records = new AbilityGrantRecord[handles.Count];
        for (var i = 0; i < handles.Count; i++)
        {
            records[i] = _grantsByHandle[handles[i]];
        }

        if (records.Length > 1)
        {
            Array.Sort(records, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        return Array.AsReadOnly(records);
    }

    public IReadOnlyList<AbilityGrantRecord> GetGrantsByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || _grantsByHandle.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        List<AbilityGrantRecord>? matches = null;
        foreach (var record in _grantsByHandle.Values)
        {
            if (string.Equals(record.Source.Category, category, StringComparison.Ordinal))
            {
                matches ??= [];
                matches.Add(record);
            }
        }

        if (matches is null || matches.Count == 0)
        {
            return ReadOnlyCollection<AbilityGrantRecord>.Empty;
        }

        matches.Sort(static (left, right) => left.Handle.CompareTo(right.Handle));
        return Array.AsReadOnly(matches.ToArray());
    }

    private void InsertRecord(AbilityGrantRecord record)
    {
        _grantsByHandle.Add(record.Handle, record);

        if (!_handlesByAbilityId.TryGetValue(record.AbilityId, out var abilityHandles))
        {
            abilityHandles = [];
            _handlesByAbilityId.Add(record.AbilityId, abilityHandles);
        }

        abilityHandles.Add(record.Handle);

        if (!_handlesBySource.TryGetValue(record.Source, out var sourceHandles))
        {
            sourceHandles = [];
            _handlesBySource.Add(record.Source, sourceHandles);
        }

        sourceHandles.Add(record.Handle);
    }

    private void RemoveRecord(AbilityGrantRecord record)
    {
        _grantsByHandle.Remove(record.Handle);
        _revokedHandles.Add(record.Handle);

        if (_handlesByAbilityId.TryGetValue(record.AbilityId, out var abilityHandles))
        {
            abilityHandles.Remove(record.Handle);
            if (abilityHandles.Count == 0)
            {
                _handlesByAbilityId.Remove(record.AbilityId);
            }
        }

        if (_handlesBySource.TryGetValue(record.Source, out var sourceHandles))
        {
            sourceHandles.Remove(record.Handle);
            if (sourceHandles.Count == 0)
            {
                _handlesBySource.Remove(record.Source);
            }
        }
    }
}
