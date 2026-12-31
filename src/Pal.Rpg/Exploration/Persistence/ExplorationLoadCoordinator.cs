using System.Collections.ObjectModel;
using System.Globalization;
using Pal.Gameplay.GAS;
using Pal.Rpg.Exploration.Orchestration;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Non-bypassable four-step atomic joint load-save coordinator uniting
/// <see cref="GameEventOrchestrator"/> (session-scoped <c>Input.Block.Exploration</c> lock),
/// <see cref="StoryProgressStore"/>, <see cref="SceneObjectStateStore"/>,
/// <see cref="SceneHydrationController"/>, and extensible external <see cref="IExplorationLoadParticipant"/>
/// modules:
/// <list type="number">
/// <item><description>Acquire exclusive <c>LoadSave</c> lock and run full zero-side-effect preflight across snapshot/JSON, schemas, and all registered external participants.</description></item>
/// <item><description>Atomically replace story progress, scene object dirty state, and commit all external participants (with reverse-order rollback on failure).</description></item>
/// <item><description>Rebuild and hydrate the target scene with <see cref="SceneEntryReason.LoadSave"/> (Hydrate Before Ready, suppressing entry auto-events and landing contact triggers).</description></item>
/// <item><description>Reset transient orchestration state (old active event, pending interrupt, queued events, staged pending input, old external handoff scopes) with aggregated <c>InteractionRequestId</c> reporting, then revoke the <c>LoadSave</c> lock source.</description></item>
/// </list>
/// </summary>
public sealed class ExplorationLoadCoordinator
{
    private readonly GameEventOrchestrator _eventOrchestrator;
    private readonly StoryProgressStore _storyProgressStore;
    private readonly SceneObjectStateStore _sceneObjectStateStore;
    private readonly SceneHydrationController _sceneHydrationController;
    private readonly List<IExplorationLoadParticipant> _participants = [];
    private readonly HashSet<string> _participantIds = new(StringComparer.Ordinal);
    private ulong _nextLoadSequence;
    private bool _isLoadInProgress;

    public ExplorationLoadCoordinator(
        GameEventOrchestrator eventOrchestrator,
        StoryProgressStore storyProgressStore,
        SceneObjectStateStore sceneObjectStateStore,
        SceneHydrationController sceneHydrationController,
        IEnumerable<IExplorationLoadParticipant>? participants = null)
    {
        _eventOrchestrator = eventOrchestrator ?? throw new ArgumentNullException(nameof(eventOrchestrator));
        _storyProgressStore = storyProgressStore ?? throw new ArgumentNullException(nameof(storyProgressStore));
        _sceneObjectStateStore = sceneObjectStateStore ?? throw new ArgumentNullException(nameof(sceneObjectStateStore));
        _sceneHydrationController = sceneHydrationController ?? throw new ArgumentNullException(nameof(sceneHydrationController));

        if (participants is not null)
        {
            foreach (IExplorationLoadParticipant participant in participants)
            {
                RegisterParticipant(participant);
            }
        }
    }

    public bool IsLoadInProgress => _isLoadInProgress;

    public IReadOnlyList<IExplorationLoadParticipant> Participants
        => _participants.Count == 0
            ? ReadOnlyCollection<IExplorationLoadParticipant>.Empty
            : Array.AsReadOnly(_participants.ToArray());

    public void RegisterParticipant(IExplorationLoadParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);

        if (_isLoadInProgress)
        {
            throw new InvalidOperationException("Cannot register load participants while a load operation is in progress.");
        }

        if (!PersistenceKeyValidation.IsValidIdentifier(participant.ParticipantId))
        {
            throw new ArgumentException(
                "ParticipantId must be a non-empty identifier without leading/trailing whitespace or control characters.",
                nameof(participant));
        }

        if (!_participantIds.Add(participant.ParticipantId))
        {
            throw new ArgumentException(
                $"Duplicate load participant id '{participant.ParticipantId}'.",
                nameof(participant));
        }

        _participants.Add(participant);
    }

    public ExplorationLoadResult LoadFromJson(
        string? snapshotJson,
        Func<SceneId, ISceneHydrationTarget> sceneTargetFactory,
        ExplorationLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sceneTargetFactory);

        return ExecuteLoadCore(
            resolveSnapshot: () =>
            {
                ExplorationSnapshotDecodeResult decodeResult = ExplorationSnapshotJson.TryDecode(
                    snapshotJson,
                    _storyProgressStore.Schema,
                    _sceneObjectStateStore.Schema);
                if (decodeResult.IsFailure)
                {
                    var diagnostics = new List<ExplorationLoadDiagnostic>(decodeResult.Diagnostics.Count);
                    for (int i = 0; i < decodeResult.Diagnostics.Count; i++)
                    {
                        ExplorationSnapshotJsonDiagnostic diag = decodeResult.Diagnostics[i];
                        diagnostics.Add(new ExplorationLoadDiagnostic(
                            ExplorationLoadStage.LockAndPreflight,
                            ExplorationLoadFailureCode.JsonDecodeFailed,
                            diag.JsonPath,
                            $"{diag.Code}: {diag.Detail}"));
                    }

                    return (null, ExplorationLoadFailureCode.JsonDecodeFailed, diagnostics);
                }

                return (decodeResult.Snapshot, ExplorationLoadFailureCode.None, null);
            },
            sceneTargetFactory,
            options);
    }

    public ExplorationLoadResult LoadSnapshot(
        ExplorationSnapshot? snapshot,
        Func<SceneId, ISceneHydrationTarget> sceneTargetFactory,
        ExplorationLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sceneTargetFactory);

        return ExecuteLoadCore(
            resolveSnapshot: () =>
            {
                if (snapshot is null)
                {
                    return (
                        null,
                        ExplorationLoadFailureCode.InvalidSnapshot,
                        [
                            new ExplorationLoadDiagnostic(
                                ExplorationLoadStage.LockAndPreflight,
                                ExplorationLoadFailureCode.InvalidSnapshot,
                                "Snapshot",
                                "ExplorationSnapshot cannot be null."),
                        ]);
                }

                if (snapshot.FormatVersion != ExplorationSnapshot.CurrentFormatVersion)
                {
                    return (
                        null,
                        ExplorationLoadFailureCode.UnsupportedFormatVersion,
                        [
                            new ExplorationLoadDiagnostic(
                                ExplorationLoadStage.LockAndPreflight,
                                ExplorationLoadFailureCode.UnsupportedFormatVersion,
                                "Snapshot.FormatVersion",
                                $"Unsupported ExplorationSnapshot FormatVersion {snapshot.FormatVersion}; expected {ExplorationSnapshot.CurrentFormatVersion}."),
                        ]);
                }

                PersistenceValidationResult storyValidation =
                    _storyProgressStore.ValidateReplacementEntries(snapshot.StoryProgressEntries);
                PersistenceValidationResult sceneValidation =
                    _sceneObjectStateStore.ValidateReplacementPatches(snapshot.SceneObjectPatches);

                if (storyValidation.IsFailure || sceneValidation.IsFailure)
                {
                    var diagnostics = new List<ExplorationLoadDiagnostic>(
                        storyValidation.Errors.Count + sceneValidation.Errors.Count);
                    for (int i = 0; i < storyValidation.Errors.Count; i++)
                    {
                        PersistenceValidationError error = storyValidation.Errors[i];
                        diagnostics.Add(new ExplorationLoadDiagnostic(
                            ExplorationLoadStage.LockAndPreflight,
                            ExplorationLoadFailureCode.SnapshotSchemaValidationFailed,
                            $"StoryProgress.{error.FieldPath}",
                            $"{error.Code}: {error.Detail}"));
                    }

                    for (int i = 0; i < sceneValidation.Errors.Count; i++)
                    {
                        PersistenceValidationError error = sceneValidation.Errors[i];
                        diagnostics.Add(new ExplorationLoadDiagnostic(
                            ExplorationLoadStage.LockAndPreflight,
                            ExplorationLoadFailureCode.SnapshotSchemaValidationFailed,
                            $"SceneObjects.{error.FieldPath}",
                            $"{error.Code}: {error.Detail}"));
                    }

                    return (null, ExplorationLoadFailureCode.SnapshotSchemaValidationFailed, diagnostics);
                }

                return (snapshot, ExplorationLoadFailureCode.None, null);
            },
            sceneTargetFactory,
            options);
    }

    private ExplorationLoadResult ExecuteLoadCore(
        Func<(ExplorationSnapshot? Snapshot, ExplorationLoadFailureCode ErrorCode, List<ExplorationLoadDiagnostic>? Diagnostics)> resolveSnapshot,
        Func<SceneId, ISceneHydrationTarget> sceneTargetFactory,
        ExplorationLoadOptions? options)
    {
        if (_isLoadInProgress)
        {
            return ExplorationLoadResult.SingleFailure(
                ExplorationLoadStage.LockAndPreflight,
                ExplorationLoadFailureCode.ReentrancyDetected,
                nameof(ExplorationLoadCoordinator),
                "Cannot start a nested exploration load while another load is already in progress.");
        }

        UnknownPlacementPolicy unknownPlacementPolicy = options?.UnknownPlacementPolicy ?? UnknownPlacementPolicy.FailLoud;
        if (unknownPlacementPolicy is not (UnknownPlacementPolicy.FailLoud or UnknownPlacementPolicy.SkipWithDiagnostic))
        {
            return ExplorationLoadResult.SingleFailure(
                ExplorationLoadStage.LockAndPreflight,
                ExplorationLoadFailureCode.InvalidOptions,
                nameof(ExplorationLoadOptions.UnknownPlacementPolicy),
                $"Unsupported UnknownPlacementPolicy '{unknownPlacementPolicy}'.");
        }

        if (options?.LoadLockSource is { } customSource && !customSource.IsValid)
        {
            return ExplorationLoadResult.SingleFailure(
                ExplorationLoadStage.LockAndPreflight,
                ExplorationLoadFailureCode.InvalidOptions,
                nameof(ExplorationLoadOptions.LoadLockSource),
                "Custom LoadLockSource must be a valid GrantSource.");
        }

        _isLoadInProgress = true;
        try
        {
            // Step 1: Acquire exclusive LoadSave lock source on session-scoped Input.Block.Exploration
            // and run complete zero-side-effect preflight across snapshot/JSON, schemas, and all external participants.
            GrantSource loadLockSource = options?.LoadLockSource ?? AllocateLoadLockSource();
            GameEventOrchestratorStepResult lockAcquireResult = _eventOrchestrator.BeginExternalScope(loadLockSource);
            if (lockAcquireResult.IsFailure)
            {
                return ExplorationLoadResult.SingleFailure(
                    ExplorationLoadStage.LockAndPreflight,
                    ExplorationLoadFailureCode.LockAcquisitionFailed,
                    loadLockSource.ToString(),
                    $"Failed to acquire LoadSave exploration input lock: {lockAcquireResult.Error} ({lockAcquireResult.Detail}).",
                    loadLockSource: loadLockSource);
            }

            (ExplorationSnapshot? snapshot, ExplorationLoadFailureCode resolveError, List<ExplorationLoadDiagnostic>? resolveDiagnostics) =
                resolveSnapshot();
            if (snapshot is null)
            {
                GameEventOrchestratorStepResult unlockOnResolveFail = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                return ExplorationLoadResult.Failure(
                    ExplorationLoadStage.LockAndPreflight,
                    resolveError,
                    PersistenceCollectionHelper.FreezeList(resolveDiagnostics),
                    loadLockSource: loadLockSource,
                    rolledBackDomainState: false,
                    unlockResult: unlockOnResolveFail);
            }

            var context = new ExplorationLoadContext(snapshot);
            var preparedStates = new List<PreparedParticipant>(_participants.Count);
            for (int i = 0; i < _participants.Count; i++)
            {
                IExplorationLoadParticipant participant = _participants[i];
                ExplorationLoadParticipantPrepareResult? prepareResult;
                try
                {
                    prepareResult = participant.PrepareRestore(context);
                }
                catch (Exception ex)
                {
                    GameEventOrchestratorStepResult unlockOnThrow = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                    return ExplorationLoadResult.SingleFailure(
                        ExplorationLoadStage.LockAndPreflight,
                        ExplorationLoadFailureCode.ParticipantPreflightFailed,
                        participant.ParticipantId,
                        $"Participant '{participant.ParticipantId}' threw during preflight: {ex.Message}",
                        loadLockSource: loadLockSource,
                        rolledBackDomainState: false,
                        unlockResult: unlockOnThrow);
                }

                if (prepareResult is null || prepareResult.IsFailure || prepareResult.PreparedState is null)
                {
                    string detail = string.IsNullOrWhiteSpace(prepareResult?.Detail)
                        ? $"Participant '{participant.ParticipantId}' failed preflight validation."
                        : prepareResult.Detail;
                    GameEventOrchestratorStepResult unlockOnFail = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                    return ExplorationLoadResult.SingleFailure(
                        ExplorationLoadStage.LockAndPreflight,
                        ExplorationLoadFailureCode.ParticipantPreflightFailed,
                        participant.ParticipantId,
                        detail,
                        loadLockSource: loadLockSource,
                        rolledBackDomainState: false,
                        unlockResult: unlockOnFail);
                }

                preparedStates.Add(new PreparedParticipant(participant.ParticipantId, prepareResult.PreparedState));
            }

            // Step 2: Capture pre-load rollback points and atomically commit story progress,
            // scene object sparse state, and all external participants in registration order.
            IReadOnlyList<StoryProgressEntry> previousStoryEntries = _storyProgressStore.ExportDirtyEntries();
            IReadOnlyList<SceneObjectStatePatch> previousScenePatches = _sceneObjectStateStore.ExportAllDirtyObjects();

            bool storyCommitted = false;
            bool sceneObjectsCommitted = false;
            int committedParticipantCount = 0;

            PersistenceValidationResult storyCommit = _storyProgressStore.ReplaceAllDirtyEntries(snapshot.StoryProgressEntries);
            if (storyCommit.IsFailure)
            {
                GameEventOrchestratorStepResult unlock = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                return ExplorationLoadResult.SingleFailure(
                    ExplorationLoadStage.DomainCommit,
                    ExplorationLoadFailureCode.DomainCommitFailed,
                    nameof(StoryProgressStore),
                    $"Failed to replace StoryProgressStore during Step 2: {storyCommit.Errors[0].Code} ({storyCommit.Errors[0].Detail}).",
                    loadLockSource: loadLockSource,
                    rolledBackDomainState: false,
                    unlockResult: unlock);
            }

            storyCommitted = true;

            PersistenceValidationResult sceneCommit = _sceneObjectStateStore.ReplaceAllDirtyObjects(snapshot.SceneObjectPatches);
            if (sceneCommit.IsFailure)
            {
                var rollbackDiagnostics = new List<ExplorationLoadDiagnostic>
                {
                    new(
                        ExplorationLoadStage.DomainCommit,
                        ExplorationLoadFailureCode.DomainCommitFailed,
                        nameof(SceneObjectStateStore),
                        $"Failed to replace SceneObjectStateStore during Step 2: {sceneCommit.Errors[0].Code} ({sceneCommit.Errors[0].Detail})."),
                };
                RollbackDomainState(
                    previousStoryEntries,
                    previousScenePatches,
                    storyCommitted,
                    sceneObjectsCommitted,
                    preparedStates,
                    committedParticipantCount,
                    rollbackDiagnostics);
                GameEventOrchestratorStepResult unlock = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                return ExplorationLoadResult.Failure(
                    ExplorationLoadStage.DomainCommit,
                    ExplorationLoadFailureCode.DomainCommitFailed,
                    PersistenceCollectionHelper.FreezeList(rollbackDiagnostics),
                    loadLockSource: loadLockSource,
                    rolledBackDomainState: true,
                    unlockResult: unlock);
            }

            sceneObjectsCommitted = true;

            for (int i = 0; i < preparedStates.Count; i++)
            {
                PreparedParticipant prepared = preparedStates[i];
                try
                {
                    prepared.State.Commit();
                    committedParticipantCount = i + 1;
                }
                catch (Exception ex)
                {
                    var diagnostics = new List<ExplorationLoadDiagnostic>
                    {
                        new(
                            ExplorationLoadStage.DomainCommit,
                            ExplorationLoadFailureCode.ParticipantCommitFailed,
                            prepared.ParticipantId,
                            $"Participant '{prepared.ParticipantId}' threw during commit: {ex.Message}"),
                    };
                    RollbackDomainState(
                        previousStoryEntries,
                        previousScenePatches,
                        storyCommitted,
                        sceneObjectsCommitted,
                        preparedStates,
                        committedParticipantCount,
                        diagnostics);
                    GameEventOrchestratorStepResult unlock = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                    return ExplorationLoadResult.Failure(
                        ExplorationLoadStage.DomainCommit,
                        ExplorationLoadFailureCode.ParticipantCommitFailed,
                        PersistenceCollectionHelper.FreezeList(diagnostics),
                        loadLockSource: loadLockSource,
                        rolledBackDomainState: true,
                        unlockResult: unlock);
                }
            }

            // Step 3: Resolve target scene host and execute Hydrate Before Ready with SceneEntryReason.LoadSave.
            ISceneHydrationTarget? target;
            try
            {
                target = sceneTargetFactory(snapshot.CurrentSceneId);
            }
            catch (Exception ex)
            {
                var diagnostics = new List<ExplorationLoadDiagnostic>
                {
                    new(
                        ExplorationLoadStage.SceneHydration,
                        ExplorationLoadFailureCode.SceneTargetResolutionFailed,
                        snapshot.CurrentSceneId.Value,
                        $"Scene target factory threw for '{snapshot.CurrentSceneId.Value}': {ex.Message}"),
                };
                RollbackDomainState(
                    previousStoryEntries,
                    previousScenePatches,
                    storyCommitted,
                    sceneObjectsCommitted,
                    preparedStates,
                    committedParticipantCount,
                    diagnostics);
                GameEventOrchestratorStepResult unlock = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                return ExplorationLoadResult.Failure(
                    ExplorationLoadStage.SceneHydration,
                    ExplorationLoadFailureCode.SceneTargetResolutionFailed,
                    PersistenceCollectionHelper.FreezeList(diagnostics),
                    loadLockSource: loadLockSource,
                    rolledBackDomainState: true,
                    unlockResult: unlock);
            }

            if (target is null || target.SceneId != snapshot.CurrentSceneId)
            {
                string detail = target is null
                    ? $"Scene target factory returned null for '{snapshot.CurrentSceneId.Value}'."
                    : $"Scene target factory returned SceneId '{target.SceneId.Value}' instead of expected '{snapshot.CurrentSceneId.Value}'.";
                var diagnostics = new List<ExplorationLoadDiagnostic>
                {
                    new(
                        ExplorationLoadStage.SceneHydration,
                        ExplorationLoadFailureCode.SceneTargetResolutionFailed,
                        snapshot.CurrentSceneId.Value,
                        detail),
                };
                RollbackDomainState(
                    previousStoryEntries,
                    previousScenePatches,
                    storyCommitted,
                    sceneObjectsCommitted,
                    preparedStates,
                    committedParticipantCount,
                    diagnostics);
                GameEventOrchestratorStepResult unlock = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                return ExplorationLoadResult.Failure(
                    ExplorationLoadStage.SceneHydration,
                    ExplorationLoadFailureCode.SceneTargetResolutionFailed,
                    PersistenceCollectionHelper.FreezeList(diagnostics),
                    loadLockSource: loadLockSource,
                    rolledBackDomainState: true,
                    unlockResult: unlock);
            }

            if (_sceneHydrationController.State != SceneHydrationState.Unloaded)
            {
                SceneHydrationTransitionResult unloadResult = _sceneHydrationController.Unload();
                if (unloadResult.IsFailure)
                {
                    var diagnostics = new List<ExplorationLoadDiagnostic>
                    {
                        new(
                            ExplorationLoadStage.SceneHydration,
                            ExplorationLoadFailureCode.SceneHydrationFailed,
                            snapshot.CurrentSceneId.Value,
                            $"Failed to unload previous scene before hydration: {unloadResult.ErrorCode} ({unloadResult.Detail})."),
                    };
                    RollbackDomainState(
                        previousStoryEntries,
                        previousScenePatches,
                        storyCommitted,
                        sceneObjectsCommitted,
                        preparedStates,
                        committedParticipantCount,
                        diagnostics);
                    GameEventOrchestratorStepResult unlock = _eventOrchestrator.CompleteExternalScope(loadLockSource);
                    return ExplorationLoadResult.Failure(
                        ExplorationLoadStage.SceneHydration,
                        ExplorationLoadFailureCode.SceneHydrationFailed,
                        PersistenceCollectionHelper.FreezeList(diagnostics),
                        loadLockSource: loadLockSource,
                        rolledBackDomainState: true,
                        unlockResult: unlock);
                }
            }

            SceneHydrationResult? hydrationResult = null;
            Exception? hydrationException = null;
            try
            {
                hydrationResult = _sceneHydrationController.Hydrate(
                    _sceneObjectStateStore,
                    target,
                    SceneEntryReason.LoadSave,
                    unknownPlacementPolicy);
            }
            catch (Exception ex)
            {
                hydrationException = ex;
            }

            if (hydrationException is not null || hydrationResult is null || hydrationResult.IsFailure)
            {
                var diagnostics = new List<ExplorationLoadDiagnostic>();
                if (hydrationException is not null)
                {
                    diagnostics.Add(new ExplorationLoadDiagnostic(
                        ExplorationLoadStage.SceneHydration,
                        ExplorationLoadFailureCode.SceneHydrationFailed,
                        snapshot.CurrentSceneId.Value,
                        $"Scene hydration threw for '{snapshot.CurrentSceneId.Value}': {hydrationException.Message}"));
                }
                else if (hydrationResult is not null && hydrationResult.Diagnostics.Count > 0)
                {
                    for (int i = 0; i < hydrationResult.Diagnostics.Count; i++)
                    {
                        SceneHydrationDiagnostic hd = hydrationResult.Diagnostics[i];
                        string source = hd.PlacementId.IsValid
                            ? $"{hd.SceneId.Value}/{hd.PlacementId.Value}"
                            : hd.SceneId.Value;
                        diagnostics.Add(new ExplorationLoadDiagnostic(
                            ExplorationLoadStage.SceneHydration,
                            ExplorationLoadFailureCode.SceneHydrationFailed,
                            source,
                            $"{hd.Code}: {hd.Detail}"));
                    }
                }
                else
                {
                    diagnostics.Add(new ExplorationLoadDiagnostic(
                        ExplorationLoadStage.SceneHydration,
                        ExplorationLoadFailureCode.SceneHydrationFailed,
                        snapshot.CurrentSceneId.Value,
                        $"Scene hydration failed for '{snapshot.CurrentSceneId.Value}'."));
                }

                // Roll back Step 2 domain truth and cleanly finalize orchestrator & LoadSave lock.
                RollbackDomainState(
                    previousStoryEntries,
                    previousScenePatches,
                    storyCommitted,
                    sceneObjectsCommitted,
                    preparedStates,
                    committedParticipantCount,
                    diagnostics);

                GameEventOrchestratorResetResult failureReset =
                    _eventOrchestrator.ResetOrchestrationState(preserveDirectExternalScopes: true);
                GameEventOrchestratorStepResult failureUnlock =
                    _eventOrchestrator.CompleteExternalScope(loadLockSource);

                return ExplorationLoadResult.Failure(
                    ExplorationLoadStage.SceneHydration,
                    ExplorationLoadFailureCode.SceneHydrationFailed,
                    PersistenceCollectionHelper.FreezeList(diagnostics),
                    loadLockSource: loadLockSource,
                    rolledBackDomainState: true,
                    hydrationResult: hydrationResult,
                    orchestratorResetResult: failureReset,
                    unlockResult: failureUnlock);
            }

            // Step 4: Force-reset transient orchestration state (clearing old active event, pending interrupt,
            // queued events, staged pending input, and old EventHandoff scopes while preserving concurrent
            // DirectLock external scopes including loadLockSource), then revoke loadLockSource.
            GameEventOrchestratorResetResult resetResult =
                _eventOrchestrator.ResetOrchestrationState(preserveDirectExternalScopes: true);
            GameEventOrchestratorStepResult unlockResult =
                _eventOrchestrator.CompleteExternalScope(loadLockSource);

            if (unlockResult.IsFailure)
            {
                return ExplorationLoadResult.SingleFailure(
                    ExplorationLoadStage.CleanupAndUnlock,
                    ExplorationLoadFailureCode.UnlockFailed,
                    loadLockSource.ToString(),
                    $"Failed to release LoadSave lock source '{loadLockSource}': {unlockResult.Error} ({unlockResult.Detail}).",
                    loadLockSource: loadLockSource,
                    rolledBackDomainState: false,
                    hydrationResult: hydrationResult,
                    orchestratorResetResult: resetResult,
                    unlockResult: unlockResult);
            }

            return ExplorationLoadResult.Success(
                snapshot,
                loadLockSource,
                hydrationResult,
                resetResult,
                unlockResult);
        }
        finally
        {
            _isLoadInProgress = false;
        }
    }

    private void RollbackDomainState(
        IReadOnlyList<StoryProgressEntry> previousStoryEntries,
        IReadOnlyList<SceneObjectStatePatch> previousScenePatches,
        bool storyCommitted,
        bool sceneObjectsCommitted,
        List<PreparedParticipant> preparedStates,
        int committedParticipantCount,
        List<ExplorationLoadDiagnostic> diagnostics)
    {
        for (int i = committedParticipantCount - 1; i >= 0; i--)
        {
            PreparedParticipant prepared = preparedStates[i];
            try
            {
                prepared.State.Rollback();
            }
            catch (Exception ex)
            {
                diagnostics.Add(new ExplorationLoadDiagnostic(
                    ExplorationLoadStage.DomainCommit,
                    ExplorationLoadFailureCode.ParticipantCommitFailed,
                    prepared.ParticipantId,
                    $"Participant '{prepared.ParticipantId}' threw during rollback: {ex.Message}"));
            }
        }

        if (sceneObjectsCommitted)
        {
            _ = _sceneObjectStateStore.ReplaceAllDirtyObjects(previousScenePatches);
        }

        if (storyCommitted)
        {
            _ = _storyProgressStore.ReplaceAllDirtyEntries(previousStoryEntries);
        }
    }

    private GrantSource AllocateLoadLockSource()
    {
        checked
        {
            _nextLoadSequence++;
        }

        return new GrantSource(
            string.Create(CultureInfo.InvariantCulture, $"load_save:{_nextLoadSequence}"),
            ExplorationInputLockSourceCategories.LoadSave);
    }

    private readonly record struct PreparedParticipant(
        string ParticipantId,
        IExplorationLoadPreparedState State);
}
