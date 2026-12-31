using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>
/// Pure C# deterministic bidirectional bridge between TableData string item IDs
/// (<c>rpg.TbItem</c> / <c>rpg.TbEquipment</c>) and <see cref="Pal.Gameplay.Inventory.ItemId"/>
/// (positive integers) plus an immutable <see cref="InMemoryItemCatalog"/> projection.
/// Zero <c>ItemContainer</c> or Godot dependencies.
/// </summary>
public sealed class DemoItemCatalogBridge
{
    private readonly ReadOnlyDictionary<string, ItemId> _tableToInventoryId;
    private readonly ReadOnlyDictionary<ItemId, string> _inventoryToTableId;
    private readonly ReadOnlyDictionary<ItemId, ItemSpec> _itemsByInventoryId;
    private readonly ReadOnlyDictionary<ItemId, EquipmentSpec> _equipmentsByInventoryId;

    private DemoItemCatalogBridge(
        TableDatabase database,
        EquipmentCatalogSpec equipmentCatalog,
        InMemoryItemCatalog catalog,
        ReadOnlyDictionary<string, ItemId> tableToInventoryId,
        ReadOnlyDictionary<ItemId, string> inventoryToTableId,
        ReadOnlyDictionary<ItemId, ItemSpec> itemsByInventoryId,
        ReadOnlyDictionary<ItemId, EquipmentSpec> equipmentsByInventoryId)
    {
        Database = database;
        EquipmentCatalog = equipmentCatalog;
        Catalog = catalog;
        _tableToInventoryId = tableToInventoryId;
        _inventoryToTableId = inventoryToTableId;
        _itemsByInventoryId = itemsByInventoryId;
        _equipmentsByInventoryId = equipmentsByInventoryId;
    }

    public TableDatabase Database { get; }

    public EquipmentCatalogSpec EquipmentCatalog { get; }

    public IItemCatalog Catalog { get; }

    public int ItemCount => _tableToInventoryId.Count;

    public static DemoItemCatalogBridge FromDatabase(TableDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        EquipmentCatalogSpec equipmentCatalog = database.ToEquipmentCatalog();
        return FromDatabase(database, equipmentCatalog);
    }

    public static DemoItemCatalogBridge FromDatabase(TableDatabase database, EquipmentCatalogSpec equipmentCatalog)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(equipmentCatalog);

        ItemSpec[] orderedItems = database.Items.Values
            .OrderBy(static item => item.Id, StringComparer.Ordinal)
            .ToArray();

        var tableToInventory = new Dictionary<string, ItemId>(orderedItems.Length, StringComparer.Ordinal);
        var inventoryToTable = new Dictionary<ItemId, string>(orderedItems.Length);
        var itemsByInventoryId = new Dictionary<ItemId, ItemSpec>(orderedItems.Length);
        var equipmentsByInventoryId = new Dictionary<ItemId, EquipmentSpec>(equipmentCatalog.OrderedEquipments.Count);
        var catalogEntries = new List<ItemCatalogEntry>(orderedItems.Length);

        for (int i = 0; i < orderedItems.Length; i++)
        {
            ItemSpec itemSpec = orderedItems[i];
            var inventoryId = new ItemId(i + 1);
            var category = new ItemCategory(itemSpec.CategoryId);

            tableToInventory.Add(itemSpec.Id, inventoryId);
            inventoryToTable.Add(inventoryId, itemSpec.Id);
            itemsByInventoryId.Add(inventoryId, itemSpec);

            if (equipmentCatalog.TryGetEquipment(itemSpec.Id, out EquipmentSpec? equipSpec))
            {
                equipmentsByInventoryId.Add(inventoryId, equipSpec);
            }

            catalogEntries.Add(new ItemCatalogEntry(
                itemId: inventoryId,
                maxStack: itemSpec.MaxStack,
                requiresUniqueIdentity: itemSpec.MaxStack == 1,
                categories: [category]));
        }

        var catalog = new InMemoryItemCatalog(catalogEntries);
        return new DemoItemCatalogBridge(
            database,
            equipmentCatalog,
            catalog,
            new ReadOnlyDictionary<string, ItemId>(tableToInventory),
            new ReadOnlyDictionary<ItemId, string>(inventoryToTable),
            new ReadOnlyDictionary<ItemId, ItemSpec>(itemsByInventoryId),
            new ReadOnlyDictionary<ItemId, EquipmentSpec>(equipmentsByInventoryId));
    }

    public bool TryGetInventoryItemId(string? tableItemId, out ItemId inventoryItemId)
    {
        if (string.IsNullOrWhiteSpace(tableItemId))
        {
            inventoryItemId = ItemId.Invalid;
            return false;
        }

        return _tableToInventoryId.TryGetValue(tableItemId, out inventoryItemId);
    }

    public ItemId GetInventoryItemId(string tableItemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableItemId);
        if (!_tableToInventoryId.TryGetValue(tableItemId, out ItemId inventoryItemId))
        {
            throw new KeyNotFoundException($"Table item '{tableItemId}' is not registered in DemoItemCatalogBridge.");
        }

        return inventoryItemId;
    }

    public bool TryGetTableItemId(ItemId inventoryItemId, [NotNullWhen(true)] out string? tableItemId)
    {
        if (!inventoryItemId.IsValid)
        {
            tableItemId = null;
            return false;
        }

        return _inventoryToTableId.TryGetValue(inventoryItemId, out tableItemId);
    }

    public string GetTableItemId(ItemId inventoryItemId)
    {
        if (!TryGetTableItemId(inventoryItemId, out string? tableItemId))
        {
            throw new KeyNotFoundException($"Inventory item id '{inventoryItemId}' is not registered in DemoItemCatalogBridge.");
        }

        return tableItemId;
    }

    public bool TryGetItemSpec(ItemId inventoryItemId, [NotNullWhen(true)] out ItemSpec? spec)
    {
        if (!inventoryItemId.IsValid)
        {
            spec = null;
            return false;
        }

        return _itemsByInventoryId.TryGetValue(inventoryItemId, out spec);
    }

    public bool TryGetItemSpec(string? tableItemId, [NotNullWhen(true)] out ItemSpec? spec)
    {
        if (!TryGetInventoryItemId(tableItemId, out ItemId inventoryItemId))
        {
            spec = null;
            return false;
        }

        return _itemsByInventoryId.TryGetValue(inventoryItemId, out spec);
    }

    public bool TryGetEquipmentSpec(ItemId inventoryItemId, [NotNullWhen(true)] out EquipmentSpec? spec)
    {
        if (!inventoryItemId.IsValid)
        {
            spec = null;
            return false;
        }

        return _equipmentsByInventoryId.TryGetValue(inventoryItemId, out spec);
    }

    public bool TryGetEquipmentSpec(string? tableItemId, [NotNullWhen(true)] out EquipmentSpec? spec)
    {
        if (!TryGetInventoryItemId(tableItemId, out ItemId inventoryItemId))
        {
            spec = null;
            return false;
        }

        return _equipmentsByInventoryId.TryGetValue(inventoryItemId, out spec);
    }

    /// <summary>
    /// Creates a concrete <see cref="IInventoryItem"/> instance for the specified TableData item ID.
    /// Non-stackable items (<c>MaxStack == 1</c>) always allocate a fresh object reference to preserve
    /// reference-equality uniqueness across inventory and equipment slots.
    /// </summary>
    public IInventoryItem CreateItemInstance(string tableItemId)
    {
        ItemId inventoryItemId = GetInventoryItemId(tableItemId);
        return CreateItemInstance(inventoryItemId);
    }

    /// <summary>
    /// Creates a concrete <see cref="IInventoryItem"/> instance for the specified Inventory <see cref="ItemId"/>.
    /// </summary>
    public IInventoryItem CreateItemInstance(ItemId inventoryItemId)
    {
        if (!_itemsByInventoryId.TryGetValue(inventoryItemId, out ItemSpec? spec))
        {
            throw new KeyNotFoundException($"Inventory item id '{inventoryItemId}' is not registered in DemoItemCatalogBridge.");
        }

        return new SimpleInventoryItem(inventoryItemId, spec.MaxStack);
    }
}
