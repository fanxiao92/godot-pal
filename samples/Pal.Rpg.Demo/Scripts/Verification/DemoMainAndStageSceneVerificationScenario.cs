using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;
using Pal.Rpg.Demo.Runtime;
using Pal.Rpg.Demo.UI;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Real-scene headless verification for Ticket #915:
/// loads and instantiates both <c>res://Scenes/InteractionStage2D.tscn</c> (standalone) and
/// <c>res://Scenes/DemoMain.tscn</c> (dual-tab F5 main scene), verifying zero missing scripts/resources,
/// Tab 1 progression/snapshot regression safety, Tab 2 initial bad-config diagnostics and one-click
/// repair, real 2D movement/facing/layer isolation/dual-source pull, dynamic conditions, external
/// candidate feed, and unload-and-rebuild safety with monotonic handle continuity.
/// </summary>
public sealed class DemoMainAndStageSceneVerificationScenario : IDemoVerificationScenario
{
    private const string DemoMainScenePath = "res://Scenes/DemoMain.tscn";
    private const string InteractionStageScenePath = InteractionDemoTabController.StageScenePath;

    public string Name => "demo-main-and-stage-scene";

    public async Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        string? standaloneError = await VerifyStandaloneStageSceneAsync(context);
        if (standaloneError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, standaloneError);
        }

        string? mainSceneError = await VerifyRealDemoMainSceneAsync(context);
        if (mainSceneError is not null)
        {
            return DemoVerificationOutcome.Fail(Name, mainSceneError);
        }

        return DemoVerificationOutcome.Pass(
            Name,
            "Verified standalone InteractionStage2D.tscn and dual-tab DemoMain.tscn (Tab 1 snapshot round-trip, Tab 2 diagnostics/repair, 2D pull, dynamic conditions, external feed, and rebuild safety).");
    }

    private static async Task<string?> VerifyStandaloneStageSceneAsync(DemoVerificationContext context)
    {
        PackedScene? packedStage = GD.Load<PackedScene>(InteractionStageScenePath);
        if (packedStage is null)
        {
            return $"Failed to load PackedScene '{InteractionStageScenePath}'.";
        }

        InteractionStageController? stage = packedStage.InstantiateOrNull<InteractionStageController>();
        if (stage is null)
        {
            return $"Failed to instantiate '{InteractionStageScenePath}' as InteractionStageController.";
        }

        try
        {
            context.ScenarioRoot.AddChild(stage);
            await context.WaitProcessFramesAsync(2);
            await context.WaitPhysicsFramesAsync(2);

            if (stage.VillageNpc is null
                || stage.TreasureChest is null
                || stage.LockedDoor is null
                || stage.FloorPlate is null
                || stage.BrokenSignpost is null)
            {
                return "Standalone InteractionStage2D.tscn is missing one or more expected SceneInteractableNode children.";
            }

            if (stage.VillageNpc.Options.Count != 2
                || stage.TreasureChest.Options.Count != 2
                || stage.LockedDoor.Options.Count != 2
                || stage.FloorPlate.Options.Count != 1
                || stage.BrokenSignpost.Options.Count != 1)
            {
                return "Inline SceneInteractionOptionConfig sub-resources did not deserialize with expected counts.";
            }

            SceneInteractionOptionConfig? plateOption = stage.FloorPlate.Options[0];
            if (plateOption is null
                || !string.Equals(plateOption.OptionId, "step_activate", StringComparison.Ordinal)
                || plateOption.AllowedSources != InteractionTriggerSources.Contact)
            {
                return "FloorPlate inline option sub-resource did not preserve OptionId/AllowedSources.";
            }

            SceneInteractionValidationReport initialReport = stage.Host.LastValidationReport;
            if (initialReport.IsValid
                || initialReport.InspectedNodeCount != 5
                || initialReport.ValidNodeCount != 4
                || initialReport.InvalidNodeCount != 1
                || stage.Host.RegisteredNodeCount != 4)
            {
                return $"Standalone stage initial validation unexpected: inspected={initialReport.InspectedNodeCount}, valid={initialReport.ValidNodeCount}, invalid={initialReport.InvalidNodeCount}, registered={stage.Host.RegisteredNodeCount}.";
            }

            bool hasUnknownDefaultDiag = initialReport.Diagnostics.Any(d =>
                string.Equals(d.NodePath, "BrokenSignpost", StringComparison.Ordinal)
                && string.Equals(d.Code, InteractableSpecValidationCodes.UnknownDefaultOptionReference, StringComparison.Ordinal));
            if (!hasUnknownDefaultDiag)
            {
                return "Standalone stage diagnostics did not report UnknownDefaultOptionReference on BrokenSignpost.";
            }

            string[] nodeWarnings = stage.BrokenSignpost._GetConfigurationWarnings();
            string[] hostWarnings = stage.Host._GetConfigurationWarnings();
            if (!nodeWarnings.Any(w => w.Contains(InteractableSpecValidationCodes.UnknownDefaultOptionReference, StringComparison.Ordinal))
                || !hostWarnings.Any(w => w.Contains(InteractableSpecValidationCodes.UnknownDefaultOptionReference, StringComparison.Ordinal)))
            {
                return "Standalone stage _GetConfigurationWarnings() did not surface UnknownDefaultOptionReference on both node and host.";
            }

            InteractionResult repairResult = stage.RepairBrokenSignpost();
            if (!repairResult.IsSuccess)
            {
                return $"Standalone RepairBrokenSignpost() failed: {repairResult.FailureReason} ({repairResult.Message}).";
            }

            if (!stage.Host.LastValidationReport.IsValid
                || stage.Host.LastValidationReport.Diagnostics.Count != 0
                || stage.Host.RegisteredNodeCount != 5
                || stage.BrokenSignpost._GetConfigurationWarnings().Length != 0
                || stage.Host._GetConfigurationWarnings().Length != 0)
            {
                return "Standalone stage did not clear all diagnostics/warnings after RepairBrokenSignpost().";
            }

            return null;
        }
        finally
        {
            if (GodotObject.IsInstanceValid(stage))
            {
                stage.Host.UnloadCleanup();
                DemoNodeCleanup.DetachAndQueueFree(stage, context.ScenarioRoot);
            }

            await context.WaitProcessFramesAsync(1);
        }
    }

    private static async Task<string?> VerifyRealDemoMainSceneAsync(DemoVerificationContext context)
    {
        PackedScene? packedMain = GD.Load<PackedScene>(DemoMainScenePath);
        if (packedMain is null)
        {
            return $"Failed to load PackedScene '{DemoMainScenePath}'.";
        }

        DemoShellController? shell = packedMain.InstantiateOrNull<DemoShellController>();
        if (shell is null)
        {
            return $"Failed to instantiate '{DemoMainScenePath}' as DemoShellController.";
        }

        try
        {
            context.ScenarioRoot.AddChild(shell);
            await context.WaitProcessFramesAsync(2);

            if (shell.IsBootstrapVerificationHost)
            {
                return "Scenario-instantiated DemoMain.tscn erroneously flagged itself as bootstrap verification host.";
            }

            if (shell.MainTabs is null || shell.MainTabs.GetTabCount() != 2)
            {
                return $"DemoMain.tscn expected top-level TabContainer with 2 tabs, got {shell.MainTabs?.GetTabCount() ?? -1}.";
            }

            // Tab 1 regression verification
            DemoMainController? tab1 = shell.CharacterRpgTab;
            if (tab1 is null || !tab1.HasInitializedSession || tab1.Session is null)
            {
                return "Tab 1 (DemoMainController) failed to initialize RpgDemoSession.";
            }

            string[] requiredTab1Nodes =
            [
                "%TitleLabel",
                "%StatusLabel",
                "%FeedbackLabel",
                "%ProgressionContent",
                "%AttributesContent",
                "%EquipmentContent",
                "%SnapshotContent",
            ];
            for (int i = 0; i < requiredTab1Nodes.Length; i++)
            {
                if (tab1.GetNodeOrNull(requiredTab1Nodes[i]) is null)
                {
                    return $"Tab 1 missing expected bound control '{requiredTab1Nodes[i]}'.";
                }
            }

            RpgDemoSession rpgSession = tab1.Session;
            DemoActionResult presetRes = rpgSession.ApplyPresetDynamicMaxHpRoundTrip();
            DemoActionResult exportRes = rpgSession.ExportSnapshot();
            DemoActionResult scrambleRes = rpgSession.ScrambleState();
            DemoActionResult restoreRes = rpgSession.RestoreSnapshot();
            DemoSessionViewModel vm = rpgSession.BuildViewModel();
            if (!presetRes.IsSuccess
                || !exportRes.IsSuccess
                || !scrambleRes.IsSuccess
                || !restoreRes.IsSuccess
                || !vm.Snapshot.HasSnapshot
                || string.IsNullOrWhiteSpace(vm.Snapshot.LastRestoreComparisonLine))
            {
                return $"Tab 1 atomic snapshot round-trip failed: preset={presetRes.IsSuccess}, export={exportRes.IsSuccess}, scramble={scrambleRes.IsSuccess}, restore={restoreRes.IsSuccess}.";
            }

            // Switch to Tab 2 and verify end-to-end real stage interactions
            InteractionDemoTabController? tab2 = shell.InteractionStageTab;
            if (tab2 is null || tab2.Stage is null)
            {
                return "Tab 2 (InteractionDemoTabController) failed to mount InteractionStage2D.";
            }

            shell.MainTabs.CurrentTab = 1;
            await context.WaitProcessFramesAsync(1);
            await context.WaitPhysicsFramesAsync(2);

            if (tab2.StageGeneration != 1
                || tab2.Stage.Host.RegisteredNodeCount != 4
                || tab2.Stage.Host.LastValidationReport.Diagnostics.Count != 1)
            {
                return $"Tab 2 initial stage state unexpected: gen={tab2.StageGeneration}, reg={tab2.Stage.Host.RegisteredNodeCount}, diags={tab2.Stage.Host.LastValidationReport.Diagnostics.Count}.";
            }

            // One-click repair
            InteractionResult? repairRes = tab2.RepairBrokenConfiguration();
            if (repairRes is null
                || !repairRes.Value.IsSuccess
                || !tab2.Stage.Host.LastValidationReport.IsValid
                || tab2.Stage.Host.RegisteredNodeCount != 5)
            {
                return "Tab 2 one-click RepairBrokenConfiguration() failed to clear diagnostics and register BrokenSignpost.";
            }

            // Layer 1 obstacle isolation check
            tab2.TeleportPlayer(InteractionStageController.ObstacleFrontPosition, Vector2.Up, "Obstacle");
            await context.WaitPhysicsFramesAsync(3);
            SceneInteractionSyncResult? obstacleSync = tab2.ExecuteManualCheck();
            if (obstacleSync is null
                || obstacleSync.SubmittedCandidates.Count != 0
                || obstacleSync.SelectionResult.Value?.HasFocus != false)
            {
                return "Layer 1 non-interactable obstacle leaked into Manual candidates.";
            }

            // Repaired BrokenSignpost manual check + Immediate interaction
            tab2.TeleportPlayer(InteractionStageController.SignpostFrontPosition, Vector2.Down, "Signpost");
            await context.WaitPhysicsFramesAsync(3);
            SceneInteractionSyncResult? signpostSync = tab2.ExecuteManualCheck();
            if (signpostSync?.SelectionResult.Value?.HasFocus != true
                || signpostSync.SelectionResult.Value.FocusedInteractableId != InteractionStageController.SignpostId
                || signpostSync.SelectionResult.Value.DefaultOption?.OptionId != InteractionStageController.SignpostReadOptionId)
            {
                return "Repaired BrokenSignpost was not focused after moving in front of it and executing Manual check.";
            }

            InteractionRequestResult? signpostReq = tab2.RequestDefaultInteraction(InteractionSource.Manual);
            InteractionResult<InteractionSession>? signpostApprove = tab2.ApproveLatestPendingRequest();
            if (signpostReq is null
                || !signpostReq.Value.IsSuccess
                || signpostApprove is null
                || !signpostApprove.Value.IsSuccess
                || signpostApprove.Value.Value?.Status != InteractionSessionStatus.Completed)
            {
                return "Repaired BrokenSignpost immediate default interaction did not complete cleanly.";
            }

            // VillageNpc manual check + External active session S1
            tab2.TeleportPlayer(InteractionStageController.NpcFrontPosition, Vector2.Left, "NPC");
            await context.WaitPhysicsFramesAsync(3);
            SceneInteractionSyncResult? npcSync = tab2.ExecuteManualCheck();
            if (npcSync?.SelectionResult.Value?.HasFocus != true
                || npcSync.SelectionResult.Value.FocusedInteractableId != InteractionStageController.NpcId)
            {
                return "VillageNpc was not focused after positioning and executing Manual check.";
            }

            InteractionRequestResult? npcReq = tab2.RequestDefaultInteraction(InteractionSource.Manual);
            InteractionResult<InteractionSession>? npcApprove = tab2.ApproveLatestPendingRequest();
            if (npcReq is null
                || !npcReq.Value.IsSuccess
                || npcApprove is null
                || !npcApprove.Value.IsSuccess
                || npcApprove.Value.Value is null
                || npcApprove.Value.Value.Status != InteractionSessionStatus.Active)
            {
                return "VillageNpc External session S1 did not become Active.";
            }

            InteractionSessionId oldSessionId = npcApprove.Value.Value.SessionId;

            // FloorPlate dynamic condition: false -> true in place without moving
            tab2.TeleportPlayer(InteractionStageController.FloorPlatePosition, Vector2.Down, "FloorPlate");
            await context.WaitPhysicsFramesAsync(3);
            SceneInteractionSyncResult? disarmedPlateSync = tab2.ExecuteContactCheck();
            if (disarmedPlateSync?.SelectionResult.Value?.HasFocus != false)
            {
                return "Disarmed FloorPlate should not produce Contact focus.";
            }

            tab2.SetFloorPlateArmed(true);
            SceneInteractionSyncResult? armedPlateSync = tab2.ExecuteContactCheck();
            if (armedPlateSync?.SelectionResult.Value?.HasFocus != true
                || armedPlateSync.SelectionResult.Value.FocusedInteractableId != InteractionStageController.PlateId)
            {
                return "Armed FloorPlate did not focus immediately on Contact check without moving.";
            }

            // External candidate direct feed without physical movement
            SceneInteractionSyncResult? externalSync = tab2.FeedExternalCandidates();
            if (externalSync?.SelectionResult.Value?.HasFocus != true
                || externalSync.SelectionResult.Value.FocusedInteractableId != InteractionStageController.ChestId)
            {
                return "FeedExternalCandidates() did not focus demo.chest.iron directly.";
            }

            // Unload and rebuild stage while S1 is Active and both Manual/Contact focus exist, spawning directly on armed FloorPlate.
            // Verify atomic UnloadCleanup() runs before RemoveChild so ZERO transient HasFocus==true fallback events occur.
            var rebuildSelectionEvents = new List<InteractionSelectionChangedEvent>();
            using (tab2.InteractionSystem.SubscribeSelectionChanged(evt => rebuildSelectionEvents.Add(evt)))
            {
                await tab2.RebuildStageAsync(spawnOnFloorPlateOverride: true);
            }

            if (rebuildSelectionEvents.Any(evt => evt.Current.HasFocus))
            {
                return "RebuildStageAsync emitted a transient SelectionChanged event with Current.HasFocus == true during stage unload.";
            }

            if (!rebuildSelectionEvents.Any(evt => evt.Previous.HasFocus && !evt.Current.HasFocus))
            {
                return "RebuildStageAsync did not emit expected atomic focus-cleared SelectionChanged event during stage unload.";
            }

            if (tab2.StageGeneration != 2 || tab2.Stage is null)
            {
                return $"RebuildStageAsync did not mount generation 2 stage (gen={tab2.StageGeneration}).";
            }

            if (tab2.InteractionSystem.HasActiveSession(InteractionDemoTabController.PlayerInteractorId)
                || tab2.InteractionSystem.PendingRequestCount != 0)
            {
                return "Stage unload/rebuild left active session or pending request alive.";
            }

            InteractionSelectionSnapshot postRebuildManual = tab2.InteractionSystem.GetSelection(
                InteractionDemoTabController.PlayerInteractorId,
                InteractionSource.Manual);
            InteractionSelectionSnapshot postRebuildContact = tab2.InteractionSystem.GetSelection(
                InteractionDemoTabController.PlayerInteractorId,
                InteractionSource.Contact);
            if (postRebuildManual.HasFocus || postRebuildContact.HasFocus)
            {
                return "Stage rebuild with player overlapping armed FloorPlate erroneously auto-triggered focus before explicit check.";
            }

            InteractionResult<InteractionSession>? staleAfterRebuild = tab2.TestStaleSessionCallback(useCancel: false);
            if (staleAfterRebuild is null || staleAfterRebuild.Value.IsSuccess)
            {
                return "Stale session callback unexpectedly succeeded after stage unload/rebuild.";
            }

            // Explicit Contact check now hits the overlapped armed FloorPlate and allocates strictly greater SessionId S2 > S1
            SceneInteractionSyncResult? postRebuildCheck = tab2.ExecuteContactCheck();
            if (postRebuildCheck?.SelectionResult.Value?.HasFocus != true
                || postRebuildCheck.SelectionResult.Value.FocusedInteractableId != InteractionStageController.PlateId)
            {
                return "Explicit Contact check after spawn-on-plate rebuild failed to focus FloorPlate.";
            }

            InteractionRequestResult? newReq = tab2.RequestDefaultInteraction(InteractionSource.Contact);
            InteractionResult<InteractionSession>? newApprove = tab2.ApproveLatestPendingRequest();
            if (newReq is null
                || !newReq.Value.IsSuccess
                || newApprove is null
                || !newApprove.Value.IsSuccess
                || newApprove.Value.Value is null
                || newApprove.Value.Value.Status != InteractionSessionStatus.Active
                || newApprove.Value.Value.SessionId.Value <= oldSessionId.Value)
            {
                return $"Post-rebuild session did not allocate strictly monotonic SessionId > {oldSessionId.Value}.";
            }

            InteractionSessionId newSessionId = newApprove.Value.Value.SessionId;
            if (tab2.CachedStaleSessionId != oldSessionId)
            {
                return $"Starting post-rebuild session S2 (#{newSessionId.Value}) overwrote latched pre-unload stale handle S1 (#{oldSessionId.Value}); cached={tab2.CachedStaleSessionId?.Value}.";
            }

            // Directly exercise the UI button entry points while S2 is Active to verify latched S1 fails safely without closing S2.
            InteractionResult<InteractionSession>? staleCompleteViaUi = tab2.TestStaleSessionCallback(useCancel: false);
            InteractionResult<InteractionSession>? staleCancelViaUi = tab2.TestStaleSessionCallback(useCancel: true);
            if (staleCompleteViaUi is null
                || staleCompleteViaUi.Value.IsSuccess
                || staleCancelViaUi is null
                || staleCancelViaUi.Value.IsSuccess
                || !tab2.InteractionSystem.TryGetActiveSession(InteractionDemoTabController.PlayerInteractorId, out InteractionSession? liveSession)
                || liveSession.SessionId != newSessionId)
            {
                return "UI TestStaleSessionCallback() with latched pre-unload S1 succeeded or interfered with active post-rebuild session S2.";
            }

            return null;
        }
        finally
        {
            if (GodotObject.IsInstanceValid(shell))
            {
                shell.InteractionStageTab?.Stage?.Host.UnloadCleanup();
                DemoNodeCleanup.DetachAndQueueFree(shell, context.ScenarioRoot);
            }

            await context.WaitProcessFramesAsync(1);
        }
    }
}
