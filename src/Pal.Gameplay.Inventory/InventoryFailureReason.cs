namespace Pal.Gameplay.Inventory;

/// <summary>
/// Explicit rejection reasons for expected runtime failures in inventory operations.
/// </summary>
public enum InventoryFailureReason
{
    None = 0,
    InvalidArgument = 1,
    InvalidItem = 2,
    SlotOutOfRange = 3,
    SlotEmpty = 4,
    SlotOccupied = 5,
    SameSlot = 6,
    SameContainer = 7,
    InsufficientQuantity = 8,
    InsufficientCapacity = 9,
    IncompatibleItems = 10,
    DuplicateInstanceReference = 11,
    NotStackable = 12,
    InvalidSplitCount = 13,
    NoChange = 14,
    InvalidSnapshot = 15,
}