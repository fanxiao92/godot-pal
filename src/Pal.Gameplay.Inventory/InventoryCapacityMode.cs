namespace Pal.Gameplay.Inventory;

/// <summary>
/// Capacity policy of an <see cref="ItemContainer"/>.
/// </summary>
public enum InventoryCapacityMode
{
    /// <summary>
    /// Fixed slot count established at construction time; slot indices span <c>0..Capacity-1</c>.
    /// </summary>
    Bounded = 0,

    /// <summary>
    /// Unlimited logical slots; appends on demand and automatically trims trailing empty slots.
    /// </summary>
    Unbounded = 1,
}