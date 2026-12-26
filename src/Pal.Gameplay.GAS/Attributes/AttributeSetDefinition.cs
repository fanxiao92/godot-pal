using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable, shareable schema-first collection of <see cref="AttributeDefinition"/> declarations
/// with a precomputed deterministic DAG evaluation order for dynamic upper-bound propagation.
/// </summary>
public sealed class AttributeSetDefinition
{
    private readonly AttributeDefinition[] _attributes;
    private readonly AttributeDefinition[] _evaluationOrder;
    private readonly Dictionary<string, int> _indexById;
    private readonly int[] _maxAttributeIndices;
    private readonly int[] _topologicalOrderIndices;
    private readonly int[][] _directDependents;

    public AttributeSetDefinition(IEnumerable<AttributeDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        if (!AttributeSetValidator.ValidateAndBuild(definitions, out var schema, out var report) || schema is null)
        {
            throw new ArgumentException(BuildFailureMessage(report), nameof(definitions));
        }

        _attributes = schema.Attributes;
        _evaluationOrder = schema.EvaluationOrder;
        _indexById = schema.IndexById;
        _maxAttributeIndices = schema.MaxAttributeIndices;
        _topologicalOrderIndices = schema.TopologicalOrderIndices;
        _directDependents = schema.DirectDependents;
        Attributes = WrapReadOnly(_attributes);
        EvaluationOrder = WrapReadOnly(_evaluationOrder);
    }

    private AttributeSetDefinition(AttributeSetValidator.BuiltAttributeSchema schema)
    {
        _attributes = schema.Attributes;
        _evaluationOrder = schema.EvaluationOrder;
        _indexById = schema.IndexById;
        _maxAttributeIndices = schema.MaxAttributeIndices;
        _topologicalOrderIndices = schema.TopologicalOrderIndices;
        _directDependents = schema.DirectDependents;
        Attributes = WrapReadOnly(_attributes);
        EvaluationOrder = WrapReadOnly(_evaluationOrder);
    }

    /// <summary>
    /// Attributes in their original declaration order.
    /// </summary>
    public IReadOnlyList<AttributeDefinition> Attributes { get; }

    /// <summary>
    /// Attributes in deterministic DAG topological evaluation order (dynamic upper-bound dependencies
    /// always precede attributes that depend on them).
    /// </summary>
    public IReadOnlyList<AttributeDefinition> EvaluationOrder { get; }

    public int Count => _attributes.Length;

    public bool Contains(string attributeId)
        => TryGetIndex(attributeId, out _);

    public bool TryGetDefinition(string attributeId, out AttributeDefinition? definition)
    {
        if (TryGetIndex(attributeId, out var index))
        {
            definition = _attributes[index];
            return true;
        }

        definition = null;
        return false;
    }

    public AttributeDefinition GetDefinition(string attributeId)
    {
        if (TryGetDefinition(attributeId, out var definition) && definition is not null)
        {
            return definition;
        }

        throw new KeyNotFoundException($"Attribute '{attributeId}' is not declared in this AttributeSetDefinition.");
    }

    public static AttributeSetDefinition Create(IEnumerable<AttributeDefinitionDescriptor> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        if (!AttributeSetValidator.ValidateAndBuild(definitions, out var schema, out var report) || schema is null)
        {
            throw new ArgumentException(BuildFailureMessage(report), nameof(definitions));
        }

        return new AttributeSetDefinition(schema);
    }

    public static bool TryCreate(
        IEnumerable<AttributeDefinition> definitions,
        out AttributeSetDefinition? definition,
        out GasValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        if (AttributeSetValidator.ValidateAndBuild(definitions, out var schema, out report) && schema is not null)
        {
            definition = new AttributeSetDefinition(schema);
            return true;
        }

        definition = null;
        return false;
    }

    public static bool TryCreate(
        IEnumerable<AttributeDefinitionDescriptor> definitions,
        out AttributeSetDefinition? definition,
        out GasValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        if (AttributeSetValidator.ValidateAndBuild(definitions, out var schema, out report) && schema is not null)
        {
            definition = new AttributeSetDefinition(schema);
            return true;
        }

        definition = null;
        return false;
    }

    public static GasValidationReport Validate(IEnumerable<AttributeDefinition> definitions)
        => AttributeSetValidator.Validate(definitions);

    public static GasValidationReport Validate(IEnumerable<AttributeDefinitionDescriptor> definitions)
        => AttributeSetValidator.Validate(definitions);

    internal bool TryGetIndex(string? attributeId, out int index)
    {
        if (string.IsNullOrWhiteSpace(attributeId))
        {
            index = -1;
            return false;
        }

        return _indexById.TryGetValue(attributeId, out index);
    }

    internal AttributeDefinition GetDefinitionByIndex(int index) => _attributes[index];

    internal int GetMaxAttributeIndex(int index) => _maxAttributeIndices[index];

    internal ReadOnlySpan<int> GetTopologicalOrderIndices() => _topologicalOrderIndices;

    internal ReadOnlySpan<int> GetDirectDependentIndices(int index) => _directDependents[index];

    private static IReadOnlyList<AttributeDefinition> WrapReadOnly(AttributeDefinition[] items)
        => items.Length == 0 ? ReadOnlyCollection<AttributeDefinition>.Empty : Array.AsReadOnly(items);

    private static string BuildFailureMessage(GasValidationReport report)
    {
        var messages = report.Diagnostics
            .Where(d => d.Severity == GasValidationSeverity.Error)
            .Select(d => $"[{d.Code}] ({d.TargetId}): {d.Message}");
        return $"Invalid AttributeSetDefinition: {string.Join(" | ", messages)}";
    }
}