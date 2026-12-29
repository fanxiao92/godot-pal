#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Godot;
using Pal.Gameplay.GAS;
using Pal.Gameplay.GAS.Godot;
using static GdUnit4.Assertions;

namespace Pal.Gameplay.GAS.GodotTests;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
public sealed class GasPlaygroundSessionTests
{
    private const string ValidConfigRoot = "res://Fixtures/ValidConfig";
    private const string NoTagCatalogRoot = "res://Fixtures/NoTagCatalogConfig";
    private const string BrokenLayer1Root = "res://Fixtures/BrokenLayer1Config";
    private const string BrokenLayer2Root = "res://Fixtures/BrokenLayer2Config";
    private const string UnverifiedWithErrorsRoot = "res://Fixtures/UnverifiedWithErrorsConfig";

    [TestCase]
    public void Load_BrokenConfig_RefusesActiveStateRetainsDiagnosticsAndClearsStaleUnits()
    {
        var session = new GasPlaygroundSession();
        int stateChangedCount = 0;
        session.StateChanged += () => stateChangedCount++;

        AssertThat(session.IsReady).IsFalse();
        AssertThat(session.Units.Count).IsEqual(0);
        AssertThat(session.InspectedUnitId).IsEqual(string.Empty);

        // First load a valid config so active units exist.
        GasResourceValidationReport validReport = session.Load(ValidConfigRoot);
        AssertThat(validReport.Status).IsEqual(GasValidationStatus.Valid);
        AssertThat(session.IsReady).IsTrue();
        AssertThat(session.IsUnverified).IsFalse();
        AssertThat(session.Units.Count).IsEqual(2);
        AssertThat(session.Targets.Count).IsEqual(1);
        AssertThat(session.SelectedTargets.Count).IsEqual(1);
        AssertThat(session.InspectedUnitId).IsEqual(GasPlaygroundSession.CasterUnitId);
        AssertThat(stateChangedCount).IsEqual(1);

        // Now load a broken config: must refuse active state and clear previous units without leaking.
        GasResourceValidationReport brokenReport = session.Load(BrokenLayer1Root);
        AssertThat(brokenReport.HasErrors).IsTrue();
        AssertThat(brokenReport.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(session.IsReady).IsFalse();
        AssertThat(session.ValidationReport).IsEqual(brokenReport);
        AssertThat(session.ValidationStatus).IsEqual(GasValidationStatus.Invalid);
        AssertThat(session.Diagnostics.Count).IsGreater(0);
        AssertThat(session.SpecBundle).IsNull();
        AssertThat(session.Units.Count).IsEqual(0);
        AssertThat(session.Targets.Count).IsEqual(0);
        AssertThat(session.SelectedTargets.Count).IsEqual(0);
        AssertThat(session.InspectedUnitId).IsEqual(string.Empty);
        AssertThat(session.GetInspectedUnitSnapshot()).IsNull();
        AssertThat(session.Reset().IsFailure).IsTrue();
        AssertThat(stateChangedCount).IsEqual(2);
        AssertThat(session.OperationLog.Any(e => e.Kind == GasPlaygroundLogKind.Lifecycle && !e.IsSuccess)).IsTrue();

        // Also verify Layer-2 and UnverifiedWithErrors configs are blocked.
        GasResourceValidationReport brokenLayer2 = session.Load(BrokenLayer2Root);
        AssertThat(brokenLayer2.HasErrors).IsTrue();
        AssertThat(session.IsReady).IsFalse();

        GasResourceValidationReport unverifiedErrors = session.Load(UnverifiedWithErrorsRoot);
        AssertThat(unverifiedErrors.HasErrors).IsTrue();
        AssertThat(unverifiedErrors.IsUnverified).IsTrue();
        AssertThat(session.IsReady).IsFalse();
        AssertThat(session.IsUnverified).IsTrue();
    }

    [TestCase]
    public void Load_NoTagCatalogConfig_EntersActiveStateWithUnverifiedFlag()
    {
        var session = new GasPlaygroundSession();
        GasResourceValidationReport report = session.Load(NoTagCatalogRoot);

        AssertThat(report.Status).IsEqual(GasValidationStatus.Unverified);
        AssertThat(report.HasErrors).IsFalse();
        AssertThat(session.IsReady).IsTrue();
        AssertThat(session.IsUnverified).IsTrue();
        AssertThat(session.ValidationStatus).IsEqual(GasValidationStatus.Unverified);
        AssertThat(session.Diagnostics.Any(d => d.Code == GameplayTagValidationCodes.CatalogUnverified)).IsTrue();
        AssertThat(session.DeclaredTags.Count).IsEqual(0);
        AssertThat(session.Units.Count).IsEqual(2);
        AssertThat(session.Units[0].Kind).IsEqual(GasPlaygroundUnitKind.Caster);
        AssertThat(session.Units[1].Kind).IsEqual(GasPlaygroundUnitKind.Target);
        AssertThat(session.Units[1].IsSelectedForTargeting).IsTrue();
    }

    [TestCase]
    public void Reload_AfterFixingBrokenStagedConfig_TransitionsToReady()
    {
        using var staged = new ScopedStagedPlaygroundDirectory();
        string brokenAttrText = File.ReadAllText(ProjectSettings.GlobalizePath($"{BrokenLayer1Root}/attribute_set.tres"));
        string validAttrText = File.ReadAllText(ProjectSettings.GlobalizePath($"{NoTagCatalogRoot}/attribute_set.tres"));
        staged.WriteText("attribute_set.tres", brokenAttrText);

        var session = new GasPlaygroundSession();
        GasResourceValidationReport firstReport = session.Load(staged.ResRoot);
        AssertThat(firstReport.HasErrors).IsTrue();
        AssertThat(session.IsReady).IsFalse();

        // Fix attribute_set.tres on disk and call Reload().
        staged.WriteText("attribute_set.tres", validAttrText);
        GasResourceValidationReport reloadReport = session.Reload();
        AssertThat(reloadReport.HasErrors).IsFalse();
        AssertThat(reloadReport.Status).IsEqual(GasValidationStatus.Unverified);
        AssertThat(session.IsReady).IsTrue();
        AssertThat(session.IsUnverified).IsTrue();
        AssertThat(session.Units.Count).IsEqual(2);
    }

    [TestCase]
    public void UnitManagement_AddRemoveSelectInspectAndZeroTargetRoster_BehavesDeterministically()
    {
        var session = new GasPlaygroundSession();
        AssertThat(session.Load(ValidConfigRoot).IsValid).IsTrue();

        // Initial roster: Caster + Target 1 (checked by default), Caster inspected.
        AssertThat(session.Units.Count).IsEqual(2);
        string target1Id = session.Targets[0].UnitId;
        AssertThat(target1Id).IsEqual("target_1");
        AssertThat(session.Targets[0].DisplayName).IsEqual("Target 1");
        AssertThat(session.Targets[0].IsSelectedForTargeting).IsTrue();

        // Add Target 2 (default checked) and Target 3 (custom name, initially unchecked).
        GasPlaygroundUnitSummary target2 = session.AddTarget();
        GasPlaygroundUnitSummary target3 = session.AddTarget("Fire Immune Dummy", selectedForTargeting: false);
        AssertThat(target2.UnitId).IsEqual("target_2");
        AssertThat(target2.DisplayName).IsEqual("Target 2");
        AssertThat(target2.IsSelectedForTargeting).IsTrue();
        AssertThat(target3.UnitId).IsEqual("target_3");
        AssertThat(target3.DisplayName).IsEqual("Fire Immune Dummy");
        AssertThat(target3.IsSelectedForTargeting).IsFalse();
        AssertThat(session.Targets.Count).IsEqual(3);
        AssertThat(session.SelectedTargets.Select(t => t.UnitId).ToArray())
            .ContainsExactly("target_1", "target_2");

        // Toggle selection, SelectAllTargets, ClearTargetSelection.
        AssertThat(session.SetTargetSelected(target3.UnitId, true)).IsTrue();
        AssertThat(session.SetTargetSelected(GasPlaygroundSession.CasterUnitId, true)).IsFalse();
        AssertThat(session.SetTargetSelected("nonexistent", true)).IsFalse();
        AssertThat(session.SelectedTargets.Count).IsEqual(3);

        session.ClearTargetSelection();
        AssertThat(session.SelectedTargets.Count).IsEqual(0);

        session.SelectAllTargets();
        AssertThat(session.SelectedTargets.Count).IsEqual(3);

        // Switch inspected unit to Target 2, verify snapshot & AttributeBreakdown.
        AssertThat(session.SelectInspectedUnit(target2.UnitId)).IsTrue();
        AssertThat(session.InspectedUnitId).IsEqual(target2.UnitId);
        AssertThat(session.SelectInspectedUnit("missing")).IsFalse();
        AssertThat(session.InspectedUnitId).IsEqual(target2.UnitId);

        GasPlaygroundUnitSnapshot? target2Snap = session.GetInspectedUnitSnapshot();
        AssertThat(target2Snap).IsNotNull();
        AssertThat(target2Snap!.UnitId).IsEqual(target2.UnitId);
        AssertThat(target2Snap.Attributes.Count).IsEqual(5);
        AssertThat(target2Snap.TryGetAttributeBreakdown("HP", out AttributeBreakdown? hpBreakdown)).IsTrue();
        AssertThat(hpBreakdown!.BaseValue).IsEqual(200.0);
        AssertThat(hpBreakdown.CurrentValue).IsEqual(200.0);
        AssertThat(session.GetInspectedAttributeBreakdown("ATK").Breakdown!.CurrentValue).IsEqual(30.0);
        AssertThat(session.GetAttributeBreakdown(GasPlaygroundSession.CasterUnitId, "MP").Breakdown!.CurrentValue).IsEqual(100.0);

        // Removing inspected target falls back to Caster; Caster cannot be removed.
        AssertThat(session.RemoveTarget(GasPlaygroundSession.CasterUnitId)).IsFalse();
        AssertThat(session.RemoveTarget(target2.UnitId)).IsTrue();
        AssertThat(session.InspectedUnitId).IsEqual(GasPlaygroundSession.CasterUnitId);
        AssertThat(session.Targets.Count).IsEqual(2);

        // Adding another target does not collide with removed ordinal.
        GasPlaygroundUnitSummary target4 = session.AddTarget();
        AssertThat(target4.UnitId).IsEqual("target_4");

        // Removing all targets leaves a valid 0-target roster.
        AssertThat(session.RemoveTarget(target1Id)).IsTrue();
        AssertThat(session.RemoveTarget(target3.UnitId)).IsTrue();
        AssertThat(session.RemoveTarget(target4.UnitId)).IsTrue();
        AssertThat(session.Targets.Count).IsEqual(0);
        AssertThat(session.SelectedTargets.Count).IsEqual(0);
        AssertThat(session.Units.Count).IsEqual(1);

        // ClearLog empties operation log.
        AssertThat(session.OperationLog.Count).IsGreater(0);
        session.ClearLog();
        AssertThat(session.OperationLog.Count).IsEqual(0);
    }

    [TestCase]
    public void InspectedUnitCommands_BaseValueTagsEffectsRevocationAndReset_WorkDirectlyViaAbilitySystem()
    {
        var session = new GasPlaygroundSession();
        AssertThat(session.Load(ValidConfigRoot).IsValid).IsTrue();

        // Temporary in-memory BaseValue edit on Caster.
        GasResult setMp = session.SetBaseValue("MP", 42.0);
        AssertThat(setMp.IsSuccess).IsTrue();
        AssertThat(session.GetInspectedAttributeBreakdown("MP").Breakdown!.BaseValue).IsEqual(42.0);

        // Invalid tag syntax fails gracefully without throwing.
        var debugSource = new GrantSource("debug.stun", "Debug");
        GrantResult badTag = session.GrantTag("Invalid..Tag", debugSource);
        AssertThat(badTag.IsFailure).IsTrue();
        AssertThat(badTag.FailureReason).IsEqual(GasFailureReason.InvalidValue);

        // Grant valid direct tag.
        GrantResult stunTag = session.GrantTag("State.Stunned", debugSource);
        AssertThat(stunTag.IsSuccess).IsTrue();

        // Apply effect with custom GrantSource and Infinite duration override (venom_ward adds +25% Multiply ATK & State.Buff.Venom).
        var manualSource = new GrantSource("manual.ward", "Manual");
        EffectApplyResult applyWard = session.ApplyEffect(
            "effect.venom_ward",
            manualSource,
            durationOverride: EffectDurationOverride.Infinite);
        AssertThat(applyWard.IsSuccess).IsTrue();
        AssertThat(applyWard.IsEffective).IsTrue();

        // Also apply parameterized instant effect "111" with custom named parameter ("fire_damage" = -35.0).
        EffectApplyResult applyFire = session.ApplyEffect(
            "111",
            new GrantSource("manual.fire", "Manual"),
            parameters: new Dictionary<string, double> { ["fire_damage"] = -35.0 });
        AssertThat(applyFire.IsSuccess).IsTrue();
        AssertThat(applyFire.WasInstant).IsTrue();
        AssertThat(session.GetInspectedAttributeBreakdown("HP").Breakdown!.CurrentValue).IsEqual(165.0);

        GasPlaygroundUnitSnapshot casterSnap = session.GetInspectedUnitSnapshot()!;
        AssertThat(casterSnap.TryGetAttributeBreakdown("ATK", out AttributeBreakdown? atkBreakdown)).IsTrue();
        AssertThat(atkBreakdown!.BaseValue).IsEqual(30.0);
        AssertThat(atkBreakdown.AddSum).IsEqual(0.0);
        AssertThat(atkBreakdown.MultiplySum).IsEqual(0.25);
        AssertThat(atkBreakdown.RawValue).IsEqual(37.5);
        AssertThat(atkBreakdown.CurrentValue).IsEqual(37.5);
        AssertThat(atkBreakdown.Modifiers.Count).IsEqual(1);
        AssertThat(atkBreakdown.Modifiers[0].Source).IsEqual(manualSource);

        // Tag provenance distinguishes direct tag grant from effect-derived tag grant.
        GasPlaygroundTagGrantInfo directStun = casterSnap.TagGrants.Single(t => t.Tag.Value == "State.Stunned");
        AssertThat(directStun.IsDirectGrant).IsTrue();
        AssertThat(directStun.Handle).IsEqual(stunTag.Handle);
        AssertThat(directStun.Source).IsEqual(debugSource);

        GasPlaygroundTagGrantInfo derivedVenom = casterSnap.TagGrants.Single(t => t.Tag.Value == "State.Buff.Venom");
        AssertThat(derivedVenom.IsDirectGrant).IsFalse();
        AssertThat(derivedVenom.Source).IsEqual(manualSource);

        // Effect list exposes infinite duration & periodic spec.
        AssertThat(casterSnap.ActiveEffects.Count).IsEqual(1);
        AssertThat(casterSnap.EffectiveEffects.Count).IsEqual(1);
        AssertThat(casterSnap.SuppressedEffects.Count).IsEqual(0);
        AssertThat(casterSnap.ActiveEffects[0].IsInfinite).IsTrue();
        AssertThat(casterSnap.ActiveEffects[0].PeriodSteps).IsEqual(1);

        // Revoke direct tag by GrantHandle; revoke effect by GrantSource.
        AssertThat(session.RevokeHandle(stunTag.Handle).IsSuccess).IsTrue();
        AbilitySystemRevocationResult revokeWard = session.RevokeBySource(manualSource);
        AssertThat(revokeWard.IsSuccess).IsTrue();
        AssertThat(revokeWard.RevokedEffectCount).IsEqual(1);

        GasPlaygroundUnitSnapshot afterRevoke = session.GetInspectedUnitSnapshot()!;
        AssertThat(afterRevoke.ActiveTags.Count).IsEqual(0);
        AssertThat(afterRevoke.ActiveEffects.Count).IsEqual(0);
        AssertThat(afterRevoke.TryGetAttributeBreakdown("ATK", out AttributeBreakdown? atkRestored)).IsTrue();
        AssertThat(atkRestored!.CurrentValue).IsEqual(30.0);

        // Reset restores MP back to .tres baseline (100.0).
        AssertThat(session.Reset().IsSuccess).IsTrue();
        AssertThat(session.GetInspectedAttributeBreakdown("MP").Breakdown!.BaseValue).IsEqual(100.0);
    }

    [TestCase]
    public void StepAdvancement_GlobalVsInspectedUnitOnly_AdvancesExactScope()
    {
        var session = new GasPlaygroundSession();
        AssertThat(session.Load(ValidConfigRoot).IsValid).IsTrue();

        string target1Id = session.Targets[0].UnitId;
        var cdSource = new GrantSource("test.cd", "Test");
        AssertThat(session.ApplyEffect(GasPlaygroundSession.CasterUnitId, "effect.cd.fireball", cdSource).IsSuccess).IsTrue();
        AssertThat(session.ApplyEffect(target1Id, "effect.cd.fireball", cdSource).IsSuccess).IsTrue();

        // Invalid step count fails cleanly.
        GasPlaygroundStepOutcome invalidStep = session.AdvanceStep(0, GasPlaygroundStepScope.Global);
        AssertThat(invalidStep.IsFailure).IsTrue();
        AssertThat(invalidStep.FailureReason).IsEqual(GasFailureReason.InvalidStepCount);

        // Advance inspected unit (Target 1) only by +1: Caster must remain at 2 steps, GlobalStepCount stays 0.
        AssertThat(session.SelectInspectedUnit(target1Id)).IsTrue();
        GasPlaygroundStepOutcome singleStep = session.AdvanceStep(1, GasPlaygroundStepScope.InspectedUnit);
        AssertThat(singleStep.IsSuccess).IsTrue();
        AssertThat(singleStep.Scope).IsEqual(GasPlaygroundStepScope.InspectedUnit);
        AssertThat(singleStep.UnitOutcomes.Count).IsEqual(1);
        AssertThat(singleStep.UnitOutcomes[0].UnitId).IsEqual(target1Id);
        AssertThat(session.GlobalStepCount).IsEqual(0);
        AssertThat(session.GetUnitSnapshot(target1Id)!.ActiveEffects[0].RemainingSteps).IsEqual(1);
        AssertThat(session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!.ActiveEffects[0].RemainingSteps).IsEqual(2);

        // Advance Global +1: Target 1's cooldown expires, Caster drops to 1 remaining step, GlobalStepCount becomes 1.
        GasPlaygroundStepOutcome globalStep = session.AdvanceStep(1, GasPlaygroundStepScope.Global);
        AssertThat(globalStep.IsSuccess).IsTrue();
        AssertThat(globalStep.Scope).IsEqual(GasPlaygroundStepScope.Global);
        AssertThat(globalStep.UnitOutcomes.Count).IsEqual(2);
        AssertThat(globalStep.TotalExpiredEffects).IsEqual(1);
        AssertThat(session.GlobalStepCount).IsEqual(1);
        AssertThat(session.GetUnitSnapshot(target1Id)!.ActiveEffects.Count).IsEqual(0);
        AssertThat(session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!.ActiveEffects[0].RemainingSteps).IsEqual(1);
    }

    [TestCase]
    public void CasterAbilities_DeduplicationLivePrecheckMultiTargetActivationAndHostCallback_WorkEndToEnd()
    {
        int hostCallbackInvocations = 0;
        var session = new GasPlaygroundSession();
        GasResourceValidationReport report = session.Load(
            ValidConfigRoot,
            executorResolver: id => id == "201"
                ? _ => { hostCallbackInvocations++; }
                : null);
        AssertThat(report.IsValid).IsTrue();

        // Grant "201" from two distinct sources -> deduplicated exposure by AbilityId with 2 grant records.
        var classSource = new GrantSource("class.pyromancer", "Class");
        var ringSource = new GrantSource("equip.fire_ring", "Equipment");
        GrantResult grant1 = session.GrantAbility("201", classSource);
        GrantResult grant2 = session.GrantAbility("201", ringSource);
        AssertThat(grant1.IsSuccess).IsTrue();
        AssertThat(grant2.IsSuccess).IsTrue();

        GasPlaygroundUnitSnapshot casterSnap = session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!;
        AssertThat(casterSnap.GrantedAbilities.Count).IsEqual(1);
        AssertThat(casterSnap.GrantedAbilities[0].AbilityId).IsEqual("201");
        AssertThat(casterSnap.GrantedAbilities[0].GrantCount).IsEqual(2);
        AssertThat(casterSnap.GrantedAbilities[0].CanActivate.IsSuccess).IsTrue();
        AssertThat(casterSnap.AllAbilityGrants.Count).IsEqual(2);

        // Pre-check reflects InsufficientCost and ActivationRequirementNotMet live.
        AssertThat(session.SetBaseValue(GasPlaygroundSession.CasterUnitId, "MP", 5.0).IsSuccess).IsTrue();
        GasResult lowMpCheck = session.CanActivateAbility("201");
        AssertThat(lowMpCheck.IsFailure).IsTrue();
        AssertThat(lowMpCheck.FailureReason).IsEqual(GasFailureReason.InsufficientCost);

        AssertThat(session.SetBaseValue(GasPlaygroundSession.CasterUnitId, "MP", 100.0).IsSuccess).IsTrue();
        GrantResult stun = session.GrantTag(GasPlaygroundSession.CasterUnitId, "State.Stunned", new GrantSource("cc.stun", "Debuff"));
        GasResult stunnedCheck = session.CanActivateAbility("201");
        AssertThat(stunnedCheck.IsFailure).IsTrue();
        AssertThat(stunnedCheck.FailureReason).IsEqual(GasFailureReason.ActivationRequirementNotMet);
        AssertThat(session.RevokeHandle(GasPlaygroundSession.CasterUnitId, stun.Handle).IsSuccess).IsTrue();

        // Target 1 (checked, normal), Target 2 (checked, has State.Immune.Fire -> rejected by 111's ApplicationQuery),
        // Target 3 (unchecked -> must NOT be targeted).
        string target1Id = session.Targets[0].UnitId;
        GasPlaygroundUnitSummary target2 = session.AddTarget("Fire Proof", selectedForTargeting: true);
        GasPlaygroundUnitSummary target3 = session.AddTarget("Bystander", selectedForTargeting: false);
        AssertThat(session.GrantTag(target2.UnitId, "State.Immune.Fire", new GrantSource("ward.fire", "Buff")).IsSuccess).IsTrue();

        GasPlaygroundActivationOutcome activation = session.ActivateAbility(
            "201",
            parameters: new Dictionary<string, double> { ["fire_damage"] = -40.0 });

        AssertThat(activation.IsSuccess).IsTrue();
        AssertThat(activation.WasCommitted).IsTrue();
        AssertThat(activation.HasCustomExecutionCallback).IsTrue();
        AssertThat(activation.RawResult.CustomExecutionInvoked).IsTrue();
        AssertThat(hostCallbackInvocations).IsEqual(1);
        AssertThat(activation.CustomExecutionNote).Contains("host runtime");
        AssertThat(session.LastActivationOutcome).IsEqual(activation);
        AssertThat(activation.TargetOutcomes.Count).IsEqual(2);

        // Target 1 hit (-40 HP), Target 2 rejected by ApplicationQuery (HP unchanged), Target 3 untouched.
        AssertThat(activation.TargetOutcomes[0].TargetUnitId).IsEqual(target1Id);
        AssertThat(activation.TargetOutcomes[0].AppliedCount).IsEqual(1);
        AssertThat(activation.TargetOutcomes[1].TargetUnitId).IsEqual(target2.UnitId);
        AssertThat(activation.TargetOutcomes[1].ApplicationRejectedCount).IsEqual(1);
        AssertThat(session.GetAttributeBreakdown(target1Id, "HP").Breakdown!.CurrentValue).IsEqual(160.0);
        AssertThat(session.GetAttributeBreakdown(target2.UnitId, "HP").Breakdown!.CurrentValue).IsEqual(200.0);
        AssertThat(session.GetAttributeBreakdown(target3.UnitId, "HP").Breakdown!.CurrentValue).IsEqual(200.0);
        AssertThat(session.GetAttributeBreakdown(GasPlaygroundSession.CasterUnitId, "MP").Breakdown!.CurrentValue).IsEqual(85.0);

        // Revoking one source keeps the ability granted; revoking the last handle removes it.
        AbilityRevokeBySourceResult revokeClass = session.RevokeAbilitiesBySource(classSource);
        AssertThat(revokeClass.IsSuccess).IsTrue();
        AssertThat(revokeClass.RevokedCount).IsEqual(1);
        AssertThat(session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)!.GrantedAbilities.Count).IsEqual(1);

        AssertThat(session.RevokeAbility(grant2.Handle).IsSuccess).IsTrue();
        GasResult afterAllRevoked = session.CanActivateAbility("201");
        AssertThat(afterAllRevoked.IsFailure).IsTrue();
        AssertThat(afterAllRevoked.FailureReason).IsEqual(GasFailureReason.AbilityNotGranted);
    }

    [TestCase]
    public void EdgeCases_ZeroSelectedTargetsInvalidParametersAndStateChangedUnsubscribe_BehaveCleanly()
    {
        var session = new GasPlaygroundSession();
        int changeCount = 0;
        Action handler = () => changeCount++;
        session.StateChanged += handler;

        AssertThat(session.Load(ValidConfigRoot).IsValid).IsTrue();
        AssertThat(session.AvailableAttributeIds.Count).IsEqual(5);
        AssertThat(session.AvailableEffectIds.Count).IsEqual(4);
        AssertThat(session.AvailableAbilityIds.Count).IsEqual(2);
        AssertThat(session.DeclaredTags.Count).IsGreater(0);

        // Grant self-only ability and activate with 0 selected targets.
        session.ClearTargetSelection();
        AssertThat(session.SelectedTargets.Count).IsEqual(0);
        AssertThat(session.GrantAbility("ability.aura_toggle", new GrantSource("test.aura", "Test")).IsSuccess).IsTrue();
        GasPlaygroundActivationOutcome selfOnly = session.ActivateAbility("ability.aura_toggle");
        AssertThat(selfOnly.WasCommitted).IsTrue();
        AssertThat(selfOnly.TargetOutcomes.Count).IsEqual(0);
        AssertThat(selfOnly.SelfEffectResults.Count).IsEqual(1);
        AssertThat(selfOnly.SelfEffectResults[0].IsSuccess).IsTrue();

        // Invalid parameters (NaN / empty key / duplicate key) and invalid GrantSource never throw.
        GasResult nanCheck = session.CanActivateAbility(
            "ability.aura_toggle",
            parameters: new[] { new KeyValuePair<string, double>("k", double.NaN) });
        AssertThat(nanCheck.IsFailure).IsTrue();
        AssertThat(nanCheck.FailureReason).IsEqual(GasFailureReason.InvalidValue);

        GasPlaygroundActivationOutcome dupKeyActivate = session.ActivateAbility(
            "ability.aura_toggle",
            parameters: new[]
            {
                new KeyValuePair<string, double>("k", 1.0),
                new KeyValuePair<string, double>("K", 2.0),
            });
        AssertThat(dupKeyActivate.IsFailure).IsTrue();
        AssertThat(dupKeyActivate.WasCommitted).IsFalse();
        AssertThat(dupKeyActivate.FailureReason).IsEqual(GasFailureReason.InvalidValue);

        GasPlaygroundActivationOutcome badSourceActivate = session.ActivateAbility(
            "ability.aura_toggle",
            activationSource: default(GrantSource));
        AssertThat(badSourceActivate.IsFailure).IsTrue();
        AssertThat(badSourceActivate.FailureReason).IsEqual(GasFailureReason.InvalidSource);

        // Unsubscribing StateChanged stops further callbacks (required for #844 _ExitTree cleanup).
        int countBeforeUnsub = changeCount;
        session.StateChanged -= handler;
        session.AddTarget();
        AssertThat(changeCount).IsEqual(countBeforeUnsub);
    }

    private sealed class ScopedStagedPlaygroundDirectory : IDisposable
    {
        private readonly string _globalDir;

        public ScopedStagedPlaygroundDirectory()
        {
            string unique = $"_tmp_playground_{Guid.NewGuid():N}";
            ResRoot = $"res://Fixtures/{unique}";
            _globalDir = ProjectSettings.GlobalizePath(ResRoot);
            Directory.CreateDirectory(_globalDir);
        }

        public string ResRoot { get; }

        public void WriteText(string relativePath, string content)
        {
            string fullPath = Path.Combine(_globalDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            string? parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.WriteAllText(fullPath, content);
        }

        public void Dispose()
        {
            if (!Directory.Exists(_globalDir))
            {
                return;
            }

            try
            {
                Directory.Delete(_globalDir, recursive: true);
            }
            catch (Exception ex)
            {
                throw new AggregateException($"Failed to clean up staged playground directory '{_globalDir}'.", ex);
            }
        }
    }
}
