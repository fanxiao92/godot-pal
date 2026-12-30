using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable, game-agnostic schema registry declaring valid execution contexts, external reference domains,
/// commands, read-only queries, and runtime-resolved dynamic bindings for a host project.
/// </summary>
public sealed class NarrativeSchemaRegistry
{
    internal NarrativeSchemaRegistry(
        FrozenSet<NarrativeContextId> contexts,
        FrozenDictionary<NarrativeReferenceDomainId, NarrativeReferenceDomainSpec> referenceDomains,
        FrozenDictionary<string, NarrativeCommandSchema> commands,
        FrozenDictionary<string, NarrativeQuerySchema> queries,
        FrozenDictionary<string, NarrativeDynamicBindingSchema> dynamicBindings,
        FrozenSet<string> scopeHeaderKeys)
    {
        Contexts = contexts;
        ReferenceDomains = referenceDomains;
        Commands = commands;
        Queries = queries;
        DynamicBindings = dynamicBindings;
        ScopeHeaderKeys = scopeHeaderKeys;
    }

    public IReadOnlySet<NarrativeContextId> Contexts { get; }

    public IReadOnlyDictionary<NarrativeReferenceDomainId, NarrativeReferenceDomainSpec> ReferenceDomains { get; }

    public IReadOnlyDictionary<string, NarrativeCommandSchema> Commands { get; }

    public IReadOnlyDictionary<string, NarrativeQuerySchema> Queries { get; }

    public IReadOnlyDictionary<string, NarrativeDynamicBindingSchema> DynamicBindings { get; }

    /// <summary>All distinct node header keys referenced by <see cref="NarrativeReferenceScopeMode.ScopedByHeader"/> domains.</summary>
    public IReadOnlySet<string> ScopeHeaderKeys { get; }

    public bool IsContextRegistered(NarrativeContextId contextId) =>
        contextId.IsValid && Contexts.Contains(contextId);

    public bool TryGetReferenceDomain(
        NarrativeReferenceDomainId domainId,
        [NotNullWhen(true)] out NarrativeReferenceDomainSpec? spec)
    {
        if (!domainId.IsValid)
        {
            spec = null;
            return false;
        }

        return ReferenceDomains.TryGetValue(domainId, out spec);
    }

    public bool TryGetCommand(string commandName, [NotNullWhen(true)] out NarrativeCommandSchema? schema)
    {
        if (string.IsNullOrEmpty(commandName))
        {
            schema = null;
            return false;
        }

        return Commands.TryGetValue(commandName, out schema);
    }

    public bool TryGetQuery(string queryName, [NotNullWhen(true)] out NarrativeQuerySchema? schema)
    {
        if (string.IsNullOrEmpty(queryName))
        {
            schema = null;
            return false;
        }

        return Queries.TryGetValue(queryName, out schema);
    }

    public bool TryGetDynamicBinding(string variableName, [NotNullWhen(true)] out NarrativeDynamicBindingSchema? schema)
    {
        if (string.IsNullOrEmpty(variableName))
        {
            schema = null;
            return false;
        }

        return DynamicBindings.TryGetValue(variableName, out schema);
    }
}

/// <summary>
/// Fluent builder for constructing a validated, immutable <see cref="NarrativeSchemaRegistry"/>.
/// </summary>
public sealed class NarrativeSchemaRegistryBuilder
{
    private readonly HashSet<NarrativeContextId> _contexts = [];
    private readonly Dictionary<NarrativeReferenceDomainId, NarrativeReferenceDomainSpec> _referenceDomains = [];
    private readonly Dictionary<string, NarrativeCommandSchema> _commands = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NarrativeQuerySchema> _queries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NarrativeDynamicBindingSchema> _dynamicBindings = new(StringComparer.Ordinal);

    public NarrativeSchemaRegistryBuilder RegisterContext(NarrativeContextId contextId)
    {
        if (!contextId.IsValid)
        {
            throw new ArgumentException("Context id must be valid.", nameof(contextId));
        }

        if (!_contexts.Add(contextId))
        {
            throw new ArgumentException($"Execution context '{contextId.Value}' is already registered.", nameof(contextId));
        }

        return this;
    }

    public NarrativeSchemaRegistryBuilder RegisterReferenceDomain(NarrativeReferenceDomainSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        if (!_referenceDomains.TryAdd(spec.Id, spec))
        {
            throw new ArgumentException($"Reference domain '{spec.Id.Value}' is already registered.", nameof(spec));
        }

        return this;
    }

    public NarrativeSchemaRegistryBuilder RegisterCommand(NarrativeCommandSchema command)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!_commands.TryAdd(command.Name, command))
        {
            throw new ArgumentException($"Command '{command.Name}' is already registered.", nameof(command));
        }

        return this;
    }

    public NarrativeSchemaRegistryBuilder RegisterQuery(NarrativeQuerySchema query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!_queries.TryAdd(query.Name, query))
        {
            throw new ArgumentException($"Query '{query.Name}' is already registered.", nameof(query));
        }

        return this;
    }

    public NarrativeSchemaRegistryBuilder RegisterDynamicBinding(NarrativeDynamicBindingSchema binding)
    {
        ArgumentNullException.ThrowIfNull(binding);

        if (!_dynamicBindings.TryAdd(binding.VariableName, binding))
        {
            throw new ArgumentException($"Dynamic binding '{binding.VariableName}' is already registered.", nameof(binding));
        }

        return this;
    }

    public NarrativeSchemaRegistry Build()
    {
        foreach (var command in _commands.Values)
        {
            foreach (var context in command.AllowedContexts)
            {
                if (!_contexts.Contains(context))
                {
                    throw new InvalidOperationException(
                        $"Command '{command.Name}' references unregistered execution context '{context.Value}'.");
                }
            }

            foreach (var param in command.Parameters)
            {
                if (param.Type.IsReferenceDomain && !_referenceDomains.ContainsKey(param.Type.ReferenceDomain))
                {
                    throw new InvalidOperationException(
                        $"Command '{command.Name}' parameter '{param.Name}' references unregistered domain '{param.Type.ReferenceDomain.Value}'.");
                }
            }
        }

        foreach (var query in _queries.Values)
        {
            foreach (var context in query.AllowedContexts)
            {
                if (!_contexts.Contains(context))
                {
                    throw new InvalidOperationException(
                        $"Query '{query.Name}' references unregistered execution context '{context.Value}'.");
                }
            }

            foreach (var param in query.Parameters)
            {
                if (param.Type.IsReferenceDomain && !_referenceDomains.ContainsKey(param.Type.ReferenceDomain))
                {
                    throw new InvalidOperationException(
                        $"Query '{query.Name}' parameter '{param.Name}' references unregistered domain '{param.Type.ReferenceDomain.Value}'.");
                }
            }
        }

        foreach (var binding in _dynamicBindings.Values)
        {
            if (binding.ValueType.IsReferenceDomain && !_referenceDomains.ContainsKey(binding.ValueType.ReferenceDomain))
            {
                throw new InvalidOperationException(
                    $"Dynamic binding '{binding.VariableName}' references unregistered domain '{binding.ValueType.ReferenceDomain.Value}'.");
            }
        }

        var scopeHeaderKeys = _referenceDomains.Values
            .Where(static d => d.ScopeMode == NarrativeReferenceScopeMode.ScopedByHeader && d.ScopeHeaderKey is not null)
            .Select(static d => d.ScopeHeaderKey!)
            .ToFrozenSet(StringComparer.Ordinal);

        return new NarrativeSchemaRegistry(
            _contexts.ToFrozenSet(),
            _referenceDomains.ToFrozenDictionary(),
            _commands.ToFrozenDictionary(StringComparer.Ordinal),
            _queries.ToFrozenDictionary(StringComparer.Ordinal),
            _dynamicBindings.ToFrozenDictionary(StringComparer.Ordinal),
            scopeHeaderKeys);
    }
}
