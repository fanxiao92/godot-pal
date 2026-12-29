#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Editor-independent (zero <c>EditorInterface</c> dependency), non-throwing, two-layer static
/// validator for GAS Config Directories. Collects all Layer-1 (Godot Resource and directory
/// boundary/mapping) and Layer-2 (pure .NET <see cref="GameplayTagCatalog"/>,
/// <see cref="AttributeSetValidator"/>, and <see cref="GasDefinitionRegistry.Validate"/>)
/// diagnostics in a single pass and reverse-maps every diagnostic back to its exact <c>.tres</c>
/// <see cref="GasResourceValidationDiagnostic.ResourcePath"/>, loaded <see cref="Resource"/>,
/// logical <see cref="GasResourceValidationDiagnostic.TargetId"/>, and
/// <see cref="GasResourceValidationDiagnostic.FieldPath"/>.
/// </summary>
public static class GasResourceValidator
{
    /// <summary>
    /// Inspects and statically validates a GAS Config Directory in a single read-only, non-throwing pass.
    /// </summary>
    public static GasResourceValidationReport Validate(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            var diagnostics = new[]
            {
                new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.InvalidRootDirectory,
                    rootDirectory ?? string.Empty,
                    Resource: null,
                    TargetId: "RootDirectory",
                    FieldPath: string.Empty,
                    Message: "GAS Config Directory root path cannot be null or whitespace."),
            };

            return new GasResourceValidationReport(
                rootDirectory ?? string.Empty,
                diagnostics,
                isUnverified: false,
                snapshot: null);
        }

        GasConfigDirectorySnapshot snapshot = GasConfigDirectoryLoader.InspectDirectory(rootDirectory);
        return Validate(snapshot);
    }

    /// <summary>
    /// Statically validates an already loaded <see cref="GasConfigDirectorySnapshot"/> in a single
    /// read-only, non-throwing pass without mutating any resource instance.
    /// </summary>
    public static GasResourceValidationReport Validate(GasConfigDirectorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var diagnostics = new List<GasResourceValidationDiagnostic>();
        if (!snapshot.RootDirectoryExists)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.MissingRootDirectory,
                snapshot.RootDirectory,
                Resource: null,
                TargetId: snapshot.RootDirectory,
                FieldPath: string.Empty,
                Message: $"GAS Config Directory does not exist: '{snapshot.RootDirectory}'."));

            return new GasResourceValidationReport(
                snapshot.RootDirectory,
                diagnostics,
                isUnverified: false,
                snapshot: snapshot);
        }

        // 1. Validate optional tag_catalog.tres
        GameplayTagCatalog? effectiveTagCatalog = ValidateTagCatalog(
            snapshot.TagCatalog,
            diagnostics,
            out bool isTagCatalogMissing);

        // 2. Validate required attribute_set.tres
        AttributeSetDefinition? effectiveAttributes = ValidateAttributeSet(
            snapshot.AttributeSet,
            diagnostics);

        // 3. Layer-1 validate & partial-safe map all effects/*.tres
        var effectEntriesById = new Dictionary<string, EffectValidationContext>(StringComparer.OrdinalIgnoreCase);
        var registryEffects = new List<EffectDefinition>();
        var extraEffects = new List<(EffectDefinition Definition, EffectValidationContext Context)>();

        for (int i = 0; i < snapshot.Effects.Count; i++)
        {
            ProcessEffectEntry(
                snapshot.Effects[i],
                effectiveAttributes,
                effectEntriesById,
                registryEffects,
                extraEffects,
                diagnostics);
        }

        // 4. Layer-1 validate & partial-safe map all abilities/*.tres
        var abilityEntriesById = new Dictionary<string, AbilityValidationContext>(StringComparer.OrdinalIgnoreCase);
        var registryAbilities = new List<AbilityDefinition>();
        var extraAbilities = new List<(AbilityDefinition Definition, AbilityValidationContext Context)>();

        for (int i = 0; i < snapshot.Abilities.Count; i++)
        {
            ProcessAbilityEntry(
                snapshot.RootDirectory,
                snapshot.Abilities[i],
                abilityEntriesById,
                registryAbilities,
                extraAbilities,
                diagnostics);
        }

        // 5. Layer-2 pure .NET static validation & reverse mapping
        bool isUnverified = isTagCatalogMissing;
        if (GasDefinitionRegistry.TryCreate(registryEffects, registryAbilities, out GasDefinitionRegistry? registry, out _))
        {
            GasValidationReport layer2Report = registry.Validate(effectiveAttributes, effectiveTagCatalog);
            if (isTagCatalogMissing && layer2Report.IsUnverified)
            {
                isUnverified = true;
            }

            ReverseMapDefinitionDiagnostics(
                layer2Report.Diagnostics,
                snapshot,
                effectEntriesById,
                abilityEntriesById,
                isTagCatalogMissing,
                includeUnverifiedInfo: true,
                diagnostics);
        }

        // 6. Run Layer-2 checks on duplicate / invalid-ID effects & abilities so internal errors are never hidden
        for (int i = 0; i < extraEffects.Count; i++)
        {
            (EffectDefinition def, EffectValidationContext ctx) = extraEffects[i];
            if (GasDefinitionRegistry.TryCreate(new[] { def }, null, out GasDefinitionRegistry? singleRegistry, out _))
            {
                GasValidationReport extraReport = singleRegistry.Validate(effectiveAttributes, effectiveTagCatalog);
                var singleEffectMap = new Dictionary<string, EffectValidationContext>(StringComparer.OrdinalIgnoreCase)
                {
                    [def.EffectId] = ctx,
                };
                ReverseMapDefinitionDiagnostics(
                    extraReport.Diagnostics,
                    snapshot,
                    singleEffectMap,
                    abilityEntriesById,
                    isTagCatalogMissing,
                    includeUnverifiedInfo: false,
                    diagnostics);
            }
        }

        for (int i = 0; i < extraAbilities.Count; i++)
        {
            (AbilityDefinition def, AbilityValidationContext ctx) = extraAbilities[i];
            if (GasDefinitionRegistry.TryCreate(registryEffects, new[] { def }, out GasDefinitionRegistry? singleRegistry, out _))
            {
                GasValidationReport extraReport = singleRegistry.Validate(effectiveAttributes, effectiveTagCatalog);
                var singleAbilityMap = new Dictionary<string, AbilityValidationContext>(StringComparer.OrdinalIgnoreCase)
                {
                    [def.AbilityId] = ctx,
                };
                ReverseMapDefinitionDiagnostics(
                    extraReport.Diagnostics,
                    snapshot,
                    effectEntriesById,
                    singleAbilityMap,
                    isTagCatalogMissing,
                    includeUnverifiedInfo: false,
                    diagnostics);
            }
        }

        return new GasResourceValidationReport(
            snapshot.RootDirectory,
            diagnostics,
            isUnverified: isUnverified,
            snapshot: snapshot);
    }

    /// <summary>
    /// Validates a GAS Config Directory in a single pass and builds an immutable
    /// <see cref="GasConfigSpecBundle"/> without reloading resources from disk when no errors exist
    /// (<see cref="GasValidationStatus.Valid"/> or <see cref="GasValidationStatus.Unverified"/>).
    /// </summary>
    public static GasResourceValidationReport ValidateAndBuildSpec(
        string rootDirectory,
        out GasConfigSpecBundle? specBundle,
        Func<string, AbilityExecutionCallback?>? executorResolver = null)
    {
        GasResourceValidationReport report = Validate(rootDirectory);
        specBundle = !report.HasErrors && report.Snapshot is not null
            ? report.Snapshot.ToSpec(executorResolver)
            : null;
        return report;
    }

    /// <summary>
    /// Validates an already loaded snapshot and builds an immutable <see cref="GasConfigSpecBundle"/>
    /// when no errors exist (<see cref="GasValidationStatus.Valid"/> or
    /// <see cref="GasValidationStatus.Unverified"/>).
    /// </summary>
    public static GasResourceValidationReport ValidateAndBuildSpec(
        GasConfigDirectorySnapshot snapshot,
        out GasConfigSpecBundle? specBundle,
        Func<string, AbilityExecutionCallback?>? executorResolver = null)
    {
        GasResourceValidationReport report = Validate(snapshot);
        specBundle = !report.HasErrors
            ? snapshot.ToSpec(executorResolver)
            : null;
        return report;
    }

    private static GameplayTagCatalog? ValidateTagCatalog(
        GasLoadedResource<GasTagCatalogResource> tagCatalogEntry,
        List<GasResourceValidationDiagnostic> diagnostics,
        out bool isTagCatalogMissing)
    {
        if (!tagCatalogEntry.Exists)
        {
            isTagCatalogMissing = true;
            return null;
        }

        isTagCatalogMissing = false;
        if (!tagCatalogEntry.IsLoaded || tagCatalogEntry.Resource is null)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.ResourceLoadFailed,
                tagCatalogEntry.ResourcePath,
                Resource: null,
                TargetId: tagCatalogEntry.RelativePath,
                FieldPath: string.Empty,
                Message: tagCatalogEntry.LoadError ?? $"Failed to load tag catalog resource '{tagCatalogEntry.ResourcePath}'."));
            return null;
        }

        string?[] rawTags = tagCatalogEntry.Resource.ExtractRawTags();
        if (GameplayTagCatalog.TryCreate(rawTags, out GameplayTagCatalog? catalog, out GasValidationReport report) &&
            catalog is not null)
        {
            return catalog;
        }

        // Track duplicate indices per canonical tag so repeated duplicates map to exact Tags[i] slots.
        var duplicateIndicesByTag = new Dictionary<GameplayTag, Queue<int>>();
        var seenTags = new HashSet<GameplayTag>();
        var validUniqueTags = new List<GameplayTag>();

        for (int i = 0; i < rawTags.Length; i++)
        {
            if (!GameplayTag.TryParse(rawTags[i], out GameplayTag parsed))
            {
                continue;
            }

            if (!seenTags.Add(parsed))
            {
                if (!duplicateIndicesByTag.TryGetValue(parsed, out Queue<int>? queue))
                {
                    queue = new Queue<int>();
                    duplicateIndicesByTag[parsed] = queue;
                }

                queue.Enqueue(i);
            }
            else
            {
                validUniqueTags.Add(parsed);
            }
        }

        for (int i = 0; i < report.Diagnostics.Count; i++)
        {
            GasValidationDiagnostic diag = report.Diagnostics[i];
            string fieldPath = ResolveTagCatalogFieldPath(diag, duplicateIndicesByTag);
            diagnostics.Add(new GasResourceValidationDiagnostic(
                diag.Severity,
                diag.Code,
                tagCatalogEntry.ResourcePath,
                tagCatalogEntry.Resource,
                diag.TargetId,
                fieldPath,
                diag.Message));
        }

        // Build best-effort catalog from valid declared tags so Layer-2 still checks effect/ability tags.
        GameplayTagCatalog.TryCreate(validUniqueTags, out GameplayTagCatalog? bestEffort, out _);
        return bestEffort;
    }

    private static string ResolveTagCatalogFieldPath(
        GasValidationDiagnostic diag,
        Dictionary<GameplayTag, Queue<int>> duplicateIndicesByTag)
    {
        if (TryExtractBracketIndex(diag.TargetId, "declaredTags[", out int declIndex))
        {
            return $"Tags[{declIndex}]";
        }

        if (string.Equals(diag.Code, GameplayTagValidationCodes.DuplicateTag, StringComparison.Ordinal) &&
            GameplayTag.TryParse(diag.TargetId, out GameplayTag dupTag) &&
            duplicateIndicesByTag.TryGetValue(dupTag, out Queue<int>? queue) &&
            queue.Count > 0)
        {
            return $"Tags[{queue.Dequeue()}]";
        }

        return "Tags";
    }

    private static AttributeSetDefinition? ValidateAttributeSet(
        GasLoadedResource<GasAttributeSetResource> attrSetEntry,
        List<GasResourceValidationDiagnostic> diagnostics)
    {
        if (!attrSetEntry.Exists)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.MissingAttributeSet,
                attrSetEntry.ResourcePath,
                Resource: null,
                TargetId: "AttributeSet",
                FieldPath: string.Empty,
                Message: attrSetEntry.LoadError ?? $"Required GAS attribute set resource was not found: '{attrSetEntry.ResourcePath}'."));
            return null;
        }

        if (!attrSetEntry.IsLoaded || attrSetEntry.Resource is null)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.ResourceLoadFailed,
                attrSetEntry.ResourcePath,
                Resource: null,
                TargetId: attrSetEntry.RelativePath,
                FieldPath: string.Empty,
                Message: attrSetEntry.LoadError ?? $"Failed to load attribute set resource '{attrSetEntry.ResourcePath}'."));
            return null;
        }

        GasAttributeSetResource resource = attrSetEntry.Resource;
        global::Godot.Collections.Array<GasAttributeResource>? entries = resource.Attributes;
        int count = entries?.Count ?? 0;

        var descriptors = new List<AttributeDefinitionDescriptor>(count);
        var originalIndices = new List<int>(count);
        var firstIndexById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var duplicateIndicesById = new Dictionary<string, Queue<int>>(StringComparer.OrdinalIgnoreCase);
        var validUniqueIds = new List<string>();

        for (int i = 0; i < count; i++)
        {
            GasAttributeResource? entry = entries![i];
            if (entry is null)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.NullReference,
                    attrSetEntry.ResourcePath,
                    resource,
                    TargetId: $"Attributes[{i}]",
                    FieldPath: $"Attributes[{i}]",
                    Message: $"Attribute set entry at 'Attributes[{i}]' cannot be null."));
                continue;
            }

            AttributeDefinitionDescriptor descriptor = entry.ToDescriptor();
            descriptors.Add(descriptor);
            originalIndices.Add(i);

            if (IsValidIdentifier(descriptor.AttributeId))
            {
                string id = descriptor.AttributeId!;
                if (!firstIndexById.ContainsKey(id))
                {
                    firstIndexById[id] = i;
                    validUniqueIds.Add(id);
                }
                else
                {
                    if (!duplicateIndicesById.TryGetValue(id, out Queue<int>? queue))
                    {
                        queue = new Queue<int>();
                        duplicateIndicesById[id] = queue;
                    }

                    queue.Enqueue(i);
                }
            }
        }

        if (AttributeSetDefinition.TryCreate(descriptors, out AttributeSetDefinition? attributes, out GasValidationReport report) &&
            attributes is not null)
        {
            return attributes;
        }

        string? activeDuplicateId = null;
        int activeDuplicateOriginalIndex = -1;

        for (int i = 0; i < report.Diagnostics.Count; i++)
        {
            GasValidationDiagnostic diag = report.Diagnostics[i];
            int originalIndex = ResolveAttributeOriginalIndex(
                diag,
                originalIndices,
                firstIndexById,
                duplicateIndicesById,
                ref activeDuplicateId,
                ref activeDuplicateOriginalIndex);

            string targetId = diag.TargetId;
            if (TryExtractBracketIndex(diag.TargetId, "[", out _) && originalIndex >= 0)
            {
                targetId = $"Attributes[{originalIndex}]";
            }

            string fieldPath = ResolveAttributeFieldPath(diag, originalIndex);
            diagnostics.Add(new GasResourceValidationDiagnostic(
                diag.Severity,
                diag.Code,
                attrSetEntry.ResourcePath,
                resource,
                targetId,
                fieldPath,
                diag.Message));
        }

        // Build best-effort attribute schema from declared valid IDs so Layer-2 still checks effect/ability AttributeIds.
        if (validUniqueIds.Count == 0)
        {
            return AttributeSetDefinition.Create(Array.Empty<AttributeDefinitionDescriptor>());
        }

        var minimalDescriptors = new AttributeDefinitionDescriptor[validUniqueIds.Count];
        for (int i = 0; i < validUniqueIds.Count; i++)
        {
            minimalDescriptors[i] = new AttributeDefinitionDescriptor(validUniqueIds[i]);
        }

        AttributeSetDefinition.TryCreate(minimalDescriptors, out AttributeSetDefinition? bestEffort, out _);
        return bestEffort;
    }

    private static int ResolveAttributeOriginalIndex(
        GasValidationDiagnostic diag,
        List<int> originalIndices,
        Dictionary<string, int> firstIndexById,
        Dictionary<string, Queue<int>> duplicateIndicesById,
        ref string? activeDuplicateId,
        ref int activeDuplicateOriginalIndex)
    {
        if (TryExtractBracketIndex(diag.TargetId, "[", out int mappedIndex) &&
            mappedIndex >= 0 &&
            mappedIndex < originalIndices.Count)
        {
            activeDuplicateId = null;
            activeDuplicateOriginalIndex = -1;
            return originalIndices[mappedIndex];
        }

        if (string.Equals(diag.Code, AttributeValidationCodes.DuplicateAttributeId, StringComparison.Ordinal))
        {
            if (duplicateIndicesById.TryGetValue(diag.TargetId, out Queue<int>? queue) && queue.Count > 0)
            {
                activeDuplicateId = diag.TargetId;
                activeDuplicateOriginalIndex = queue.Dequeue();
                return activeDuplicateOriginalIndex;
            }
        }

        // Cross-attribute pass (MissingMaxAttribute / DependencyCycle) always targets accepted entries.
        if (string.Equals(diag.Code, AttributeValidationCodes.MissingMaxAttribute, StringComparison.Ordinal) ||
            string.Equals(diag.Code, AttributeValidationCodes.DependencyCycle, StringComparison.Ordinal))
        {
            activeDuplicateId = null;
            activeDuplicateOriginalIndex = -1;
        }
        else if (activeDuplicateId is not null &&
                 string.Equals(activeDuplicateId, diag.TargetId, StringComparison.OrdinalIgnoreCase))
        {
            return activeDuplicateOriginalIndex;
        }
        else
        {
            activeDuplicateId = null;
            activeDuplicateOriginalIndex = -1;
        }

        return firstIndexById.TryGetValue(diag.TargetId, out int firstIndex) ? firstIndex : -1;
    }

    private static string ResolveAttributeFieldPath(GasValidationDiagnostic diag, int originalIndex)
    {
        string prefix = originalIndex >= 0 ? $"Attributes[{originalIndex}]" : "Attributes";
        return diag.Code switch
        {
            AttributeValidationCodes.InvalidAttributeId => $"{prefix}.AttributeId",
            AttributeValidationCodes.DuplicateAttributeId => $"{prefix}.AttributeId",
            AttributeValidationCodes.InvalidBounds => $"{prefix}.MinValue",
            AttributeValidationCodes.InvalidMaxAttributeId => $"{prefix}.MaxAttributeId",
            AttributeValidationCodes.MissingMaxAttribute => $"{prefix}.MaxAttributeId",
            AttributeValidationCodes.DependencyCycle => $"{prefix}.MaxAttributeId",
            AttributeValidationCodes.NonFiniteValue => ResolveNonFiniteAttributeSubField(prefix, diag.Message),
            _ => prefix,
        };
    }

    private static string ResolveNonFiniteAttributeSubField(string prefix, string message)
    {
        if (message.Contains("DefaultBaseValue", StringComparison.Ordinal))
        {
            return $"{prefix}.DefaultBaseValue";
        }

        if (message.Contains("MinValue", StringComparison.Ordinal))
        {
            return $"{prefix}.MinValue";
        }

        if (message.Contains("MaxValue", StringComparison.Ordinal))
        {
            return $"{prefix}.MaxValue";
        }

        return prefix;
    }

    private static void ProcessEffectEntry(
        GasLoadedResource<GasEffectResource> entry,
        AttributeSetDefinition? effectiveAttributes,
        Dictionary<string, EffectValidationContext> effectEntriesById,
        List<EffectDefinition> registryEffects,
        List<(EffectDefinition Definition, EffectValidationContext Context)> extraEffects,
        List<GasResourceValidationDiagnostic> diagnostics)
    {
        if (!entry.IsLoaded || entry.Resource is null)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.ResourceLoadFailed,
                entry.ResourcePath,
                Resource: null,
                TargetId: entry.RelativePath,
                FieldPath: string.Empty,
                Message: entry.LoadError ?? $"Failed to load effect resource '{entry.ResourcePath}'."));
            return;
        }

        GasEffectResource res = entry.Resource;
        string resolvedId = res.ResolveEffectId(entry.ResourcePath);
        bool hasValidId = IsValidIdentifier(resolvedId);
        string displayId = hasValidId ? resolvedId : entry.RelativePath;
        string entityPrefix = $"Effect:{displayId}";

        if (!hasValidId)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.InvalidResourceId,
                entry.ResourcePath,
                res,
                TargetId: $"{entityPrefix}.EffectId",
                FieldPath: nameof(GasEffectResource.EffectId),
                Message: $"Effect resource '{entry.ResourcePath}' has an empty, whitespace, or padded EffectId ('{resolvedId}')."));
        }

        bool isDuplicate = false;
        if (hasValidId && effectEntriesById.TryGetValue(resolvedId, out EffectValidationContext? existing))
        {
            isDuplicate = true;
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.DuplicateEffectId,
                entry.ResourcePath,
                res,
                TargetId: $"{entityPrefix}.EffectId",
                FieldPath: nameof(GasEffectResource.EffectId),
                Message: $"Duplicate EffectId '{resolvedId}' (case-insensitive) conflicts with '{existing.Entry.ResourcePath}'."));
        }

        bool hasValidDurationType = Enum.IsDefined(res.DurationType);
        if (!hasValidDurationType)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.InvalidEnumValue,
                entry.ResourcePath,
                res,
                TargetId: $"{entityPrefix}.DurationType",
                FieldPath: nameof(GasEffectResource.DurationType),
                Message: $"Effect '{displayId}' has undefined EffectDurationType value '{(int)res.DurationType}'."));
        }

        List<GameplayTag> effectTags = ValidateTagArray(
            res.EffectTags,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasEffectResource.EffectTags),
            diagnostics,
            out List<int> effectTagsIndexMap);

        GameplayTagQuery? applicationQuery = ValidateTagQuery(
            res.ApplicationQuery,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasEffectResource.ApplicationQuery),
            diagnostics);

        List<EffectBaseValueChange> instantChanges = ValidateBaseValueChanges(
            res.InstantChanges,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasEffectResource.InstantChanges),
            effectiveAttributes,
            diagnostics,
            out List<int> instantChangesIndexMap);

        List<EffectModifierSpec> modifiers = ValidateModifiers(
            res.Modifiers,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasEffectResource.Modifiers),
            effectiveAttributes,
            diagnostics,
            out List<int> modifiersIndexMap);

        List<GameplayTag> grantedTags = ValidateTagArray(
            res.GrantedTags,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasEffectResource.GrantedTags),
            diagnostics,
            out List<int> grantedTagsIndexMap);

        GameplayTagQuery? immunityQuery = ValidateTagQuery(
            res.ImmunityQuery,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasEffectResource.ImmunityQuery),
            diagnostics);

        EffectPeriodicSpec? periodic = null;
        var periodicChangesIndexMap = new List<int>();
        bool hadRawPeriodicChanges = false;
        if (res.Periodic is not null)
        {
            hadRawPeriodicChanges = (res.Periodic.Changes?.Count ?? 0) > 0;
            List<EffectBaseValueChange> periodicChanges = ValidateBaseValueChanges(
                res.Periodic.Changes,
                entry.ResourcePath,
                res,
                entityPrefix,
                $"{nameof(GasEffectResource.Periodic)}.{nameof(GasPeriodicModificationResource.Changes)}",
                effectiveAttributes,
                diagnostics,
                out periodicChangesIndexMap);
            periodic = new EffectPeriodicSpec(
                res.Periodic.PeriodSteps,
                periodicChanges,
                res.Periodic.ExecutePeriodicOnApplication);
        }

        GameplayTagQuery? removeEffectsQuery = ValidateTagQuery(
            res.RemoveEffectsQuery,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasEffectResource.RemoveEffectsQuery),
            diagnostics);

        // If DurationType is invalid, Layer-2 cannot construct EffectDefinition; check MaxStacks directly.
        if (!hasValidDurationType)
        {
            if (res.HasMaxStacks && res.MaxStacks <= 0)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.InvalidMaxStacks,
                    entry.ResourcePath,
                    res,
                    TargetId: $"{entityPrefix}.MaxStacks",
                    FieldPath: nameof(GasEffectResource.MaxStacks),
                    Message: $"Effect '{displayId}' MaxStacks must be greater than zero when specified (got {res.MaxStacks})."));
            }

            return;
        }

        // Report structural disallowed fields on Instant / Non-Instant when raw entries existed but failed Layer-1 mapping.
        if (res.DurationType == EffectDurationType.Instant)
        {
            if ((res.Modifiers?.Count ?? 0) > 0 && modifiers.Count == 0)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.InstantEffectDisallowedField,
                    entry.ResourcePath,
                    res,
                    TargetId: $"{entityPrefix}.Modifiers",
                    FieldPath: nameof(GasEffectResource.Modifiers),
                    Message: $"Instant effect '{displayId}' cannot configure ongoing Modifiers; use InstantChanges instead."));
            }

            if ((res.GrantedTags?.Count ?? 0) > 0 && grantedTags.Count == 0)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.InstantEffectDisallowedField,
                    entry.ResourcePath,
                    res,
                    TargetId: $"{entityPrefix}.GrantedTags",
                    FieldPath: nameof(GasEffectResource.GrantedTags),
                    Message: $"Instant effect '{displayId}' cannot configure ongoing GrantedTags."));
            }

            if (res.ImmunityQuery is not null && immunityQuery is null)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.InstantEffectDisallowedField,
                    entry.ResourcePath,
                    res,
                    TargetId: $"{entityPrefix}.ImmunityQuery",
                    FieldPath: nameof(GasEffectResource.ImmunityQuery),
                    Message: $"Instant effect '{displayId}' cannot configure ongoing ImmunityQuery."));
            }
        }
        else if ((res.InstantChanges?.Count ?? 0) > 0 && instantChanges.Count == 0)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasDefinitionValidationCodes.NonInstantEffectHasInstantChanges,
                entry.ResourcePath,
                res,
                TargetId: $"{entityPrefix}.InstantChanges",
                FieldPath: nameof(GasEffectResource.InstantChanges),
                Message: $"{res.DurationType} effect '{displayId}' cannot declare InstantChanges; use Modifiers or Periodic changes instead."));
        }

        int? durationSteps = res.DurationType == EffectDurationType.Duration
            ? res.DurationSteps
            : (res.DurationSteps != 0 ? res.DurationSteps : null);
        int? maxStacks = res.HasMaxStacks ? res.MaxStacks : null;
        string specId = hasValidId ? resolvedId : $"__invalid_effect_{entry.RelativePath}";

        var spec = new EffectDefinition(
            effectId: specId,
            durationType: res.DurationType,
            durationSteps: durationSteps,
            effectTags: effectTags,
            applicationQuery: applicationQuery,
            instantChanges: instantChanges,
            modifiers: modifiers,
            grantedTags: grantedTags,
            immunityQuery: immunityQuery,
            periodic: periodic,
            removeEffectsQuery: removeEffectsQuery,
            maxStacks: maxStacks,
            refreshDuration: res.RefreshDuration);

        var context = new EffectValidationContext(
            entry,
            displayId,
            effectTagsIndexMap,
            instantChangesIndexMap,
            modifiersIndexMap,
            grantedTagsIndexMap,
            periodicChangesIndexMap,
            suppressEmptyInstantWarning: (res.InstantChanges?.Count ?? 0) > 0 || res.RemoveEffectsQuery is not null,
            suppressEmptyPeriodicChangesError: hadRawPeriodicChanges && periodic is not null && periodic.Changes.Count == 0);

        if (hasValidId && !isDuplicate)
        {
            effectEntriesById[resolvedId] = context;
            registryEffects.Add(spec);
        }
        else
        {
            extraEffects.Add((spec, context));
        }
    }

    private static void ProcessAbilityEntry(
        string rootDirectory,
        GasLoadedResource<GasAbilityResource> entry,
        Dictionary<string, AbilityValidationContext> abilityEntriesById,
        List<AbilityDefinition> registryAbilities,
        List<(AbilityDefinition Definition, AbilityValidationContext Context)> extraAbilities,
        List<GasResourceValidationDiagnostic> diagnostics)
    {
        if (!entry.IsLoaded || entry.Resource is null)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.ResourceLoadFailed,
                entry.ResourcePath,
                Resource: null,
                TargetId: entry.RelativePath,
                FieldPath: string.Empty,
                Message: entry.LoadError ?? $"Failed to load ability resource '{entry.ResourcePath}'."));
            return;
        }

        GasAbilityResource res = entry.Resource;
        string resolvedId = res.ResolveAbilityId(entry.ResourcePath);
        bool hasValidId = IsValidIdentifier(resolvedId);
        string displayId = hasValidId ? resolvedId : entry.RelativePath;
        string entityPrefix = $"Ability:{displayId}";

        if (!hasValidId)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.InvalidResourceId,
                entry.ResourcePath,
                res,
                TargetId: $"{entityPrefix}.AbilityId",
                FieldPath: nameof(GasAbilityResource.AbilityId),
                Message: $"Ability resource '{entry.ResourcePath}' has an empty, whitespace, or padded AbilityId ('{resolvedId}')."));
        }

        bool isDuplicate = false;
        if (hasValidId && abilityEntriesById.TryGetValue(resolvedId, out AbilityValidationContext? existing))
        {
            isDuplicate = true;
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.DuplicateAbilityId,
                entry.ResourcePath,
                res,
                TargetId: $"{entityPrefix}.AbilityId",
                FieldPath: nameof(GasAbilityResource.AbilityId),
                Message: $"Duplicate AbilityId '{resolvedId}' (case-insensitive) conflicts with '{existing.Entry.ResourcePath}'."));
        }

        GameplayTagQuery? activationQuery = ValidateTagQuery(
            res.ActivationQuery,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasAbilityResource.ActivationQuery),
            diagnostics);

        var costs = new List<AbilityCost>();
        var costsIndexMap = new List<int>();
        global::Godot.Collections.Array<GasAbilityCostResource>? rawCosts = res.Costs;
        if (rawCosts is not null)
        {
            for (int i = 0; i < rawCosts.Count; i++)
            {
                GasAbilityCostResource? cost = rawCosts[i];
                if (cost is null)
                {
                    diagnostics.Add(new GasResourceValidationDiagnostic(
                        GasValidationSeverity.Error,
                        GasResourceValidationCodes.NullReference,
                        entry.ResourcePath,
                        res,
                        TargetId: $"{entityPrefix}.Costs[{i}]",
                        FieldPath: $"Costs[{i}]",
                        Message: $"Ability '{displayId}' has a null cost entry at 'Costs[{i}]'."));
                    continue;
                }

                costs.Add(cost.ToSpec());
                costsIndexMap.Add(i);
            }
        }

        string? cooldownEffectId = null;
        if (res.CooldownEffect is not null)
        {
            cooldownEffectId = ValidateReferencedEffect(
                rootDirectory,
                res.CooldownEffect,
                entry.ResourcePath,
                res,
                entityPrefix,
                nameof(GasAbilityResource.CooldownEffect),
                diagnostics);
        }

        List<string> selfEffectIds = ValidateEffectReferenceArray(
            rootDirectory,
            res.SelfEffects,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasAbilityResource.SelfEffects),
            diagnostics,
            out List<int> selfEffectsIndexMap);

        List<string> targetEffectIds = ValidateEffectReferenceArray(
            rootDirectory,
            res.TargetEffects,
            entry.ResourcePath,
            res,
            entityPrefix,
            nameof(GasAbilityResource.TargetEffects),
            diagnostics,
            out List<int> targetEffectsIndexMap);

        string specId = hasValidId ? resolvedId : $"__invalid_ability_{entry.RelativePath}";
        var spec = new AbilityDefinition(
            abilityId: specId,
            activationQuery: activationQuery,
            costs: costs,
            cooldownEffectId: cooldownEffectId,
            selfEffects: selfEffectIds,
            targetEffects: targetEffectIds,
            customExecution: null);

        var context = new AbilityValidationContext(
            entry,
            displayId,
            costsIndexMap,
            selfEffectsIndexMap,
            targetEffectsIndexMap);

        if (hasValidId && !isDuplicate)
        {
            abilityEntriesById[resolvedId] = context;
            registryAbilities.Add(spec);
        }
        else
        {
            extraAbilities.Add((spec, context));
        }
    }

    private static string? ValidateReferencedEffect(
        string rootDirectory,
        GasEffectResource referencedEffect,
        string ownerResourcePath,
        Resource ownerResource,
        string entityPrefix,
        string fieldPath,
        List<GasResourceValidationDiagnostic> diagnostics)
    {
        string effectPath = referencedEffect.ResourcePath ?? string.Empty;
        if (!GasConfigDirectoryLayout.IsPathWithinRoot(rootDirectory, effectPath))
        {
            string displayPath = string.IsNullOrEmpty(effectPath) ? "<inline/unsaved resource>" : effectPath;
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.ExternalEffectReference,
                ownerResourcePath,
                ownerResource,
                TargetId: $"{entityPrefix}.{fieldPath}",
                FieldPath: fieldPath,
                Message: $"'{entityPrefix}.{fieldPath}' references GasEffectResource '{displayPath}' outside GAS Config Directory '{rootDirectory}'."));
            return null;
        }

        string resolvedEffectId = referencedEffect.ResolveEffectId();
        if (!IsValidIdentifier(resolvedEffectId))
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.InvalidResourceId,
                ownerResourcePath,
                ownerResource,
                TargetId: $"{entityPrefix}.{fieldPath}",
                FieldPath: fieldPath,
                Message: $"'{entityPrefix}.{fieldPath}' references GasEffectResource '{effectPath}' with an invalid EffectId ('{resolvedEffectId}')."));
            return null;
        }

        return resolvedEffectId;
    }

    private static List<string> ValidateEffectReferenceArray(
        string rootDirectory,
        global::Godot.Collections.Array<GasEffectResource>? entries,
        string ownerResourcePath,
        Resource ownerResource,
        string entityPrefix,
        string fieldName,
        List<GasResourceValidationDiagnostic> diagnostics,
        out List<int> indexMap)
    {
        var result = new List<string>();
        indexMap = new List<int>();
        if (entries is null || entries.Count == 0)
        {
            return result;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            string itemField = $"{fieldName}[{i}]";
            GasEffectResource? referenced = entries[i];
            if (referenced is null)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.NullReference,
                    ownerResourcePath,
                    ownerResource,
                    TargetId: $"{entityPrefix}.{itemField}",
                    FieldPath: itemField,
                    Message: $"'{entityPrefix}.{itemField}' cannot be null."));
                continue;
            }

            string? resolvedEffectId = ValidateReferencedEffect(
                rootDirectory,
                referenced,
                ownerResourcePath,
                ownerResource,
                entityPrefix,
                itemField,
                diagnostics);
            if (resolvedEffectId is not null)
            {
                result.Add(resolvedEffectId);
                indexMap.Add(i);
            }
        }

        return result;
    }

    private static List<GameplayTag> ValidateTagArray(
        global::Godot.Collections.Array<string>? rawTags,
        string resourcePath,
        Resource resource,
        string entityPrefix,
        string fieldName,
        List<GasResourceValidationDiagnostic> diagnostics,
        out List<int> indexMap)
    {
        var result = new List<GameplayTag>();
        indexMap = new List<int>();
        if (rawTags is null || rawTags.Count == 0)
        {
            return result;
        }

        for (int i = 0; i < rawTags.Count; i++)
        {
            string? raw = rawTags[i];
            if (GameplayTag.TryParse(raw, out GameplayTag parsed))
            {
                result.Add(parsed);
                indexMap.Add(i);
            }
            else
            {
                string itemField = $"{fieldName}[{i}]";
                string display = raw is null ? "<null>" : $"'{raw}'";
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GameplayTagValidationCodes.InvalidSyntax,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}",
                    FieldPath: itemField,
                    Message: $"Invalid GameplayTag {display} at '{entityPrefix}.{itemField}'."));
            }
        }

        return result;
    }

    private static GameplayTagQuery? ValidateTagQuery(
        GasTagQueryResource? root,
        string resourcePath,
        Resource resource,
        string entityPrefix,
        string fieldPath,
        List<GasResourceValidationDiagnostic> diagnostics)
    {
        if (root is null)
        {
            return null;
        }

        var activePath = new HashSet<GasTagQueryResource>(ReferenceEqualityComparer.Instance);
        return ValidateTagQueryNode(root, activePath, resourcePath, resource, entityPrefix, fieldPath, diagnostics);
    }

    private static GameplayTagQuery? ValidateTagQueryNode(
        GasTagQueryResource node,
        HashSet<GasTagQueryResource> activePath,
        string resourcePath,
        Resource resource,
        string entityPrefix,
        string fieldPath,
        List<GasResourceValidationDiagnostic> diagnostics)
    {
        if (!activePath.Add(node))
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.CyclicTagQuery,
                resourcePath,
                resource,
                TargetId: $"{entityPrefix}.{fieldPath}",
                FieldPath: fieldPath,
                Message: $"Circular GasTagQueryResource reference detected at '{entityPrefix}.{fieldPath}'."));
            return null;
        }

        try
        {
            if (!Enum.IsDefined(node.Kind))
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.InvalidTagQueryKind,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{fieldPath}.Kind",
                    FieldPath: $"{fieldPath}.Kind",
                    Message: $"Invalid GameplayTagQueryKind value '{(int)node.Kind}' at '{entityPrefix}.{fieldPath}'."));
                return null;
            }

            switch (node.Kind)
            {
                case GameplayTagQueryKind.AllTags:
                case GameplayTagQueryKind.AnyTags:
                case GameplayTagQueryKind.NoTags:
                {
                    if (!Enum.IsDefined(node.MatchMode))
                    {
                        diagnostics.Add(new GasResourceValidationDiagnostic(
                            GasValidationSeverity.Error,
                            GasResourceValidationCodes.InvalidTagQueryMatchMode,
                            resourcePath,
                            resource,
                            TargetId: $"{entityPrefix}.{fieldPath}.MatchMode",
                            FieldPath: $"{fieldPath}.MatchMode",
                            Message: $"Invalid GameplayTagMatchMode value '{(int)node.MatchMode}' at '{entityPrefix}.{fieldPath}'."));
                        return null;
                    }

                    global::Godot.Collections.Array<string>? rawTags = node.Tags;
                    int rawCount = rawTags?.Count ?? 0;
                    var validTags = new List<GameplayTag>(rawCount);
                    for (int i = 0; i < rawCount; i++)
                    {
                        string? raw = rawTags![i];
                        if (GameplayTag.TryParse(raw, out GameplayTag parsed))
                        {
                            validTags.Add(parsed);
                        }
                        else
                        {
                            string tagField = $"{fieldPath}.Tags[{i}]";
                            string display = raw is null ? "<null>" : $"'{raw}'";
                            diagnostics.Add(new GasResourceValidationDiagnostic(
                                GasValidationSeverity.Error,
                                GameplayTagValidationCodes.InvalidSyntax,
                                resourcePath,
                                resource,
                                TargetId: $"{entityPrefix}.{tagField}",
                                FieldPath: tagField,
                                Message: $"Invalid GameplayTag {display} at '{entityPrefix}.{tagField}'."));
                        }
                    }

                    // Avoid cascading EmptyQueryNode warning when raw tags existed but all failed syntax parsing.
                    if (rawCount > 0 && validTags.Count == 0)
                    {
                        return null;
                    }

                    return node.Kind switch
                    {
                        GameplayTagQueryKind.AllTags => GameplayTagQuery.AllTags(validTags, node.MatchMode),
                        GameplayTagQueryKind.AnyTags => GameplayTagQuery.AnyTags(validTags, node.MatchMode),
                        GameplayTagQueryKind.NoTags => GameplayTagQuery.NoTags(validTags, node.MatchMode),
                        _ => null,
                    };
                }

                case GameplayTagQueryKind.And:
                case GameplayTagQueryKind.Or:
                {
                    global::Godot.Collections.Array<GasTagQueryResource>? children = node.Children;
                    int rawCount = children?.Count ?? 0;
                    var validChildren = new List<GameplayTagQuery>(rawCount);
                    for (int i = 0; i < rawCount; i++)
                    {
                        string childField = $"{fieldPath}.Children[{i}]";
                        GasTagQueryResource? child = children![i];
                        if (child is null)
                        {
                            diagnostics.Add(new GasResourceValidationDiagnostic(
                                GasValidationSeverity.Error,
                                GasResourceValidationCodes.NullReference,
                                resourcePath,
                                resource,
                                TargetId: $"{entityPrefix}.{childField}",
                                FieldPath: childField,
                                Message: $"Null child GasTagQueryResource at '{entityPrefix}.{childField}'."));
                            continue;
                        }

                        GameplayTagQuery? converted = ValidateTagQueryNode(
                            child,
                            activePath,
                            resourcePath,
                            resource,
                            entityPrefix,
                            childField,
                            diagnostics);
                        if (converted is not null)
                        {
                            validChildren.Add(converted);
                        }
                    }

                    if (rawCount > 0 && validChildren.Count == 0)
                    {
                        return null;
                    }

                    return node.Kind == GameplayTagQueryKind.And
                        ? GameplayTagQuery.And(validChildren)
                        : GameplayTagQuery.Or(validChildren);
                }

                case GameplayTagQueryKind.Not:
                {
                    global::Godot.Collections.Array<GasTagQueryResource>? children = node.Children;
                    int rawCount = children?.Count ?? 0;
                    if (rawCount != 1)
                    {
                        diagnostics.Add(new GasResourceValidationDiagnostic(
                            GasValidationSeverity.Error,
                            GasResourceValidationCodes.InvalidTagQueryNotArity,
                            resourcePath,
                            resource,
                            TargetId: $"{entityPrefix}.{fieldPath}.Children",
                            FieldPath: $"{fieldPath}.Children",
                            Message: $"GasTagQueryResource with Kind=Not at '{entityPrefix}.{fieldPath}' requires exactly 1 child query (found {rawCount})."));

                        // Still inspect any children present so cycles/errors inside them are reported.
                        for (int i = 0; i < rawCount; i++)
                        {
                            GasTagQueryResource? child = children![i];
                            string childField = $"{fieldPath}.Children[{i}]";
                            if (child is null)
                            {
                                diagnostics.Add(new GasResourceValidationDiagnostic(
                                    GasValidationSeverity.Error,
                                    GasResourceValidationCodes.NullReference,
                                    resourcePath,
                                    resource,
                                    TargetId: $"{entityPrefix}.{childField}",
                                    FieldPath: childField,
                                    Message: $"Null child GasTagQueryResource at '{entityPrefix}.{childField}'."));
                            }
                            else
                            {
                                ValidateTagQueryNode(child, activePath, resourcePath, resource, entityPrefix, childField, diagnostics);
                            }
                        }

                        return null;
                    }

                    GasTagQueryResource? operand = children![0];
                    string operandField = $"{fieldPath}.Children[0]";
                    if (operand is null)
                    {
                        diagnostics.Add(new GasResourceValidationDiagnostic(
                            GasValidationSeverity.Error,
                            GasResourceValidationCodes.NullReference,
                            resourcePath,
                            resource,
                            TargetId: $"{entityPrefix}.{operandField}",
                            FieldPath: operandField,
                            Message: $"Null operand GasTagQueryResource at '{entityPrefix}.{operandField}'."));
                        return null;
                    }

                    GameplayTagQuery? convertedOperand = ValidateTagQueryNode(
                        operand,
                        activePath,
                        resourcePath,
                        resource,
                        entityPrefix,
                        operandField,
                        diagnostics);
                    return convertedOperand is not null ? GameplayTagQuery.Not(convertedOperand) : null;
                }

                default:
                    return null;
            }
        }
        finally
        {
            activePath.Remove(node);
        }
    }

    private static List<EffectBaseValueChange> ValidateBaseValueChanges(
        global::Godot.Collections.Array<GasBaseValueChangeResource>? entries,
        string resourcePath,
        Resource resource,
        string entityPrefix,
        string fieldPrefix,
        AttributeSetDefinition? effectiveAttributes,
        List<GasResourceValidationDiagnostic> diagnostics,
        out List<int> indexMap)
    {
        var result = new List<EffectBaseValueChange>();
        indexMap = new List<int>();
        if (entries is null || entries.Count == 0)
        {
            return result;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            string itemField = $"{fieldPrefix}[{i}]";
            GasBaseValueChangeResource? item = entries[i];
            if (item is null)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.NullReference,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}",
                    FieldPath: itemField,
                    Message: $"'{entityPrefix}.{itemField}' cannot be null."));
                continue;
            }

            bool attrOk = IsValidIdentifier(item.AttributeId);
            if (!attrOk)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.InvalidAttributeId,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}.AttributeId",
                    FieldPath: $"{itemField}.AttributeId",
                    Message: $"'{entityPrefix}.{itemField}' has an empty, whitespace, or padded AttributeId."));
            }

            bool opOk = Enum.IsDefined(item.Operation);
            if (!opOk)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.InvalidEnumValue,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}.Operation",
                    FieldPath: $"{itemField}.Operation",
                    Message: $"'{entityPrefix}.{itemField}' has undefined AttributeModifierOp value '{(int)item.Operation}'."));
            }

            EffectMagnitude? magnitude = ValidateMagnitude(
                item.Magnitude,
                resourcePath,
                resource,
                entityPrefix,
                $"{itemField}.Magnitude",
                diagnostics);

            if (attrOk && opOk && magnitude.HasValue)
            {
                result.Add(new EffectBaseValueChange(item.AttributeId, magnitude.Value, item.Operation));
                indexMap.Add(i);
            }
            else if (attrOk && effectiveAttributes is not null && !effectiveAttributes.Contains(item.AttributeId))
            {
                // Still report unknown AttributeId even when Magnitude/Operation had Layer-1 errors.
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.UnknownAttribute,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}.AttributeId",
                    FieldPath: $"{itemField}.AttributeId",
                    Message: $"'{entityPrefix}.{itemField}' references unknown AttributeId '{item.AttributeId}'."));
            }
        }

        return result;
    }

    private static List<EffectModifierSpec> ValidateModifiers(
        global::Godot.Collections.Array<GasEffectModifierResource>? entries,
        string resourcePath,
        Resource resource,
        string entityPrefix,
        string fieldPrefix,
        AttributeSetDefinition? effectiveAttributes,
        List<GasResourceValidationDiagnostic> diagnostics,
        out List<int> indexMap)
    {
        var result = new List<EffectModifierSpec>();
        indexMap = new List<int>();
        if (entries is null || entries.Count == 0)
        {
            return result;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            string itemField = $"{fieldPrefix}[{i}]";
            GasEffectModifierResource? item = entries[i];
            if (item is null)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.NullReference,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}",
                    FieldPath: itemField,
                    Message: $"'{entityPrefix}.{itemField}' cannot be null."));
                continue;
            }

            bool attrOk = IsValidIdentifier(item.AttributeId);
            if (!attrOk)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.InvalidAttributeId,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}.AttributeId",
                    FieldPath: $"{itemField}.AttributeId",
                    Message: $"'{entityPrefix}.{itemField}' has an empty, whitespace, or padded AttributeId."));
            }

            bool opOk = Enum.IsDefined(item.Operation);
            if (!opOk)
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.InvalidEnumValue,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}.Operation",
                    FieldPath: $"{itemField}.Operation",
                    Message: $"'{entityPrefix}.{itemField}' has undefined AttributeModifierOp value '{(int)item.Operation}'."));
            }

            EffectMagnitude? magnitude = ValidateMagnitude(
                item.Magnitude,
                resourcePath,
                resource,
                entityPrefix,
                $"{itemField}.Magnitude",
                diagnostics);

            if (attrOk && opOk && magnitude.HasValue)
            {
                result.Add(new EffectModifierSpec(item.AttributeId, item.Operation, magnitude.Value, item.Priority));
                indexMap.Add(i);
            }
            else if (attrOk && effectiveAttributes is not null && !effectiveAttributes.Contains(item.AttributeId))
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasDefinitionValidationCodes.UnknownAttribute,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{itemField}.AttributeId",
                    FieldPath: $"{itemField}.AttributeId",
                    Message: $"'{entityPrefix}.{itemField}' references unknown AttributeId '{item.AttributeId}'."));
            }
        }

        return result;
    }

    private static EffectMagnitude? ValidateMagnitude(
        GasMagnitudeResource? magnitude,
        string resourcePath,
        Resource resource,
        string entityPrefix,
        string fieldPrefix,
        List<GasResourceValidationDiagnostic> diagnostics)
    {
        if (magnitude is null)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.NullReference,
                resourcePath,
                resource,
                TargetId: $"{entityPrefix}.{fieldPrefix}",
                FieldPath: fieldPrefix,
                Message: $"'{entityPrefix}.{fieldPrefix}' cannot be null."));
            return null;
        }

        if (!Enum.IsDefined(magnitude.Mode))
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.InvalidEnumValue,
                resourcePath,
                resource,
                TargetId: $"{entityPrefix}.{fieldPrefix}.Mode",
                FieldPath: $"{fieldPrefix}.Mode",
                Message: $"'{entityPrefix}.{fieldPrefix}' has undefined GasMagnitudeMode value '{(int)magnitude.Mode}'."));
            return null;
        }

        if (magnitude.Mode == GasMagnitudeMode.Constant)
        {
            if (!double.IsFinite(magnitude.ConstantValue))
            {
                diagnostics.Add(new GasResourceValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GasResourceValidationCodes.NonFiniteNumber,
                    resourcePath,
                    resource,
                    TargetId: $"{entityPrefix}.{fieldPrefix}.ConstantValue",
                    FieldPath: $"{fieldPrefix}.ConstantValue",
                    Message: $"'{entityPrefix}.{fieldPrefix}.ConstantValue' must be a finite number (got {magnitude.ConstantValue})."));
                return null;
            }

            return EffectMagnitude.Constant(magnitude.ConstantValue);
        }

        bool keyOk = IsValidIdentifier(magnitude.ParameterKey);
        if (!keyOk)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.EmptyParameterKey,
                resourcePath,
                resource,
                TargetId: $"{entityPrefix}.{fieldPrefix}.ParameterKey",
                FieldPath: $"{fieldPrefix}.ParameterKey",
                Message: $"'{entityPrefix}.{fieldPrefix}.ParameterKey' cannot be empty, whitespace, or padded."));
        }

        bool defaultOk = !magnitude.HasDefaultValue || double.IsFinite(magnitude.DefaultValue);
        if (!defaultOk)
        {
            diagnostics.Add(new GasResourceValidationDiagnostic(
                GasValidationSeverity.Error,
                GasResourceValidationCodes.NonFiniteNumber,
                resourcePath,
                resource,
                TargetId: $"{entityPrefix}.{fieldPrefix}.DefaultValue",
                FieldPath: $"{fieldPrefix}.DefaultValue",
                Message: $"'{entityPrefix}.{fieldPrefix}.DefaultValue' must be a finite number when enabled (got {magnitude.DefaultValue})."));
        }

        if (!keyOk || !defaultOk)
        {
            return null;
        }

        return EffectMagnitude.FromParameter(
            magnitude.ParameterKey,
            magnitude.HasDefaultValue ? magnitude.DefaultValue : null);
    }

    private static void ReverseMapDefinitionDiagnostics(
        IReadOnlyList<GasValidationDiagnostic> layer2Diagnostics,
        GasConfigDirectorySnapshot snapshot,
        Dictionary<string, EffectValidationContext> effectEntriesById,
        Dictionary<string, AbilityValidationContext> abilityEntriesById,
        bool isTagCatalogMissing,
        bool includeUnverifiedInfo,
        List<GasResourceValidationDiagnostic> output)
    {
        for (int i = 0; i < layer2Diagnostics.Count; i++)
        {
            GasValidationDiagnostic diag = layer2Diagnostics[i];

            if (string.Equals(diag.Code, GasDefinitionValidationCodes.AttributeSchemaUnverified, StringComparison.Ordinal))
            {
                // attribute_set.tres is required in a GAS Config Directory; missing/broken already emitted an Error.
                continue;
            }

            if (string.Equals(diag.Code, GameplayTagValidationCodes.CatalogUnverified, StringComparison.Ordinal))
            {
                if (includeUnverifiedInfo && isTagCatalogMissing)
                {
                    output.Add(new GasResourceValidationDiagnostic(
                        diag.Severity,
                        diag.Code,
                        snapshot.TagCatalog.ResourcePath,
                        Resource: null,
                        TargetId: diag.TargetId,
                        FieldPath: string.Empty,
                        Message: diag.Message));
                }

                continue;
            }

            if (diag.TargetId.StartsWith("Effect:", StringComparison.Ordinal) &&
                TryMatchEffectContext(diag.TargetId, effectEntriesById, out EffectValidationContext? effectCtx, out string effectField))
            {
                if (effectCtx!.SuppressEmptyInstantWarning &&
                    string.Equals(diag.Code, GasDefinitionValidationCodes.EmptyInstantEffect, StringComparison.Ordinal))
                {
                    continue;
                }

                if (effectCtx.SuppressEmptyPeriodicChangesError &&
                    string.Equals(diag.Code, GasDefinitionValidationCodes.EmptyPeriodicChanges, StringComparison.Ordinal))
                {
                    continue;
                }

                string remappedField = RemapEffectFieldPath(effectField, effectCtx);
                string remappedTarget = string.IsNullOrEmpty(remappedField)
                    ? $"Effect:{effectCtx.DisplayId}"
                    : $"Effect:{effectCtx.DisplayId}.{remappedField}";

                output.Add(new GasResourceValidationDiagnostic(
                    diag.Severity,
                    diag.Code,
                    effectCtx.Entry.ResourcePath,
                    effectCtx.Entry.Resource,
                    remappedTarget,
                    remappedField,
                    diag.Message));
                continue;
            }

            if (diag.TargetId.StartsWith("Ability:", StringComparison.Ordinal) &&
                TryMatchAbilityContext(diag.TargetId, abilityEntriesById, out AbilityValidationContext? abilityCtx, out string abilityField))
            {
                string remappedField = RemapAbilityFieldPath(abilityField, abilityCtx!);
                string remappedTarget = string.IsNullOrEmpty(abilityField)
                    ? $"Ability:{abilityCtx!.DisplayId}"
                    : $"Ability:{abilityCtx!.DisplayId}.{RemapAbilityTargetSuffix(abilityField, abilityCtx)}";

                output.Add(new GasResourceValidationDiagnostic(
                    diag.Severity,
                    diag.Code,
                    abilityCtx.Entry.ResourcePath,
                    abilityCtx.Entry.Resource,
                    remappedTarget,
                    remappedField,
                    diag.Message));
                continue;
            }

            // Fallback: preserve any unexpected Layer-2 diagnostic at root directory level.
            output.Add(new GasResourceValidationDiagnostic(
                diag.Severity,
                diag.Code,
                snapshot.RootDirectory,
                Resource: null,
                diag.TargetId,
                FieldPath: string.Empty,
                diag.Message));
        }
    }

    private static bool TryMatchEffectContext(
        string targetId,
        Dictionary<string, EffectValidationContext> effectEntriesById,
        out EffectValidationContext? matchedContext,
        out string fieldSuffix)
    {
        const string prefix = "Effect:";
        string rest = targetId[prefix.Length..];
        matchedContext = null;
        fieldSuffix = string.Empty;
        int bestKeyLength = -1;

        foreach (KeyValuePair<string, EffectValidationContext> kvp in effectEntriesById)
        {
            string id = kvp.Key;
            if (id.Length <= bestKeyLength || rest.Length < id.Length)
            {
                continue;
            }

            if (!rest.StartsWith(id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (rest.Length == id.Length)
            {
                bestKeyLength = id.Length;
                matchedContext = kvp.Value;
                fieldSuffix = string.Empty;
            }
            else if (rest[id.Length] == '.')
            {
                bestKeyLength = id.Length;
                matchedContext = kvp.Value;
                fieldSuffix = rest[(id.Length + 1)..];
            }
        }

        return matchedContext is not null;
    }

    private static bool TryMatchAbilityContext(
        string targetId,
        Dictionary<string, AbilityValidationContext> abilityEntriesById,
        out AbilityValidationContext? matchedContext,
        out string fieldSuffix)
    {
        const string prefix = "Ability:";
        string rest = targetId[prefix.Length..];
        matchedContext = null;
        fieldSuffix = string.Empty;
        int bestKeyLength = -1;

        foreach (KeyValuePair<string, AbilityValidationContext> kvp in abilityEntriesById)
        {
            string id = kvp.Key;
            if (id.Length <= bestKeyLength || rest.Length < id.Length)
            {
                continue;
            }

            if (!rest.StartsWith(id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (rest.Length == id.Length)
            {
                bestKeyLength = id.Length;
                matchedContext = kvp.Value;
                fieldSuffix = string.Empty;
            }
            else if (rest[id.Length] == '.')
            {
                bestKeyLength = id.Length;
                matchedContext = kvp.Value;
                fieldSuffix = rest[(id.Length + 1)..];
            }
        }

        return matchedContext is not null;
    }

    private static string RemapEffectFieldPath(string rawField, EffectValidationContext ctx)
    {
        if (TryRemapIndexedPrefix(rawField, "EffectTags[", ctx.EffectTagsIndexMap, out string remapped))
        {
            return remapped;
        }

        if (TryRemapIndexedPrefix(rawField, "GrantedTags[", ctx.GrantedTagsIndexMap, out remapped))
        {
            return remapped;
        }

        if (TryRemapIndexedPrefix(rawField, "InstantChanges[", ctx.InstantChangesIndexMap, out remapped))
        {
            return remapped;
        }

        if (TryRemapIndexedPrefix(rawField, "Modifiers[", ctx.ModifiersIndexMap, out remapped))
        {
            return remapped;
        }

        if (TryRemapIndexedPrefix(rawField, "Periodic.Changes[", ctx.PeriodicChangesIndexMap, out remapped))
        {
            return remapped;
        }

        return rawField;
    }

    private static string RemapAbilityFieldPath(string rawField, AbilityValidationContext ctx)
    {
        if (string.Equals(rawField, "CooldownEffectId", StringComparison.Ordinal))
        {
            return nameof(GasAbilityResource.CooldownEffect);
        }

        return RemapAbilityTargetSuffix(rawField, ctx);
    }

    private static string RemapAbilityTargetSuffix(string rawField, AbilityValidationContext ctx)
    {
        if (TryRemapIndexedPrefix(rawField, "Costs[", ctx.CostsIndexMap, out string remapped))
        {
            return remapped;
        }

        if (TryRemapIndexedPrefix(rawField, "SelfEffects[", ctx.SelfEffectsIndexMap, out remapped))
        {
            return remapped;
        }

        if (TryRemapIndexedPrefix(rawField, "TargetEffects[", ctx.TargetEffectsIndexMap, out remapped))
        {
            return remapped;
        }

        return rawField;
    }

    private static bool TryRemapIndexedPrefix(
        string field,
        string prefixWithOpenBracket,
        List<int> indexMap,
        out string remapped)
    {
        if (!field.StartsWith(prefixWithOpenBracket, StringComparison.Ordinal))
        {
            remapped = field;
            return false;
        }

        int closeBracket = field.IndexOf(']', prefixWithOpenBracket.Length);
        if (closeBracket < 0)
        {
            remapped = field;
            return false;
        }

        string indexText = field[prefixWithOpenBracket.Length..closeBracket];
        if (!int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mappedIndex) ||
            mappedIndex < 0 ||
            mappedIndex >= indexMap.Count)
        {
            remapped = field;
            return false;
        }

        int originalIndex = indexMap[mappedIndex];
        remapped = $"{prefixWithOpenBracket}{originalIndex}{field[closeBracket..]}";
        return true;
    }

    private static bool TryExtractBracketIndex(string value, string prefixWithOpenBracket, out int index)
    {
        index = -1;
        if (!value.StartsWith(prefixWithOpenBracket, StringComparison.Ordinal))
        {
            return false;
        }

        int closeBracket = value.IndexOf(']', prefixWithOpenBracket.Length);
        if (closeBracket < 0)
        {
            return false;
        }

        string number = value[prefixWithOpenBracket.Length..closeBracket];
        return int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
    }

    private static bool IsValidIdentifier(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Length == value.Trim().Length;

    private sealed class EffectValidationContext
    {
        public EffectValidationContext(
            GasLoadedResource<GasEffectResource> entry,
            string displayId,
            List<int> effectTagsIndexMap,
            List<int> instantChangesIndexMap,
            List<int> modifiersIndexMap,
            List<int> grantedTagsIndexMap,
            List<int> periodicChangesIndexMap,
            bool suppressEmptyInstantWarning,
            bool suppressEmptyPeriodicChangesError)
        {
            Entry = entry;
            DisplayId = displayId;
            EffectTagsIndexMap = effectTagsIndexMap;
            InstantChangesIndexMap = instantChangesIndexMap;
            ModifiersIndexMap = modifiersIndexMap;
            GrantedTagsIndexMap = grantedTagsIndexMap;
            PeriodicChangesIndexMap = periodicChangesIndexMap;
            SuppressEmptyInstantWarning = suppressEmptyInstantWarning;
            SuppressEmptyPeriodicChangesError = suppressEmptyPeriodicChangesError;
        }

        public GasLoadedResource<GasEffectResource> Entry { get; }

        public string DisplayId { get; }

        public List<int> EffectTagsIndexMap { get; }

        public List<int> InstantChangesIndexMap { get; }

        public List<int> ModifiersIndexMap { get; }

        public List<int> GrantedTagsIndexMap { get; }

        public List<int> PeriodicChangesIndexMap { get; }

        public bool SuppressEmptyInstantWarning { get; }

        public bool SuppressEmptyPeriodicChangesError { get; }
    }

    private sealed class AbilityValidationContext
    {
        public AbilityValidationContext(
            GasLoadedResource<GasAbilityResource> entry,
            string displayId,
            List<int> costsIndexMap,
            List<int> selfEffectsIndexMap,
            List<int> targetEffectsIndexMap)
        {
            Entry = entry;
            DisplayId = displayId;
            CostsIndexMap = costsIndexMap;
            SelfEffectsIndexMap = selfEffectsIndexMap;
            TargetEffectsIndexMap = targetEffectsIndexMap;
        }

        public GasLoadedResource<GasAbilityResource> Entry { get; }

        public string DisplayId { get; }

        public List<int> CostsIndexMap { get; }

        public List<int> SelfEffectsIndexMap { get; }

        public List<int> TargetEffectsIndexMap { get; }
    }
}
