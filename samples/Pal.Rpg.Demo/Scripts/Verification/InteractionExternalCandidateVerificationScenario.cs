using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Scenario 2 headless verification inside a real Godot <see cref="SceneTree"/>:
/// submits custom external <see cref="InteractionCandidate"/> lists directly via
/// <see cref="SceneInteractionHost.SubmitExternalCandidates"/> without moving any physics body
/// or overlapping any <see cref="Area2D"/>, completing selection, request, approval, and session
/// lifecycle on a registered scene object while verifying immutable snapshot isolation and pure-.NET parity.
/// </summary>
public sealed class InteractionExternalCandidateVerificationScenario : IDemoVerificationScenario
{
    public string Name => "interaction-external-candidate-submission";

    public async Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var host = new SceneInteractionHost
        {
            Name = "Scenario2Host",
            AutoScanOnReady = false,
        };
        context.ScenarioRoot.AddChild(host);

        var stage = new Node2D { Name = "Stage" };
        host.AddChild(stage);

        var remoteBellPosition = new Vector2(800f, 600f);
        SceneInteractableNode remoteBell = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "RemoteBell",
            interactableId: "demo.s2.remote_bell",
            defaultOptionId: "ring",
            candidatePriority: 5,
            position: remoteBellPosition,
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "ring",
                    InteractionTriggerSources.Manual,
                    priority: 20,
                    InteractionCompletionMode.External),
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "inspect",
                    InteractionTriggerSources.Manual,
                    priority: 5,
                    InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(remoteBell);

        var remoteCratePosition = new Vector2(950f, 600f);
        SceneInteractableNode remoteCrate = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "RemoteCrate",
            interactableId: "demo.s2.remote_crate",
            defaultOptionId: "open",
            candidatePriority: 100,
            position: remoteCratePosition,
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "open",
                    InteractionTriggerSources.Manual,
                    priority: 10,
                    InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(remoteCrate);

        SceneInteractionValidationReport report = host.ScanAndRegisterScene();
        if (!report.IsValid || host.RegisteredNodeCount != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected 2 registered scene nodes, got valid={report.IsValid}, count={host.RegisteredNodeCount}.");
        }

        // Player and 2D sensor remain far away so zero Area2D overlap ever happens.
        var playerInitialPos = new Vector2(-1200f, -1200f);
        var player = new Node2D
        {
            Name = "RemotePlayer",
            Position = playerInitialPos,
        };
        var sensorRig = new DualZoneInteractionSensor2D
        {
            Name = "RemoteSensorRig",
            ContactRadius = 16f,
            ManualRadius = 24f,
            ManualOffsetDistance = 36f,
            FacingDirection = Vector2.Right,
        };
        player.AddChild(sensorRig);
        stage.AddChild(player);

        using var sensor = new DualArea2DInteractionSensorAdapter(host, sensorRig);
        host.AttachSensor(sensor);
        await context.WaitPhysicsFramesAsync(3);

        if (sensor.RawManualOverlapCount != 0 || sensor.RawContactOverlapCount != 0)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected zero physical overlaps before external submission, got manual={sensor.RawManualOverlapCount}, contact={sensor.RawContactOverlapCount}.");
        }

        var playerId = new InteractorId("demo.s2.player");
        var bellId = new InteractableId("demo.s2.remote_bell");
        var crateId = new InteractableId("demo.s2.remote_crate");
        var unknownId = new InteractableId("demo.s2.unregistered_ghost");

        // Feed custom external candidates directly (unknown target + custom priorities overriding node defaults).
        var callerList = new List<InteractionCandidate>
        {
            new(unknownId, Priority: 999),
            new(crateId, Priority: 10),
            new(bellId, Priority: 50),
        };

        SceneInteractionSyncResult syncResult = host.SubmitExternalCandidates(
            playerId,
            InteractionSource.Manual,
            callerList);

        // Mutate caller's list after submission to verify host stores an isolated immutable snapshot.
        callerList.Clear();

        if (!syncResult.SelectionResult.IsSuccess || syncResult.SelectionResult.Value is null)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"SubmitExternalCandidates failed: {syncResult.SelectionResult.FailureReason}");
        }

        InteractionSelectionSnapshot hostSnapshot = syncResult.SelectionResult.Value;
        if (hostSnapshot.FocusedInteractableId != bellId
            || hostSnapshot.DefaultOption?.OptionId != new InteractionOptionId("ring")
            || hostSnapshot.AvailableOptions.Count != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected external submission to focus '{bellId}' with default 'ring', got '{hostSnapshot.FocusedInteractableId?.Value ?? "none"}' / '{hostSnapshot.DefaultOption?.OptionId.Value ?? "none"}'.");
        }

        IReadOnlyList<InteractionCandidate> recorded = host.GetLastSubmittedCandidates(playerId, InteractionSource.Manual);
        if (recorded.Count != 3 || !recorded.SequenceEqual(syncResult.SubmittedCandidates))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Recorded external candidates snapshot was not preserved cleanly (count={recorded.Count}).");
        }

        // Verify 100% parity with standalone pure-.NET InteractionSystem using the exposed SubmittedCandidates.
        string? parityError = InteractionVerificationSceneHelper.AssertPureDotNetParity(
            [remoteBell, remoteCrate],
            playerId,
            InteractionSource.Manual,
            syncResult.SubmittedCandidates,
            hostSnapshot);
        if (parityError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, parityError);
        }

        // Execute full request -> approve -> External session completion lifecycle without moving player or target.
        InteractionRequestResult requestResult = host.RequestFocusedInteraction(playerId, InteractionSource.Manual);
        if (!requestResult.IsSuccess
            || !requestResult.RequestId.IsValid
            || requestResult.Request?.InteractableId != bellId
            || requestResult.Request.OptionId != new InteractionOptionId("ring"))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"RequestFocusedInteraction after external submission failed: {requestResult.FailureReason} ({requestResult.Message}).");
        }

        InteractionResult<InteractionSession> approveResult = host.System.ApproveRequest(requestResult.RequestId);
        if (!approveResult.IsSuccess
            || approveResult.Value is null
            || approveResult.Value.Status != InteractionSessionStatus.Active
            || host.System.ActiveSessionCount != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"ApproveRequest did not start active External session: {approveResult.FailureReason}.");
        }

        InteractionResult<InteractionSession> completeResult = host.System.CompleteSession(approveResult.Value.SessionId);
        if (!completeResult.IsSuccess
            || completeResult.Value is null
            || completeResult.Value.Status != InteractionSessionStatus.Completed
            || host.System.ActiveSessionCount != 0)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"CompleteSession failed: {completeResult.FailureReason}.");
        }

        // Confirm zero physical movement and zero Area2D overlaps occurred throughout the entire flow.
        if (player.Position != playerInitialPos
            || remoteBell.Position != remoteBellPosition
            || remoteCrate.Position != remoteCratePosition
            || sensor.RawManualOverlapCount != 0
            || sensor.RawContactOverlapCount != 0)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                "Physical node positions or sensor overlaps changed during non-physical external submission.");
        }

        host.DetachSensor(sensor);
        host.QueueFree();
        await context.WaitProcessFramesAsync(1);

        return DemoVerificationOutcome.Pass(
            Name,
            "External custom candidate direct submission completed selection, request, approval, External session completion, snapshot isolation, and pure-.NET parity without physical movement.");
    }
}
