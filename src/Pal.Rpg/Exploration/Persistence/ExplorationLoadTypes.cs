using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Exploration.Orchestration;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Read-only context supplied to each <see cref="IExplorationLoadParticipant"/> during Phase 1
/// zero-side-effect preflight.
/// </summary>
public sealed class ExplorationLoadContext
{
    public ExplorationLoadContext(ExplorationSnapshot snapshot)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    }

    public ExplorationSnapshot Snapshot { get; }

    public SceneId TargetSceneId => Snapshot.CurrentSceneId;

    public ExplorationPlayerSpawn TargetPlayerSpawn => Snapshot.PlayerSpawn;

    public SceneEntryReason EntryReason => SceneEntryReason.LoadSave;
}

/// <summary>
/// Prepared candidate restoration state created in Phase 1 without mutating live state.
/// <see cref="Commit"/> applies the candidate in Step 2; <see cref="Rollback"/> restores pre-load
/// state if a subsequent commit or scene hydration step fails.
/// </summary>
public interface IExplorationLoadPreparedState
{
    void Commit();

    void Rollback();
}

/// <summary>
/// Convenience implementation of <see cref="IExplorationLoadPreparedState"/> backed by explicit
/// commit and rollback delegates.
/// </summary>
public sealed class ExplorationLoadPreparedActions : IExplorationLoadPreparedState
{
    private readonly Action _commit;
    private readonly Action _rollback;

    public ExplorationLoadPreparedActions(Action commit, Action rollback)
    {
        _commit = commit ?? throw new ArgumentNullException(nameof(commit));
        _rollback = rollback ?? throw new ArgumentNullException(nameof(rollback));
    }

    public void Commit() => _commit();

    public void Rollback() => _rollback();
}

/// <summary>
/// Result returned by <see cref="IExplorationLoadParticipant.PrepareRestore"/> during Phase 1 preflight.
/// </summary>
public sealed class ExplorationLoadParticipantPrepareResult
{
    private ExplorationLoadParticipantPrepareResult(
        IExplorationLoadPreparedState? preparedState,
        string? errorCode,
        string? detail)
    {
        PreparedState = preparedState;
        ErrorCode = errorCode;
        Detail = detail;
    }

    public bool IsSuccess => PreparedState is not null;

    public bool IsFailure => !IsSuccess;

    public IExplorationLoadPreparedState? PreparedState { get; }

    public string? ErrorCode { get; }

    public string? Detail { get; }

    public static ExplorationLoadParticipantPrepareResult Success(IExplorationLoadPreparedState preparedState)
    {
        ArgumentNullException.ThrowIfNull(preparedState);
        return new ExplorationLoadParticipantPrepareResult(preparedState, null, null);
    }

    public static ExplorationLoadParticipantPrepareResult Failure(string detail, string? errorCode = null)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            throw new ArgumentException("Failure detail must be non-empty.", nameof(detail));
        }

        return new ExplorationLoadParticipantPrepareResult(null, errorCode, detail);
    }
}

/// <summary>
/// Extensible two-phase atomic restore participant for external gameplay modules
/// (such as party, character progression, equipment, inventory, and GAS).
/// </summary>
public interface IExplorationLoadParticipant
{
    string ParticipantId { get; }

    ExplorationLoadParticipantPrepareResult PrepareRestore(ExplorationLoadContext context);
}

/// <summary>
/// Optional configuration controlling a single joint load-save invocation.
/// </summary>
public sealed record ExplorationLoadOptions(
    UnknownPlacementPolicy UnknownPlacementPolicy = UnknownPlacementPolicy.FailLoud,
    GrantSource? LoadLockSource = null);

/// <summary>
/// Explicit stage within the four-step joint load-save protocol where a failure occurred.
/// </summary>
public enum ExplorationLoadStage
{
    None = 0,
    LockAndPreflight = 1,
    DomainCommit = 2,
    SceneHydration = 3,
    CleanupAndUnlock = 4,
}

/// <summary>
/// Structured failure codes for <see cref="ExplorationLoadCoordinator"/>.
/// </summary>
public enum ExplorationLoadFailureCode
{
    None = 0,
    ReentrancyDetected = 1,
    InvalidOptions = 2,
    LockAcquisitionFailed = 3,
    InvalidSnapshot = 4,
    UnsupportedFormatVersion = 5,
    JsonDecodeFailed = 6,
    SnapshotSchemaValidationFailed = 7,
    ParticipantPreflightFailed = 8,
    DomainCommitFailed = 9,
    ParticipantCommitFailed = 10,
    SceneTargetResolutionFailed = 11,
    SceneHydrationFailed = 12,
    UnlockFailed = 13,
}

/// <summary>
/// Structured diagnostic entry emitted by <see cref="ExplorationLoadCoordinator"/>.
/// </summary>
public sealed record ExplorationLoadDiagnostic(
    ExplorationLoadStage Stage,
    ExplorationLoadFailureCode Code,
    string Source,
    string Detail);

/// <summary>
/// Immutable result of executing the four-step atomic joint load-save protocol.
/// </summary>
public sealed class ExplorationLoadResult
{
    private ExplorationLoadResult(
        bool isSuccess,
        ExplorationLoadStage failureStage,
        ExplorationLoadFailureCode failureCode,
        ExplorationSnapshot? snapshot,
        SceneId loadedSceneId,
        ExplorationPlayerSpawn loadedPlayerSpawn,
        GrantSource loadLockSource,
        bool rolledBackDomainState,
        SceneHydrationResult? hydrationResult,
        GameEventOrchestratorResetResult? orchestratorResetResult,
        GameEventOrchestratorStepResult? unlockResult,
        IReadOnlyList<ExplorationLoadDiagnostic> diagnostics)
    {
        IsSuccess = isSuccess;
        FailureStage = failureStage;
        FailureCode = failureCode;
        Snapshot = snapshot;
        LoadedSceneId = loadedSceneId;
        LoadedPlayerSpawn = loadedPlayerSpawn;
        LoadLockSource = loadLockSource;
        RolledBackDomainState = rolledBackDomainState;
        HydrationResult = hydrationResult;
        OrchestratorResetResult = orchestratorResetResult;
        UnlockResult = unlockResult;
        Diagnostics = diagnostics;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public ExplorationLoadStage FailureStage { get; }

    public ExplorationLoadFailureCode FailureCode { get; }

    public ExplorationSnapshot? Snapshot { get; }

    public SceneId LoadedSceneId { get; }

    public ExplorationPlayerSpawn LoadedPlayerSpawn { get; }

    public SceneEntryReason EntryReason => SceneEntryReason.LoadSave;

    /// <summary>
    /// Always <c>false</c> for <see cref="SceneEntryReason.LoadSave"/> (entry auto-events must not replay on load).
    /// </summary>
    public bool AllowsEntryAutoEvents => HydrationResult?.AllowsEntryAutoEvents ?? false;

    /// <summary>
    /// Always <c>false</c> for <see cref="SceneEntryReason.LoadSave"/> (landing contact triggers must not replay on load).
    /// </summary>
    public bool AllowsContactEventsOnEntry => HydrationResult?.AllowsContactEventsOnEntry ?? false;

    /// <summary>
    /// Always <c>true</c> for <see cref="SceneEntryReason.LoadSave"/> and any failed load.
    /// </summary>
    public bool SuppressesEntryAndContactReplay => HydrationResult?.SuppressesEntryAndContactReplay ?? true;

    public GrantSource LoadLockSource { get; }

    public bool RolledBackDomainState { get; }

    public SceneHydrationResult? HydrationResult { get; }

    public GameEventOrchestratorResetResult? OrchestratorResetResult { get; }

    public GameEventOrchestratorStepResult? UnlockResult { get; }

    public IReadOnlyList<InteractionRequestId> ClearedInteractionRequestIds
        => OrchestratorResetResult?.ClearedInteractionRequestIds
            ?? ReadOnlyCollection<InteractionRequestId>.Empty;

    public IReadOnlyList<GrantSource> ClearedExternalSources
        => OrchestratorResetResult?.ClearedExternalSources
            ?? ReadOnlyCollection<GrantSource>.Empty;

    public PendingExplorationInput? ClearedPendingInput
        => OrchestratorResetResult?.ClearedPendingInput;

    public bool ClearedInputBuffer
        => (UnlockResult?.ClearedInputBuffer ?? false)
            || (OrchestratorResetResult?.ClearedInputBuffer ?? false);

    public IReadOnlyList<ExplorationLoadDiagnostic> Diagnostics { get; }

    internal static ExplorationLoadResult Success(
        ExplorationSnapshot snapshot,
        GrantSource loadLockSource,
        SceneHydrationResult hydrationResult,
        GameEventOrchestratorResetResult orchestratorResetResult,
        GameEventOrchestratorStepResult unlockResult)
        => new(
            isSuccess: true,
            failureStage: ExplorationLoadStage.None,
            failureCode: ExplorationLoadFailureCode.None,
            snapshot: snapshot,
            loadedSceneId: snapshot.CurrentSceneId,
            loadedPlayerSpawn: snapshot.PlayerSpawn,
            loadLockSource: loadLockSource,
            rolledBackDomainState: false,
            hydrationResult: hydrationResult,
            orchestratorResetResult: orchestratorResetResult,
            unlockResult: unlockResult,
            diagnostics: ReadOnlyCollection<ExplorationLoadDiagnostic>.Empty);

    internal static ExplorationLoadResult Failure(
        ExplorationLoadStage failureStage,
        ExplorationLoadFailureCode failureCode,
        IReadOnlyList<ExplorationLoadDiagnostic> diagnostics,
        GrantSource loadLockSource = default,
        bool rolledBackDomainState = false,
        SceneHydrationResult? hydrationResult = null,
        GameEventOrchestratorResetResult? orchestratorResetResult = null,
        GameEventOrchestratorStepResult? unlockResult = null)
        => new(
            isSuccess: false,
            failureStage: failureStage,
            failureCode: failureCode,
            snapshot: null,
            loadedSceneId: SceneId.Invalid,
            loadedPlayerSpawn: ExplorationPlayerSpawn.Invalid,
            loadLockSource: loadLockSource,
            rolledBackDomainState: rolledBackDomainState,
            hydrationResult: hydrationResult,
            orchestratorResetResult: orchestratorResetResult,
            unlockResult: unlockResult,
            diagnostics: diagnostics);

    internal static ExplorationLoadResult SingleFailure(
        ExplorationLoadStage failureStage,
        ExplorationLoadFailureCode failureCode,
        string source,
        string detail,
        GrantSource loadLockSource = default,
        bool rolledBackDomainState = false,
        SceneHydrationResult? hydrationResult = null,
        GameEventOrchestratorResetResult? orchestratorResetResult = null,
        GameEventOrchestratorStepResult? unlockResult = null)
        => Failure(
            failureStage,
            failureCode,
            Array.AsReadOnly([new ExplorationLoadDiagnostic(failureStage, failureCode, source, detail)]),
            loadLockSource,
            rolledBackDomainState,
            hydrationResult,
            orchestratorResetResult,
            unlockResult);
}
