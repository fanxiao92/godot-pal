namespace Pal.Gameplay.Inventory;

/// <summary>
/// Controls whether an operation requires full completion or permits partial atomic execution.
/// </summary>
public enum InventoryPartialMode
{
    AllOrNothing = 0,
    AllowPartial = 1,
}