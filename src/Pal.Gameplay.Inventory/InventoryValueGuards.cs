namespace Pal.Gameplay.Inventory;

internal static class InventoryValueGuards
{
    internal static bool IsValidIdentifier(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Length == value.Trim().Length;
}