using System.Collections.ObjectModel;

namespace Pal.Gameplay.Inventory;

/// <summary>
/// Pure-memory immutable runtime state snapshot for a single <see cref="ItemContainer"/>.
/// Captures <see cref="ContainerId"/>, <see cref="CapacityMode"/>, <see cref="Capacity"/>, and
/// a defensively frozen list of occupied <see cref="Slots"/> without introducing serialization
/// codecs, item instance IDs, or cross-container coordination.
/// </summary>
public sealed class InventoryContainerSnapshot
{
    public InventoryContainerSnapshot(
        ContainerId containerId,
        InventoryCapacityMode capacityMode,
        int? capacity,
        IEnumerable<InventorySlotSnapshot>? slots = null)
    {
        ContainerId = containerId;
        CapacityMode = capacityMode;
        Capacity = capacity;
        Slots = FreezeSlots(slots);
    }

    internal InventoryContainerSnapshot(
        ContainerId containerId,
        InventoryCapacityMode capacityMode,
        int? capacity,
        IReadOnlyList<InventorySlotSnapshot> trustedSlots)
    {
        ContainerId = containerId;
        CapacityMode = capacityMode;
        Capacity = capacity;
        Slots = trustedSlots;
    }

    public ContainerId ContainerId { get; }

    public InventoryCapacityMode CapacityMode { get; }

    public int? Capacity { get; }

    public IReadOnlyList<InventorySlotSnapshot> Slots { get; }

    private static IReadOnlyList<InventorySlotSnapshot> FreezeSlots(IEnumerable<InventorySlotSnapshot>? slots)
    {
        if (slots is null)
        {
            return ReadOnlyCollection<InventorySlotSnapshot>.Empty;
        }

        if (slots is ICollection<InventorySlotSnapshot> collection)
        {
            if (collection.Count == 0)
            {
                return ReadOnlyCollection<InventorySlotSnapshot>.Empty;
            }

            var copy = new InventorySlotSnapshot[collection.Count];
            collection.CopyTo(copy, 0);
            return Array.AsReadOnly(copy);
        }

        var list = new List<InventorySlotSnapshot>();
        foreach (var slot in slots)
        {
            list.Add(slot);
        }

        return list.Count == 0
            ? ReadOnlyCollection<InventorySlotSnapshot>.Empty
            : Array.AsReadOnly(list.ToArray());
    }
}