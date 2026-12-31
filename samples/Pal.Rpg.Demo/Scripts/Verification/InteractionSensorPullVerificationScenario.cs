using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Scenario 1 headless verification inside a real Godot <see cref="SceneTree"/> with live 2D physics:
/// dedicated interaction layer isolation, strict pull-boundary enforcement (no selection/request side effects
/// from Area2D signals), independent Manual/Contact channels, higher-priority farther target beating closer
/// lower-priority target (plus external priority override delegate), 100% deterministic equal-priority selection
/// across scene reloads independent of overlap arrival order, and 100% parity with a standalone pure-.NET
/// <see cref="InteractionSystem"/>.
/// </summary>
public sealed class InteractionSensorPullVerificationScenario : IDemoVerificationScenario
{
    public string Name => "interaction-sensor-pull-and-selection";

    public async Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var playerId = new InteractorId("demo.scenario1.player");

        string? mainCheckError = await VerifyIsolationPullChannelsAndPriorityAsync(context, playerId);
        if (mainCheckError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, mainCheckError);
        }

        string? reloadCheckError = await VerifyEqualPriorityDeterminismAcrossReloadsAsync(context, playerId);
        if (reloadCheckError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, reloadCheckError);
        }

        return DemoVerificationOutcome.Pass(
            Name,
            "Physics layer isolation, strict pull boundary, independent Manual/Contact channels, priority-over-proximity + override delegate, cross-reload equal-priority determinism, and pure-.NET parity verified.");
    }

    private static async Task<string?> VerifyIsolationPullChannelsAndPriorityAsync(
        DemoVerificationContext context,
        InteractorId playerId)
    {
        var host = new SceneInteractionHost
        {
            Name = "Scenario1Host",
            AutoScanOnReady = false,
        };
        context.ScenarioRoot.AddChild(host);

        var stage = new Node2D { Name = "Stage" };
        host.AddChild(stage);

        // Unrelated non-interaction Area2D props on layers 1 and 2 right on top of player & manual zone.
        Area2D wallProp = InteractionVerificationSceneHelper.CreateNonInteractablePropArea(
            "WallProp",
            position: Vector2.Zero,
            radius: 80f,
            collisionLayer: 1u);
        Area2D decorProp = InteractionVerificationSceneHelper.CreateNonInteractablePropArea(
            "DecorProp",
            position: new Vector2(48f, 0f),
            radius: 80f,
            collisionLayer: 2u);
        stage.AddChild(wallProp);
        stage.AddChild(decorProp);

        // Contact-only pad centered at player position (0, 0).
        SceneInteractableNode contactPad = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "ContactPad",
            interactableId: "demo.s1.contact_pad",
            defaultOptionId: "step",
            candidatePriority: 15,
            position: Vector2.Zero,
            triggerRadius: 12f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "step",
                    InteractionTriggerSources.Contact,
                    priority: 10,
                    InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(contactPad);

        // Closer low-priority Manual interactable at (34, 0) (distance 34 from player, priority 5).
        SceneInteractableNode closerLowPriority = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "CloserLowPriority",
            interactableId: "demo.s1.closer_low",
            defaultOptionId: "examine",
            candidatePriority: 5,
            position: new Vector2(34f, 0f),
            triggerRadius: 10f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "examine",
                    InteractionTriggerSources.Manual,
                    priority: 5,
                    InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(closerLowPriority);

        // Farther high-priority Manual interactable at (64, 0) (distance 64 from player, priority 50).
        SceneInteractableNode fartherHighPriority = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "FartherHighPriority",
            interactableId: "demo.s1.farther_high",
            defaultOptionId: "talk",
            candidatePriority: 50,
            position: new Vector2(64f, 0f),
            triggerRadius: 10f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "talk",
                    InteractionTriggerSources.Manual,
                    priority: 20,
                    InteractionCompletionMode.External),
            ]);
        stage.AddChild(fartherHighPriority);

        // North Manual interactable at (0, -48) to test facing rotation without affecting Contact focus.
        SceneInteractableNode northShrine = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
            nodeName: "NorthShrine",
            interactableId: "demo.s1.north_shrine",
            defaultOptionId: "pray",
            candidatePriority: 10,
            position: new Vector2(0f, -48f),
            triggerRadius: 10f,
            options:
            [
                InteractionVerificationSceneHelper.CreateOptionConfig(
                    "pray",
                    InteractionTriggerSources.Manual,
                    priority: 10,
                    InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(northShrine);

        SceneInteractionValidationReport scanReport = host.ScanAndRegisterScene();
        if (!scanReport.IsValid || host.RegisteredNodeCount != 4)
        {
            return $"Expected 4 valid registered nodes, got valid={scanReport.IsValid}, registered={host.RegisteredNodeCount}.";
        }

        // Player starts far away so we first verify unrelated props alone produce zero raw overlaps.
        var player = new Node2D
        {
            Name = "Player",
            Position = new Vector2(-500f, -500f),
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

        // Unrelated prop overlapping player even at (-500, -500).
        Area2D farUnrelatedProp = InteractionVerificationSceneHelper.CreateNonInteractablePropArea(
            "FarUnrelatedProp",
            position: new Vector2(-500f, -500f),
            radius: 100f,
            collisionLayer: 1u);
        stage.AddChild(farUnrelatedProp);

        int selectionEventCount = 0;
        int requestEventCount = 0;
        using IDisposable selectionSub = host.System.SubscribeSelectionChanged(_ => selectionEventCount++);
        using IDisposable requestSub = host.System.SubscribeRequestChanged(_ => requestEventCount++);

        using var sensor = new DualArea2DInteractionSensorAdapter(host, sensorRig);
        host.AttachSensor(sensor);

        await context.WaitPhysicsFramesAsync(3);

        // 1. Physics layer isolation: unrelated props overlapping both zones must be completely ignored.
        if (sensor.RawManualOverlapCount != 0 || sensor.RawContactOverlapCount != 0)
        {
            return $"Sensor failed to isolate non-interaction collision layers: rawManual={sensor.RawManualOverlapCount}, rawContact={sensor.RawContactOverlapCount}.";
        }

        // 2. Move player onto (0, 0) facing Right so Contact overlaps ContactPad + WallProp
        //    and Manual overlaps CloserLowPriority + FartherHighPriority + DecorProp.
        player.Position = Vector2.Zero;
        await context.WaitPhysicsFramesAsync(3);

        // Strict pull-boundary assertion: raw overlaps populated, ZERO selection/request side effects!
        if (sensor.RawContactOverlapCount != 1 || sensor.RawManualOverlapCount != 2)
        {
            return $"Expected exact raw overlaps (contact=1, manual=2) ignoring unrelated props, got contact={sensor.RawContactOverlapCount}, manual={sensor.RawManualOverlapCount}.";
        }

        if (selectionEventCount != 0
            || requestEventCount != 0
            || host.System.GetSelection(playerId, InteractionSource.Manual).HasFocus
            || host.System.GetSelection(playerId, InteractionSource.Contact).HasFocus)
        {
            return $"Pull boundary violated: AreaEntered triggered selection/request side effects (selEvents={selectionEventCount}, reqEvents={requestEventCount}).";
        }

        // 3. Explicit Manual sync: higher-priority farther node must beat closer lower-priority node!
        SceneInteractionSyncResult manualSync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
        if (!manualSync.SelectionResult.IsSuccess || manualSync.SelectionResult.Value is null)
        {
            return $"Manual SyncSelection failed: {manualSync.SelectionResult.FailureReason}";
        }

        InteractionSelectionSnapshot manualSnap = manualSync.SelectionResult.Value;
        if (manualSnap.FocusedInteractableId != new InteractableId("demo.s1.farther_high")
            || manualSnap.DefaultOption?.OptionId != new InteractionOptionId("talk"))
        {
            return $"Expected farther high-priority target 'demo.s1.farther_high' to beat closer low-priority target, got '{manualSnap.FocusedInteractableId?.Value ?? "none"}'.";
        }

        // Manual sync must NOT overwrite Contact channel (still empty because Contact has not been synced).
        if (host.System.GetSelection(playerId, InteractionSource.Contact).HasFocus)
        {
            return "Syncing Manual unexpectedly mutated Contact selection channel.";
        }

        // 4. Verify exposed SubmittedCandidates matches GetLastSubmittedCandidates and produces 100% pure-.NET parity.
        IReadOnlyList<InteractionCandidate> recordedManualCandidates = host.GetLastSubmittedCandidates(playerId, InteractionSource.Manual);
        if (recordedManualCandidates.Count != 2
            || !recordedManualCandidates.SequenceEqual(manualSync.SubmittedCandidates))
        {
            return $"Exposed Manual SubmittedCandidates mismatch: count={recordedManualCandidates.Count}.";
        }

        string? parityError = InteractionVerificationSceneHelper.AssertPureDotNetParity(
            [contactPad, closerLowPriority, fartherHighPriority, northShrine],
            playerId,
            InteractionSource.Manual,
            manualSync.SubmittedCandidates,
            manualSnap);
        if (parityError is not null)
        {
            return parityError;
        }

        // 5. Explicit Contact sync: independent Contact focus selects ContactPad without disturbing Manual focus.
        SceneInteractionSyncResult contactSync = host.SyncSelection(playerId, InteractionSource.Contact, sensor);
        if (!contactSync.SelectionResult.IsSuccess
            || contactSync.SelectionResult.Value is null
            || contactSync.SelectionResult.Value.FocusedInteractableId != new InteractableId("demo.s1.contact_pad"))
        {
            return $"Contact SyncSelection did not focus 'demo.s1.contact_pad', got '{contactSync.SelectionResult.Value?.FocusedInteractableId?.Value ?? "none"}'.";
        }

        if (host.System.GetSelection(playerId, InteractionSource.Manual).FocusedInteractableId != new InteractableId("demo.s1.farther_high"))
        {
            return "Syncing Contact unexpectedly overwrote Manual focus.";
        }

        // 6. External priority override delegate: elevate closer_low above farther_high dynamically.
        sensor.PriorityOverride = (node, source) =>
            source == InteractionSource.Manual && string.Equals(node.InteractableId, "demo.s1.closer_low", StringComparison.Ordinal)
                ? 100
                : node.CandidatePriority;

        SceneInteractionSyncResult overrideSync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
        if (!overrideSync.SelectionResult.IsSuccess
            || overrideSync.SelectionResult.Value is null
            || overrideSync.SelectionResult.Value.FocusedInteractableId != new InteractableId("demo.s1.closer_low"))
        {
            return $"PriorityOverride delegate did not switch Manual focus to 'demo.s1.closer_low', got '{overrideSync.SelectionResult.Value?.FocusedInteractableId?.Value ?? "none"}'.";
        }

        string? overrideParityError = InteractionVerificationSceneHelper.AssertPureDotNetParity(
            [contactPad, closerLowPriority, fartherHighPriority, northShrine],
            playerId,
            InteractionSource.Manual,
            overrideSync.SubmittedCandidates,
            overrideSync.SelectionResult.Value);
        if (overrideParityError is not null)
        {
            return overrideParityError;
        }

        sensor.PriorityOverride = null;

        // 7. Rotate facing North: Manual zone moves to (0, -36) while Contact stays on (0, 0).
        //    Verify AreaExited / AreaEntered STILL do not auto-mutate selection until explicit SyncSelection!
        int eventsBeforeRotate = selectionEventCount;
        sensorRig.SetFacingDirection(Vector2.Up);
        await context.WaitPhysicsFramesAsync(3);

        if (selectionEventCount != eventsBeforeRotate)
        {
            return "Pull boundary violated: rotating Manual zone triggered SelectionChanged before explicit SyncSelection.";
        }

        SceneInteractionSyncResult northSync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
        if (!northSync.SelectionResult.IsSuccess
            || northSync.SelectionResult.Value?.FocusedInteractableId != new InteractableId("demo.s1.north_shrine"))
        {
            return $"After rotating North and syncing Manual, expected 'demo.s1.north_shrine', got '{northSync.SelectionResult.Value?.FocusedInteractableId?.Value ?? "none"}'.";
        }

        if (host.System.GetSelection(playerId, InteractionSource.Contact).FocusedInteractableId != new InteractableId("demo.s1.contact_pad"))
        {
            return "Rotating Manual zone disturbed Contact channel focus.";
        }

        host.DetachSensor(sensor);
        host.QueueFree();
        await context.WaitProcessFramesAsync(1);
        return null;
    }

    private static async Task<string?> VerifyEqualPriorityDeterminismAcrossReloadsAsync(
        DemoVerificationContext context,
        InteractorId playerId)
    {
        InteractableId? firstReloadWinner = null;
        IReadOnlyList<InteractionCandidate>? firstReloadCandidates = null;

        // Run two independent full stage builds where overlap arrival order is intentionally reversed
        // (run 0 moves Alpha into Manual zone first, then Beta; run 1 moves Beta into Manual zone first, then Alpha).
        for (int reload = 0; reload < 2; reload++)
        {
            var host = new SceneInteractionHost
            {
                Name = $"ReloadHost_{reload}",
                AutoScanOnReady = false,
            };
            context.ScenarioRoot.AddChild(host);

            var stage = new Node2D { Name = "ReloadStage" };
            host.AddChild(stage);

            // Both have identical CandidatePriority = 20; Alpha precedes Beta in deterministic pre-order traversal.
            SceneInteractableNode alpha = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
                nodeName: "AlphaTarget",
                interactableId: "demo.s1.tie_alpha",
                defaultOptionId: "inspect",
                candidatePriority: 20,
                position: new Vector2(500f, 0f),
                triggerRadius: 16f,
                options:
                [
                    InteractionVerificationSceneHelper.CreateOptionConfig(
                        "inspect",
                        InteractionTriggerSources.Manual,
                        priority: 10,
                        InteractionCompletionMode.Immediate),
                ]);

            SceneInteractableNode beta = InteractionVerificationSceneHelper.CreateInteractableWithTrigger(
                nodeName: "BetaTarget",
                interactableId: "demo.s1.tie_beta",
                defaultOptionId: "inspect",
                candidatePriority: 20,
                position: new Vector2(500f, 0f),
                triggerRadius: 16f,
                options:
                [
                    InteractionVerificationSceneHelper.CreateOptionConfig(
                        "inspect",
                        InteractionTriggerSources.Manual,
                        priority: 10,
                        InteractionCompletionMode.Immediate),
                ]);

            stage.AddChild(alpha);
            stage.AddChild(beta);

            SceneInteractionValidationReport report = host.ScanAndRegisterScene();
            if (!report.IsValid || host.RegisteredNodeCount != 2)
            {
                return $"Reload {reload}: failed to register equal-priority nodes.";
            }

            var player = new Node2D { Name = "ReloadPlayer", Position = Vector2.Zero };
            var sensorRig = new DualZoneInteractionSensor2D
            {
                Name = "ReloadSensorRig",
                ContactRadius = 12f,
                ManualRadius = 26f,
                ManualOffsetDistance = 36f,
                FacingDirection = Vector2.Right,
            };
            player.AddChild(sensorRig);
            stage.AddChild(player);

            using var sensor = new DualArea2DInteractionSensorAdapter(host, sensorRig);
            host.AttachSensor(sensor);
            await context.WaitPhysicsFramesAsync(2);

            // Deliberately introduce physical overlap in opposite order across reload 0 vs reload 1.
            if (reload == 0)
            {
                alpha.Position = new Vector2(36f, 0f);
                await context.WaitPhysicsFramesAsync(3);
                beta.Position = new Vector2(36f, 0f);
                await context.WaitPhysicsFramesAsync(3);
            }
            else
            {
                beta.Position = new Vector2(36f, 0f);
                await context.WaitPhysicsFramesAsync(3);
                alpha.Position = new Vector2(36f, 0f);
                await context.WaitPhysicsFramesAsync(3);
            }

            if (sensor.RawManualOverlapCount != 2)
            {
                return $"Reload {reload}: expected 2 raw manual overlaps, got {sensor.RawManualOverlapCount}.";
            }

            SceneInteractionSyncResult sync = host.SyncSelection(playerId, InteractionSource.Manual, sensor);
            if (!sync.SelectionResult.IsSuccess || sync.SelectionResult.Value is null)
            {
                return $"Reload {reload}: SyncSelection failed.";
            }

            InteractionSelectionSnapshot snapshot = sync.SelectionResult.Value;
            if (snapshot.FocusedInteractableId != new InteractableId("demo.s1.tie_alpha"))
            {
                return $"Reload {reload}: equal-priority tie-break selected '{snapshot.FocusedInteractableId?.Value ?? "none"}' instead of pre-order first 'demo.s1.tie_alpha'.";
            }

            string? parityError = InteractionVerificationSceneHelper.AssertPureDotNetParity(
                [alpha, beta],
                playerId,
                InteractionSource.Manual,
                sync.SubmittedCandidates,
                snapshot);
            if (parityError is not null)
            {
                return $"Reload {reload}: {parityError}";
            }

            if (reload == 0)
            {
                firstReloadWinner = snapshot.FocusedInteractableId;
                firstReloadCandidates = sync.SubmittedCandidates;
            }
            else
            {
                if (firstReloadWinner != snapshot.FocusedInteractableId
                    || firstReloadCandidates is null
                    || !firstReloadCandidates.SequenceEqual(sync.SubmittedCandidates))
                {
                    return "Equal-priority candidate ordering or winner drifted across scene reloads.";
                }
            }

            host.DetachSensor(sensor);
            host.QueueFree();
            await context.WaitProcessFramesAsync(1);
        }

        return null;
    }
}
