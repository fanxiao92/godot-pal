using System.Collections.ObjectModel;

namespace Pal.Gameplay.Inventory;

/// <summary>
/// Offline headless static validator for item catalog definitions and external <see cref="ItemId"/>
/// references. Scans entire input sets in a single pass and reports all duplicate IDs, invalid
/// definitions, and dangling references deterministically without requiring Godot Editor.
/// </summary>
public static class InventoryCatalogValidator
{
    private const string DefaultReferenceSource = "ExternalReferences";

    public static InventoryValidationReport Validate(IEnumerable<ItemCatalogEntryDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        ScanDescriptors(descriptors, diagnostics, out _, out _);
        return new InventoryValidationReport(diagnostics, isUnverified: false);
    }

    public static InventoryValidationReport Validate(
        IEnumerable<ItemCatalogEntryDescriptor> descriptors,
        IEnumerable<int> externalRawReferences,
        string? referenceSource = null)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        ArgumentNullException.ThrowIfNull(externalRawReferences);
        var source = ResolveReferenceSource(referenceSource);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        ScanDescriptors(descriptors, diagnostics, out _, out var knownIds);
        ValidateRawReferencesAgainstKnownIds(externalRawReferences, knownIds, source, diagnostics);
        return new InventoryValidationReport(diagnostics, isUnverified: false);
    }

    public static InventoryValidationReport Validate(
        IEnumerable<ItemCatalogEntryDescriptor> descriptors,
        IEnumerable<ItemId> externalReferences,
        string? referenceSource = null)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        ArgumentNullException.ThrowIfNull(externalReferences);
        var source = ResolveReferenceSource(referenceSource);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        ScanDescriptors(descriptors, diagnostics, out _, out var knownIds);
        ValidateTypedReferencesAgainstKnownIds(externalReferences, knownIds, source, diagnostics);
        return new InventoryValidationReport(diagnostics, isUnverified: false);
    }

    public static InventoryValidationReport Validate(IEnumerable<ItemCatalogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        ScanEntries(entries, diagnostics, out _, out _);
        return new InventoryValidationReport(diagnostics, isUnverified: false);
    }

    public static InventoryValidationReport Validate(
        IEnumerable<ItemCatalogEntry> entries,
        IEnumerable<int> externalRawReferences,
        string? referenceSource = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(externalRawReferences);
        var source = ResolveReferenceSource(referenceSource);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        ScanEntries(entries, diagnostics, out _, out var knownIds);
        ValidateRawReferencesAgainstKnownIds(externalRawReferences, knownIds, source, diagnostics);
        return new InventoryValidationReport(diagnostics, isUnverified: false);
    }

    public static InventoryValidationReport Validate(
        IEnumerable<ItemCatalogEntry> entries,
        IEnumerable<ItemId> externalReferences,
        string? referenceSource = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(externalReferences);
        var source = ResolveReferenceSource(referenceSource);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        ScanEntries(entries, diagnostics, out _, out var knownIds);
        ValidateTypedReferencesAgainstKnownIds(externalReferences, knownIds, source, diagnostics);
        return new InventoryValidationReport(diagnostics, isUnverified: false);
    }

    public static InventoryValidationReport ValidateReferences(
        IEnumerable<ItemId> references,
        IItemCatalog? catalog = null,
        string? referenceSource = null)
    {
        ArgumentNullException.ThrowIfNull(references);
        var source = ResolveReferenceSource(referenceSource);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        var index = 0;
        foreach (var itemId in references)
        {
            var targetId = $"{source}[{index}]";
            if (!itemId.IsValid)
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.InvalidItemReference,
                    targetId,
                    $"Item reference at '{targetId}' is invalid ({itemId}); ItemId must be a positive integer."));
            }
            else if (catalog is not null && !catalog.Contains(itemId))
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.UnknownItemReference,
                    targetId,
                    $"Item reference {itemId} at '{targetId}' does not exist in the supplied item catalog."));
            }

            index++;
        }

        if (catalog is null)
        {
            diagnostics.Add(CreateUnverifiedDiagnostic(source));
            return new InventoryValidationReport(diagnostics, isUnverified: true);
        }

        return new InventoryValidationReport(diagnostics, isUnverified: false);
    }

    public static InventoryValidationReport ValidateReferences(
        IEnumerable<int> rawItemIds,
        IItemCatalog? catalog = null,
        string? referenceSource = null)
    {
        ArgumentNullException.ThrowIfNull(rawItemIds);
        var source = ResolveReferenceSource(referenceSource);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        var index = 0;
        foreach (var rawId in rawItemIds)
        {
            var targetId = $"{source}[{index}]";
            if (!ItemId.TryCreate(rawId, out var itemId))
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.InvalidItemReference,
                    targetId,
                    $"Item reference at '{targetId}' has invalid ItemId ({rawId}); ItemId must be a positive integer."));
            }
            else if (catalog is not null && !catalog.Contains(itemId))
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.UnknownItemReference,
                    targetId,
                    $"Item reference {itemId} at '{targetId}' does not exist in the supplied item catalog."));
            }

            index++;
        }

        if (catalog is null)
        {
            diagnostics.Add(CreateUnverifiedDiagnostic(source));
            return new InventoryValidationReport(diagnostics, isUnverified: true);
        }

        return new InventoryValidationReport(diagnostics, isUnverified: false);
    }

    internal static bool ValidateAndBuild(
        IEnumerable<ItemCatalogEntry> entries,
        out BuiltCatalog? built,
        out InventoryValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        ScanEntries(entries, diagnostics, out var acceptedEntries, out _);

        report = new InventoryValidationReport(diagnostics, isUnverified: false);
        if (report.HasErrors)
        {
            built = null;
            return false;
        }

        built = BuildCatalogStructures(acceptedEntries);
        return true;
    }

    internal static bool ValidateAndBuild(
        IEnumerable<ItemCatalogEntryDescriptor> descriptors,
        out BuiltCatalog? built,
        out InventoryValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        var diagnostics = new List<InventoryValidationDiagnostic>();
        ScanDescriptors(descriptors, diagnostics, out var acceptedEntries, out _);

        report = new InventoryValidationReport(diagnostics, isUnverified: false);
        if (report.HasErrors)
        {
            built = null;
            return false;
        }

        built = BuildCatalogStructures(acceptedEntries);
        return true;
    }

    private static void ScanEntries(
        IEnumerable<ItemCatalogEntry> entries,
        List<InventoryValidationDiagnostic> diagnostics,
        out List<ItemCatalogEntry> acceptedEntries,
        out Dictionary<int, int> firstIndexById)
    {
        acceptedEntries = new List<ItemCatalogEntry>();
        firstIndexById = new Dictionary<int, int>();

        var index = 0;
        foreach (var entry in entries)
        {
            if (entry is null)
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.NullEntry,
                    $"entries[{index}]",
                    $"Catalog entry at index {index} cannot be null."));
                index++;
                continue;
            }

            if (firstIndexById.TryGetValue(entry.ItemId.Value, out var firstIndex))
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.DuplicateItemId,
                    entry.ItemId.ToString(),
                    $"Duplicate ItemId {entry.ItemId.Value} at index {index} conflicts with earlier entry at index {firstIndex}."));
                index++;
                continue;
            }

            firstIndexById.Add(entry.ItemId.Value, index);
            acceptedEntries.Add(entry);
            index++;
        }
    }

    private static void ScanDescriptors(
        IEnumerable<ItemCatalogEntryDescriptor> descriptors,
        List<InventoryValidationDiagnostic> diagnostics,
        out List<ItemCatalogEntry> acceptedEntries,
        out Dictionary<int, int> firstIndexById)
    {
        acceptedEntries = new List<ItemCatalogEntry>();
        firstIndexById = new Dictionary<int, int>();

        var index = 0;
        foreach (var descriptor in descriptors)
        {
            if (descriptor is null)
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.NullEntry,
                    $"entries[{index}]",
                    $"Catalog entry at index {index} cannot be null."));
                index++;
                continue;
            }

            var entryHasError = false;
            var hasValidId = ItemId.TryCreate(descriptor.ItemId, out var itemId);
            var targetId = hasValidId ? itemId.ToString() : $"entries[{index}]";

            if (!hasValidId)
            {
                entryHasError = true;
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.InvalidItemId,
                    targetId,
                    $"Catalog entry at index {index} has invalid ItemId ({descriptor.ItemId}); ItemId must be a positive integer."));
            }

            var isDuplicate = false;
            if (hasValidId && firstIndexById.TryGetValue(descriptor.ItemId, out var firstIndex))
            {
                isDuplicate = true;
                entryHasError = true;
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.DuplicateItemId,
                    targetId,
                    $"Duplicate ItemId {descriptor.ItemId} at index {index} conflicts with earlier entry at index {firstIndex}."));
            }
            else if (hasValidId)
            {
                firstIndexById.Add(descriptor.ItemId, index);
            }

            if (descriptor.MaxStack < 1)
            {
                entryHasError = true;
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.InvalidMaxStack,
                    targetId,
                    $"Catalog entry '{targetId}' has invalid MaxStack ({descriptor.MaxStack}); MaxStack must be at least 1."));
            }
            else if (descriptor.RequiresUniqueIdentity && descriptor.MaxStack > 1)
            {
                entryHasError = true;
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.UniqueIdentityInvalidMaxStack,
                    targetId,
                    $"Catalog entry '{targetId}' requires unique identity and cannot have MaxStack ({descriptor.MaxStack}) greater than 1."));
            }

            var categorySet = new HashSet<ItemCategory>();
            var categoryList = new List<ItemCategory>();
            for (var catIndex = 0; catIndex < descriptor.Categories.Count; catIndex++)
            {
                var rawCategory = descriptor.Categories[catIndex];
                var catTargetId = $"{targetId}.Categories[{catIndex}]";

                if (!ItemCategory.TryParse(rawCategory, out var category))
                {
                    entryHasError = true;
                    diagnostics.Add(new InventoryValidationDiagnostic(
                        InventoryValidationSeverity.Error,
                        InventoryCatalogValidationCodes.InvalidCategoryName,
                        catTargetId,
                        $"Catalog entry '{targetId}' has invalid category {FormatRawValue(rawCategory)} at index {catIndex}; category cannot be null, empty, whitespace, or padded."));
                    continue;
                }

                if (!categorySet.Add(category))
                {
                    diagnostics.Add(new InventoryValidationDiagnostic(
                        InventoryValidationSeverity.Warning,
                        InventoryCatalogValidationCodes.DuplicateCategory,
                        catTargetId,
                        $"Catalog entry '{targetId}' declares duplicate category '{category.Value}' (case-insensitive); keeping first display text."));
                    continue;
                }

                categoryList.Add(category);
            }

            if (!entryHasError && !isDuplicate)
            {
                acceptedEntries.Add(new ItemCatalogEntry(
                    itemId,
                    descriptor.MaxStack,
                    descriptor.RequiresUniqueIdentity,
                    categoryList.Count == 0 ? [] : categoryList.ToArray(),
                    categorySet));
            }

            index++;
        }
    }

    private static void ValidateRawReferencesAgainstKnownIds(
        IEnumerable<int> rawItemIds,
        Dictionary<int, int> knownIds,
        string source,
        List<InventoryValidationDiagnostic> diagnostics)
    {
        var index = 0;
        foreach (var rawId in rawItemIds)
        {
            var targetId = $"{source}[{index}]";
            if (!ItemId.TryCreate(rawId, out var itemId))
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.InvalidItemReference,
                    targetId,
                    $"Item reference at '{targetId}' has invalid ItemId ({rawId}); ItemId must be a positive integer."));
            }
            else if (!knownIds.ContainsKey(itemId.Value))
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.UnknownItemReference,
                    targetId,
                    $"Item reference {itemId} at '{targetId}' does not exist in the validated catalog entries."));
            }

            index++;
        }
    }

    private static void ValidateTypedReferencesAgainstKnownIds(
        IEnumerable<ItemId> references,
        Dictionary<int, int> knownIds,
        string source,
        List<InventoryValidationDiagnostic> diagnostics)
    {
        var index = 0;
        foreach (var itemId in references)
        {
            var targetId = $"{source}[{index}]";
            if (!itemId.IsValid)
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.InvalidItemReference,
                    targetId,
                    $"Item reference at '{targetId}' is invalid ({itemId}); ItemId must be a positive integer."));
            }
            else if (!knownIds.ContainsKey(itemId.Value))
            {
                diagnostics.Add(new InventoryValidationDiagnostic(
                    InventoryValidationSeverity.Error,
                    InventoryCatalogValidationCodes.UnknownItemReference,
                    targetId,
                    $"Item reference {itemId} at '{targetId}' does not exist in the validated catalog entries."));
            }

            index++;
        }
    }

    private static InventoryValidationDiagnostic CreateUnverifiedDiagnostic(string source)
        => new(
            InventoryValidationSeverity.Info,
            InventoryCatalogValidationCodes.CatalogUnverified,
            source,
            $"No IItemCatalog was supplied for '{source}'; item references were checked for positive ID validity only and were not verified against a catalog.");

    private static string ResolveReferenceSource(string? referenceSource)
    {
        if (referenceSource is null)
        {
            return DefaultReferenceSource;
        }

        if (!InventoryValueGuards.IsValidIdentifier(referenceSource))
        {
            throw new ArgumentException(
                "Reference source cannot be empty, whitespace, or have leading/trailing whitespace.",
                nameof(referenceSource));
        }

        return referenceSource;
    }

    private static BuiltCatalog BuildCatalogStructures(List<ItemCatalogEntry> acceptedEntries)
    {
        if (acceptedEntries.Count == 0)
        {
            return BuiltCatalog.Empty;
        }

        acceptedEntries.Sort(static (left, right) => left.ItemId.CompareTo(right.ItemId));
        var sortedEntries = acceptedEntries.ToArray();

        var entriesById = new Dictionary<ItemId, ItemCatalogEntry>(sortedEntries.Length);
        var categoryBuckets = new Dictionary<ItemCategory, List<ItemCatalogEntry>>();

        for (var i = 0; i < sortedEntries.Length; i++)
        {
            var entry = sortedEntries[i];
            entriesById.Add(entry.ItemId, entry);

            for (var c = 0; c < entry.Categories.Count; c++)
            {
                var category = entry.Categories[c];
                if (!categoryBuckets.TryGetValue(category, out var bucket))
                {
                    bucket = new List<ItemCatalogEntry>();
                    categoryBuckets.Add(category, bucket);
                }

                bucket.Add(entry);
            }
        }

        var categories = categoryBuckets.Count == 0 ? [] : new ItemCategory[categoryBuckets.Count];
        var entriesByCategory = new Dictionary<ItemCategory, IReadOnlyList<ItemCatalogEntry>>(categoryBuckets.Count);
        var catWriteIndex = 0;
        foreach (var pair in categoryBuckets)
        {
            categories[catWriteIndex++] = pair.Key;
            entriesByCategory.Add(pair.Key, Array.AsReadOnly(pair.Value.ToArray()));
        }

        Array.Sort(categories);

        return new BuiltCatalog(sortedEntries, categories, entriesById, entriesByCategory);
    }

    private static string FormatRawValue(string? value)
        => value is null ? "<null>" : $"'{value}'";

    internal sealed class BuiltCatalog
    {
        public static BuiltCatalog Empty { get; } = new(
            [],
            [],
            new Dictionary<ItemId, ItemCatalogEntry>(),
            new Dictionary<ItemCategory, IReadOnlyList<ItemCatalogEntry>>());

        public BuiltCatalog(
            ItemCatalogEntry[] entries,
            ItemCategory[] categories,
            Dictionary<ItemId, ItemCatalogEntry> entriesById,
            Dictionary<ItemCategory, IReadOnlyList<ItemCatalogEntry>> entriesByCategory)
        {
            Entries = entries;
            Categories = categories;
            EntriesById = entriesById;
            EntriesByCategory = entriesByCategory;
        }

        public ItemCatalogEntry[] Entries { get; }

        public ItemCategory[] Categories { get; }

        public Dictionary<ItemId, ItemCatalogEntry> EntriesById { get; }

        public Dictionary<ItemCategory, IReadOnlyList<ItemCatalogEntry>> EntriesByCategory { get; }
    }
}