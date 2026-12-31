using System.Collections.ObjectModel;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Explicit three-state scene hydration lifecycle enforcing Hydrate Before Ready.
/// </summary>
public enum SceneHydrationState
{
    Unloaded = 0,
    Hydrating = 1,
    Ready = 2,
}

/// <summary>
/// Explicit semantic reason for entering a scene.
/// Value <c>0</c> is reserved as invalid to enforce fail-closed validation.
/// </summary>
public enum SceneEntryReason
{
    /// <summary>
    /// Normal gameplay scene transition where entry auto-events and landing contact triggers are allowed.
    /// </summary>
    NormalTransition = 1,

    /// <summary>
    /// Save-load scene restoration where entry auto-events and landing contact triggers must be suppressed.
    /// </summary>
    LoadSave = 2,
}

/// <summary>
/// Policy governing how scene hydration handles dirty patches targeting a <see cref="PlacementId"/>
/// that does not exist in the target scene host.
/// Value <c>0</c> is reserved as invalid to enforce fail-closed validation.
/// </summary>
public enum UnknownPlacementPolicy
{
    /// <summary>
    /// Default policy: fail loudly, block the scene from entering <see cref="SceneHydrationState.Ready"/>,
    /// and emit structured error diagnostics.
    /// </summary>
    FailLoud = 1,

    /// <summary>
    /// Compatibility policy: skip orphaned dirty patches, emit structured warning diagnostics,
    /// and allow valid placements to finish hydrating into <see cref="SceneHydrationState.Ready"/>.
    /// </summary>
    SkipWithDiagnostic = 2,
}

/// <summary>
/// Severity level for structured scene hydration diagnostics.
/// </summary>
public enum SceneHydrationDiagnosticSeverity
{
    Warning = 1,
    Error = 2,
}

/// <summary>
/// Structured error and diagnostic codes produced by scene hydration lifecycle transitions and patch hydration.
/// </summary>
public enum SceneHydrationErrorCode
{
    None = 0,
    InvalidSceneId = 1,
    InvalidEntryReason = 2,
    InvalidUnknownPlacementPolicy = 3,
    NullStore = 4,
    NullTarget = 5,
    SceneIdMismatch = 6,
    InvalidLifecycleTransition = 7,
    UnknownPlacementId = 8,
    PatchApplicationFailed = 9,
}

/// <summary>
/// Structured diagnostic entry carrying exact <see cref="SceneId"/>, <see cref="PlacementId"/>,
/// error code, severity, and detail for scene hydration failures or skipped orphan records.
/// </summary>
public sealed record SceneHydrationDiagnostic(
    SceneHydrationErrorCode Code,
    SceneHydrationDiagnosticSeverity Severity,
    SceneId SceneId,
    PlacementId PlacementId,
    string Detail);

/// <summary>
/// Result of a single explicit lifecycle transition (<c>BeginHydration</c> or <c>Unload</c>).
/// </summary>
public readonly record struct SceneHydrationTransitionResult
{
    private SceneHydrationTransitionResult(
        bool isSuccess,
        SceneHydrationState previousState,
        SceneHydrationState currentState,
        SceneHydrationErrorCode errorCode,
        string? detail)
    {
        IsSuccess = isSuccess;
        PreviousState = previousState;
        CurrentState = currentState;
        ErrorCode = errorCode;
        Detail = detail;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public SceneHydrationState PreviousState { get; }

    public SceneHydrationState CurrentState { get; }

    public SceneHydrationErrorCode ErrorCode { get; }

    public string? Detail { get; }

    public static SceneHydrationTransitionResult Success(
        SceneHydrationState previousState,
        SceneHydrationState currentState)
        => new(true, previousState, currentState, SceneHydrationErrorCode.None, null);

    public static SceneHydrationTransitionResult Failure(
        SceneHydrationState currentState,
        SceneHydrationErrorCode errorCode,
        string detail)
    {
        if (errorCode == SceneHydrationErrorCode.None)
        {
            throw new ArgumentException("Failure error code cannot be None.", nameof(errorCode));
        }

        return new SceneHydrationTransitionResult(false, currentState, currentState, errorCode, detail);
    }
}

/// <summary>
/// Immutable result of executing scene hydration, carrying lifecycle outcome, entry reason replay
/// gating decisions, counts, and frozen structured diagnostics.
/// </summary>
public sealed class SceneHydrationResult
{
    private SceneHydrationResult(
        bool isSuccess,
        SceneHydrationState resultingState,
        SceneId sceneId,
        SceneEntryReason entryReason,
        UnknownPlacementPolicy unknownPlacementPolicy,
        int appliedPatchCount,
        int skippedPlacementCount,
        SceneHydrationErrorCode failureCode,
        IReadOnlyList<SceneHydrationDiagnostic> diagnostics)
    {
        IsSuccess = isSuccess;
        ResultingState = resultingState;
        SceneId = sceneId;
        EntryReason = entryReason;
        UnknownPlacementPolicy = unknownPlacementPolicy;
        AppliedPatchCount = appliedPatchCount;
        SkippedPlacementCount = skippedPlacementCount;
        FailureCode = failureCode;
        Diagnostics = diagnostics;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public SceneHydrationState ResultingState { get; }

    public SceneId SceneId { get; }

    public SceneEntryReason EntryReason { get; }

    public UnknownPlacementPolicy UnknownPlacementPolicy { get; }

    /// <summary>
    /// Deterministic decision indicating whether entry auto-events are allowed after hydration.
    /// True only when hydration succeeded with <see cref="SceneEntryReason.NormalTransition"/>.
    /// </summary>
    public bool AllowsEntryAutoEvents
        => IsSuccess && EntryReason == SceneEntryReason.NormalTransition;

    /// <summary>
    /// Deterministic decision indicating whether landing contact triggers are allowed after hydration.
    /// True only when hydration succeeded with <see cref="SceneEntryReason.NormalTransition"/>.
    /// </summary>
    public bool AllowsContactEventsOnEntry
        => IsSuccess && EntryReason == SceneEntryReason.NormalTransition;

    /// <summary>
    /// Deterministic decision indicating whether entry auto-events and landing contact triggers
    /// must be suppressed (true for <see cref="SceneEntryReason.LoadSave"/> or any failed hydration).
    /// </summary>
    public bool SuppressesEntryAndContactReplay
        => !IsSuccess || EntryReason == SceneEntryReason.LoadSave;

    public int AppliedPatchCount { get; }

    public int SkippedPlacementCount { get; }

    public SceneHydrationErrorCode FailureCode { get; }

    public IReadOnlyList<SceneHydrationDiagnostic> Diagnostics { get; }

    internal static SceneHydrationResult Success(
        SceneId sceneId,
        SceneEntryReason entryReason,
        UnknownPlacementPolicy unknownPlacementPolicy,
        int appliedPatchCount,
        int skippedPlacementCount,
        IReadOnlyList<SceneHydrationDiagnostic> diagnostics)
        => new(
            isSuccess: true,
            resultingState: SceneHydrationState.Ready,
            sceneId: sceneId,
            entryReason: entryReason,
            unknownPlacementPolicy: unknownPlacementPolicy,
            appliedPatchCount: appliedPatchCount,
            skippedPlacementCount: skippedPlacementCount,
            failureCode: SceneHydrationErrorCode.None,
            diagnostics: diagnostics);

    internal static SceneHydrationResult Failure(
        SceneHydrationState resultingState,
        SceneId sceneId,
        SceneEntryReason entryReason,
        UnknownPlacementPolicy unknownPlacementPolicy,
        SceneHydrationErrorCode failureCode,
        IReadOnlyList<SceneHydrationDiagnostic> diagnostics,
        int appliedPatchCount = 0,
        int skippedPlacementCount = 0)
        => new(
            isSuccess: false,
            resultingState: resultingState,
            sceneId: sceneId,
            entryReason: entryReason,
            unknownPlacementPolicy: unknownPlacementPolicy,
            appliedPatchCount: appliedPatchCount,
            skippedPlacementCount: skippedPlacementCount,
            failureCode: failureCode,
            diagnostics: diagnostics);

    internal static SceneHydrationResult SingleFailure(
        SceneHydrationState resultingState,
        SceneId sceneId,
        PlacementId placementId,
        SceneEntryReason entryReason,
        UnknownPlacementPolicy unknownPlacementPolicy,
        SceneHydrationErrorCode failureCode,
        string detail,
        int appliedPatchCount = 0,
        int skippedPlacementCount = 0)
        => Failure(
            resultingState,
            sceneId,
            entryReason,
            unknownPlacementPolicy,
            failureCode,
            Array.AsReadOnly([
                new SceneHydrationDiagnostic(
                    failureCode,
                    SceneHydrationDiagnosticSeverity.Error,
                    sceneId,
                    placementId,
                    detail),
            ]),
            appliedPatchCount,
            skippedPlacementCount);

    internal static IReadOnlyList<SceneHydrationDiagnostic> EmptyDiagnostics
        => ReadOnlyCollection<SceneHydrationDiagnostic>.Empty;
}

/// <summary>
/// Pure-.NET abstraction representing the placed object instances hosted by a target scene
/// during Hydrate Before Ready state application.
/// </summary>
public interface ISceneHydrationTarget
{
    SceneId SceneId { get; }

    bool ContainsPlacement(PlacementId placementId);

    bool TryApplyPatch(SceneObjectStatePatch patch, out string? failureDetail);
}