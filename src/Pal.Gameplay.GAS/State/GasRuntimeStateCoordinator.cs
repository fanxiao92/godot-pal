namespace Pal.Gameplay.GAS;

internal static class GasRuntimeStateCoordinator
{
    internal static GasRuntimeStateSnapshot ExportState(
        AbilitySystem system,
        GasStateExportOptions? options)
    {
        var effectiveOptions = options ?? GasStateExportOptions.Default;

        var attrCount = system.Attributes.Definition.Count;
        var baseValues = attrCount == 0 ? [] : new AttributeBaseValueSnapshot[attrCount];
        for (var i = 0; i < attrCount; i++)
        {
            var attrDef = system.Attributes.Definition.GetDefinitionByIndex(i);
            baseValues[i] = new AttributeBaseValueSnapshot(
                attrDef.AttributeId,
                system.Attributes.GetBaseValueByIndex(i));
        }

        var directTags = system.Tags.GetDirectGrants();
        List<DirectTagGrantSnapshot>? exportedTags = null;
        for (var i = 0; i < directTags.Count; i++)
        {
            var grant = directTags[i];
            if (effectiveOptions.IsCategoryExcluded(grant.Source.Category))
            {
                continue;
            }

            exportedTags ??= [];
            exportedTags.Add(new DirectTagGrantSnapshot(grant.Tag, grant.Source));
        }

        var directModifiers = system.Attributes.GetDirectModifiers();
        List<DirectAttributeModifierSnapshot>? exportedModifiers = null;
        for (var i = 0; i < directModifiers.Count; i++)
        {
            var mod = directModifiers[i];
            if (effectiveOptions.IsCategoryExcluded(mod.Source.Category))
            {
                continue;
            }

            exportedModifiers ??= [];
            exportedModifiers.Add(new DirectAttributeModifierSnapshot(mod.Modifier, mod.Source));
        }

        var activeEffects = system.Effects.GetActiveEffects();
        List<ActiveEffectInstanceSnapshot>? exportedEffects = null;
        for (var i = 0; i < activeEffects.Count; i++)
        {
            var effect = activeEffects[i];
            if (effectiveOptions.IsCategoryExcluded(effect.Source.Category))
            {
                continue;
            }

            exportedEffects ??= [];
            exportedEffects.Add(new ActiveEffectInstanceSnapshot(
                effect.Source,
                effect.EffectId,
                effect.IsInfinite,
                effect.RemainingSteps,
                effect.PeriodElapsedSteps,
                effect.ResolvedModifiers,
                effect.ResolvedPeriodicChanges));
        }

        var abilityGrants = system.Abilities.GetActiveGrants();
        List<AbilityGrantSnapshot>? exportedAbilities = null;
        for (var i = 0; i < abilityGrants.Count; i++)
        {
            var grant = abilityGrants[i];
            if (effectiveOptions.IsCategoryExcluded(grant.Source.Category))
            {
                continue;
            }

            exportedAbilities ??= [];
            exportedAbilities.Add(new AbilityGrantSnapshot(grant.AbilityId, grant.Source));
        }

        return new GasRuntimeStateSnapshot(
            baseValues,
            exportedTags,
            exportedModifiers,
            exportedEffects,
            exportedAbilities);
    }

    internal static GasResult RestoreState(
        AbilitySystem system,
        GasRuntimeStateSnapshot snapshot,
        Action<AbilitySystem>? rebuildExternalGrants)
    {
        if (!TryValidateRestoreSnapshot(system, snapshot, out var plan, out var failureMessage))
        {
            return GasResult.Failure(GasFailureReason.InvalidSnapshot, failureMessage);
        }

        var attrRollback = system.Attributes.CaptureRollbackState();
        var tagRollback = system.Tags.CaptureRollbackState();
        var effectRollback = system.Effects.CaptureRollbackState();
        var abilityRollback = system.Abilities.CaptureRollbackState();

        using (system.BeginBatch())
        {
            try
            {
                system.Attributes.BeginDeferredRestore(plan.BaseValues, plan.DirectModifiers);
                system.Tags.RestoreDirectGrants(plan.DirectTags);
                system.Effects.RestoreInstances(plan.Effects);
                system.Abilities.RestoreGrants(plan.Abilities);

                rebuildExternalGrants?.Invoke(system);

                system.Attributes.EndDeferredRecalculationAndFlush();
            }
            catch
            {
                system.Abilities.ApplyRollbackState(abilityRollback);
                system.Effects.ApplyRollbackState(effectRollback);
                system.Tags.ApplyRollbackState(tagRollback);
                system.Attributes.ApplyRollbackState(attrRollback);
                throw;
            }
        }

        return GasResult.Success();
    }

    private static bool TryValidateRestoreSnapshot(
        AbilitySystem system,
        GasRuntimeStateSnapshot? snapshot,
        out ValidatedRestorePlan plan,
        out string? failureMessage)
    {
        if (snapshot is null)
        {
            plan = default;
            failureMessage = "Snapshot cannot be null.";
            return false;
        }

        var attrDef = system.Attributes.Definition;
        var attrCount = attrDef.Count;
        var plannedBaseValues = new double[attrCount];
        for (var i = 0; i < attrCount; i++)
        {
            plannedBaseValues[i] = attrDef.GetDefinitionByIndex(i).DefaultBaseValue;
        }

        var seenAttributes = new bool[attrCount];
        var baseValueEntries = snapshot.AttributeBaseValues;
        for (var i = 0; i < baseValueEntries.Count; i++)
        {
            var entry = baseValueEntries[i];
            if (string.IsNullOrWhiteSpace(entry.AttributeId)
                || !attrDef.TryGetIndex(entry.AttributeId, out var attrIndex))
            {
                plan = default;
                failureMessage = $"Snapshot AttributeBaseValues[{i}] references unknown attribute '{entry.AttributeId}'.";
                return false;
            }

            if (seenAttributes[attrIndex])
            {
                plan = default;
                failureMessage = $"Snapshot AttributeBaseValues[{i}] contains duplicate attribute '{entry.AttributeId}'.";
                return false;
            }

            if (!double.IsFinite(entry.BaseValue))
            {
                plan = default;
                failureMessage = $"Snapshot AttributeBaseValues[{i}] for '{entry.AttributeId}' must be finite.";
                return false;
            }

            seenAttributes[attrIndex] = true;
            plannedBaseValues[attrIndex] = GasValueGuards.NormalizeZero(entry.BaseValue);
        }

        var tagEntries = snapshot.DirectTagGrants;
        var directTags = tagEntries.Count == 0 ? [] : new DirectTagGrantSnapshot[tagEntries.Count];
        for (var i = 0; i < tagEntries.Count; i++)
        {
            var entry = tagEntries[i];
            if (!entry.Tag.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot DirectTagGrants[{i}] contains an invalid GameplayTag.";
                return false;
            }

            if (!entry.Source.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot DirectTagGrants[{i}] contains an invalid GrantSource.";
                return false;
            }

            directTags[i] = entry;
        }

        var modEntries = snapshot.DirectAttributeModifiers;
        var directModifiers = modEntries.Count == 0
            ? []
            : new AttributeSet.DirectModifierRestoreItem[modEntries.Count];
        for (var i = 0; i < modEntries.Count; i++)
        {
            var entry = modEntries[i];
            if (!entry.Source.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot DirectAttributeModifiers[{i}] contains an invalid GrantSource.";
                return false;
            }

            if (!GasValueGuards.IsValidIdentifier(entry.AttributeId)
                || !attrDef.TryGetIndex(entry.AttributeId, out var attrIndex))
            {
                plan = default;
                failureMessage = $"Snapshot DirectAttributeModifiers[{i}] references unknown attribute '{entry.AttributeId}'.";
                return false;
            }

            if (!Enum.IsDefined(entry.Operation))
            {
                plan = default;
                failureMessage = $"Snapshot DirectAttributeModifiers[{i}] contains an invalid AttributeModifierOp.";
                return false;
            }

            if (!double.IsFinite(entry.Magnitude))
            {
                plan = default;
                failureMessage = $"Snapshot DirectAttributeModifiers[{i}] magnitude must be finite.";
                return false;
            }

            var canonicalId = attrDef.GetDefinitionByIndex(attrIndex).AttributeId;
            var canonicalMod = new AttributeModifier(canonicalId, entry.Operation, entry.Magnitude, entry.Priority);
            directModifiers[i] = new AttributeSet.DirectModifierRestoreItem(attrIndex, canonicalMod, entry.Source);
        }

        var effectEntries = snapshot.ActiveEffects;
        var effects = effectEntries.Count == 0 ? [] : new EffectContainer.EffectRestoreItem[effectEntries.Count];
        for (var i = 0; i < effectEntries.Count; i++)
        {
            var entry = effectEntries[i];
            if (entry is null)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] cannot be null.";
                return false;
            }

            if (!entry.Source.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] contains an invalid GrantSource.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(entry.EffectId)
                || !system.Registry.TryGetEffect(entry.EffectId, out var effectDef))
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] references unknown effect '{entry.EffectId}'.";
                return false;
            }

            if (effectDef.DurationType == EffectDurationType.Instant)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] cannot contain Instant effect '{effectDef.EffectId}'.";
                return false;
            }

            if (effectDef.MaxStacks.HasValue && effectDef.MaxStacks.Value <= 0)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] references effect '{effectDef.EffectId}' with invalid MaxStacks ({effectDef.MaxStacks.Value}).";
                return false;
            }

            for (var t = 0; t < effectDef.GrantedTags.Count; t++)
            {
                if (!effectDef.GrantedTags[t].IsValid)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] references effect '{effectDef.EffectId}' with an invalid GrantedTag at index {t}.";
                    return false;
                }
            }

            if (entry.IsInfinite)
            {
                if (entry.RemainingSteps.HasValue)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] for infinite effect '{effectDef.EffectId}' cannot specify RemainingSteps.";
                    return false;
                }
            }
            else if (!entry.RemainingSteps.HasValue || entry.RemainingSteps.Value <= 0)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] for finite effect '{effectDef.EffectId}' must specify positive RemainingSteps.";
                return false;
            }

            if (entry.PeriodElapsedSteps < 0)
            {
                plan = default;
                failureMessage = $"Snapshot ActiveEffects[{i}] PeriodElapsedSteps cannot be negative.";
                return false;
            }

            if (effectDef.Periodic is null)
            {
                if (entry.PeriodElapsedSteps != 0)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] for non-periodic effect '{effectDef.EffectId}' must have PeriodElapsedSteps == 0.";
                    return false;
                }

                if (entry.ResolvedPeriodicChanges.Count > 0)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] for non-periodic effect '{effectDef.EffectId}' cannot contain ResolvedPeriodicChanges.";
                    return false;
                }
            }
            else
            {
                if (effectDef.Periodic.PeriodSteps <= 0 || effectDef.Periodic.Changes.Count == 0)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] references effect '{effectDef.EffectId}' with invalid Periodic configuration.";
                    return false;
                }

                if (entry.PeriodElapsedSteps >= effectDef.Periodic.PeriodSteps)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] PeriodElapsedSteps ({entry.PeriodElapsedSteps}) must be strictly less than PeriodSteps ({effectDef.Periodic.PeriodSteps}).";
                    return false;
                }

                if (entry.ResolvedPeriodicChanges.Count == 0)
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}] for periodic effect '{effectDef.EffectId}' must provide ResolvedPeriodicChanges.";
                    return false;
                }
            }

            var resolvedMods = entry.ResolvedModifiers.Count == 0
                ? []
                : new AttributeModifier[entry.ResolvedModifiers.Count];
            for (var m = 0; m < entry.ResolvedModifiers.Count; m++)
            {
                var mod = entry.ResolvedModifiers[m];
                if (!mod.IsValid || !attrDef.TryGetIndex(mod.AttributeId, out var modAttrIndex))
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}].ResolvedModifiers[{m}] is invalid or references an unknown attribute.";
                    return false;
                }

                var canonicalModAttrId = attrDef.GetDefinitionByIndex(modAttrIndex).AttributeId;
                resolvedMods[m] = new AttributeModifier(canonicalModAttrId, mod.Operation, mod.Magnitude, mod.Priority);
            }

            var resolvedPeriodic = entry.ResolvedPeriodicChanges.Count == 0
                ? []
                : new ResolvedBaseValueChange[entry.ResolvedPeriodicChanges.Count];
            for (var p = 0; p < entry.ResolvedPeriodicChanges.Count; p++)
            {
                var change = entry.ResolvedPeriodicChanges[p];
                if (!change.IsValid || !attrDef.TryGetIndex(change.AttributeId, out var changeAttrIndex))
                {
                    plan = default;
                    failureMessage = $"Snapshot ActiveEffects[{i}].ResolvedPeriodicChanges[{p}] is invalid or references an unknown attribute.";
                    return false;
                }

                var canonicalChangeAttrId = attrDef.GetDefinitionByIndex(changeAttrIndex).AttributeId;
                resolvedPeriodic[p] = new ResolvedBaseValueChange(canonicalChangeAttrId, change.Operation, change.Magnitude);
            }

            effects[i] = new EffectContainer.EffectRestoreItem(
                entry.Source,
                effectDef,
                entry.IsInfinite,
                entry.RemainingSteps,
                entry.PeriodElapsedSteps,
                resolvedMods,
                resolvedPeriodic);
        }

        var abilityEntries = snapshot.AbilityGrants;
        var abilities = abilityEntries.Count == 0
            ? []
            : new AbilityContainer.AbilityGrantRestoreItem[abilityEntries.Count];
        for (var i = 0; i < abilityEntries.Count; i++)
        {
            var entry = abilityEntries[i];
            if (!entry.Source.IsValid)
            {
                plan = default;
                failureMessage = $"Snapshot AbilityGrants[{i}] contains an invalid GrantSource.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(entry.AbilityId)
                || !system.Registry.TryGetAbility(entry.AbilityId, out var abilityDef))
            {
                plan = default;
                failureMessage = $"Snapshot AbilityGrants[{i}] references unknown ability '{entry.AbilityId}'.";
                return false;
            }

            abilities[i] = new AbilityContainer.AbilityGrantRestoreItem(abilityDef.AbilityId, entry.Source);
        }

        plan = new ValidatedRestorePlan(plannedBaseValues, directTags, directModifiers, effects, abilities);
        failureMessage = null;
        return true;
    }

    private readonly record struct ValidatedRestorePlan(
        double[] BaseValues,
        DirectTagGrantSnapshot[] DirectTags,
        AttributeSet.DirectModifierRestoreItem[] DirectModifiers,
        EffectContainer.EffectRestoreItem[] Effects,
        AbilityContainer.AbilityGrantRestoreItem[] Abilities);
}
