using System.Collections.ObjectModel;
using Godot;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Single-pass pre-order validation snapshot produced by <see cref="SceneInteractionValidator"/>.
/// Carries the managed node list, the host <see cref="SceneInteractionValidationReport"/>, the
/// canonical first-owner map for scene-wide case-insensitive <see cref="InteractableId"/> occupancy,
/// and precomputed per-node duplicate diagnostics so host and node warning refreshes stay O(N).
/// </summary>
internal sealed class SceneInteractionValidationSnapshot
{
    private static readonly IReadOnlyDictionary<InteractableId, SceneInteractableNode> EmptyFirstOwners =
        new ReadOnlyDictionary<InteractableId, SceneInteractableNode>(new Dictionary<InteractableId, SceneInteractableNode>());

    private static readonly IReadOnlyDictionary<SceneInteractableNode, IReadOnlyList<SceneInteractionDiagnostic>> EmptyDuplicates =
        new ReadOnlyDictionary<SceneInteractableNode, IReadOnlyList<SceneInteractionDiagnostic>>(
            new Dictionary<SceneInteractableNode, IReadOnlyList<SceneInteractionDiagnostic>>());

    public static SceneInteractionValidationSnapshot Empty { get; } = new(
        managedNodes: [],
        report: SceneInteractionValidationReport.Empty,
        firstOwnerById: EmptyFirstOwners,
        duplicateDiagnosticsByNode: EmptyDuplicates);

    public SceneInteractionValidationSnapshot(
        IReadOnlyList<SceneInteractableNode> managedNodes,
        SceneInteractionValidationReport report,
        IReadOnlyDictionary<InteractableId, SceneInteractableNode> firstOwnerById,
        IReadOnlyDictionary<SceneInteractableNode, IReadOnlyList<SceneInteractionDiagnostic>> duplicateDiagnosticsByNode)
    {
        ManagedNodes = managedNodes;
        Report = report;
        FirstOwnerById = firstOwnerById;
        DuplicateDiagnosticsByNode = duplicateDiagnosticsByNode;
    }

    public IReadOnlyList<SceneInteractableNode> ManagedNodes { get; }

    public SceneInteractionValidationReport Report { get; }

    public IReadOnlyDictionary<InteractableId, SceneInteractableNode> FirstOwnerById { get; }

    public IReadOnlyDictionary<SceneInteractableNode, IReadOnlyList<SceneInteractionDiagnostic>> DuplicateDiagnosticsByNode { get; }

    public IReadOnlyList<SceneInteractionDiagnostic> GetDuplicateDiagnosticsFor(SceneInteractableNode node) =>
        DuplicateDiagnosticsByNode.TryGetValue(node, out IReadOnlyList<SceneInteractionDiagnostic>? diagnostics)
            ? diagnostics
            : [];
}

/// <summary>
/// Deterministic pre-order scene validator shared by <see cref="SceneInteractionHost"/> for static
/// validation, registration conflict checks, and editor configuration warnings.
/// </summary>
internal static class SceneInteractionValidator
{
    public static SceneInteractionValidationSnapshot Validate(
        SceneInteractionHost host,
        SceneInteractableNode? excludeNode = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        List<SceneInteractableNode> nodes = CollectManagedNodes(host, excludeNode);
        if (nodes.Count == 0)
        {
            return SceneInteractionValidationSnapshot.Empty;
        }

        var diagnostics = new List<SceneInteractionDiagnostic>();
        var firstOwnerById = new Dictionary<InteractableId, SceneInteractableNode>();
        var firstEntryById = new Dictionary<InteractableId, (SceneInteractableNode Node, string Path)>();
        Dictionary<InteractableId, List<(SceneInteractableNode Node, string Path)>>? laterEntriesById = null;

        int validCount = 0;
        int invalidCount = 0;

        for (int i = 0; i < nodes.Count; i++)
        {
            SceneInteractableNode node = nodes[i];
            string nodePath = GetNodeRelativePath(host, node);
            string displayId = string.IsNullOrWhiteSpace(node.InteractableId) ? "<empty>" : node.InteractableId;
            InteractableSpec spec = node.ToSpec();
            InteractionValidationReport specReport = InteractableSpecValidator.Validate(spec);

            bool nodeHasError = false;
            for (int d = 0; d < specReport.Diagnostics.Count; d++)
            {
                InteractionValidationDiagnostic specDiag = specReport.Diagnostics[d];
                if (specDiag.Severity == InteractionValidationSeverity.Error)
                {
                    nodeHasError = true;
                }

                diagnostics.Add(new SceneInteractionDiagnostic(
                    nodePath: nodePath,
                    interactableId: displayId,
                    severity: specDiag.Severity,
                    code: specDiag.Code,
                    message: specDiag.Message));
            }

            if (spec.InteractableId.IsValid)
            {
                if (firstEntryById.TryGetValue(spec.InteractableId, out (SceneInteractableNode Node, string Path) firstEntry))
                {
                    nodeHasError = true;
                    diagnostics.Add(new SceneInteractionDiagnostic(
                        nodePath: nodePath,
                        interactableId: spec.InteractableId.Value,
                        severity: InteractionValidationSeverity.Error,
                        code: SceneInteractionValidationCodes.DuplicateInteractableId,
                        message: $"Duplicate InteractableId '{spec.InteractableId.Value}' conflicts with earlier node '{firstEntry.Path}' (matched case-insensitively)."));

                    laterEntriesById ??= new Dictionary<InteractableId, List<(SceneInteractableNode Node, string Path)>>();
                    if (!laterEntriesById.TryGetValue(spec.InteractableId, out List<(SceneInteractableNode Node, string Path)>? laterList))
                    {
                        laterList = [];
                        laterEntriesById.Add(spec.InteractableId, laterList);
                    }

                    laterList.Add((node, nodePath));
                }
                else
                {
                    firstEntryById.Add(spec.InteractableId, (node, nodePath));
                    firstOwnerById.Add(spec.InteractableId, node);
                }
            }

            if (nodeHasError)
            {
                invalidCount++;
            }
            else
            {
                validCount++;
            }
        }

        IReadOnlyDictionary<SceneInteractableNode, IReadOnlyList<SceneInteractionDiagnostic>> duplicateMap =
            BuildDuplicateDiagnosticsMap(firstEntryById, laterEntriesById);

        var report = new SceneInteractionValidationReport(
            diagnostics: diagnostics,
            inspectedNodeCount: nodes.Count,
            validNodeCount: validCount,
            invalidNodeCount: invalidCount);

        return new SceneInteractionValidationSnapshot(
            managedNodes: Array.AsReadOnly(nodes.ToArray()),
            report: report,
            firstOwnerById: firstOwnerById,
            duplicateDiagnosticsByNode: duplicateMap);
    }

    public static List<SceneInteractableNode> CollectManagedNodes(
        SceneInteractionHost host,
        SceneInteractableNode? excludeNode = null)
    {
        var collected = new List<SceneInteractableNode>();
        CollectManagedNodesRecursive(host, host, excludeNode, collected);
        return collected;
    }

    private static IReadOnlyDictionary<SceneInteractableNode, IReadOnlyList<SceneInteractionDiagnostic>> BuildDuplicateDiagnosticsMap(
        Dictionary<InteractableId, (SceneInteractableNode Node, string Path)> firstEntryById,
        Dictionary<InteractableId, List<(SceneInteractableNode Node, string Path)>>? laterEntriesById)
    {
        if (laterEntriesById is null || laterEntriesById.Count == 0)
        {
            return SceneInteractionValidationSnapshot.Empty.DuplicateDiagnosticsByNode;
        }

        var duplicateMap = new Dictionary<SceneInteractableNode, IReadOnlyList<SceneInteractionDiagnostic>>();
        foreach (KeyValuePair<InteractableId, List<(SceneInteractableNode Node, string Path)>> pair in laterEntriesById)
        {
            InteractableId id = pair.Key;
            List<(SceneInteractableNode Node, string Path)> laterList = pair.Value;
            (SceneInteractableNode firstNode, string firstPath) = firstEntryById[id];

            duplicateMap[firstNode] =
            [
                new SceneInteractionDiagnostic(
                    nodePath: firstPath,
                    interactableId: id.Value,
                    severity: InteractionValidationSeverity.Error,
                    code: SceneInteractionValidationCodes.DuplicateInteractableId,
                    message: $"Duplicate InteractableId '{id.Value}' also declared on later node '{laterList[0].Path}' (matched case-insensitively)."),
            ];

            for (int i = 0; i < laterList.Count; i++)
            {
                (SceneInteractableNode laterNode, string laterPath) = laterList[i];
                duplicateMap[laterNode] =
                [
                    new SceneInteractionDiagnostic(
                        nodePath: laterPath,
                        interactableId: id.Value,
                        severity: InteractionValidationSeverity.Error,
                        code: SceneInteractionValidationCodes.DuplicateInteractableId,
                        message: $"Duplicate InteractableId '{id.Value}' conflicts with earlier node '{firstPath}' (matched case-insensitively)."),
                ];
            }
        }

        return duplicateMap;
    }

    private static void CollectManagedNodesRecursive(
        SceneInteractionHost host,
        Node current,
        SceneInteractableNode? excludeNode,
        List<SceneInteractableNode> collected)
    {
        int childCount = current.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            Node child = current.GetChild(i);
            if (!GodotObject.IsInstanceValid(child) || child.IsQueuedForDeletion())
            {
                continue;
            }

            // Respect nested SceneInteractionHost boundaries so sibling/child hosts stay isolated.
            if (child is SceneInteractionHost && !ReferenceEquals(child, host))
            {
                continue;
            }

            if (child is SceneInteractableNode interactable && !ReferenceEquals(interactable, excludeNode))
            {
                collected.Add(interactable);
            }

            CollectManagedNodesRecursive(host, child, excludeNode, collected);
        }
    }

    private static string GetNodeRelativePath(SceneInteractionHost host, SceneInteractableNode node)
    {
        if (host.IsInsideTree() && node.IsInsideTree())
        {
            string relative = host.GetPathTo(node).ToString();
            if (!string.IsNullOrWhiteSpace(relative))
            {
                return relative;
            }
        }

        var segments = new Stack<string>();
        Node? cursor = node;
        while (cursor is not null && !ReferenceEquals(cursor, host))
        {
            string name = cursor.Name.ToString();
            segments.Push(string.IsNullOrWhiteSpace(name) ? cursor.GetType().Name : name);
            cursor = cursor.GetParent();
        }

        return segments.Count == 0 ? node.GetType().Name : string.Join("/", segments);
    }
}
