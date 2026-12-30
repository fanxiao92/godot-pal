namespace Pal.Gameplay.Inventory;

/// <summary>
/// Controls whether an inventory write primitive commits mutations or performs a read-only preview.
/// </summary>
public enum InventoryExecutionMode
{
    Commit = 0,
    Preview = 1,
}