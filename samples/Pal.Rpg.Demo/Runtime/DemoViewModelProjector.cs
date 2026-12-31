using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>
/// Pure C# read-only view-model projector, snapshot metrics extractor, and localized error formatter
/// for <see cref="RpgDemoSession"/>. Contains zero Godot scene-tree dependencies.
/// </summary>
internal sealed class DemoViewModelProjector
{
    private static readonly IReadOnlyDictionary<string, string> AttributeDisplayNameKeys =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CharacterProgressionController.HpAttributeId] = "attr.hp.name",
            [CharacterGrowthAttributeIds.MaxHp] = "attr.max_hp.name",
            [CharacterProgressionController.MpAttributeId] = "attr.mp.name",
            [CharacterGrowthAttributeIds.MaxMp] = "attr.max_mp.name",
            [CharacterGrowthAttributeIds.Attack] = "attr.atk.name",
            [CharacterGrowthAttributeIds.MagicPower] = "attr.magic_power.name",
            [CharacterGrowthAttributeIds.Defense] = "attr.def.name",
            [CharacterGrowthAttributeIds.Dexterity] = "attr.dexterity.name",
            [CharacterGrowthAttributeIds.FleeRate] = "attr.flee_rate.name",
        });

    private readonly TableDatabase _database;
    private readonly GasCatalogSpec _gasCatalog;
    private readonly CharacterProgressionCatalogSpec _progressionCatalog;
    private readonly EquipmentCatalogSpec _equipmentCatalog;
    private readonly DemoItemCatalogBridge _itemCatalogBridge;
    private readonly EquipmentSlotLayout _equipmentLayout;
    private readonly DemoUiTexts _texts;

    public DemoViewModelProjector(
        TableDatabase database,
        GasCatalogSpec gasCatalog,
        CharacterProgressionCatalogSpec progressionCatalog,
        EquipmentCatalogSpec equipmentCatalog,
        DemoItemCatalogBridge itemCatalogBridge,
        EquipmentSlotLayout equipmentLayout,
        DemoUiTexts texts)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _gasCatalog = gasCatalog ?? throw new ArgumentNullException(nameof(gasCatalog));
        _progressionCatalog = progressionCatalog ?? throw new ArgumentNullException(nameof(progressionCatalog));
        _equipmentCatalog = equipmentCatalog ?? throw new ArgumentNullException(nameof(equipmentCatalog));
        _itemCatalogBridge = itemCatalogBridge ?? throw new ArgumentNullException(nameof(itemCatalogBridge));
        _equipmentLayout = equipmentLayout ?? throw new ArgumentNullException(nameof(equipmentLayout));
        _texts = texts ?? throw new ArgumentNullException(nameof(texts));
    }

    public DemoSessionViewModel BuildViewModel(RpgDemoSession session)
    {
        var characters = new List<DemoCharacterOption>(_progressionCatalog.CharacterIds.Count);
        foreach (string characterId in _progressionCatalog.CharacterIds)
        {
            CharacterProgressionProfileSpec profile = _progressionCatalog.GetProfile(characterId);
            characters.Add(new DemoCharacterOption(
                profile.CharacterId,
                ResolveText(profile.NameKey),
                profile.MaxLevel));
        }

        AbilitySystem abilitySystem = session.AbilitySystem;
        CharacterProgressionController progression = session.Progression;
        EquipmentLoadout loadout = session.EquipmentLoadout;
        ItemContainer bag = session.Bag;

        AttributeBreakdown hpBreakdown = GetRequiredBreakdown(abilitySystem, CharacterProgressionController.HpAttributeId);
        AttributeBreakdown maxHpBreakdown = GetRequiredBreakdown(abilitySystem, CharacterGrowthAttributeIds.MaxHp);
        AttributeBreakdown mpBreakdown = GetRequiredBreakdown(abilitySystem, CharacterProgressionController.MpAttributeId);
        AttributeBreakdown maxMpBreakdown = GetRequiredBreakdown(abilitySystem, CharacterGrowthAttributeIds.MaxMp);

        string hpName = ResolveAttributeDisplayName(CharacterProgressionController.HpAttributeId);
        string maxHpName = ResolveAttributeDisplayName(CharacterGrowthAttributeIds.MaxHp);
        string mpName = ResolveAttributeDisplayName(CharacterProgressionController.MpAttributeId);
        string maxMpName = ResolveAttributeDisplayName(CharacterGrowthAttributeIds.MaxMp);

        var vitals = new DemoVitalsViewModel(
            HpDisplayName: hpName,
            MaxHpDisplayName: maxHpName,
            MpDisplayName: mpName,
            MaxMpDisplayName: maxMpName,
            HpBreakdown: hpBreakdown,
            MaxHpBreakdown: maxHpBreakdown,
            MpBreakdown: mpBreakdown,
            MaxMpBreakdown: maxMpBreakdown,
            HpLine: string.Create(
                CultureInfo.InvariantCulture,
                $"{hpName} (HP): {DemoFormatting.FormatNumber(hpBreakdown.CurrentValue)} / {DemoFormatting.FormatNumber(maxHpBreakdown.CurrentValue)}  [{_texts.ColBase}: {DemoFormatting.FormatNumber(hpBreakdown.BaseValue)} / {DemoFormatting.FormatNumber(maxHpBreakdown.BaseValue)}]"),
            MpLine: string.Create(
                CultureInfo.InvariantCulture,
                $"{mpName} (MP): {DemoFormatting.FormatNumber(mpBreakdown.CurrentValue)} / {DemoFormatting.FormatNumber(maxMpBreakdown.CurrentValue)}  [{_texts.ColBase}: {DemoFormatting.FormatNumber(mpBreakdown.BaseValue)} / {DemoFormatting.FormatNumber(maxMpBreakdown.BaseValue)}]"));

        var growthAttributes = new List<DemoAttributeBreakdownViewModel>(CharacterProgressionController.GrowthAttributeOrder.Count);
        foreach (string attributeId in CharacterProgressionController.GrowthAttributeOrder)
        {
            growthAttributes.Add(BuildAttributeBreakdownViewModel(abilitySystem, attributeId));
        }

        IReadOnlyList<DemoGrantedAbilityViewModel> grantedAbilities = BuildGrantedAbilityViewModels(abilitySystem);
        IReadOnlyList<DemoEquipmentSlotViewModel> equipmentSlots = BuildEquipmentSlotViewModels(loadout, progression);
        IReadOnlyList<DemoEquipmentTargetSlotOption> targetSlotOptions = BuildTargetSlotOptions();
        IReadOnlyList<DemoBagSlotViewModel> bagSlots = BuildBagSlotViewModels(bag, loadout, session.SelectedTargetSlotId);

        int bagOccupied = bag.OccupiedSlotCount;
        int bagCapacity = bag.Capacity ?? session.BagCapacity;
        bool isBagFull = bagOccupied >= bagCapacity;
        string bagHeaderBase = FormatLocalized("demo.bag.header", bagOccupied, bagCapacity);
        string bagHeaderLine = isBagFull ? $"{bagHeaderBase} [{_texts.BagFullBadge}]" : bagHeaderBase;

        string statusLine = FormatLocalized(
            "demo.status.loaded_summary",
            _texts.StatusLoaded,
            _progressionCatalog.CharacterIds.Count,
            _equipmentCatalog.OrderedEquipments.Count,
            _gasCatalog.Registry.EffectCount,
            _gasCatalog.Registry.AbilityCount);

        return new DemoSessionViewModel(
            Texts: _texts,
            StatusLine: statusLine,
            Characters: Array.AsReadOnly(characters.ToArray()),
            SelectedCharacterId: progression.CharacterId,
            SelectedCharacterDisplayName: ResolveText(progression.Profile.NameKey),
            Level: progression.Level,
            MaxLevel: progression.MaxLevel,
            CurrentExp: progression.CurrentExp,
            ExpToNextLevel: progression.ExpToNextLevel,
            IsMaxLevel: progression.IsMaxLevel,
            GrowthCurveText: BuildCurrentCharacterGrowthCurveText(progression),
            Vitals: vitals,
            GrowthAttributes: Array.AsReadOnly(growthAttributes.ToArray()),
            IsExternalBuffActive: session.IsExternalBuffActive,
            GrantedAbilities: grantedAbilities,
            EquipmentSlots: equipmentSlots,
            TargetSlotOptions: targetSlotOptions,
            SelectedTargetSlotId: session.SelectedTargetSlotId,
            BagOccupiedCount: bagOccupied,
            BagCapacity: bagCapacity,
            IsBagFull: isBagFull,
            BagHeaderLine: bagHeaderLine,
            BagSlots: bagSlots,
            Snapshot: BuildSnapshotSummaryViewModel(session.SavedSnapshot, bag.Capacity ?? session.BagCapacity, session.LastRestoreComparisonLine),
            LastFeedback: session.LastFeedback,
            OperationLog: Array.AsReadOnly(session.OperationLog.ToArray()));
    }

    public SavedSnapshotMetrics ExtractSavedSnapshotMetrics(CharacterStateSnapshot snapshot, int fallbackBagCapacity)
    {
        string charName = ResolveCharacterDisplayName(snapshot.CharacterId);
        int bagOccupied = snapshot.BagSnapshot?.Slots.Count ?? 0;
        int bagCap = snapshot.BagSnapshot?.Capacity ?? fallbackBagCapacity;
        double persistedHp = snapshot.TryGetPersistedBaseValue(CharacterProgressionController.HpAttributeId, out double hpVal) ? hpVal : 0.0;
        double persistedMp = snapshot.TryGetPersistedBaseValue(CharacterProgressionController.MpAttributeId, out double mpVal) ? mpVal : 0.0;
        bool hasExternalBuff = snapshot.CountGasGrantsInCategory(RpgDemoSession.ExternalBuffCategory) > 0;
        int derivedGrants = snapshot.CountExcludedDerivedGasGrants();

        return new SavedSnapshotMetrics(
            charName,
            snapshot.Level,
            snapshot.CurrentExp,
            snapshot.EquippedSlots.Count,
            bagOccupied,
            bagCap,
            persistedHp,
            persistedMp,
            hasExternalBuff,
            derivedGrants);
    }

    public string ResolveText(string key) =>
        _database.ResolveText(key, TableDatabase.DefaultLanguage);

    public string FormatLocalized(string key, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, ResolveText(key), args);

    public string ResolveCharacterDisplayName(string characterId) =>
        _progressionCatalog.TryGetProfile(characterId, out CharacterProgressionProfileSpec? profile)
            ? ResolveText(profile.NameKey)
            : characterId;

    public string ResolveSlotDisplayName(string slotId) =>
        _equipmentLayout.TryGetSlot(slotId, out EquipmentSlotDefinition? slotDef)
            ? $"{ResolveText(slotDef.DisplayNameKey)}/{slotDef.SlotId}"
            : slotId;

    public string ResolveInventoryItemName(IInventoryItem? item)
    {
        if (item is null)
        {
            return _texts.LabelNone;
        }

        if (_itemCatalogBridge.TryGetItemSpec(item.ItemId, out ItemSpec? itemSpec))
        {
            return ResolveText(itemSpec.NameKey);
        }

        return item.ItemId.ToString();
    }

    public string FormatProgressionFailure(ProgressionOperationResult op, int maxLevel) =>
        op.FailureReason switch
        {
            ProgressionFailureReason.UnknownCharacter =>
                FormatLocalized("demo.msg.character_unknown", op.FailureDetail ?? string.Empty),
            ProgressionFailureReason.NegativeExperience =>
                FormatLocalized("demo.msg.exp_negative_rejected", op.FailureDetail ?? op.ExperienceDelta.ToString(CultureInfo.InvariantCulture)),
            ProgressionFailureReason.LevelOutOfRange =>
                FormatLocalized("demo.msg.level_out_of_range", op.FailureDetail ?? string.Empty, maxLevel),
            ProgressionFailureReason.MissingAbilityDefinition =>
                FormatLocalized("demo.msg.missing_ability_rejected", op.FailureDetail ?? string.Empty),
            ProgressionFailureReason.MissingAttributeDefinition =>
                FormatLocalized("demo.msg.missing_attribute_rejected", op.FailureDetail ?? string.Empty),
            _ => FormatLocalized("demo.msg.gas_operation_failed", op.FailureDetail ?? op.FailureReason.ToString()),
        };

    public string FormatBagEquipFailure(BagEquipOperationResult op, bool isUnequip, int currentLevel)
    {
        if (op.EquipmentFailureReason != EquipmentFailureReason.None)
        {
            string itemName = ResolveInventoryItemName(op.EquippedItem);
            string slotLabel = ResolveSlotDisplayName(op.SlotId ?? string.Empty);

            return op.EquipmentFailureReason switch
            {
                EquipmentFailureReason.UnknownSlot =>
                    FormatLocalized("demo.msg.equip_rejected_unknown_slot", op.SlotId ?? op.FailureDetail ?? string.Empty),
                EquipmentFailureReason.SlotEmpty =>
                    FormatLocalized("demo.msg.equip_rejected_slot_empty", slotLabel),
                EquipmentFailureReason.NotEquipmentItem =>
                    FormatLocalized("demo.msg.equip_rejected_not_equipment", itemName),
                EquipmentFailureReason.SlotCategoryMismatch =>
                    FormatLocalized("demo.msg.equip_rejected_category_mismatch", itemName, slotLabel),
                EquipmentFailureReason.CharacterNotAllowed =>
                    FormatLocalized(
                        "demo.msg.equip_rejected_char_not_allowed",
                        itemName,
                        FormatAllowedCharacters(op.AllowedCharacterIds ?? ReadOnlyCollection<string>.Empty)),
                EquipmentFailureReason.LevelTooLow =>
                    FormatLocalized(
                        "demo.msg.equip_rejected_level_too_low",
                        itemName,
                        op.RequiredLevel ?? 0,
                        currentLevel),
                EquipmentFailureReason.DuplicateNonStackableReference =>
                    FormatLocalized(
                        "demo.msg.equip_rejected_dup_ref",
                        itemName,
                        ResolveSlotDisplayName(op.ConflictingSlotId ?? string.Empty)),
                EquipmentFailureReason.MissingEffectDefinition =>
                    FormatLocalized("demo.msg.equip_rejected_missing_effect", op.FailureDetail ?? string.Empty),
                EquipmentFailureReason.NonInfiniteEffect =>
                    FormatLocalized("demo.msg.equip_rejected_non_infinite_effect", op.FailureDetail ?? string.Empty),
                EquipmentFailureReason.MissingAbilityDefinition =>
                    FormatLocalized("demo.msg.equip_rejected_missing_ability", op.FailureDetail ?? string.Empty),
                _ => FormatLocalized("demo.msg.equip_rejected_gas_failed", op.FailureDetail ?? op.EquipmentFailureReason.ToString()),
            };
        }

        if (op.InventoryFailureReason == InventoryFailureReason.SlotEmpty)
        {
            return FormatLocalized("demo.msg.equip_rejected_bag_slot_empty", op.BagSlotIndex ?? -1);
        }

        if (op.InventoryFailureReason == InventoryFailureReason.NoChange)
        {
            return ResolveText("demo.msg.equip_rejected_bag_no_change");
        }

        if (op.InventoryFailureReason == InventoryFailureReason.InsufficientCapacity)
        {
            string oldName = ResolveInventoryItemName(op.UnequippedItem);
            if (isUnequip)
            {
                return FormatLocalized(
                    "demo.msg.unequip_rejected_bag_full",
                    oldName,
                    ResolveSlotDisplayName(op.SlotId ?? string.Empty));
            }

            if (op.WasSwap)
            {
                return FormatLocalized("demo.msg.equip_rejected_bag_full_swap", oldName);
            }
        }

        return FormatLocalized(
            "demo.msg.equip_rejected_bag_generic",
            op.FailureDetail ?? op.InventoryFailureReason.ToString());
    }

    private DemoSnapshotSummaryViewModel BuildSnapshotSummaryViewModel(
        CharacterStateSnapshot? savedSnapshot,
        int fallbackBagCapacity,
        string? lastRestoreComparisonLine)
    {
        if (savedSnapshot is null)
        {
            return new DemoSnapshotSummaryViewModel(
                HasSnapshot: false,
                Line1: _texts.SnapshotEmptySummary,
                Line2: string.Empty,
                DerivedGasGrantCount: 0,
                LastRestoreComparisonLine: lastRestoreComparisonLine);
        }

        SavedSnapshotMetrics metrics = ExtractSavedSnapshotMetrics(savedSnapshot, fallbackBagCapacity);

        string line1 = FormatLocalized(
            "demo.snapshot.summary_line1",
            metrics.CharacterName,
            metrics.Level,
            metrics.CurrentExp,
            metrics.EquippedCount,
            _equipmentLayout.Count,
            metrics.BagOccupiedCount,
            metrics.BagCapacity);

        string line2 = FormatLocalized(
            "demo.snapshot.summary_line2",
            DemoFormatting.FormatNumber(metrics.PersistedHp),
            DemoFormatting.FormatNumber(metrics.PersistedMp),
            metrics.HasExternalBuff ? _texts.SnapshotBuffOn : _texts.SnapshotBuffOff,
            metrics.DerivedGasGrantCount);

        return new DemoSnapshotSummaryViewModel(
            HasSnapshot: true,
            Line1: line1,
            Line2: line2,
            DerivedGasGrantCount: metrics.DerivedGasGrantCount,
            LastRestoreComparisonLine: lastRestoreComparisonLine);
    }

    private IReadOnlyList<DemoEquipmentSlotViewModel> BuildEquipmentSlotViewModels(
        EquipmentLoadout loadout,
        CharacterProgressionController progression)
    {
        IReadOnlyList<IneligibleEquippedSlot> ineligibleList = loadout.GetIneligibleEquippedSlots(
            progression.CharacterId,
            progression.Level);
        var ineligibleBySlot = new Dictionary<string, IneligibleEquippedSlot>(ineligibleList.Count, StringComparer.Ordinal);
        foreach (IneligibleEquippedSlot entry in ineligibleList)
        {
            ineligibleBySlot[entry.SlotId] = entry;
        }

        var result = new List<DemoEquipmentSlotViewModel>(_equipmentLayout.Slots.Count);
        foreach (EquipmentSlotDefinition slotDef in _equipmentLayout.Slots)
        {
            string slotDisplayName = ResolveText(slotDef.DisplayNameKey);
            if (!loadout.TryGetEquipped(slotDef.SlotId, out IInventoryItem? equipped))
            {
                result.Add(new DemoEquipmentSlotViewModel(
                    SlotId: slotDef.SlotId,
                    SlotDisplayName: slotDisplayName,
                    IsOccupied: false,
                    EquippedTableItemId: null,
                    EquippedDisplayName: _texts.EquipmentEmptySlot,
                    DetailSummary: string.Empty,
                    IsIneligible: false,
                    IneligibilityNotice: null));
                continue;
            }

            string? tableItemId = _itemCatalogBridge.TryGetTableItemId(equipped.ItemId, out string? tid) ? tid : null;
            string itemDisplayName = ResolveInventoryItemName(equipped);
            string detailSummary = BuildEquipmentDetailSummary(equipped.ItemId);

            bool isIneligible = ineligibleBySlot.TryGetValue(slotDef.SlotId, out IneligibleEquippedSlot? diag);
            string? ineligibilityNotice = isIneligible && diag is not null
                ? BuildIneligibilityNotice(diag)
                : null;

            result.Add(new DemoEquipmentSlotViewModel(
                SlotId: slotDef.SlotId,
                SlotDisplayName: slotDisplayName,
                IsOccupied: true,
                EquippedTableItemId: tableItemId,
                EquippedDisplayName: itemDisplayName,
                DetailSummary: detailSummary,
                IsIneligible: isIneligible,
                IneligibilityNotice: ineligibilityNotice));
        }

        return Array.AsReadOnly(result.ToArray());
    }

    private IReadOnlyList<DemoEquipmentTargetSlotOption> BuildTargetSlotOptions()
    {
        var options = new List<DemoEquipmentTargetSlotOption>(_equipmentLayout.Slots.Count + 1)
        {
            new(null, _texts.EquipmentTargetSlotAuto),
        };

        foreach (EquipmentSlotDefinition slotDef in _equipmentLayout.Slots)
        {
            string display = string.Create(
                CultureInfo.InvariantCulture,
                $"{ResolveText(slotDef.DisplayNameKey)} [{slotDef.SlotId}]");
            options.Add(new DemoEquipmentTargetSlotOption(slotDef.SlotId, display));
        }

        return Array.AsReadOnly(options.ToArray());
    }

    private IReadOnlyList<DemoBagSlotViewModel> BuildBagSlotViewModels(
        ItemContainer bag,
        EquipmentLoadout loadout,
        string? selectedTargetSlotId)
    {
        int capacity = bag.SlotCount;
        var slots = new List<DemoBagSlotViewModel>(capacity);

        for (int i = 0; i < capacity; i++)
        {
            InventoryItemStack? cell = bag.GetSlot(i);
            if (!cell.HasValue || !cell.Value.IsValid)
            {
                slots.Add(new DemoBagSlotViewModel(
                    SlotIndex: i,
                    IsEmpty: true,
                    TableItemId: null,
                    DisplayName: _texts.BagEmptyCell,
                    Count: 0,
                    MaxStack: 0,
                    IsEquipment: false,
                    MatchedSlotId: null,
                    WillSwapTarget: false,
                    ActionButtonText: _texts.BagEquipButton,
                    DetailSummary: string.Empty));
                continue;
            }

            IInventoryItem item = cell.Value.Item;
            int count = cell.Value.Count;
            string? tableItemId = _itemCatalogBridge.TryGetTableItemId(item.ItemId, out string? tid) ? tid : null;
            string displayName = ResolveInventoryItemName(item);
            bool isEquipment = _itemCatalogBridge.TryGetEquipmentSpec(item.ItemId, out EquipmentSpec? equipSpec);
            string? matchedSlotId = null;

            if (isEquipment && equipSpec is not null)
            {
                var expectedCat = new ItemCategory(EquipmentSlotCategoryMap.GetExpectedCategoryId(equipSpec.EquipSlot));
                if (_equipmentLayout.TryFindFirstMatchingSlot([expectedCat], out EquipmentSlotDefinition? slotDef))
                {
                    matchedSlotId = slotDef.SlotId;
                }
            }

            string? effectiveTargetSlot = selectedTargetSlotId ?? matchedSlotId;
            bool willSwap = !string.IsNullOrWhiteSpace(effectiveTargetSlot) &&
                loadout.TryGetEquipped(effectiveTargetSlot, out _);

            string stackTag = item.MaxStack > 1
                ? FormatLocalized("demo.bag.stackable_tag", item.MaxStack)
                : _texts.BagUniqueTag;

            string detailSummary = isEquipment && equipSpec is not null
                ? BuildBagEquipmentTagLine(equipSpec, stackTag)
                : $"{stackTag} | {_texts.BagNonEquipTag}";

            slots.Add(new DemoBagSlotViewModel(
                SlotIndex: i,
                IsEmpty: false,
                TableItemId: tableItemId,
                DisplayName: displayName,
                Count: count,
                MaxStack: item.MaxStack,
                IsEquipment: isEquipment,
                MatchedSlotId: matchedSlotId,
                WillSwapTarget: willSwap,
                ActionButtonText: willSwap ? _texts.BagSwapButton : _texts.BagEquipButton,
                DetailSummary: detailSummary));
        }

        return Array.AsReadOnly(slots.ToArray());
    }

    private string BuildBagEquipmentTagLine(EquipmentSpec spec, string stackTag)
    {
        string slotName = ResolveText(EquipmentSlotCategoryMap.GetSlotDisplayNameKey(spec.EquipSlot));
        var parts = new List<string>(4) { slotName, stackTag };

        if (spec.MinLevel > 1)
        {
            parts.Add(FormatLocalized("demo.equipment.ineligible_level", spec.MinLevel));
        }

        if (spec.AllowedCharacterIds.Count > 0)
        {
            string allowedNames = FormatAllowedCharacters(spec.AllowedCharacterIds);
            parts.Add(FormatLocalized("demo.equipment.ineligible_char", allowedNames));
        }

        if (spec.AbilityIds.Count > 0)
        {
            string abilityNames = string.Join(", ", spec.AbilityIds.Select(ResolveAbilityName));
            parts.Add($"+{abilityNames}");
        }

        return string.Join(" | ", parts);
    }

    private string BuildEquipmentDetailSummary(ItemId itemId)
    {
        if (!_itemCatalogBridge.TryGetEquipmentSpec(itemId, out EquipmentSpec? spec))
        {
            return string.Empty;
        }

        var parts = new List<string>(3);
        if (spec.EffectIds.Count > 0)
        {
            parts.Add(string.Join(", ", spec.EffectIds.Select(ResolveEffectName)));
        }

        if (spec.AbilityIds.Count > 0)
        {
            parts.Add("+" + string.Join(", ", spec.AbilityIds.Select(ResolveAbilityName)));
        }

        if (spec.MinLevel > 1)
        {
            parts.Add(FormatLocalized("demo.equipment.ineligible_level", spec.MinLevel));
        }

        if (spec.AllowedCharacterIds.Count > 0)
        {
            parts.Add(FormatLocalized("demo.equipment.ineligible_char", FormatAllowedCharacters(spec.AllowedCharacterIds)));
        }

        return string.Join(" | ", parts);
    }

    private string BuildIneligibilityNotice(IneligibleEquippedSlot diag)
    {
        var reasons = new List<string>(2);
        if (diag.LevelTooLow)
        {
            reasons.Add(FormatLocalized("demo.equipment.ineligible_level", diag.EquipmentSpec.MinLevel));
        }

        if (diag.CharacterNotAllowed)
        {
            reasons.Add(FormatLocalized("demo.equipment.ineligible_char", FormatAllowedCharacters(diag.EquipmentSpec.AllowedCharacterIds)));
        }

        return $"{_texts.EquipmentIneligibleBadge}: {string.Join(" / ", reasons)}";
    }

    private DemoAttributeBreakdownViewModel BuildAttributeBreakdownViewModel(AbilitySystem abilitySystem, string attributeId)
    {
        AttributeBreakdown breakdown = GetRequiredBreakdown(abilitySystem, attributeId);
        string displayName = ResolveAttributeDisplayName(attributeId);

        var modifiers = new List<DemoAttributeModifierItem>(breakdown.Modifiers.Count);
        foreach (ActiveAttributeModifier active in breakdown.Modifiers)
        {
            string opLabel = active.Modifier.Operation switch
            {
                AttributeModifierOp.Add => _texts.ColAdd,
                AttributeModifierOp.Multiply => _texts.ColMul,
                AttributeModifierOp.Override => _texts.ColOverride,
                _ => active.Modifier.Operation.ToString(),
            };
            string formattedOp = DemoFormatting.FormatModifierOperation(active.Modifier);
            string line = FormatLocalized(
                "demo.attributes.modifier_line",
                _texts.ColSource,
                active.Source.ToString(),
                opLabel,
                formattedOp,
                active.Handle.Value);

            modifiers.Add(new DemoAttributeModifierItem(
                active.Handle,
                active.Source,
                active.Modifier.Operation,
                active.Modifier.Magnitude,
                active.Modifier.Priority,
                line));
        }

        string overridePart = breakdown.HasOverride && breakdown.WinningOverride.HasValue
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" | {_texts.ColOverride}={DemoFormatting.FormatNumber(breakdown.WinningOverride.Value.Modifier.Magnitude)}")
            : string.Empty;

        string summaryLine = string.Create(
            CultureInfo.InvariantCulture,
            $"{displayName} [{attributeId}]  {_texts.ColBase}={DemoFormatting.FormatNumber(breakdown.BaseValue)}  {_texts.ColAdd}={DemoFormatting.FormatSignedNumber(breakdown.AddSum)}  {_texts.ColMul}={DemoFormatting.FormatPercent(breakdown.MultiplySum)}{overridePart}  ->  {_texts.ColFinal}={DemoFormatting.FormatNumber(breakdown.CurrentValue)}");

        return new DemoAttributeBreakdownViewModel(
            attributeId,
            displayName,
            breakdown,
            summaryLine,
            Array.AsReadOnly(modifiers.ToArray()));
    }

    private IReadOnlyList<DemoGrantedAbilityViewModel> BuildGrantedAbilityViewModels(AbilitySystem abilitySystem)
    {
        IReadOnlyList<AbilityDefinition> deduplicated = abilitySystem.Abilities.GetGrantedAbilities();
        var items = new List<DemoGrantedAbilityViewModel>(deduplicated.Count);

        foreach (AbilityDefinition ability in deduplicated)
        {
            string displayName = ResolveAbilityName(ability.AbilityId);
            string description = ResolveAbilityDescription(ability.AbilityId);
            IReadOnlyList<AbilityGrantRecord> grants = abilitySystem.Abilities.GetAbilityGrants(ability.AbilityId);

            var grantItems = new List<DemoAbilityGrantSourceItem>(grants.Count);
            foreach (AbilityGrantRecord grant in grants)
            {
                string categoryPart = string.IsNullOrEmpty(grant.Source.Category)
                    ? _texts.LabelNone
                    : grant.Source.Category;
                string formatted = FormatLocalized(
                    "demo.attributes.ability_grant_line",
                    _texts.ColSource,
                    categoryPart,
                    grant.Source.Id,
                    grant.Handle.Value);
                grantItems.Add(new DemoAbilityGrantSourceItem(grant.Handle, grant.Source, formatted));
            }

            string header = string.Create(
                CultureInfo.InvariantCulture,
                $"{displayName} [{ability.AbilityId}]  ({_texts.AbilityGrantsCountLabel}: {grantItems.Count})");

            items.Add(new DemoGrantedAbilityViewModel(
                ability.AbilityId,
                displayName,
                description,
                header,
                Array.AsReadOnly(grantItems.ToArray())));
        }

        return Array.AsReadOnly(items.ToArray());
    }

    private string BuildCurrentCharacterGrowthCurveText(CharacterProgressionController progression)
    {
        var sb = new StringBuilder();
        foreach (CharacterGrowthSpec row in progression.Profile.Levels)
        {
            string marker = row.Level == progression.Level ? ">> " : "   ";
            string unlocks = row.UnlockAbilityIds.Count == 0
                ? _texts.LabelNone
                : string.Join(", ", row.UnlockAbilityIds.Select(ResolveAbilityName));

            sb.AppendLine(FormatLocalized(
                "demo.progression.curve_row",
                marker,
                row.Level,
                row.ExpToNext,
                row.MaxHp,
                row.MaxMp,
                row.Attack,
                row.MagicPower,
                row.Defense,
                row.Dexterity,
                row.FleeRate,
                unlocks));
        }

        return sb.ToString().TrimEnd();
    }

    private static AttributeBreakdown GetRequiredBreakdown(AbilitySystem abilitySystem, string attributeId)
    {
        AttributeBreakdownResult res = abilitySystem.Attributes.GetBreakdown(attributeId);
        if (res.IsFailure || res.Breakdown is null)
        {
            throw new InvalidOperationException(
                $"Failed to read GAS breakdown for attribute '{attributeId}': {res.Message}");
        }

        return res.Breakdown;
    }

    private string ResolveAttributeDisplayName(string attributeId) =>
        AttributeDisplayNameKeys.TryGetValue(attributeId, out string? key)
            ? ResolveText(key)
            : attributeId;

    private string ResolveAbilityName(string abilityId) =>
        _gasCatalog.AbilityMetadata.TryGetValue(abilityId, out GasAbilityMetadata? meta)
            ? ResolveText(meta.NameKey)
            : abilityId;

    private string ResolveAbilityDescription(string abilityId) =>
        _gasCatalog.AbilityMetadata.TryGetValue(abilityId, out GasAbilityMetadata? meta)
            ? ResolveText(meta.DescKey)
            : string.Empty;

    private string ResolveEffectName(string effectId) =>
        _gasCatalog.EffectMetadata.TryGetValue(effectId, out GasEffectMetadata? meta)
            ? ResolveText(meta.NameKey)
            : effectId;

    private string FormatAllowedCharacters(IReadOnlyList<string> characterIds) =>
        characterIds.Count == 0
            ? _texts.LabelUniversal
            : string.Join(", ", characterIds.Select(id =>
                _progressionCatalog.TryGetProfile(id, out CharacterProgressionProfileSpec? profile)
                    ? ResolveText(profile.NameKey)
                    : id));
}
