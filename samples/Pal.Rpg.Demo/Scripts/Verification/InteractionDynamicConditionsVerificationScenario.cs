using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Scenario 3 headless verification inside a real Godot <see cref="SceneTree"/> with live 2D physics:
/// dynamic <see cref="InteractionOptionProvider"/> delegates: locked door investigation succeeds
/// and triggers business-layer feedback while blocking unavailable actions; underfoot pressure plate
/// initially returns empty options and is filtered out, then with neither actor nor plate moving,
/// flipping the condition to true causes the very next explicit <see cref="InteractionSource.Contact"/>
/// check to focus and trigger the pressure plate directly.
/// </summary>
public sealed class InteractionDynamicConditionsVerificationScenario : IDemoVerificationScenario
{
    public string Name => "interaction-dynamic-conditions";

    public async Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var host = new SceneInteractionHost
        {
            Name = "Scenario3Host",
            AutoScanOnReady = true,
        };

        var stage = new Node2D { Name = "Stage" };
        host.AddChild(stage);

        var doorId = new InteractableId("demo.s3.locked_door");
        var plateId = new InteractableId("demo.s3.pressure_plate");
        var inspectOptionId = new InteractionOptionId("inspect");
        var openOptionId = new InteractionOptionId("open");
        var activateOptionId = new InteractionOptionId("activate");

        SceneInteractableNode lockedDoor = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "LockedDoor",
            interactableId: doorId.Value,
            defaultOptionId: openOptionId.Value,
            candidatePriority: 20,
            position: new Vector2(48f, 0f),
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    openOptionId.Value,
                    InteractionTriggerSources.Manual,
                    priority: 20,
                    InteractionCompletionMode.External),
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    inspectOptionId.Value,
                    InteractionTriggerSources.Manual,
                    priority: 5,
                    InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(lockedDoor);

        SceneInteractableNode pressurePlate = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "PressurePlate",
            interactableId: plateId.Value,
            defaultOptionId: activateOptionId.Value,
            candidatePriority: 15,
            position: Vector2.Zero,
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    activateOptionId.Value,
                    InteractionTriggerSources.Contact,
                    priority: 10,
                    InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(pressurePlate);

        var player = new Node2D
        {
            Name = "Player",
            Position = Vector2.Zero,
        };
        var sensorRig = new DualZoneInteractionSensor2D
        {
            Name = "DualZoneSensor",
            ContactRadius = 14f,
            ManualRadius = 22f,
            ManualOffsetDistance = 48f,
            FacingDirection = Vector2.Right,
        };
        player.AddChild(sensorRig);
        stage.AddChild(player);

        // Add host with AutoScanOnReady = true to mirror real scene startup before stage controller binds dynamic providers.
        context.ScenarioRoot.AddChild(host);
        await context.WaitProcessFramesAsync(1);

        if (host.RegisteredNodeCount != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected AutoScanOnReady to register 2 nodes, got {host.RegisteredNodeCount}.");
        }

        bool isDoorLocked = true;
        bool isPlateConditionMet = false;

        lockedDoor.DynamicOptionProvider = query =>
        {
            if (query.Source != InteractionSource.Manual)
            {
                return [];
            }

            if (isDoorLocked)
            {
                return
                [
                    new InteractionOption(inspectOptionId, Priority: 5, CompletionMode: InteractionCompletionMode.Immediate),
                ];
            }

            return
            [
                new InteractionOption(openOptionId, Priority: 20, CompletionMode: InteractionCompletionMode.External),
                new InteractionOption(inspectOptionId, Priority: 5, CompletionMode: InteractionCompletionMode.Immediate),
            ];
        };

        pressurePlate.DynamicOptionProvider = query =>
        {
            if (query.Source != InteractionSource.Contact || !isPlateConditionMet)
            {
                return [];
            }

            return
            [
                new InteractionOption(activateOptionId, Priority: 10, CompletionMode: InteractionCompletionMode.Immediate),
            ];
        };

        var businessHints = new List<string>();
        int plateActivations = 0;
        using IDisposable sessionSub = host.System.SubscribeSessionChanged(evt =>
        {
            if (evt.CurrentStatus != InteractionSessionStatus.Completed)
            {
                return;
            }

            if (evt.Session.InteractableId == doorId
                && evt.Session.OptionId == inspectOptionId
                && isDoorLocked)
            {
                businessHints.Add("door.locked.hint");
            }
            else if (evt.Session.InteractableId == plateId
                && evt.Session.OptionId == activateOptionId)
            {
                plateActivations++;
            }
        });

        using var sensor = new DualArea2DInteractionSensorAdapter(host, sensorRig);
        host.AttachSensor(sensor);
        await context.WaitPhysicsFramesAsync(3);

        if (sensor.RawManualOverlapCount != 1 || sensor.RawContactOverlapCount != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected raw overlaps (manual=1, contact=1), got manual={sensor.RawManualOverlapCount}, contact={sensor.RawContactOverlapCount}.");
        }

        var playerId = new InteractorId("demo.s3.player");

        // 1. Locked door Manual sync: only 'inspect' is dynamically available; 'open' is hidden.
        SceneInteractionSyncResult doorSync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
        if (!doorSync.SelectionResult.IsSuccess || doorSync.SelectionResult.Value is null)
        {
            return DemoVerificationOutcome.Fail(Name, $"Door Manual SyncSelection failed: {doorSync.SelectionResult.FailureReason}");
        }

        InteractionSelectionSnapshot doorSnap = doorSync.SelectionResult.Value;
        if (doorSnap.FocusedInteractableId != doorId
            || doorSnap.AvailableOptions.Count != 1
            || doorSnap.DefaultOption?.OptionId != inspectOptionId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Locked door expected single dynamic option 'inspect', got focus={doorSnap.FocusedInteractableId}, count={doorSnap.AvailableOptions.Count}, default={doorSnap.DefaultOption?.OptionId}.");
        }

        string? doorParityError = InteractionVerificationSceneHelper.AssertPureDotNetParity(
            [lockedDoor, pressurePlate],
            playerId,
            InteractionSource.Manual,
            doorSync.SubmittedCandidates,
            doorSnap);
        if (doorParityError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, doorParityError);
        }

        // Requesting unavailable 'open' while locked must fail cleanly.
        InteractionRequestResult lockedOpenAttempt = host.RequestFocusedInteraction(playerId, InteractionSource.Manual, openOptionId);
        if (lockedOpenAttempt.IsSuccess)
        {
            return DemoVerificationOutcome.Fail(Name, "Requesting 'open' on locked door unexpectedly succeeded.");
        }

        // Investigating the locked door succeeds and notifies the business layer to emit a locked hint.
        InteractionRequestResult inspectRequest = host.RequestFocusedInteraction(playerId, InteractionSource.Manual);
        if (!inspectRequest.IsSuccess || inspectRequest.Request?.OptionId != inspectOptionId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Locked door inspect request failed: {inspectRequest.FailureReason} ({inspectRequest.Message}).");
        }

        InteractionResult<InteractionSession> inspectApprove = host.System.ApproveRequest(inspectRequest.RequestId);
        if (!inspectApprove.IsSuccess
            || inspectApprove.Value?.Status != InteractionSessionStatus.Completed
            || businessHints.Count != 1
            || !string.Equals(businessHints[0], "door.locked.hint", StringComparison.Ordinal))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Locked door inspect completion or business hint failed: approved={inspectApprove.IsSuccess}, hints={businessHints.Count}.");
        }

        // 2. Underfoot pressure plate: initial dynamic condition is false -> filtered out despite physical overlap.
        Vector2 playerPosBefore = player.GlobalPosition;
        Vector2 platePosBefore = pressurePlate.GlobalPosition;

        SceneInteractionSyncResult initialContactSync = host.SyncSelection(playerId, InteractionSource.Contact, sensor);
        if (!initialContactSync.SelectionResult.IsSuccess || initialContactSync.SelectionResult.Value is null)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Initial Contact SyncSelection failed: {initialContactSync.SelectionResult.FailureReason}");
        }

        if (initialContactSync.SubmittedCandidates.Count != 1
            || initialContactSync.SubmittedCandidates[0].InteractableId != plateId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected sensor to submit underfoot pressure plate candidate even before dynamic condition is true (count={initialContactSync.SubmittedCandidates.Count}).");
        }

        if (initialContactSync.SelectionResult.Value.HasFocus)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Pressure plate should be filtered out when dynamic condition is false, but focused '{initialContactSync.SelectionResult.Value.FocusedInteractableId}'.");
        }

        // 3. Flip condition to true WITHOUT moving player or pressure plate; next explicit Contact sync hits immediately!
        isPlateConditionMet = true;
        if (player.GlobalPosition != playerPosBefore || pressurePlate.GlobalPosition != platePosBefore)
        {
            return DemoVerificationOutcome.Fail(Name, "Player or pressure plate moved unexpectedly during in-place condition flip.");
        }

        SceneInteractionSyncResult flippedContactSync = host.SyncSelection(playerId, InteractionSource.Contact, sensor);
        if (!flippedContactSync.SelectionResult.IsSuccess || flippedContactSync.SelectionResult.Value is null)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Post-flip Contact SyncSelection failed: {flippedContactSync.SelectionResult.FailureReason}");
        }

        InteractionSelectionSnapshot plateSnap = flippedContactSync.SelectionResult.Value;
        if (!plateSnap.HasFocus
            || plateSnap.FocusedInteractableId != plateId
            || plateSnap.DefaultOption?.OptionId != activateOptionId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"After in-place condition flip, next Contact check did not hit '{plateId}': focus={plateSnap.FocusedInteractableId?.Value ?? "none"}, default={plateSnap.DefaultOption?.OptionId.Value ?? "none"}.");
        }

        string? plateParityError = InteractionVerificationSceneHelper.AssertPureDotNetParity(
            [lockedDoor, pressurePlate],
            playerId,
            InteractionSource.Contact,
            flippedContactSync.SubmittedCandidates,
            plateSnap);
        if (plateParityError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, plateParityError);
        }

        InteractionRequestResult plateRequest = host.RequestFocusedInteraction(playerId, InteractionSource.Contact);
        if (!plateRequest.IsSuccess || plateRequest.Request?.OptionId != activateOptionId)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Pressure plate Contact request failed after condition flip: {plateRequest.FailureReason}.");
        }

        InteractionResult<InteractionSession> plateApprove = host.System.ApproveRequest(plateRequest.RequestId);
        if (!plateApprove.IsSuccess
            || plateApprove.Value?.Status != InteractionSessionStatus.Completed
            || plateActivations != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Pressure plate approval/business trigger failed: approved={plateApprove.IsSuccess}, activations={plateActivations}.");
        }

        host.DetachSensor(sensor);
        host.QueueFree();
        await context.WaitProcessFramesAsync(1);

        return DemoVerificationOutcome.Pass(
            Name,
            "Dynamic option providers verified: locked door investigation emitted business hint while blocking 'open', and stationary underfoot pressure plate hit immediately on the next explicit Contact check after condition flipped true.");
    }
}
