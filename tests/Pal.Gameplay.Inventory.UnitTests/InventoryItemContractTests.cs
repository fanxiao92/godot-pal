using System.Reflection;
using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class InventoryItemContractTests
{
    [Fact]
    public void IInventoryItem_DeclaresMinimalReadOnlyContractWithoutMutableCount()
    {
        var type = typeof(IInventoryItem);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        var methods = type
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .ToArray();

        Assert.Equal(2, properties.Length);
        var itemIdProp = Assert.Single(properties, p => p.Name == nameof(IInventoryItem.ItemId));
        var maxStackProp = Assert.Single(properties, p => p.Name == nameof(IInventoryItem.MaxStack));
        Assert.Equal(typeof(ItemId), itemIdProp.PropertyType);
        Assert.Null(itemIdProp.SetMethod);
        Assert.Equal(typeof(int), maxStackProp.PropertyType);
        Assert.Null(maxStackProp.SetMethod);
        Assert.DoesNotContain(properties, p => string.Equals(p.Name, "Count", StringComparison.OrdinalIgnoreCase));

        var canStackMethod = Assert.Single(methods);
        Assert.Equal(nameof(IInventoryItem.CanStackWith), canStackMethod.Name);
        Assert.Equal(typeof(bool), canStackMethod.ReturnType);
        var parameter = Assert.Single(canStackMethod.GetParameters());
        Assert.Equal(typeof(IInventoryItem), parameter.ParameterType);
    }

    [Fact]
    public void SimpleInventoryItem_DefaultMaxStack_IsNonStackableInstance()
    {
        var swordA = new SimpleInventoryItem(new ItemId(1001));
        var swordB = new SimpleInventoryItem(new ItemId(1001));

        Assert.Equal(new ItemId(1001), swordA.ItemId);
        Assert.Equal(1, swordA.MaxStack);
        Assert.False(swordA.IsStackable);
        Assert.False(swordA.CanStackWith(swordA));
        Assert.False(swordA.CanStackWith(swordB));
        Assert.False(swordA.CanStackWith(null!));
        Assert.False(ReferenceEquals(swordA, swordB));
    }

    [Fact]
    public void SimpleInventoryItem_Stackable_MatchesOnlyCompatibleSimpleItems()
    {
        var potionA = new SimpleInventoryItem(new ItemId(10), maxStack: 99);
        var potionB = new SimpleInventoryItem(new ItemId(10), maxStack: 99);
        var differentCap = new SimpleInventoryItem(new ItemId(10), maxStack: 20);
        var differentId = new SimpleInventoryItem(new ItemId(11), maxStack: 99);
        var customSameId = new CustomStackableItem(new ItemId(10), maxStack: 99, quality: "Rare");

        Assert.True(potionA.IsStackable);
        Assert.True(potionA.CanStackWith(potionA));
        Assert.True(potionA.CanStackWith(potionB));
        Assert.False(potionA.CanStackWith(differentCap));
        Assert.False(potionA.CanStackWith(differentId));
        Assert.False(potionA.CanStackWith(customSameId));
        Assert.False(potionA.CanStackWith(null!));
    }

    [Fact]
    public void SimpleInventoryItem_InvalidInputs_Throw()
    {
        Assert.Throws<ArgumentException>(() => new SimpleInventoryItem(ItemId.Invalid, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimpleInventoryItem(new ItemId(1), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimpleInventoryItem(new ItemId(1), -5));
    }

    [Fact]
    public void InventoryItemStack_Default_IsInvalidValueTypeSentinel()
    {
        InventoryItemStack defaultStack = default;

        Assert.True(typeof(InventoryItemStack).IsValueType);
        Assert.False(defaultStack.IsValid);
        Assert.Null(defaultStack.Item);
        Assert.Equal(ItemId.Invalid, defaultStack.ItemId);
        Assert.Equal(0, defaultStack.Count);
    }

    [Fact]
    public void InventoryItemStack_AcceptsValidBuiltInAndExternalCustomItems()
    {
        var potion = new SimpleInventoryItem(new ItemId(5), maxStack: 20);
        var potionStack = new InventoryItemStack(potion, 50);

        Assert.True(potionStack.IsValid);
        Assert.Same(potion, potionStack.Item);
        Assert.Equal(new ItemId(5), potionStack.ItemId);
        Assert.Equal(50, potionStack.Count);

        var customWeapon1 = new CustomUniqueEquipment(new ItemId(500), attackBonus: 12);
        var customWeapon2 = new CustomUniqueEquipment(new ItemId(500), attackBonus: 18);
        var stack1 = new InventoryItemStack(customWeapon1, 1);
        var stack2 = new InventoryItemStack(customWeapon2, 1);

        Assert.True(stack1.IsValid);
        Assert.True(stack2.IsValid);
        Assert.False(customWeapon1.CanStackWith(customWeapon2));
        Assert.NotEqual(stack1, stack2);

        var customCommonA = new CustomStackableItem(new ItemId(600), maxStack: 10, quality: "Common");
        var customCommonB = new CustomStackableItem(new ItemId(600), maxStack: 10, quality: "Common");
        var customRare = new CustomStackableItem(new ItemId(600), maxStack: 10, quality: "Rare");
        Assert.True(customCommonA.CanStackWith(customCommonB));
        Assert.False(customCommonA.CanStackWith(customRare));
    }

    [Fact]
    public void InventoryItemStack_RejectsNullInvalidItemIdInvalidMaxStackAndInvalidCount()
    {
        var validStackable = new SimpleInventoryItem(new ItemId(1), maxStack: 10);
        var validNonStackable = new SimpleInventoryItem(new ItemId(2), maxStack: 1);
        var invalidIdItem = new MalformedInventoryItem(ItemId.Invalid, maxStack: 10);
        var invalidMaxStackItem = new MalformedInventoryItem(new ItemId(3), maxStack: 0);
        var negativeMaxStackItem = new MalformedInventoryItem(new ItemId(3), maxStack: -1);

        Assert.Throws<ArgumentNullException>(() => new InventoryItemStack(null!, 1));
        Assert.Throws<ArgumentException>(() => new InventoryItemStack(invalidIdItem, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InventoryItemStack(invalidMaxStackItem, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InventoryItemStack(negativeMaxStackItem, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InventoryItemStack(validStackable, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InventoryItemStack(validStackable, -3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InventoryItemStack(validNonStackable, 2));
    }

    private sealed class CustomStackableItem : IInventoryItem
    {
        public CustomStackableItem(ItemId itemId, int maxStack, string quality)
        {
            ItemId = itemId;
            MaxStack = maxStack;
            Quality = quality;
        }

        public ItemId ItemId { get; }

        public int MaxStack { get; }

        public string Quality { get; }

        public bool CanStackWith(IInventoryItem other)
            => other is CustomStackableItem otherCustom
                && MaxStack > 1
                && ItemId == otherCustom.ItemId
                && MaxStack == otherCustom.MaxStack
                && string.Equals(Quality, otherCustom.Quality, StringComparison.Ordinal);
    }

    private sealed class CustomUniqueEquipment : IInventoryItem
    {
        public CustomUniqueEquipment(ItemId itemId, int attackBonus)
        {
            ItemId = itemId;
            AttackBonus = attackBonus;
        }

        public ItemId ItemId { get; }

        public int MaxStack => 1;

        public int AttackBonus { get; }

        public bool CanStackWith(IInventoryItem other) => false;
    }

    private sealed class MalformedInventoryItem : IInventoryItem
    {
        public MalformedInventoryItem(ItemId itemId, int maxStack)
        {
            ItemId = itemId;
            MaxStack = maxStack;
        }

        public ItemId ItemId { get; }

        public int MaxStack { get; }

        public bool CanStackWith(IInventoryItem other) => false;
    }
}