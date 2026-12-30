namespace Pal.Gameplay.Inventory;

/// <summary>
/// Stable diagnostic codes emitted by <see cref="InventoryCatalogValidator"/> and
/// <see cref="InMemoryItemCatalog.TryCreate(IEnumerable{ItemCatalogEntry}, out InMemoryItemCatalog?, out InventoryValidationReport)"/>.
/// </summary>
public static class InventoryCatalogValidationCodes
{
    public const string NullEntry = "INV_CATALOG_NULL_ENTRY";
    public const string InvalidItemId = "INV_CATALOG_INVALID_ITEM_ID";
    public const string DuplicateItemId = "INV_CATALOG_DUPLICATE_ITEM_ID";
    public const string InvalidMaxStack = "INV_CATALOG_INVALID_MAX_STACK";
    public const string UniqueIdentityInvalidMaxStack = "INV_CATALOG_UNIQUE_IDENTITY_MAX_STACK";
    public const string InvalidCategoryName = "INV_CATALOG_INVALID_CATEGORY_NAME";
    public const string DuplicateCategory = "INV_CATALOG_DUPLICATE_CATEGORY";
    public const string InvalidItemReference = "INV_CATALOG_INVALID_ITEM_REFERENCE";
    public const string UnknownItemReference = "INV_CATALOG_UNKNOWN_ITEM_REFERENCE";
    public const string CatalogUnverified = "INV_CATALOG_UNVERIFIED";
}