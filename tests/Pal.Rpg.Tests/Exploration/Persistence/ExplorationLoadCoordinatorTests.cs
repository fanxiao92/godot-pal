using Pal.Gameplay.GAS;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Exploration.Orchestration;
using Pal.Rpg.Exploration.Persistence;
using Xunit;

namespace Pal.Rpg.Tests.Exploration.Persistence;

public sealed class ExplorationLoadCoordinatorTests
{
    private static StoryProgressSchema CreateStorySchema()
        => ExplorationPersistenceTestSchemas.CreateStorySchema();

    private static SceneObjectFieldSchema CreateFieldSchema()
        => ExplorationPersistenceTestSchemas.CreateFieldSchema(
            SceneObjectFieldDefinition.Bool(new SceneObjectFieldKey("BridgeRaised")),
            SceneObjectFieldDefinition.Int32(new SceneObjectFieldKey("LeverStep"), minValue: 0, maxValue: 3));

    [Fact]
    public void LoadFromJson_WhenSnapshotOrExternalParticipantPreflightFails_LeavesAllLiveStateUntouchedAndRevokesLoadLock()
    {
        StoryProgressSchema storySchema = CreateStorySchema();
        SceneObjectFieldSchema fieldSchema = CreateFieldSchema();

        var sceneLive = new SceneId("scene.village_live");
        var sceneTarget = new SceneId("scene.dungeon_saved");
        var chestLive = new PlacementId("chest_live");

        var storyStore = new StoryProgressStore(storySchema);
        Assert.True(storyStore.SetBool(new StoryProgressKey("ch1.met_elder"), true).IsSuccess);
        Assert.True(storyStore.SetInt32(new StoryProgressKey("ch1.stage"), 2).IsSuccess);

        var objectStore = new SceneObjectStateStore(fieldSchema);
        Assert.True(objectStore.SetBool(new ScenePlacementId(sceneLive, chestLive), SceneObjectStandardFields.IsOpened, true).IsSuccess);

        var hydrationController = new SceneHydrationController();
        var liveTarget = new FakeSceneHydrationTarget(sceneLive, [chestLive]);
        Assert.True(hydrationController.Hydrate(objectStore, liveTarget, SceneEntryReason.NormalTransition).IsSuccess);

        var orchestrator = new GameEventOrchestrator();
        GameEventSubmissionResult activeEvt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.live_npc",
            sourceKey: new GameEventSourceKey("npc.live"),
            interactionRequestId: new InteractionRequestId(401)));
        Assert.Equal(GameEventSubmissionOutcome.Started, activeEvt.Outcome);
        GameEventSubmissionResult queuedEvt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "quest.live_queued",
            sourceKey: new GameEventSourceKey("quest.live"),
            interactionRequestId: new InteractionRequestId(402)));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, queuedEvt.Outcome);

        var party = new FakeBusinessModule("party", initialState: "party:live_4");
        var progression = new FakeBusinessModule("progression", initialState: "lv:12");
        var inventory = new FakeBusinessModule("inventory", initialState: "gold:500");
        var gas = new FakeBusinessModule("gas", initialState: "hp:100");

        // Case 1: Bad JSON / unsupported FormatVersion fails in Step 1 with zero mutation.
        var coordinator = new ExplorationLoadCoordinator(
            orchestrator,
            storyStore,
            objectStore,
            hydrationController,
            [
                party.CreateParticipant("party:saved_3"),
                progression.CreateParticipant("lv:20"),
                inventory.CreateParticipant("gold:999", failPreflight: true, failureDetail: "Corrupt item reference."),
                gas.CreateParticipant("hp:80"),
            ]);

        bool targetFactoryCalled = false;
        ExplorationLoadResult badVersionResult = coordinator.LoadFromJson(
            "{\"formatVersion\":99,\"currentSceneId\":\"scene.dungeon_saved\"}",
            _ =>
            {
                targetFactoryCalled = true;
                return new FakeSceneHydrationTarget(sceneTarget, []);
            });

        Assert.True(badVersionResult.IsFailure);
        Assert.Equal(ExplorationLoadStage.LockAndPreflight, badVersionResult.FailureStage);
        Assert.Equal(ExplorationLoadFailureCode.UnsupportedFormatVersion, badVersionResult.FailureCode);
        Assert.False(badVersionResult.RolledBackDomainState);
        Assert.False(badVersionResult.ClearedInputBuffer); // Active event still holds lock!
        Assert.False(targetFactoryCalled);

        // Case 2: Valid JSON, but third external participant (inventory) fails preflight -> zero mutation!
        var validSnapshot = new ExplorationSnapshot(
            sceneTarget,
            new ExplorationPlayerSpawn(3, 0, 5, ExplorationFacing.North),
            [new StoryProgressEntry(new StoryProgressKey("ch1.stage"), PersistenceValue.FromInt32(7))],
            [
                new SceneObjectStatePatch(
                    new ScenePlacementId(sceneTarget, new PlacementId("gate_01")),
                    [new SceneObjectFieldEntry(SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(true))]),
            ]);
        string validJson = ExplorationSnapshotJson.Encode(validSnapshot);

        ExplorationLoadResult participantFailResult = coordinator.LoadFromJson(
            validJson,
            _ =>
            {
                targetFactoryCalled = true;
                return new FakeSceneHydrationTarget(sceneTarget, [new PlacementId("gate_01")]);
            });

        Assert.True(participantFailResult.IsFailure);
        Assert.Equal(ExplorationLoadStage.LockAndPreflight, participantFailResult.FailureStage);
        Assert.Equal(ExplorationLoadFailureCode.ParticipantPreflightFailed, participantFailResult.FailureCode);
        Assert.Contains(participantFailResult.Diagnostics, d => d.Source == "inventory");
        Assert.False(participantFailResult.RolledBackDomainState);
        Assert.False(participantFailResult.ClearedInputBuffer); // Active event lock still active.
        Assert.False(targetFactoryCalled);

        // Verify ALL live states are 100% untouched and LoadSave lock was cleanly revoked.
        Assert.True(storyStore.GetBool(new StoryProgressKey("ch1.met_elder")).Value);
        Assert.Equal(2, storyStore.GetInt32(new StoryProgressKey("ch1.stage")).Value);
        Assert.True(objectStore.HasDirtyState(new ScenePlacementId(sceneLive, chestLive)));
        Assert.False(objectStore.HasDirtyStateForScene(sceneTarget));
        Assert.Equal("party:live_4", party.State);
        Assert.Equal("lv:12", progression.State);
        Assert.Equal("gold:500", inventory.State);
        Assert.Equal("hp:100", gas.State);
        Assert.Equal(0, party.CommitCount);
        Assert.Equal(0, progression.CommitCount);
        Assert.Equal(0, inventory.CommitCount);
        Assert.Equal(0, gas.CommitCount);

        Assert.Equal(SceneHydrationState.Ready, hydrationController.State);
        Assert.Equal(sceneLive, hydrationController.CurrentSceneId);

        Assert.Equal(GameEventOrchestratorPhase.Running, orchestrator.Phase);
        Assert.Equal(activeEvt.InstanceId, orchestrator.ActiveEvent?.InstanceId);
        Assert.Equal(1, orchestrator.PendingEventCount);
        Assert.Empty(orchestrator.GetActiveExternalScopes());
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
    }

    [Fact]
    public void LoadFromJson_ExecutesStrictFourStepOrder_HydratesWithLoadSaveSuppression_ClearsOldOrchestrationAndUnlocksWithBufferClear()
    {
        StoryProgressSchema storySchema = CreateStorySchema();
        SceneObjectFieldSchema fieldSchema = CreateFieldSchema();

        var sceneOld = new SceneId("scene.old_town");
        var sceneLoaded = new SceneId("scene.suzhou_inn");
        var sceneRemote = new SceneId("scene.dungeon_north");
        var innDoor = new PlacementId("door_inn_01");
        var innChest = new PlacementId("chest_inn_02");
        var remoteGate = new PlacementId("gate_north");

        var storyStore = new StoryProgressStore(storySchema);
        Assert.True(storyStore.SetInt32(new StoryProgressKey("ch1.stage"), 1).IsSuccess);

        var objectStore = new SceneObjectStateStore(fieldSchema);
        Assert.True(objectStore.SetBool(new ScenePlacementId(sceneOld, new PlacementId("old_prop")), SceneObjectStandardFields.IsRemoved, true).IsSuccess);

        var hydrationController = new SceneHydrationController();
        Assert.True(hydrationController.Hydrate(objectStore, new FakeSceneHydrationTarget(sceneOld, [new PlacementId("old_prop")]), SceneEntryReason.NormalTransition).IsSuccess);

        // Pre-load orchestrator has: active event (req 501), pending interrupt (req 502), queued event (req 503), and an old EventHandoff scope!
        var orchestrator = new GameEventOrchestrator();
        GameEventSubmissionResult oldActive = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.old_active",
            sourceKey: new GameEventSourceKey("npc.old_active"),
            priority: 10,
            interactionRequestId: new InteractionRequestId(501),
            allowInterrupt: true,
            startsAtSafeInterruptPoint: false));
        Assert.Equal(GameEventSubmissionOutcome.Started, oldActive.Outcome);

        GameEventSubmissionResult oldInterrupt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.old_interrupt",
            sourceKey: new GameEventSourceKey("zone.old_interrupt"),
            priority: 50,
            interactionRequestId: new InteractionRequestId(502),
            requestInterrupt: true));
        Assert.Equal(GameEventSubmissionOutcome.InterruptPending, oldInterrupt.Outcome);

        GameEventSubmissionResult oldQueued = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "chest.old_queued",
            sourceKey: new GameEventSourceKey("chest.old_queued"),
            priority: 20,
            interactionRequestId: new InteractionRequestId(503)));
        Assert.Equal(GameEventSubmissionOutcome.Enqueued, oldQueued.Outcome);

        var timeline = new List<string>();
        var lockCountsDuringLoad = new List<int>();
        using IDisposable lockSub = orchestrator.SubscribeInputLockChanges(change =>
        {
            if (change.Tag.MatchesExact(ExplorationGameplayTags.InputBlockExploration))
            {
                lockCountsDuringLoad.Add(change.NewCount);
            }
        });

        var party = new FakeBusinessModule("party", "party:old", timeline);
        var bag = new FakeBusinessModule("inventory", "bag:old", timeline);
        var gas = new FakeBusinessModule("gas", "gas:old", timeline);

        var coordinator = new ExplorationLoadCoordinator(
            orchestrator,
            storyStore,
            objectStore,
            hydrationController,
            [
                party.CreateParticipant("party:restored", assertLockedOnPrepareAndCommit: () => Assert.True(orchestrator.IsExplorationInputLocked)),
                bag.CreateParticipant("bag:restored", assertLockedOnPrepareAndCommit: () => Assert.True(orchestrator.IsExplorationInputLocked)),
                gas.CreateParticipant("gas:restored", assertLockedOnPrepareAndCommit: () => Assert.True(orchestrator.IsExplorationInputLocked)),
            ]);

        var targetSpawn = new ExplorationPlayerSpawn(8.5, 1.0, -3.0, ExplorationFacing.West, "inn_room_2f");
        var snapshot = new ExplorationSnapshot(
            sceneLoaded,
            targetSpawn,
            [
                new StoryProgressEntry(new StoryProgressKey("ch1.met_elder"), PersistenceValue.FromBool(true)),
                new StoryProgressEntry(new StoryProgressKey("ch1.stage"), PersistenceValue.FromInt32(6)),
            ],
            [
                new SceneObjectStatePatch(
                    new ScenePlacementId(sceneLoaded, innDoor),
                    [new SceneObjectFieldEntry(SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(true))]),
                new SceneObjectStatePatch(
                    new ScenePlacementId(sceneLoaded, innChest),
                    [new SceneObjectFieldEntry(SceneObjectStandardFields.IsOpened, PersistenceValue.FromBool(true))]),
                new SceneObjectStatePatch(
                    new ScenePlacementId(sceneRemote, remoteGate),
                    [new SceneObjectFieldEntry(new SceneObjectFieldKey("BridgeRaised"), PersistenceValue.FromBool(true))]),
            ]);

        string json = ExplorationSnapshotJson.Encode(snapshot);
        FakeSceneHydrationTarget? hydratedTarget = null;
        bool observedOldEventsStillPresentDuringHydration = false;
        bool observedLockHeldDuringHydration = false;
        bool observedNewStoresCommittedBeforeHydration = false;

        ExplorationLoadResult result = coordinator.LoadFromJson(
            json,
            sceneId =>
            {
                timeline.Add($"target_factory:{sceneId.Value}");
                observedLockHeldDuringHydration = orchestrator.IsExplorationInputLocked;
                observedNewStoresCommittedBeforeHydration =
                    storyStore.GetInt32(new StoryProgressKey("ch1.stage")).Value == 6
                    && objectStore.HasDirtyState(new ScenePlacementId(sceneLoaded, innDoor));
                observedOldEventsStillPresentDuringHydration = orchestrator.HasActiveEvent;

                hydratedTarget = new FakeSceneHydrationTarget(sceneId, [innDoor, innChest])
                {
                    OnBeforeApplyPatch = patch =>
                    {
                        timeline.Add($"hydrate_patch:{patch.PlacementId.PlacementId.Value}");
                        Assert.True(orchestrator.IsExplorationInputLocked);
                        Assert.False(hydrationController.CanAcceptInteractions);
                        Assert.False(hydrationController.CanAcceptContactTriggers);
                    },
                };
                return hydratedTarget;
            });

        Assert.True(result.IsSuccess);
        Assert.Equal(ExplorationLoadStage.None, result.FailureStage);
        Assert.Equal(ExplorationLoadFailureCode.None, result.FailureCode);
        Assert.Empty(result.Diagnostics);

        // Strict Step 1 -> Step 2 -> Step 3 -> Step 4 ordering.
        Assert.Equal(
            [
                "prepare:party",
                "prepare:inventory",
                "prepare:gas",
                "commit:party",
                "commit:inventory",
                "commit:gas",
                "target_factory:scene.suzhou_inn",
                "hydrate_patch:chest_inn_02",
                "hydrate_patch:door_inn_01",
            ],
            timeline);
        Assert.True(observedLockHeldDuringHydration);
        Assert.True(observedNewStoresCommittedBeforeHydration);
        Assert.True(observedOldEventsStillPresentDuringHydration);

        // Step 2 domain truth replaced cleanly.
        Assert.True(storyStore.GetBool(new StoryProgressKey("ch1.met_elder")).Value);
        Assert.Equal(6, storyStore.GetInt32(new StoryProgressKey("ch1.stage")).Value);
        Assert.False(objectStore.HasDirtyStateForScene(sceneOld));
        Assert.True(objectStore.GetBool(new ScenePlacementId(sceneRemote, remoteGate), new SceneObjectFieldKey("BridgeRaised")).Value);
        Assert.Equal("party:restored", party.State);
        Assert.Equal("bag:restored", bag.State);
        Assert.Equal("gas:restored", gas.State);

        // Step 3 hydration completed with SceneEntryReason.LoadSave and explicit replay suppression.
        Assert.Equal(sceneLoaded, result.LoadedSceneId);
        Assert.Equal(targetSpawn, result.LoadedPlayerSpawn);
        Assert.Equal(SceneEntryReason.LoadSave, result.EntryReason);
        Assert.False(result.AllowsEntryAutoEvents);
        Assert.False(result.AllowsContactEventsOnEntry);
        Assert.True(result.SuppressesEntryAndContactReplay);
        Assert.NotNull(result.HydrationResult);
        Assert.True(result.HydrationResult!.IsSuccess);
        Assert.Equal(2, result.HydrationResult.AppliedPatchCount);
        Assert.Equal(SceneHydrationState.Ready, hydrationController.State);
        Assert.Equal(sceneLoaded, hydrationController.CurrentSceneId);
        Assert.Equal(SceneEntryReason.LoadSave, hydrationController.CurrentEntryReason);
        Assert.NotNull(hydratedTarget);
        Assert.Equal(2, hydratedTarget!.AppliedPatches.Count);

        // Step 4 orchestrator cleared all old events + aggregated InteractionRequestIds + released lock to 0 with ClearInputBuffer.
        Assert.Equal(
            [
                new InteractionRequestId(501),
                new InteractionRequestId(502),
                new InteractionRequestId(503),
            ],
            result.ClearedInteractionRequestIds);
        Assert.True(result.ClearedInputBuffer);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.False(orchestrator.HasPendingInterrupt);
        Assert.Equal(0, orchestrator.PendingEventCount);
        Assert.False(orchestrator.HasPendingInput);
        Assert.False(orchestrator.HasActiveExternalScopes);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(0, orchestrator.ExplorationInputLockCount);

        // Input.Block.Exploration NEVER dropped to 0 until the final LoadSave unlock at the very end!
        Assert.True(lockCountsDuringLoad.Count >= 2);
        Assert.Equal(0, lockCountsDuringLoad[^1]);
        for (int i = 0; i < lockCountsDuringLoad.Count - 1; i++)
        {
            Assert.True(lockCountsDuringLoad[i] >= 1);
        }
    }

    [Fact]
    public void LoadFromJson_WithStackedExternalLock_ClearsOldEventHandoffButPreservesConcurrentDirectLockWithoutPrematureBufferClear()
    {
        StoryProgressSchema storySchema = CreateStorySchema();
        SceneObjectFieldSchema fieldSchema = CreateFieldSchema();

        var sceneLoaded = new SceneId("scene.inn");
        var storyStore = new StoryProgressStore(storySchema);
        var objectStore = new SceneObjectStateStore(fieldSchema);
        var hydrationController = new SceneHydrationController();
        var orchestrator = new GameEventOrchestrator();

        // Pre-load session: an old EventHandoff battle scope (must be cleared by LoadSave)
        // PLUS a concurrent direct external lock (e.g. outer SceneTransition / UI modal that outlives LoadSave).
        GameEventSubmissionResult oldPreBattle = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "story.pre_battle",
            sourceKey: new GameEventSourceKey("src.pre_battle"),
            interactionRequestId: new InteractionRequestId(701)));
        var oldBattleScope = new GrantSource("battle:old_session", ExplorationInputLockSourceCategories.Battle);
        Assert.True(orchestrator.HandoffActiveEventToExternal(oldBattleScope, oldPreBattle.InstanceId).IsSuccess);

        var outerTransitionLock = new GrantSource("transition:outer_fade", ExplorationInputLockSourceCategories.SceneTransition);
        Assert.True(orchestrator.BeginExternalScope(outerTransitionLock).IsSuccess);
        Assert.Equal(2, orchestrator.ExplorationInputLockCount);

        var coordinator = new ExplorationLoadCoordinator(
            orchestrator,
            storyStore,
            objectStore,
            hydrationController);

        var snapshot = new ExplorationSnapshot(
            sceneLoaded,
            new ExplorationPlayerSpawn(0, 0, 0, ExplorationFacing.South),
            [],
            []);

        ExplorationLoadResult loadResult = coordinator.LoadSnapshot(
            snapshot,
            id => new FakeSceneHydrationTarget(id, []));

        Assert.True(loadResult.IsSuccess);
        // Old EventHandoff scope was cleared, while concurrent DirectLock remained active!
        Assert.Equal([oldBattleScope], loadResult.ClearedExternalSources);
        Assert.False(loadResult.ClearedInputBuffer);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        Assert.Equal(GameEventOrchestratorPhase.ExternalScope, orchestrator.Phase);
        ActiveExternalScopeSnapshot remainingScope = Assert.Single(orchestrator.GetActiveExternalScopes());
        Assert.Equal(outerTransitionLock, remainingScope.Source);

        // Only when the remaining outer external lock completes does lock reach 0 and emit ClearInputBuffer.
        GameEventOrchestratorStepResult outerFinish = orchestrator.CompleteExternalScope(outerTransitionLock);
        Assert.True(outerFinish.IsSuccess);
        Assert.True(outerFinish.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(0, orchestrator.ExplorationInputLockCount);
        Assert.Equal(GameEventOrchestratorPhase.Idle, orchestrator.Phase);
    }

    [Fact]
    public void LoadFromJson_FromIdleWithStagedPendingInput_ClearsPendingInputAndReleasesLockToZero()
    {
        var storyStore = new StoryProgressStore(CreateStorySchema());
        var objectStore = new SceneObjectStateStore(CreateFieldSchema());
        var hydrationController = new SceneHydrationController();
        var orchestrator = new GameEventOrchestrator();

        PendingExplorationInput staleInput = PendingExplorationInput.Investigate("stale_chest");
        Assert.True(orchestrator.StagePendingInput(staleInput).IsSuccess);
        Assert.True(orchestrator.HasPendingInput);

        var coordinator = new ExplorationLoadCoordinator(orchestrator, storyStore, objectStore, hydrationController);
        var snapshot = new ExplorationSnapshot(
            new SceneId("scene.inn"),
            new ExplorationPlayerSpawn(1, 0, 2, ExplorationFacing.South),
            [],
            []);

        ExplorationLoadResult result = coordinator.LoadFromJson(
            ExplorationSnapshotJson.Encode(snapshot),
            id => new FakeSceneHydrationTarget(id, []));

        Assert.True(result.IsSuccess);
        Assert.Equal(staleInput, result.ClearedPendingInput);
        Assert.False(orchestrator.HasPendingInput);
        Assert.True(result.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);
    }

    [Fact]
    public void LoadSnapshot_WhenIdleAndPreflightFails_RevokesLoadLockAndEmitsClearInputBufferWithoutMutatingStores()
    {
        var storyStore = new StoryProgressStore(CreateStorySchema());
        Assert.True(storyStore.SetInt32(new StoryProgressKey("ch1.stage"), 3).IsSuccess);
        var objectStore = new SceneObjectStateStore(CreateFieldSchema());
        var hydrationController = new SceneHydrationController();
        var orchestrator = new GameEventOrchestrator();
        var coordinator = new ExplorationLoadCoordinator(orchestrator, storyStore, objectStore, hydrationController);

        // Null snapshot -> fail-closed.
        ExplorationLoadResult nullResult = coordinator.LoadSnapshot(null, id => new FakeSceneHydrationTarget(id, []));
        Assert.True(nullResult.IsFailure);
        Assert.Equal(ExplorationLoadStage.LockAndPreflight, nullResult.FailureStage);
        Assert.Equal(ExplorationLoadFailureCode.InvalidSnapshot, nullResult.FailureCode);
        Assert.True(nullResult.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);

        // Unsupported FormatVersion -> fail-closed.
        var badVersionSnap = new ExplorationSnapshot(
            new SceneId("scene.a"),
            new ExplorationPlayerSpawn(0, 0, 0, ExplorationFacing.South),
            [],
            [],
            formatVersion: 2);
        ExplorationLoadResult versionResult = coordinator.LoadSnapshot(badVersionSnap, id => new FakeSceneHydrationTarget(id, []));
        Assert.True(versionResult.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.UnsupportedFormatVersion, versionResult.FailureCode);
        Assert.True(versionResult.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);

        // Schema validation failure -> fail-closed.
        var badSchemaSnap = new ExplorationSnapshot(
            new SceneId("scene.a"),
            new ExplorationPlayerSpawn(0, 0, 0, ExplorationFacing.South),
            [new StoryProgressEntry(new StoryProgressKey("unknown.flag"), PersistenceValue.FromBool(true))],
            []);
        ExplorationLoadResult schemaResult = coordinator.LoadSnapshot(badSchemaSnap, id => new FakeSceneHydrationTarget(id, []));
        Assert.True(schemaResult.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.SnapshotSchemaValidationFailed, schemaResult.FailureCode);
        Assert.True(schemaResult.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);
        Assert.Equal(3, storyStore.GetInt32(new StoryProgressKey("ch1.stage")).Value);
    }

    [Fact]
    public void LoadSnapshot_WhenParticipantThrowsDuringCommit_RollsBackAllDomainStateInReverseOrderAndRevokesLock()
    {
        StoryProgressSchema storySchema = CreateStorySchema();
        SceneObjectFieldSchema fieldSchema = CreateFieldSchema();

        var sceneOld = new SceneId("scene.old");
        var sceneNew = new SceneId("scene.new");
        var propOld = new PlacementId("old_door");

        var storyStore = new StoryProgressStore(storySchema);
        Assert.True(storyStore.SetInt32(new StoryProgressKey("ch1.stage"), 2).IsSuccess);

        var objectStore = new SceneObjectStateStore(fieldSchema);
        Assert.True(objectStore.SetBool(new ScenePlacementId(sceneOld, propOld), SceneObjectStandardFields.IsOpened, true).IsSuccess);

        var hydrationController = new SceneHydrationController();
        Assert.True(hydrationController.Hydrate(objectStore, new FakeSceneHydrationTarget(sceneOld, [propOld]), SceneEntryReason.NormalTransition).IsSuccess);

        var orchestrator = new GameEventOrchestrator();
        var timeline = new List<string>();
        var party = new FakeBusinessModule("party", "party:old", timeline);
        var inventory = new FakeBusinessModule("inventory", "bag:old", timeline);
        var gas = new FakeBusinessModule("gas", "gas:old", timeline);

        var coordinator = new ExplorationLoadCoordinator(
            orchestrator,
            storyStore,
            objectStore,
            hydrationController,
            [
                party.CreateParticipant("party:new"),
                inventory.CreateParticipant("bag:new", throwOnCommit: true),
                gas.CreateParticipant("gas:new"),
            ]);

        var snapshot = new ExplorationSnapshot(
            sceneNew,
            new ExplorationPlayerSpawn(0, 0, 0, ExplorationFacing.South),
            [new StoryProgressEntry(new StoryProgressKey("ch1.stage"), PersistenceValue.FromInt32(9))],
            [
                new SceneObjectStatePatch(
                    new ScenePlacementId(sceneNew, new PlacementId("new_gate")),
                    [new SceneObjectFieldEntry(SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(true))]),
            ]);

        bool targetFactoryCalled = false;
        ExplorationLoadResult result = coordinator.LoadSnapshot(
            snapshot,
            id =>
            {
                targetFactoryCalled = true;
                return new FakeSceneHydrationTarget(id, []);
            });

        Assert.True(result.IsFailure);
        Assert.Equal(ExplorationLoadStage.DomainCommit, result.FailureStage);
        Assert.Equal(ExplorationLoadFailureCode.ParticipantCommitFailed, result.FailureCode);
        Assert.True(result.RolledBackDomainState);
        Assert.False(targetFactoryCalled);
        Assert.True(result.ClearedInputBuffer);
        Assert.False(orchestrator.IsExplorationInputLocked);

        // Party committed then rolled back; inventory threw; gas never committed.
        Assert.Equal(
            ["prepare:party", "prepare:inventory", "prepare:gas", "commit:party", "commit:inventory", "rollback:party"],
            timeline);
        Assert.Equal("party:old", party.State);
        Assert.Equal("bag:old", inventory.State);
        Assert.Equal("gas:old", gas.State);
        Assert.Equal(1, party.RollbackCount);
        Assert.Equal(0, gas.CommitCount);

        // Stores and previous scene remain intact.
        Assert.Equal(2, storyStore.GetInt32(new StoryProgressKey("ch1.stage")).Value);
        Assert.True(objectStore.HasDirtyState(new ScenePlacementId(sceneOld, propOld)));
        Assert.False(objectStore.HasDirtyStateForScene(sceneNew));
        Assert.Equal(SceneHydrationState.Ready, hydrationController.State);
        Assert.Equal(sceneOld, hydrationController.CurrentSceneId);
    }

    [Fact]
    public void LoadSnapshot_WhenHydrationFailsUnderFailLoud_RollsBackDomainStateFinalizesOrchestratorAndRespectsStackedLocks()
    {
        StoryProgressSchema storySchema = CreateStorySchema();
        SceneObjectFieldSchema fieldSchema = CreateFieldSchema();

        var sceneOld = new SceneId("scene.old_village");
        var sceneTarget = new SceneId("scene.corrupt_dungeon");
        var oldChest = new PlacementId("chest_old");
        var validDoor = new PlacementId("door_valid");
        var ghostLever = new PlacementId("ghost_lever_missing");

        var storyStore = new StoryProgressStore(storySchema);
        Assert.True(storyStore.SetInt32(new StoryProgressKey("ch1.stage"), 1).IsSuccess);

        var objectStore = new SceneObjectStateStore(fieldSchema);
        Assert.True(objectStore.SetBool(new ScenePlacementId(sceneOld, oldChest), SceneObjectStandardFields.IsOpened, true).IsSuccess);

        var hydrationController = new SceneHydrationController();
        Assert.True(hydrationController.Hydrate(objectStore, new FakeSceneHydrationTarget(sceneOld, [oldChest]), SceneEntryReason.NormalTransition).IsSuccess);

        var orchestrator = new GameEventOrchestrator();
        GameEventSubmissionResult staleEvt = orchestrator.SubmitEvent(new GameEventRequest(
            eventId: "talk.old_villager",
            sourceKey: new GameEventSourceKey("npc.old_villager"),
            interactionRequestId: new InteractionRequestId(801)));
        Assert.Equal(GameEventSubmissionOutcome.Started, staleEvt.Outcome);

        var outerLock = new GrantSource("transition:keep_locked", ExplorationInputLockSourceCategories.SceneTransition);
        Assert.True(orchestrator.BeginExternalScope(outerLock).IsSuccess);

        var timeline = new List<string>();
        var party = new FakeBusinessModule("party", "party:v1", timeline);
        var gas = new FakeBusinessModule("gas", "gas:v1", timeline);
        var coordinator = new ExplorationLoadCoordinator(
            orchestrator,
            storyStore,
            objectStore,
            hydrationController,
            [
                party.CreateParticipant("party:v2"),
                gas.CreateParticipant("gas:v2"),
            ]);

        var snapshotWithOrphan = new ExplorationSnapshot(
            sceneTarget,
            new ExplorationPlayerSpawn(2, 0, 4, ExplorationFacing.East),
            [new StoryProgressEntry(new StoryProgressKey("ch1.stage"), PersistenceValue.FromInt32(5))],
            [
                new SceneObjectStatePatch(
                    new ScenePlacementId(sceneTarget, validDoor),
                    [new SceneObjectFieldEntry(SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(true))]),
                new SceneObjectStatePatch(
                    new ScenePlacementId(sceneTarget, ghostLever),
                    [new SceneObjectFieldEntry(new SceneObjectFieldKey("LeverStep"), PersistenceValue.FromInt32(2))]),
            ]);

        // Default policy is FailLoud -> hydration blocks, domain state rolls back in reverse order,
        // stale orchestrator events are cleaned up, LoadSave lock is released, outerLock stays held.
        ExplorationLoadResult failResult = coordinator.LoadSnapshot(
            snapshotWithOrphan,
            id => new FakeSceneHydrationTarget(id, [validDoor]));

        Assert.True(failResult.IsFailure);
        Assert.Equal(ExplorationLoadStage.SceneHydration, failResult.FailureStage);
        Assert.Equal(ExplorationLoadFailureCode.SceneHydrationFailed, failResult.FailureCode);
        Assert.True(failResult.RolledBackDomainState);
        Assert.NotNull(failResult.HydrationResult);
        Assert.Equal(SceneHydrationErrorCode.UnknownPlacementId, failResult.HydrationResult!.FailureCode);
        Assert.Equal(SceneHydrationState.Unloaded, hydrationController.State);
        Assert.False(hydrationController.CanAcceptInteractions);
        Assert.False(hydrationController.CanAcceptContactTriggers);

        // Domain truth rolled back cleanly in reverse participant order.
        Assert.Equal(["prepare:party", "prepare:gas", "commit:party", "commit:gas", "rollback:gas", "rollback:party"], timeline);
        Assert.Equal(1, storyStore.GetInt32(new StoryProgressKey("ch1.stage")).Value);
        Assert.True(objectStore.HasDirtyState(new ScenePlacementId(sceneOld, oldChest)));
        Assert.False(objectStore.HasDirtyStateForScene(sceneTarget));
        Assert.Equal("party:v1", party.State);
        Assert.Equal("gas:v1", gas.State);

        // Orchestrator cleaned stale events and aggregated InteractionRequestId, while preserving outerLock.
        Assert.Equal([new InteractionRequestId(801)], failResult.ClearedInteractionRequestIds);
        Assert.False(orchestrator.HasActiveEvent);
        Assert.False(failResult.ClearedInputBuffer);
        Assert.True(orchestrator.IsExplorationInputLocked);
        Assert.Equal(1, orchestrator.ExplorationInputLockCount);
        ActiveExternalScopeSnapshot remaining = Assert.Single(orchestrator.GetActiveExternalScopes());
        Assert.Equal(outerLock, remaining.Source);

        // Switching explicitly to SkipWithDiagnostic succeeds, skips orphan with warning, and hydrates valid placement.
        Assert.True(orchestrator.CompleteExternalScope(outerLock).IsSuccess);
        ExplorationLoadResult skipResult = coordinator.LoadSnapshot(
            snapshotWithOrphan,
            id => new FakeSceneHydrationTarget(id, [validDoor]),
            new ExplorationLoadOptions(UnknownPlacementPolicy: UnknownPlacementPolicy.SkipWithDiagnostic));

        Assert.True(skipResult.IsSuccess);
        Assert.True(skipResult.ClearedInputBuffer);
        Assert.True(skipResult.SuppressesEntryAndContactReplay);
        Assert.Equal(SceneHydrationState.Ready, hydrationController.State);
        Assert.Equal(1, skipResult.HydrationResult!.AppliedPatchCount);
        Assert.Equal(1, skipResult.HydrationResult.SkippedPlacementCount);
        SceneHydrationDiagnostic warn = Assert.Single(skipResult.HydrationResult.Diagnostics);
        Assert.Equal(SceneHydrationDiagnosticSeverity.Warning, warn.Severity);
        Assert.Equal(ghostLever, warn.PlacementId);
        Assert.Equal("party:v2", party.State);
        Assert.Equal("gas:v2", gas.State);
        Assert.Equal(5, storyStore.GetInt32(new StoryProgressKey("ch1.stage")).Value);
    }

    [Fact]
    public void EndToEndClosedLoop_CaptureEncodeMutateReloadFromJson_RestoresExactStateAndByteIdenticalReEncode()
    {
        StoryProgressSchema storySchema = CreateStorySchema();
        SceneObjectFieldSchema fieldSchema = CreateFieldSchema();

        var sceneInn = new SceneId("scene.suzhou_inn");
        var sceneCave = new SceneId("scene.cave");
        var innDoor = new PlacementId("door_main");
        var caveLever = new PlacementId("lever_01");

        var storyStore = new StoryProgressStore(storySchema);
        Assert.True(storyStore.SetBool(new StoryProgressKey("ch1.met_elder"), true).IsSuccess);
        Assert.True(storyStore.SetInt32(new StoryProgressKey("ch1.stage"), 4).IsSuccess);

        var objectStore = new SceneObjectStateStore(fieldSchema);
        Assert.True(objectStore.SetBool(new ScenePlacementId(sceneInn, innDoor), SceneObjectStandardFields.IsUnlocked, true).IsSuccess);
        Assert.True(objectStore.SetInt32(new ScenePlacementId(sceneCave, caveLever), new SceneObjectFieldKey("LeverStep"), 3).IsSuccess);

        var savedSpawn = new ExplorationPlayerSpawn(4.5, 0.0, 9.25, ExplorationFacing.NorthWest, "inn_stairs");
        ExplorationSnapshot captured = ExplorationSnapshot.Capture(sceneInn, savedSpawn, storyStore, objectStore);
        string savedJson = ExplorationSnapshotJson.Encode(captured);

        // Mutate live session heavily to diverge from saved state.
        Assert.True(storyStore.SetBool(new StoryProgressKey("ch1.met_elder"), false).IsSuccess);
        Assert.True(storyStore.SetInt32(new StoryProgressKey("ch1.stage"), 9).IsSuccess);
        Assert.True(objectStore.SetBool(new ScenePlacementId(sceneInn, innDoor), SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(objectStore.SetBool(new ScenePlacementId(sceneCave, caveLever), new SceneObjectFieldKey("BridgeRaised"), true).IsSuccess);

        var hydrationController = new SceneHydrationController();
        var orchestrator = new GameEventOrchestrator();
        var coordinator = new ExplorationLoadCoordinator(orchestrator, storyStore, objectStore, hydrationController);

        FakeSceneHydrationTarget? reloadedHost = null;
        ExplorationLoadResult loadResult = coordinator.LoadFromJson(
            savedJson,
            id =>
            {
                reloadedHost = new FakeSceneHydrationTarget(id, [innDoor]);
                return reloadedHost;
            });

        Assert.True(loadResult.IsSuccess);
        Assert.NotNull(reloadedHost);
        Assert.Single(reloadedHost!.AppliedPatches);
        Assert.Equal(SceneHydrationState.Ready, hydrationController.State);
        Assert.Equal(SceneEntryReason.LoadSave, hydrationController.CurrentEntryReason);

        // Re-capture and re-encode produces byte-for-byte identical JSON!
        ExplorationSnapshot recaptured = ExplorationSnapshot.Capture(
            loadResult.LoadedSceneId,
            loadResult.LoadedPlayerSpawn,
            storyStore,
            objectStore);
        Assert.Equal(savedJson, ExplorationSnapshotJson.Encode(recaptured));
    }

    [Fact]
    public void Coordinator_GuardsAgainstReentrancyInvalidOptionsAndDuplicateParticipantIds()
    {
        var storyStore = new StoryProgressStore(CreateStorySchema());
        var objectStore = new SceneObjectStateStore(CreateFieldSchema());
        var hydrationController = new SceneHydrationController();
        var orchestrator = new GameEventOrchestrator();

        var coordinator = new ExplorationLoadCoordinator(orchestrator, storyStore, objectStore, hydrationController);

        ExplorationLoadResult? nestedResult = null;
        var reentrantParticipant = new ReentrantTestParticipant("reentrant", () =>
        {
            var innerSnap = new ExplorationSnapshot(
                new SceneId("scene.inner"),
                new ExplorationPlayerSpawn(0, 0, 0, ExplorationFacing.South),
                [],
                []);
            nestedResult = coordinator.LoadSnapshot(innerSnap, id => new FakeSceneHydrationTarget(id, []));
        });

        coordinator.RegisterParticipant(reentrantParticipant);
        Assert.Throws<ArgumentException>(() => coordinator.RegisterParticipant(reentrantParticipant));

        var outerSnap = new ExplorationSnapshot(
            new SceneId("scene.outer"),
            new ExplorationPlayerSpawn(0, 0, 0, ExplorationFacing.South),
            [],
            []);

        // Invalid options rejected fail-closed.
        ExplorationLoadResult badPolicy = coordinator.LoadSnapshot(
            outerSnap,
            id => new FakeSceneHydrationTarget(id, []),
            new ExplorationLoadOptions(UnknownPlacementPolicy: (UnknownPlacementPolicy)0));
        Assert.True(badPolicy.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.InvalidOptions, badPolicy.FailureCode);
        Assert.False(orchestrator.IsExplorationInputLocked);

        ExplorationLoadResult badLockSource = coordinator.LoadSnapshot(
            outerSnap,
            id => new FakeSceneHydrationTarget(id, []),
            new ExplorationLoadOptions(LoadLockSource: default(GrantSource)));
        Assert.True(badLockSource.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.InvalidOptions, badLockSource.FailureCode);

        // Re-entrant nested load fails closed without disrupting the outer load.
        ExplorationLoadResult outerResult = coordinator.LoadSnapshot(outerSnap, id => new FakeSceneHydrationTarget(id, []));
        Assert.True(outerResult.IsSuccess);
        Assert.NotNull(nestedResult);
        Assert.True(nestedResult!.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.ReentrancyDetected, nestedResult.FailureCode);
        Assert.False(coordinator.IsLoadInProgress);

        // Exposed collections are frozen.
        Assert.False(coordinator.Participants is List<IExplorationLoadParticipant>);
        Assert.Throws<NotSupportedException>(() => ((IList<IExplorationLoadParticipant>)coordinator.Participants).Clear());
    }

    [Fact]
    public void LoadFromJson_MapsDecodeFailureCodesSymmetricallyWithLoadSnapshot()
    {
        var storyStore = new StoryProgressStore(CreateStorySchema());
        var objectStore = new SceneObjectStateStore(CreateFieldSchema());
        var hydrationController = new SceneHydrationController();
        var orchestrator = new GameEventOrchestrator();
        var coordinator = new ExplorationLoadCoordinator(orchestrator, storyStore, objectStore, hydrationController);

        static FakeSceneHydrationTarget UnusedTarget(SceneId id) => new(id, []);

        // 1. Unsupported formatVersion -> UnsupportedFormatVersion
        ExplorationLoadResult versionFail = coordinator.LoadFromJson(
            "{\"formatVersion\":2,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}",
            UnusedTarget);
        Assert.True(versionFail.IsFailure);
        Assert.Equal(ExplorationLoadStage.LockAndPreflight, versionFail.FailureStage);
        Assert.Equal(ExplorationLoadFailureCode.UnsupportedFormatVersion, versionFail.FailureCode);
        Assert.All(versionFail.Diagnostics, static d => Assert.Equal(ExplorationLoadFailureCode.UnsupportedFormatVersion, d.Code));

        // 2. Schema violations (UnknownSchemaKey, SchemaTypeMismatch, ValueOutOfRange) -> SnapshotSchemaValidationFailed
        string unknownKeyJson =
            "{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.unknown_flag\":true},\"sceneObjects\":[]}";
        ExplorationLoadResult unknownKeyFail = coordinator.LoadFromJson(unknownKeyJson, UnusedTarget);
        Assert.True(unknownKeyFail.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.SnapshotSchemaValidationFailed, unknownKeyFail.FailureCode);
        Assert.All(unknownKeyFail.Diagnostics, static d => Assert.Equal(ExplorationLoadFailureCode.SnapshotSchemaValidationFailed, d.Code));

        string typeMismatchJson =
            "{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.stage\":true},\"sceneObjects\":[]}";
        ExplorationLoadResult typeMismatchFail = coordinator.LoadFromJson(typeMismatchJson, UnusedTarget);
        Assert.True(typeMismatchFail.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.SnapshotSchemaValidationFailed, typeMismatchFail.FailureCode);

        string outOfRangeJson =
            "{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.stage\":99},\"sceneObjects\":[]}";
        ExplorationLoadResult outOfRangeFail = coordinator.LoadFromJson(outOfRangeJson, UnusedTarget);
        Assert.True(outOfRangeFail.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.SnapshotSchemaValidationFailed, outOfRangeFail.FailureCode);

        // 3. Syntax / structural JSON errors -> JsonDecodeFailed
        ExplorationLoadResult syntaxFail = coordinator.LoadFromJson("{not-valid-json", UnusedTarget);
        Assert.True(syntaxFail.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.JsonDecodeFailed, syntaxFail.FailureCode);
        Assert.All(syntaxFail.Diagnostics, static d => Assert.Equal(ExplorationLoadFailureCode.JsonDecodeFailed, d.Code));

        ExplorationLoadResult missingFieldFail = coordinator.LoadFromJson(
            "{\"formatVersion\":1,\"currentSceneId\":\"scene.a\"}",
            UnusedTarget);
        Assert.True(missingFieldFail.IsFailure);
        Assert.Equal(ExplorationLoadFailureCode.JsonDecodeFailed, missingFieldFail.FailureCode);

        Assert.False(orchestrator.IsExplorationInputLocked);
    }

    private sealed class ReentrantTestParticipant : IExplorationLoadParticipant
    {
        private readonly Action _onPrepare;

        public ReentrantTestParticipant(string participantId, Action onPrepare)
        {
            ParticipantId = participantId;
            _onPrepare = onPrepare;
        }

        public string ParticipantId { get; }

        public ExplorationLoadParticipantPrepareResult PrepareRestore(ExplorationLoadContext context)
        {
            _onPrepare();
            return ExplorationLoadParticipantPrepareResult.Success(
                new ExplorationLoadPreparedActions(static () => { }, static () => { }));
        }
    }

    private sealed class FakeBusinessModule
    {
        private readonly List<string>? _timeline;

        public FakeBusinessModule(string participantId, string initialState, List<string>? timeline = null)
        {
            ParticipantId = participantId;
            State = initialState;
            _timeline = timeline;
        }

        public string ParticipantId { get; }

        public string State { get; private set; }

        public int CommitCount { get; private set; }

        public int RollbackCount { get; private set; }

        public IExplorationLoadParticipant CreateParticipant(
            string targetState,
            bool failPreflight = false,
            string? failureDetail = null,
            bool throwOnCommit = false,
            Action? assertLockedOnPrepareAndCommit = null)
            => new FakeParticipant(this, targetState, failPreflight, failureDetail, throwOnCommit, assertLockedOnPrepareAndCommit);

        private sealed class FakeParticipant : IExplorationLoadParticipant
        {
            private readonly FakeBusinessModule _owner;
            private readonly string _targetState;
            private readonly bool _failPreflight;
            private readonly string? _failureDetail;
            private readonly bool _throwOnCommit;
            private readonly Action? _assertLocked;

            public FakeParticipant(
                FakeBusinessModule owner,
                string targetState,
                bool failPreflight,
                string? failureDetail,
                bool throwOnCommit,
                Action? assertLocked)
            {
                _owner = owner;
                _targetState = targetState;
                _failPreflight = failPreflight;
                _failureDetail = failureDetail;
                _throwOnCommit = throwOnCommit;
                _assertLocked = assertLocked;
            }

            public string ParticipantId => _owner.ParticipantId;

            public ExplorationLoadParticipantPrepareResult PrepareRestore(ExplorationLoadContext context)
            {
                _assertLocked?.Invoke();
                _owner._timeline?.Add($"prepare:{ParticipantId}");

                if (_failPreflight)
                {
                    return ExplorationLoadParticipantPrepareResult.Failure(
                        _failureDetail ?? $"Preflight failed for {ParticipantId}.",
                        "FAKE_PREFLIGHT_ERROR");
                }

                string previousState = _owner.State;
                return ExplorationLoadParticipantPrepareResult.Success(new ExplorationLoadPreparedActions(
                    commit: () =>
                    {
                        _assertLocked?.Invoke();
                        _owner._timeline?.Add($"commit:{ParticipantId}");
                        if (_throwOnCommit)
                        {
                            throw new InvalidOperationException($"Simulated commit failure in {ParticipantId}.");
                        }

                        _owner.State = _targetState;
                        _owner.CommitCount++;
                    },
                    rollback: () =>
                    {
                        _owner._timeline?.Add($"rollback:{ParticipantId}");
                        _owner.State = previousState;
                        _owner.RollbackCount++;
                    }));
            }
        }
    }
}
