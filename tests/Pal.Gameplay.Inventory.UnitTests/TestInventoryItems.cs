namespace Pal.Gameplay.Inventory.UnitTests;

/// <summary>
/// Shared stackable item test double whose stacking compatibility requires matching
/// <see cref="ItemId"/>, <see cref="MaxStack"/>, <see cref="Variant"/>, and <see cref="Tier"/>.
/// </summary>
internal sealed class TestVariantItem : IInventoryItem
{
    public TestVariantItem(ItemId itemId, int maxStack, string variant, int tier = 0)
    {
        ItemId = itemId;
        MaxStack = maxStack;
        Variant = variant;
        Tier = tier;
    }

    public ItemId ItemId { get; }

    public int MaxStack { get; }

    public string Variant { get; }

    public int Tier { get; }

    public bool CanStackWith(IInventoryItem other)
        => other is TestVariantItem typed
            && MaxStack > 1
            && ItemId == typed.ItemId
            && MaxStack == typed.MaxStack
            && Tier == typed.Tier
            && string.Equals(Variant, typed.Variant, StringComparison.Ordinal);
}

/// <summary>
/// Shared non-stackable unique equipment test double (<see cref="MaxStack"/> == 1) with optional
/// instance metadata to verify reference-identity preservation across container operations.
/// </summary>
internal sealed class TestUniqueEquipmentItem : IInventoryItem
{
    public TestUniqueEquipmentItem(ItemId itemId, int attackBonus = 0, int serialNumber = 0, string name = "")
    {
        ItemId = itemId;
        AttackBonus = attackBonus;
        SerialNumber = serialNumber;
        Name = name;
    }

    public ItemId ItemId { get; }

    public int MaxStack => 1;

    public int AttackBonus { get; }

    public int SerialNumber { get; }

    public string Name { get; }

    public bool CanStackWith(IInventoryItem other) => false;
}

/// <summary>
/// Shared stackable test double that refuses to stack even with itself (<see cref="CanStackWith"/> always false).
/// </summary>
internal sealed class TestUnmergeableStackableItem : IInventoryItem
{
    public TestUnmergeableStackableItem(ItemId itemId, int maxStack)
    {
        ItemId = itemId;
        MaxStack = maxStack;
    }

    public ItemId ItemId { get; }

    public int MaxStack { get; }

    public bool CanStackWith(IInventoryItem other) => false;
}

/// <summary>
/// Shared malformed/adversarial <see cref="IInventoryItem"/> test double for verifying invalid
/// <see cref="ItemId"/>, invalid <see cref="MaxStack"/>, or lying <see cref="CanStackWith"/> contracts.
/// </summary>
internal sealed class TestMalformedInventoryItem : IInventoryItem
{
    private readonly bool _alwaysCanStack;

    public TestMalformedInventoryItem(ItemId itemId, int maxStack, bool alwaysCanStack = false)
    {
        ItemId = itemId;
        MaxStack = maxStack;
        _alwaysCanStack = alwaysCanStack;
    }

    public ItemId ItemId { get; }

    public int MaxStack { get; }

    public bool CanStackWith(IInventoryItem other) => _alwaysCanStack;
}
