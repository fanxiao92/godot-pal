using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Scenario 6 headless verification inside a real Godot <see cref="SceneTree"/>:
/// bad authoring diagnostics, editor configuration warnings, fault-tolerant registration without
/// overwriting valid interactables, repair + <see cref="SceneInteractionHost.RevalidateAndRegister"/>,
/// default interaction execution, and 100% parity with a standalone pure-.NET <see cref="InteractionSystem"/>.
/// </summary>
public sealed class InteractionValidationClosureVerificationScenario : IDemoVerificationScenario
{
    public string Name => "interaction-validation-and-recovery";

    public async Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var host = new SceneInteractionHost
        {
            Name = "InteractionHost",
            AutoScanOnReady = false,
        };
        context.ScenarioRoot.AddChild(host);

        var stage = new Node2D { Name = "Stage" };
        host.AddChild(stage);

        // 1. Valid baseline node (registered first; must never be overwritten by later duplicate).
        var validChest = CreateInteractableNode(
            nodeName: "ValidChest",
            interactableId: "demo.chest",
            defaultOptionId: "open",
            candidatePriority: 10,
            options:
            [
                CreateOptionConfig("open", InteractionTriggerSources.Manual, priority: 20, InteractionCompletionMode.External),
                CreateOptionConfig("inspect", InteractionTriggerSources.Manual, priority: 5, InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(validChest);

        // 2. Broken DefaultOptionId node (UnknownDefaultOptionReference).
        var brokenSignpost = CreateInteractableNode(
            nodeName: "BrokenSignpost",
            interactableId: "demo.signpost",
            defaultOptionId: "missing_option",
            candidatePriority: 30,
            options:
            [
                CreateOptionConfig("read", InteractionTriggerSources.Manual, priority: 15, InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(brokenSignpost);

        // 3. Duplicate InteractableId node (case-insensitive collision with demo.chest).
        var duplicateChest = CreateInteractableNode(
            nodeName: "DuplicateChest",
            interactableId: "DEMO.CHEST",
            defaultOptionId: "pry",
            candidatePriority: 50,
            options:
            [
                CreateOptionConfig("pry", InteractionTriggerSources.Manual, priority: 1, InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(duplicateChest);

        // 4. Broken options node (empty AllowedSources + duplicate OptionId case-insensitively + invalid/null option).
        var brokenOptions = CreateInteractableNode(
            nodeName: "BrokenOptions",
            interactableId: "demo.lever",
            defaultOptionId: string.Empty,
            candidatePriority: 5,
            options:
            [
                CreateOptionConfig("pull", InteractionTriggerSources.None, priority: 10, InteractionCompletionMode.Immediate),
                CreateOptionConfig("PULL", InteractionTriggerSources.Manual, priority: 5, InteractionCompletionMode.Immediate),
            ]);
        stage.AddChild(brokenOptions);

        // 5. Invalid InteractableId + null option entry to verify ToSpec preserves raw errors verbatim.
        var invalidIdNode = new SceneInteractableNode
        {
            Name = "InvalidIdNode",
            InteractableId = "  bad id  ",
            DefaultOptionId = "  ",
            Options = [null!],
        };
        stage.AddChild(invalidIdNode);

        await context.WaitProcessFramesAsync(1);

        // Verify ToSpec preserves every raw authoring error for InteractableSpecValidator.
        InteractionValidationReport invalidNodeReport = InteractableSpecValidator.Validate(invalidIdNode.ToSpec());
        if (!HasSpecCode(invalidNodeReport, InteractableSpecValidationCodes.InvalidInteractableId)
            || !HasSpecCode(invalidNodeReport, InteractableSpecValidationCodes.NullOption)
            || !HasSpecCode(invalidNodeReport, InteractableSpecValidationCodes.InvalidDefaultOptionId))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"ToSpec() dropped raw authoring errors on InvalidIdNode: [{FormatSpecCodes(invalidNodeReport)}].");
        }

        // Verify per-node _GetConfigurationWarnings() reports exact diagnostics.
        string[] brokenSignpostWarnings = brokenSignpost._GetConfigurationWarnings();
        if (!ContainsWarningCode(brokenSignpostWarnings, InteractableSpecValidationCodes.UnknownDefaultOptionReference))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"BrokenSignpost warnings missing {InteractableSpecValidationCodes.UnknownDefaultOptionReference}: [{string.Join(" | ", brokenSignpostWarnings)}].");
        }

        string[] brokenOptionsWarnings = brokenOptions._GetConfigurationWarnings();
        if (!ContainsWarningCode(brokenOptionsWarnings, InteractableSpecValidationCodes.EmptyAllowedSources)
            || !ContainsWarningCode(brokenOptionsWarnings, InteractableSpecValidationCodes.DuplicateOptionId))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"BrokenOptions warnings missing expected codes: [{string.Join(" | ", brokenOptionsWarnings)}].");
        }

        string[] duplicateWarnings = duplicateChest._GetConfigurationWarnings();
        if (!ContainsWarningCode(duplicateWarnings, SceneInteractionValidationCodes.DuplicateInteractableId))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"DuplicateChest warnings missing {SceneInteractionValidationCodes.DuplicateInteractableId}: [{string.Join(" | ", duplicateWarnings)}].");
        }

        string[] validChestConflictWarnings = validChest._GetConfigurationWarnings();
        if (!ContainsWarningCode(validChestConflictWarnings, SceneInteractionValidationCodes.DuplicateInteractableId))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"ValidChest should surface peer duplicate warning while collision exists: [{string.Join(" | ", validChestConflictWarnings)}].");
        }

        // Remove temporary invalidIdNode after verifying ToSpec fidelity so remaining 4 nodes test the scene recovery closure cleanly.
        DemoNodeCleanup.DetachAndQueueFree(invalidIdNode, stage);
        await context.WaitProcessFramesAsync(1);

        // Verify deterministic pre-order ValidateScene() & fault-tolerant ScanAndRegisterScene().
        SceneInteractionValidationReport initialReport = host.ScanAndRegisterScene();
        if (initialReport.IsValid || initialReport.InspectedNodeCount != 4 || initialReport.ValidNodeCount != 1 || initialReport.InvalidNodeCount != 3)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Unexpected initial validation counts: valid={initialReport.IsValid}, inspected={initialReport.InspectedNodeCount}, validNodes={initialReport.ValidNodeCount}, invalidNodes={initialReport.InvalidNodeCount}.");
        }

        // Verify deterministic pre-order of diagnostics: BrokenSignpost -> DuplicateChest -> BrokenOptions.
        string[] diagnosticPaths = initialReport.Diagnostics.Select(d => d.NodePath).ToArray();
        string[] expectedOrderedPaths =
        [
            "Stage/BrokenSignpost",
            "Stage/DuplicateChest",
            "Stage/BrokenOptions",
            "Stage/BrokenOptions",
        ];
        if (!diagnosticPaths.SequenceEqual(expectedOrderedPaths))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Unexpected diagnostic order/paths: [{string.Join(", ", diagnosticPaths)}].");
        }

        if (!HasSceneDiagnostic(initialReport, "Stage/BrokenSignpost", InteractableSpecValidationCodes.UnknownDefaultOptionReference)
            || !HasSceneDiagnostic(initialReport, "Stage/DuplicateChest", SceneInteractionValidationCodes.DuplicateInteractableId)
            || !HasSceneDiagnostic(initialReport, "Stage/BrokenOptions", InteractableSpecValidationCodes.EmptyAllowedSources)
            || !HasSceneDiagnostic(initialReport, "Stage/BrokenOptions", InteractableSpecValidationCodes.DuplicateOptionId))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Initial scene diagnostics missing expected code/path pairs: [{FormatSceneDiagnostics(initialReport)}].");
        }

        string[] hostWarnings = host._GetConfigurationWarnings();
        if (hostWarnings.Length < 4)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected host configuration warnings to mirror scene errors, got {hostWarnings.Length}.");
        }

        // Verify fault-tolerant registration: only ValidChest registered, never overwritten by DuplicateChest.
        var chestId = new InteractableId("demo.chest");
        if (host.RegisteredNodeCount != 1
            || host.System.RegisteredInteractableCount != 1
            || !host.TryGetRegisteredNode(chestId, out SceneInteractableNode? registeredChest)
            || !ReferenceEquals(registeredChest, validChest)
            || !host.System.TryGetInteractableSpec(chestId, out InteractableSpec? registeredChestSpec)
            || registeredChestSpec.DefaultOptionId != new InteractionOptionId("open")
            || !host.TryGetRegistrationSequence(validChest, out long chestSeq)
            || chestSeq != 1)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                "Fault-tolerant scan did not preserve ValidChest intact as the sole registered interactable with sequence 1.");
        }

        if (host.IsNodeRegistered(brokenSignpost) || host.IsNodeRegistered(duplicateChest) || host.IsNodeRegistered(brokenOptions))
        {
            return DemoVerificationOutcome.Fail(Name, "Invalid or duplicate nodes were unexpectedly registered.");
        }

        // Calling RevalidateAndRegister before fixing must still reject cleanly without overwriting ValidChest.
        InteractionResult stillInvalidResult = host.RevalidateAndRegister(brokenSignpost);
        InteractionResult stillDuplicateResult = host.RevalidateAndRegister(duplicateChest);
        if (stillInvalidResult.IsSuccess
            || stillInvalidResult.FailureReason != InteractionFailureReason.InvalidSpec
            || stillDuplicateResult.IsSuccess
            || stillDuplicateResult.FailureReason != InteractionFailureReason.DuplicateInteractable
            || !host.TryGetRegisteredNode(chestId, out SceneInteractableNode? preservedChest)
            || !ReferenceEquals(preservedChest, validChest))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                "RevalidateAndRegister on unfixed invalid/duplicate nodes did not reject with expected reasons or overwrote ValidChest.");
        }

        // Repair BrokenSignpost DefaultOptionId and verify warnings clear + RevalidateAndRegister succeeds.
        brokenSignpost.DefaultOptionId = "read";
        if (brokenSignpost._GetConfigurationWarnings().Length != 0)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"BrokenSignpost warnings did not clear after fixing DefaultOptionId: [{string.Join(" | ", brokenSignpost._GetConfigurationWarnings())}].");
        }

        InteractionResult repairSignpostResult = host.RevalidateAndRegister(brokenSignpost);
        if (!repairSignpostResult.IsSuccess
            || !host.IsNodeRegistered(brokenSignpost)
            || !host.TryGetRegistrationSequence(brokenSignpost, out long signpostSeq)
            || signpostSeq <= chestSeq)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"RevalidateAndRegister(brokenSignpost) failed or did not assign monotonic sequence: {repairSignpostResult.FailureReason} ({repairSignpostResult.Message}).");
        }

        if (HasSceneDiagnostic(host.LastValidationReport, "Stage/BrokenSignpost", InteractableSpecValidationCodes.UnknownDefaultOptionReference))
        {
            return DemoVerificationOutcome.Fail(Name, "LastValidationReport still contains repaired BrokenSignpost diagnostic.");
        }

        // Repair DuplicateChest ID and BrokenOptions inline sub-resources (testing resource EmitChanged -> node warning refresh).
        duplicateChest.InteractableId = "demo.chest_backup";
        if (duplicateChest._GetConfigurationWarnings().Length != 0 || validChest._GetConfigurationWarnings().Length != 0)
        {
            return DemoVerificationOutcome.Fail(Name, "Duplicate InteractableId warnings did not clear on both nodes after renaming.");
        }

        InteractionResult repairDuplicateResult = host.RevalidateAndRegister(duplicateChest);
        if (!repairDuplicateResult.IsSuccess)
        {
            return DemoVerificationOutcome.Fail(Name, $"RevalidateAndRegister(duplicateChest) failed: {repairDuplicateResult.Message}");
        }

        // Mutate inline sub-resources directly to confirm EmitChanged updates both node warnings and host validation report.
        brokenOptions.Options[0].AllowedSources = InteractionTriggerSources.Manual;
        brokenOptions.Options[1].OptionId = "inspect_lever";
        if (brokenOptions._GetConfigurationWarnings().Length != 0)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"BrokenOptions warnings did not clear after editing inline option configs: [{string.Join(" | ", brokenOptions._GetConfigurationWarnings())}].");
        }

        if (HasSceneDiagnostic(host.LastValidationReport, "Stage/BrokenOptions", InteractableSpecValidationCodes.EmptyAllowedSources)
            || HasSceneDiagnostic(host.LastValidationReport, "Stage/BrokenOptions", InteractableSpecValidationCodes.DuplicateOptionId))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                "Inline SceneInteractionOptionConfig EmitChanged did not refresh host LastValidationReport.");
        }

        InteractionResult repairOptionsResult = host.RevalidateAndRegister(brokenOptions);
        if (!repairOptionsResult.IsSuccess)
        {
            return DemoVerificationOutcome.Fail(Name, $"RevalidateAndRegister(brokenOptions) failed: {repairOptionsResult.Message}");
        }

        if (!host.LastValidationReport.IsValid
            || host.LastValidationReport.ErrorCount != 0
            || host._GetConfigurationWarnings().Length != 0
            || host.RegisteredNodeCount != 4)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected fully valid host after repairing all nodes, got errors={host.LastValidationReport.ErrorCount}, registered={host.RegisteredNodeCount}.");
        }

        // Verify non-serialized runtime DynamicOptionProvider works cleanly alongside static spec.
        brokenSignpost.DynamicOptionProvider = static query =>
        [
            new InteractionOption(new InteractionOptionId("read"), Priority: 15, CompletionMode: InteractionCompletionMode.Immediate),
            new InteractionOption(new InteractionOptionId("rub_dust"), Priority: 5, CompletionMode: InteractionCompletionMode.Immediate),
        ];
        InteractionResult refreshDynamicResult = host.RevalidateAndRegister(brokenSignpost);
        if (!refreshDynamicResult.IsSuccess)
        {
            return DemoVerificationOutcome.Fail(Name, $"RevalidateAndRegister with DynamicOptionProvider failed: {refreshDynamicResult.Message}");
        }

        // Build adapter candidates and verify default interaction + 100% parity against standalone pure-.NET InteractionSystem.
        var playerId = new InteractorId("demo.player");
        IReadOnlyList<InteractionCandidate> adapterCandidates = host.BuildCandidates([validChest, brokenSignpost]);
        if (adapterCandidates.Count != 2)
        {
            return DemoVerificationOutcome.Fail(Name, $"Expected 2 adapter candidates, got {adapterCandidates.Count}.");
        }

        InteractionResult<InteractionSelectionSnapshot> hostSelection = host.SubmitCandidates(
            playerId,
            InteractionSource.Manual,
            adapterCandidates);
        if (!hostSelection.IsSuccess || hostSelection.Value is null || !hostSelection.Value.HasFocus)
        {
            return DemoVerificationOutcome.Fail(Name, $"Host SubmitCandidates failed: {hostSelection.FailureReason}");
        }

        // Standalone pure-.NET reference InteractionSystem given the exact same specs, providers, and adapter candidates.
        var pureSystem = new InteractionSystem();
        foreach (SceneInteractableNode registeredNode in host.GetRegisteredNodes())
        {
            InteractionResult pureRegister = pureSystem.RegisterInteractable(
                registeredNode.ToSpec(),
                registeredNode.DynamicOptionProvider);
            if (!pureRegister.IsSuccess)
            {
                return DemoVerificationOutcome.Fail(
                    Name,
                    $"Standalone pure InteractionSystem failed to register '{registeredNode.InteractableId}': {pureRegister.Message}");
            }
        }

        InteractionResult<InteractionSelectionSnapshot> pureSelection = pureSystem.UpdateSelection(
            playerId,
            InteractionSource.Manual,
            adapterCandidates);
        if (!pureSelection.IsSuccess || pureSelection.Value is null)
        {
            return DemoVerificationOutcome.Fail(Name, $"Standalone pure UpdateSelection failed: {pureSelection.FailureReason}");
        }

        InteractionSelectionSnapshot hostSnap = hostSelection.Value;
        InteractionSelectionSnapshot pureSnap = pureSelection.Value;
        if (!hostSnap.Equals(pureSnap)
            || hostSnap.FocusedInteractableId != new InteractableId("demo.signpost")
            || hostSnap.DefaultOption?.OptionId != new InteractionOptionId("read")
            || hostSnap.AvailableOptions.Count != 2)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Parity mismatch between host adapter and standalone pure InteractionSystem: hostFocus={hostSnap.FocusedInteractableId}, pureFocus={pureSnap.FocusedInteractableId}, hostDefault={hostSnap.DefaultOption?.OptionId}, pureDefault={pureSnap.DefaultOption?.OptionId}.");
        }

        // Execute default interaction on the repaired signpost via host and confirm full lifecycle succeeds.
        InteractionRequestResult requestResult = host.RequestFocusedInteraction(playerId, InteractionSource.Manual);
        if (!requestResult.IsSuccess || requestResult.Request?.OptionId != new InteractionOptionId("read"))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"RequestFocusedInteraction on repaired signpost failed: {requestResult.FailureReason} ({requestResult.Message}).");
        }

        InteractionResult<InteractionSession> approveResult = host.System.ApproveRequest(requestResult.RequestId);
        if (!approveResult.IsSuccess
            || approveResult.Value is null
            || approveResult.Value.Status != InteractionSessionStatus.Completed)
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Expected Immediate default interaction approval to complete cleanly, got {approveResult.FailureReason} / status={approveResult.Value?.Status}.");
        }

        // Verify QueueFree of a registered node unregisters it cleanly from host & InteractionSystem.
        duplicateChest.QueueFree();
        await context.WaitProcessFramesAsync(1);
        if (host.IsNodeRegistered(duplicateChest) || host.System.IsRegistered(new InteractableId("demo.chest_backup")))
        {
            return DemoVerificationOutcome.Fail(Name, "QueueFree did not automatically unregister node from SceneInteractionHost.");
        }

        // Verify inline scene serialization round-trip (PackedScene.Pack -> Instantiate) without external .tres files.
        string? serializationError = await VerifyInlinePackedSceneRoundTripAsync(context);
        if (serializationError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, serializationError);
        }

        // Verify duplicate-ID consistency when an earlier pre-order node is invalid and a later node with the same ID is valid.
        string? earlierInvalidDuplicateError = await VerifyEarlierInvalidDuplicateBlocksLaterValidPeerAsync(context);
        if (earlierInvalidDuplicateError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, earlierInvalidDuplicateError);
        }

        return DemoVerificationOutcome.Pass(
            Name,
            "Bad config diagnostics, editor warnings, fault-tolerant registration, earlier-invalid duplicate blocking, repair closure, inline serialization, default interaction, and pure-.NET parity verified.");
    }

    private static async Task<string?> VerifyEarlierInvalidDuplicateBlocksLaterValidPeerAsync(DemoVerificationContext context)
    {
        var host = new SceneInteractionHost
        {
            Name = "EarlierInvalidDuplicateHost",
            AutoScanOnReady = false,
        };
        context.ScenarioRoot.AddChild(host);

        try
        {
            // Earlier node A has a valid InteractableId but an invalid DefaultOptionId.
            SceneInteractableNode earlierInvalidA = InteractionVerificationSceneHelper.CreateInteractableNode(
                nodeName: "EarlierInvalidA",
                interactableId: "demo.shared",
                defaultOptionId: "missing_opt",
                candidatePriority: 10,
                options:
                [
                    InteractionVerificationSceneHelper.CreateOptionConfig("use", InteractionTriggerSources.Manual, priority: 10, InteractionCompletionMode.Immediate),
                ]);
            host.AddChild(earlierInvalidA);

            // Later node B has a valid spec but collides case-insensitively with earlier node A's InteractableId.
            SceneInteractableNode laterValidB = InteractionVerificationSceneHelper.CreateInteractableNode(
                nodeName: "LaterValidB",
                interactableId: "DEMO.SHARED",
                defaultOptionId: "use",
                candidatePriority: 20,
                options:
                [
                    InteractionVerificationSceneHelper.CreateOptionConfig("use", InteractionTriggerSources.Manual, priority: 20, InteractionCompletionMode.Immediate),
                ]);
            host.AddChild(laterValidB);

            await context.WaitProcessFramesAsync(1);

            SceneInteractionValidationReport report = host.ScanAndRegisterScene();
            var sharedId = new InteractableId("demo.shared");
            if (report.IsValid
                || report.InspectedNodeCount != 2
                || report.ValidNodeCount != 0
                || report.InvalidNodeCount != 2)
            {
                return $"Earlier-invalid duplicate scan report unexpected: valid={report.IsValid}, inspected={report.InspectedNodeCount}, validNodes={report.ValidNodeCount}, invalidNodes={report.InvalidNodeCount}.";
            }

            if (!HasSceneDiagnostic(report, "EarlierInvalidA", InteractableSpecValidationCodes.UnknownDefaultOptionReference)
                || !HasSceneDiagnostic(report, "LaterValidB", SceneInteractionValidationCodes.DuplicateInteractableId))
            {
                return $"Earlier-invalid duplicate diagnostics mismatch: [{FormatSceneDiagnostics(report)}].";
            }

            if (host.RegisteredNodeCount != 0
                || host.IsNodeRegistered(earlierInvalidA)
                || host.IsNodeRegistered(laterValidB)
                || host.System.IsRegistered(sharedId))
            {
                return $"Later valid duplicate node B was erroneously registered despite earlier invalid node A claiming 'demo.shared' (registered={host.RegisteredNodeCount}).";
            }

            // RevalidateAndRegister(B) must still reject B as DuplicateInteractable while A claims demo.shared.
            InteractionResult revalidateBWhileConflicting = host.RevalidateAndRegister(laterValidB);
            if (revalidateBWhileConflicting.IsSuccess
                || revalidateBWhileConflicting.FailureReason != InteractionFailureReason.DuplicateInteractable
                || host.RegisteredNodeCount != 0)
            {
                return $"RevalidateAndRegister(laterValidB) did not reject duplicate conflict against earlier invalid node A: ok={revalidateBWhileConflicting.IsSuccess}, reason={revalidateBWhileConflicting.FailureReason}.";
            }

            // Dynamically adding another valid node C with the same ID must also be blocked by TryRegisterManagedNode.
            SceneInteractableNode dynamicValidC = InteractionVerificationSceneHelper.CreateInteractableNode(
                nodeName: "DynamicValidC",
                interactableId: "demo.shared",
                defaultOptionId: "use",
                candidatePriority: 30,
                options:
                [
                    InteractionVerificationSceneHelper.CreateOptionConfig("use", InteractionTriggerSources.Manual, priority: 30, InteractionCompletionMode.Immediate),
                ]);
            host.AddChild(dynamicValidC);
            await context.WaitProcessFramesAsync(1);
            if (host.IsNodeRegistered(dynamicValidC) || host.RegisteredNodeCount != 0)
            {
                return "Dynamically added node C was erroneously registered despite earlier invalid node A claiming 'demo.shared'.";
            }

            DemoNodeCleanup.DetachAndQueueFree(dynamicValidC, host);
            await context.WaitProcessFramesAsync(1);

            // Repair A and resolve duplicate conflict on B -> both register cleanly and validation clears.
            earlierInvalidA.DefaultOptionId = "use";
            laterValidB.InteractableId = "demo.shared_b";

            InteractionResult repairA = host.RevalidateAndRegister(earlierInvalidA);
            InteractionResult repairB = host.RevalidateAndRegister(laterValidB);
            if (!repairA.IsSuccess
                || !repairB.IsSuccess
                || host.RegisteredNodeCount != 2
                || !host.IsNodeRegistered(earlierInvalidA)
                || !host.IsNodeRegistered(laterValidB)
                || !host.LastValidationReport.IsValid)
            {
                return $"Repair after earlier-invalid duplicate conflict failed: repairA={repairA.FailureReason}, repairB={repairB.FailureReason}, reg={host.RegisteredNodeCount}, valid={host.LastValidationReport.IsValid}.";
            }

            return null;
        }
        finally
        {
            host.UnloadCleanup();
            DemoNodeCleanup.DetachAndQueueFree(host, context.ScenarioRoot);
            await context.WaitProcessFramesAsync(1);
        }
    }

    private static async Task<string?> VerifyInlinePackedSceneRoundTripAsync(DemoVerificationContext context)
    {
        var templateHost = new SceneInteractionHost
        {
            Name = "InlineTemplateHost",
            AutoScanOnReady = true,
        };
        var templateNode = CreateInteractableNode(
            nodeName: "InlineDoor",
            interactableId: "demo.inline_door",
            defaultOptionId: "enter",
            candidatePriority: 12,
            options:
            [
                CreateOptionConfig("enter", InteractionTriggerSources.Both, priority: 8, InteractionCompletionMode.External),
                CreateOptionConfig("knock", InteractionTriggerSources.Manual, priority: 3, InteractionCompletionMode.Immediate),
            ]);
        templateHost.AddChild(templateNode);
        templateNode.Owner = templateHost;

        var packed = new PackedScene();
        Error packError = packed.Pack(templateHost);
        templateHost.QueueFree();
        if (packError != Error.Ok)
        {
            return $"PackedScene.Pack failed for inline interaction config: {packError}.";
        }

        var sharedSystem = new InteractionSystem();
        var instantiatedHost = packed.Instantiate<SceneInteractionHost>();
        instantiatedHost.SetInteractionSystem(sharedSystem);
        context.ScenarioRoot.AddChild(instantiatedHost);
        await context.WaitProcessFramesAsync(1);

        var doorId = new InteractableId("demo.inline_door");
        if (!instantiatedHost.TryGetRegisteredNode(doorId, out SceneInteractableNode? clonedNode)
            || !sharedSystem.IsRegistered(doorId))
        {
            return "Instantiated inline PackedScene did not auto-register SceneInteractableNode into injected InteractionSystem.";
        }

        if (clonedNode.CandidatePriority != 12
            || !string.Equals(clonedNode.DefaultOptionId, "enter", StringComparison.Ordinal)
            || clonedNode.Options.Count != 2
            || !string.IsNullOrEmpty(clonedNode.Options[0].ResourcePath)
            || !string.Equals(clonedNode.Options[0].OptionId, "enter", StringComparison.Ordinal)
            || clonedNode.Options[0].AllowedSources != InteractionTriggerSources.Both
            || clonedNode.Options[0].Priority != 8
            || clonedNode.Options[0].CompletionMode != InteractionCompletionMode.External
            || !string.Equals(clonedNode.Options[1].OptionId, "knock", StringComparison.Ordinal)
            || clonedNode.Options[1].AllowedSources != InteractionTriggerSources.Manual
            || clonedNode.Options[1].Priority != 3
            || clonedNode.Options[1].CompletionMode != InteractionCompletionMode.Immediate)
        {
            return "Inline SceneInteractionOptionConfig fields did not survive PackedScene round-trip intact.";
        }

        // Unloading host must unregister managed nodes cleanly from the shared InteractionSystem.
        instantiatedHost.QueueFree();
        await context.WaitProcessFramesAsync(1);
        if (sharedSystem.IsRegistered(doorId))
        {
            return "Unloading SceneInteractionHost left residual interactable registration in injected InteractionSystem.";
        }

        return null;
    }

    private static SceneInteractableNode CreateInteractableNode(
        string nodeName,
        string interactableId,
        string defaultOptionId,
        int candidatePriority,
        SceneInteractionOptionConfig[] options) =>
        InteractionVerificationSceneHelper.CreateInteractableNode(
            nodeName,
            interactableId,
            defaultOptionId,
            candidatePriority,
            options);

    private static SceneInteractionOptionConfig CreateOptionConfig(
        string optionId,
        InteractionTriggerSources allowedSources,
        int priority,
        InteractionCompletionMode completionMode) =>
        InteractionVerificationSceneHelper.CreateOptionConfig(
            optionId,
            allowedSources,
            priority,
            completionMode);

    private static bool HasSpecCode(InteractionValidationReport report, string code) =>
        report.Diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static string FormatSpecCodes(InteractionValidationReport report) =>
        string.Join(", ", report.Diagnostics.Select(d => d.Code));

    private static bool ContainsWarningCode(string[] warnings, string code) =>
        warnings.Any(w => w.Contains(code, StringComparison.Ordinal));

    private static bool HasSceneDiagnostic(SceneInteractionValidationReport report, string nodePath, string code) =>
        report.Diagnostics.Any(d =>
            string.Equals(d.NodePath, nodePath, StringComparison.Ordinal)
            && string.Equals(d.Code, code, StringComparison.Ordinal));

    private static string FormatSceneDiagnostics(SceneInteractionValidationReport report) =>
        string.Join("; ", report.Diagnostics.Select(d => $"{d.NodePath}:{d.Code}"));
}
