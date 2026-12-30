using System.Collections.ObjectModel;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Rpg.Battle.Setup;

/// <summary>
/// Pure-memory immutable battle item stock entry. Supports direct table-free construction as well as
/// freezing from <see cref="Pal.Gameplay.Inventory"/> stacks and <see cref="TableDatabase"/> /
/// <see cref="ItemSpec"/> lookup maps without retaining any reference to a live <see cref="ItemContainer"/>.
/// </summary>
public sealed record BattleItemStockEntry(
    string ItemId,
    int Quantity,
    bool IsBattleUsable,
    string? UseEffectId = null)
{
    public static IReadOnlyList<BattleItemStockEntry> FreezeFromContainer(
        ItemContainer container,
        IReadOnlyDictionary<ItemId, string> itemIdMap,
        TableDatabase tableDatabase)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(itemIdMap);
        ArgumentNullException.ThrowIfNull(tableDatabase);

        return FreezeFromContainer(container, itemIdMap, tableDatabase.Items);
    }

    public static IReadOnlyList<BattleItemStockEntry> FreezeFromContainer(
        ItemContainer container,
        Func<ItemId, string?> itemIdResolver,
        TableDatabase tableDatabase)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(itemIdResolver);
        ArgumentNullException.ThrowIfNull(tableDatabase);

        return FreezeFromContainer(container, itemIdResolver, tableDatabase.Items);
    }

    public static IReadOnlyList<BattleItemStockEntry> FreezeFromContainer(
        ItemContainer container,
        IReadOnlyDictionary<ItemId, string> itemIdMap,
        IReadOnlyDictionary<string, ItemSpec> itemSpecs)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(itemIdMap);
        ArgumentNullException.ThrowIfNull(itemSpecs);

        return FreezeFromContainer(
            container,
            id => itemIdMap.TryGetValue(id, out string? tableItemId) ? tableItemId : null,
            itemSpecs);
    }

    public static IReadOnlyList<BattleItemStockEntry> FreezeFromContainer(
        ItemContainer container,
        Func<ItemId, string?> itemIdResolver,
        IReadOnlyDictionary<string, ItemSpec> itemSpecs)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(itemIdResolver);
        ArgumentNullException.ThrowIfNull(itemSpecs);

        IReadOnlyList<InventorySlotEntry> occupied = container.GetOccupiedSlots();
        if (occupied.Count == 0)
        {
            return ReadOnlyCollection<BattleItemStockEntry>.Empty;
        }

        var stacks = new InventoryItemStack[occupied.Count];
        for (int i = 0; i < occupied.Count; i++)
        {
            stacks[i] = occupied[i].Stack;
        }

        return FreezeFromInventoryStacks(stacks, itemIdResolver, itemSpecs);
    }

    public static IReadOnlyList<BattleItemStockEntry> FreezeFromInventoryStacks(
        IReadOnlyList<InventoryItemStack> stacks,
        IReadOnlyDictionary<ItemId, string> itemIdMap,
        TableDatabase tableDatabase)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        ArgumentNullException.ThrowIfNull(itemIdMap);
        ArgumentNullException.ThrowIfNull(tableDatabase);

        return FreezeFromInventoryStacks(stacks, itemIdMap, tableDatabase.Items);
    }

    public static IReadOnlyList<BattleItemStockEntry> FreezeFromInventoryStacks(
        IReadOnlyList<InventoryItemStack> stacks,
        Func<ItemId, string?> itemIdResolver,
        TableDatabase tableDatabase)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        ArgumentNullException.ThrowIfNull(itemIdResolver);
        ArgumentNullException.ThrowIfNull(tableDatabase);

        return FreezeFromInventoryStacks(stacks, itemIdResolver, tableDatabase.Items);
    }

    public static IReadOnlyList<BattleItemStockEntry> FreezeFromInventoryStacks(
        IReadOnlyList<InventoryItemStack> stacks,
        IReadOnlyDictionary<ItemId, string> itemIdMap,
        IReadOnlyDictionary<string, ItemSpec> itemSpecs)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        ArgumentNullException.ThrowIfNull(itemIdMap);
        ArgumentNullException.ThrowIfNull(itemSpecs);

        return FreezeFromInventoryStacks(
            stacks,
            id => itemIdMap.TryGetValue(id, out string? tableItemId) ? tableItemId : null,
            itemSpecs);
    }

    public static IReadOnlyList<BattleItemStockEntry> FreezeFromInventoryStacks(
        IReadOnlyList<InventoryItemStack> stacks,
        Func<ItemId, string?> itemIdResolver,
        IReadOnlyDictionary<string, ItemSpec> itemSpecs)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        ArgumentNullException.ThrowIfNull(itemIdResolver);
        ArgumentNullException.ThrowIfNull(itemSpecs);

        return FreezeFromInventoryStacks(
            stacks,
            id =>
            {
                string? tableItemId = itemIdResolver(id);
                if (string.IsNullOrWhiteSpace(tableItemId))
                {
                    return null;
                }

                return itemSpecs.TryGetValue(tableItemId, out ItemSpec? spec) ? spec : null;
            });
    }

    public static IReadOnlyList<BattleItemStockEntry> FreezeFromInventoryStacks(
        IReadOnlyList<InventoryItemStack> stacks,
        Func<ItemId, ItemSpec?> itemSpecResolver)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        ArgumentNullException.ThrowIfNull(itemSpecResolver);

        if (stacks.Count == 0)
        {
            return ReadOnlyCollection<BattleItemStockEntry>.Empty;
        }

        var orderedIds = new List<string>();
        var quantitiesById = new Dictionary<string, (int Quantity, ItemSpec Spec)>(StringComparer.Ordinal);

        for (int i = 0; i < stacks.Count; i++)
        {
            InventoryItemStack stack = stacks[i];
            if (!stack.IsValid)
            {
                throw new ArgumentException($"InventoryItemStack at index {i} is invalid.", nameof(stacks));
            }

            ItemSpec? spec = itemSpecResolver(stack.ItemId);
            if (spec is null)
            {
                throw new KeyNotFoundException(
                    $"Inventory item {stack.ItemId} at stack index {i} could not be resolved to an ItemSpec.");
            }

            if ((spec.Flags & ItemFlags.BattleUsable) == 0)
            {
                continue;
            }

            if (quantitiesById.TryGetValue(spec.Id, out (int Quantity, ItemSpec Spec) existing))
            {
                int summed = checked(existing.Quantity + stack.Count);
                quantitiesById[spec.Id] = (summed, existing.Spec);
            }
            else
            {
                orderedIds.Add(spec.Id);
                quantitiesById.Add(spec.Id, (stack.Count, spec));
            }
        }

        if (orderedIds.Count == 0)
        {
            return ReadOnlyCollection<BattleItemStockEntry>.Empty;
        }

        var entries = new BattleItemStockEntry[orderedIds.Count];
        for (int i = 0; i < orderedIds.Count; i++)
        {
            (int quantity, ItemSpec spec) = quantitiesById[orderedIds[i]];
            entries[i] = new BattleItemStockEntry(
                spec.Id,
                quantity,
                IsBattleUsable: true,
                UseEffectId: spec.UseEffectId);
        }

        return Array.AsReadOnly(entries);
    }
}