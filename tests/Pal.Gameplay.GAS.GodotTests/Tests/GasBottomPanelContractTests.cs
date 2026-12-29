#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Godot;
using Pal.Gameplay.GAS;
using Pal.Gameplay.GAS.Godot;
using static GdUnit4.Assertions;

namespace Pal.Gameplay.GAS.GodotTests;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
public sealed class GasBottomPanelContractTests
{
    private const string BrokenLayer2Root = "res://Fixtures/BrokenLayer2Config";
    private const string NoTagCatalogRoot = "res://Fixtures/NoTagCatalogConfig";
    private const string GoldenConfigRoot = "res://Fixtures/PlaygroundGoldenConfig";

    [TestCase]
    public void Plugin_Lifecycle_MountsGasBottomPanel_AndReleasesSessionAndSubscriptionsOnDisableAndReload()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        Window root = tree.Root;
        int initialRootChildren = root.GetChildCount();

        var plugin = new GasEditorPlugin();
        root.AddChild(plugin);

        GasBottomPanel? firstPanel = plugin.GasBottomPanel;
        GasPlaygroundSession? firstSession = firstPanel?.Session;
        try
        {
            AssertThat(plugin.IsBottomPanelMounted).IsTrue();
            AssertThat(firstPanel).IsNotNull();
            AssertThat(firstPanel!.IsCleanedUp).IsFalse();
            AssertThat(firstSession).IsNotNull();

            GasResourceValidationReport? report = firstPanel.LoadDirectory(GoldenConfigRoot);
            AssertThat(report).IsNotNull();
            AssertThat(report!.Status).IsEqual(GasValidationStatus.Valid);
            AssertThat(firstSession!.IsReady).IsTrue();
            AssertThat(firstPanel.PlaygroundView.InteractiveBody.Visible).IsTrue();
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }
        }

        // Disable must completely release bottom panel, subscriptions, and session reference.
        AssertThat(plugin.IsBottomPanelMounted).IsFalse();
        AssertThat(plugin.BottomPanel).IsNull();
        AssertThat(plugin.GasBottomPanel).IsNull();
        AssertThat(plugin.GetChildCount()).IsEqual(0);
        AssertThat(firstPanel!.IsCleanedUp).IsTrue();
        AssertThat(firstPanel.Session).IsNull();
        AssertThat(firstPanel.IsQueuedForDeletion()).IsTrue();

        // Mutating the old detached session must not throw or touch the torn-down panel.
        GasResult detachedReset = firstSession!.Reset();
        AssertThat(detachedReset.IsSuccess).IsTrue();

        // Re-enable (reload) must create a brand-new panel & fresh session cleanly.
        root.AddChild(plugin);
        GasBottomPanel? secondPanel = plugin.GasBottomPanel;
        try
        {
            AssertThat(secondPanel).IsNotNull();
            AssertThat(secondPanel).IsNotEqual(firstPanel);
            AssertThat(secondPanel!.IsCleanedUp).IsFalse();
            AssertThat(secondPanel.Session).IsNotNull();
            AssertThat(secondPanel.Session).IsNotEqual(firstSession);

            GasResourceValidationReport? reloadReport = secondPanel.LoadDirectory(GoldenConfigRoot);
            AssertThat(reloadReport).IsNotNull();
            AssertThat(reloadReport!.Status).IsEqual(GasValidationStatus.Valid);
            AssertThat(secondPanel.Session!.IsReady).IsTrue();
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }
        }

        AssertThat(plugin.IsBottomPanelMounted).IsFalse();
        AssertThat(secondPanel!.IsCleanedUp).IsTrue();
        AssertThat(secondPanel.Session).IsNull();
        AssertThat(secondPanel.IsQueuedForDeletion()).IsTrue();
        AssertThat(root.GetChildCount()).IsEqual(initialRootChildren);

        GasGodotTestHelpers.FreeDetached(firstPanel);
        GasGodotTestHelpers.FreeDetached(secondPanel);
        GasGodotTestHelpers.FreeDetached(plugin);
    }

    [TestCase]
    public void Panel_BrokenLayer2Config_ShowsInvalidStatusBlocksPlaygroundAndNavigatesToExactTres()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        Window root = tree.Root;
        var plugin = new GasEditorPlugin();
        root.AddChild(plugin);
        GasBottomPanel? panel = plugin.GasBottomPanel;

        try
        {
            var navigated = new List<GasResourceValidationDiagnostic>();
            panel!.DiagnosticNavigator = diag => navigated.Add(diag);

            panel.DirectoryPathEdit.Text = BrokenLayer2Root;
            panel.ValidateButton.EmitSignal(BaseButton.SignalName.Pressed);

            GasResourceValidationReport? report = panel.Session!.ValidationReport;
            AssertThat(report).IsNotNull();
            AssertThat(report!.Status).IsEqual(GasValidationStatus.Invalid);
            AssertThat(report.HasErrors).IsTrue();
            AssertThat(panel.Session.IsReady).IsFalse();

            // Status summary reflects Invalid and exact error/warning counts.
            string summary = panel.StatusSummaryLabel.Text;
            AssertThat(summary.Contains("Invalid", StringComparison.Ordinal)).IsTrue();
            AssertThat(summary.Contains($"Errors: {report.ErrorCount}", StringComparison.Ordinal)).IsTrue();
            AssertThat(summary.Contains($"Warnings: {report.WarningCount}", StringComparison.Ordinal)).IsTrue();

            // Validation tab lists every diagnostic with path & field details.
            AssertThat(panel.ValidationView.DisplayedDiagnostics.Count).IsEqual(report.Diagnostics.Count);
            AssertThat(panel.ValidationView.DisplayedDiagnostics.Count).IsGreater(0);

            // Playground tab is gated & blocked with a jump button back to Validation tab.
            panel.ShowPlaygroundTab();
            AssertThat(panel.MainTabs.CurrentTab).IsEqual(GasBottomPanel.PlaygroundTabIndex);
            AssertThat(panel.PlaygroundView.IsBlockedByErrors).IsTrue();
            AssertThat(panel.PlaygroundView.ErrorBannerContainer.Visible).IsTrue();
            AssertThat(panel.PlaygroundView.InteractiveBody.Visible).IsFalse();
            AssertThat(panel.PlaygroundView.UnverifiedBannerContainer.Visible).IsFalse();

            panel.PlaygroundView.JumpToDiagnosticsButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.MainTabs.CurrentTab).IsEqual(GasBottomPanel.ValidationTabIndex);

            // Selecting/activating a diagnostic row invokes the navigation hook with exact .tres & Resource.
            int targetRowIndex = -1;
            for (int i = 0; i < report.Diagnostics.Count; i++)
            {
                if (report.Diagnostics[i].ResourcePath.EndsWith(".tres", StringComparison.OrdinalIgnoreCase))
                {
                    targetRowIndex = i;
                    break;
                }
            }

            AssertThat(targetRowIndex).IsGreaterEqual(0);
            bool triggered = panel.ValidationView.SelectDiagnosticRow(targetRowIndex);
            AssertThat(triggered).IsTrue();
            AssertThat(navigated.Count).IsEqual(1);

            GasResourceValidationDiagnostic expected = report.Diagnostics[targetRowIndex];
            GasResourceValidationDiagnostic actual = navigated[0];
            AssertThat(actual.ResourcePath).IsEqual(expected.ResourcePath);
            AssertThat(actual.Code).IsEqual(expected.Code);
            AssertThat(actual.FieldPath).IsEqual(expected.FieldPath);

            Resource? resolved = GasEditorNavigation.ResolveDiagnosticResource(actual);
            AssertThat(resolved).IsNotNull();
            Resource? cachedReuse = ResourceLoader.Load<Resource>(actual.ResourcePath, cacheMode: ResourceLoader.CacheMode.Reuse);
            AssertThat(ReferenceEquals(resolved, cachedReuse)).IsTrue();
            if (expected.Resource is not null)
            {
                AssertThat(actual.Resource).IsEqual(expected.Resource);
                AssertThat(ReferenceEquals(resolved, actual.Resource)).IsFalse();
            }

            // Default EditorInterface navigation must safely return false headless (no crash).
            bool editorNavResult = GasEditorNavigation.NavigateToDiagnostic(actual);
            AssertThat(editorNavResult).IsFalse();

            // Verify CacheMode.Reuse resolution when Diagnostic.Resource is null.
            var nullResourceDiag = actual with { Resource = null };
            Resource? fallbackLoaded = GasEditorNavigation.ResolveDiagnosticResource(nullResourceDiag);
            AssertThat(fallbackLoaded).IsNotNull();
            AssertThat(ReferenceEquals(fallbackLoaded, cachedReuse)).IsTrue();
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }

            GasGodotTestHelpers.FreeDetached(panel);
            GasGodotTestHelpers.FreeDetached(plugin);
        }
    }

    [TestCase]
    public void Panel_NoTagCatalogConfig_ShowsUnverifiedBannerAndAllowsPlaygroundLaunch()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        Window root = tree.Root;
        var plugin = new GasEditorPlugin();
        root.AddChild(plugin);
        GasBottomPanel? panel = plugin.GasBottomPanel;

        try
        {
            panel!.DirectoryPathEdit.Text = NoTagCatalogRoot;
            panel.ValidateButton.EmitSignal(BaseButton.SignalName.Pressed);

            AssertThat(panel.Session!.ValidationStatus).IsEqual(GasValidationStatus.Unverified);
            AssertThat(panel.Session.IsReady).IsTrue();
            AssertThat(panel.Session.IsUnverified).IsTrue();
            AssertThat(panel.StatusSummaryLabel.Text.Contains("Unverified", StringComparison.Ordinal)).IsTrue();

            AssertThat(panel.PlaygroundView.IsBlockedByErrors).IsFalse();
            AssertThat(panel.PlaygroundView.ErrorBannerContainer.Visible).IsFalse();
            AssertThat(panel.PlaygroundView.UnverifiedBannerContainer.Visible).IsTrue();
            AssertThat(panel.PlaygroundView.InteractiveBody.Visible).IsTrue();

            // Reload button re-validates the same directory cleanly.
            panel.ReloadButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.ValidationStatus).IsEqual(GasValidationStatus.Unverified);
            AssertThat(panel.Session.IsReady).IsTrue();
            AssertThat(panel.PlaygroundView.UnverifiedBannerContainer.Visible).IsTrue();
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }

            GasGodotTestHelpers.FreeDetached(panel);
            GasGodotTestHelpers.FreeDetached(plugin);
        }
    }

    [TestCase]
    public void Panel_PlaygroundGoldenConfig_ForwardsAllUiActionsToSession_AndPreservesTresHashes()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(GoldenConfigRoot);
        AssertThat(hashesBefore.Count).IsEqual(9);

        var tree = (SceneTree)Engine.GetMainLoop();
        Window root = tree.Root;
        var plugin = new GasEditorPlugin();
        root.AddChild(plugin);
        GasBottomPanel? panel = plugin.GasBottomPanel;

        try
        {
            GasPlaygroundPanelView pg = panel!.PlaygroundView;
            GasUnitInspectorView inspector = pg.UnitInspectorView;
            GasCasterAbilitiesView abilities = pg.CasterAbilitiesView;

            // Load valid config through top bar UI.
            panel.DirectoryPathEdit.Text = GoldenConfigRoot;
            panel.ValidateButton.EmitSignal(BaseButton.SignalName.Pressed);

            AssertThat(panel.Session!.ValidationStatus).IsEqual(GasValidationStatus.Valid);
            AssertThat(panel.StatusSummaryLabel.Text.Contains("Valid", StringComparison.Ordinal)).IsTrue();
            AssertThat(pg.InteractiveBody.Visible).IsTrue();
            AssertThat(pg.ErrorBannerContainer.Visible).IsFalse();
            AssertThat(pg.UnverifiedBannerContainer.Visible).IsFalse();

            // 1. Unit Roster: Add Target 2, Clear & Select All, Inspect Target 2, then back to Caster.
            pg.NewTargetNameEdit.Text = "Target 2 (Fire Ward)";
            pg.AddTargetButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.Targets.Count).IsEqual(2);
            AssertThat(panel.Session.SelectedTargets.Count).IsEqual(2);

            pg.ClearSelectionButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.SelectedTargets.Count).IsEqual(0);

            pg.SelectAllTargetsButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.SelectedTargets.Count).IsEqual(2);

            string target2Id = panel.Session.Targets[1].UnitId;
            AssertThat(pg.TriggerInspectUnit(target2Id)).IsTrue();
            AssertThat(panel.Session.InspectedUnitId).IsEqual(target2Id);

            // 2. Grant direct tag on Target 2 (State.FireImmune) via UI form -> check TagsTree -> test Revoke.
            inspector.TagInputEdit.Text = "State.FireImmune";
            inspector.TagSourceIdEdit.Text = "equip.fire_ward_ring";
            inspector.TagSourceCategoryEdit.Text = "Equipment";
            inspector.GrantTagButton.EmitSignal(BaseButton.SignalName.Pressed);

            GasPlaygroundUnitSnapshot target2Snap = panel.Session.GetUnitSnapshot(target2Id)!;
            AssertThat(target2Snap.TagGrants.Count).IsEqual(1);
            AssertThat(target2Snap.TagGrants[0].IsDirectGrant).IsTrue();
            AssertThat(CountTreeChildren(inspector.TagsTree)).IsEqual(1);

            // Switch inspection back to Caster.
            AssertThat(pg.TriggerInspectUnit(GasPlaygroundSession.CasterUnitId)).IsTrue();
            AssertThat(panel.Session.InspectedUnitId).IsEqual(GasPlaygroundSession.CasterUnitId);

            // 3. Edit Caster MP BaseValue in memory via UI form (MP clamps to [0, MaxMP=100]) -> verify AttributesTree.
            AssertThat(inspector.SelectAttributeForEdit("MP")).IsTrue();
            inspector.BaseValueEdit.Text = "80";
            inspector.ApplyBaseValueButton.EmitSignal(BaseButton.SignalName.Pressed);

            GasPlaygroundUnitSnapshot casterSnap = panel.Session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!;
            AssertThat(casterSnap.TryGetAttributeBreakdown("MP", out AttributeBreakdown? mpBreakdown)).IsTrue();
            AssertThat(mpBreakdown!.BaseValue).IsEqual(80.0);
            AssertThat(CountTreeChildren(inspector.AttributesTree)).IsEqual(casterSnap.Attributes.Count);

            // 4. Apply dual-source non-stacking effect (Source B: 3 steps +25; Source A: Infinite +12) via UI form.
            AssertThat(inspector.SelectEffectForApply("effect.empower")).IsTrue();
            inspector.EffectSourceIdEdit.Text = "potion.empower_3step";
            inspector.EffectSourceCategoryEdit.Text = "Consumable";
            inspector.DurationModeOption.Selected = (int)GasEffectDurationOverrideMode.PositiveSteps;
            inspector.DurationStepsSpinBox.Value = 3;
            inspector.EffectParametersEdit.Text = "empower_bonus=25";
            inspector.ApplyEffectButton.EmitSignal(BaseButton.SignalName.Pressed);

            inspector.EffectSourceIdEdit.Text = "aura.permanent_banner";
            inspector.EffectSourceCategoryEdit.Text = "Aura";
            inspector.DurationModeOption.Selected = (int)GasEffectDurationOverrideMode.Infinite;
            inspector.EffectParametersEdit.Text = "empower_bonus=12";
            inspector.ApplyEffectButton.EmitSignal(BaseButton.SignalName.Pressed);

            // Effective vs Suppressed separation clearly visible in dedicated trees.
            AssertThat(CountTreeChildren(inspector.EffectiveEffectsTree)).IsEqual(1);
            AssertThat(CountTreeChildren(inspector.SuppressedEffectsTree)).IsEqual(1);

            // 5. Grant Caster Ability from two sources (deduplication), inspect live precheck, and Activate AOE!
            AssertThat(abilities.SelectAbilityForGrant("ability.fire_nova")).IsTrue();
            abilities.AbilitySourceIdEdit.Text = "class.pyromancer";
            abilities.AbilitySourceCategoryEdit.Text = "Class";
            abilities.GrantAbilityButton.EmitSignal(BaseButton.SignalName.Pressed);

            abilities.AbilitySourceIdEdit.Text = "tome.fire_scroll";
            abilities.AbilitySourceCategoryEdit.Text = "Item";
            abilities.GrantAbilityButton.EmitSignal(BaseButton.SignalName.Pressed);

            // Deduplicated to 1 ability row with 2 grants, Ready before cast.
            AssertThat(CountTreeChildren(abilities.GrantedAbilitiesTree)).IsEqual(1);
            AssertThat(abilities.SelectGrantedAbility("ability.fire_nova")).IsTrue();
            AssertThat(abilities.PrecheckStatusLabel.Text.Contains("Ready", StringComparison.Ordinal)).IsTrue();

            abilities.ActivationParametersEdit.Text = "fire_damage=-30, burn_tick=-5";
            abilities.ActivateAbilityButton.EmitSignal(BaseButton.SignalName.Pressed);

            // Activation committed: Target 1 hit, Target 2 immune, Caster on shared cooldown.
            AssertThat(panel.Session.LastActivationOutcome).IsNotNull();
            AssertThat(panel.Session.LastActivationOutcome!.WasCommitted).IsTrue();
            AssertThat(abilities.LastActivationResultText.Text.Contains("Committed", StringComparison.Ordinal)).IsTrue();
            AssertThat(abilities.LastActivationResultText.Text.Contains(GasPlaygroundSession.CustomExecutionRuntimeNote, StringComparison.Ordinal)).IsTrue();
            AssertThat(abilities.PrecheckStatusLabel.Text.Contains(GasFailureReason.ActivationRequirementNotMet.ToString(), StringComparison.Ordinal)).IsTrue();

            // 6. Step advancement (+1 and +N) via UI controls.
            pg.StepScopeOption.Selected = (int)GasPlaygroundStepScope.Global;
            pg.StepPlusOneButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.GlobalStepCount).IsEqual(1);

            pg.StepCountSpinBox.Value = 2;
            pg.StepPlusNButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.GlobalStepCount).IsEqual(3);

            // After 3 steps: Source B expired, Source A promoted to Effective, cooldown expired -> Ready again!
            AssertThat(CountTreeChildren(inspector.EffectiveEffectsTree)).IsEqual(1);
            AssertThat(CountTreeChildren(inspector.SuppressedEffectsTree)).IsEqual(0);
            AssertThat(abilities.PrecheckStatusLabel.Text.Contains("Ready", StringComparison.Ordinal)).IsTrue();

            // 6b. Revoke promoted effect by handle via UI button, plus single-unit step scope & direct tag revoke.
            AssertThat(inspector.SelectEffectiveEffectRow(0)).IsTrue();
            inspector.RevokeSelectedEffectHandleButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(CountTreeChildren(inspector.EffectiveEffectsTree)).IsEqual(0);

            // Revoke one ability grant by handle and remaining by source.
            abilities.RevokeSelectedAbilityHandleButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(CountTreeChildren(abilities.GrantedAbilitiesTree)).IsEqual(1);
            abilities.AbilitySourceIdEdit.Text = "tome.fire_scroll";
            abilities.AbilitySourceCategoryEdit.Text = "Item";
            abilities.RevokeAbilityBySourceButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(CountTreeChildren(abilities.GrantedAbilitiesTree)).IsEqual(0);

            // Inspect Target 2, test single-unit step scope (GlobalStepCount unchanged), revoke direct tag, and remove Target 2.
            AssertThat(pg.TriggerInspectUnit(target2Id)).IsTrue();
            pg.StepScopeOption.Selected = (int)GasPlaygroundStepScope.InspectedUnit;
            pg.StepPlusOneButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.GlobalStepCount).IsEqual(3);

            AssertThat(inspector.SelectTagGrantRow(0)).IsTrue();
            inspector.RevokeSelectedTagHandleButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(CountTreeChildren(inspector.TagsTree)).IsEqual(0);

            AssertThat(pg.TriggerSetTargetChecked(target2Id, false)).IsTrue();
            AssertThat(panel.Session.SelectedTargets.Count).IsEqual(1);
            AssertThat(pg.TriggerRemoveTarget(target2Id)).IsTrue();
            AssertThat(panel.Session.Targets.Count).IsEqual(1);
            AssertThat(panel.Session.InspectedUnitId).IsEqual(GasPlaygroundSession.CasterUnitId);

            // 7. Read-only Operation Log & Clear Log.
            AssertThat(pg.OperationLogEdit.Editable).IsFalse();
            AssertThat(pg.OperationLogEdit.Text.Length).IsGreater(0);
            pg.ClearLogButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.OperationLog.Count).IsEqual(0);
            AssertThat(pg.OperationLogEdit.Text).IsEqual(string.Empty);

            // 8. Reset Sandbox button restores baseline cleanly.
            pg.ResetSandboxButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.GlobalStepCount).IsEqual(0);
            AssertThat(panel.Session.Targets.Count).IsEqual(1);
            AssertThat(panel.Session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!.EffectiveEffects.Count).IsEqual(0);
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }

            GasGodotTestHelpers.FreeDetached(panel);
            GasGodotTestHelpers.FreeDetached(plugin);
        }

        // Verify zero .tres mutations on disk.
        GasGodotTestHelpers.AssertTresHashesUnchanged(GoldenConfigRoot, hashesBefore);
    }

    [TestCase]
    public void EditorNavigation_DispatchNavigation_GuardsNonexistentPathsAndUsesCacheModeReuse()
    {
        var selectedPaths = new List<string>();
        var editedResources = new List<Resource>();

        // Nonexistent paths (missing attribute_set, missing root, missing tag_catalog) must NOT call SelectFile or EditResource.
        var missingAttrDiag = new GasResourceValidationDiagnostic(
            GasValidationSeverity.Error,
            GasResourceValidationCodes.MissingAttributeSet,
            "res://Fixtures/MissingAttributeSetConfig/attribute_set.tres",
            Resource: null,
            TargetId: "AttributeSet",
            FieldPath: string.Empty,
            Message: "Missing attribute set.");
        AssertThat(GasEditorNavigation.DispatchNavigation(missingAttrDiag, selectedPaths.Add, editedResources.Add)).IsFalse();
        AssertThat(selectedPaths.Count).IsEqual(0);
        AssertThat(editedResources.Count).IsEqual(0);

        var missingRootDiag = new GasResourceValidationDiagnostic(
            GasValidationSeverity.Error,
            GasResourceValidationCodes.MissingRootDirectory,
            "res://Fixtures/DoesNotExistAtAll",
            Resource: null,
            TargetId: "res://Fixtures/DoesNotExistAtAll",
            FieldPath: string.Empty,
            Message: "Missing root.");
        AssertThat(GasEditorNavigation.DispatchNavigation(missingRootDiag, selectedPaths.Add, editedResources.Add)).IsFalse();
        AssertThat(selectedPaths.Count).IsEqual(0);
        AssertThat(editedResources.Count).IsEqual(0);

        var missingCatalogDiag = new GasResourceValidationDiagnostic(
            GasValidationSeverity.Info,
            GameplayTagValidationCodes.CatalogUnverified,
            $"{NoTagCatalogRoot}/tag_catalog.tres",
            Resource: null,
            TargetId: "TagCatalog",
            FieldPath: string.Empty,
            Message: "Missing tag catalog.");
        AssertThat(GasEditorNavigation.DispatchNavigation(missingCatalogDiag, selectedPaths.Add, editedResources.Add)).IsFalse();
        AssertThat(selectedPaths.Count).IsEqual(0);
        AssertThat(editedResources.Count).IsEqual(0);

        // Virtual / unsaved resource (empty ResourcePath) falls back to diagnostic.Resource without calling SelectFile.
        var virtualEffect = new GasEffectResource { EffectId = "effect.virtual" };
        var virtualDiag = new GasResourceValidationDiagnostic(
            GasValidationSeverity.Error,
            GasResourceValidationCodes.InvalidResourceId,
            string.Empty,
            virtualEffect,
            TargetId: "Effect:virtual",
            FieldPath: "EffectId",
            Message: "Virtual resource diagnostic.");
        AssertThat(GasEditorNavigation.DispatchNavigation(virtualDiag, selectedPaths.Add, editedResources.Add)).IsTrue();
        AssertThat(selectedPaths.Count).IsEqual(0);
        AssertThat(editedResources.Count).IsEqual(1);
        AssertThat(ReferenceEquals(editedResources[0], virtualEffect)).IsTrue();

        // Existing .tres file selects path and edits the CacheMode.Reuse instance (NOT a detached IgnoreDeep copy).
        selectedPaths.Clear();
        editedResources.Clear();
        string existingPath = $"{GoldenConfigRoot}/attribute_set.tres";
        Resource? detachedCopy = ResourceLoader.Load<Resource>(existingPath, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        Resource? cachedInstance = ResourceLoader.Load<Resource>(existingPath, cacheMode: ResourceLoader.CacheMode.Reuse);
        var existingDiag = new GasResourceValidationDiagnostic(
            GasValidationSeverity.Error,
            AttributeValidationCodes.InvalidBounds,
            existingPath,
            detachedCopy,
            TargetId: "Attributes[0]",
            FieldPath: "Attributes[0].MinValue",
            Message: "Existing file diagnostic.");
        AssertThat(GasEditorNavigation.DispatchNavigation(existingDiag, selectedPaths.Add, editedResources.Add)).IsTrue();
        AssertThat(selectedPaths.Count).IsEqual(1);
        AssertThat(selectedPaths[0]).IsEqual(existingPath);
        AssertThat(editedResources.Count).IsEqual(1);
        AssertThat(ReferenceEquals(editedResources[0], cachedInstance)).IsTrue();
        AssertThat(ReferenceEquals(editedResources[0], detachedCopy)).IsFalse();
    }

    [TestCase]
    public void UnitInspector_RevokeBySource_HonorsTypedInputOverStickyTreeSelection()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        Window root = tree.Root;
        var plugin = new GasEditorPlugin();
        root.AddChild(plugin);
        GasBottomPanel? panel = plugin.GasBottomPanel;

        try
        {
            AssertThat(panel!.LoadDirectory(GoldenConfigRoot)!.Status).IsEqual(GasValidationStatus.Valid);
            GasUnitInspectorView inspector = panel.PlaygroundView.UnitInspectorView;

            // Grant two tags from distinct sources and select row 0 (src.tag_a) in TagsTree.
            inspector.TagInputEdit.Text = "State.FireImmune";
            inspector.TagSourceIdEdit.Text = "src.tag_a";
            inspector.TagSourceCategoryEdit.Text = "Buff";
            inspector.GrantTagButton.EmitSignal(BaseButton.SignalName.Pressed);

            inspector.TagInputEdit.Text = "State.Stunned";
            inspector.TagSourceIdEdit.Text = "src.tag_b";
            inspector.TagSourceCategoryEdit.Text = "Debuff";
            inspector.GrantTagButton.EmitSignal(BaseButton.SignalName.Pressed);

            AssertThat(inspector.SelectTagGrantRow(0)).IsTrue();

            // Even with row 0 (src.tag_a) selected, typing src.tag_b must revoke src.tag_b (NOT src.tag_a).
            inspector.TagSourceIdEdit.Text = "src.tag_b";
            inspector.TagSourceCategoryEdit.Text = "Debuff";
            inspector.RevokeTagsBySourceButton.EmitSignal(BaseButton.SignalName.Pressed);

            GasPlaygroundUnitSnapshot snapAfterTypedTagRevoke = panel.Session!.GetInspectedUnitSnapshot()!;
            AssertThat(snapAfterTypedTagRevoke.TagGrants.Count).IsEqual(1);
            AssertThat(snapAfterTypedTagRevoke.TagGrants[0].Source.Id).IsEqual("src.tag_a");

            // Clearing typed input falls back to selected row's source (src.tag_a).
            AssertThat(inspector.SelectTagGrantRow(0)).IsTrue();
            inspector.TagSourceIdEdit.Text = string.Empty;
            inspector.TagSourceCategoryEdit.Text = string.Empty;
            inspector.RevokeTagsBySourceButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.GetInspectedUnitSnapshot()!.TagGrants.Count).IsEqual(0);

            // Same contract for effects: apply two effects from distinct sources, select row 0, type source B.
            AssertThat(inspector.SelectEffectForApply("effect.empower")).IsTrue();
            inspector.EffectSourceIdEdit.Text = "src.eff_a";
            inspector.EffectSourceCategoryEdit.Text = "Aura";
            inspector.DurationModeOption.Selected = (int)GasEffectDurationOverrideMode.Infinite;
            inspector.EffectParametersEdit.Text = "empower_bonus=20";
            inspector.ApplyEffectButton.EmitSignal(BaseButton.SignalName.Pressed);

            inspector.EffectSourceIdEdit.Text = "src.eff_b";
            inspector.EffectSourceCategoryEdit.Text = "Consumable";
            inspector.DurationModeOption.Selected = (int)GasEffectDurationOverrideMode.PositiveSteps;
            inspector.DurationStepsSpinBox.Value = 3;
            inspector.EffectParametersEdit.Text = "empower_bonus=10";
            inspector.ApplyEffectButton.EmitSignal(BaseButton.SignalName.Pressed);

            AssertThat(inspector.SelectEffectiveEffectRow(0)).IsTrue();
            inspector.EffectSourceIdEdit.Text = "src.eff_b";
            inspector.EffectSourceCategoryEdit.Text = "Consumable";
            inspector.RevokeEffectsBySourceButton.EmitSignal(BaseButton.SignalName.Pressed);

            GasPlaygroundUnitSnapshot snapAfterTypedEffRevoke = panel.Session.GetInspectedUnitSnapshot()!;
            AssertThat(snapAfterTypedEffRevoke.ActiveEffects.Count).IsEqual(1);
            AssertThat(snapAfterTypedEffRevoke.ActiveEffects[0].Source.Id).IsEqual("src.eff_a");

            // Clearing typed input falls back to selected effect row's source (src.eff_a).
            AssertThat(inspector.SelectEffectiveEffectRow(0)).IsTrue();
            inspector.EffectSourceIdEdit.Text = string.Empty;
            inspector.EffectSourceCategoryEdit.Text = string.Empty;
            inspector.RevokeEffectsBySourceButton.EmitSignal(BaseButton.SignalName.Pressed);
            AssertThat(panel.Session.GetInspectedUnitSnapshot()!.ActiveEffects.Count).IsEqual(0);
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }

            GasGodotTestHelpers.FreeDetached(panel);
            GasGodotTestHelpers.FreeDetached(plugin);
        }
    }

    [TestCase]
    public void BottomPanel_ReloadCurrentDirectory_WithTrailingSlash_CallsSessionReloadAndPreservesExecutorResolver()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        Window root = tree.Root;
        var plugin = new GasEditorPlugin();
        root.AddChild(plugin);
        GasBottomPanel? panel = plugin.GasBottomPanel;

        try
        {
            int customInvocations = 0;
            AbilityExecutionCallback? Resolver(string abilityId) =>
                string.Equals(abilityId, "ability.fire_nova", StringComparison.OrdinalIgnoreCase)
                    ? _ => { customInvocations++; }
                    : null;

            GasResourceValidationReport? loadReport = panel!.LoadDirectory(GoldenConfigRoot, Resolver);
            AssertThat(loadReport).IsNotNull();
            AssertThat(loadReport!.Status).IsEqual(GasValidationStatus.Valid);

            // Add trailing slash in the path bar and trigger ReloadCurrentDirectory(); must still call _session.Reload().
            panel.DirectoryPathEdit.Text = GoldenConfigRoot + "/";
            GasResourceValidationReport? reloadReport = panel.ReloadCurrentDirectory();
            AssertThat(reloadReport).IsNotNull();
            AssertThat(reloadReport!.Status).IsEqual(GasValidationStatus.Valid);

            AssertThat(panel.Session!.GrantAbility("ability.fire_nova", new GrantSource("test.reload")).IsSuccess).IsTrue();
            GasPlaygroundActivationOutcome outcome = panel.Session.ActivateAbility(
                "ability.fire_nova",
                new Dictionary<string, double> { ["fire_damage"] = -10.0, ["burn_tick"] = -2.0 });
            AssertThat(outcome.WasCommitted).IsTrue();
            AssertThat(outcome.RawResult.CustomExecutionInvoked).IsTrue();
            AssertThat(customInvocations).IsEqual(1);
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }

            GasGodotTestHelpers.FreeDetached(panel);
            GasGodotTestHelpers.FreeDetached(plugin);
        }
    }

    [TestCase]
    public void InputParser_ParsesNamedParametersAndGrantSourcesDeterministically()
    {
        // Empty input yields null parameters (optional).
        AssertThat(GasPlaygroundInputParser.TryParseNamedParameters("   ", out IReadOnlyDictionary<string, double>? emptyParams, out string? emptyErr)).IsTrue();
        AssertThat(emptyParams).IsNull();
        AssertThat(emptyErr).IsNull();

        // Valid multi-entry input (comma, semicolon, newline).
        AssertThat(GasPlaygroundInputParser.TryParseNamedParameters("dmg=-30; bonus=12.5\ncrit=1.5, flat=4", out IReadOnlyDictionary<string, double>? parsed, out string? err)).IsTrue();
        AssertThat(err).IsNull();
        AssertThat(parsed).IsNotNull();
        AssertThat(parsed!.Count).IsEqual(4);
        AssertThat(parsed["dmg"]).IsEqual(-30.0);
        AssertThat(parsed["bonus"]).IsEqual(12.5);
        AssertThat(parsed["crit"]).IsEqual(1.5);
        AssertThat(parsed["flat"]).IsEqual(4.0);

        // Malformed / NaN / duplicate key (including case-insensitive duplicates) rejected cleanly.
        AssertThat(GasPlaygroundInputParser.TryParseNamedParameters("missing_equals", out _, out string? badFmt)).IsFalse();
        AssertThat(badFmt).IsNotNull();
        AssertThat(GasPlaygroundInputParser.TryParseNamedParameters("k=NaN", out _, out string? badNum)).IsFalse();
        AssertThat(badNum).IsNotNull();
        AssertThat(GasPlaygroundInputParser.TryParseNamedParameters("k=1, k=2", out _, out string? dupErr)).IsFalse();
        AssertThat(dupErr).IsNotNull();
        AssertThat(GasPlaygroundInputParser.TryParseNamedParameters("Power=10, power=20", out _, out string? caseDupErr)).IsFalse();
        AssertThat(caseDupErr).IsNotNull();

        // GrantSource parsing.
        AssertThat(GasPlaygroundInputParser.TryParseGrantSource("  src.1 ", " Buff ", out GrantSource validSrc, out _)).IsTrue();
        AssertThat(validSrc.Id).IsEqual("src.1");
        AssertThat(validSrc.Category).IsEqual("Buff");

        AssertThat(GasPlaygroundInputParser.TryParseGrantSource("   ", null, out _, out string? srcErr)).IsFalse();
        AssertThat(srcErr).IsNotNull();
    }

    private static int CountTreeChildren(Tree tree)
    {
        TreeItem? root = tree.GetRoot();
        if (root is null)
        {
            return 0;
        }

        int count = 0;
        TreeItem? child = root.GetFirstChild();
        while (child is not null)
        {
            count++;
            child = child.GetNext();
        }

        return count;
    }
}
