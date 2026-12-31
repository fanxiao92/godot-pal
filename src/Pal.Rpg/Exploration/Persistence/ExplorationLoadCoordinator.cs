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
                    bool hasUnsupportedVersion = false;
                    bool hasJsonSyntaxOrStructureError = false;

                    for (int i = 0; i < decodeResult.Diagnostics.Count; i++)
                    {
                        ExplorationSnapshotJsonDiagnostic diag = decodeResult.Diagnostics[i];
                        ExplorationLoadFailureCode mappedCode = MapJsonDecodeFailureCode(diag.Code);
                        if (mappedCode == ExplorationLoadFailureCode.UnsupportedFormatVersion)
                        {
                            hasUnsupportedVersion = true;
                        }
                        else if (mappedCode == ExplorationLoadFailureCode.JsonDecodeFailed)
                        {
                            hasJsonSyntaxOrStructureError = true;
                        }

                        diagnostics.Add(new ExplorationLoadDiagnostic(
                            ExplorationLoadStage.LockAndPreflight,
                            mappedCode,
                            diag.JsonPath,
                            $"{diag.Code}: {diag.Detail}"));
                    }

                    ExplorationLoadFailureCode topFailureCode = hasUnsupportedVersion
                        ? ExplorationLoadFailureCode.UnsupportedFormatVersion
                        : hasJsonSyntaxOrStructureError
                            ? ExplorationLoadFailureCode.JsonDecodeFailed
                            : ExplorationLoadFailureCode.SnapshotSchemaValidationFailed;

                    return (null, topFailureCode, diagnostics);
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
                return FailAndUnlock(
                    ExplorationLoadStage.LockAndPreflight,
                    resolveError,
                    resolveDiagnostics ?? [],
                    loadLockSource);
            }

            if (!TryRunParticipantPreflight(snapshot, loadLockSource, out List<PreparedParticipant>? preparedStates, out ExplorationLoadResult? preflightFailure))
            {
                return preflightFailure!;
            }

            // Step 2: Capture pre-load rollback points and atomically commit story progress,
            // scene object sparse state, and all external participants in registration order.
            var transaction = new LoadTransactionState(
                loadLockSource,
                _storyProgressStore.ExportDirtyEntries(),
                _sceneObjectStateStore.ExportAllDirtyObjects(),
                preparedStates!);

            if (!TryCommitDomainState(snapshot, transaction, out ExplorationLoadResult? commitFailure))
            {
                return commitFailure!;
            }

            // Step 3: Resolve target scene host and execute Hydrate Before Ready with SceneEntryReason.LoadSave.
            if (!TryResolveAndHydrateScene(
                snapshot,
                sceneTargetFactory,
                unknownPlacementPolicy,
                transaction,
                out SceneHydrationResult? hydrationResult,
                out ExplorationLoadResult? hydrationFailure))
            {
                return hydrationFailure!;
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
                hydrationResult!,
                resetResult,
                unlockResult);
        }
        finally
        {
            _isLoadInProgress = false;
        }
    }

    private bool TryRunParticipantPreflight(
        ExplorationSnapshot snapshot,
        GrantSource loadLockSource,
        out List<PreparedParticipant>? preparedStates,
        out ExplorationLoadResult? failure)
    {
        var context = new ExplorationLoadContext(snapshot);
        var prepared = new List<PreparedParticipant>(_participants.Count);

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
                preparedStates = null;
                failure = FailSingleAndUnlock(
                    ExplorationLoadStage.LockAndPreflight,
                    ExplorationLoadFailureCode.ParticipantPreflightFailed,
                    participant.ParticipantId,
                    $"Participant '{participant.ParticipantId}' threw during preflight: {ex.Message}",
                    loadLockSource);
                return false;
            }

            if (prepareResult is null || prepareResult.IsFailure || prepareResult.PreparedState is null)
            {
                string detail = string.IsNullOrWhiteSpace(prepareResult?.Detail)
                    ? $"Participant '{participant.ParticipantId}' failed preflight validation."
                    : prepareResult.Detail;
                preparedStates = null;
                failure = FailSingleAndUnlock(
                    ExplorationLoadStage.LockAndPreflight,
                    ExplorationLoadFailureCode.ParticipantPreflightFailed,
                    participant.ParticipantId,
                    detail,
                    loadLockSource);
                return false;
            }

            prepared.Add(new PreparedParticipant(participant.ParticipantId, prepareResult.PreparedState));
        }

        preparedStates = prepared;
        failure = null;
        return true;
    }

    private bool TryCommitDomainState(
        ExplorationSnapshot snapshot,
        LoadTransactionState transaction,
        out ExplorationLoadResult? failure)
    {
        PersistenceValidationResult storyCommit = _storyProgressStore.ReplaceAllDirtyEntries(snapshot.StoryProgressEntries);
        if (storyCommit.IsFailure)
        {
            failure = FailSingleAndUnlock(
                ExplorationLoadStage.DomainCommit,
                ExplorationLoadFailureCode.DomainCommitFailed,
                nameof(StoryProgressStore),
                $"Failed to replace StoryProgressStore during Step 2: {storyCommit.Errors[0].Code} ({storyCommit.Errors[0].Detail}).",
                transaction.LoadLockSource);
            return false;
        }

        transaction.StoryCommitted = true;

        PersistenceValidationResult sceneCommit = _sceneObjectStateStore.ReplaceAllDirtyObjects(snapshot.SceneObjectPatches);
        if (sceneCommit.IsFailure)
        {
            failure = FailWithRollbackAndUnlock(
                transaction,
                ExplorationLoadStage.DomainCommit,
                ExplorationLoadFailureCode.DomainCommitFailed,
                nameof(SceneObjectStateStore),
                $"Failed to replace SceneObjectStateStore during Step 2: {sceneCommit.Errors[0].Code} ({sceneCommit.Errors[0].Detail}).");
            return false;
        }

        transaction.SceneObjectsCommitted = true;

        for (int i = 0; i < transaction.PreparedStates.Count; i++)
        {
            PreparedParticipant prepared = transaction.PreparedStates[i];
            try
            {
                prepared.State.Commit();
                transaction.CommittedParticipantCount = i + 1;
            }
            catch (Exception ex)
            {
                failure = FailWithRollbackAndUnlock(
                    transaction,
                    ExplorationLoadStage.DomainCommit,
                    ExplorationLoadFailureCode.ParticipantCommitFailed,
                    prepared.ParticipantId,
                    $"Participant '{prepared.ParticipantId}' threw during commit: {ex.Message}");
                return false;
            }
        }

        failure = null;
        return true;
    }

    private bool TryResolveAndHydrateScene(
        ExplorationSnapshot snapshot,
        Func<SceneId, ISceneHydrationTarget> sceneTargetFactory,
        UnknownPlacementPolicy unknownPlacementPolicy,
        LoadTransactionState transaction,
        out SceneHydrationResult? hydrationResult,
        out ExplorationLoadResult? failure)
    {
        hydrationResult = null;

        ISceneHydrationTarget? target;
        try
        {
            target = sceneTargetFactory(snapshot.CurrentSceneId);
        }
        catch (Exception ex)
        {
            failure = FailWithRollbackAndUnlock(
                transaction,
                ExplorationLoadStage.SceneHydration,
                ExplorationLoadFailureCode.SceneTargetResolutionFailed,
                snapshot.CurrentSceneId.Value,
                $"Scene target factory threw for '{snapshot.CurrentSceneId.Value}': {ex.Message}");
            return false;
        }

        if (target is null || target.SceneId != snapshot.CurrentSceneId)
        {
            string detail = target is null
                ? $"Scene target factory returned null for '{snapshot.CurrentSceneId.Value}'."
                : $"Scene target factory returned SceneId '{target.SceneId.Value}' instead of expected '{snapshot.CurrentSceneId.Value}'.";
            failure = FailWithRollbackAndUnlock(
                transaction,
                ExplorationLoadStage.SceneHydration,
                ExplorationLoadFailureCode.SceneTargetResolutionFailed,
                snapshot.CurrentSceneId.Value,
                detail);
            return false;
        }

        if (_sceneHydrationController.State != SceneHydrationState.Unloaded)
        {
            SceneHydrationTransitionResult unloadResult = _sceneHydrationController.Unload();
            if (unloadResult.IsFailure)
            {
                failure = FailWithRollbackAndUnlock(
                    transaction,
                    ExplorationLoadStage.SceneHydration,
                    ExplorationLoadFailureCode.SceneHydrationFailed,
                    snapshot.CurrentSceneId.Value,
                    $"Failed to unload previous scene before hydration: {unloadResult.ErrorCode} ({unloadResult.Detail}).");
                return false;
            }
        }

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

            failure = FailWithRollbackAndUnlock(
                transaction,
                ExplorationLoadStage.SceneHydration,
                ExplorationLoadFailureCode.SceneHydrationFailed,
                diagnostics,
                resetOrchestrator: true,
                hydrationResult: hydrationResult);
            return false;
        }

        failure = null;
        return true;
    }

    private ExplorationLoadResult FailAndUnlock(
        ExplorationLoadStage stage,
        ExplorationLoadFailureCode failureCode,
        List<ExplorationLoadDiagnostic> diagnostics,
        GrantSource loadLockSource)
    {
        GameEventOrchestratorStepResult unlock = _eventOrchestrator.CompleteExternalScope(loadLockSource);
        return ExplorationLoadResult.Failure(
            stage,
            failureCode,
            PersistenceCollectionHelper.FreezeList(diagnostics),
            loadLockSource: loadLockSource,
            rolledBackDomainState: false,
            unlockResult: unlock);
    }

    private ExplorationLoadResult FailSingleAndUnlock(
        ExplorationLoadStage stage,
        ExplorationLoadFailureCode failureCode,
        string source,
        string detail,
        GrantSource loadLockSource)
        => FailAndUnlock(
            stage,
            failureCode,
            [new ExplorationLoadDiagnostic(stage, failureCode, source, detail)],
            loadLockSource);

    private ExplorationLoadResult FailWithRollbackAndUnlock(
        LoadTransactionState transaction,
        ExplorationLoadStage stage,
        ExplorationLoadFailureCode failureCode,
        string source,
        string detail)
        => FailWithRollbackAndUnlock(
            transaction,
            stage,
            failureCode,
            [new ExplorationLoadDiagnostic(stage, failureCode, source, detail)],
            resetOrchestrator: false,
            hydrationResult: null);

    private ExplorationLoadResult FailWithRollbackAndUnlock(
        LoadTransactionState transaction,
        ExplorationLoadStage stage,
        ExplorationLoadFailureCode failureCode,
        List<ExplorationLoadDiagnostic> diagnostics,
        bool resetOrchestrator,
        SceneHydrationResult? hydrationResult)
    {
        RollbackDomainState(transaction, diagnostics);

        GameEventOrchestratorResetResult? failureReset = resetOrchestrator
            ? _eventOrchestrator.ResetOrchestrationState(preserveDirectExternalScopes: true)
            : null;
        GameEventOrchestratorStepResult unlock = _eventOrchestrator.CompleteExternalScope(transaction.LoadLockSource);

        return ExplorationLoadResult.Failure(
            stage,
            failureCode,
            PersistenceCollectionHelper.FreezeList(diagnostics),
            loadLockSource: transaction.LoadLockSource,
            rolledBackDomainState: true,
            hydrationResult: hydrationResult,
            orchestratorResetResult: failureReset,
            unlockResult: unlock);
    }

    private void RollbackDomainState(
        LoadTransactionState transaction,
        List<ExplorationLoadDiagnostic> diagnostics)
    {
        for (int i = transaction.CommittedParticipantCount - 1; i >= 0; i--)
        {
            PreparedParticipant prepared = transaction.PreparedStates[i];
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

        if (transaction.SceneObjectsCommitted)
        {
            _ = _sceneObjectStateStore.ReplaceAllDirtyObjects(transaction.PreviousScenePatches);
        }

        if (transaction.StoryCommitted)
        {
            _ = _storyProgressStore.ReplaceAllDirtyEntries(transaction.PreviousStoryEntries);
        }
    }

    private static ExplorationLoadFailureCode MapJsonDecodeFailureCode(ExplorationSnapshotJsonErrorCode code)
        => code switch
        {
            ExplorationSnapshotJsonErrorCode.UnsupportedFormatVersion
                => ExplorationLoadFailureCode.UnsupportedFormatVersion,
            ExplorationSnapshotJsonErrorCode.UnknownSchemaKey
                or ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch
                or ExplorationSnapshotJsonErrorCode.ValueOutOfRange
                or ExplorationSnapshotJsonErrorCode.DuplicatePlacementId
                or ExplorationSnapshotJsonErrorCode.EmptyPatch
                => ExplorationLoadFailureCode.SnapshotSchemaValidationFailed,
            _ => ExplorationLoadFailureCode.JsonDecodeFailed,
        };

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

    private sealed class LoadTransactionState
    {
        public LoadTransactionState(
            GrantSource loadLockSource,
            IReadOnlyList<StoryProgressEntry> previousStoryEntries,
            IReadOnlyList<SceneObjectStatePatch> previousScenePatches,
            List<PreparedParticipant> preparedStates)
        {
            LoadLockSource = loadLockSource;
            PreviousStoryEntries = previousStoryEntries;
            PreviousScenePatches = previousScenePatches;
            PreparedStates = preparedStates;
        }

        public GrantSource LoadLockSource { get; }

        public IReadOnlyList<StoryProgressEntry> PreviousStoryEntries { get; }

        public IReadOnlyList<SceneObjectStatePatch> PreviousScenePatches { get; }

        public List<PreparedParticipant> PreparedStates { get; }

        public bool StoryCommitted { get; set; }

        public bool SceneObjectsCommitted { get; set; }

        public int CommittedParticipantCount { get; set; }
    }

    private readonly record struct PreparedParticipant(
        string ParticipantId,
        IExplorationLoadPreparedState State);
}
