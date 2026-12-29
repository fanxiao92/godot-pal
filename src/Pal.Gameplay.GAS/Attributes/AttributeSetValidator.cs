namespace Pal.Gameplay.GAS;

/// <summary>
/// Offline/static validator for attribute schemas that runs without Godot Editor and produces
/// structured <see cref="GasValidationReport"/> diagnostics with deterministic DAG ordering.
/// </summary>
public static class AttributeSetValidator
{
    public static GasValidationReport Validate(IEnumerable<AttributeDefinitionDescriptor> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        ValidateAndBuild(definitions, out _, out var report);
        return report;
    }

    public static GasValidationReport Validate(IEnumerable<AttributeDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        ValidateAndBuild(definitions, out _, out var report);
        return report;
    }

    public static GasValidationReport Validate(AttributeSetDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        return GasValidationReport.Valid();
    }

    internal static bool ValidateAndBuild(
        IEnumerable<AttributeDefinition> definitions,
        out BuiltAttributeSchema? schema,
        out GasValidationReport report)
    {
        var descriptors = new List<AttributeDefinitionDescriptor?>();
        foreach (var definition in definitions)
        {
            descriptors.Add(definition?.ToDescriptor());
        }

        return ValidateAndBuildCore(descriptors, out schema, out report);
    }

    internal static bool ValidateAndBuild(
        IEnumerable<AttributeDefinitionDescriptor> definitions,
        out BuiltAttributeSchema? schema,
        out GasValidationReport report)
    {
        var descriptors = new List<AttributeDefinitionDescriptor?>();
        foreach (var descriptor in definitions)
        {
            descriptors.Add(descriptor);
        }

        return ValidateAndBuildCore(descriptors, out schema, out report);
    }

    private static bool ValidateAndBuildCore(
        IReadOnlyList<AttributeDefinitionDescriptor?> descriptors,
        out BuiltAttributeSchema? schema,
        out GasValidationReport report)
    {
        var diagnostics = new List<GasValidationDiagnostic>();
        var acceptedEntries = new List<ValidatedEntry>();
        var idToAcceptedIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < descriptors.Count; i++)
        {
            var descriptor = descriptors[i];
            if (descriptor is null)
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.NullDefinition,
                    $"[{i}]",
                    $"Attribute definition at index {i} cannot be null."));
                continue;
            }

            var hasValidId = AttributeDefinition.IsValidIdentifier(descriptor.AttributeId);
            var targetId = hasValidId ? descriptor.AttributeId! : $"[{i}]";

            if (!hasValidId)
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.InvalidAttributeId,
                    targetId,
                    $"Attribute definition at index {i} has a null, whitespace, or padded AttributeId."));
            }

            var isDuplicate = false;
            if (hasValidId && idToAcceptedIndex.ContainsKey(descriptor.AttributeId!))
            {
                isDuplicate = true;
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.DuplicateAttributeId,
                    targetId,
                    $"Duplicate AttributeId '{descriptor.AttributeId}' (case-insensitive match)."));
            }

            if (!double.IsFinite(descriptor.DefaultBaseValue))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.NonFiniteValue,
                    targetId,
                    $"Attribute '{targetId}' has non-finite DefaultBaseValue ({descriptor.DefaultBaseValue})."));
            }

            var minFinite = !descriptor.MinValue.HasValue || double.IsFinite(descriptor.MinValue.Value);
            if (!minFinite)
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.NonFiniteValue,
                    targetId,
                    $"Attribute '{targetId}' has non-finite MinValue ({descriptor.MinValue!.Value})."));
            }

            var maxFinite = !descriptor.MaxValue.HasValue || double.IsFinite(descriptor.MaxValue.Value);
            if (!maxFinite)
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.NonFiniteValue,
                    targetId,
                    $"Attribute '{targetId}' has non-finite MaxValue ({descriptor.MaxValue!.Value})."));
            }

            if (descriptor.MinValue.HasValue &&
                descriptor.MaxValue.HasValue &&
                minFinite &&
                maxFinite &&
                descriptor.MinValue.Value > descriptor.MaxValue.Value)
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.InvalidBounds,
                    targetId,
                    $"Attribute '{targetId}' has MinValue ({descriptor.MinValue.Value}) greater than MaxValue ({descriptor.MaxValue.Value})."));
            }

            var hasValidMaxAttributeId = true;
            if (descriptor.MaxAttributeId is not null && !AttributeDefinition.IsValidIdentifier(descriptor.MaxAttributeId))
            {
                hasValidMaxAttributeId = false;
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.InvalidMaxAttributeId,
                    targetId,
                    $"Attribute '{targetId}' has an empty, whitespace, or padded MaxAttributeId."));
            }

            if (hasValidId && !isDuplicate)
            {
                var acceptedIndex = acceptedEntries.Count;
                idToAcceptedIndex.Add(descriptor.AttributeId!, acceptedIndex);
                acceptedEntries.Add(new ValidatedEntry(
                    descriptor,
                    descriptor.AttributeId!,
                    hasValidMaxAttributeId ? descriptor.MaxAttributeId : null));
            }
        }

        // Cross-attribute validation: MaxAttributeId target existence & cycle detection
        var count = acceptedEntries.Count;
        var maxAttributeIndices = new int[count];
        Array.Fill(maxAttributeIndices, -1);

        for (var i = 0; i < count; i++)
        {
            var entry = acceptedEntries[i];
            if (entry.MaxAttributeId is null)
            {
                continue;
            }

            if (string.Equals(entry.MaxAttributeId, entry.AttributeId, StringComparison.OrdinalIgnoreCase))
            {
                maxAttributeIndices[i] = i;
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.DependencyCycle,
                    entry.AttributeId,
                    $"Dynamic upper bound forms a cycle: {entry.AttributeId} -> {entry.AttributeId}."));
                continue;
            }

            if (!idToAcceptedIndex.TryGetValue(entry.MaxAttributeId, out var targetIndex))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.MissingMaxAttribute,
                    entry.AttributeId,
                    $"Attribute '{entry.AttributeId}' references missing MaxAttributeId '{entry.MaxAttributeId}'."));
                continue;
            }

            maxAttributeIndices[i] = targetIndex;
        }

        DetectMultiNodeCycles(acceptedEntries, maxAttributeIndices, diagnostics);

        report = new GasValidationReport(diagnostics, isUnverified: false);
        if (report.HasErrors)
        {
            schema = null;
            return false;
        }

        // Build validated AttributeDefinition list with canonicalized MaxAttributeId spelling
        var attributes = new AttributeDefinition[count];
        var directDependentsLists = new List<int>[count];
        for (var i = 0; i < count; i++)
        {
            directDependentsLists[i] = [];
        }

        for (var i = 0; i < count; i++)
        {
            var entry = acceptedEntries[i];
            var maxIndex = maxAttributeIndices[i];
            string? canonicalMaxId = maxIndex >= 0 ? acceptedEntries[maxIndex].AttributeId : null;
            attributes[i] = new AttributeDefinition(
                entry.AttributeId,
                entry.Descriptor.DefaultBaseValue,
                entry.Descriptor.MinValue,
                entry.Descriptor.MaxValue,
                canonicalMaxId,
                entry.Descriptor.ClampBaseValue);

            if (maxIndex >= 0)
            {
                directDependentsLists[maxIndex].Add(i);
            }
        }

        // Deterministic Kahn topological order: dependencies (MaxAttributeId) before dependents,
        // breaking ties by declaration index.
        var inDegree = new int[count];
        var ready = new PriorityQueue<int, int>();
        for (var i = 0; i < count; i++)
        {
            inDegree[i] = maxAttributeIndices[i] >= 0 ? 1 : 0;
            if (inDegree[i] == 0)
            {
                ready.Enqueue(i, i);
            }
        }

        var topologicalOrderIndices = new int[count];
        var topoCursor = 0;
        while (ready.Count > 0)
        {
            var current = ready.Dequeue();
            topologicalOrderIndices[topoCursor++] = current;

            foreach (var dependent in directDependentsLists[current])
            {
                inDegree[dependent]--;
                if (inDegree[dependent] == 0)
                {
                    ready.Enqueue(dependent, dependent);
                }
            }
        }

        if (topoCursor != count)
        {
            throw new InvalidOperationException("Topological sort failed unexpectedly on an acyclic attribute graph.");
        }

        var evaluationOrder = new AttributeDefinition[count];
        for (var i = 0; i < count; i++)
        {
            evaluationOrder[i] = attributes[topologicalOrderIndices[i]];
        }

        var directDependents = new int[count][];
        for (var i = 0; i < count; i++)
        {
            directDependents[i] = directDependentsLists[i].Count == 0
                ? []
                : directDependentsLists[i].ToArray();
        }

        schema = new BuiltAttributeSchema(
            attributes,
            evaluationOrder,
            idToAcceptedIndex,
            maxAttributeIndices,
            topologicalOrderIndices,
            directDependents);
        return true;
    }

    private static void DetectMultiNodeCycles(
        IReadOnlyList<ValidatedEntry> entries,
        int[] maxAttributeIndices,
        List<GasValidationDiagnostic> diagnostics)
    {
        var count = entries.Count;
        // 0 = unvisited, 1 = visiting in current chain, 2 = completed
        var visitState = new byte[count];
        var chain = new List<int>();
        var positionInChain = new int[count];
        Array.Fill(positionInChain, -1);

        for (var start = 0; start < count; start++)
        {
            if (visitState[start] != 0)
            {
                continue;
            }

            // Self-loops were already reported explicitly above.
            if (maxAttributeIndices[start] == start)
            {
                visitState[start] = 2;
                continue;
            }

            chain.Clear();
            var current = start;
            while (current >= 0 && visitState[current] == 0)
            {
                if (maxAttributeIndices[current] == current)
                {
                    visitState[current] = 2;
                    break;
                }

                visitState[current] = 1;
                positionInChain[current] = chain.Count;
                chain.Add(current);
                current = maxAttributeIndices[current];
            }

            if (current >= 0 && visitState[current] == 1)
            {
                var cycleStartPos = positionInChain[current];
                var cycleLength = chain.Count - cycleStartPos;

                // Canonicalize cycle rotation to start at the member with smallest declaration index.
                var minOffset = 0;
                var minNodeIndex = chain[cycleStartPos];
                for (var offset = 1; offset < cycleLength; offset++)
                {
                    var nodeIndex = chain[cycleStartPos + offset];
                    if (nodeIndex < minNodeIndex)
                    {
                        minNodeIndex = nodeIndex;
                        minOffset = offset;
                    }
                }

                var cycleIds = new string[cycleLength + 1];
                for (var offset = 0; offset < cycleLength; offset++)
                {
                    var nodeIndex = chain[cycleStartPos + ((minOffset + offset) % cycleLength)];
                    cycleIds[offset] = entries[nodeIndex].AttributeId;
                }

                cycleIds[cycleLength] = cycleIds[0];

                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    AttributeValidationCodes.DependencyCycle,
                    cycleIds[0],
                    $"Dynamic upper bound forms a cycle: {string.Join(" -> ", cycleIds)}."));
            }

            for (var i = 0; i < chain.Count; i++)
            {
                var visited = chain[i];
                visitState[visited] = 2;
                positionInChain[visited] = -1;
            }
        }
    }

    private readonly record struct ValidatedEntry(
        AttributeDefinitionDescriptor Descriptor,
        string AttributeId,
        string? MaxAttributeId);

    internal sealed class BuiltAttributeSchema
    {
        public BuiltAttributeSchema(
            AttributeDefinition[] attributes,
            AttributeDefinition[] evaluationOrder,
            Dictionary<string, int> indexById,
            int[] maxAttributeIndices,
            int[] topologicalOrderIndices,
            int[][] directDependents)
        {
            Attributes = attributes;
            EvaluationOrder = evaluationOrder;
            IndexById = indexById;
            MaxAttributeIndices = maxAttributeIndices;
            TopologicalOrderIndices = topologicalOrderIndices;
            DirectDependents = directDependents;
        }

        public AttributeDefinition[] Attributes { get; }

        public AttributeDefinition[] EvaluationOrder { get; }

        public Dictionary<string, int> IndexById { get; }

        public int[] MaxAttributeIndices { get; }

        public int[] TopologicalOrderIndices { get; }

        public int[][] DirectDependents { get; }
    }
}