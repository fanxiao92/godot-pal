namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Explicit synchronous state machine governing the three-state scene hydration lifecycle
/// (<see cref="SceneHydrationState.Unloaded"/> -&gt; <see cref="SceneHydrationState.Hydrating"/> -&gt;
/// <see cref="SceneHydrationState.Ready"/> -&gt; <see cref="SceneHydrationState.Unloaded"/>),
/// enforcing Hydrate Before Ready interaction/contact gating, sparse cross-scene patch application,
/// dual unknown-placement policies, and <see cref="SceneEntryReason"/> replay suppression contracts.
/// </summary>
public sealed class SceneHydrationController
{
    private bool _isCompletingHydration;

    public SceneHydrationState State { get; private set; } = SceneHydrationState.Unloaded;

    public SceneId CurrentSceneId { get; private set; } = SceneId.Invalid;

    public SceneEntryReason? CurrentEntryReason { get; private set; }

    public bool IsReady => State == SceneHydrationState.Ready;

    public bool CanAcceptInteractions => State == SceneHydrationState.Ready;

    public bool CanAcceptContactTriggers => State == SceneHydrationState.Ready;

    public SceneHydrationResult? LastResult { get; private set; }

    public SceneHydrationTransitionResult BeginHydration(SceneId sceneId, SceneEntryReason entryReason)
    {
        if (_isCompletingHydration || State != SceneHydrationState.Unloaded)
        {
            return SceneHydrationTransitionResult.Failure(
                State,
                SceneHydrationErrorCode.InvalidLifecycleTransition,
                $"Cannot begin hydration while scene lifecycle state is '{State}'.");
        }

        if (!sceneId.IsValid)
        {
            return SceneHydrationTransitionResult.Failure(
                State,
                SceneHydrationErrorCode.InvalidSceneId,
                "SceneId must be valid to begin scene hydration.");
        }

        if (!IsValidEntryReason(entryReason))
        {
            return SceneHydrationTransitionResult.Failure(
                State,
                SceneHydrationErrorCode.InvalidEntryReason,
                $"SceneEntryReason '{entryReason}' is not supported.");
        }

        SceneHydrationState previous = State;
        State = SceneHydrationState.Hydrating;
        CurrentSceneId = sceneId;
        CurrentEntryReason = entryReason;
        return SceneHydrationTransitionResult.Success(previous, State);
    }

    public SceneHydrationResult CompleteHydration(
        SceneObjectStateStore? store,
        ISceneHydrationTarget? target,
        UnknownPlacementPolicy unknownPlacementPolicy = UnknownPlacementPolicy.FailLoud)
    {
        SceneId sceneIdForDiagnostics = CurrentSceneId.IsValid
            ? CurrentSceneId
            : (target?.SceneId ?? SceneId.Invalid);
        SceneEntryReason entryReasonForDiagnostics = CurrentEntryReason ?? default;

        if (_isCompletingHydration || State != SceneHydrationState.Hydrating)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                sceneIdForDiagnostics,
                PlacementId.Invalid,
                entryReasonForDiagnostics,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.InvalidLifecycleTransition,
                $"Cannot complete hydration while scene lifecycle state is '{State}'.");
        }

        if (store is null)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                CurrentSceneId,
                PlacementId.Invalid,
                CurrentEntryReason!.Value,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.NullStore,
                "SceneObjectStateStore cannot be null.");
        }

        if (target is null)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                CurrentSceneId,
                PlacementId.Invalid,
                CurrentEntryReason!.Value,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.NullTarget,
                "ISceneHydrationTarget cannot be null.");
        }

        if (!target.SceneId.IsValid)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                CurrentSceneId,
                PlacementId.Invalid,
                CurrentEntryReason!.Value,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.InvalidSceneId,
                "Hydration target must declare a valid SceneId.");
        }

        if (target.SceneId != CurrentSceneId)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                CurrentSceneId,
                PlacementId.Invalid,
                CurrentEntryReason!.Value,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.SceneIdMismatch,
                $"Hydration target SceneId '{target.SceneId.Value}' does not match hydrating SceneId '{CurrentSceneId.Value}'.");
        }

        if (!IsValidUnknownPlacementPolicy(unknownPlacementPolicy))
        {
            return SceneHydrationResult.SingleFailure(
                State,
                CurrentSceneId,
                PlacementId.Invalid,
                CurrentEntryReason!.Value,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.InvalidUnknownPlacementPolicy,
                $"UnknownPlacementPolicy '{unknownPlacementPolicy}' is not supported.");
        }

        return ExecuteHydrationCore(store, target, CurrentSceneId, CurrentEntryReason!.Value, unknownPlacementPolicy);
    }

    public SceneHydrationResult Hydrate(
        SceneObjectStateStore? store,
        ISceneHydrationTarget? target,
        SceneEntryReason entryReason,
        UnknownPlacementPolicy unknownPlacementPolicy = UnknownPlacementPolicy.FailLoud)
    {
        SceneId sceneId = target?.SceneId ?? SceneId.Invalid;

        if (_isCompletingHydration || State != SceneHydrationState.Unloaded)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                sceneId,
                PlacementId.Invalid,
                entryReason,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.InvalidLifecycleTransition,
                $"Cannot hydrate scene while lifecycle state is '{State}'. Unload the current scene first.");
        }

        if (store is null)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                sceneId,
                PlacementId.Invalid,
                entryReason,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.NullStore,
                "SceneObjectStateStore cannot be null.");
        }

        if (target is null)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                SceneId.Invalid,
                PlacementId.Invalid,
                entryReason,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.NullTarget,
                "ISceneHydrationTarget cannot be null.");
        }

        if (!target.SceneId.IsValid)
        {
            return SceneHydrationResult.SingleFailure(
                State,
                SceneId.Invalid,
                PlacementId.Invalid,
                entryReason,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.InvalidSceneId,
                "Hydration target must declare a valid SceneId.");
        }

        if (!IsValidEntryReason(entryReason))
        {
            return SceneHydrationResult.SingleFailure(
                State,
                target.SceneId,
                PlacementId.Invalid,
                entryReason,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.InvalidEntryReason,
                $"SceneEntryReason '{entryReason}' is not supported.");
        }

        if (!IsValidUnknownPlacementPolicy(unknownPlacementPolicy))
        {
            return SceneHydrationResult.SingleFailure(
                State,
                target.SceneId,
                PlacementId.Invalid,
                entryReason,
                unknownPlacementPolicy,
                SceneHydrationErrorCode.InvalidUnknownPlacementPolicy,
                $"UnknownPlacementPolicy '{unknownPlacementPolicy}' is not supported.");
        }

        State = SceneHydrationState.Hydrating;
        CurrentSceneId = target.SceneId;
        CurrentEntryReason = entryReason;

        return ExecuteHydrationCore(store, target, target.SceneId, entryReason, unknownPlacementPolicy);
    }

    public SceneHydrationTransitionResult Unload()
    {
        if (_isCompletingHydration || State == SceneHydrationState.Unloaded)
        {
            return SceneHydrationTransitionResult.Failure(
                State,
                SceneHydrationErrorCode.InvalidLifecycleTransition,
                $"Cannot unload scene while lifecycle state is '{State}'.");
        }

        SceneHydrationState previous = State;
        ResetToUnloaded();
        return SceneHydrationTransitionResult.Success(previous, State);
    }

    private SceneHydrationResult ExecuteHydrationCore(
        SceneObjectStateStore store,
        ISceneHydrationTarget target,
        SceneId sceneId,
        SceneEntryReason entryReason,
        UnknownPlacementPolicy unknownPlacementPolicy)
    {
        _isCompletingHydration = true;
        bool reachedTerminalState = false;
        try
        {
            IReadOnlyList<SceneObjectStatePatch> patches = store.ExportSceneDirtyObjects(sceneId);
            List<SceneHydrationDiagnostic>? diagnostics = null;
            List<SceneObjectStatePatch>? validPatches = null;

            for (int i = 0; i < patches.Count; i++)
            {
                SceneObjectStatePatch patch = patches[i];
                PlacementId placementId = patch.PlacementId.PlacementId;
                if (target.ContainsPlacement(placementId))
                {
                    validPatches ??= new List<SceneObjectStatePatch>(patches.Count);
                    validPatches.Add(patch);
                    continue;
                }

                diagnostics ??= new List<SceneHydrationDiagnostic>();
                SceneHydrationDiagnosticSeverity severity = unknownPlacementPolicy == UnknownPlacementPolicy.FailLoud
                    ? SceneHydrationDiagnosticSeverity.Error
                    : SceneHydrationDiagnosticSeverity.Warning;
                string detail = unknownPlacementPolicy == UnknownPlacementPolicy.FailLoud
                    ? $"Dirty patch references unknown PlacementId '{placementId.Value}' in scene '{sceneId.Value}'; hydration blocked under FailLoud policy."
                    : $"Dirty patch references unknown PlacementId '{placementId.Value}' in scene '{sceneId.Value}'; skipped under SkipWithDiagnostic policy.";
                diagnostics.Add(new SceneHydrationDiagnostic(
                    SceneHydrationErrorCode.UnknownPlacementId,
                    severity,
                    sceneId,
                    placementId,
                    detail));
            }

            if (diagnostics is not null && unknownPlacementPolicy == UnknownPlacementPolicy.FailLoud)
            {
                ResetToUnloaded();
                reachedTerminalState = true;
                SceneHydrationResult blocked = SceneHydrationResult.Failure(
                    SceneHydrationState.Unloaded,
                    sceneId,
                    entryReason,
                    unknownPlacementPolicy,
                    SceneHydrationErrorCode.UnknownPlacementId,
                    PersistenceCollectionHelper.FreezeList(diagnostics));
                LastResult = blocked;
                return blocked;
            }

            int skippedCount = diagnostics?.Count ?? 0;
            int appliedCount = 0;

            if (validPatches is not null)
            {
                for (int i = 0; i < validPatches.Count; i++)
                {
                    SceneObjectStatePatch patch = validPatches[i];
                    if (!target.TryApplyPatch(patch, out string? failureDetail))
                    {
                        diagnostics ??= new List<SceneHydrationDiagnostic>();
                        string detail = string.IsNullOrWhiteSpace(failureDetail)
                            ? $"Failed to apply sparse state patch for placement '{patch.PlacementId.PlacementId.Value}' in scene '{sceneId.Value}'."
                            : failureDetail;
                        diagnostics.Add(new SceneHydrationDiagnostic(
                            SceneHydrationErrorCode.PatchApplicationFailed,
                            SceneHydrationDiagnosticSeverity.Error,
                            sceneId,
                            patch.PlacementId.PlacementId,
                            detail));

                        ResetToUnloaded();
                        reachedTerminalState = true;
                        SceneHydrationResult applyFailure = SceneHydrationResult.Failure(
                            SceneHydrationState.Unloaded,
                            sceneId,
                            entryReason,
                            unknownPlacementPolicy,
                            SceneHydrationErrorCode.PatchApplicationFailed,
                            PersistenceCollectionHelper.FreezeList(diagnostics),
                            appliedPatchCount: appliedCount,
                            skippedPlacementCount: skippedCount);
                        LastResult = applyFailure;
                        return applyFailure;
                    }

                    appliedCount++;
                }
            }

            State = SceneHydrationState.Ready;
            reachedTerminalState = true;
            SceneHydrationResult success = SceneHydrationResult.Success(
                sceneId,
                entryReason,
                unknownPlacementPolicy,
                appliedCount,
                skippedCount,
                diagnostics is null
                    ? SceneHydrationResult.EmptyDiagnostics
                    : PersistenceCollectionHelper.FreezeList(diagnostics));
            LastResult = success;
            return success;
        }
        finally
        {
            if (!reachedTerminalState)
            {
                ResetToUnloaded();
            }

            _isCompletingHydration = false;
        }
    }

    private void ResetToUnloaded()
    {
        State = SceneHydrationState.Unloaded;
        CurrentSceneId = SceneId.Invalid;
        CurrentEntryReason = null;
    }

    private static bool IsValidEntryReason(SceneEntryReason entryReason)
        => entryReason is SceneEntryReason.NormalTransition or SceneEntryReason.LoadSave;

    private static bool IsValidUnknownPlacementPolicy(UnknownPlacementPolicy policy)
        => policy is UnknownPlacementPolicy.FailLoud or UnknownPlacementPolicy.SkipWithDiagnostic;
}