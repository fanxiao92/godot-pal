using Pal.Gameplay.GAS;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>
/// Pure C# acceptance preset setups, duplicate-reference probe, scramble mutator, and starter bag populator
/// for <see cref="RpgDemoSession"/>. Contains zero Godot scene-tree dependencies.
/// </summary>
internal sealed class DemoAcceptancePresets
{
    private readonly RpgDemoSession _session;
    private readonly DemoViewModelProjector _projector;

    public DemoAcceptancePresets(RpgDemoSession session, DemoViewModelProjector projector)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _projector = projector ?? throw new ArgumentNullException(nameof(projector));
    }

    public void PopulateStarterBag(ItemContainer bag, string characterId)
    {
        if (string.Equals(characterId, DemoTableIds.HeroLinger, StringComparison.Ordinal))
        {
            AddBagItemIfKnown(bag, DemoTableIds.EquipHandSpiritStaff, 1);
            AddBagItemIfKnown(bag, DemoTableIds.EquipFeetWindBoots, 1);
            AddBagItemIfKnown(bag, DemoTableIds.EquipBodyVitalArmor, 1);
            AddBagItemIfKnown(bag, DemoTableIds.EquipWearWardPendant, 1);
            AddBagItemIfKnown(bag, DemoTableIds.EquipWearLuckyCharm, 3);
            return;
        }

        AddBagItemIfKnown(bag, DemoTableIds.EquipHeadCirclet, 1);
        AddBagItemIfKnown(bag, DemoTableIds.EquipBodyVitalArmor, 1);
        AddBagItemIfKnown(bag, DemoTableIds.EquipHandIronSword, 1);
        AddBagItemIfKnown(bag, DemoTableIds.EquipWearWardPendant, 1);
        AddBagItemIfKnown(bag, DemoTableIds.EquipWearLuckyCharm, 3);
    }

    public DemoActionResult ApplyPresetDualSameAbility()
    {
        if (!_session.ResetCharacterForPreset(DemoTableIds.HeroXiaoyao, level: 1, out string error))
        {
            return _session.RecordResult(false, error);
        }

        _session.ClearSelectedTargetSlot();
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Hand,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipHandIronSword),
            _session.Progression.CharacterId,
            _session.Progression.Level);
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipWearWardPendant),
            _session.Progression.CharacterId,
            _session.Progression.Level);

        AddBagItemIfKnown(_session.Bag, DemoTableIds.EquipBodyVitalArmor, 1);
        AddBagItemIfKnown(_session.Bag, DemoTableIds.EquipHeadCirclet, 1);
        AddBagItemIfKnown(_session.Bag, DemoTableIds.EquipWearLuckyCharm, 2);

        return _session.RecordResult(true, _projector.ResolveText("demo.msg.preset_dual_ability_applied"));
    }

    public DemoActionResult ApplyPresetFullBagSwap()
    {
        if (!_session.ResetCharacterForPreset(DemoTableIds.HeroXiaoyao, level: 3, out string error))
        {
            return _session.RecordResult(false, error);
        }

        _session.ClearSelectedTargetSlot();
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipWearWardPendant),
            _session.Progression.CharacterId,
            _session.Progression.Level);
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Hand,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipHandIronSword),
            _session.Progression.CharacterId,
            _session.Progression.Level);

        string[] fullBagItems =
        [
            DemoTableIds.EquipWearLuckyCharm,
            DemoTableIds.EquipHeadCirclet,
            DemoTableIds.EquipBodyVitalArmor,
            DemoTableIds.EquipShoulderCloak,
            DemoTableIds.EquipFeetWindBoots,
            DemoTableIds.ItemHealingHerb,
        ];

        for (int i = 0; i < _session.BagCapacity; i++)
        {
            string tableId = i < fullBagItems.Length ? fullBagItems[i] : DemoTableIds.EquipHeadCirclet;
            int count = string.Equals(tableId, DemoTableIds.ItemHealingHerb, StringComparison.Ordinal) ? 5 : 1;
            AddBagItemToExactSlot(_session.Bag, i, tableId, count);
        }

        return _session.RecordResult(true, _projector.ResolveText("demo.msg.preset_full_bag_swap_applied"));
    }

    public DemoActionResult ApplyPresetStackableEquipment()
    {
        if (!_session.ResetCharacterForPreset(DemoTableIds.HeroXiaoyao, level: 1, out string error))
        {
            return _session.RecordResult(false, error);
        }

        _session.ClearSelectedTargetSlot();
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipWearWardPendant),
            _session.Progression.CharacterId,
            _session.Progression.Level);

        AddBagItemToExactSlot(_session.Bag, 0, DemoTableIds.EquipWearLuckyCharm, 3);
        int fillLimit = Math.Max(1, _session.BagCapacity - 1);
        string[] fillers =
        [
            DemoTableIds.EquipHeadCirclet,
            DemoTableIds.EquipBodyVitalArmor,
            DemoTableIds.EquipShoulderCloak,
            DemoTableIds.ItemHealingHerb,
        ];
        for (int i = 1; i < fillLimit; i++)
        {
            string tableId = fillers[(i - 1) % fillers.Length];
            int count = string.Equals(tableId, DemoTableIds.ItemHealingHerb, StringComparison.Ordinal) ? 5 : 1;
            AddBagItemToExactSlot(_session.Bag, i, tableId, count);
        }

        return _session.RecordResult(true, _projector.ResolveText("demo.msg.preset_stackable_applied"));
    }

    public DemoActionResult ApplyPresetStackableFullBagRejection()
    {
        if (!_session.ResetCharacterForPreset(DemoTableIds.HeroXiaoyao, level: 1, out string error))
        {
            return _session.RecordResult(false, error);
        }

        _session.ClearSelectedTargetSlot();
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipWearWardPendant),
            _session.Progression.CharacterId,
            _session.Progression.Level);

        AddBagItemToExactSlot(_session.Bag, 0, DemoTableIds.EquipWearLuckyCharm, 3);
        string[] fillers =
        [
            DemoTableIds.EquipHeadCirclet,
            DemoTableIds.EquipBodyVitalArmor,
            DemoTableIds.EquipShoulderCloak,
            DemoTableIds.EquipHandIronSword,
            DemoTableIds.ItemHealingHerb,
        ];
        for (int i = 1; i < _session.BagCapacity; i++)
        {
            string tableId = fillers[(i - 1) % fillers.Length];
            int count = string.Equals(tableId, DemoTableIds.ItemHealingHerb, StringComparison.Ordinal) ? 5 : 1;
            AddBagItemToExactSlot(_session.Bag, i, tableId, count);
        }

        return _session.RecordResult(true, _projector.ResolveText("demo.msg.preset_stackable_full_applied"));
    }

    public DemoActionResult ApplyPresetEligibilityAndDowngrade()
    {
        if (!_session.ResetCharacterForPreset(DemoTableIds.HeroXiaoyao, level: 1, out string error))
        {
            return _session.RecordResult(false, error);
        }

        _session.ClearSelectedTargetSlot();
        AddBagItemToExactSlot(_session.Bag, 0, DemoTableIds.EquipHandSpiritStaff, 1);
        AddBagItemToExactSlot(_session.Bag, 1, DemoTableIds.EquipFeetWindBoots, 1);
        AddBagItemToExactSlot(_session.Bag, 2, DemoTableIds.EquipHeadCirclet, 1);
        AddBagItemToExactSlot(_session.Bag, 3, DemoTableIds.EquipHandIronSword, 1);

        return _session.RecordResult(true, _projector.ResolveText("demo.msg.preset_eligibility_applied"));
    }

    public DemoActionResult RunDuplicateNonStackableReferenceProbe()
    {
        var wearCategory = new ItemCategory(EquipmentSlotCategoryMap.GetExpectedCategoryId(
            Pal.Gameplay.TableData.Generated.rpg.EquipSlot.Wear));
        var dualWearLayout = new EquipmentSlotLayout(
        [
            new EquipmentSlotDefinition("WearA", "equip_slot.wear.name", [wearCategory]),
            new EquipmentSlotDefinition("WearB", "equip_slot.wear.name", [wearCategory]),
        ]);

        var probeSystem = new AbilitySystem("probe_dup_ref", _session.CharacterAbilitySystemDefinition);
        var probeLoadout = new EquipmentLoadout(dualWearLayout, _session.ItemCatalogBridge, probeSystem);
        IInventoryItem uniquePendant = _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipWearWardPendant);

        EquipmentOperationResult firstEquip = probeLoadout.Equip(
            "WearA",
            uniquePendant,
            _session.Progression.CharacterId,
            _session.Progression.Level);
        if (firstEquip.IsFailure)
        {
            return _session.RecordResult(false, _projector.FormatLocalized("demo.msg.equip_rejected_gas_failed", firstEquip.FailureReason.ToString()));
        }

        int grantsBefore = probeSystem.ActiveGrantCount;
        EquipmentOperationResult duplicateAttempt = probeLoadout.Equip(
            "WearB",
            uniquePendant,
            _session.Progression.CharacterId,
            _session.Progression.Level);
        int grantsAfter = probeSystem.ActiveGrantCount;

        if (duplicateAttempt.IsFailure &&
            duplicateAttempt.FailureReason == EquipmentFailureReason.DuplicateNonStackableReference &&
            grantsBefore == grantsAfter &&
            probeLoadout.GetEquipped("WearB") is null &&
            ReferenceEquals(probeLoadout.GetEquipped("WearA"), uniquePendant))
        {
            string itemName = _projector.ResolveInventoryItemName(uniquePendant);
            return _session.RecordResult(
                true,
                _projector.FormatLocalized(
                    "demo.msg.dup_ref_probe_passed",
                    itemName,
                    duplicateAttempt.FailureReason.ToString(),
                    grantsAfter));
        }

        return _session.RecordResult(
            false,
            _projector.FormatLocalized("demo.msg.equip_rejected_gas_failed", duplicateAttempt.FailureReason.ToString()));
    }

    public DemoActionResult ApplyPresetDynamicMaxHpRoundTrip()
    {
        if (!_session.ResetCharacterForPreset(DemoTableIds.HeroXiaoyao, level: 2, out string error))
        {
            return _session.RecordResult(false, error);
        }

        _session.ClearSelectedTargetSlot();
        _ = _session.Progression.AddExperience(60);

        double bareMaxHp = _session.GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);

        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Body,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipBodyVitalArmor),
            _session.Progression.CharacterId,
            _session.Progression.Level);
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Hand,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipHandIronSword),
            _session.Progression.CharacterId,
            _session.Progression.Level);
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipWearWardPendant),
            _session.Progression.CharacterId,
            _session.Progression.Level);

        double equippedMaxHp = _session.GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double targetHighHp = Math.Floor((bareMaxHp + equippedMaxHp) * 0.5);
        double targetMp = Math.Max(10.0, Math.Floor(_session.GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp) * 0.7));

        using (_session.AbilitySystem.BeginBatch())
        {
            GasResult hpRes = _session.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, targetHighHp);
            if (hpRes.IsFailure)
            {
                return _session.RecordResult(false, _projector.FormatLocalized("demo.msg.gas_operation_failed", hpRes.Message));
            }

            GasResult mpRes = _session.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, targetMp);
            if (mpRes.IsFailure)
            {
                return _session.RecordResult(false, _projector.FormatLocalized("demo.msg.gas_operation_failed", mpRes.Message));
            }
        }

        if (!_session.TrySetExternalBuffEnabled(enabled: true, out string? buffError))
        {
            return _session.RecordResult(false, _projector.FormatLocalized("demo.msg.gas_operation_failed", buffError));
        }

        AddBagItemToExactSlot(_session.Bag, 0, DemoTableIds.EquipHeadCirclet, 1);
        AddBagItemToExactSlot(_session.Bag, 1, DemoTableIds.EquipShoulderCloak, 1);
        AddBagItemToExactSlot(_session.Bag, 2, DemoTableIds.EquipWearLuckyCharm, 3);
        if (_session.BagCapacity > 4)
        {
            AddBagItemToExactSlot(_session.Bag, 4, DemoTableIds.ItemHealingHerb, 4);
        }
        else if (_session.BagCapacity > 3)
        {
            AddBagItemToExactSlot(_session.Bag, 3, DemoTableIds.ItemHealingHerb, 4);
        }

        string charName = _projector.ResolveText(_session.Progression.Profile.NameKey);
        return _session.RecordResult(
            true,
            _projector.FormatLocalized(
                "demo.msg.preset_high_hp_applied",
                charName,
                _session.Progression.Level,
                _session.Progression.CurrentExp,
                DemoFormatting.FormatNumber(_session.GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
                DemoFormatting.FormatNumber(bareMaxHp),
                DemoFormatting.FormatNumber(equippedMaxHp),
                _session.Bag.OccupiedSlotCount,
                _session.Bag.Capacity ?? _session.BagCapacity));
    }

    public DemoActionResult ScrambleState()
    {
        SessionOverviewSnapshot before = _session.CaptureOverviewSnapshot();

        // 1. Toggle external buff to opposite state (fail-closed if GAS rejects).
        if (!_session.TrySetExternalBuffEnabled(!before.IsExternalBuffActive, out string? buffError))
        {
            return _session.RecordResult(false, _projector.FormatLocalized("demo.msg.gas_operation_failed", buffError));
        }

        // 2. Unequip all currently worn slots.
        IReadOnlyList<KeyValuePair<string, IInventoryItem>> wornBefore = _session.EquipmentLoadout.GetOrderedEquippedSlots();
        for (int i = 0; i < wornBefore.Count; i++)
        {
            _ = _session.EquipmentLoadout.Unequip(wornBefore[i].Key);
        }

        // 3. Mutate progression level and exp.
        int targetLevel = before.Level == 1 ? Math.Min(4, _session.Progression.MaxLevel) : 1;
        _ = _session.Progression.SetLevel(targetLevel);
        if (!_session.Progression.IsMaxLevel)
        {
            _ = _session.Progression.AddExperience(15);
        }

        // 4. Equip contrasting universal Lv.1 gear.
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Head,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipHeadCirclet),
            _session.Progression.CharacterId,
            _session.Progression.Level);
        _ = _session.EquipmentLoadout.Equip(
            PalEquipmentSlots.Shoulder,
            _session.ItemCatalogBridge.CreateItemInstance(DemoTableIds.EquipShoulderCloak),
            _session.Progression.CharacterId,
            _session.Progression.Level);

        // 5. Replace bag contents via normal container operations.
        IReadOnlyList<InventorySlotEntry> existingBagSlots = _session.Bag.GetOccupiedSlots();
        for (int i = 0; i < existingBagSlots.Count; i++)
        {
            _ = _session.Bag.TryRemove(existingBagSlots[i].SlotIndex, existingBagSlots[i].Count, out _);
        }

        AddBagItemToExactSlot(_session.Bag, 0, DemoTableIds.ItemVenomSac, 2);
        if (_session.BagCapacity > 1)
        {
            AddBagItemToExactSlot(_session.Bag, 1, DemoTableIds.ItemFocusElixir, 1);
        }

        // 6. Drop HP/MP well below bare limits.
        double curMaxHp = _session.GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double curMaxMp = _session.GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp);
        double targetHp = Math.Min(42.0, curMaxHp);
        double targetMp = Math.Min(10.0, curMaxMp);
        using (_session.AbilitySystem.BeginBatch())
        {
            _ = _session.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, targetHp);
            _ = _session.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, targetMp);
        }

        SessionOverviewSnapshot after = _session.CaptureOverviewSnapshot();
        return _session.RecordResult(
            true,
            _projector.FormatLocalized(
                "demo.msg.snapshot_scrambled",
                before.CharacterName,
                before.Level,
                after.Level,
                before.EquippedCount,
                after.EquippedCount,
                before.BagOccupiedCount,
                after.BagOccupiedCount,
                DemoFormatting.FormatNumber(before.Hp),
                DemoFormatting.FormatNumber(after.Hp),
                DemoFormatting.FormatNumber(before.Mp),
                DemoFormatting.FormatNumber(after.Mp),
                before.IsExternalBuffActive ? _session.Texts.SnapshotBuffOn : _session.Texts.SnapshotBuffOff,
                after.IsExternalBuffActive ? _session.Texts.SnapshotBuffOn : _session.Texts.SnapshotBuffOff));
    }

    private void AddBagItemIfKnown(ItemContainer bag, string tableItemId, int count)
    {
        if (!_session.ItemCatalogBridge.TryGetInventoryItemId(tableItemId, out ItemId itemId))
        {
            return;
        }

        IInventoryItem item = _session.ItemCatalogBridge.CreateItemInstance(itemId);
        _ = bag.TryAdd(item, count, out _);
    }

    private void AddBagItemToExactSlot(ItemContainer bag, int slotIndex, string tableItemId, int count)
    {
        if (slotIndex < 0 || slotIndex >= bag.SlotCount ||
            !_session.ItemCatalogBridge.TryGetInventoryItemId(tableItemId, out ItemId itemId))
        {
            return;
        }

        IInventoryItem item = _session.ItemCatalogBridge.CreateItemInstance(itemId);
        _ = bag.TryAdd(item, count, out _, targetSlotIndex: slotIndex);
    }
}
