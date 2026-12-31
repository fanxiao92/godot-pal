using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Scenario 4 headless verification inside a real Godot <see cref="SceneTree"/> with live 2D physics:
/// dynamic single-node runtime lifecycle covering <see cref="Node.QueueFree"/> removal while a focused
/// target holds a <see cref="InteractionRequestStatus.Pending"/> request or an
/// <see cref="InteractionSessionStatus.Active"/> <see cref="InteractionCompletionMode.External"/> session,
/// immediate unregistration and sensor overlap eviction, immediate invalidation, automatic focus fallback
/// to remaining candidates, and dynamic runtime re-instantiation auto-registration with fault tolerance.
/// </summary>
public sealed class InteractionNodeLifecycleVerificationScenario : IDemoVerificationScenario
{
    public string Name => "interaction-node-lifecycle-and-reregistration";

    public async Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var playerId = new InteractorId("demo.s4.player");
        var primaryId = new InteractableId("demo.s4.primary");
        var fallbackId = new InteractableId("demo.s4.fallback");
        var talkOptionId = new InteractionOptionId("talk");
        var examineOptionId = new InteractionOptionId("examine");

        var host = new SceneInteractionHost
        {
            Name = "Scenario4Host",
            AutoScanOnReady = true,
        };

        var stage = new Node2D { Name = "Stage" };
        host.AddChild(stage);

        var targetPosition = new Vector2(48f, 0f);
        SceneInteractableNode primaryInitial = CreatePrimaryNode("PrimaryInitial", primaryId.Value, targetPosition);
        SceneInteractableNode fallbackNode = CreateFallbackNode("FallbackTarget", fallbackId.Value, targetPosition);
        stage.AddChild(primaryInitial);
        stage.AddChild(fallbackNode);

        var player = new Node2D
        {
            Name = "Player",
            Position = Vector2.Zero,
        };
        var sensorRig = new DualZoneInteractionSensor2D
        {
            Name = "DualZoneSensor",
            ContactRadius = 14f,
            ManualRadius = 24f,
            ManualOffsetDistance = 48f,
            FacingDirection = Vector2.Right,
        };
        player.AddChild(sensorRig);
        stage.AddChild(player);

        context.ScenarioRoot.AddChild(host);
        await context.WaitProcessFramesAsync(1);

        if (host.RegisteredNodeCount != 2
            || !host.IsNodeRegistered(primaryInitial)
            || !host.IsNodeRegistered(fallbackNode))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Initial AutoScanOnReady expected 2 registered nodes, got count={host.RegisteredNodeCount}.");
        }

        using var sensor = new DualArea2DInteractionSensorAdapter(host, sensorRig);
        host.AttachSensor(sensor);
        await context.WaitPhysicsFramesAsync(3);

        if (sensor.RawManualOverlapCount != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected 2 raw manual overlaps before Part A, got {sensor.RawManualOverlapCount}.");
        }

        // Part A: QueueFree while focused object holds a Pending request.
        SceneInteractionSyncResult initialSync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
        if (!initialSync.SelectionResult.IsSuccess
            || initialSync.SelectionResult.Value?.FocusedInteractableId != primaryId
            || initialSync.SelectionResult.Value.Candidates.Count != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part A initial SyncSelection expected focus '{primaryId}' with 2 candidates, got '{initialSync.SelectionResult.Value?.FocusedInteractableId?.Value ?? "none"}' (count={initialSync.SelectionResult.Value?.Candidates.Count ?? 0}).");
        }

        InteractionRequestResult pendingRequestResult = host.RequestFocusedInteraction(playerId, InteractionSource.Manual);
        if (!pendingRequestResult.IsSuccess
            || !pendingRequestResult.RequestId.IsValid
            || host.System.PendingRequestCount != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part A RequestFocusedInteraction failed: {pendingRequestResult.FailureReason}.");
        }

        InteractionRequestId pendingRequestId = pendingRequestResult.RequestId;
        var partARequestInvalidations = new List<InteractionRequestChangedEvent>();
        var partASelectionEvents = new List<InteractionSelectionChangedEvent>();

        using (host.System.SubscribeRequestChanged(evt =>
        {
            if (evt.CurrentStatus == InteractionRequestStatus.Invalidated)
            {
                partARequestInvalidations.Add(evt);
            }
        }))
        using (host.System.SubscribeSelectionChanged(partASelectionEvents.Add))
        {
            primaryInitial.QueueFree();
            await context.WaitProcessFramesAsync(1);
        }

        if (host.IsNodeRegistered(primaryInitial)
            || host.System.IsRegistered(primaryId)
            || host.RegisteredNodeCount != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part A QueueFree did not automatically unregister primary node (registeredCount={host.RegisteredNodeCount}).");
        }

        if (sensor.RawManualOverlapCount != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part A QueueFree did not immediately evict removed node from sensor raw overlaps (rawManual={sensor.RawManualOverlapCount}).");
        }

        if (!host.System.TryGetRequest(pendingRequestId, out InteractionRequest? invalidatedRequest)
            || invalidatedRequest.Status != InteractionRequestStatus.Invalidated
            || host.System.PendingRequestCount != 0
            || partARequestInvalidations.Count != 1
            || partARequestInvalidations[0].Request.RequestId != pendingRequestId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part A pending request was not immediately invalidated on QueueFree (status={invalidatedRequest?.Status}, pendingCount={host.System.PendingRequestCount}, events={partARequestInvalidations.Count}).");
        }

        InteractionResult<InteractionSession> staleApprove = host.System.ApproveRequest(pendingRequestId);
        if (staleApprove.IsSuccess)
        {
            return DemoVerificationOutcome.Fail(Name, "Part A ApproveRequest unexpectedly succeeded for invalidated pending request.");
        }

        InteractionSelectionSnapshot partAFallbackSnap = host.System.GetSelection(playerId, InteractionSource.Manual);
        if (!partAFallbackSnap.HasFocus
            || partAFallbackSnap.FocusedInteractableId != fallbackId
            || partAFallbackSnap.DefaultOption?.OptionId != examineOptionId
            || partASelectionEvents.Count == 0
            || partASelectionEvents[^1].Current.FocusedInteractableId != fallbackId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part A focus did not automatically fall back to '{fallbackId}' on QueueFree (focus={partAFallbackSnap.FocusedInteractableId?.Value ?? "none"}, selEvents={partASelectionEvents.Count}).");
        }

        SceneInteractionSyncResult postPartASync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
        if (!postPartASync.SelectionResult.IsSuccess
            || postPartASync.SubmittedCandidates.Count != 1
            || postPartASync.SubmittedCandidates[0].InteractableId != fallbackId
            || postPartASync.SelectionResult.Value?.FocusedInteractableId != fallbackId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part A post-removal SyncSelection did not keep sole candidate '{fallbackId}' (submitted={postPartASync.SubmittedCandidates.Count}).");
        }

        // Part B: Dynamic runtime re-instantiation must auto-register on ready without ScanAndRegisterScene,
        // while still preserving fault tolerance and non-overwriting duplicate ID protection.
        SceneInteractableNode primaryReborn = CreatePrimaryNode("PrimaryReborn", primaryId.Value, targetPosition);
        stage.AddChild(primaryReborn);
        await context.WaitProcessFramesAsync(1);

        if (!host.IsNodeRegistered(primaryReborn)
            || !host.System.IsRegistered(primaryId)
            || host.RegisteredNodeCount != 2
            || !host.TryGetRegisteredNode(primaryId, out SceneInteractableNode? registeredReborn)
            || !ReferenceEquals(registeredReborn, primaryReborn))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part B dynamically added SceneInteractableNode did not auto-register on ready (registeredCount={host.RegisteredNodeCount}, isRegistered={host.IsNodeRegistered(primaryReborn)}).");
        }

        // Dynamic fault tolerance: adding a duplicate-ID peer and an invalid-spec node at runtime must not throw or overwrite primaryReborn.
        SceneInteractableNode dynamicDuplicate = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "DynamicDuplicatePrimary",
            interactableId: primaryId.Value.ToUpperInvariant(),
            defaultOptionId: "override_action",
            candidatePriority: 999,
            position: new Vector2(400f, 0f),
            triggerRadius: 10f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "override_action",
                    InteractionTriggerSources.Manual,
                    priority: 99,
                    InteractionCompletionMode.Immediate),
            ]);
        SceneInteractableNode dynamicInvalid = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "DynamicInvalidNode",
            interactableId: "demo.s4.invalid_dynamic",
            defaultOptionId: "missing_option",
            candidatePriority: 50,
            position: new Vector2(450f, 0f),
            triggerRadius: 10f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "valid_action",
                    InteractionTriggerSources.Manual,
                    priority: 5,
                    InteractionCompletionMode.Immediate),
            ]);

        stage.AddChild(dynamicDuplicate);
        stage.AddChild(dynamicInvalid);
        await context.WaitProcessFramesAsync(1);

        if (host.IsNodeRegistered(dynamicDuplicate)
            || host.IsNodeRegistered(dynamicInvalid)
            || host.RegisteredNodeCount != 2
            || !host.TryGetRegisteredNode(primaryId, out SceneInteractableNode? stillReborn)
            || !ReferenceEquals(stillReborn, primaryReborn)
            || host.LastValidationReport.IsValid)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part B dynamic invalid/duplicate nodes violated fault tolerance or overwrote primaryReborn (registeredCount={host.RegisteredNodeCount}, reportValid={host.LastValidationReport.IsValid}).");
        }

        dynamicDuplicate.QueueFree();
        dynamicInvalid.QueueFree();
        await context.WaitProcessFramesAsync(1);

        if (!host.LastValidationReport.IsValid || host.RegisteredNodeCount != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part B validation report did not recover after freeing bad dynamic nodes (errors={host.LastValidationReport.ErrorCount}, registered={host.RegisteredNodeCount}).");
        }

        // Advance physics frames for PrimaryReborn overlap and verify pull boundary is still respected before explicit sync.
        await context.WaitPhysicsFramesAsync(3);
        if (sensor.RawManualOverlapCount != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part B expected 2 raw manual overlaps after PrimaryReborn physics frames, got {sensor.RawManualOverlapCount}.");
        }

        if (host.System.GetSelection(playerId, InteractionSource.Manual).FocusedInteractableId != fallbackId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                "Part B pull boundary violated: dynamic re-instantiation/physics overlap switched focus before explicit SyncSelection.");
        }

        SceneInteractionSyncResult rebornSync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
        if (!rebornSync.SelectionResult.IsSuccess
            || rebornSync.SelectionResult.Value?.FocusedInteractableId != primaryId
            || rebornSync.SelectionResult.Value.DefaultOption?.OptionId != talkOptionId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part B explicit SyncSelection did not hit re-instantiated '{primaryId}' (focus={rebornSync.SelectionResult.Value?.FocusedInteractableId?.Value ?? "none"}).");
        }

        string? rebornParityError = InteractionVerificationSceneHelper.AssertPureDotNetParity(
            [fallbackNode, primaryReborn],
            playerId,
            InteractionSource.Manual,
            rebornSync.SubmittedCandidates,
            rebornSync.SelectionResult.Value);
        if (rebornParityError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, $"Part B {rebornParityError}");
        }

        // Part C: QueueFree while focused object holds an Active External session.
        InteractionRequestResult activeReqResult = host.RequestFocusedInteraction(playerId, InteractionSource.Manual);
        if (!activeReqResult.IsSuccess || !activeReqResult.RequestId.IsValid)
        {
            return DemoVerificationOutcome.Fail(Name, $"Part C RequestFocusedInteraction failed: {activeReqResult.FailureReason}.");
        }

        InteractionResult<InteractionSession> approveActive = host.System.ApproveRequest(activeReqResult.RequestId);
        if (!approveActive.IsSuccess
            || approveActive.Value is null
            || approveActive.Value.Status != InteractionSessionStatus.Active
            || host.System.ActiveSessionCount != 1)
        {
            return DemoVerificationOutcome.Fail(Name, $"Part C ApproveRequest failed to start Active External session: {approveActive.FailureReason}.");
        }

        InteractionSessionId activeSessionId = approveActive.Value.SessionId;
        var partCSessionInvalidations = new List<InteractionSessionChangedEvent>();
        var partCSelectionEvents = new List<InteractionSelectionChangedEvent>();

        using (host.System.SubscribeSessionChanged(evt =>
        {
            if (evt.CurrentStatus == InteractionSessionStatus.Invalidated)
            {
                partCSessionInvalidations.Add(evt);
            }
        }))
        using (host.System.SubscribeSelectionChanged(partCSelectionEvents.Add))
        {
            primaryReborn.QueueFree();
            await context.WaitProcessFramesAsync(1);
        }

        if (host.IsNodeRegistered(primaryReborn)
            || host.System.IsRegistered(primaryId)
            || host.RegisteredNodeCount != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part C QueueFree did not unregister primaryReborn (registeredCount={host.RegisteredNodeCount}).");
        }

        if (sensor.RawManualOverlapCount != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part C QueueFree did not immediately evict removed node from sensor overlaps (rawManual={sensor.RawManualOverlapCount}).");
        }

        if (!host.System.TryGetSession(activeSessionId, out InteractionSession? invalidatedSession)
            || invalidatedSession.Status != InteractionSessionStatus.Invalidated
            || host.System.ActiveSessionCount != 0
            || partCSessionInvalidations.Count != 1
            || partCSessionInvalidations[0].Session.SessionId != activeSessionId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part C active session was not immediately invalidated on QueueFree (status={invalidatedSession?.Status}, activeCount={host.System.ActiveSessionCount}, events={partCSessionInvalidations.Count}).");
        }

        if (host.System.CompleteSession(activeSessionId).IsSuccess
            || host.System.CancelSession(activeSessionId).IsSuccess)
        {
            return DemoVerificationOutcome.Fail(Name, "Part C stale CompleteSession/CancelSession unexpectedly succeeded after QueueFree invalidation.");
        }

        InteractionSelectionSnapshot partCFallbackSnap = host.System.GetSelection(playerId, InteractionSource.Manual);
        if (!partCFallbackSnap.HasFocus
            || partCFallbackSnap.FocusedInteractableId != fallbackId
            || partCSelectionEvents.Count == 0
            || partCSelectionEvents[^1].Current.FocusedInteractableId != fallbackId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Part C focus did not automatically fall back to '{fallbackId}' after Active session target QueueFree (focus={partCFallbackSnap.FocusedInteractableId?.Value ?? "none"}).");
        }

        // Re-instantiate once more, advance physics frames, hit via explicit sync, and complete a full External session cleanly.
        SceneInteractableNode primaryThird = CreatePrimaryNode("PrimaryThird", primaryId.Value, targetPosition);
        stage.AddChild(primaryThird);
        await context.WaitPhysicsFramesAsync(3);

        if (!host.IsNodeRegistered(primaryThird) || sensor.RawManualOverlapCount != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Final re-instantiation did not auto-register and overlap cleanly (registered={host.IsNodeRegistered(primaryThird)}, rawManual={sensor.RawManualOverlapCount}).");
        }

        SceneInteractionSyncResult finalSync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
        if (!finalSync.SelectionResult.IsSuccess
            || finalSync.SelectionResult.Value?.FocusedInteractableId != primaryId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Final SyncSelection did not hit third re-instantiated '{primaryId}'.");
        }

        InteractionRequestResult finalReq = host.RequestFocusedInteraction(playerId, InteractionSource.Manual);
        InteractionResult<InteractionSession> finalApprove = finalReq.IsSuccess
            ? host.System.ApproveRequest(finalReq.RequestId)
            : InteractionResult<InteractionSession>.Failure(finalReq.FailureReason, finalReq.Message);
        if (!finalApprove.IsSuccess
            || finalApprove.Value is null
            || finalApprove.Value.SessionId.Value <= activeSessionId.Value)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Final External session failed to start with monotonic handle (approved={finalApprove.IsSuccess}, newId={finalApprove.Value?.SessionId.Value ?? 0}, prevId={activeSessionId.Value}).");
        }

        InteractionResult<InteractionSession> finalComplete = host.System.CompleteSession(finalApprove.Value.SessionId);
        if (!finalComplete.IsSuccess || finalComplete.Value?.Status != InteractionSessionStatus.Completed)
        {
            return DemoVerificationOutcome.Fail(Name, $"Final CompleteSession failed: {finalComplete.FailureReason}.");
        }

        host.DetachSensor(sensor);
        host.QueueFree();
        await context.WaitProcessFramesAsync(1);

        return DemoVerificationOutcome.Pass(
            Name,
            "Single-node QueueFree lifecycle verified for both Pending requests and Active External sessions: immediate unregistration, sensor overlap eviction, Invalidation, automatic focus fallback, and fault-tolerant dynamic re-instantiation auto-registration.");
    }

    private static SceneInteractableNode CreatePrimaryNode(string nodeName, string interactableId, Vector2 position) =>
        InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: nodeName,
            interactableId: interactableId,
            defaultOptionId: "talk",
            candidatePriority: 50,
            position: position,
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "talk",
                    InteractionTriggerSources.Manual,
                    priority: 20,
                    InteractionCompletionMode.External),
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "inspect",
                    InteractionTriggerSources.Manual,
                    priority: 5,
                    InteractionCompletionMode.Immediate),
            ]);

    private static SceneInteractableNode CreateFallbackNode(string nodeName, string interactableId, Vector2 position) =>
        InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: nodeName,
            interactableId: interactableId,
            defaultOptionId: "examine",
            candidatePriority: 10,
            position: position,
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "examine",
                    InteractionTriggerSources.Manual,
                    priority: 10,
                    InteractionCompletionMode.Immediate),
            ]);
}
