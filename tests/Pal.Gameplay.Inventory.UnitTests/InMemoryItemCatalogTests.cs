using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class InMemoryItemCatalogTests
{
    [Fact]
    public void TryCreate_ValidEntries_BuildsImmutableCatalogWithDeterministicOrderingAndCategoryFiltering()
    {
        var sword = new ItemCatalogEntry(
            new ItemId(200),
            maxStack: 1,
            requiresUniqueIdentity: true,
            categories: [new ItemCategory("Equipment"), new ItemCategory("Weapon")]);
        var potion = new ItemCatalogEntry(
            new ItemId(10),
            maxStack: 99,
            requiresUniqueIdentity: false,
            categories: [new ItemCategory("Consumable"), new ItemCategory("Healing")]);
        var elixir = new ItemCatalogEntry(
            new ItemId(50),
            maxStack: 20,
            requiresUniqueIdentity: false,
            categories: [new ItemCategory("consumable"), new ItemCategory("Rare")]);
        var key = new ItemCatalogEntry(new ItemId(5));

        var ok = InMemoryItemCatalog.TryCreate([sword, potion, elixir, key], out var catalog, out var report);

        Assert.True(ok);
        Assert.NotNull(catalog);
        Assert.True(report.IsValid);
        Assert.Equal(InventoryValidationStatus.Valid, report.Status);
        Assert.Empty(report.Diagnostics);

        IItemCatalog readOnly = catalog;
        Assert.Equal(4, readOnly.Count);

        // Deterministic ordering by ascending ItemId regardless of input order.
        Assert.Equal(
            [new ItemId(5), new ItemId(10), new ItemId(50), new ItemId(200)],
            readOnly.Entries.Select(e => e.ItemId).ToArray());

        // Exact ItemId lookups.
        Assert.True(readOnly.Contains(new ItemId(10)));
        Assert.False(readOnly.Contains(new ItemId(999)));
        Assert.False(readOnly.Contains(ItemId.Invalid));

        Assert.True(readOnly.TryGetEntry(new ItemId(200), out var foundSword));
        Assert.Same(sword, foundSword);
        Assert.Same(potion, readOnly.GetEntry(new ItemId(10)));
        Assert.False(readOnly.TryGetEntry(new ItemId(999), out var missing));
        Assert.Null(missing);
        Assert.False(readOnly.TryGetEntry(ItemId.Invalid, out _));
        Assert.Throws<KeyNotFoundException>(() => readOnly.GetEntry(new ItemId(999)));

        // Case-insensitive flat multi-category filtering preserves each entry's display text.
        var consumablesByCategory = readOnly.GetByCategory(new ItemCategory("CONSUMABLE"));
        var consumablesByName = readOnly.GetByCategory("consumable");
        Assert.Equal([new ItemId(10), new ItemId(50)], consumablesByCategory.Select(e => e.ItemId).ToArray());
        Assert.Equal([new ItemId(10), new ItemId(50)], consumablesByName.Select(e => e.ItemId).ToArray());
        Assert.Equal("Consumable", consumablesByCategory[0].Categories[0].Value);
        Assert.Equal("consumable", consumablesByCategory[1].Categories[0].Value);

        var weapons = readOnly.GetByCategory("weapon");
        Assert.Single(weapons);
        Assert.Equal(new ItemId(200), weapons[0].ItemId);

        // Unknown or invalid categories safely return empty lists.
        Assert.Empty(readOnly.GetByCategory(new ItemCategory("NonExistent")));
        Assert.Empty(readOnly.GetByCategory(ItemCategory.Invalid));
        Assert.Empty(readOnly.GetByCategory((string?)null));
        Assert.Empty(readOnly.GetByCategory(" "));
        Assert.Empty(readOnly.GetByCategory(" Consumable "));

        // Deterministic deduplicated catalog categories ordered case-insensitively.
        Assert.Equal(
            ["Consumable", "Equipment", "Healing", "Rare", "Weapon"],
            readOnly.Categories.Select(c => c.Value).ToArray());
    }

    [Fact]
    public void MultipleCatalogInstances_AreCompletelyIsolatedWithZeroSharedStaticState()
    {
        var okA = InMemoryItemCatalog.TryCreate(
            [
                new ItemCatalogEntry(new ItemId(1), maxStack: 10, categories: [new ItemCategory("Quest")]),
                new ItemCatalogEntry(new ItemId(2), maxStack: 5, categories: [new ItemCategory("Herb")]),
            ],
            out var catalogA,
            out _);

        var okB = InMemoryItemCatalog.TryCreate(
            [
                new ItemCatalogEntry(new ItemId(1), maxStack: 99, categories: [new ItemCategory("Currency")]),
                new ItemCatalogEntry(new ItemId(3), maxStack: 1, requiresUniqueIdentity: true, categories: [new ItemCategory("Armor")]),
            ],
            out var catalogB,
            out _);

        Assert.True(okA);
        Assert.True(okB);
        Assert.NotNull(catalogA);
        Assert.NotNull(catalogB);

        Assert.Equal(10, catalogA.GetEntry(new ItemId(1)).MaxStack);
        Assert.Equal(99, catalogB.GetEntry(new ItemId(1)).MaxStack);
        Assert.True(catalogA.Contains(new ItemId(2)));
        Assert.False(catalogB.Contains(new ItemId(2)));
        Assert.False(catalogA.Contains(new ItemId(3)));
        Assert.True(catalogB.Contains(new ItemId(3)));
        Assert.Single(catalogA.GetByCategory("quest"));
        Assert.Empty(catalogB.GetByCategory("quest"));
        Assert.Empty(catalogA.GetByCategory("armor"));
        Assert.Single(catalogB.GetByCategory("armor"));
        Assert.Equal(0, InMemoryItemCatalog.Empty.Count);
        Assert.Empty(InMemoryItemCatalog.Empty.Entries);
        Assert.Empty(InMemoryItemCatalog.Empty.Categories);

        Assert.True(InMemoryItemCatalog.TryCreate(Array.Empty<ItemCatalogEntry>(), out var emptyFromEntries, out var emptyReport));
        Assert.NotNull(emptyFromEntries);
        Assert.True(emptyReport.IsValid);
        Assert.Equal(0, emptyFromEntries.Count);
        Assert.Empty(emptyFromEntries.Entries);
        Assert.Empty(emptyFromEntries.Categories);
    }

    [Fact]
    public void TryCreate_WithValidDescriptors_BuildsMatchingCatalogAndPreservesFirstDisplayCategory()
    {
        var descriptors = new[]
        {
            new ItemCatalogEntryDescriptor(30, maxStack: 5, requiresUniqueIdentity: false, categories: ["Accessory", "Ring"]),
            new ItemCatalogEntryDescriptor(10, maxStack: 1, requiresUniqueIdentity: true, categories: ["Weapon"]),
        };

        var ok = InMemoryItemCatalog.TryCreate(descriptors, out var catalog, out var report);

        Assert.True(ok);
        Assert.NotNull(catalog);
        Assert.True(report.IsValid);
        Assert.Empty(report.Diagnostics);
        Assert.Equal([new ItemId(10), new ItemId(30)], catalog.Entries.Select(e => e.ItemId).ToArray());
        Assert.True(catalog.GetEntry(new ItemId(10)).RequiresUniqueIdentity);
        Assert.Single(catalog.GetByCategory("RING"));
    }

    [Fact]
    public void TryCreate_WithEntries_RejectsNullAndDuplicateItemIdsWithoutSilentOverwrite()
    {
        var first = new ItemCatalogEntry(new ItemId(100), maxStack: 10, categories: [new ItemCategory("Herb")]);
        var duplicate = new ItemCatalogEntry(new ItemId(100), maxStack: 99, categories: [new ItemCategory("Weapon")]);
        var second = new ItemCatalogEntry(new ItemId(200), maxStack: 5);
        var secondDuplicate = new ItemCatalogEntry(new ItemId(200), maxStack: 1);

        var ok = InMemoryItemCatalog.TryCreate(
            [first, null!, duplicate, second, secondDuplicate],
            out var catalog,
            out var report);

        Assert.False(ok);
        Assert.Null(catalog);
        Assert.False(report.IsValid);
        Assert.False(report.IsUnverified);
        Assert.True(report.HasErrors);
        Assert.Equal(InventoryValidationStatus.Invalid, report.Status);
        Assert.Equal(3, report.ErrorCount);
        Assert.Equal(
            [
                (InventoryCatalogValidationCodes.NullEntry, "entries[1]"),
                (InventoryCatalogValidationCodes.DuplicateItemId, "ItemId(100)"),
                (InventoryCatalogValidationCodes.DuplicateItemId, "ItemId(200)"),
            ],
            report.Diagnostics.Select(d => (d.Code, d.TargetId)).ToArray());

        Assert.Throws<ArgumentException>(() => new InMemoryItemCatalog([first, duplicate]));
        Assert.Throws<ArgumentNullException>(() => InMemoryItemCatalog.TryCreate((IEnumerable<ItemCatalogEntry>)null!, out _, out _));
        Assert.Throws<ArgumentNullException>(() => new InMemoryItemCatalog(null!));
    }

    [Fact]
    public void TryCreate_WithInvalidDescriptors_ReportsAllErrorsInSinglePassAndProducesNoCatalog()
    {
        var descriptors = new ItemCatalogEntryDescriptor?[]
        {
            null,
            new(0, maxStack: 0, requiresUniqueIdentity: false, categories: [" ", "Valid"]),
            new(-5, maxStack: 2, requiresUniqueIdentity: true, categories: [null, " Bad"]),
            new(100, maxStack: 10, requiresUniqueIdentity: false, categories: ["Consumable"]),
            new(100, maxStack: -1, requiresUniqueIdentity: false, categories: ["Trailing "]),
            new(200, maxStack: 5, requiresUniqueIdentity: true, categories: ["Weapon"]),
        };

        var ok = InMemoryItemCatalog.TryCreate(descriptors!, out var catalog, out var report);

        Assert.False(ok);
        Assert.Null(catalog);
        Assert.False(report.IsValid);
        Assert.True(report.HasErrors);
        Assert.Equal(InventoryValidationStatus.Invalid, report.Status);

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.NullEntry &&
            d.TargetId == "entries[0]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidItemId &&
            d.TargetId == "entries[1]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidMaxStack &&
            d.TargetId == "entries[1]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidCategoryName &&
            d.TargetId == "entries[1].Categories[0]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidItemId &&
            d.TargetId == "entries[2]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.UniqueIdentityInvalidMaxStack &&
            d.TargetId == "entries[2]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidCategoryName &&
            d.TargetId == "entries[2].Categories[0]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidCategoryName &&
            d.TargetId == "entries[2].Categories[1]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.DuplicateItemId &&
            d.TargetId == "ItemId(100)");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidMaxStack &&
            d.TargetId == "ItemId(100)");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.InvalidCategoryName &&
            d.TargetId == "ItemId(100).Categories[0]");
        Assert.Contains(report.Diagnostics, d =>
            d.Severity == InventoryValidationSeverity.Error &&
            d.Code == InventoryCatalogValidationCodes.UniqueIdentityInvalidMaxStack &&
            d.TargetId == "ItemId(200)");
        Assert.Equal(12, report.ErrorCount);

        Assert.Throws<ArgumentException>(() => InMemoryItemCatalog.Create(descriptors!));
        Assert.Throws<ArgumentNullException>(() => InMemoryItemCatalog.TryCreate((IEnumerable<ItemCatalogEntryDescriptor>)null!, out _, out _));
        Assert.Throws<ArgumentNullException>(() => InMemoryItemCatalog.Create(null!));
    }

    [Fact]
    public void TryCreate_WithDuplicateCaseInsensitiveCategoriesInDescriptor_SucceedsWithWarningAndPreservesFirstDisplayText()
    {
        var descriptors = new[]
        {
            new ItemCatalogEntryDescriptor(
                1001,
                maxStack: 50,
                requiresUniqueIdentity: false,
                categories: ["Consumable", "consumable", "Healing", "HEALING"]),
        };

        var ok = InMemoryItemCatalog.TryCreate(descriptors, out var catalog, out var report);

        Assert.True(ok);
        Assert.NotNull(catalog);
        Assert.True(report.IsValid);
        Assert.False(report.HasErrors);
        Assert.True(report.HasWarnings);
        Assert.Equal(2, report.WarningCount);
        Assert.Equal(InventoryValidationStatus.Valid, report.Status);
        Assert.All(report.Diagnostics, d =>
        {
            Assert.Equal(InventoryValidationSeverity.Warning, d.Severity);
            Assert.Equal(InventoryCatalogValidationCodes.DuplicateCategory, d.Code);
        });

        var entry = catalog.GetEntry(new ItemId(1001));
        Assert.Equal(["Consumable", "Healing"], entry.Categories.Select(c => c.Value).ToArray());
    }

    [Fact]
    public void DirectConstructorAndCreate_WithValidInputs_BuildEquivalentCatalogs()
    {
        var entries = new[]
        {
            new ItemCatalogEntry(new ItemId(20), maxStack: 5, categories: [new ItemCategory("KeyItem")]),
            new ItemCatalogEntry(new ItemId(10), maxStack: 99, categories: [new ItemCategory("Consumable")]),
        };

        var fromEntries = new InMemoryItemCatalog(entries);
        var fromDescriptors = InMemoryItemCatalog.Create(entries.Select(e => e.ToDescriptor()));

        Assert.Equal(2, fromEntries.Count);
        Assert.Equal(2, fromDescriptors.Count);
        Assert.Equal(
            fromEntries.Entries.Select(e => (e.ItemId, e.MaxStack, e.RequiresUniqueIdentity)),
            fromDescriptors.Entries.Select(e => (e.ItemId, e.MaxStack, e.RequiresUniqueIdentity)));
    }
}