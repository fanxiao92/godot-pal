using System.Diagnostics.CodeAnalysis;
using Godot;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Editor-visible Godot scene host that deterministically traverses managed <see cref="SceneInteractableNode"/>
/// descendants in pre-order, validates static specs and case-insensitive scene-wide <see cref="InteractableId"/>
/// uniqueness, performs fault-tolerant registration into <see cref="InteractionSystem"/> without overwriting
/// earlier valid registrations, and exposes candidate/request seams for sensor and sandbox integration.
/// </summary>
[Tool]
[GlobalClass]
public partial class SceneInteractionHost : Node
{
    private readonly Dictionary<SceneInteractableNode, RegisteredNodeEntry> _registeredByNode = new();
    private readonly Dictionary<InteractableId, SceneInteractableNode> _registeredById = new();

    private InteractionSystem _system = new();
    private long _nextRegistrationSequence;
    private SceneInteractionValidationReport _lastValidationReport = SceneInteractionValidationReport.Empty;

    [Export]
    public bool AutoScanOnReady { get; set; } = true;

    public InteractionSystem System => _system;

    public SceneInteractionValidationReport LastValidationReport => _lastValidationReport;

    public int RegisteredNodeCount => _registeredByNode.Count;

    /// <summary>
    /// Injects or replaces the runtime <see cref="InteractionSystem"/> instance used by this host.
    /// Clears local host registration tracking tables without mutating the previously attached system.
    /// </summary>
    public void SetInteractionSystem(InteractionSystem system)
    {
        ArgumentNullException.ThrowIfNull(system);

        if (ReferenceEquals(_system, system))
        {
            return;
        }

        _registeredByNode.Clear();
        _registeredById.Clear();
        _system = system;
    }

    public override void _Ready()
    {
        base._Ready();

        if (Engine.IsEditorHint())
        {
            ValidateScene();
            return;
        }

        if (AutoScanOnReady)
        {
            ScanAndRegisterScene();
        }
    }

    public override void _ExitTree()
    {
        if (!Engine.IsEditorHint())
        {
            ClearHost(clearInteractionSystem: false);
        }

        base._ExitTree();
    }

    public override string[] _GetConfigurationWarnings()
    {
        SceneInteractionValidationReport report = ValidateSceneCore(excludeNode: null);
        _lastValidationReport = report;

        if (report.Diagnostics.Count == 0)
        {
            return [];
        }

        var warnings = new string[report.Diagnostics.Count];
        for (int i = 0; i < report.Diagnostics.Count; i++)
        {
            warnings[i] = report.Diagnostics[i].FormatHostWarning();
        }

        return warnings;
    }

    /// <summary>
    /// Performs a deterministic pre-order static validation pass across all managed
    /// <see cref="SceneInteractableNode"/> descendants, updates <see cref="LastValidationReport"/>,
    /// and synchronizes editor configuration warnings.
    /// </summary>
    public SceneInteractionValidationReport ValidateScene()
    {
        SceneInteractionValidationReport report = ValidateSceneCore(excludeNode: null);
        _lastValidationReport = report;

        if (IsInsideTree())
        {
            UpdateConfigurationWarnings();
        }

        return report;
    }

    /// <summary>
    /// Scans all managed <see cref="SceneInteractableNode"/> descendants in deterministic pre-order
    /// and registers valid, non-duplicate nodes into <see cref="System"/>. Invalid or duplicate nodes
    /// are rejected without throwing and without overwriting previously registered valid interactables.
    /// </summary>
    public SceneInteractionValidationReport ScanAndRegisterScene()
    {
        if (Engine.IsEditorHint())
        {
            return ValidateScene();
        }

        PruneStaleRegistrations();

        List<SceneInteractableNode> nodes = CollectManagedNodes(excludeNode: null);
        for (int i = 0; i < nodes.Count; i++)
        {
            SceneInteractableNode node = nodes[i];
            InteractableSpec spec = node.ToSpec();
            InteractionValidationReport specReport = InteractableSpecValidator.Validate(spec);
            if (!specReport.IsValid)
            {
                continue;
            }

            if (_registeredByNode.TryGetValue(node, out RegisteredNodeEntry existingEntry)
                && existingEntry.Id == spec.InteractableId
                && _system.IsRegistered(existingEntry.Id))
            {
                continue;
            }

            if (_registeredById.TryGetValue(spec.InteractableId, out SceneInteractableNode? owner)
                && !ReferenceEquals(owner, node))
            {
                continue;
            }

            if (_system.IsRegistered(spec.InteractableId))
            {
                continue;
            }

            InteractionResult registerResult = _system.RegisterInteractable(spec, node.DynamicOptionProvider);
            if (registerResult.IsSuccess)
            {
                long sequence = ++_nextRegistrationSequence;
                _registeredByNode[node] = new RegisteredNodeEntry(spec.InteractableId, sequence);
                _registeredById[spec.InteractableId] = node;
            }
        }

        return ValidateScene();
    }

    /// <summary>
    /// Revalidates a single managed <see cref="SceneInteractableNode"/> after authoring edits and registers
    /// or refreshes it in <see cref="System"/> while preserving earlier valid peers on conflict.
    /// Always refreshes <see cref="LastValidationReport"/> and editor warnings.
    /// </summary>
    public InteractionResult RevalidateAndRegister(SceneInteractableNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion() || !IsManagedNode(node))
        {
            ValidateScene();
            return InteractionResult.Failure(
                InteractionFailureReason.InvalidArgument,
                "Target node is not an active managed SceneInteractableNode under this SceneInteractionHost.");
        }

        if (Engine.IsEditorHint())
        {
            RefreshConfigurationWarnings();
            SceneInteractionValidationReport editorReport = ValidateScene();
            return editorReport.IsValid
                ? InteractionResult.Success()
                : InteractionResult.Failure(
                    InteractionFailureReason.InvalidSpec,
                    "Editor validation completed; runtime registration is skipped while running in editor hint.");
        }

        PruneStaleRegistrations();

        InteractableSpec spec = node.ToSpec();
        InteractionValidationReport specReport = InteractableSpecValidator.Validate(spec);
        bool hadExisting = _registeredByNode.TryGetValue(node, out RegisteredNodeEntry existingEntry);

        if (!specReport.IsValid)
        {
            if (hadExisting)
            {
                RemoveRegistrationRecord(node, existingEntry);
            }

            RefreshConfigurationWarnings();
            ValidateScene();
            string reason = specReport.Diagnostics.Count > 0
                ? specReport.Diagnostics[0].Message
                : "InteractableSpec failed static validation.";
            return InteractionResult.Failure(InteractionFailureReason.InvalidSpec, reason);
        }

        bool conflictsWithManagedPeer = _registeredById.TryGetValue(spec.InteractableId, out SceneInteractableNode? existingOwner)
            && !ReferenceEquals(existingOwner, node);
        bool conflictsWithExternalRegistration = (!hadExisting || existingEntry.Id != spec.InteractableId)
            && _system.IsRegistered(spec.InteractableId);

        if (conflictsWithManagedPeer || conflictsWithExternalRegistration)
        {
            if (hadExisting)
            {
                RemoveRegistrationRecord(node, existingEntry);
            }

            RefreshConfigurationWarnings();
            ValidateScene();
            return InteractionResult.Failure(
                InteractionFailureReason.DuplicateInteractable,
                $"Interactable '{spec.InteractableId.Value}' is already registered by another object.");
        }

        if (hadExisting)
        {
            RemoveRegistrationRecord(node, existingEntry);
        }

        InteractionResult registerResult = _system.RegisterInteractable(spec, node.DynamicOptionProvider);
        if (registerResult.IsSuccess)
        {
            long sequence = hadExisting && existingEntry.Id == spec.InteractableId
                ? existingEntry.Sequence
                : ++_nextRegistrationSequence;
            _registeredByNode[node] = new RegisteredNodeEntry(spec.InteractableId, sequence);
            _registeredById[spec.InteractableId] = node;
        }

        RefreshConfigurationWarnings();
        ValidateScene();
        return registerResult;
    }

    public bool UnregisterNode(SceneInteractableNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (!_registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry))
        {
            return false;
        }

        RemoveRegistrationRecord(node, entry);
        RefreshConfigurationWarnings();
        ValidateScene();
        return true;
    }

    /// <summary>
    /// Clears all registrations managed by this host. When <paramref name="clearInteractionSystem"/> is
    /// <see langword="true"/>, delegates directly to <see cref="InteractionSystem.Clear"/> so monotonic
    /// request/session handles remain strictly increasing across scene rebuilds.
    /// </summary>
    public void ClearHost(bool clearInteractionSystem = false)
    {
        if (clearInteractionSystem)
        {
            _registeredByNode.Clear();
            _registeredById.Clear();
            _system.Clear();
        }
        else if (_registeredByNode.Count > 0)
        {
            List<KeyValuePair<SceneInteractableNode, RegisteredNodeEntry>> ordered = _registeredByNode.ToList();
            ordered.Sort(static (left, right) => left.Value.Sequence.CompareTo(right.Value.Sequence));

            _registeredByNode.Clear();
            _registeredById.Clear();

            for (int i = 0; i < ordered.Count; i++)
            {
                _ = _system.UnregisterInteractable(ordered[i].Value.Id);
            }
        }

        _lastValidationReport = SceneInteractionValidationReport.Empty;
        if (IsInsideTree())
        {
            UpdateConfigurationWarnings();
        }
    }

    public bool IsNodeRegistered(SceneInteractableNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return _registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry)
            && _system.IsRegistered(entry.Id);
    }

    public bool TryGetRegistrationSequence(SceneInteractableNode node, out long sequence)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry)
            && _system.IsRegistered(entry.Id))
        {
            sequence = entry.Sequence;
            return true;
        }

        sequence = 0;
        return false;
    }

    public bool TryGetRegisteredNode(
        InteractableId interactableId,
        [NotNullWhen(true)] out SceneInteractableNode? node)
    {
        if (interactableId.IsValid
            && _registeredById.TryGetValue(interactableId, out SceneInteractableNode? found)
            && GodotObject.IsInstanceValid(found)
            && !found.IsQueuedForDeletion()
            && _system.IsRegistered(interactableId))
        {
            node = found;
            return true;
        }

        node = null;
        return false;
    }

    public IReadOnlyList<SceneInteractableNode> GetRegisteredNodes()
    {
        if (_registeredByNode.Count == 0)
        {
            return [];
        }

        var entries = new List<KeyValuePair<SceneInteractableNode, RegisteredNodeEntry>>(_registeredByNode.Count);
        foreach (KeyValuePair<SceneInteractableNode, RegisteredNodeEntry> pair in _registeredByNode)
        {
            if (GodotObject.IsInstanceValid(pair.Key)
                && !pair.Key.IsQueuedForDeletion()
                && _system.IsRegistered(pair.Value.Id))
            {
                entries.Add(pair);
            }
        }

        entries.Sort(static (left, right) => left.Value.Sequence.CompareTo(right.Value.Sequence));

        var result = new SceneInteractableNode[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            result[i] = entries[i].Key;
        }

        return result;
    }

    /// <summary>
    /// Projects an ordered sequence of managed <see cref="SceneInteractableNode"/> references into pure
    /// <see cref="InteractionCandidate"/> values, preserving caller ordering while skipping unregistered nodes.
    /// </summary>
    public IReadOnlyList<InteractionCandidate> BuildCandidates(IEnumerable<SceneInteractableNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var candidates = new List<InteractionCandidate>();
        foreach (SceneInteractableNode? node in nodes)
        {
            if (node is null
                || !GodotObject.IsInstanceValid(node)
                || node.IsQueuedForDeletion())
            {
                continue;
            }

            if (_registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry)
                && _system.IsRegistered(entry.Id))
            {
                candidates.Add(new InteractionCandidate(entry.Id, node.CandidatePriority));
            }
        }

        return candidates.Count == 0 ? [] : Array.AsReadOnly(candidates.ToArray());
    }

    public InteractionResult<InteractionSelectionSnapshot> SubmitCandidates(
        InteractorId interactorId,
        InteractionSource source,
        IReadOnlyList<InteractionCandidate> candidates) =>
        _system.UpdateSelection(interactorId, source, candidates);

    public InteractionResult<InteractionSelectionSnapshot> SubmitNodeCandidates(
        InteractorId interactorId,
        InteractionSource source,
        IEnumerable<SceneInteractableNode> nodes) =>
        SubmitCandidates(interactorId, source, BuildCandidates(nodes));

    public InteractionRequestResult RequestFocusedInteraction(
        InteractorId interactorId,
        InteractionSource source,
        InteractionOptionId? optionId = null) =>
        _system.RequestFocusedInteraction(interactorId, source, optionId);

    internal IReadOnlyList<SceneInteractionDiagnostic> GetDuplicateIdDiagnosticsFor(
        SceneInteractableNode target,
        SceneInteractableNode? excludeNode = null)
    {
        if (!InteractableId.TryParse(target.InteractableId, out InteractableId targetId))
        {
            return [];
        }

        List<SceneInteractableNode> nodes = CollectManagedNodes(excludeNode);
        SceneInteractableNode? firstMatch = null;
        string firstPath = string.Empty;
        string? firstLaterPeerPath = null;
        int matchCount = 0;

        for (int i = 0; i < nodes.Count; i++)
        {
            SceneInteractableNode candidate = nodes[i];
            if (!InteractableId.TryParse(candidate.InteractableId, out InteractableId candidateId)
                || candidateId != targetId)
            {
                continue;
            }

            matchCount++;
            string candidatePath = GetNodeRelativePath(candidate);
            if (firstMatch is null)
            {
                firstMatch = candidate;
                firstPath = candidatePath;
            }
            else if (firstLaterPeerPath is null && !ReferenceEquals(candidate, target))
            {
                firstLaterPeerPath = candidatePath;
            }
        }

        if (matchCount <= 1 || firstMatch is null)
        {
            return [];
        }

        string targetPath = GetNodeRelativePath(target);
        string message = ReferenceEquals(firstMatch, target)
            ? $"Duplicate InteractableId '{targetId.Value}' also declared on later node '{firstLaterPeerPath ?? "<duplicate>"}' (matched case-insensitively)."
            : $"Duplicate InteractableId '{targetId.Value}' conflicts with earlier node '{firstPath}' (matched case-insensitively).";

        return
        [
            new SceneInteractionDiagnostic(
                nodePath: targetPath,
                interactableId: targetId.Value,
                severity: InteractionValidationSeverity.Error,
                code: SceneInteractionValidationCodes.DuplicateInteractableId,
                message: message),
        ];
    }

    internal void HandleNodeExitingTree(SceneInteractableNode node)
    {
        if (!Engine.IsEditorHint()
            && _registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry))
        {
            RemoveRegistrationRecord(node, entry);
        }

        RefreshConfigurationWarnings(excludeNode: node);
    }

    internal void RefreshConfigurationWarnings(SceneInteractableNode? excludeNode = null)
    {
        _lastValidationReport = ValidateSceneCore(excludeNode);

        if (IsInsideTree())
        {
            UpdateConfigurationWarnings();
        }

        List<SceneInteractableNode> nodes = CollectManagedNodes(excludeNode);
        for (int i = 0; i < nodes.Count; i++)
        {
            SceneInteractableNode node = nodes[i];
            if (node.IsInsideTree())
            {
                node.UpdateConfigurationWarnings();
            }
        }
    }

    internal void RefreshHostConfigurationWarningsOnly()
    {
        _lastValidationReport = ValidateSceneCore(excludeNode: null);

        if (IsInsideTree())
        {
            UpdateConfigurationWarnings();
        }
    }

    private SceneInteractionValidationReport ValidateSceneCore(SceneInteractableNode? excludeNode)
    {
        List<SceneInteractableNode> nodes = CollectManagedNodes(excludeNode);
        var diagnostics = new List<SceneInteractionDiagnostic>();
        var firstNodePathById = new Dictionary<InteractableId, string>();

        int validCount = 0;
        int invalidCount = 0;

        for (int i = 0; i < nodes.Count; i++)
        {
            SceneInteractableNode node = nodes[i];
            string nodePath = GetNodeRelativePath(node);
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
                if (firstNodePathById.TryGetValue(spec.InteractableId, out string? earlierPath))
                {
                    nodeHasError = true;
                    diagnostics.Add(new SceneInteractionDiagnostic(
                        nodePath: nodePath,
                        interactableId: spec.InteractableId.Value,
                        severity: InteractionValidationSeverity.Error,
                        code: SceneInteractionValidationCodes.DuplicateInteractableId,
                        message: $"Duplicate InteractableId '{spec.InteractableId.Value}' conflicts with earlier node '{earlierPath}' (matched case-insensitively)."));
                }
                else
                {
                    firstNodePathById.Add(spec.InteractableId, nodePath);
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

        return new SceneInteractionValidationReport(
            diagnostics: diagnostics,
            inspectedNodeCount: nodes.Count,
            validNodeCount: validCount,
            invalidNodeCount: invalidCount);
    }

    private List<SceneInteractableNode> CollectManagedNodes(SceneInteractableNode? excludeNode)
    {
        var collected = new List<SceneInteractableNode>();
        CollectManagedNodesRecursive(this, excludeNode, collected);
        return collected;
    }

    private void CollectManagedNodesRecursive(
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
            if (child is SceneInteractionHost && !ReferenceEquals(child, this))
            {
                continue;
            }

            if (child is SceneInteractableNode interactable && !ReferenceEquals(interactable, excludeNode))
            {
                collected.Add(interactable);
            }

            CollectManagedNodesRecursive(child, excludeNode, collected);
        }
    }

    private bool IsManagedNode(SceneInteractableNode node) =>
        ReferenceEquals(node.FindOwningHost(), this);

    private string GetNodeRelativePath(SceneInteractableNode node)
    {
        if (IsInsideTree() && node.IsInsideTree())
        {
            string relative = GetPathTo(node).ToString();
            if (!string.IsNullOrWhiteSpace(relative))
            {
                return relative;
            }
        }

        var segments = new Stack<string>();
        Node? cursor = node;
        while (cursor is not null && !ReferenceEquals(cursor, this))
        {
            string name = cursor.Name.ToString();
            segments.Push(string.IsNullOrWhiteSpace(name) ? cursor.GetType().Name : name);
            cursor = cursor.GetParent();
        }

        return segments.Count == 0 ? node.GetType().Name : string.Join("/", segments);
    }

    private void RemoveRegistrationRecord(SceneInteractableNode node, RegisteredNodeEntry entry)
    {
        _registeredByNode.Remove(node);
        if (_registeredById.TryGetValue(entry.Id, out SceneInteractableNode? owner)
            && ReferenceEquals(owner, node))
        {
            _registeredById.Remove(entry.Id);
        }

        _ = _system.UnregisterInteractable(entry.Id);
    }

    private void PruneStaleRegistrations()
    {
        List<KeyValuePair<SceneInteractableNode, RegisteredNodeEntry>>? stale = null;
        foreach (KeyValuePair<SceneInteractableNode, RegisteredNodeEntry> pair in _registeredByNode)
        {
            if (!GodotObject.IsInstanceValid(pair.Key)
                || pair.Key.IsQueuedForDeletion()
                || !IsManagedNode(pair.Key))
            {
                stale ??= [];
                stale.Add(pair);
            }
        }

        if (stale is null)
        {
            return;
        }

        for (int i = 0; i < stale.Count; i++)
        {
            RemoveRegistrationRecord(stale[i].Key, stale[i].Value);
        }
    }

    private readonly record struct RegisteredNodeEntry(InteractableId Id, long Sequence);
}
