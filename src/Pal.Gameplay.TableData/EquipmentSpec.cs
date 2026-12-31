using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.gas;
using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Gameplay.TableData;

/// <summary>Canonical mapping between <see cref="EquipSlot"/>, <c>rpg.TbItemCategory</c>, and <c>l10n.TbText</c> keys.</summary>
public static class EquipmentSlotCategoryMap
{
    public static string GetExpectedCategoryId(EquipSlot slot) => slot switch
    {
        EquipSlot.Head => "equip_head",
        EquipSlot.Body => "equip_body",
        EquipSlot.Shoulder => "equip_shoulder",
        EquipSlot.Hand => "equip_hand",
        EquipSlot.Feet => "equip_feet",
        EquipSlot.Wear => "equip_wear",
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, $"Undefined EquipSlot value '{(int)slot}'."),
    };

    public static string GetSlotDisplayNameKey(EquipSlot slot) => slot switch
    {
        EquipSlot.Head => "equip_slot.head.name",
        EquipSlot.Body => "equip_slot.body.name",
        EquipSlot.Shoulder => "equip_slot.shoulder.name",
        EquipSlot.Hand => "equip_slot.hand.name",
        EquipSlot.Feet => "equip_slot.feet.name",
        EquipSlot.Wear => "equip_slot.wear.name",
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, $"Undefined EquipSlot value '{(int)slot}'."),
    };
}

/// <summary>Immutable, read-only snapshot of an <c>rpg.TbEquipment</c> row paired with its <see cref="ItemSpec"/>.</summary>
public sealed record EquipmentSpec(
    string ItemId,
    ItemSpec Item,
    EquipSlot EquipSlot,
    IReadOnlyList<string> EffectIds,
    IReadOnlyList<string> AbilityIds,
    IReadOnlyList<string> AllowedCharacterIds,
    int MinLevel);

/// <summary>Immutable, read-only catalog of all validated equipment definitions.</summary>
public sealed class EquipmentCatalogSpec
{
    private readonly ReadOnlyDictionary<EquipSlot, IReadOnlyList<EquipmentSpec>> _bySlot;

    internal EquipmentCatalogSpec(
        ReadOnlyDictionary<string, EquipmentSpec> equipments,
        ReadOnlyCollection<EquipmentSpec> orderedEquipments,
        ReadOnlyDictionary<EquipSlot, IReadOnlyList<EquipmentSpec>> bySlot)
    {
        Equipments = equipments;
        OrderedEquipments = orderedEquipments;
        _bySlot = bySlot;
    }

    public IReadOnlyDictionary<string, EquipmentSpec> Equipments { get; }

    public IReadOnlyList<EquipmentSpec> OrderedEquipments { get; }

    public EquipmentSpec GetEquipment(string itemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        if (!Equipments.TryGetValue(itemId, out EquipmentSpec? spec))
        {
            throw new KeyNotFoundException($"Equipment '{itemId}' does not exist in rpg.TbEquipment.");
        }

        return spec;
    }

    public bool TryGetEquipment(string itemId, [NotNullWhen(true)] out EquipmentSpec? spec)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            spec = null;
            return false;
        }

        return Equipments.TryGetValue(itemId, out spec);
    }

    public IReadOnlyList<EquipmentSpec> GetEquipmentsBySlot(EquipSlot slot)
    {
        if (!Enum.IsDefined(slot))
        {
            throw new ArgumentOutOfRangeException(nameof(slot), slot, $"Undefined EquipSlot value '{(int)slot}'.");
        }

        return _bySlot[slot];
    }
}

internal static class EquipmentTableMapper
{
    public static EquipmentCatalogSpec ToSpec(
        Tables tables,
        IReadOnlyDictionary<string, ItemSpec> items,
        CharacterProgressionCatalogSpec progressionCatalog)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(progressionCatalog);

        var equipments = new Dictionary<string, EquipmentSpec>(tables.TbEquipment.DataList.Count, StringComparer.Ordinal);
        var bySlotRaw = new Dictionary<EquipSlot, List<EquipmentSpec>>();
        foreach (EquipSlot slot in Enum.GetValues<EquipSlot>())
        {
            bySlotRaw.Add(slot, []);
        }

        foreach (EquipmentRow row in tables.TbEquipment.DataList)
        {
            ValidateRow(tables, row, progressionCatalog);
            if (!items.TryGetValue(row.ItemId, out ItemSpec? itemSpec))
            {
                throw new TableDataLoadException(
                    $"rpg.TbEquipment['{row.ItemId}'].item_id does not resolve in rpg.TbItem.");
            }

            var spec = new EquipmentSpec(
                row.ItemId,
                itemSpec,
                row.EquipSlot,
                new ReadOnlyCollection<string>(row.EffectIds.ToArray()),
                new ReadOnlyCollection<string>(row.AbilityIds.ToArray()),
                new ReadOnlyCollection<string>(row.AllowedCharacterIds.ToArray()),
                row.MinLevel);

            if (!equipments.TryAdd(row.ItemId, spec))
            {
                throw new TableDataLoadException(
                    $"rpg.TbEquipment contains duplicate item_id '{row.ItemId}'.");
            }

            bySlotRaw[row.EquipSlot].Add(spec);
        }

        var ordered = equipments.Values
            .OrderBy(static e => e.ItemId, StringComparer.Ordinal)
            .ToArray();

        var bySlot = new Dictionary<EquipSlot, IReadOnlyList<EquipmentSpec>>(bySlotRaw.Count);
        foreach ((EquipSlot slot, List<EquipmentSpec> list) in bySlotRaw)
        {
            list.Sort(static (left, right) => string.CompareOrdinal(left.ItemId, right.ItemId));
            bySlot.Add(slot, new ReadOnlyCollection<EquipmentSpec>(list.ToArray()));
        }

        return new EquipmentCatalogSpec(
            new ReadOnlyDictionary<string, EquipmentSpec>(equipments),
            new ReadOnlyCollection<EquipmentSpec>(ordered),
            new ReadOnlyDictionary<EquipSlot, IReadOnlyList<EquipmentSpec>>(bySlot));
    }

    private static void ValidateRow(
        Tables tables,
        EquipmentRow row,
        CharacterProgressionCatalogSpec progressionCatalog)
    {
        if (string.IsNullOrWhiteSpace(row.ItemId))
        {
            throw new TableDataLoadException("rpg.TbEquipment contains a row with an empty or whitespace item_id.");
        }

        string scope = $"rpg.TbEquipment['{row.ItemId}']";
        ItemRow? itemRow = row.ItemId_Ref ?? tables.TbItem.GetOrDefault(row.ItemId);
        if (itemRow is null)
        {
            throw new TableDataLoadException($"{scope}.item_id '{row.ItemId}' does not resolve in rpg.TbItem.");
        }

        if (!Enum.IsDefined(row.EquipSlot))
        {
            throw new TableDataLoadException(
                $"{scope}.equip_slot has undefined EquipSlot value '{(int)row.EquipSlot}'.");
        }

        string expectedCategoryId = EquipmentSlotCategoryMap.GetExpectedCategoryId(row.EquipSlot);
        if (!string.Equals(itemRow.CategoryId, expectedCategoryId, StringComparison.Ordinal))
        {
            throw new TableDataLoadException(
                $"{scope}.equip_slot '{row.EquipSlot}' requires item category '{expectedCategoryId}', but rpg.TbItem['{row.ItemId}'] has category '{itemRow.CategoryId}'.");
        }

        TableDataValidation.ValidateIntRange(scope, "min_level", row.MinLevel, 1, 99);

        if (row.EffectIds is null)
        {
            throw new TableDataLoadException($"{scope}.effect_ids must not be null.");
        }

        foreach (string effectId in row.EffectIds)
        {
            if (string.IsNullOrWhiteSpace(effectId))
            {
                throw new TableDataLoadException($"{scope}.effect_ids contains an empty or whitespace effect id.");
            }

            EffectRow? effectRow = tables.TbEffect.GetOrDefault(effectId);
            if (effectRow is null)
            {
                throw new TableDataLoadException(
                    $"{scope}.effect_ids contains unresolved effect '{effectId}'.");
            }

            if (effectRow.DurationPolicy != DurationPolicy.Infinite)
            {
                throw new TableDataLoadException(
                    $"{scope}.effect_ids references effect '{effectId}' with duration_policy '{effectRow.DurationPolicy}', but equipment effects must have DurationPolicy.Infinite.");
            }
        }

        if (row.AbilityIds is null)
        {
            throw new TableDataLoadException($"{scope}.ability_ids must not be null.");
        }

        foreach (string abilityId in row.AbilityIds)
        {
            if (string.IsNullOrWhiteSpace(abilityId) || tables.TbAbility.GetOrDefault(abilityId) is null)
            {
                throw new TableDataLoadException(
                    $"{scope}.ability_ids contains unresolved ability '{abilityId}'.");
            }
        }

        if (row.AllowedCharacterIds is null)
        {
            throw new TableDataLoadException($"{scope}.allowed_character_ids must not be null.");
        }

        var seenCharacters = new HashSet<string>(StringComparer.Ordinal);
        foreach (string characterId in row.AllowedCharacterIds)
        {
            if (string.IsNullOrWhiteSpace(characterId))
            {
                throw new TableDataLoadException(
                    $"{scope}.allowed_character_ids contains an empty or whitespace character id.");
            }

            if (!seenCharacters.Add(characterId))
            {
                throw new TableDataLoadException(
                    $"{scope}.allowed_character_ids contains duplicate character id '{characterId}'.");
            }

            if (!progressionCatalog.TryGetProfile(characterId, out _))
            {
                throw new TableDataLoadException(
                    $"{scope}.allowed_character_ids contains unresolved character '{characterId}' in rpg.TbCharacterGrowth.");
            }
        }
    }
}
