using System.Text;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.gas;

namespace Pal.Gameplay.TableData;

/// <summary>
/// Explicit, fail-closed mapper projecting loaded Luban GAS tables into immutable
/// <see cref="Pal.Gameplay.GAS"/> specifications with defense-in-depth offline validation.
/// </summary>
public static class GasTableMapper
{
    public static GasCatalogSpec ToSpec(
        Tables tables,
        Func<string, AbilityExecutionCallback?>? executorResolver = null)
    {
        ArgumentNullException.ThrowIfNull(tables);

        GameplayTagCatalog tagCatalog = BuildTagCatalog(tables);
        AttributeSetDefinition allAttributes = BuildAllAttributes(tables);
        Dictionary<string, AttributeSetDefinition> attributeSets = BuildAttributeSets(tables, allAttributes);
        (List<EffectDefinition> effects, Dictionary<string, GasEffectMetadata> effectMetadata) = BuildEffects(tables);
        (List<AbilityDefinition> abilities, Dictionary<string, GasAbilityMetadata> abilityMetadata) = BuildAbilities(tables, executorResolver);

        if (!GasDefinitionRegistry.TryCreate(effects, abilities, out GasDefinitionRegistry? registry, out GasResult registryResult) ||
            registry is null)
        {
            throw new TableDataLoadException(
                $"Failed to construct GasDefinitionRegistry ({registryResult.FailureReason}): {registryResult.Message}");
        }

        GasValidationReport validationReport = registry.Validate(allAttributes, tagCatalog);
        if (!validationReport.IsValid)
        {
            throw new TableDataLoadException(FormatValidationErrors("GasDefinitionRegistry", validationReport));
        }

        return new GasCatalogSpec(
            tagCatalog,
            allAttributes,
            attributeSets,
            registry,
            effectMetadata,
            abilityMetadata,
            validationReport);
    }

    private static GameplayTagCatalog BuildTagCatalog(Tables tables)
    {
        var rawTags = new string[tables.TbGameplayTag.DataList.Count];
        for (int i = 0; i < tables.TbGameplayTag.DataList.Count; i++)
        {
            rawTags[i] = tables.TbGameplayTag.DataList[i].Id;
        }

        if (!GameplayTagCatalog.TryCreate(rawTags, out GameplayTagCatalog? catalog, out GasValidationReport report) ||
            !report.IsValid ||
            catalog is null)
        {
            throw new TableDataLoadException(FormatValidationErrors("TbGameplayTag", report));
        }

        return catalog;
    }

    private static AttributeSetDefinition BuildAllAttributes(Tables tables)
    {
        var rows = tables.TbAttribute.DataList;
        var descriptors = new AttributeDefinitionDescriptor[rows.Count];

        for (int i = 0; i < rows.Count; i++)
        {
            AttributeRow row = rows[i];
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException($"gas.TbAttribute[{i}].id must not be empty or whitespace.");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAttribute['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            string scope = $"gas.TbAttribute['{row.Id}']";
            TableDataValidation.ValidateDoubleRange(scope, "default_base_value", row.DefaultBaseValue, 0.0, 999999.0);
            TableDataValidation.ValidateNullableDoubleRange(scope, "min_value", row.MinValue, 0.0, 999999.0);
            TableDataValidation.ValidateNullableDoubleRange(scope, "max_value", row.MaxValue, 0.0, 999999.0);
            _ = TableDataValidation.ValidateAssetPath("gas.TbAttribute", row.Id, "icon_path", row.IconPath);

            string? maxAttrId = string.IsNullOrEmpty(row.MaxAttributeId) ? null : row.MaxAttributeId;
            descriptors[i] = new AttributeDefinitionDescriptor(
                row.Id,
                row.DefaultBaseValue,
                row.MinValue,
                row.MaxValue,
                maxAttrId,
                row.ClampBaseValue);
        }

        if (!AttributeSetDefinition.TryCreate(descriptors, out AttributeSetDefinition? definition, out GasValidationReport report) ||
            !report.IsValid ||
            definition is null)
        {
            throw new TableDataLoadException(FormatValidationErrors("gas.TbAttribute", report));
        }

        return definition;
    }

    private static Dictionary<string, AttributeSetDefinition> BuildAttributeSets(
        Tables tables,
        AttributeSetDefinition allAttributes)
    {
        var sets = new Dictionary<string, AttributeSetDefinition>(StringComparer.OrdinalIgnoreCase);

        foreach (AttributeSetRow row in tables.TbAttributeSet.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("gas.TbAttributeSet contains a row with an empty or whitespace id.");
            }

            if (sets.ContainsKey(row.Id))
            {
                throw new TableDataLoadException(
                    $"gas.TbAttributeSet contains duplicate attribute set id '{row.Id}' (case-insensitive).");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAttributeSet['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (row.AttributeIds is null || row.AttributeIds.Count == 0)
            {
                throw new TableDataLoadException(
                    $"gas.TbAttributeSet['{row.Id}'].attribute_ids must declare at least one attribute.");
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var definitions = new AttributeDefinition[row.AttributeIds.Count];
            for (int i = 0; i < row.AttributeIds.Count; i++)
            {
                string attrId = row.AttributeIds[i];
                if (!allAttributes.TryGetDefinition(attrId, out AttributeDefinition? attrDef) || attrDef is null)
                {
                    throw new TableDataLoadException(
                        $"gas.TbAttributeSet['{row.Id}'].attribute_ids[{i}] references unknown attribute '{attrId}'.");
                }

                if (!seen.Add(attrDef.AttributeId))
                {
                    throw new TableDataLoadException(
                        $"gas.TbAttributeSet['{row.Id}'].attribute_ids contains duplicate attribute '{attrId}'.");
                }

                definitions[i] = attrDef;
            }

            if (!AttributeSetDefinition.TryCreate(definitions, out AttributeSetDefinition? setDef, out GasValidationReport report) ||
                !report.IsValid ||
                setDef is null)
            {
                throw new TableDataLoadException(FormatValidationErrors($"gas.TbAttributeSet['{row.Id}']", report));
            }

            sets.Add(row.Id, setDef);
        }

        return sets;
    }

    private static (List<EffectDefinition> Effects, Dictionary<string, GasEffectMetadata> Metadata) BuildEffects(Tables tables)
    {
        var effects = new List<EffectDefinition>(tables.TbEffect.DataList.Count);
        var metadata = new Dictionary<string, GasEffectMetadata>(StringComparer.OrdinalIgnoreCase);

        foreach (EffectRow row in tables.TbEffect.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("gas.TbEffect contains a row with an empty or whitespace id.");
            }

            if (metadata.ContainsKey(row.Id))
            {
                throw new TableDataLoadException(
                    $"gas.TbEffect contains duplicate effect id '{row.Id}' (case-insensitive).");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbEffect['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (!string.IsNullOrEmpty(row.CueId) && row.CueId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbEffect['{row.Id}'].cue_id '{row.CueId}' does not resolve in TbCueRef.");
            }

            string iconResPath = TableDataValidation.ValidateAssetPath("gas.TbEffect", row.Id, "icon_path", row.IconPath);
            string effectScope = $"gas.TbEffect['{row.Id}']";
            TableDataValidation.ValidateNullableIntRange(effectScope, "duration_steps", row.DurationSteps, 1, 999);
            TableDataValidation.ValidateNullableIntRange(effectScope, "max_stacks", row.MaxStacks, 1, 99);
            EffectDurationType durationType = MapDurationPolicy(row.Id, row.DurationPolicy);
            (int? maxStacks, bool refreshDuration) = MapStacking(row.Id, row.StackingPolicy, row.MaxStacks);

            GameplayTag[] effectTags = MapTags("gas.TbEffect", row.Id, "effect_tags", row.EffectTags);
            GameplayTagQuery? applicationQuery = MapOptionalTagQuery("gas.TbEffect", row.Id, "application_query", row.ApplicationQuery);
            EffectBaseValueChange[] instantChanges = MapBaseValueChanges("gas.TbEffect", row.Id, "instant_changes", row.InstantChanges);
            EffectModifierSpec[] modifiers = MapModifiers("gas.TbEffect", row.Id, "modifiers", row.Modifiers);
            GameplayTag[] grantedTags = MapTags("gas.TbEffect", row.Id, "granted_tags", row.GrantedTags);
            GameplayTagQuery? immunityQuery = MapOptionalTagQuery("gas.TbEffect", row.Id, "immunity_query", row.ImmunityQuery);
            EffectPeriodicSpec? periodic = MapOptionalPeriodic("gas.TbEffect", row.Id, row.Periodic);
            GameplayTagQuery? removeEffectsQuery = MapOptionalTagQuery("gas.TbEffect", row.Id, "remove_effects_query", row.RemoveEffectsQuery);

            EffectDefinition effect;
            try
            {
                effect = new EffectDefinition(
                    effectId: row.Id,
                    durationType: durationType,
                    durationSteps: row.DurationSteps,
                    effectTags: effectTags,
                    applicationQuery: applicationQuery,
                    instantChanges: instantChanges,
                    modifiers: modifiers,
                    grantedTags: grantedTags,
                    immunityQuery: immunityQuery,
                    periodic: periodic,
                    removeEffectsQuery: removeEffectsQuery,
                    maxStacks: maxStacks,
                    refreshDuration: refreshDuration);
            }
            catch (ArgumentException ex)
            {
                throw new TableDataLoadException($"gas.TbEffect['{row.Id}'] is invalid: {ex.Message}", ex);
            }

            effects.Add(effect);
            metadata.Add(row.Id, new GasEffectMetadata(
                row.Id,
                row.NameKey,
                string.IsNullOrEmpty(row.CueId) ? null : row.CueId,
                iconResPath));
        }

        return (effects, metadata);
    }

    private static (List<AbilityDefinition> Abilities, Dictionary<string, GasAbilityMetadata> Metadata) BuildAbilities(
        Tables tables,
        Func<string, AbilityExecutionCallback?>? executorResolver)
    {
        var abilities = new List<AbilityDefinition>(tables.TbAbility.DataList.Count);
        var metadata = new Dictionary<string, GasAbilityMetadata>(StringComparer.OrdinalIgnoreCase);

        foreach (AbilityRow row in tables.TbAbility.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.Id))
            {
                throw new TableDataLoadException("gas.TbAbility contains a row with an empty or whitespace id.");
            }

            if (metadata.ContainsKey(row.Id))
            {
                throw new TableDataLoadException(
                    $"gas.TbAbility contains duplicate ability id '{row.Id}' (case-insensitive).");
            }

            if (string.IsNullOrWhiteSpace(row.NameKey) || row.NameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAbility['{row.Id}'].name_key '{row.NameKey}' does not resolve in l10n.TbText.");
            }

            if (string.IsNullOrWhiteSpace(row.DescKey) || row.DescKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAbility['{row.Id}'].desc_key '{row.DescKey}' does not resolve in l10n.TbText.");
            }

            if (!string.IsNullOrEmpty(row.CastCueId) && row.CastCueId_Ref is null)
            {
                throw new TableDataLoadException(
                    $"gas.TbAbility['{row.Id}'].cast_cue_id '{row.CastCueId}' does not resolve in TbCueRef.");
            }

            TableDataValidation.ValidateAbilityFlags("gas.TbAbility", row.Id, row.Flags);
            string iconResPath = TableDataValidation.ValidateAssetPath("gas.TbAbility", row.Id, "icon_path", row.IconPath);
            GameplayTagMatchMode matchMode = MapTagMatchMode("gas.TbAbility", row.Id, "activation_match_mode", row.ActivationMatchMode);
            GameplayTag[] requiredTags = MapTags("gas.TbAbility", row.Id, "required_tags", row.RequiredTags);
            GameplayTag[] blockedTags = MapTags("gas.TbAbility", row.Id, "blocked_tags", row.BlockedTags);
            GameplayTagQuery? activationQuery = BuildAbilityActivationQuery(requiredTags, blockedTags, matchMode);

            AbilityCost[] costs = MapAbilityCosts(row);
            string? cooldownEffectId = string.IsNullOrEmpty(row.CooldownEffectId) ? null : row.CooldownEffectId;

            AbilityExecutionCallback? customExecution = null;
            if (executorResolver is not null)
            {
                try
                {
                    customExecution = executorResolver(row.Id);
                }
                catch (TableDataLoadException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new TableDataLoadException(
                        $"Failed to resolve custom execution callback for gas.TbAbility['{row.Id}']: {ex.Message}",
                        ex);
                }
            }

            AbilityDefinition ability;
            try
            {
                ability = new AbilityDefinition(
                    abilityId: row.Id,
                    activationQuery: activationQuery,
                    costs: costs,
                    cooldownEffectId: cooldownEffectId,
                    selfEffects: row.SelfEffectIds,
                    targetEffects: row.TargetEffectIds,
                    customExecution: customExecution);
            }
            catch (ArgumentException ex)
            {
                throw new TableDataLoadException($"gas.TbAbility['{row.Id}'] is invalid: {ex.Message}", ex);
            }

            abilities.Add(ability);
            metadata.Add(row.Id, new GasAbilityMetadata(
                row.Id,
                row.NameKey,
                row.DescKey,
                iconResPath,
                string.IsNullOrEmpty(row.CastCueId) ? null : row.CastCueId,
                row.Flags));
        }

        return (abilities, metadata);
    }

    private static AbilityCost[] MapAbilityCosts(AbilityRow row)
    {
        TableDataValidation.ValidateDoubleRange($"gas.TbAbility['{row.Id}']", "cost_amount", row.CostAmount, 0.0, 9999.0);

        if (string.IsNullOrWhiteSpace(row.CostAttributeId))
        {
            if (row.CostAmount > 0.0)
            {
                throw new TableDataLoadException(
                    $"gas.TbAbility['{row.Id}'].cost_amount is {row.CostAmount} but cost_attribute_id is not specified.");
            }

            return [];
        }

        if (row.CostAmount <= 0.0)
        {
            throw new TableDataLoadException(
                $"gas.TbAbility['{row.Id}'].cost_amount must be greater than zero when cost_attribute_id '{row.CostAttributeId}' is specified.");
        }

        try
        {
            return [new AbilityCost(row.CostAttributeId, row.CostAmount)];
        }
        catch (ArgumentException ex)
        {
            throw new TableDataLoadException($"gas.TbAbility['{row.Id}'] cost is invalid: {ex.Message}", ex);
        }
    }

    private static GameplayTagQuery? BuildAbilityActivationQuery(
        GameplayTag[] requiredTags,
        GameplayTag[] blockedTags,
        GameplayTagMatchMode matchMode)
    {
        if (requiredTags.Length == 0 && blockedTags.Length == 0)
        {
            return null;
        }

        if (requiredTags.Length > 0 && blockedTags.Length == 0)
        {
            return GameplayTagQuery.AllTags(requiredTags, matchMode);
        }

        if (requiredTags.Length == 0)
        {
            return GameplayTagQuery.NoTags(blockedTags, matchMode);
        }

        return GameplayTagQuery.And(
            GameplayTagQuery.AllTags(requiredTags, matchMode),
            GameplayTagQuery.NoTags(blockedTags, matchMode));
    }

    private static EffectDurationType MapDurationPolicy(string effectId, DurationPolicy policy) => policy switch
    {
        DurationPolicy.Instant => EffectDurationType.Instant,
        DurationPolicy.Duration => EffectDurationType.Duration,
        DurationPolicy.Infinite => EffectDurationType.Infinite,
        _ => throw new TableDataLoadException(
            $"gas.TbEffect['{effectId}'].duration_policy has undefined enum value '{(int)policy}'."),
    };

    private static (int? MaxStacks, bool RefreshDuration) MapStacking(
        string effectId,
        StackingPolicy policy,
        int? maxStacks) => policy switch
    {
        StackingPolicy.None => maxStacks.HasValue
            ? throw new TableDataLoadException(
                $"gas.TbEffect['{effectId}'].max_stacks ({maxStacks.Value}) must be null when stacking_policy is None.")
            : (null, false),
        StackingPolicy.LimitStacks => maxStacks is > 0
            ? (maxStacks, false)
            : throw new TableDataLoadException(
                $"gas.TbEffect['{effectId}'].max_stacks must be a positive integer when stacking_policy is LimitStacks."),
        StackingPolicy.LimitAndRefresh => maxStacks is > 0
            ? (maxStacks, true)
            : throw new TableDataLoadException(
                $"gas.TbEffect['{effectId}'].max_stacks must be a positive integer when stacking_policy is LimitAndRefresh."),
        _ => throw new TableDataLoadException(
            $"gas.TbEffect['{effectId}'].stacking_policy has undefined enum value '{(int)policy}'."),
    };

    private static AttributeModifierOp MapModifierOp(string tableName, string recordId, string fieldPath, ModifierOp op) => op switch
    {
        ModifierOp.Add => AttributeModifierOp.Add,
        ModifierOp.Multiply => AttributeModifierOp.Multiply,
        ModifierOp.Override => AttributeModifierOp.Override,
        _ => throw new TableDataLoadException(
            $"{tableName}['{recordId}'].{fieldPath} has undefined ModifierOp value '{(int)op}'."),
    };

    private static GameplayTagMatchMode MapTagMatchMode(string tableName, string recordId, string fieldPath, TagMatchMode mode) => mode switch
    {
        TagMatchMode.Hierarchical => GameplayTagMatchMode.Hierarchical,
        TagMatchMode.Exact => GameplayTagMatchMode.Exact,
        _ => throw new TableDataLoadException(
            $"{tableName}['{recordId}'].{fieldPath} has undefined TagMatchMode value '{(int)mode}'."),
    };

    private static EffectMagnitude MapMagnitude(string tableName, string recordId, string fieldPath, MagnitudeSpec? spec)
    {
        if (spec is null)
        {
            throw new TableDataLoadException($"{tableName}['{recordId}'].{fieldPath} must not be null.");
        }

        string scope = $"{tableName}['{recordId}'].{fieldPath}";
        try
        {
            switch (spec)
            {
                case ConstantMagnitude constant:
                    TableDataValidation.ValidateDoubleRange(scope, "value", constant.Value, -99999.0, 99999.0);
                    return EffectMagnitude.Constant(constant.Value);
                case ParameterMagnitude param:
                    TableDataValidation.ValidateNullableDoubleRange(scope, "default_value", param.DefaultValue, -99999.0, 99999.0);
                    return EffectMagnitude.FromParameter(param.ParameterKey, param.DefaultValue);
                default:
                    throw new TableDataLoadException(
                        $"{scope} has unsupported MagnitudeSpec type '{spec.GetType().Name}'.");
            }
        }
        catch (ArgumentException ex)
        {
            throw new TableDataLoadException($"{scope} is invalid: {ex.Message}", ex);
        }
    }

    private static EffectBaseValueChange[] MapBaseValueChanges(
        string tableName,
        string recordId,
        string fieldPath,
        List<BaseValueChangeSpec>? specs)
    {
        if (specs is null || specs.Count == 0)
        {
            return [];
        }

        var result = new EffectBaseValueChange[specs.Count];
        for (int i = 0; i < specs.Count; i++)
        {
            BaseValueChangeSpec item = specs[i]
                ?? throw new TableDataLoadException($"{tableName}['{recordId}'].{fieldPath}[{i}] must not be null.");
            string itemPath = $"{fieldPath}[{i}]";
            AttributeModifierOp op = MapModifierOp(tableName, recordId, $"{itemPath}.operation", item.Operation);
            EffectMagnitude magnitude = MapMagnitude(tableName, recordId, $"{itemPath}.magnitude", item.Magnitude);
            try
            {
                result[i] = new EffectBaseValueChange(item.AttributeId, magnitude, op);
            }
            catch (ArgumentException ex)
            {
                throw new TableDataLoadException($"{tableName}['{recordId}'].{itemPath} is invalid: {ex.Message}", ex);
            }
        }

        return result;
    }

    private static EffectModifierSpec[] MapModifiers(
        string tableName,
        string recordId,
        string fieldPath,
        List<ModifierSpec>? specs)
    {
        if (specs is null || specs.Count == 0)
        {
            return [];
        }

        var result = new EffectModifierSpec[specs.Count];
        for (int i = 0; i < specs.Count; i++)
        {
            ModifierSpec item = specs[i]
                ?? throw new TableDataLoadException($"{tableName}['{recordId}'].{fieldPath}[{i}] must not be null.");
            string itemPath = $"{fieldPath}[{i}]";
            TableDataValidation.ValidateIntRange($"{tableName}['{recordId}'].{itemPath}", "priority", item.Priority, -100, 100);
            AttributeModifierOp op = MapModifierOp(tableName, recordId, $"{itemPath}.operation", item.Operation);
            EffectMagnitude magnitude = MapMagnitude(tableName, recordId, $"{itemPath}.magnitude", item.Magnitude);
            try
            {
                result[i] = new EffectModifierSpec(item.AttributeId, op, magnitude, item.Priority);
            }
            catch (ArgumentException ex)
            {
                throw new TableDataLoadException($"{tableName}['{recordId}'].{itemPath} is invalid: {ex.Message}", ex);
            }
        }

        return result;
    }

    private static EffectPeriodicSpec? MapOptionalPeriodic(string tableName, string recordId, PeriodicSpec? periodic)
    {
        if (periodic is null)
        {
            return null;
        }

        TableDataValidation.ValidateIntRange($"{tableName}['{recordId}'].periodic", "period_steps", periodic.PeriodSteps, 1, 999);
        EffectBaseValueChange[] changes = MapBaseValueChanges(tableName, recordId, "periodic.changes", periodic.Changes);
        return new EffectPeriodicSpec(periodic.PeriodSteps, changes, periodic.ExecuteOnApplication);
    }

    private static GameplayTag[] MapTags(string tableName, string recordId, string fieldPath, List<string>? rawTags)
    {
        if (rawTags is null || rawTags.Count == 0)
        {
            return [];
        }

        var tags = new GameplayTag[rawTags.Count];
        for (int i = 0; i < rawTags.Count; i++)
        {
            string raw = rawTags[i];
            if (!GameplayTag.TryParse(raw, out GameplayTag parsed))
            {
                throw new TableDataLoadException(
                    $"{tableName}['{recordId}'].{fieldPath}[{i}] contains invalid GameplayTag '{raw}'.");
            }

            tags[i] = parsed;
        }

        return tags;
    }

    private static GameplayTagQuery? MapOptionalTagQuery(
        string tableName,
        string recordId,
        string fieldPath,
        TagQueryExpr? expr)
    {
        if (expr is null)
        {
            return null;
        }

        return MapTagQuery(tableName, recordId, fieldPath, expr);
    }

    private static GameplayTagQuery MapTagQuery(
        string tableName,
        string recordId,
        string fieldPath,
        TagQueryExpr expr)
    {
        try
        {
            return expr switch
            {
                AllTagsQuery all => MapTagLeafQuery(tableName, recordId, fieldPath, all.MatchMode, all.Tags, GameplayTagQuery.AllTags),
                AnyTagsQuery any => MapTagLeafQuery(tableName, recordId, fieldPath, any.MatchMode, any.Tags, GameplayTagQuery.AnyTags),
                NoTagsQuery none => MapTagLeafQuery(tableName, recordId, fieldPath, none.MatchMode, none.Tags, GameplayTagQuery.NoTags),
                AndQuery and => GameplayTagQuery.And(MapCompositeQueryChildren(tableName, recordId, fieldPath, and.Children)),
                OrQuery or => GameplayTagQuery.Or(MapCompositeQueryChildren(tableName, recordId, fieldPath, or.Children)),
                NotQuery not => not.Operand is null
                    ? throw new TableDataLoadException($"{tableName}['{recordId}'].{fieldPath}.operand must not be null.")
                    : GameplayTagQuery.Not(MapTagQuery(tableName, recordId, $"{fieldPath}.operand", not.Operand)),
                _ => throw new TableDataLoadException(
                    $"{tableName}['{recordId}'].{fieldPath} has unsupported TagQueryExpr type '{expr.GetType().Name}'."),
            };
        }
        catch (ArgumentException ex)
        {
            throw new TableDataLoadException($"{tableName}['{recordId}'].{fieldPath} is invalid: {ex.Message}", ex);
        }
    }

    private static GameplayTagQuery MapTagLeafQuery(
        string tableName,
        string recordId,
        string fieldPath,
        TagMatchMode rawMatchMode,
        List<string>? rawTags,
        Func<IEnumerable<GameplayTag>, GameplayTagMatchMode, GameplayTagQuery> factory)
    {
        GameplayTagMatchMode mode = MapTagMatchMode(tableName, recordId, $"{fieldPath}.match_mode", rawMatchMode);
        GameplayTag[] tags = MapTags(tableName, recordId, $"{fieldPath}.tags", rawTags);
        if (tags.Length == 0)
        {
            throw new TableDataLoadException($"{tableName}['{recordId}'].{fieldPath}.tags must not be empty.");
        }

        return factory(tags, mode);
    }

    private static GameplayTagQuery[] MapCompositeQueryChildren(
        string tableName,
        string recordId,
        string fieldPath,
        List<TagQueryExpr>? rawChildren)
    {
        if (rawChildren is null || rawChildren.Count == 0)
        {
            throw new TableDataLoadException($"{tableName}['{recordId}'].{fieldPath}.children must not be empty.");
        }

        var children = new GameplayTagQuery[rawChildren.Count];
        for (int i = 0; i < rawChildren.Count; i++)
        {
            TagQueryExpr child = rawChildren[i]
                ?? throw new TableDataLoadException($"{tableName}['{recordId}'].{fieldPath}.children[{i}] must not be null.");
            children[i] = MapTagQuery(tableName, recordId, $"{fieldPath}.children[{i}]", child);
        }

        return children;
    }

    private static string FormatValidationErrors(string scope, GasValidationReport report)
    {
        var sb = new StringBuilder();
        sb.Append(scope);
        sb.Append(" failed GAS offline validation (status=");
        sb.Append(report.Status);
        sb.Append("): ");

        bool first = true;
        foreach (GasValidationDiagnostic diag in report.Diagnostics)
        {
            if (diag.Severity != GasValidationSeverity.Error && report.HasErrors)
            {
                continue;
            }

            if (!first)
            {
                sb.Append("; ");
            }

            sb.Append('[');
            sb.Append(diag.Code);
            sb.Append("] ");
            sb.Append(diag.TargetId);
            sb.Append(": ");
            sb.Append(diag.Message);
            first = false;
        }

        return sb.ToString();
    }
}
