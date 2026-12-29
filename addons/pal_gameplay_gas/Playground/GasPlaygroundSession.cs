#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Headless-testable, UI-independent controller for the GAS Playground sandbox.
/// Gates activation on <see cref="GasResourceValidator.ValidateAndBuildSpec"/> and delegates all
/// state, formulas, stacking, cooldowns, and ability execution directly to pure .NET
/// <see cref="AbilitySystem"/> instances without ever mutating <c>.tres</c> files on disk.
/// </summary>
public sealed class GasPlaygroundSession
{
    public const string CasterUnitId = "caster";
    public const string DefaultCasterDisplayName = "Caster";
    public const string CustomExecutionRuntimeNote =
        "Custom game C# execution callbacks are supplied by host runtime code (not embedded in .tres).";

    private readonly List<UnitSlot> _targets = new();
    private readonly List<GasPlaygroundLogEntry> _operationLog = new();
    private readonly ReadOnlyCollection<GasPlaygroundLogEntry> _readOnlyOperationLog;

    private Func<string, AbilityExecutionCallback?>? _executorResolver;
    private AbilitySystemDefinition? _systemDefinition;
    private UnitSlot? _caster;
    private int _nextTargetOrdinal = 1;
    private int _nextLogSequence = 1;

    public GasPlaygroundSession()
    {
        _readOnlyOperationLog = _operationLog.AsReadOnly();
    }

    /// <summary>
    /// Raised whenever session lifecycle, unit roster/selection, or pure .NET sandbox state updates.
    /// Subscribers (such as Editor UI panels) must unsubscribe in <c>_ExitTree()</c>.
    /// </summary>
    public event Action? StateChanged;

    public string RootDirectory { get; private set; } = string.Empty;

    public GasResourceValidationReport? ValidationReport { get; private set; }

    public GasValidationStatus ValidationStatus
        => ValidationReport?.Status ?? GasValidationStatus.Invalid;

    public bool IsReady { get; private set; }

    public bool IsUnverified => ValidationReport?.IsUnverified ?? false;

    public GasConfigSpecBundle? SpecBundle { get; private set; }

    public IReadOnlyList<GasResourceValidationDiagnostic> Diagnostics
        => ValidationReport?.Diagnostics ?? ReadOnlyCollection<GasResourceValidationDiagnostic>.Empty;

    public int GlobalStepCount { get; private set; }

    public string InspectedUnitId { get; private set; } = string.Empty;

    public IReadOnlyList<GasPlaygroundLogEntry> OperationLog => _readOnlyOperationLog;

    public GasPlaygroundActivationOutcome? LastActivationOutcome { get; private set; }

    public IReadOnlyList<GasPlaygroundUnitSummary> Units
    {
        get
        {
            if (!IsReady || _caster is null)
            {
                return ReadOnlyCollection<GasPlaygroundUnitSummary>.Empty;
            }

            var list = new GasPlaygroundUnitSummary[1 + _targets.Count];
            list[0] = ToSummary(_caster);
            for (int i = 0; i < _targets.Count; i++)
            {
                list[i + 1] = ToSummary(_targets[i]);
            }

            return Array.AsReadOnly(list);
        }
    }

    public IReadOnlyList<GasPlaygroundUnitSummary> Targets
    {
        get
        {
            if (!IsReady || _targets.Count == 0)
            {
                return ReadOnlyCollection<GasPlaygroundUnitSummary>.Empty;
            }

            var list = new GasPlaygroundUnitSummary[_targets.Count];
            for (int i = 0; i < _targets.Count; i++)
            {
                list[i] = ToSummary(_targets[i]);
            }

            return Array.AsReadOnly(list);
        }
    }

    public IReadOnlyList<GasPlaygroundUnitSummary> SelectedTargets
    {
        get
        {
            if (!IsReady || _targets.Count == 0)
            {
                return ReadOnlyCollection<GasPlaygroundUnitSummary>.Empty;
            }

            var selected = new List<GasPlaygroundUnitSummary>(_targets.Count);
            for (int i = 0; i < _targets.Count; i++)
            {
                if (_targets[i].IsSelectedForTargeting)
                {
                    selected.Add(ToSummary(_targets[i]));
                }
            }

            return selected.Count == 0
                ? ReadOnlyCollection<GasPlaygroundUnitSummary>.Empty
                : Array.AsReadOnly(selected.ToArray());
        }
    }

    public IReadOnlyList<GameplayTag> DeclaredTags
        => SpecBundle?.TagCatalog?.DeclaredTags ?? ReadOnlyCollection<GameplayTag>.Empty;

    public IReadOnlyList<string> AvailableAttributeIds
    {
        get
        {
            if (SpecBundle is null || SpecBundle.Attributes.Attributes.Count == 0)
            {
                return ReadOnlyCollection<string>.Empty;
            }

            IReadOnlyList<AttributeDefinition> defs = SpecBundle.Attributes.Attributes;
            var ids = new string[defs.Count];
            for (int i = 0; i < defs.Count; i++)
            {
                ids[i] = defs[i].AttributeId;
            }

            return Array.AsReadOnly(ids);
        }
    }

    public IReadOnlyList<string> AvailableEffectIds
    {
        get
        {
            if (SpecBundle is null || SpecBundle.Registry.Effects.Count == 0)
            {
                return ReadOnlyCollection<string>.Empty;
            }

            IReadOnlyList<EffectDefinition> defs = SpecBundle.Registry.Effects;
            var ids = new string[defs.Count];
            for (int i = 0; i < defs.Count; i++)
            {
                ids[i] = defs[i].EffectId;
            }

            return Array.AsReadOnly(ids);
        }
    }

    public IReadOnlyList<string> AvailableAbilityIds
    {
        get
        {
            if (SpecBundle is null || SpecBundle.Registry.Abilities.Count == 0)
            {
                return ReadOnlyCollection<string>.Empty;
            }

            IReadOnlyList<AbilityDefinition> defs = SpecBundle.Registry.Abilities;
            var ids = new string[defs.Count];
            for (int i = 0; i < defs.Count; i++)
            {
                ids[i] = defs[i].AbilityId;
            }

            return Array.AsReadOnly(ids);
        }
    }

    /// <summary>
    /// Validates the given GAS Config Directory via <see cref="GasResourceValidator.ValidateAndBuildSpec"/>
    /// and initializes an in-memory playground sandbox when no errors exist.
    /// </summary>
    public GasResourceValidationReport Load(
        string rootDirectory,
        Func<string, AbilityExecutionCallback?>? executorResolver = null)
    {
        _executorResolver = executorResolver;
        GasResourceValidationReport report = GasResourceValidator.ValidateAndBuildSpec(
            rootDirectory,
            out GasConfigSpecBundle? specBundle,
            executorResolver);

        RootDirectory = report.RootDirectory;
        ValidationReport = report;

        if (report.HasErrors || specBundle is null)
        {
            ClearActiveSandbox();
            AppendLog(
                GasPlaygroundLogKind.Lifecycle,
                isSuccess: false,
                $"Playground blocked for '{RootDirectory}': {report.ErrorCount} error(s), {report.WarningCount} warning(s).",
                GasFailureReason.InvalidDefinition);
            RaiseStateChanged();
            return report;
        }

        SpecBundle = specBundle;
        _systemDefinition = specBundle.CreateAbilitySystemDefinition();
        IsReady = true;
        InitializeDefaultSandboxUnits();

        string statusLabel = report.IsUnverified ? "Unverified (missing tag_catalog.tres)" : "Valid";
        AppendLog(
            GasPlaygroundLogKind.Lifecycle,
            isSuccess: true,
            $"Loaded '{RootDirectory}' ({statusLabel}): {specBundle.Attributes.Count} attribute(s), " +
            $"{specBundle.Registry.EffectCount} effect(s), {specBundle.Registry.AbilityCount} ability(ies).");
        RaiseStateChanged();
        return report;
    }

    /// <summary>
    /// Re-validates <see cref="RootDirectory"/> from disk and rebuilds the playground sandbox.
    /// </summary>
    public GasResourceValidationReport Reload()
        => Load(RootDirectory, _executorResolver);

    /// <summary>
    /// Resets the in-memory sandbox back to the currently loaded <c>.tres</c> baseline without
    /// touching any files on disk.
    /// </summary>
    public GasResult Reset()
    {
        if (!IsReady || _systemDefinition is null)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidDefinition,
                "Playground session is not ready; load a valid GAS Config Directory first.");
        }

        InitializeDefaultSandboxUnits();
        AppendLog(
            GasPlaygroundLogKind.Lifecycle,
            isSuccess: true,
            $"Reset sandbox to baseline for '{RootDirectory}'.");
        RaiseStateChanged();
        return GasResult.Success();
    }

    public void ClearLog()
    {
        if (_operationLog.Count == 0)
        {
            return;
        }

        _operationLog.Clear();
        RaiseStateChanged();
    }

    /// <summary>
    /// Adds a new named <c>Target</c> dummy backed by a fresh pure .NET <see cref="AbilitySystem"/>.
    /// </summary>
    public GasPlaygroundUnitSummary AddTarget(string? displayName = null, bool selectedForTargeting = true)
    {
        if (!IsReady || _systemDefinition is null)
        {
            throw new InvalidOperationException(
                "Cannot add a target when the playground session is not ready.");
        }

        int ordinal = _nextTargetOrdinal++;
        string unitId = $"target_{ordinal}";
        string resolvedName = string.IsNullOrWhiteSpace(displayName)
            ? $"Target {ordinal}"
            : displayName.Trim();

        var slot = new UnitSlot(
            unitId,
            resolvedName,
            GasPlaygroundUnitKind.Target,
            new AbilitySystem(unitId, _systemDefinition),
            selectedForTargeting);

        _targets.Add(slot);
        AppendLog(
            GasPlaygroundLogKind.UnitManagement,
            isSuccess: true,
            $"Added target '{resolvedName}' ({unitId}, selected={selectedForTargeting}).",
            targetUnitId: unitId);
        RaiseStateChanged();
        return ToSummary(slot);
    }

    /// <summary>
    /// Removes an existing <c>Target</c> dummy by unit id. The <c>Caster</c> slot cannot be removed.
    /// If the removed target was currently inspected, inspection falls back to <see cref="CasterUnitId"/>.
    /// </summary>
    public bool RemoveTarget(string targetUnitId)
    {
        if (!IsReady || string.IsNullOrWhiteSpace(targetUnitId))
        {
            return false;
        }

        int index = FindTargetIndex(targetUnitId);
        if (index < 0)
        {
            return false;
        }

        UnitSlot removed = _targets[index];
        _targets.RemoveAt(index);

        if (string.Equals(InspectedUnitId, removed.UnitId, StringComparison.OrdinalIgnoreCase))
        {
            InspectedUnitId = CasterUnitId;
        }

        AppendLog(
            GasPlaygroundLogKind.UnitManagement,
            isSuccess: true,
            $"Removed target '{removed.DisplayName}' ({removed.UnitId}).",
            targetUnitId: removed.UnitId);
        RaiseStateChanged();
        return true;
    }

    /// <summary>
    /// Toggles whether a specific <c>Target</c> dummy is checked for ability activation.
    /// </summary>
    public bool SetTargetSelected(string targetUnitId, bool isSelected)
    {
        if (!IsReady || string.IsNullOrWhiteSpace(targetUnitId))
        {
            return false;
        }

        int index = FindTargetIndex(targetUnitId);
        if (index < 0)
        {
            return false;
        }

        UnitSlot target = _targets[index];
        if (target.IsSelectedForTargeting == isSelected)
        {
            return true;
        }

        target.IsSelectedForTargeting = isSelected;
        AppendLog(
            GasPlaygroundLogKind.UnitManagement,
            isSuccess: true,
            $"{(isSelected ? "Checked" : "Unchecked")} target '{target.DisplayName}' ({target.UnitId}).",
            targetUnitId: target.UnitId);
        RaiseStateChanged();
        return true;
    }

    public void SelectAllTargets()
    {
        if (!IsReady || _targets.Count == 0)
        {
            return;
        }

        bool changed = false;
        for (int i = 0; i < _targets.Count; i++)
        {
            if (!_targets[i].IsSelectedForTargeting)
            {
                _targets[i].IsSelectedForTargeting = true;
                changed = true;
            }
        }

        if (changed)
        {
            AppendLog(
                GasPlaygroundLogKind.UnitManagement,
                isSuccess: true,
                $"Selected all {_targets.Count} target(s).");
            RaiseStateChanged();
        }
    }

    public void ClearTargetSelection()
    {
        if (!IsReady || _targets.Count == 0)
        {
            return;
        }

        bool changed = false;
        for (int i = 0; i < _targets.Count; i++)
        {
            if (_targets[i].IsSelectedForTargeting)
            {
                _targets[i].IsSelectedForTargeting = false;
                changed = true;
            }
        }

        if (changed)
        {
            AppendLog(
                GasPlaygroundLogKind.UnitManagement,
                isSuccess: true,
                "Cleared target selection.");
            RaiseStateChanged();
        }
    }

    /// <summary>
    /// Selects <c>Caster</c> or any active <c>Target</c> as the currently inspected unit.
    /// </summary>
    public bool SelectInspectedUnit(string unitId)
    {
        UnitSlot? slot = FindUnit(unitId);
        if (slot is null)
        {
            return false;
        }

        if (string.Equals(InspectedUnitId, slot.UnitId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        InspectedUnitId = slot.UnitId;
        AppendLog(
            GasPlaygroundLogKind.UnitManagement,
            isSuccess: true,
            $"Inspecting unit '{slot.DisplayName}' ({slot.UnitId}).",
            targetUnitId: slot.UnitId);
        RaiseStateChanged();
        return true;
    }

    public GasPlaygroundUnitSnapshot? GetInspectedUnitSnapshot()
        => string.IsNullOrEmpty(InspectedUnitId) ? null : GetUnitSnapshot(InspectedUnitId);

    public GasPlaygroundUnitSnapshot? GetUnitSnapshot(string unitId)
    {
        UnitSlot? slot = FindUnit(unitId);
        return slot is null ? null : BuildUnitSnapshot(slot);
    }

    public AttributeBreakdownResult GetInspectedAttributeBreakdown(string attributeId)
        => GetAttributeBreakdown(InspectedUnitId, attributeId);

    public AttributeBreakdownResult GetAttributeBreakdown(string unitId, string attributeId)
    {
        UnitSlot? slot = FindUnit(unitId);
        if (slot is null)
        {
            return AttributeBreakdownResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Unit '{unitId}' does not exist in the active playground session.");
        }

        return slot.System.Attributes.GetBreakdown(attributeId);
    }

    // =========================================================================
    // Unit Mutation Commands (delegating directly to pure .NET AbilitySystem)
    // =========================================================================

    public GasResult SetBaseValue(string attributeId, double value)
        => SetBaseValue(InspectedUnitId, attributeId, value);

    public GasResult SetBaseValue(string unitId, string attributeId, double value)
    {
        UnitSlot? slot = FindUnit(unitId);
        if (slot is null)
        {
            GasResult failure = GasResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Unit '{unitId}' does not exist in the active playground session.");
            AppendLog(GasPlaygroundLogKind.AttributeEdit, false, $"SetBaseValue({attributeId}) failed: {failure.Message}", failure.FailureReason, unitId);
            RaiseStateChanged();
            return failure;
        }

        GasResult result = slot.System.Attributes.SetBaseValue(attributeId, value);
        AppendLog(
            GasPlaygroundLogKind.AttributeEdit,
            result.IsSuccess,
            result.IsSuccess
                ? $"[{slot.DisplayName}] Set {attributeId}.BaseValue = {value.ToString("G", CultureInfo.InvariantCulture)}."
                : $"[{slot.DisplayName}] Set {attributeId}.BaseValue failed ({result.FailureReason}): {result.Message}",
            result.FailureReason,
            slot.UnitId);
        RaiseStateChanged();
        return result;
    }

    public GrantResult GrantTag(string tagValue, GrantSource source)
        => GrantTag(InspectedUnitId, tagValue, source);

    public GrantResult GrantTag(string unitId, string tagValue, GrantSource source)
    {
        if (!GameplayTag.TryParse(tagValue, out GameplayTag tag))
        {
            GrantResult failure = GrantResult.Failure(
                GasFailureReason.InvalidValue,
                $"GameplayTag '{tagValue}' is not a valid dot-delimited tag.");
            AppendLog(
                GasPlaygroundLogKind.TagOperation,
                isSuccess: false,
                $"[{unitId}] GrantTag('{tagValue}') failed ({failure.FailureReason}): {failure.Message}",
                failure.FailureReason,
                unitId);
            RaiseStateChanged();
            return failure;
        }

        return GrantTag(unitId, tag, source);
    }

    public GrantResult GrantTag(GameplayTag tag, GrantSource source)
        => GrantTag(InspectedUnitId, tag, source);

    public GrantResult GrantTag(string unitId, GameplayTag tag, GrantSource source)
    {
        UnitSlot? slot = FindUnit(unitId);
        if (slot is null)
        {
            GrantResult failure = GrantResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Unit '{unitId}' does not exist in the active playground session.");
            AppendLog(GasPlaygroundLogKind.TagOperation, false, $"GrantTag({tag}) failed: {failure.Message}", failure.FailureReason, unitId);
            RaiseStateChanged();
            return failure;
        }

        GrantResult result = slot.System.Tags.Grant(tag, source);
        AppendLog(
            GasPlaygroundLogKind.TagOperation,
            result.IsSuccess,
            result.IsSuccess
                ? $"[{slot.DisplayName}] Granted tag '{tag.Value}' from {source} (handle={result.Handle})."
                : $"[{slot.DisplayName}] Grant tag '{tag.Value}' failed ({result.FailureReason}): {result.Message}",
            result.FailureReason,
            slot.UnitId);
        RaiseStateChanged();
        return result;
    }

    public EffectApplyResult ApplyEffect(
        string effectId,
        GrantSource source,
        EffectDurationOverride? durationOverride = null,
        IEnumerable<KeyValuePair<string, double>>? parameters = null)
        => ApplyEffect(InspectedUnitId, effectId, source, durationOverride, parameters);

    public EffectApplyResult ApplyEffect(
        string unitId,
        string effectId,
        GrantSource source,
        EffectDurationOverride? durationOverride = null,
        IEnumerable<KeyValuePair<string, double>>? parameters = null)
    {
        UnitSlot? slot = FindUnit(unitId);
        if (slot is null)
        {
            EffectApplyResult failure = EffectApplyResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Unit '{unitId}' does not exist in the active playground session.");
            AppendLog(GasPlaygroundLogKind.EffectOperation, false, $"ApplyEffect({effectId}) failed: {failure.Message}", failure.FailureReason, unitId);
            RaiseStateChanged();
            return failure;
        }

        EffectApplyOptions options = parameters is null && !durationOverride.HasValue
            ? EffectApplyOptions.Empty
            : new EffectApplyOptions(parameters, durationOverride);

        EffectApplyResult result = slot.System.Effects.ApplyEffect(effectId, source, options);
        string summary;
        if (result.IsSuccess)
        {
            if (result.WasInstant)
            {
                summary = $"[{slot.DisplayName}] Applied instant effect '{effectId}' from {source} (dispelled={result.DispelledCount}).";
            }
            else if (result.HasActiveInstance)
            {
                string state = result.IsEffective ? "Effective" : "Suppressed";
                summary = $"[{slot.DisplayName}] Applied effect '{effectId}' from {source} (handle={result.Handle}, {state}, refreshed={result.RefreshedInstanceCount}, dispelled={result.DispelledCount}).";
            }
            else
            {
                summary = $"[{slot.DisplayName}] Refreshed effect '{effectId}' from {source} (refreshed={result.RefreshedInstanceCount}, dispelled={result.DispelledCount}).";
            }
        }
        else
        {
            summary = $"[{slot.DisplayName}] Apply effect '{effectId}' from {source} failed ({result.FailureReason}): {result.Message}";
        }

        AppendLog(GasPlaygroundLogKind.EffectOperation, result.IsSuccess, summary, result.FailureReason, slot.UnitId);
        RaiseStateChanged();
        return result;
    }

    public GasResult RevokeHandle(GrantHandle handle)
        => RevokeHandle(InspectedUnitId, handle);

    public GasResult RevokeHandle(string unitId, GrantHandle handle)
    {
        UnitSlot? slot = FindUnit(unitId);
        if (slot is null)
        {
            GasResult failure = GasResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Unit '{unitId}' does not exist in the active playground session.");
            AppendLog(GasPlaygroundLogKind.Revocation, false, $"RevokeHandle({handle}) failed: {failure.Message}", failure.FailureReason, unitId);
            RaiseStateChanged();
            return failure;
        }

        GasResult result = slot.System.Revoke(handle);
        AppendLog(
            GasPlaygroundLogKind.Revocation,
            result.IsSuccess,
            result.IsSuccess
                ? $"[{slot.DisplayName}] Revoked handle {handle}."
                : $"[{slot.DisplayName}] Revoke handle {handle} failed ({result.FailureReason}): {result.Message}",
            result.FailureReason,
            slot.UnitId);
        RaiseStateChanged();
        return result;
    }

    public AbilitySystemRevocationResult RevokeBySource(GrantSource source)
        => RevokeBySource(InspectedUnitId, source);

    public AbilitySystemRevocationResult RevokeBySource(string unitId, GrantSource source)
    {
        UnitSlot? slot = FindUnit(unitId);
        if (slot is null)
        {
            AbilitySystemRevocationResult failure = AbilitySystemRevocationResult.Failure(
                GasFailureReason.InvalidDefinition,
                $"Unit '{unitId}' does not exist in the active playground session.");
            AppendLog(GasPlaygroundLogKind.Revocation, false, $"RevokeBySource({source}) failed: {failure.Message}", failure.FailureReason, unitId);
            RaiseStateChanged();
            return failure;
        }

        AbilitySystemRevocationResult result = slot.System.RevokeBySource(source);
        AppendLog(
            GasPlaygroundLogKind.Revocation,
            result.IsSuccess,
            result.IsSuccess
                ? $"[{slot.DisplayName}] Revoked source {source}: {result.TotalRevokedCount} grant(s) " +
                  $"(tags={result.RevokedTagCount}, mods={result.RevokedAttributeModifierCount}, " +
                  $"effects={result.RevokedEffectCount}, abilities={result.RevokedAbilityCount})."
                : $"[{slot.DisplayName}] Revoke source {source} failed ({result.FailureReason}): {result.Message}",
            result.FailureReason,
            slot.UnitId);
        RaiseStateChanged();
        return result;
    }

    // =========================================================================
    // Discrete Step Advancement (+1 / +N, Global or Inspected Unit)
    // =========================================================================

    public GasPlaygroundStepOutcome AdvanceStep(
        int steps = 1,
        GasPlaygroundStepScope scope = GasPlaygroundStepScope.Global)
    {
        if (!IsReady || _caster is null)
        {
            GasPlaygroundStepOutcome notReady = GasPlaygroundStepOutcome.Failure(
                scope,
                steps,
                GasFailureReason.InvalidDefinition,
                "Playground session is not ready.");
            AppendLog(GasPlaygroundLogKind.Step, false, $"AdvanceStep({steps}, {scope}) failed: {notReady.Message}", notReady.FailureReason);
            RaiseStateChanged();
            return notReady;
        }

        if (steps <= 0)
        {
            GasPlaygroundStepOutcome badSteps = GasPlaygroundStepOutcome.Failure(
                scope,
                steps,
                GasFailureReason.InvalidStepCount,
                $"Step count must be positive, got {steps}.");
            AppendLog(GasPlaygroundLogKind.Step, false, $"AdvanceStep({steps}, {scope}) failed: {badSteps.Message}", badSteps.FailureReason);
            RaiseStateChanged();
            return badSteps;
        }

        var unitOutcomes = new List<GasPlaygroundUnitStepOutcome>();
        if (scope == GasPlaygroundStepScope.InspectedUnit)
        {
            UnitSlot? inspected = FindUnit(InspectedUnitId);
            if (inspected is null)
            {
                GasPlaygroundStepOutcome missingUnit = GasPlaygroundStepOutcome.Failure(
                    scope,
                    steps,
                    GasFailureReason.InvalidDefinition,
                    $"Inspected unit '{InspectedUnitId}' was not found.");
                AppendLog(GasPlaygroundLogKind.Step, false, $"AdvanceStep({steps}, {scope}) failed: {missingUnit.Message}", missingUnit.FailureReason);
                RaiseStateChanged();
                return missingUnit;
            }

            EffectStepResult singleResult = inspected.System.AdvanceStep(steps);
            unitOutcomes.Add(new GasPlaygroundUnitStepOutcome(inspected.UnitId, inspected.DisplayName, singleResult));
            GasPlaygroundStepOutcome singleOutcome = singleResult.IsSuccess
                ? GasPlaygroundStepOutcome.Success(scope, steps, Array.AsReadOnly(unitOutcomes.ToArray()))
                : GasPlaygroundStepOutcome.Failure(scope, steps, singleResult.FailureReason, singleResult.Message);

            AppendLog(
                GasPlaygroundLogKind.Step,
                singleOutcome.IsSuccess,
                singleOutcome.IsSuccess
                    ? $"[{inspected.DisplayName}] Advanced +{steps} step(s) (periodic={singleOutcome.TotalPeriodicExecutions}, expired={singleOutcome.TotalExpiredEffects})."
                    : $"[{inspected.DisplayName}] Advance +{steps} step(s) failed ({singleOutcome.FailureReason}): {singleOutcome.Message}",
                singleOutcome.FailureReason,
                inspected.UnitId);
            RaiseStateChanged();
            return singleOutcome;
        }

        EffectStepResult casterStep = _caster.System.AdvanceStep(steps);
        unitOutcomes.Add(new GasPlaygroundUnitStepOutcome(_caster.UnitId, _caster.DisplayName, casterStep));
        for (int i = 0; i < _targets.Count; i++)
        {
            UnitSlot target = _targets[i];
            EffectStepResult targetStep = target.System.AdvanceStep(steps);
            unitOutcomes.Add(new GasPlaygroundUnitStepOutcome(target.UnitId, target.DisplayName, targetStep));
        }

        GlobalStepCount += steps;
        GasPlaygroundStepOutcome outcome = GasPlaygroundStepOutcome.Success(
            scope,
            steps,
            Array.AsReadOnly(unitOutcomes.ToArray()));

        AppendLog(
            GasPlaygroundLogKind.Step,
            isSuccess: true,
            $"Advanced global +{steps} step(s) across {unitOutcomes.Count} unit(s) " +
            $"(totalGlobalSteps={GlobalStepCount}, periodic={outcome.TotalPeriodicExecutions}, expired={outcome.TotalExpiredEffects}).");
        RaiseStateChanged();
        return outcome;
    }

    // =========================================================================
    // Caster Ability Grants, Live Pre-check & Multi-Target Activation
    // =========================================================================

    public GrantResult GrantAbility(string abilityId, GrantSource source)
    {
        if (!IsReady || _caster is null)
        {
            GrantResult failure = GrantResult.Failure(
                GasFailureReason.InvalidDefinition,
                "Playground session is not ready.");
            AppendLog(GasPlaygroundLogKind.AbilityOperation, false, $"GrantAbility({abilityId}) failed: {failure.Message}", failure.FailureReason, CasterUnitId);
            RaiseStateChanged();
            return failure;
        }

        GrantResult result = _caster.System.Abilities.GrantAbility(abilityId, source);
        AppendLog(
            GasPlaygroundLogKind.AbilityOperation,
            result.IsSuccess,
            result.IsSuccess
                ? $"[{_caster.DisplayName}] Granted ability '{abilityId}' from {source} (handle={result.Handle})."
                : $"[{_caster.DisplayName}] Grant ability '{abilityId}' failed ({result.FailureReason}): {result.Message}",
            result.FailureReason,
            CasterUnitId);
        RaiseStateChanged();
        return result;
    }

    public GasResult RevokeAbility(GrantHandle handle)
    {
        if (!IsReady || _caster is null)
        {
            GasResult failure = GasResult.Failure(
                GasFailureReason.InvalidDefinition,
                "Playground session is not ready.");
            AppendLog(GasPlaygroundLogKind.AbilityOperation, false, $"RevokeAbility({handle}) failed: {failure.Message}", failure.FailureReason, CasterUnitId);
            RaiseStateChanged();
            return failure;
        }

        GasResult result = _caster.System.Abilities.Revoke(handle);
        AppendLog(
            GasPlaygroundLogKind.AbilityOperation,
            result.IsSuccess,
            result.IsSuccess
                ? $"[{_caster.DisplayName}] Revoked ability handle {handle}."
                : $"[{_caster.DisplayName}] Revoke ability handle {handle} failed ({result.FailureReason}): {result.Message}",
            result.FailureReason,
            CasterUnitId);
        RaiseStateChanged();
        return result;
    }

    public AbilityRevokeBySourceResult RevokeAbilitiesBySource(GrantSource source)
    {
        if (!IsReady || _caster is null)
        {
            AbilityRevokeBySourceResult failure = AbilityRevokeBySourceResult.Failure(
                GasFailureReason.InvalidDefinition,
                "Playground session is not ready.");
            AppendLog(GasPlaygroundLogKind.AbilityOperation, false, $"RevokeAbilitiesBySource({source}) failed: {failure.Message}", failure.FailureReason, CasterUnitId);
            RaiseStateChanged();
            return failure;
        }

        AbilityRevokeBySourceResult result = _caster.System.Abilities.RevokeBySource(source);
        AppendLog(
            GasPlaygroundLogKind.AbilityOperation,
            result.IsSuccess,
            result.IsSuccess
                ? $"[{_caster.DisplayName}] Revoked {result.RevokedCount} ability grant(s) from {source}."
                : $"[{_caster.DisplayName}] Revoke abilities by source {source} failed ({result.FailureReason}): {result.Message}",
            result.FailureReason,
            CasterUnitId);
        RaiseStateChanged();
        return result;
    }

    public GasResult CanActivateAbility(
        string abilityId,
        IEnumerable<KeyValuePair<string, double>>? parameters = null,
        GrantSource? activationSource = null,
        object? userContext = null)
    {
        if (!IsReady || _caster is null)
        {
            return GasResult.Failure(
                GasFailureReason.InvalidDefinition,
                "Playground session is not ready.");
        }

        if (!TryBuildActivationContext(
                parameters,
                activationSource,
                userContext,
                out AbilityActivationContext? context,
                out _,
                out GasResult validationError))
        {
            return validationError;
        }

        return _caster.System.Abilities.CanActivateAbility(abilityId, context);
    }

    public GasPlaygroundActivationOutcome ActivateAbility(
        string abilityId,
        IEnumerable<KeyValuePair<string, double>>? parameters = null,
        GrantSource? activationSource = null,
        object? userContext = null)
    {
        if (!IsReady || _caster is null)
        {
            AbilityActivationResult notReadyRaw = AbilityActivationResult.Failure(
                abilityId,
                GasFailureReason.InvalidDefinition,
                "Playground session is not ready.");
            var notReadyOutcome = new GasPlaygroundActivationOutcome(
                notReadyRaw,
                ReadOnlyCollection<GasPlaygroundTargetActivationOutcome>.Empty,
                hasCustomExecutionCallback: false,
                CustomExecutionRuntimeNote);
            LastActivationOutcome = notReadyOutcome;
            AppendLog(GasPlaygroundLogKind.AbilityOperation, false, $"Activate '{abilityId}' failed: {notReadyRaw.Message}", notReadyRaw.FailureReason, CasterUnitId);
            RaiseStateChanged();
            return notReadyOutcome;
        }

        bool hasCallback = SpecBundle is not null &&
            SpecBundle.Registry.TryGetAbility(abilityId, out AbilityDefinition? abilityDef) &&
            abilityDef.CustomExecution is not null;

        if (!TryBuildActivationContext(
                parameters,
                activationSource,
                userContext,
                out AbilityActivationContext? context,
                out List<UnitSlot> selectedSlots,
                out GasResult contextError))
        {
            AbilityActivationResult badContextRaw = AbilityActivationResult.Failure(
                abilityId,
                contextError.FailureReason,
                contextError.Message);
            var badContextOutcome = new GasPlaygroundActivationOutcome(
                badContextRaw,
                ReadOnlyCollection<GasPlaygroundTargetActivationOutcome>.Empty,
                hasCallback,
                CustomExecutionRuntimeNote);
            LastActivationOutcome = badContextOutcome;
            AppendLog(
                GasPlaygroundLogKind.AbilityOperation,
                isSuccess: false,
                $"[{_caster.DisplayName}] Activate '{abilityId}' failed ({badContextRaw.FailureReason}): {badContextRaw.Message}",
                badContextRaw.FailureReason,
                CasterUnitId);
            RaiseStateChanged();
            return badContextOutcome;
        }

        AbilityActivationResult rawResult = _caster.System.Abilities.ActivateAbility(abilityId, context);

        var targetOutcomes = new List<GasPlaygroundTargetActivationOutcome>(rawResult.TargetResults.Count);
        for (int i = 0; i < rawResult.TargetResults.Count; i++)
        {
            AbilityTargetExecutionResult rawTarget = rawResult.TargetResults[i];
            UnitSlot slot = selectedSlots[rawTarget.TargetIndex];
            targetOutcomes.Add(new GasPlaygroundTargetActivationOutcome(
                rawTarget.TargetIndex,
                slot.UnitId,
                slot.DisplayName,
                rawTarget));
        }

        string callbackNote = rawResult.CustomExecutionInvoked
            ? $"Host runtime C# execution callback invoked for '{rawResult.AbilityId}'. {CustomExecutionRuntimeNote}"
            : CustomExecutionRuntimeNote;

        var outcome = new GasPlaygroundActivationOutcome(
            rawResult,
            targetOutcomes.Count == 0
                ? ReadOnlyCollection<GasPlaygroundTargetActivationOutcome>.Empty
                : Array.AsReadOnly(targetOutcomes.ToArray()),
            hasCallback,
            callbackNote);

        LastActivationOutcome = outcome;
        AppendLog(
            GasPlaygroundLogKind.AbilityOperation,
            outcome.IsSuccess,
            FormatActivationLogSummary(_caster.DisplayName, outcome),
            outcome.FailureReason,
            CasterUnitId);
        RaiseStateChanged();
        return outcome;
    }

    private int FindTargetIndex(string targetUnitId)
    {
        for (int i = 0; i < _targets.Count; i++)
        {
            if (string.Equals(_targets[i].UnitId, targetUnitId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private void ClearActiveSandbox()
    {
        IsReady = false;
        SpecBundle = null;
        _systemDefinition = null;
        _caster = null;
        _targets.Clear();
        _nextTargetOrdinal = 1;
        GlobalStepCount = 0;
        InspectedUnitId = string.Empty;
        LastActivationOutcome = null;
    }

    private void InitializeDefaultSandboxUnits()
    {
        _targets.Clear();
        _nextTargetOrdinal = 1;
        GlobalStepCount = 0;
        LastActivationOutcome = null;

        AbilitySystemDefinition definition = _systemDefinition!;
        _caster = new UnitSlot(
            CasterUnitId,
            DefaultCasterDisplayName,
            GasPlaygroundUnitKind.Caster,
            new AbilitySystem(CasterUnitId, definition),
            isSelectedForTargeting: false);

        string targetId = $"target_{_nextTargetOrdinal}";
        string targetName = $"Target {_nextTargetOrdinal}";
        _nextTargetOrdinal++;
        _targets.Add(new UnitSlot(
            targetId,
            targetName,
            GasPlaygroundUnitKind.Target,
            new AbilitySystem(targetId, definition),
            isSelectedForTargeting: true));

        InspectedUnitId = CasterUnitId;
    }

    private UnitSlot? FindUnit(string? unitId)
    {
        if (!IsReady || _caster is null || string.IsNullOrWhiteSpace(unitId))
        {
            return null;
        }

        if (string.Equals(_caster.UnitId, unitId, StringComparison.OrdinalIgnoreCase))
        {
            return _caster;
        }

        for (int i = 0; i < _targets.Count; i++)
        {
            if (string.Equals(_targets[i].UnitId, unitId, StringComparison.OrdinalIgnoreCase))
            {
                return _targets[i];
            }
        }

        return null;
    }

    private GasPlaygroundUnitSummary ToSummary(UnitSlot slot)
        => new(
            slot.UnitId,
            slot.DisplayName,
            slot.Kind,
            slot.IsSelectedForTargeting,
            string.Equals(slot.UnitId, InspectedUnitId, StringComparison.OrdinalIgnoreCase));

    private GasPlaygroundUnitSnapshot BuildUnitSnapshot(UnitSlot slot)
    {
        AbilitySystem system = slot.System;

        // 1. Attribute breakdowns in schema definition order
        IReadOnlyList<AttributeDefinition> attrDefs = system.Attributes.Definition.Attributes;
        var breakdowns = new AttributeBreakdown[attrDefs.Count];
        for (int i = 0; i < attrDefs.Count; i++)
        {
            AttributeBreakdownResult result = system.Attributes.GetBreakdown(attrDefs[i].AttributeId);
            breakdowns[i] = result.Breakdown!;
        }

        // 2. Active tags & tag grant provenance (direct vs effect-derived)
        IReadOnlyList<GameplayTag> activeTags = system.Tags.GetActiveTags();
        IReadOnlyList<TagGrantRecord> allTagGrants = system.Tags.GetActiveGrants();
        IReadOnlyList<TagGrantRecord> directTagGrants = system.GetActiveGrants().TagGrants;
        var directTagHandles = new HashSet<GrantHandle>();
        for (int i = 0; i < directTagGrants.Count; i++)
        {
            directTagHandles.Add(directTagGrants[i].Handle);
        }

        GasPlaygroundTagGrantInfo[] tagGrants = allTagGrants.Count == 0
            ? Array.Empty<GasPlaygroundTagGrantInfo>()
            : new GasPlaygroundTagGrantInfo[allTagGrants.Count];
        for (int i = 0; i < allTagGrants.Count; i++)
        {
            TagGrantRecord record = allTagGrants[i];
            tagGrants[i] = new GasPlaygroundTagGrantInfo(
                record.Handle,
                record.Tag,
                record.Source,
                directTagHandles.Contains(record.Handle));
        }

        // 3. Active effects separated cleanly into effective vs suppressed
        IReadOnlyList<ActiveEffectInstance> activeEffects = system.Effects.GetActiveEffects();
        var effectiveList = new List<ActiveEffectInstance>(activeEffects.Count);
        var suppressedList = new List<ActiveEffectInstance>();
        for (int i = 0; i < activeEffects.Count; i++)
        {
            ActiveEffectInstance instance = activeEffects[i];
            if (instance.IsEffective)
            {
                effectiveList.Add(instance);
            }
            else
            {
                suppressedList.Add(instance);
            }
        }

        // 4. Granted abilities (deduplicated by AbilityId) + per-source grants + live CanActivateAbility
        IReadOnlyList<AbilityDefinition> grantedDefs = system.Abilities.GetGrantedAbilities();
        IReadOnlyList<AbilityGrantRecord> allAbilityGrants = system.Abilities.GetActiveGrants();
        AbilityActivationContext precheckContext = slot.Kind == GasPlaygroundUnitKind.Caster
            ? BuildSelectedTargetsActivationContext()
            : AbilityActivationContext.Empty;

        GasPlaygroundGrantedAbilityInfo[] grantedAbilities = grantedDefs.Count == 0
            ? Array.Empty<GasPlaygroundGrantedAbilityInfo>()
            : new GasPlaygroundGrantedAbilityInfo[grantedDefs.Count];
        for (int i = 0; i < grantedDefs.Count; i++)
        {
            string abilityId = grantedDefs[i].AbilityId;
            IReadOnlyList<AbilityGrantRecord> grantsForAbility = system.Abilities.GetAbilityGrants(abilityId);
            GasResult canActivate = system.Abilities.CanActivateAbility(abilityId, precheckContext);
            grantedAbilities[i] = new GasPlaygroundGrantedAbilityInfo(abilityId, grantsForAbility, canActivate);
        }

        return new GasPlaygroundUnitSnapshot(
            slot.UnitId,
            slot.DisplayName,
            slot.Kind,
            slot.IsSelectedForTargeting,
            Array.AsReadOnly(breakdowns),
            activeTags,
            tagGrants.Length == 0 ? ReadOnlyCollection<GasPlaygroundTagGrantInfo>.Empty : Array.AsReadOnly(tagGrants),
            activeEffects,
            effectiveList.Count == 0 ? ReadOnlyCollection<ActiveEffectInstance>.Empty : Array.AsReadOnly(effectiveList.ToArray()),
            suppressedList.Count == 0 ? ReadOnlyCollection<ActiveEffectInstance>.Empty : Array.AsReadOnly(suppressedList.ToArray()),
            grantedAbilities.Length == 0 ? ReadOnlyCollection<GasPlaygroundGrantedAbilityInfo>.Empty : Array.AsReadOnly(grantedAbilities),
            allAbilityGrants);
    }

    private AbilityActivationContext BuildSelectedTargetsActivationContext()
    {
        if (_targets.Count == 0)
        {
            return AbilityActivationContext.Empty;
        }

        var selectedSystems = new List<AbilitySystem>(_targets.Count);
        for (int i = 0; i < _targets.Count; i++)
        {
            if (_targets[i].IsSelectedForTargeting)
            {
                selectedSystems.Add(_targets[i].System);
            }
        }

        return selectedSystems.Count == 0
            ? AbilityActivationContext.Empty
            : new AbilityActivationContext(targets: selectedSystems);
    }

    private bool TryBuildActivationContext(
        IEnumerable<KeyValuePair<string, double>>? parameters,
        GrantSource? activationSource,
        object? userContext,
        out AbilityActivationContext? context,
        out List<UnitSlot> selectedSlots,
        out GasResult error)
    {
        selectedSlots = new List<UnitSlot>(_targets.Count);
        if (activationSource.HasValue && !activationSource.Value.IsValid)
        {
            context = null;
            error = GasResult.Failure(
                GasFailureReason.InvalidSource,
                "Activation source must have a valid non-whitespace id when specified.");
            return false;
        }

        Dictionary<string, double>? validatedParameters = null;
        if (parameters is not null)
        {
            validatedParameters = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, double> pair in parameters)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length != pair.Key.Trim().Length)
                {
                    context = null;
                    error = GasResult.Failure(
                        GasFailureReason.InvalidValue,
                        $"Parameter key '{pair.Key}' cannot be null, whitespace, or padded with whitespace.");
                    return false;
                }

                if (!double.IsFinite(pair.Value))
                {
                    context = null;
                    error = GasResult.Failure(
                        GasFailureReason.InvalidValue,
                        $"Parameter '{pair.Key}' must be a finite number.");
                    return false;
                }

                if (!validatedParameters.TryAdd(pair.Key, pair.Value))
                {
                    context = null;
                    error = GasResult.Failure(
                        GasFailureReason.InvalidValue,
                        $"Duplicate parameter key '{pair.Key}' supplied.");
                    return false;
                }
            }
        }

        var targetSystems = new List<AbilitySystem>(_targets.Count);
        for (int i = 0; i < _targets.Count; i++)
        {
            if (_targets[i].IsSelectedForTargeting)
            {
                selectedSlots.Add(_targets[i]);
                targetSystems.Add(_targets[i].System);
            }
        }

        context = new AbilityActivationContext(
            targetSystems.Count == 0 ? null : targetSystems,
            validatedParameters,
            userContext,
            activationSource);
        error = GasResult.Success();
        return true;
    }

    private static string FormatActivationLogSummary(
        string casterName,
        GasPlaygroundActivationOutcome outcome)
    {
        if (!outcome.WasCommitted)
        {
            return $"[{casterName}] Activate '{outcome.AbilityId}' blocked ({outcome.FailureReason}): {outcome.Message}";
        }

        var sb = new StringBuilder();
        sb.Append('[').Append(casterName).Append("] Committed '").Append(outcome.AbilityId).Append('\'');
        if (outcome.CooldownResult.HasValue)
        {
            sb.Append(outcome.CooldownResult.Value.IsSuccess ? " (cooldown applied)" : $" (cooldown={outcome.CooldownResult.Value.FailureReason})");
        }

        if (outcome.SelfEffectResults.Count > 0)
        {
            int selfOk = 0;
            for (int i = 0; i < outcome.SelfEffectResults.Count; i++)
            {
                if (outcome.SelfEffectResults[i].IsSuccess)
                {
                    selfOk++;
                }
            }

            sb.Append($", self={selfOk}/{outcome.SelfEffectResults.Count}");
        }

        if (outcome.TargetOutcomes.Count > 0)
        {
            sb.Append(", targets=[");
            for (int i = 0; i < outcome.TargetOutcomes.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append("; ");
                }

                GasPlaygroundTargetActivationOutcome t = outcome.TargetOutcomes[i];
                sb.Append(t.TargetDisplayName)
                  .Append(": applied=")
                  .Append(t.AppliedCount)
                  .Append(", immune=")
                  .Append(t.BlockedByImmunityCount)
                  .Append(", rejected=")
                  .Append(t.ApplicationRejectedCount);
            }

            sb.Append(']');
        }

        sb.Append(". ").Append(outcome.CustomExecutionNote);
        return sb.ToString();
    }

    private void AppendLog(
        GasPlaygroundLogKind kind,
        bool isSuccess,
        string summary,
        GasFailureReason failureReason = GasFailureReason.None,
        string? targetUnitId = null)
    {
        _operationLog.Add(new GasPlaygroundLogEntry(
            _nextLogSequence++,
            GlobalStepCount,
            kind,
            isSuccess,
            summary,
            failureReason,
            targetUnitId));
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    private sealed class UnitSlot
    {
        public UnitSlot(
            string unitId,
            string displayName,
            GasPlaygroundUnitKind kind,
            AbilitySystem system,
            bool isSelectedForTargeting)
        {
            UnitId = unitId;
            DisplayName = displayName;
            Kind = kind;
            System = system;
            IsSelectedForTargeting = isSelectedForTargeting;
        }

        public string UnitId { get; }

        public string DisplayName { get; }

        public GasPlaygroundUnitKind Kind { get; }

        public AbilitySystem System { get; }

        public bool IsSelectedForTargeting { get; set; }
    }
}
