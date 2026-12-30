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

    private InventoryContainerSnapshot(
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

    /// <summary>
    /// Frozen list of occupied slot snapshots ordered by ascending <see cref="InventorySlotSnapshot.SlotIndex"/>
    /// (preserving relative order for any duplicate indices so validation in
    /// <see cref="ItemContainer.TryRestoreState"/> can detect and reject them).
    /// </summary>
    public IReadOnlyList<InventorySlotSnapshot> Slots { get; }

    internal static InventoryContainerSnapshot CreateTrusted(
        ContainerId containerId,
        InventoryCapacityMode capacityMode,
        int? capacity,
        IReadOnlyList<InventorySlotSnapshot> trustedSlots)
        => new(containerId, capacityMode, capacity, trustedSlots);

    private static IReadOnlyList<InventorySlotSnapshot> FreezeSlots(IEnumerable<InventorySlotSnapshot>? slots)
    {
        if (slots is null)
        {
            return ReadOnlyCollection<InventorySlotSnapshot>.Empty;
        }

        InventorySlotSnapshot[] copy;
        if (slots is ICollection<InventorySlotSnapshot> collection)
        {
            if (collection.Count == 0)
            {
                return ReadOnlyCollection<InventorySlotSnapshot>.Empty;
            }

            copy = new InventorySlotSnapshot[collection.Count];
            collection.CopyTo(copy, 0);
        }
        else
        {
            var list = new List<InventorySlotSnapshot>();
            foreach (var slot in slots)
            {
                list.Add(slot);
            }

            if (list.Count == 0)
            {
                return ReadOnlyCollection<InventorySlotSnapshot>.Empty;
            }

            copy = list.ToArray();
        }

        if (!IsNonDecreasingBySlotIndex(copy))
        {
            copy = [.. copy.OrderBy(static slot => slot.SlotIndex)];
        }

        return Array.AsReadOnly(copy);
    }

    private static bool IsNonDecreasingBySlotIndex(InventorySlotSnapshot[] slots)
    {
        for (int i = 1; i < slots.Length; i++)
        {
            if (slots[i].SlotIndex < slots[i - 1].SlotIndex)
            {
                return false;
            }
        }

        return true;
    }
}