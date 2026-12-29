namespace Pal.Gameplay.Inventory;

/// <summary>
/// Immutable post-commit change notification describing the complete net slot deltas
/// produced by a single committed <see cref="ItemContainer"/> operation.
/// </summary>
public sealed class InventoryChangedEvent
{
    public InventoryChangedEvent(
        ContainerId containerId,
        InventoryOperationKind operationKind,
        IEnumerable<InventorySlotDelta> slotDeltas)
    {
        if (!containerId.IsValid)
        {
            throw new ArgumentException("ContainerId must be valid.", nameof(containerId));
        }

        InventoryFailureReasonGuard.ThrowIfInvalidOperationKind(operationKind);
        ArgumentNullException.ThrowIfNull(slotDeltas);

        var copy = CopyAndValidateDeltas(slotDeltas);
        ContainerId = containerId;
        OperationKind = operationKind;
        SlotDeltas = Array.AsReadOnly(copy);
    }

    private InventoryChangedEvent(
        ContainerId containerId,
        InventoryOperationKind operationKind,
        IReadOnlyList<InventorySlotDelta> trustedSlotDeltas)
    {
        ContainerId = containerId;
        OperationKind = operationKind;
        SlotDeltas = trustedSlotDeltas;
    }

    /// <summary>
    /// Identifier of the container whose state changed.
    /// </summary>
    public ContainerId ContainerId { get; }

    /// <summary>
    /// Committed operation category that produced this event.
    /// </summary>
    public InventoryOperationKind OperationKind { get; }

    /// <summary>
    /// Immutable list of net per-slot state changes, strictly ordered by ascending <see cref="InventorySlotDelta.SlotIndex"/>.
    /// </summary>
    public IReadOnlyList<InventorySlotDelta> SlotDeltas { get; }

    internal static InventoryChangedEvent CreateTrusted(
        ContainerId containerId,
        InventoryOperationKind operationKind,
        IReadOnlyList<InventorySlotDelta> trustedSlotDeltas)
        => new(containerId, operationKind, trustedSlotDeltas);

    private static InventorySlotDelta[] CopyAndValidateDeltas(IEnumerable<InventorySlotDelta> slotDeltas)
    {
        var list = new List<InventorySlotDelta>();
        int previousSlotIndex = -1;

        foreach (var delta in slotDeltas)
        {
            if (delta.SlotIndex < 0)
            {
                throw new ArgumentException(
                    $"SlotDelta SlotIndex ({delta.SlotIndex}) cannot be negative.",
                    nameof(slotDeltas));
            }

            if (delta.SlotIndex <= previousSlotIndex)
            {
                throw new ArgumentException(
                    "SlotDeltas must be strictly ordered by ascending SlotIndex without duplicates.",
                    nameof(slotDeltas));
            }

            previousSlotIndex = delta.SlotIndex;
            list.Add(delta);
        }

        if (list.Count == 0)
        {
            throw new ArgumentException("SlotDeltas cannot be empty.", nameof(slotDeltas));
        }

        return list.ToArray();
    }
}