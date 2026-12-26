namespace Pal.Gameplay.GAS;

/// <summary>
/// Offline headless static validator for all <see cref="EffectDefinition"/> and
/// <see cref="AbilityDefinition"/> registrations in a <see cref="GasDefinitionRegistry"/>.
/// </summary>
internal static class GasDefinitionValidator
{
    public static GasValidationReport Validate(
        GasDefinitionRegistry registry,
        AttributeSetDefinition? attributes,
        GameplayTagCatalog? tagCatalog)
    {
        var diagnostics = new List<GasValidationDiagnostic>();

        for (var i = 0; i < registry.Effects.Count; i++)
        {
            ValidateEffect(registry.Effects[i], attributes, tagCatalog, diagnostics);
        }

        for (var i = 0; i < registry.Abilities.Count; i++)
        {
            ValidateAbility(registry, registry.Abilities[i], attributes, tagCatalog, diagnostics);
        }

        var isUnverified = false;
        if (attributes is null)
        {
            isUnverified = true;
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Info,
                GasDefinitionValidationCodes.AttributeSchemaUnverified,
                "AttributeSetDefinition",
                "No AttributeSetDefinition was supplied; attribute references were not verified against a schema."));
        }

        if (tagCatalog is null)
        {
            isUnverified = true;
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Info,
                GameplayTagValidationCodes.CatalogUnverified,
                "GameplayTagCatalog",
                "No GameplayTagCatalog was supplied; tag syntax and structure were validated, but tag registration was not verified."));
        }

        return new GasValidationReport(diagnostics, isUnverified);
    }

    private static void ValidateEffect(
        EffectDefinition effect,
        AttributeSetDefinition? attributes,
        GameplayTagCatalog? tagCatalog,
        List<GasValidationDiagnostic> diagnostics)
    {
        var prefix = $"Effect:{effect.EffectId}";

        switch (effect.DurationType)
        {
            case EffectDurationType.Instant:
                ValidateInstantEffectRules(effect, prefix, diagnostics);
                break;

            case EffectDurationType.Duration:
                if (!effect.DurationSteps.HasValue || effect.DurationSteps.Value <= 0)
                {
                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Error,
                        GasDefinitionValidationCodes.InvalidDurationSteps,
                        $"{prefix}.DurationSteps",
                        $"Duration effect '{effect.EffectId}' must specify a positive DurationSteps value."));
                }

                if (effect.InstantChanges.Count > 0)
                {
                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Error,
                        GasDefinitionValidationCodes.NonInstantEffectHasInstantChanges,
                        $"{prefix}.InstantChanges",
                        $"Duration effect '{effect.EffectId}' cannot declare InstantChanges; use Modifiers or Periodic changes instead."));
                }

                break;

            case EffectDurationType.Infinite:
                if (effect.DurationSteps.HasValue)
                {
                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Error,
                        GasDefinitionValidationCodes.InfiniteEffectHasDurationSteps,
                        $"{prefix}.DurationSteps",
                        $"Infinite effect '{effect.EffectId}' cannot specify DurationSteps ({effect.DurationSteps.Value})."));
                }

                if (effect.InstantChanges.Count > 0)
                {
                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Error,
                        GasDefinitionValidationCodes.NonInstantEffectHasInstantChanges,
                        $"{prefix}.InstantChanges",
                        $"Infinite effect '{effect.EffectId}' cannot declare InstantChanges; use Modifiers or Periodic changes instead."));
                }

                break;
        }

        if (effect.MaxStacks.HasValue && effect.MaxStacks.Value <= 0)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InvalidMaxStacks,
                $"{prefix}.MaxStacks",
                $"Effect '{effect.EffectId}' MaxStacks must be greater than zero when specified (got {effect.MaxStacks.Value})."));
        }

        for (var i = 0; i < effect.InstantChanges.Count; i++)
        {
            ValidateBaseValueChange(
                effect.InstantChanges[i],
                $"{prefix}.InstantChanges[{i}]",
                effect.EffectId,
                attributes,
                diagnostics);
        }

        for (var i = 0; i < effect.Modifiers.Count; i++)
        {
            ValidateModifier(
                effect.Modifiers[i],
                $"{prefix}.Modifiers[{i}]",
                effect.EffectId,
                attributes,
                diagnostics);
        }

        if (effect.Periodic is not null)
        {
            ValidatePeriodic(effect, effect.Periodic, prefix, attributes, diagnostics);
        }

        ValidateTagList(effect.EffectTags, $"{prefix}.EffectTags", tagCatalog, diagnostics);
        ValidateTagList(effect.GrantedTags, $"{prefix}.GrantedTags", tagCatalog, diagnostics);
        ValidateOptionalQuery(effect.ApplicationQuery, $"{prefix}.ApplicationQuery", tagCatalog, diagnostics);
        ValidateOptionalQuery(effect.ImmunityQuery, $"{prefix}.ImmunityQuery", tagCatalog, diagnostics);
        ValidateOptionalQuery(effect.RemoveEffectsQuery, $"{prefix}.RemoveEffectsQuery", tagCatalog, diagnostics);
    }

    private static void ValidateInstantEffectRules(
        EffectDefinition effect,
        string prefix,
        List<GasValidationDiagnostic> diagnostics)
    {
        if (effect.DurationSteps.HasValue)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InstantEffectDisallowedField,
                $"{prefix}.DurationSteps",
                $"Instant effect '{effect.EffectId}' cannot configure DurationSteps."));
        }

        if (effect.Modifiers.Count > 0)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InstantEffectDisallowedField,
                $"{prefix}.Modifiers",
                $"Instant effect '{effect.EffectId}' cannot configure ongoing Modifiers; use InstantChanges instead."));
        }

        if (effect.GrantedTags.Count > 0)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InstantEffectDisallowedField,
                $"{prefix}.GrantedTags",
                $"Instant effect '{effect.EffectId}' cannot configure ongoing GrantedTags."));
        }

        if (effect.ImmunityQuery is not null)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InstantEffectDisallowedField,
                $"{prefix}.ImmunityQuery",
                $"Instant effect '{effect.EffectId}' cannot configure ongoing ImmunityQuery."));
        }

        if (effect.Periodic is not null)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InstantEffectDisallowedField,
                $"{prefix}.Periodic",
                $"Instant effect '{effect.EffectId}' cannot configure Periodic execution."));
        }

        if (effect.MaxStacks.HasValue)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InstantEffectDisallowedField,
                $"{prefix}.MaxStacks",
                $"Instant effect '{effect.EffectId}' cannot configure MaxStacks."));
        }

        if (effect.RefreshDuration)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InstantEffectDisallowedField,
                $"{prefix}.RefreshDuration",
                $"Instant effect '{effect.EffectId}' cannot enable RefreshDuration."));
        }

        if (effect.InstantChanges.Count == 0 && effect.RemoveEffectsQuery is null)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Warning,
                GasDefinitionValidationCodes.EmptyInstantEffect,
                $"{prefix}.InstantChanges",
                $"Instant effect '{effect.EffectId}' has neither InstantChanges nor RemoveEffectsQuery."));
        }
    }

    private static void ValidatePeriodic(
        EffectDefinition effect,
        EffectPeriodicSpec periodic,
        string prefix,
        AttributeSetDefinition? attributes,
        List<GasValidationDiagnostic> diagnostics)
    {
        if (periodic.PeriodSteps <= 0)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InvalidPeriodSteps,
                $"{prefix}.Periodic.PeriodSteps",
                $"Effect '{effect.EffectId}' Periodic.PeriodSteps must be greater than zero (got {periodic.PeriodSteps})."));
        }

        if (periodic.Changes.Count == 0)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.EmptyPeriodicChanges,
                $"{prefix}.Periodic.Changes",
                $"Effect '{effect.EffectId}' Periodic configuration must declare at least one base-value change."));
        }

        for (var i = 0; i < periodic.Changes.Count; i++)
        {
            ValidateBaseValueChange(
                periodic.Changes[i],
                $"{prefix}.Periodic.Changes[{i}]",
                effect.EffectId,
                attributes,
                diagnostics);
        }
    }

    private static void ValidateModifier(
        EffectModifierSpec modifier,
        string itemTarget,
        string effectId,
        AttributeSetDefinition? attributes,
        List<GasValidationDiagnostic> diagnostics)
    {
        if (!modifier.IsValid)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InvalidModifierSpec,
                itemTarget,
                $"Effect '{effectId}' contains an invalid or uninitialized modifier specification at '{itemTarget}'."));
            return;
        }

        if (attributes is not null && !attributes.Contains(modifier.AttributeId))
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.UnknownAttribute,
                $"{itemTarget}.AttributeId",
                $"Effect '{effectId}' modifier references unknown AttributeId '{modifier.AttributeId}'."));
        }
    }

    private static void ValidateBaseValueChange(
        EffectBaseValueChange change,
        string itemTarget,
        string effectId,
        AttributeSetDefinition? attributes,
        List<GasValidationDiagnostic> diagnostics)
    {
        if (!change.IsValid)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.InvalidChangeSpec,
                itemTarget,
                $"Effect '{effectId}' contains an invalid or uninitialized base-value change specification at '{itemTarget}'."));
            return;
        }

        if (attributes is not null && !attributes.Contains(change.AttributeId))
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.UnknownAttribute,
                $"{itemTarget}.AttributeId",
                $"Effect '{effectId}' base-value change references unknown AttributeId '{change.AttributeId}'."));
        }
    }

    private static void ValidateAbility(
        GasDefinitionRegistry registry,
        AbilityDefinition ability,
        AttributeSetDefinition? attributes,
        GameplayTagCatalog? tagCatalog,
        List<GasValidationDiagnostic> diagnostics)
    {
        var prefix = $"Ability:{ability.AbilityId}";

        ValidateOptionalQuery(ability.ActivationQuery, $"{prefix}.ActivationQuery", tagCatalog, diagnostics);

        var seenCostAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ability.Costs.Count; i++)
        {
            var cost = ability.Costs[i];
            var costTarget = $"{prefix}.Costs[{i}]";

            if (!AttributeDefinition.IsValidIdentifier(cost.AttributeId))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.InvalidCostAttributeId,
                    $"{costTarget}.AttributeId",
                    $"Ability '{ability.AbilityId}' cost at index {i} has an empty, whitespace, or padded AttributeId."));
            }
            else
            {
                if (!seenCostAttributes.Add(cost.AttributeId))
                {
                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Error,
                        GasDefinitionValidationCodes.DuplicateCostAttribute,
                        $"{costTarget}.AttributeId",
                        $"Ability '{ability.AbilityId}' declares duplicate cost for AttributeId '{cost.AttributeId}'."));
                }

                if (attributes is not null && !attributes.Contains(cost.AttributeId))
                {
                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Error,
                        GasDefinitionValidationCodes.UnknownAttribute,
                        $"{costTarget}.AttributeId",
                        $"Ability '{ability.AbilityId}' cost references unknown AttributeId '{cost.AttributeId}'."));
                }
            }

            if (!double.IsFinite(cost.Amount) || cost.Amount <= 0.0)
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.InvalidCostAmount,
                    $"{costTarget}.Amount",
                    $"Ability '{ability.AbilityId}' cost amount must be a finite positive double (got {cost.Amount})."));
            }
        }

        if (ability.CooldownEffectId is not null)
        {
            var cooldownTarget = $"{prefix}.CooldownEffectId";
            if (!AttributeDefinition.IsValidIdentifier(ability.CooldownEffectId))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.InvalidEffectReference,
                    cooldownTarget,
                    $"Ability '{ability.AbilityId}' CooldownEffectId cannot be empty, whitespace, or padded."));
            }
            else if (!registry.TryGetEffect(ability.CooldownEffectId, out var cooldownEffect))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.UnknownEffectReference,
                    cooldownTarget,
                    $"Ability '{ability.AbilityId}' CooldownEffectId '{ability.CooldownEffectId}' is not registered in GasDefinitionRegistry."));
            }
            else if (cooldownEffect.DurationType != EffectDurationType.Duration)
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.CooldownEffectMustBeDuration,
                    cooldownTarget,
                    $"Ability '{ability.AbilityId}' CooldownEffectId '{ability.CooldownEffectId}' must reference a Duration effect (found {cooldownEffect.DurationType})."));
            }
        }

        ValidateEffectReferenceList(registry, ability.AbilityId, ability.SelfEffects, $"{prefix}.SelfEffects", diagnostics);
        ValidateEffectReferenceList(registry, ability.AbilityId, ability.TargetEffects, $"{prefix}.TargetEffects", diagnostics);
    }

    private static void ValidateEffectReferenceList(
        GasDefinitionRegistry registry,
        string abilityId,
        IReadOnlyList<string> effectIds,
        string fieldPrefix,
        List<GasValidationDiagnostic> diagnostics)
    {
        for (var i = 0; i < effectIds.Count; i++)
        {
            var effectId = effectIds[i];
            var targetId = $"{fieldPrefix}[{i}]";
            if (!AttributeDefinition.IsValidIdentifier(effectId))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.InvalidEffectReference,
                    targetId,
                    $"Ability '{abilityId}' references an empty, whitespace, or padded EffectId at '{targetId}'."));
                continue;
            }

            if (!registry.ContainsEffect(effectId))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.UnknownEffectReference,
                    targetId,
                    $"Ability '{abilityId}' references unknown EffectId '{effectId}' at '{targetId}'."));
            }
        }
    }

    private static void ValidateTagList(
        IReadOnlyList<GameplayTag> tags,
        string fieldPrefix,
        GameplayTagCatalog? tagCatalog,
        List<GasValidationDiagnostic> diagnostics)
    {
        for (var i = 0; i < tags.Count; i++)
        {
            var tag = tags[i];
            var targetId = $"{fieldPrefix}[{i}]";

            if (!tag.IsValid)
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GameplayTagValidationCodes.InvalidTag,
                    targetId,
                    $"Tag at '{targetId}' is invalid (uninitialized/default)."));
                continue;
            }

            if (tagCatalog is null || tagCatalog.Contains(tag))
            {
                continue;
            }

            if (tagCatalog.IsKnownOrAncestor(tag))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Warning,
                    GameplayTagValidationCodes.ImplicitParent,
                    targetId,
                    $"GameplayTag '{tag.Value}' at '{targetId}' is not explicitly declared in the catalog; it only exists as an implicit ancestor."));
                continue;
            }

            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GameplayTagValidationCodes.UnknownTag,
                targetId,
                $"GameplayTag '{tag.Value}' at '{targetId}' is not declared in the supplied GameplayTagCatalog."));
        }
    }

    private static void ValidateOptionalQuery(
        GameplayTagQuery? query,
        string fieldPrefix,
        GameplayTagCatalog? tagCatalog,
        List<GasValidationDiagnostic> diagnostics)
    {
        if (query is null)
        {
            return;
        }

        var queryReport = GameplayTagCatalog.ValidateQuery(query, tagCatalog);
        for (var i = 0; i < queryReport.Diagnostics.Count; i++)
        {
            var entry = queryReport.Diagnostics[i];
            if (string.Equals(entry.Code, GameplayTagValidationCodes.CatalogUnverified, StringComparison.Ordinal))
            {
                continue;
            }

            diagnostics.Add(new GasValidationDiagnostic(
                entry.Severity,
                entry.Code,
                $"{fieldPrefix}({entry.TargetId})",
                entry.Message));
        }
    }
}
