using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class InventoryCatalogValidatorTests
{
    [Fact]
    public void Validate_SinglePass_ReportsAllDuplicateIdsInvalidDefinitionsAndBrokenExternalReferencesTogether()
    {
        var descriptors = new ItemCatalogEntryDescriptor?[]
        {
            new(1001, maxStack: 99, requiresUniqueIdentity: false, categories: ["Consumable", "consumable"]),
            new(1001, maxStack: 50, requiresUniqueIdentity: false, categories: ["Consumable"]),
            new(1002, maxStack: 0, requiresUniqueIdentity: false, categories: ["Invalid "]),
            new(1002, maxStack: 10, requiresUniqueIdentity: false, categories: ["Material"]),
            new(-3, maxStack: 1, requiresUniqueIdentity: false, categories: ["Quest"]),
            null,
            new(2001, maxStack: 3, requiresUniqueIdentity: true, categories: ["Weapon"]),
        };

        var externalRawRefs = new[] { 1001, 9999, 0, -42, 1002, 8888, 2001 };

        var report = InventoryCatalogValidator.Validate(descriptors!, externalRawRefs, referenceSource: "LootTable.Boss");

        Assert.False(report.IsValid);
        Assert.False(report.IsUnverified);
        Assert.True(report.HasErrors);
        Assert.True(report.HasWarnings);
        Assert.Equal(InventoryValidationStatus.Invalid, report.Status);

        // Warning for duplicate category on valid item 1001.
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Warning &&
            d.Code == InventoryCatalogValidationCodes.DuplicateCategory &&
            d.TargetId == "ItemId(1001).Categories[1]");

        // Multiple duplicate IDs reported in the same scan.
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.DuplicateItemId &&
            d.TargetId == "ItemId(1001)");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.DuplicateItemId &&
            d.TargetId == "ItemId(1002)");

        // Multiple invalid definitions reported in the same scan.
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidMaxStack &&
            d.TargetId == "ItemId(1002)");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidCategoryName &&
            d.TargetId == "ItemId(1002).Categories[0]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidItemId &&
            d.TargetId == "entries[4]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.NullEntry &&
            d.TargetId == "entries[5]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.UniqueIdentityInvalidMaxStack &&
            d.TargetId == "ItemId(2001)");

        // Multiple broken external references (both non-positive and unknown positive IDs) reported in the same scan.
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.UnknownItemReference &&
            d.TargetId == "LootTable.Boss[1]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidItemReference &&
            d.TargetId == "LootTable.Boss[2]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidItemReference &&
            d.TargetId == "LootTable.Boss[3]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.UnknownItemReference &&
            d.TargetId == "LootTable.Boss[5]");

        // Known IDs (1001, 1002, 2001) should not generate spurious UnknownItemReference noise.
        Assert.DoesNotContain(report.Diagnostics, d => d.TargetId == "LootTable.Boss[0]");
        Assert.DoesNotContain(report.Diagnostics, d => d.TargetId == "LootTable.Boss[4]");
        Assert.DoesNotContain(report.Diagnostics, d => d.TargetId == "LootTable.Boss[6]");

        Assert.Equal(11, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Equal(0, report.InfoCount);

        // Single-argument and alternate reference-type overloads cover the same rules cleanly.
        var descriptorOnly = InventoryCatalogValidator.Validate(
        [
            new ItemCatalogEntryDescriptor(10, maxStack: 5, categories: ["Herb"]),
            new ItemCatalogEntryDescriptor(20, maxStack: 1, requiresUniqueIdentity: true),
        ]);
        Assert.True(descriptorOnly.IsValid);
        Assert.Empty(descriptorOnly.Diagnostics);

        var descriptorWithTypedRefs = InventoryCatalogValidator.Validate(
            [new ItemCatalogEntryDescriptor(10, maxStack: 5)],
            [new ItemId(10), ItemId.Invalid, new ItemId(99)],
            "TypedRefs");
        Assert.Equal(
            [
                (InventoryCatalogValidationCodes.InvalidItemReference, "TypedRefs[1]"),
                (InventoryCatalogValidationCodes.UnknownItemReference, "TypedRefs[2]"),
            ],
            descriptorWithTypedRefs.Diagnostics.Select(d => (d.Code, d.TargetId)).ToArray());

        var entriesOnly = InventoryCatalogValidator.Validate(
        [
            new ItemCatalogEntry(new ItemId(10), maxStack: 5),
            new ItemCatalogEntry(new ItemId(10), maxStack: 5),
        ]);
        Assert.Single(entriesOnly.Diagnostics);
        Assert.Equal(InventoryCatalogValidationCodes.DuplicateItemId, entriesOnly.Diagnostics[0].Code);

        var entriesWithRawRefs = InventoryCatalogValidator.Validate(
            [new ItemCatalogEntry(new ItemId(10), maxStack: 5)],
            [10, 0, 55],
            "RawRefs");
        Assert.Equal(
            [
                (InventoryCatalogValidationCodes.InvalidItemReference, "RawRefs[1]"),
                (InventoryCatalogValidationCodes.UnknownItemReference, "RawRefs[2]"),
            ],
            entriesWithRawRefs.Diagnostics.Select(d => (d.Code, d.TargetId)).ToArray());
    }

    [Fact]
    public void Validate_EntriesAndTypedExternalReferences_ReportsDuplicatesNullsAndMissingIds()
    {
        var entries = new ItemCatalogEntry?[]
        {
            new(new ItemId(10), maxStack: 10),
            new(new ItemId(10), maxStack: 20),
            null,
            new(new ItemId(20), maxStack: 1, requiresUniqueIdentity: true),
        };

        var externalRefs = new[] { new ItemId(10), ItemId.Invalid, new ItemId(99), new ItemId(20) };

        var report = InventoryCatalogValidator.Validate(entries!, externalRefs);

        Assert.False(report.IsValid);
        Assert.False(report.IsUnverified);
        Assert.Equal(InventoryValidationStatus.Invalid, report.Status);
        Assert.Equal(4, report.ErrorCount);
        Assert.Equal(
            [
                (InventoryCatalogValidationCodes.DuplicateItemId, "ItemId(10)"),
                (InventoryCatalogValidationCodes.NullEntry, "entries[2]"),
                (InventoryCatalogValidationCodes.InvalidItemReference, "ExternalReferences[1]"),
                (InventoryCatalogValidationCodes.UnknownItemReference, "ExternalReferences[2]"),
            ],
            report.Diagnostics.Select(d => (d.Code, d.TargetId)).ToArray());
    }

    [Fact]
    public void ValidateReferences_WithoutCatalog_ReturnsExplicitUnverifiedStatusInsteadOfPassingSilently()
    {
        var typedReport = InventoryCatalogValidator.ValidateReferences(
            [new ItemId(1001), new ItemId(2002)],
            catalog: null,
            referenceSource: "QuestRewards");

        Assert.False(typedReport.IsValid);
        Assert.True(typedReport.IsUnverified);
        Assert.False(typedReport.HasErrors);
        Assert.Equal(InventoryValidationStatus.Unverified, typedReport.Status);
        Assert.Equal(0, typedReport.ErrorCount);
        Assert.Equal(0, typedReport.WarningCount);
        Assert.Equal(1, typedReport.InfoCount);

        var info = Assert.Single(typedReport.Diagnostics);
        Assert.Equal(InventoryValidationSeverity.Info, info.Severity);
        Assert.Equal(InventoryCatalogValidationCodes.CatalogUnverified, info.Code);
        Assert.Equal("QuestRewards", info.TargetId);
        Assert.False(string.IsNullOrWhiteSpace(info.Message));

        // Raw references without catalog still flag invalid non-positive IDs while preserving IsUnverified.
        var rawReport = InventoryCatalogValidator.ValidateReferences(
            [1001, 0, -7],
            catalog: null);

        Assert.False(rawReport.IsValid);
        Assert.True(rawReport.IsUnverified);
        Assert.True(rawReport.HasErrors);
        Assert.Equal(InventoryValidationStatus.Invalid, rawReport.Status);
        Assert.Equal(2, rawReport.ErrorCount);
        Assert.Equal(1, rawReport.InfoCount);
        Assert.Contains(rawReport.Diagnostics, d =>
            d.Code == InventoryCatalogValidationCodes.InvalidItemReference &&
            d.TargetId == "ExternalReferences[1]");
        Assert.Contains(rawReport.Diagnostics, d =>
            d.Code == InventoryCatalogValidationCodes.InvalidItemReference &&
            d.TargetId == "ExternalReferences[2]");
        Assert.Contains(rawReport.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Info &&
            d.Code == InventoryCatalogValidationCodes.CatalogUnverified &&
            d.TargetId == "ExternalReferences");
    }

    [Fact]
    public void ValidateReferences_WithCatalog_VerifiesAllReferencesAndReportsValidWhenAllExist()
    {
        var catalog = new InMemoryItemCatalog(
        [
            new ItemCatalogEntry(new ItemId(1), maxStack: 99, categories: [new ItemCategory("Consumable")]),
            new ItemCatalogEntry(new ItemId(2), maxStack: 1, requiresUniqueIdentity: true, categories: [new ItemCategory("Weapon")]),
        ]);

        var validTyped = InventoryCatalogValidator.ValidateReferences([new ItemId(1), new ItemId(2)], catalog);
        var validRaw = catalog.ValidateReferences([2, 1], referenceSource: "ShopStock");

        Assert.True(validTyped.IsValid);
        Assert.False(validTyped.IsUnverified);
        Assert.Equal(InventoryValidationStatus.Valid, validTyped.Status);
        Assert.Empty(validTyped.Diagnostics);

        Assert.True(validRaw.IsValid);
        Assert.False(validRaw.IsUnverified);
        Assert.Empty(validRaw.Diagnostics);

        var broken = catalog.ValidateReferences([new ItemId(1), new ItemId(77), ItemId.Invalid, new ItemId(88)], "Recipe");
        Assert.False(broken.IsValid);
        Assert.False(broken.IsUnverified);
        Assert.Equal(3, broken.ErrorCount);
        Assert.Equal(
            [
                (InventoryCatalogValidationCodes.UnknownItemReference, "Recipe[1]"),
                (InventoryCatalogValidationCodes.InvalidItemReference, "Recipe[2]"),
                (InventoryCatalogValidationCodes.UnknownItemReference, "Recipe[3]"),
            ],
            broken.Diagnostics.Select(d => (d.Code, d.TargetId)).ToArray());
    }

    [Fact]
    public void Validate_InvalidNullOrBadReferenceSourceArguments_ThrowExpectedExceptions()
    {
        var catalog = InMemoryItemCatalog.Empty;

        Assert.Throws<ArgumentNullException>(() => InventoryCatalogValidator.Validate((IEnumerable<ItemCatalogEntryDescriptor>)null!));
        Assert.Throws<ArgumentNullException>(() => InventoryCatalogValidator.Validate((IEnumerable<ItemCatalogEntry>)null!));
        Assert.Throws<ArgumentNullException>(() => InventoryCatalogValidator.Validate(Array.Empty<ItemCatalogEntryDescriptor>(), (IEnumerable<int>)null!));
        Assert.Throws<ArgumentNullException>(() => InventoryCatalogValidator.Validate(Array.Empty<ItemCatalogEntryDescriptor>(), (IEnumerable<ItemId>)null!));
        Assert.Throws<ArgumentNullException>(() => InventoryCatalogValidator.Validate(Array.Empty<ItemCatalogEntry>(), (IEnumerable<int>)null!));
        Assert.Throws<ArgumentNullException>(() => InventoryCatalogValidator.Validate(Array.Empty<ItemCatalogEntry>(), (IEnumerable<ItemId>)null!));
        Assert.Throws<ArgumentNullException>(() => InventoryCatalogValidator.ValidateReferences((IEnumerable<ItemId>)null!, catalog));
        Assert.Throws<ArgumentNullException>(() => InventoryCatalogValidator.ValidateReferences((IEnumerable<int>)null!, catalog));
        Assert.Throws<ArgumentException>(() => InventoryCatalogValidator.ValidateReferences(Array.Empty<ItemId>(), catalog, referenceSource: " "));
        Assert.Throws<ArgumentException>(() => InventoryCatalogValidator.ValidateReferences(Array.Empty<int>(), catalog, referenceSource: " Bad"));
    }

    [Fact]
    public void RepeatedRunsWithIdenticalInput_ProduceBitForBitIdenticalCatalogQueriesAndDiagnostics()
    {
        var validDescriptors = new[]
        {
            new ItemCatalogEntryDescriptor(300, maxStack: 1, requiresUniqueIdentity: true, categories: ["Weapon", "Blade"]),
            new ItemCatalogEntryDescriptor(100, maxStack: 99, requiresUniqueIdentity: false, categories: ["Consumable", "Healing"]),
            new ItemCatalogEntryDescriptor(200, maxStack: 20, requiresUniqueIdentity: false, categories: ["consumable", "Buff"]),
        };

        var invalidDescriptors = new ItemCatalogEntryDescriptor?[]
        {
            new(10, maxStack: 5, categories: ["Herb", "herb"]),
            new(10, maxStack: 0, categories: [" "]),
            new(-1, maxStack: 2, requiresUniqueIdentity: true, categories: [null]),
            null,
        };

        var externalRefs = new[] { 10, 999, 0, 888 };

        string? baselineCatalogSnapshot = null;
        InventoryValidationDiagnostic[]? baselineDiagnostics = null;

        for (var run = 0; run < 5; run++)
        {
            var ok = InMemoryItemCatalog.TryCreate(validDescriptors, out var catalog, out var validReport);
            Assert.True(ok);
            Assert.NotNull(catalog);
            Assert.True(validReport.IsValid);

            var catalogSnapshot = string.Join(
                ";",
                catalog.Entries.Select(e => $"{e.ItemId.Value}:{e.MaxStack}:{e.RequiresUniqueIdentity}:{string.Join(",", e.Categories.Select(c => c.Value))}"))
                + "|"
                + string.Join(",", catalog.GetByCategory("CONSUMABLE").Select(e => e.ItemId.Value))
                + "|"
                + string.Join(",", catalog.Categories.Select(c => c.Value));

            var invalidReport = InventoryCatalogValidator.Validate(invalidDescriptors!, externalRefs, "DeterministicCheck");
            var diagnostics = invalidReport.Diagnostics.ToArray();

            if (run == 0)
            {
                baselineCatalogSnapshot = catalogSnapshot;
                baselineDiagnostics = diagnostics;
            }
            else
            {
                Assert.Equal(baselineCatalogSnapshot, catalogSnapshot);
                Assert.Equal(baselineDiagnostics, diagnostics);
            }
        }
    }
}