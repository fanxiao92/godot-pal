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
    private readonly Dictionary<SubmissionKey, IReadOnlyList<InteractionCandidate>> _lastSubmittedCandidates = new();
    private readonly List<IInteractionSensorAdapter> _attachedSensors = [];

    private InteractionSystem? _system;
    private long _nextRegistrationSequence;
    private bool _isReady;
    private bool _hasScannedOnce;
    private bool _isUnloaded;
    private SceneInteractionValidationReport _lastValidationReport = SceneInteractionValidationReport.Empty;

    [Export]
    public bool AutoScanOnReady { get; set; } = true;

    public InteractionSystem System => _system ??= new InteractionSystem();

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
            _isUnloaded = false;
            return;
        }

        _registeredByNode.Clear();
        _registeredById.Clear();
        _lastSubmittedCandidates.Clear();
        _hasScannedOnce = false;
        _isUnloaded = false;
        NotifySensorsClearRawOverlaps();
        _system = system;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        _isUnloaded = false;
    }

    public override void _Ready()
    {
        base._Ready();

        if (Engine.IsEditorHint())
        {
            ValidateScene();
            return;
        }

        _isReady = true;
        _isUnloaded = false;
        if (AutoScanOnReady)
        {
            ScanAndRegisterScene();
        }
    }

    public override void _ExitTree()
    {
        _isReady = false;
        if (!Engine.IsEditorHint())
        {
            UnloadCleanup();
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
        _hasScannedOnce = true;
        _isUnloaded = false;

        List<SceneInteractableNode> nodes = CollectManagedNodes(excludeNode: null);
        for (int i = 0; i < nodes.Count; i++)
        {
            TryRegisterManagedNode(nodes[i]);
        }

        return ValidateScene();
    }

    private void TryRegisterManagedNode(SceneInteractableNode node)
    {
        InteractableSpec spec = node.ToSpec();
        InteractionValidationReport specReport = InteractableSpecValidator.Validate(spec);
        if (!specReport.IsValid)
        {
            return;
        }

        InteractionSystem system = System;

        if (_registeredByNode.TryGetValue(node, out RegisteredNodeEntry existingEntry)
            && existingEntry.Id == spec.InteractableId
            && system.IsRegistered(existingEntry.Id))
        {
            return;
        }

        if (_registeredById.TryGetValue(spec.InteractableId, out SceneInteractableNode? owner)
            && !ReferenceEquals(owner, node))
        {
            return;
        }

        if (system.IsRegistered(spec.InteractableId))
        {
            return;
        }

        InteractionResult registerResult = system.RegisterInteractable(spec, CreateOptionProviderFor(node));
        if (registerResult.IsSuccess)
        {
            long sequence = ++_nextRegistrationSequence;
            _registeredByNode[node] = new RegisteredNodeEntry(spec.InteractableId, sequence);
            _registeredById[spec.InteractableId] = node;
        }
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

        InteractionSystem system = System;
        _isUnloaded = false;

        bool conflictsWithManagedPeer = _registeredById.TryGetValue(spec.InteractableId, out SceneInteractableNode? existingOwner)
            && !ReferenceEquals(existingOwner, node);
        bool conflictsWithExternalRegistration = (!hadExisting || existingEntry.Id != spec.InteractableId)
            && system.IsRegistered(spec.InteractableId);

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

        InteractionResult registerResult = system.RegisterInteractable(spec, CreateOptionProviderFor(node));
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
        NotifySensorsRemoveNode(node);
        RefreshConfigurationWarnings();
        ValidateScene();
        return true;
    }

    /// <summary>
    /// Performs full idempotent stage-unload teardown: disconnects all managed node registries,
    /// clears and detaches/disposes all attached sensor adapters (releasing Godot signal bindings),
    /// clears cached candidate submissions, and invokes <see cref="InteractionSystem.Clear"/> so all
    /// surviving pending requests and active sessions receive <see cref="InteractionSessionStatus.Invalidated"/>
    /// while monotonic handle sequences keep advancing without resetting.
    /// </summary>
    public void UnloadCleanup()
    {
        if (_isUnloaded)
        {
            return;
        }

        _isUnloaded = true;
        ClearHostCore(clearInteractionSystem: true, detachAndDisposeSensors: true);
    }

    /// <summary>
    /// Clears all registrations managed by this host and resets cached sensor overlaps.
    /// When <paramref name="clearInteractionSystem"/> is <see langword="true"/> (default), delegates
    /// directly to <see cref="InteractionSystem.Clear"/> so monotonic request/session handles remain
    /// strictly increasing across scene rebuilds.
    /// </summary>
    public void ClearHost(bool clearInteractionSystem = true) =>
        ClearHostCore(clearInteractionSystem, detachAndDisposeSensors: false);

    private void ClearHostCore(bool clearInteractionSystem, bool detachAndDisposeSensors)
    {
        _hasScannedOnce = false;

        if (detachAndDisposeSensors)
        {
            DetachAndDisposeSensors();
        }
        else
        {
            NotifySensorsClearRawOverlaps();
        }

        _lastSubmittedCandidates.Clear();

        if (clearInteractionSystem)
        {
            _registeredByNode.Clear();
            _registeredById.Clear();
            _system?.Clear();
        }
        else if (_registeredByNode.Count > 0)
        {
            List<KeyValuePair<SceneInteractableNode, RegisteredNodeEntry>> ordered = _registeredByNode.ToList();
            ordered.Sort(static (left, right) => left.Value.Sequence.CompareTo(right.Value.Sequence));

            _registeredByNode.Clear();
            _registeredById.Clear();

            if (_system is not null)
            {
                for (int i = 0; i < ordered.Count; i++)
                {
                    _ = _system.UnregisterInteractable(ordered[i].Value.Id);
                }
            }
        }

        _lastValidationReport = SceneInteractionValidationReport.Empty;
        if (IsInsideTree() && !IsSelfOrAncestorQueuedForDeletion())
        {
            UpdateConfigurationWarnings();
        }
    }

    public bool IsNodeRegistered(SceneInteractableNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return _system is not null
            && _registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry)
            && _system.IsRegistered(entry.Id);
    }

    public bool TryGetRegistrationSequence(SceneInteractableNode node, out long sequence)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_system is not null
            && _registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry)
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
        if (_system is not null
            && interactableId.IsValid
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
        if (_system is null || _registeredByNode.Count == 0)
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

        if (_system is null)
        {
            return [];
        }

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
        CommitCandidatesCore(interactorId, source, candidates).SelectionResult;

    public InteractionResult<InteractionSelectionSnapshot> SubmitNodeCandidates(
        InteractorId interactorId,
        InteractionSource source,
        IEnumerable<SceneInteractableNode> nodes) =>
        SubmitCandidates(interactorId, source, BuildCandidates(nodes));

    /// <summary>
    /// Filters raw <paramref name="nodes"/> to active managed nodes registered on this host,
    /// deduplicates by interactable, sorts strictly by monotonic host registration sequence
    /// (determined by deterministic pre-order scene tree traversal), and builds pure
    /// <see cref="InteractionCandidate"/> values using <paramref name="priorityOverride"/> or
    /// <see cref="SceneInteractableNode.CandidatePriority"/>.
    /// </summary>
    public IReadOnlyList<InteractionCandidate> BuildOrderedCandidates(
        IEnumerable<SceneInteractableNode> nodes,
        InteractionSource source,
        Func<SceneInteractableNode, InteractionSource, int>? priorityOverride = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "InteractionSource must be a defined value.");
        }

        if (_system is null)
        {
            return [];
        }

        var seenIds = new HashSet<InteractableId>();
        var ordered = new List<(SceneInteractableNode Node, RegisteredNodeEntry Entry)>();

        foreach (SceneInteractableNode? node in nodes)
        {
            if (node is null
                || !GodotObject.IsInstanceValid(node)
                || node.IsQueuedForDeletion())
            {
                continue;
            }

            if (_registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry)
                && _system.IsRegistered(entry.Id)
                && seenIds.Add(entry.Id))
            {
                ordered.Add((node, entry));
            }
        }

        if (ordered.Count == 0)
        {
            return [];
        }

        ordered.Sort(static (left, right) => left.Entry.Sequence.CompareTo(right.Entry.Sequence));

        var result = new InteractionCandidate[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
        {
            SceneInteractableNode node = ordered[i].Node;
            int priority = priorityOverride is not null
                ? priorityOverride(node, source)
                : node.CandidatePriority;
            result[i] = new InteractionCandidate(ordered[i].Entry.Id, priority);
        }

        return Array.AsReadOnly(result);
    }

    /// <summary>
    /// Explicitly pulls deterministic ordered candidates from <paramref name="sensor"/> and commits them
    /// to <see cref="InteractionSystem.UpdateSelection"/>, recording and returning the exact read-only
    /// candidate list submitted for pure-.NET parity checks.
    /// </summary>
    public SceneInteractionSyncResult SyncSelection(
        InteractorId interactorId,
        InteractionSource source,
        IInteractionSensorAdapter sensor)
    {
        ArgumentNullException.ThrowIfNull(sensor);
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "InteractionSource must be a defined value.");
        }

        IReadOnlyList<InteractionCandidate> rawCandidates = sensor.CollectCandidates(interactorId, source)
            ?? throw new InvalidOperationException("Sensor adapter returned a null candidate list.");
        return CommitCandidatesCore(interactorId, source, rawCandidates);
    }

    /// <summary>
    /// Direct non-physical candidate submission channel for custom samplers (e.g., 3D raycasts,
    /// grid lookups, or scripted triggers) sharing the exact same selection, request, and session
    /// state machine as registered scene interactables.
    /// </summary>
    public SceneInteractionSyncResult SubmitExternalCandidates(
        InteractorId interactorId,
        InteractionSource source,
        IReadOnlyList<InteractionCandidate> candidates) =>
        CommitCandidatesCore(interactorId, source, candidates);

    private SceneInteractionSyncResult CommitCandidatesCore(
        InteractorId interactorId,
        InteractionSource source,
        IReadOnlyList<InteractionCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "InteractionSource must be a defined value.");
        }

        IReadOnlyList<InteractionCandidate> submitted = SnapshotCandidates(candidates);
        if (interactorId.IsValid)
        {
            _lastSubmittedCandidates[new SubmissionKey(interactorId, source)] = submitted;
        }

        InteractionResult<InteractionSelectionSnapshot> selectionResult = System.UpdateSelection(interactorId, source, submitted);
        return new SceneInteractionSyncResult(interactorId, source, submitted, selectionResult);
    }

    /// <summary>
    /// Returns the immutable read-only candidate list most recently submitted for
    /// (<paramref name="interactorId"/>, <paramref name="source"/>).
    /// </summary>
    public IReadOnlyList<InteractionCandidate> GetLastSubmittedCandidates(
        InteractorId interactorId,
        InteractionSource source)
    {
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "InteractionSource must be a defined value.");
        }

        if (interactorId.IsValid
            && _lastSubmittedCandidates.TryGetValue(new SubmissionKey(interactorId, source), out IReadOnlyList<InteractionCandidate>? candidates))
        {
            return candidates;
        }

        return [];
    }

    public void AttachSensor(IInteractionSensorAdapter sensor)
    {
        ArgumentNullException.ThrowIfNull(sensor);

        for (int i = 0; i < _attachedSensors.Count; i++)
        {
            if (ReferenceEquals(_attachedSensors[i], sensor))
            {
                return;
            }
        }

        _attachedSensors.Add(sensor);
    }

    public bool DetachSensor(IInteractionSensorAdapter sensor)
    {
        ArgumentNullException.ThrowIfNull(sensor);

        for (int i = 0; i < _attachedSensors.Count; i++)
        {
            if (ReferenceEquals(_attachedSensors[i], sensor))
            {
                _attachedSensors.RemoveAt(i);
                return true;
            }
        }

        return false;
    }

    public InteractionRequestResult RequestFocusedInteraction(
        InteractorId interactorId,
        InteractionSource source,
        InteractionOptionId? optionId = null) =>
        System.RequestFocusedInteraction(interactorId, source, optionId);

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

    internal void HandleNodeReady(SceneInteractableNode node)
    {
        if (Engine.IsEditorHint()
            || _isUnloaded
            || !_isReady
            || (!AutoScanOnReady && !_hasScannedOnce)
            || IsSelfOrAncestorQueuedForDeletion()
            || !GodotObject.IsInstanceValid(node)
            || node.IsQueuedForDeletion()
            || !IsManagedNode(node))
        {
            return;
        }

        PruneStaleRegistrations();
        TryRegisterManagedNode(node);
        _lastValidationReport = ValidateSceneCore(excludeNode: null);
    }

    internal void HandleNodeExitingTree(SceneInteractableNode node)
    {
        if (_isUnloaded)
        {
            return;
        }

        if (!Engine.IsEditorHint() && IsSelfOrAncestorQueuedForDeletion())
        {
            UnloadCleanup();
            return;
        }

        if (!Engine.IsEditorHint()
            && _registeredByNode.TryGetValue(node, out RegisteredNodeEntry entry))
        {
            RemoveRegistrationRecord(node, entry);
        }

        NotifySensorsRemoveNode(node);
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

        _ = _system?.UnregisterInteractable(entry.Id);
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

    private void NotifySensorsRemoveNode(SceneInteractableNode node)
    {
        for (int i = 0; i < _attachedSensors.Count; i++)
        {
            _attachedSensors[i].RemoveNode(node);
        }
    }

    private void NotifySensorsClearRawOverlaps()
    {
        for (int i = 0; i < _attachedSensors.Count; i++)
        {
            _attachedSensors[i].ClearRawOverlaps();
        }
    }

    private void DetachAndDisposeSensors()
    {
        if (_attachedSensors.Count == 0)
        {
            return;
        }

        IInteractionSensorAdapter[] snapshot = _attachedSensors.ToArray();
        _attachedSensors.Clear();

        for (int i = 0; i < snapshot.Length; i++)
        {
            IInteractionSensorAdapter sensor = snapshot[i];
            sensor.ClearRawOverlaps();
            if (sensor is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    private bool IsSelfOrAncestorQueuedForDeletion()
    {
        Node? cursor = this;
        while (cursor is not null && GodotObject.IsInstanceValid(cursor))
        {
            if (cursor.IsQueuedForDeletion())
            {
                return true;
            }

            cursor = cursor.GetParent();
        }

        return false;
    }

    private static InteractionOptionProvider CreateOptionProviderFor(SceneInteractableNode node) =>
        query =>
        {
            if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
            {
                return [];
            }

            InteractionOptionProvider? dynamicProvider = node.DynamicOptionProvider;
            if (dynamicProvider is not null)
            {
                return dynamicProvider(query);
            }

            return ProjectStaticOptions(query.Spec, query.Source);
        };

    private static IReadOnlyList<InteractionOption> ProjectStaticOptions(
        InteractableSpec spec,
        InteractionSource source)
    {
        InteractionTriggerSources sourceMask = source == InteractionSource.Manual
            ? InteractionTriggerSources.Manual
            : InteractionTriggerSources.Contact;

        IReadOnlyList<InteractionOptionSpec> staticOptions = spec.Options;
        List<InteractionOption>? matched = null;

        for (int i = 0; i < staticOptions.Count; i++)
        {
            InteractionOptionSpec optionSpec = staticOptions[i];
            if ((optionSpec.AllowedSources & sourceMask) == 0)
            {
                continue;
            }

            matched ??= new List<InteractionOption>();
            matched.Add(new InteractionOption(optionSpec.OptionId, optionSpec.Priority, optionSpec.CompletionMode));
        }

        return matched is null || matched.Count == 0 ? [] : matched;
    }

    private static IReadOnlyList<InteractionCandidate> SnapshotCandidates(IReadOnlyList<InteractionCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        var copy = new InteractionCandidate[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            copy[i] = candidates[i];
        }

        return Array.AsReadOnly(copy);
    }

    private readonly record struct RegisteredNodeEntry(InteractableId Id, long Sequence);

    private readonly record struct SubmissionKey(InteractorId InteractorId, InteractionSource Source);
}
