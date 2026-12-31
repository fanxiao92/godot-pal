using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Scenario 5 headless verification inside a real Godot <see cref="SceneTree"/> with live 2D physics:
/// whole-stage unload <see cref="InteractionSystem.Clear"/> cleanup (for both externally injected long-lived
/// and lazily created self-owned <see cref="InteractionSystem"/> instances), sensor overlap &amp; signal cleanup,
/// stale callback invalidation with zero side effects, spawn-overlap rebuild without false triggers,
/// monotonic cross-rebuild handle non-collision, and explicit <see cref="SceneInteractionHost.UnloadCleanup"/> idempotency.
/// </summary>
public sealed class InteractionUnloadRebuildVerificationScenario : IDemoVerificationScenario
{
    public string Name => "interaction-unload-and-rebuild-safety";

    public async Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        string? injectedError = await VerifyInjectedLongLivedUnloadAndRebuildAsync(context);
        if (injectedError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, injectedError);
        }

        string? selfOwnedError = await VerifyLazySelfOwnedHostUnloadAsync(context);
        if (selfOwnedError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, selfOwnedError);
        }

        return DemoVerificationOutcome.Pass(
            Name,
            "Whole-stage unload Clear(), sensor overlap/signal release, stale callback rejection, spawn-overlap rebuild non-triggering, monotonic handle non-collision, idempotent UnloadCleanup, and lazy self-owned host teardown verified.");
    }

    private static async Task<string?> VerifyInjectedLongLivedUnloadAndRebuildAsync(DemoVerificationContext context)
    {
        var sharedSystem = new InteractionSystem();
        var playerId = new InteractorId("demo.s5.player");
        var padId = new InteractableId("demo.s5.spawn_pad");
        var shrineId = new InteractableId("demo.s5.shrine");
        var externalId = new InteractableId("demo.s5.external_overlay");

        // Build Stage 1 with injected long-lived InteractionSystem and player spawning on Contact pad.
        StageInstance stage1 = CreateStage("Stage1", sharedSystem, padId.Value, shrineId.Value);
        context.ScenarioRoot.AddChild(stage1.Root);
        await context.WaitProcessFramesAsync(1);

        if (!ReferenceEquals(stage1.Host.System, sharedSystem) || stage1.Host.RegisteredNodeCount != 3)
        {
            return $"Stage 1 did not bind injected InteractionSystem and register 3 nodes (count={stage1.Host.RegisteredNodeCount}).";
        }

        // Also register an external (non-scene-node) interactable directly on sharedSystem to prove host unload calls Clear().
        var externalSpec = new InteractableSpec(
            externalId,
            [new InteractionOptionSpec(new InteractionOptionId("trigger"), InteractionTriggerSources.Manual, Priority: 5, CompletionMode: InteractionCompletionMode.Immediate)],
            defaultOptionId: new InteractionOptionId("trigger"));
        if (!sharedSystem.RegisterInteractable(externalSpec).IsSuccess)
        {
            return "Failed to register external overlay interactable on shared InteractionSystem.";
        }

        // Attach sensor without manual DetachSensor/Dispose before stage1 unload to verify host teardown releases bindings.
        var sensor1 = new DualArea2DInteractionSensorAdapter(stage1.Host, stage1.SensorRig);
        stage1.Host.AttachSensor(sensor1);
        await context.WaitPhysicsFramesAsync(3);

        if (sensor1.RawContactOverlapCount != 1 || sensor1.RawManualOverlapCount != 2)
        {
            return $"Stage 1 expected raw overlaps (contact=1, manual=2), got contact={sensor1.RawContactOverlapCount}, manual={sensor1.RawManualOverlapCount}.";
        }

        // Sync both channels and create an Active External session (Contact) + a Pending request (Manual).
        SceneInteractionSyncResult contactSync1 = stage1.Host.SyncSelection(playerId, InteractionSource.Contact, sensor1);
        SceneInteractionSyncResult manualSync1 = stage1.Host.SyncSelection(playerId, InteractionSource.Manual, sensor1);
        if (!contactSync1.SelectionResult.IsSuccess
            || contactSync1.SelectionResult.Value?.FocusedInteractableId != padId
            || !manualSync1.SelectionResult.IsSuccess
            || manualSync1.SelectionResult.Value?.FocusedInteractableId != shrineId)
        {
            return "Stage 1 failed to focus both Contact pad and Manual shrine.";
        }

        InteractionRequestResult contactReq1 = stage1.Host.RequestFocusedInteraction(playerId, InteractionSource.Contact);
        if (!contactReq1.IsSuccess || !contactReq1.RequestId.IsValid)
        {
            return $"Stage 1 Contact RequestFocusedInteraction failed: {contactReq1.FailureReason}.";
        }

        InteractionResult<InteractionSession> approve1 = sharedSystem.ApproveRequest(contactReq1.RequestId);
        if (!approve1.IsSuccess || approve1.Value is null || approve1.Value.Status != InteractionSessionStatus.Active)
        {
            return $"Stage 1 ApproveRequest failed to start Active External session: {approve1.FailureReason}.";
        }

        InteractionSessionId oldSessionId = approve1.Value.SessionId;

        InteractionRequestResult manualReq1 = stage1.Host.RequestFocusedInteraction(playerId, InteractionSource.Manual);
        if (!manualReq1.IsSuccess || !manualReq1.RequestId.IsValid)
        {
            return $"Stage 1 Manual RequestFocusedInteraction failed: {manualReq1.FailureReason}.";
        }

        InteractionRequestId oldPendingRequestId = manualReq1.RequestId;

        var unloadRequestEvents = new List<InteractionRequestChangedEvent>();
        var unloadSessionEvents = new List<InteractionSessionChangedEvent>();
        var unloadSelectionEvents = new List<InteractionSelectionChangedEvent>();

        using (sharedSystem.SubscribeRequestChanged(unloadRequestEvents.Add))
        using (sharedSystem.SubscribeSessionChanged(unloadSessionEvents.Add))
        using (sharedSystem.SubscribeSelectionChanged(unloadSelectionEvents.Add))
        {
            stage1.Root.QueueFree();
            await context.WaitProcessFramesAsync(1);
        }

        if (sharedSystem.RegisteredInteractableCount != 0
            || sharedSystem.IsRegistered(externalId)
            || sharedSystem.PendingRequestCount != 0
            || sharedSystem.ActiveSessionCount != 0
            || sharedSystem.GetSelection(playerId, InteractionSource.Contact).HasFocus
            || sharedSystem.GetSelection(playerId, InteractionSource.Manual).HasFocus)
        {
            return $"Stage 1 QueueFree did not call InteractionSystem.Clear() cleanly (registered={sharedSystem.RegisteredInteractableCount}, externalAlive={sharedSystem.IsRegistered(externalId)}, pending={sharedSystem.PendingRequestCount}, active={sharedSystem.ActiveSessionCount}).";
        }

        if (!unloadSessionEvents.Any(e => e.Session.SessionId == oldSessionId && e.CurrentStatus == InteractionSessionStatus.Invalidated)
            || !unloadRequestEvents.Any(e => e.Request.RequestId == oldPendingRequestId && e.CurrentStatus == InteractionRequestStatus.Invalidated))
        {
            return $"Stage 1 unload did not emit Invalidated events for surviving Active session and Pending request (sessionEvents={unloadSessionEvents.Count}, requestEvents={unloadRequestEvents.Count}).";
        }

        if (unloadSelectionEvents.Any(e => e.Current.HasFocus))
        {
            return "Stage 1 whole-stage unload emitted a transient non-empty fallback focus event while tearing down.";
        }

        if (sensor1.RawContactOverlapCount != 0 || sensor1.RawManualOverlapCount != 0 || !sensor1.IsDisposed)
        {
            return $"Stage 1 unload left residual sensor overlaps or active signal bindings (contact={sensor1.RawContactOverlapCount}, manual={sensor1.RawManualOverlapCount}, disposed={sensor1.IsDisposed}).";
        }

        // Stale callbacks immediately after unload must fail with zero side effects.
        int staleCallbackEvents = 0;
        using (sharedSystem.SubscribeSessionChanged(_ => staleCallbackEvents++))
        using (sharedSystem.SubscribeRequestChanged(_ => staleCallbackEvents++))
        {
            if (sharedSystem.CompleteSession(oldSessionId).IsSuccess
                || sharedSystem.CancelSession(oldSessionId).IsSuccess
                || sharedSystem.ApproveRequest(oldPendingRequestId).IsSuccess
                || staleCallbackEvents != 0)
            {
                return $"Stale callbacks after Stage 1 unload unexpectedly succeeded or emitted events (events={staleCallbackEvents}).";
            }
        }

        // Rebuild Stage 2 with the exact same long-lived InteractionSystem; player spawns directly overlapping Contact pad!
        int rebuildSelectionEvents = 0;
        int rebuildRequestEvents = 0;
        int rebuildSessionEvents = 0;
        StageInstance stage2 = CreateStage("Stage2", sharedSystem, padId.Value, shrineId.Value);
        DualArea2DInteractionSensorAdapter sensor2;

        using (sharedSystem.SubscribeSelectionChanged(_ => rebuildSelectionEvents++))
        using (sharedSystem.SubscribeRequestChanged(_ => rebuildRequestEvents++))
        using (sharedSystem.SubscribeSessionChanged(_ => rebuildSessionEvents++))
        {
            context.ScenarioRoot.AddChild(stage2.Root);
            sensor2 = new DualArea2DInteractionSensorAdapter(stage2.Host, stage2.SensorRig);
            stage2.Host.AttachSensor(sensor2);
            await context.WaitPhysicsFramesAsync(4);
        }

        if (stage2.Host.RegisteredNodeCount != 3)
        {
            return $"Stage 2 rebuild expected 3 registered nodes, got {stage2.Host.RegisteredNodeCount}.";
        }

        if (sensor2.RawContactOverlapCount != 1)
        {
            return $"Stage 2 rebuild expected spawn Contact overlap to populate sensor raw set (rawContact={sensor2.RawContactOverlapCount}).";
        }

        if (rebuildSelectionEvents != 0
            || rebuildRequestEvents != 0
            || rebuildSessionEvents != 0
            || sharedSystem.GetSelection(playerId, InteractionSource.Contact).HasFocus
            || sharedSystem.GetSelection(playerId, InteractionSource.Manual).HasFocus
            || sharedSystem.PendingRequestCount != 0
            || sharedSystem.ActiveSessionCount != 0)
        {
            return $"Stage 2 rebuild with spawn Contact overlap falsely triggered selection/request/session (sel={rebuildSelectionEvents}, req={rebuildRequestEvents}, sess={rebuildSessionEvents}).";
        }

        // Explicit check after rebuild must immediately hit the overlapping Contact pad.
        SceneInteractionSyncResult contactSync2 = stage2.Host.SyncSelection(playerId, InteractionSource.Contact, sensor2);
        if (!contactSync2.SelectionResult.IsSuccess
            || contactSync2.SelectionResult.Value is null
            || contactSync2.SelectionResult.Value.FocusedInteractableId != padId
            || contactSync2.SelectionResult.Value.DefaultOption?.OptionId != new InteractionOptionId("step_ritual"))
        {
            return $"Stage 2 explicit Contact SyncSelection did not hit overlapping '{padId}' (focus={contactSync2.SelectionResult.Value?.FocusedInteractableId?.Value ?? "none"}).";
        }

        string? parityError = InteractionVerificationSceneHelper.AssertPureDotNetParity(
            [stage2.ContactPad, stage2.Shrine, stage2.ShrineBackup],
            playerId,
            InteractionSource.Contact,
            contactSync2.SubmittedCandidates,
            contactSync2.SelectionResult.Value);
        if (parityError is not null)
        {
            return $"Stage 2 {parityError}";
        }

        // Start a new External session on Stage 2 and verify monotonic handles + stale callback cannot close live session!
        InteractionRequestResult contactReq2 = stage2.Host.RequestFocusedInteraction(playerId, InteractionSource.Contact);
        if (!contactReq2.IsSuccess
            || !contactReq2.RequestId.IsValid
            || contactReq2.RequestId.Value <= oldPendingRequestId.Value)
        {
            return $"Stage 2 request handle did not advance monotonically (new={contactReq2.RequestId.Value}, old={oldPendingRequestId.Value}).";
        }

        InteractionResult<InteractionSession> approve2 = sharedSystem.ApproveRequest(contactReq2.RequestId);
        if (!approve2.IsSuccess
            || approve2.Value is null
            || approve2.Value.Status != InteractionSessionStatus.Active
            || approve2.Value.SessionId.Value <= oldSessionId.Value)
        {
            return $"Stage 2 session handle did not advance monotonically without collision (new={approve2.Value?.SessionId.Value ?? 0}, old={oldSessionId.Value}).";
        }

        InteractionSessionId newSessionId = approve2.Value.SessionId;
        int staleAgainstLiveEvents = 0;
        using (sharedSystem.SubscribeSessionChanged(_ => staleAgainstLiveEvents++))
        {
            InteractionResult<InteractionSession> staleComplete = sharedSystem.CompleteSession(oldSessionId);
            InteractionResult<InteractionSession> staleCancel = sharedSystem.CancelSession(oldSessionId);
            if (staleComplete.IsSuccess || staleCancel.IsSuccess || staleAgainstLiveEvents != 0)
            {
                return $"Stale Stage 1 callback unexpectedly succeeded or emitted events against live Stage 2 session (complete={staleComplete.IsSuccess}, cancel={staleCancel.IsSuccess}, events={staleAgainstLiveEvents}).";
            }
        }

        if (sharedSystem.ActiveSessionCount != 1
            || !sharedSystem.TryGetSession(newSessionId, out InteractionSession? liveSession2)
            || liveSession2.Status != InteractionSessionStatus.Active)
        {
            return "Stale Stage 1 callback corrupted or closed Stage 2 live External session.";
        }

        InteractionResult<InteractionSession> complete2 = sharedSystem.CompleteSession(newSessionId);
        if (!complete2.IsSuccess || complete2.Value?.Status != InteractionSessionStatus.Completed || sharedSystem.ActiveSessionCount != 0)
        {
            return $"Stage 2 live External session failed to complete cleanly: {complete2.FailureReason}.";
        }

        // Verify explicit UnloadCleanup() is idempotent and protects same-frame Stage 3 rebuild against deferred _ExitTree().
        stage2.Host.UnloadCleanup();
        int secondCleanupEvents = 0;
        using (sharedSystem.SubscribeSelectionChanged(_ => secondCleanupEvents++))
        using (sharedSystem.SubscribeRequestChanged(_ => secondCleanupEvents++))
        using (sharedSystem.SubscribeSessionChanged(_ => secondCleanupEvents++))
        {
            stage2.Host.UnloadCleanup();
        }

        if (secondCleanupEvents != 0
            || !sensor2.IsDisposed
            || stage2.Host.RegisteredNodeCount != 0
            || sharedSystem.RegisteredInteractableCount != 0)
        {
            return $"Explicit UnloadCleanup() was not idempotent or failed to release sensor2 (events={secondCleanupEvents}, disposed={sensor2.IsDisposed}).";
        }

        stage2.Root.QueueFree();
        StageInstance stage3 = CreateStage("Stage3SameFrame", sharedSystem, padId.Value, shrineId.Value);
        context.ScenarioRoot.AddChild(stage3.Root);
        await context.WaitProcessFramesAsync(2);

        if (stage3.Host.RegisteredNodeCount != 3
            || sharedSystem.RegisteredInteractableCount != 3
            || !sharedSystem.IsRegistered(padId))
        {
            return $"Deferred _ExitTree() of already-unloaded Stage 2 clobbered same-frame Stage 3 registrations (host={stage3.Host.RegisteredNodeCount}, system={sharedSystem.RegisteredInteractableCount}).";
        }

        stage3.Root.QueueFree();
        await context.WaitProcessFramesAsync(1);
        if (sharedSystem.RegisteredInteractableCount != 0)
        {
            return "Stage 3 unload left residual registrations in shared InteractionSystem.";
        }

        return null;
    }

    private static async Task<string?> VerifyLazySelfOwnedHostUnloadAsync(DemoVerificationContext context)
    {
        var playerId = new InteractorId("demo.s5.local_player");
        var padId = new InteractableId("demo.s5.local_pad");
        var shrineId = new InteractableId("demo.s5.local_shrine");

        // Do NOT call SetInteractionSystem; verify default lazy self-owned InteractionSystem mode.
        StageInstance localStage = CreateStage("LocalSelfOwnedStage", injectedSystem: null, padId.Value, shrineId.Value);
        context.ScenarioRoot.AddChild(localStage.Root);
        await context.WaitProcessFramesAsync(1);

        InteractionSystem selfOwnedSystem = localStage.Host.System;
        if (localStage.Host.RegisteredNodeCount != 3 || selfOwnedSystem.RegisteredInteractableCount != 3)
        {
            return $"Lazy self-owned host did not register 3 nodes (host={localStage.Host.RegisteredNodeCount}, system={selfOwnedSystem.RegisteredInteractableCount}).";
        }

        var localSensor = new DualArea2DInteractionSensorAdapter(localStage.Host, localStage.SensorRig);
        localStage.Host.AttachSensor(localSensor);
        await context.WaitPhysicsFramesAsync(3);

        SceneInteractionSyncResult sync = localStage.Host.SyncSelection(playerId, InteractionSource.Contact, localSensor);
        if (!sync.SelectionResult.IsSuccess || sync.SelectionResult.Value?.FocusedInteractableId != padId)
        {
            return "Lazy self-owned host failed to focus overlapping Contact pad.";
        }

        InteractionRequestResult req = localStage.Host.RequestFocusedInteraction(playerId, InteractionSource.Contact);
        InteractionResult<InteractionSession> approve = req.IsSuccess
            ? selfOwnedSystem.ApproveRequest(req.RequestId)
            : InteractionResult<InteractionSession>.Failure(req.FailureReason, req.Message);
        if (!approve.IsSuccess || approve.Value is null || approve.Value.Status != InteractionSessionStatus.Active)
        {
            return "Lazy self-owned host failed to start Active External session.";
        }

        InteractionSessionId localSessionId = approve.Value.SessionId;
        var invalidations = new List<InteractionSessionChangedEvent>();

        using (selfOwnedSystem.SubscribeSessionChanged(evt =>
        {
            if (evt.CurrentStatus == InteractionSessionStatus.Invalidated)
            {
                invalidations.Add(evt);
            }
        }))
        {
            localStage.Root.QueueFree();
            await context.WaitProcessFramesAsync(1);
        }

        if (selfOwnedSystem.RegisteredInteractableCount != 0
            || selfOwnedSystem.ActiveSessionCount != 0
            || selfOwnedSystem.GetSelection(playerId, InteractionSource.Contact).HasFocus
            || invalidations.Count != 1
            || invalidations[0].Session.SessionId != localSessionId
            || selfOwnedSystem.CompleteSession(localSessionId).IsSuccess
            || selfOwnedSystem.CancelSession(localSessionId).IsSuccess
            || localSensor.RawContactOverlapCount != 0
            || localSensor.RawManualOverlapCount != 0
            || !localSensor.IsDisposed)
        {
            return $"Lazy self-owned host unload did not cleanly Clear() system and release sensor bindings (registered={selfOwnedSystem.RegisteredInteractableCount}, active={selfOwnedSystem.ActiveSessionCount}, invalidations={invalidations.Count}, disposed={localSensor.IsDisposed}).";
        }

        return null;
    }

    private static StageInstance CreateStage(
        string stageName,
        InteractionSystem? injectedSystem,
        string padId,
        string shrineId)
    {
        var root = new Node2D { Name = stageName };
        var host = new SceneInteractionHost
        {
            Name = "InteractionHost",
            AutoScanOnReady = true,
        };
        if (injectedSystem is not null)
        {
            host.SetInteractionSystem(injectedSystem);
        }

        root.AddChild(host);

        var stage = new Node2D { Name = "Stage" };
        host.AddChild(stage);

        SceneInteractableNode contactPad = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "SpawnContactPad",
            interactableId: padId,
            defaultOptionId: "step_ritual",
            candidatePriority: 20,
            position: Vector2.Zero,
            triggerRadius: 16f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "step_ritual",
                    InteractionTriggerSources.Contact,
                    priority: 20,
                    InteractionCompletionMode.External),
            ]);
        stage.AddChild(contactPad);

        SceneInteractableNode shrine = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "ManualShrine",
            interactableId: shrineId,
            defaultOptionId: "pray",
            candidatePriority: 15,
            position: new Vector2(48f, 0f),
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "pray",
                    InteractionTriggerSources.Manual,
                    priority: 15,
                    InteractionCompletionMode.External),
            ]);
        stage.AddChild(shrine);

        SceneInteractableNode shrineBackup = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "ManualShrineBackup",
            interactableId: $"{shrineId}_backup",
            defaultOptionId: "inspect",
            candidatePriority: 5,
            position: new Vector2(48f, 0f),
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "inspect",
                    InteractionTriggerSources.Manual,
                    priority: 5,
                    InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(shrineBackup);

        var player = new Node2D
        {
            Name = "Player",
            Position = Vector2.Zero,
        };
        var sensorRig = new DualZoneInteractionSensor2D
        {
            Name = "DualZoneSensor",
            ContactRadius = 16f,
            ManualRadius = 24f,
            ManualOffsetDistance = 48f,
            FacingDirection = Vector2.Right,
        };
        player.AddChild(sensorRig);
        stage.AddChild(player);

        return new StageInstance(root, host, contactPad, shrine, shrineBackup, sensorRig);
    }

    private readonly record struct StageInstance(
        Node2D Root,
        SceneInteractionHost Host,
        SceneInteractableNode ContactPad,
        SceneInteractableNode Shrine,
        SceneInteractableNode ShrineBackup,
        DualZoneInteractionSensor2D SensorRig);
}
