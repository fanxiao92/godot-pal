using Pal.Rpg.Exploration.Persistence;
using Xunit;

namespace Pal.Rpg.Tests.Exploration.Persistence;

public sealed class SceneHydrationProtocolTests
{
    [Fact]
    public void Lifecycle_TransitionsUnloadedHydratingReadyUnloaded_AndGatesInteractionsUntilReady()
    {
        var sceneId = new SceneId("scene.suzhou_inn");
        var doorId = new PlacementId("door_main");
        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, doorId), SceneObjectStandardFields.IsUnlocked, true).IsSuccess);

        var controller = new SceneHydrationController();

        // Unloaded: interactions and contact triggers are strictly gated off.
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);
        Assert.Equal(SceneId.Invalid, controller.CurrentSceneId);
        Assert.Null(controller.CurrentEntryReason);
        Assert.False(controller.IsReady);
        Assert.False(controller.CanAcceptInteractions);
        Assert.False(controller.CanAcceptContactTriggers);

        // Unloaded -> Hydrating
        SceneHydrationTransitionResult beginResult = controller.BeginHydration(sceneId, SceneEntryReason.NormalTransition);
        Assert.True(beginResult.IsSuccess);
        Assert.Equal(SceneHydrationState.Unloaded, beginResult.PreviousState);
        Assert.Equal(SceneHydrationState.Hydrating, beginResult.CurrentState);
        Assert.Equal(SceneHydrationErrorCode.None, beginResult.ErrorCode);

        Assert.Equal(SceneHydrationState.Hydrating, controller.State);
        Assert.Equal(sceneId, controller.CurrentSceneId);
        Assert.Equal(SceneEntryReason.NormalTransition, controller.CurrentEntryReason);
        Assert.False(controller.IsReady);
        Assert.False(controller.CanAcceptInteractions);
        Assert.False(controller.CanAcceptContactTriggers);

        // Observe gating during patch application callback (still Hydrating, gates still false).
        SceneHydrationState observedStateDuringPatch = default;
        bool observedCanInteractDuringPatch = true;
        bool observedCanContactDuringPatch = true;
        var target = new FakeSceneHydrationTarget(sceneId, [doorId])
        {
            OnBeforeApplyPatch = _ =>
            {
                observedStateDuringPatch = controller.State;
                observedCanInteractDuringPatch = controller.CanAcceptInteractions;
                observedCanContactDuringPatch = controller.CanAcceptContactTriggers;
            },
        };

        // Hydrating -> Ready
        SceneHydrationResult completeResult = controller.CompleteHydration(store, target);
        Assert.True(completeResult.IsSuccess);
        Assert.Equal(SceneHydrationState.Ready, completeResult.ResultingState);
        Assert.Equal(SceneHydrationState.Hydrating, observedStateDuringPatch);
        Assert.False(observedCanInteractDuringPatch);
        Assert.False(observedCanContactDuringPatch);

        Assert.Equal(SceneHydrationState.Ready, controller.State);
        Assert.Equal(sceneId, controller.CurrentSceneId);
        Assert.Equal(SceneEntryReason.NormalTransition, controller.CurrentEntryReason);
        Assert.True(controller.IsReady);
        Assert.True(controller.CanAcceptInteractions);
        Assert.True(controller.CanAcceptContactTriggers);
        Assert.Same(completeResult, controller.LastResult);

        // Ready -> Unloaded
        SceneHydrationTransitionResult unloadResult = controller.Unload();
        Assert.True(unloadResult.IsSuccess);
        Assert.Equal(SceneHydrationState.Ready, unloadResult.PreviousState);
        Assert.Equal(SceneHydrationState.Unloaded, unloadResult.CurrentState);

        Assert.Equal(SceneHydrationState.Unloaded, controller.State);
        Assert.Equal(SceneId.Invalid, controller.CurrentSceneId);
        Assert.Null(controller.CurrentEntryReason);
        Assert.False(controller.IsReady);
        Assert.False(controller.CanAcceptInteractions);
        Assert.False(controller.CanAcceptContactTriggers);
    }

    [Fact]
    public void Lifecycle_RejectsIllegalTransitions_FailClosedWithoutCorruptingState()
    {
        var sceneA = new SceneId("scene.village_a");
        var sceneB = new SceneId("scene.dungeon_b");
        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        var targetA = new FakeSceneHydrationTarget(sceneA, [new PlacementId("chest_01")]);
        var targetB = new FakeSceneHydrationTarget(sceneB, [new PlacementId("door_01")]);

        var controller = new SceneHydrationController();

        // Unloaded -> Unloaded (illegal)
        SceneHydrationTransitionResult doubleUnload = controller.Unload();
        Assert.True(doubleUnload.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, doubleUnload.ErrorCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);

        // Unloaded -> Ready directly via CompleteHydration (illegal)
        SceneHydrationResult skipHydrating = controller.CompleteHydration(store, targetA);
        Assert.True(skipHydrating.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, skipHydrating.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);
        Assert.False(controller.CanAcceptInteractions);

        // Unloaded -> Hydrating with invalid SceneId or invalid SceneEntryReason (fail-closed)
        SceneHydrationTransitionResult badScene = controller.BeginHydration(SceneId.Invalid, SceneEntryReason.NormalTransition);
        Assert.True(badScene.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidSceneId, badScene.ErrorCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);

        SceneHydrationTransitionResult badReason = controller.BeginHydration(sceneA, (SceneEntryReason)0);
        Assert.True(badReason.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidEntryReason, badReason.ErrorCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);

        // Valid Unloaded -> Hydrating
        Assert.True(controller.BeginHydration(sceneA, SceneEntryReason.NormalTransition).IsSuccess);

        // Hydrating -> Hydrating (illegal re-entry)
        SceneHydrationTransitionResult nestedBegin = controller.BeginHydration(sceneB, SceneEntryReason.LoadSave);
        Assert.True(nestedBegin.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, nestedBegin.ErrorCode);
        Assert.Equal(SceneHydrationState.Hydrating, controller.State);
        Assert.Equal(sceneA, controller.CurrentSceneId);

        // Hydrating -> Hydrate one-shot (illegal re-entry)
        SceneHydrationResult nestedHydrate = controller.Hydrate(store, targetB, SceneEntryReason.NormalTransition);
        Assert.True(nestedHydrate.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, nestedHydrate.FailureCode);
        Assert.Equal(SceneHydrationState.Hydrating, controller.State);
        Assert.Equal(sceneA, controller.CurrentSceneId);

        // Hydrating -> CompleteHydration with mismatched SceneId target (fail-closed, remains Hydrating)
        SceneHydrationResult mismatchedTarget = controller.CompleteHydration(store, targetB);
        Assert.True(mismatchedTarget.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.SceneIdMismatch, mismatchedTarget.FailureCode);
        Assert.Equal(SceneHydrationState.Hydrating, controller.State);
        Assert.False(controller.IsReady);

        // Complete validly -> Ready
        SceneHydrationResult readyResult = controller.CompleteHydration(store, targetA);
        Assert.True(readyResult.IsSuccess);
        Assert.Equal(SceneHydrationState.Ready, controller.State);

        // Ready -> Hydrating without Unload (illegal, preserves Ready state and LastResult)
        SceneHydrationTransitionResult rebeginWhileReady = controller.BeginHydration(sceneB, SceneEntryReason.NormalTransition);
        Assert.True(rebeginWhileReady.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, rebeginWhileReady.ErrorCode);
        Assert.Equal(SceneHydrationState.Ready, controller.State);
        Assert.Equal(sceneA, controller.CurrentSceneId);
        Assert.Same(readyResult, controller.LastResult);

        // Ready -> Hydrate without Unload (illegal, preserves Ready state and LastResult)
        SceneHydrationResult hydrateWhileReady = controller.Hydrate(store, targetB, SceneEntryReason.LoadSave);
        Assert.True(hydrateWhileReady.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, hydrateWhileReady.FailureCode);
        Assert.Equal(SceneHydrationState.Ready, controller.State);
        Assert.Equal(sceneA, controller.CurrentSceneId);
        Assert.Same(readyResult, controller.LastResult);

        // Ready -> CompleteHydration again (illegal)
        SceneHydrationResult completeWhileReady = controller.CompleteHydration(store, targetA);
        Assert.True(completeWhileReady.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, completeWhileReady.FailureCode);
        Assert.Equal(SceneHydrationState.Ready, controller.State);

        // Hydrating -> Unloaded (aborting an in-flight hydration is allowed and closes gates)
        Assert.True(controller.Unload().IsSuccess);
        Assert.True(controller.BeginHydration(sceneB, SceneEntryReason.LoadSave).IsSuccess);
        SceneHydrationTransitionResult abortResult = controller.Unload();
        Assert.True(abortResult.IsSuccess);
        Assert.Equal(SceneHydrationState.Hydrating, abortResult.PreviousState);
        Assert.Equal(SceneHydrationState.Unloaded, abortResult.CurrentState);
        Assert.False(controller.CanAcceptInteractions);
        Assert.False(controller.CanAcceptContactTriggers);
    }

    [Fact]
    public void Lifecycle_BlocksReentrancyFromTargetPatchCallback()
    {
        var sceneId = new SceneId("scene.reentrant_test");
        var doorId = new PlacementId("door_01");
        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, doorId), SceneObjectStandardFields.IsOpened, true).IsSuccess);

        var controller = new SceneHydrationController();
        SceneHydrationTransitionResult? reentrantUnload = null;
        SceneHydrationResult? reentrantComplete = null;
        SceneHydrationTransitionResult? reentrantBegin = null;

        var target = new FakeSceneHydrationTarget(sceneId, [doorId])
        {
            OnBeforeApplyPatch = _ =>
            {
                reentrantUnload = controller.Unload();
                reentrantComplete = controller.CompleteHydration(store, new FakeSceneHydrationTarget(sceneId, [doorId]));
                reentrantBegin = controller.BeginHydration(sceneId, SceneEntryReason.NormalTransition);
            },
        };

        SceneHydrationResult result = controller.Hydrate(store, target, SceneEntryReason.NormalTransition);
        Assert.True(result.IsSuccess);
        Assert.Equal(SceneHydrationState.Ready, controller.State);

        Assert.NotNull(reentrantUnload);
        Assert.True(reentrantUnload.Value.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, reentrantUnload.Value.ErrorCode);

        Assert.NotNull(reentrantComplete);
        Assert.True(reentrantComplete.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, reentrantComplete.FailureCode);

        Assert.NotNull(reentrantBegin);
        Assert.True(reentrantBegin.Value.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidLifecycleTransition, reentrantBegin.Value.ErrorCode);
    }

    [Fact]
    public void CrossSceneWrite_HydratesOnFirstEntryAndRevisit_PreservingUntouchedInitialFields()
    {
        var leverAngleField = new SceneObjectFieldKey("LeverAngle");
        var lockTierField = new SceneObjectFieldKey("LockTier");
        SceneObjectFieldSchema schema = SceneObjectFieldSchema.Create(
        [
            SceneObjectFieldDefinition.Int32(leverAngleField, minValue: 0, maxValue: 360),
            SceneObjectFieldDefinition.Int32(lockTierField, minValue: 1, maxValue: 5),
        ]);

        var store = new SceneObjectStateStore(schema);
        var sceneA = new SceneId("scene.courtyard_a");
        var sceneB = new SceneId("scene.crypt_b");

        var doorIron = new PlacementId("door_iron");
        var chest01 = new PlacementId("chest_01");
        var chest02 = new PlacementId("chest_02");
        var pillarMechanism = new PlacementId("mechanism_pillar");

        // While player is still in scene A (scene B is unloaded), mutate scene B objects sparsely
        // plus one unrelated dirty object in scene A.
        Assert.True(store.SetBool(new ScenePlacementId(sceneA, new PlacementId("switch_a")), SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(store.SetBool(new ScenePlacementId(sceneB, doorIron), SceneObjectStandardFields.IsUnlocked, true).IsSuccess);
        Assert.True(store.SetBool(new ScenePlacementId(sceneB, chest01), SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(store.SetInt32(new ScenePlacementId(sceneB, pillarMechanism), SceneObjectStandardFields.StatePhase, 2).IsSuccess);
        Assert.True(store.SetInt32(new ScenePlacementId(sceneB, pillarMechanism), leverAngleField, 90).IsSuccess);

        var controller = new SceneHydrationController();

        // First entry into scene B with initial scene defaults.
        FakeSceneHydrationTarget firstVisitTarget = CreateCryptSceneTarget(sceneB, doorIron, chest01, chest02, pillarMechanism, leverAngleField, lockTierField);
        SceneHydrationResult firstVisit = controller.Hydrate(store, firstVisitTarget, SceneEntryReason.NormalTransition);

        Assert.True(firstVisit.IsSuccess);
        Assert.Equal(SceneHydrationState.Ready, firstVisit.ResultingState);
        Assert.Equal(sceneB, firstVisit.SceneId);
        Assert.Equal(3, firstVisit.AppliedPatchCount);
        Assert.Equal(0, firstVisit.SkippedPlacementCount);
        Assert.Empty(firstVisit.Diagnostics);
        Assert.True(controller.CanAcceptInteractions);
        Assert.True(controller.CanAcceptContactTriggers);

        // Deterministic application order by PlacementId (Ordinal).
        Assert.Equal(
            [chest01, doorIron, pillarMechanism],
            firstVisitTarget.AppliedPatches.Select(p => p.PlacementId.PlacementId).ToArray());

        // Patched fields updated; untouched initial fields preserved verbatim.
        Assert.Equal(PersistenceValue.FromBool(true), firstVisitTarget.GetField(doorIron, SceneObjectStandardFields.IsUnlocked));
        Assert.Equal(PersistenceValue.FromBool(false), firstVisitTarget.GetField(doorIron, SceneObjectStandardFields.IsOpened));
        Assert.Equal(PersistenceValue.FromInt32(3), firstVisitTarget.GetField(doorIron, lockTierField));

        Assert.Equal(PersistenceValue.FromBool(true), firstVisitTarget.GetField(chest01, SceneObjectStandardFields.IsOpened));
        Assert.Equal(PersistenceValue.FromBool(false), firstVisitTarget.GetField(chest01, SceneObjectStandardFields.IsRemoved));

        // Same-asset sibling chest_02 untouched.
        Assert.Equal(PersistenceValue.FromBool(false), firstVisitTarget.GetField(chest02, SceneObjectStandardFields.IsOpened));

        // Multi-stage mechanism received both standard and extension fields; untouched IsUnlocked preserved.
        Assert.Equal(PersistenceValue.FromInt32(2), firstVisitTarget.GetField(pillarMechanism, SceneObjectStandardFields.StatePhase));
        Assert.Equal(PersistenceValue.FromInt32(90), firstVisitTarget.GetField(pillarMechanism, leverAngleField));
        Assert.Equal(PersistenceValue.FromBool(false), firstVisitTarget.GetField(pillarMechanism, SceneObjectStandardFields.IsUnlocked));

        // Unload scene B, apply further cross-scene mutations while unloaded, then revisit fresh host instance.
        Assert.True(controller.Unload().IsSuccess);
        Assert.True(store.SetBool(new ScenePlacementId(sceneB, doorIron), SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(store.SetInt32(new ScenePlacementId(sceneB, pillarMechanism), SceneObjectStandardFields.StatePhase, 3).IsSuccess);

        FakeSceneHydrationTarget revisitTarget = CreateCryptSceneTarget(sceneB, doorIron, chest01, chest02, pillarMechanism, leverAngleField, lockTierField);
        SceneHydrationResult revisit = controller.Hydrate(store, revisitTarget, SceneEntryReason.NormalTransition);

        Assert.True(revisit.IsSuccess);
        Assert.Equal(3, revisit.AppliedPatchCount);
        Assert.Equal(PersistenceValue.FromBool(true), revisitTarget.GetField(doorIron, SceneObjectStandardFields.IsUnlocked));
        Assert.Equal(PersistenceValue.FromBool(true), revisitTarget.GetField(doorIron, SceneObjectStandardFields.IsOpened));
        Assert.Equal(PersistenceValue.FromInt32(3), revisitTarget.GetField(doorIron, lockTierField));
        Assert.Equal(PersistenceValue.FromBool(true), revisitTarget.GetField(chest01, SceneObjectStandardFields.IsOpened));
        Assert.Equal(PersistenceValue.FromBool(false), revisitTarget.GetField(chest02, SceneObjectStandardFields.IsOpened));
        Assert.Equal(PersistenceValue.FromInt32(3), revisitTarget.GetField(pillarMechanism, SceneObjectStandardFields.StatePhase));
        Assert.Equal(PersistenceValue.FromInt32(90), revisitTarget.GetField(pillarMechanism, leverAngleField));
    }

    [Fact]
    public void Hydrate_CleanSceneWithNoDirtyObjects_ReachesReadyWithZeroAppliedPatches()
    {
        var cleanScene = new SceneId("scene.virgin_forest");
        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        var target = new FakeSceneHydrationTarget(cleanScene, [new PlacementId("chest_01")]);
        var controller = new SceneHydrationController();

        SceneHydrationResult result = controller.Hydrate(store, target, SceneEntryReason.NormalTransition);

        Assert.True(result.IsSuccess);
        Assert.Equal(SceneHydrationState.Ready, result.ResultingState);
        Assert.Equal(0, result.AppliedPatchCount);
        Assert.Equal(0, result.SkippedPlacementCount);
        Assert.Empty(result.Diagnostics);
        Assert.Empty(target.AppliedPatches);
        Assert.True(controller.IsReady);
        Assert.True(controller.CanAcceptInteractions);
        Assert.True(controller.CanAcceptContactTriggers);
    }

    [Fact]
    public void UnknownPlacementId_DefaultFailLoud_BlocksReadyWithStructuredDiagnosticsAndZeroPartialMutation()
    {
        var sceneId = new SceneId("scene.sword_tomb");
        var validDoor = new PlacementId("door_01");
        var ghostZ = new PlacementId("ghost_z");
        var ghostA = new PlacementId("ghost_a");

        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, validDoor), SceneObjectStandardFields.IsUnlocked, true).IsSuccess);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, ghostZ), SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(store.SetInt32(new ScenePlacementId(sceneId, ghostA), SceneObjectStandardFields.StatePhase, 4).IsSuccess);

        var target = new FakeSceneHydrationTarget(sceneId, [validDoor]);
        target.SetInitialField(validDoor, SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(false));

        var controller = new SceneHydrationController();

        // Default policy must be FailLoud.
        SceneHydrationResult result = controller.Hydrate(store, target, SceneEntryReason.NormalTransition);

        Assert.True(result.IsFailure);
        Assert.Equal(UnknownPlacementPolicy.FailLoud, result.UnknownPlacementPolicy);
        Assert.Equal(SceneHydrationErrorCode.UnknownPlacementId, result.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, result.ResultingState);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);
        Assert.False(controller.IsReady);
        Assert.False(controller.CanAcceptInteractions);
        Assert.False(controller.CanAcceptContactTriggers);
        Assert.False(result.AllowsEntryAutoEvents);
        Assert.False(result.AllowsContactEventsOnEntry);
        Assert.True(result.SuppressesEntryAndContactReplay);

        // Zero partial mutation on valid placements when blocked under FailLoud.
        Assert.Equal(0, result.AppliedPatchCount);
        Assert.Empty(target.AppliedPatches);
        Assert.Equal(PersistenceValue.FromBool(false), target.GetField(validDoor, SceneObjectStandardFields.IsUnlocked));

        // Deterministic structured diagnostics carrying exact SceneId, PlacementId, and error code.
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.Equal(ghostA, result.Diagnostics[0].PlacementId);
        Assert.Equal(ghostZ, result.Diagnostics[1].PlacementId);
        Assert.All(result.Diagnostics, d =>
        {
            Assert.Equal(SceneHydrationErrorCode.UnknownPlacementId, d.Code);
            Assert.Equal(SceneHydrationDiagnosticSeverity.Error, d.Severity);
            Assert.Equal(sceneId, d.SceneId);
            Assert.False(string.IsNullOrWhiteSpace(d.Detail));
        });

        // Diagnostics collection must be frozen read-only.
        IList<SceneHydrationDiagnostic> asMutableList = Assert.IsAssignableFrom<IList<SceneHydrationDiagnostic>>(result.Diagnostics);
        Assert.Throws<NotSupportedException>(() => asMutableList.Clear());
    }

    [Fact]
    public void UnknownPlacementId_SkipWithDiagnostic_SkipsOrphansEmitsWarningsAndHydratesValidObjectsToReady()
    {
        var sceneId = new SceneId("scene.sword_tomb");
        var validDoor = new PlacementId("door_01");
        var validChest = new PlacementId("chest_02");
        var ghostZ = new PlacementId("ghost_z");
        var ghostA = new PlacementId("ghost_a");

        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, validDoor), SceneObjectStandardFields.IsUnlocked, true).IsSuccess);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, validChest), SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, ghostZ), SceneObjectStandardFields.IsRemoved, true).IsSuccess);
        Assert.True(store.SetInt32(new ScenePlacementId(sceneId, ghostA), SceneObjectStandardFields.StatePhase, 1).IsSuccess);

        var target = new FakeSceneHydrationTarget(sceneId, [validDoor, validChest]);
        target.SetInitialField(validDoor, SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(false));
        target.SetInitialField(validChest, SceneObjectStandardFields.IsOpened, PersistenceValue.FromBool(false));

        var controller = new SceneHydrationController();

        SceneHydrationResult result = controller.Hydrate(
            store,
            target,
            SceneEntryReason.NormalTransition,
            UnknownPlacementPolicy.SkipWithDiagnostic);

        Assert.True(result.IsSuccess);
        Assert.Equal(UnknownPlacementPolicy.SkipWithDiagnostic, result.UnknownPlacementPolicy);
        Assert.Equal(SceneHydrationErrorCode.None, result.FailureCode);
        Assert.Equal(SceneHydrationState.Ready, result.ResultingState);
        Assert.Equal(SceneHydrationState.Ready, controller.State);
        Assert.True(controller.IsReady);
        Assert.True(controller.CanAcceptInteractions);
        Assert.True(controller.CanAcceptContactTriggers);

        Assert.Equal(2, result.AppliedPatchCount);
        Assert.Equal(2, result.SkippedPlacementCount);
        Assert.Equal(PersistenceValue.FromBool(true), target.GetField(validDoor, SceneObjectStandardFields.IsUnlocked));
        Assert.Equal(PersistenceValue.FromBool(true), target.GetField(validChest, SceneObjectStandardFields.IsOpened));

        Assert.Equal(2, result.Diagnostics.Count);
        Assert.Equal(ghostA, result.Diagnostics[0].PlacementId);
        Assert.Equal(ghostZ, result.Diagnostics[1].PlacementId);
        Assert.All(result.Diagnostics, d =>
        {
            Assert.Equal(SceneHydrationErrorCode.UnknownPlacementId, d.Code);
            Assert.Equal(SceneHydrationDiagnosticSeverity.Warning, d.Severity);
            Assert.Equal(sceneId, d.SceneId);
            Assert.False(string.IsNullOrWhiteSpace(d.Detail));
        });
    }

    [Fact]
    public void TargetPatchApplicationFailure_BlocksReadyAndPreservesPriorSkipWarnings()
    {
        var sceneId = new SceneId("scene.broken_host");
        var validDoor = new PlacementId("door_01");
        var ghost = new PlacementId("orphan_01");

        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, validDoor), SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, ghost), SceneObjectStandardFields.IsRemoved, true).IsSuccess);

        var target = new FakeSceneHydrationTarget(sceneId, [validDoor])
        {
            FailApplyForPlacement = validDoor,
            FailApplyReason = "Target door node rejected patch.",
        };

        var controller = new SceneHydrationController();
        SceneHydrationResult result = controller.Hydrate(
            store,
            target,
            SceneEntryReason.LoadSave,
            UnknownPlacementPolicy.SkipWithDiagnostic);

        Assert.True(result.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.PatchApplicationFailed, result.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, result.ResultingState);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);
        Assert.False(controller.CanAcceptInteractions);
        Assert.Equal(0, result.AppliedPatchCount);
        Assert.Equal(1, result.SkippedPlacementCount);

        Assert.Equal(2, result.Diagnostics.Count);
        Assert.Equal(SceneHydrationErrorCode.UnknownPlacementId, result.Diagnostics[0].Code);
        Assert.Equal(SceneHydrationDiagnosticSeverity.Warning, result.Diagnostics[0].Severity);
        Assert.Equal(ghost, result.Diagnostics[0].PlacementId);

        Assert.Equal(SceneHydrationErrorCode.PatchApplicationFailed, result.Diagnostics[1].Code);
        Assert.Equal(SceneHydrationDiagnosticSeverity.Error, result.Diagnostics[1].Severity);
        Assert.Equal(validDoor, result.Diagnostics[1].PlacementId);
        Assert.Equal("Target door node rejected patch.", result.Diagnostics[1].Detail);
    }

    [Theory]
    [InlineData(SceneEntryReason.NormalTransition, true, true, false)]
    [InlineData(SceneEntryReason.LoadSave, false, false, true)]
    public void EntryReasonContract_DeterministicallyControlsEntryAutoAndContactEventReplay(
        SceneEntryReason entryReason,
        bool expectedAllowsEntryAutoEvents,
        bool expectedAllowsContactEventsOnEntry,
        bool expectedSuppressesReplay)
    {
        var sceneId = new SceneId("scene.temple_gate");
        var gateId = new PlacementId("temple_gate");
        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        Assert.True(store.SetBool(new ScenePlacementId(sceneId, gateId), SceneObjectStandardFields.IsUnlocked, true).IsSuccess);

        var target = new FakeSceneHydrationTarget(sceneId, [gateId]);
        var controller = new SceneHydrationController();

        SceneHydrationResult result = controller.Hydrate(store, target, entryReason);

        Assert.True(result.IsSuccess);
        Assert.Equal(SceneHydrationState.Ready, result.ResultingState);
        Assert.Equal(entryReason, result.EntryReason);
        Assert.Equal(entryReason, controller.CurrentEntryReason);
        Assert.Equal(expectedAllowsEntryAutoEvents, result.AllowsEntryAutoEvents);
        Assert.Equal(expectedAllowsContactEventsOnEntry, result.AllowsContactEventsOnEntry);
        Assert.Equal(expectedSuppressesReplay, result.SuppressesEntryAndContactReplay);

        // Regardless of entry reason, successful hydration brings the scene to Ready and restores dirty patches.
        Assert.True(controller.IsReady);
        Assert.True(controller.CanAcceptInteractions);
        Assert.True(controller.CanAcceptContactTriggers);
        Assert.Equal(PersistenceValue.FromBool(true), target.GetField(gateId, SceneObjectStandardFields.IsUnlocked));
    }

    [Fact]
    public void Hydrate_RejectsInvalidArgumentsFailClosedWithoutMutatingLifecycleState()
    {
        var sceneId = new SceneId("scene.validation");
        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);
        var validTarget = new FakeSceneHydrationTarget(sceneId, [new PlacementId("obj_1")]);
        var invalidSceneTarget = new FakeSceneHydrationTarget(SceneId.Invalid, []);
        var controller = new SceneHydrationController();

        SceneHydrationResult nullStore = controller.Hydrate(null, validTarget, SceneEntryReason.NormalTransition);
        Assert.True(nullStore.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.NullStore, nullStore.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);

        SceneHydrationResult nullTarget = controller.Hydrate(store, null, SceneEntryReason.NormalTransition);
        Assert.True(nullTarget.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.NullTarget, nullTarget.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);

        SceneHydrationResult invalidTargetScene = controller.Hydrate(store, invalidSceneTarget, SceneEntryReason.NormalTransition);
        Assert.True(invalidTargetScene.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidSceneId, invalidTargetScene.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);

        SceneHydrationResult badEntryReason = controller.Hydrate(store, validTarget, (SceneEntryReason)99);
        Assert.True(badEntryReason.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidEntryReason, badEntryReason.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);

        SceneHydrationResult badPolicy = controller.Hydrate(store, validTarget, SceneEntryReason.LoadSave, (UnknownPlacementPolicy)99);
        Assert.True(badPolicy.IsFailure);
        Assert.Equal(SceneHydrationErrorCode.InvalidUnknownPlacementPolicy, badPolicy.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, controller.State);

        // CompleteHydration argument validation while Hydrating also fails closed without losing Hydrating state.
        Assert.True(controller.BeginHydration(sceneId, SceneEntryReason.LoadSave).IsSuccess);
        Assert.Equal(SceneHydrationErrorCode.NullStore, controller.CompleteHydration(null, validTarget).FailureCode);
        Assert.Equal(SceneHydrationErrorCode.NullTarget, controller.CompleteHydration(store, null).FailureCode);
        Assert.Equal(SceneHydrationErrorCode.InvalidSceneId, controller.CompleteHydration(store, invalidSceneTarget).FailureCode);
        Assert.Equal(SceneHydrationErrorCode.InvalidUnknownPlacementPolicy, controller.CompleteHydration(store, validTarget, (UnknownPlacementPolicy)0).FailureCode);
        Assert.Equal(SceneHydrationState.Hydrating, controller.State);
    }

    private static FakeSceneHydrationTarget CreateCryptSceneTarget(
        SceneId sceneId,
        PlacementId doorIron,
        PlacementId chest01,
        PlacementId chest02,
        PlacementId pillarMechanism,
        SceneObjectFieldKey leverAngleField,
        SceneObjectFieldKey lockTierField)
    {
        var target = new FakeSceneHydrationTarget(sceneId, [doorIron, chest01, chest02, pillarMechanism]);
        target.SetInitialField(doorIron, SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(false));
        target.SetInitialField(doorIron, SceneObjectStandardFields.IsOpened, PersistenceValue.FromBool(false));
        target.SetInitialField(doorIron, lockTierField, PersistenceValue.FromInt32(3));

        target.SetInitialField(chest01, SceneObjectStandardFields.IsOpened, PersistenceValue.FromBool(false));
        target.SetInitialField(chest01, SceneObjectStandardFields.IsRemoved, PersistenceValue.FromBool(false));

        target.SetInitialField(chest02, SceneObjectStandardFields.IsOpened, PersistenceValue.FromBool(false));

        target.SetInitialField(pillarMechanism, SceneObjectStandardFields.StatePhase, PersistenceValue.FromInt32(0));
        target.SetInitialField(pillarMechanism, SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(false));
        target.SetInitialField(pillarMechanism, leverAngleField, PersistenceValue.FromInt32(0));
        return target;
    }

    private sealed class FakeSceneHydrationTarget : ISceneHydrationTarget
    {
        private readonly Dictionary<PlacementId, Dictionary<SceneObjectFieldKey, PersistenceValue>> _objects = new();

        public FakeSceneHydrationTarget(SceneId sceneId, IEnumerable<PlacementId> placements)
        {
            SceneId = sceneId;
            foreach (PlacementId placement in placements)
            {
                _objects[placement] = new Dictionary<SceneObjectFieldKey, PersistenceValue>();
            }
        }

        public SceneId SceneId { get; }

        public Action<SceneObjectStatePatch>? OnBeforeApplyPatch { get; init; }

        public PlacementId FailApplyForPlacement { get; init; }

        public string? FailApplyReason { get; init; }

        public List<SceneObjectStatePatch> AppliedPatches { get; } = new();

        public void SetInitialField(PlacementId placementId, SceneObjectFieldKey fieldKey, PersistenceValue value)
        {
            _objects[placementId][fieldKey] = value;
        }

        public PersistenceValue GetField(PlacementId placementId, SceneObjectFieldKey fieldKey)
            => _objects[placementId][fieldKey];

        public bool ContainsPlacement(PlacementId placementId) => _objects.ContainsKey(placementId);

        public bool TryApplyPatch(SceneObjectStatePatch patch, out string? failureDetail)
        {
            OnBeforeApplyPatch?.Invoke(patch);

            if (FailApplyForPlacement.IsValid && patch.PlacementId.PlacementId == FailApplyForPlacement)
            {
                failureDetail = FailApplyReason;
                return false;
            }

            if (!_objects.TryGetValue(patch.PlacementId.PlacementId, out Dictionary<SceneObjectFieldKey, PersistenceValue>? state))
            {
                failureDetail = $"Placement '{patch.PlacementId.PlacementId.Value}' not found.";
                return false;
            }

            foreach (SceneObjectFieldEntry entry in patch.Fields)
            {
                state[entry.FieldKey] = entry.Value;
            }

            AppliedPatches.Add(patch);
            failureDetail = null;
            return true;
        }
    }
}