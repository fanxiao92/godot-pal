using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>
/// Immutable definition of a single equipment slot within an <see cref="EquipmentSlotLayout"/>.
/// Declares a unique <see cref="SlotId"/>, localized <see cref="DisplayNameKey"/>, and non-empty
/// whitelist of allowed <see cref="ItemCategory"/> values.
/// </summary>
public sealed class EquipmentSlotDefinition
{
    private readonly HashSet<ItemCategory> _allowedCategorySet;

    public EquipmentSlotDefinition(
        string slotId,
        string displayNameKey,
        IEnumerable<ItemCategory> allowedCategories)
    {
        if (string.IsNullOrWhiteSpace(slotId))
        {
            throw new ArgumentException("SlotId must be non-empty.", nameof(slotId));
        }

        string trimmedId = slotId.Trim();
        if (!string.Equals(trimmedId, slotId, StringComparison.Ordinal))
        {
            throw new ArgumentException("SlotId must not contain leading or trailing whitespace.", nameof(slotId));
        }

        if (string.IsNullOrWhiteSpace(displayNameKey))
        {
            throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
        }

        ArgumentNullException.ThrowIfNull(allowedCategories);

        var set = new HashSet<ItemCategory>();
        var ordered = new List<ItemCategory>();
        foreach (ItemCategory category in allowedCategories)
        {
            if (!category.IsValid)
            {
                throw new ArgumentException("AllowedCategories must not contain an invalid ItemCategory.", nameof(allowedCategories));
            }

            if (set.Add(category))
            {
                ordered.Add(category);
            }
        }

        if (ordered.Count == 0)
        {
            throw new ArgumentException("EquipmentSlotDefinition must allow at least one ItemCategory.", nameof(allowedCategories));
        }

        SlotId = trimmedId;
        DisplayNameKey = displayNameKey;
        _allowedCategorySet = set;
        AllowedCategories = new ReadOnlyCollection<ItemCategory>(ordered.ToArray());
    }

    public string SlotId { get; }

    public string DisplayNameKey { get; }

    public IReadOnlyList<ItemCategory> AllowedCategories { get; }

    public bool AllowsCategory(ItemCategory category) =>
        category.IsValid && _allowedCategorySet.Contains(category);

    public bool AllowsAnyCategory(IReadOnlyList<ItemCategory> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        for (int i = 0; i < categories.Count; i++)
        {
            if (AllowsCategory(categories[i]))
            {
                return true;
            }
        }

        return false;
    }

    public override string ToString() => $"{SlotId} ({AllowedCategories.Count} categories)";
}

/// <summary>
/// Data-driven ordered collection of uniquely identified equipment slots.
/// Supports both the standard 6-slot preset (<see cref="PalEquipmentSlots.StandardSixSlots"/>)
/// and arbitrary custom multi-slot layouts (such as dual-accessory layouts).
/// </summary>
public sealed class EquipmentSlotLayout
{
    private readonly ReadOnlyDictionary<string, EquipmentSlotDefinition> _byId;

    public EquipmentSlotLayout(IEnumerable<EquipmentSlotDefinition> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);

        var ordered = new List<EquipmentSlotDefinition>();
        var byId = new Dictionary<string, EquipmentSlotDefinition>(StringComparer.Ordinal);
        foreach (EquipmentSlotDefinition slot in slots)
        {
            ArgumentNullException.ThrowIfNull(slot);
            if (!byId.TryAdd(slot.SlotId, slot))
            {
                throw new ArgumentException($"Duplicate SlotId '{slot.SlotId}' in EquipmentSlotLayout.", nameof(slots));
            }

            ordered.Add(slot);
        }

        if (ordered.Count == 0)
        {
            throw new ArgumentException("EquipmentSlotLayout must declare at least one slot.", nameof(slots));
        }

        Slots = new ReadOnlyCollection<EquipmentSlotDefinition>(ordered.ToArray());
        _byId = new ReadOnlyDictionary<string, EquipmentSlotDefinition>(byId);
    }

    public IReadOnlyList<EquipmentSlotDefinition> Slots { get; }

    public int Count => Slots.Count;

    public bool ContainsSlot(string? slotId) =>
        !string.IsNullOrWhiteSpace(slotId) && _byId.ContainsKey(slotId);

    public bool TryGetSlot(string? slotId, [NotNullWhen(true)] out EquipmentSlotDefinition? slot)
    {
        if (string.IsNullOrWhiteSpace(slotId))
        {
            slot = null;
            return false;
        }

        return _byId.TryGetValue(slotId, out slot);
    }

    public EquipmentSlotDefinition GetSlot(string slotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
        if (!_byId.TryGetValue(slotId, out EquipmentSlotDefinition? slot))
        {
            throw new KeyNotFoundException($"Slot '{slotId}' is not declared in EquipmentSlotLayout.");
        }

        return slot;
    }

    public bool TryFindFirstMatchingSlot(
        IReadOnlyList<ItemCategory> categories,
        [NotNullWhen(true)] out EquipmentSlotDefinition? slot)
    {
        ArgumentNullException.ThrowIfNull(categories);
        for (int i = 0; i < Slots.Count; i++)
        {
            if (Slots[i].AllowsAnyCategory(categories))
            {
                slot = Slots[i];
                return true;
            }
        }

        slot = null;
        return false;
    }
}

/// <summary>
/// Canonical 6-slot Pal RPG equipment layout preset (<c>Head</c>, <c>Body</c>, <c>Shoulder</c>,
/// <c>Hand</c>, <c>Feet</c>, <c>Wear</c>).
/// </summary>
public static class PalEquipmentSlots
{
    public const string Head = "Head";
    public const string Body = "Body";
    public const string Shoulder = "Shoulder";
    public const string Hand = "Hand";
    public const string Feet = "Feet";
    public const string Wear = "Wear";

    public static EquipmentSlotLayout StandardSixSlots { get; } = new(
    [
        CreateStandardSlot(Head, EquipSlot.Head),
        CreateStandardSlot(Body, EquipSlot.Body),
        CreateStandardSlot(Shoulder, EquipSlot.Shoulder),
        CreateStandardSlot(Hand, EquipSlot.Hand),
        CreateStandardSlot(Feet, EquipSlot.Feet),
        CreateStandardSlot(Wear, EquipSlot.Wear),
    ]);

    public static string GetSlotId(EquipSlot slot) => slot switch
    {
        EquipSlot.Head => Head,
        EquipSlot.Body => Body,
        EquipSlot.Shoulder => Shoulder,
        EquipSlot.Hand => Hand,
        EquipSlot.Feet => Feet,
        EquipSlot.Wear => Wear,
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, $"Undefined EquipSlot value '{(int)slot}'."),
    };

    private static EquipmentSlotDefinition CreateStandardSlot(string slotId, EquipSlot equipSlot) =>
        new(
            slotId: slotId,
            displayNameKey: EquipmentSlotCategoryMap.GetSlotDisplayNameKey(equipSlot),
            allowedCategories: [new ItemCategory(EquipmentSlotCategoryMap.GetExpectedCategoryId(equipSlot))]);
}
