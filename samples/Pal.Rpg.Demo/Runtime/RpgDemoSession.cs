using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>
/// Pure C# non-Node session coordinator for <c>Pal.Rpg.Demo</c>.
/// Owns loaded <see cref="TableDatabase"/>, <see cref="Pal.Gameplay.GAS.AbilitySystem"/>,
/// <see cref="CharacterProgressionController"/>, <see cref="EquipmentLoadout"/> (Layer 1),
/// finite-capacity <see cref="ItemContainer"/> bag, <see cref="InventoryEquipmentCoordinator"/> (Layer 2),
/// external buff toggle, vital simulation helpers, 1-click acceptance presets, and read-only view-model projection.
/// Structured so #870 (Atomic Save/Restore) composes directly onto this session.
/// </summary>
public sealed class RpgDemoSession
{
    public const string ExternalBuffCategory = "ExternalBuff";
    public const double DefaultDamageAmount = 35.0;
    public const int DefaultBagCapacity = 6;
    private const int MaxOperationLogEntries = 200;

    public static readonly ContainerId DefaultBagContainerId = new("demo_bag");
    public static readonly GrantSource ExternalBuffSource = new("buff:demo_focus", ExternalBuffCategory);

    public static readonly IReadOnlyList<AttributeModifier> ExternalBuffModifiers = Array.AsReadOnly(
    [
        new AttributeModifier(CharacterGrowthAttributeIds.Attack, AttributeModifierOp.Add, 10.0),
        new AttributeModifier(CharacterGrowthAttributeIds.Attack, AttributeModifierOp.Multiply, 0.20),
        new AttributeModifier(CharacterGrowthAttributeIds.Defense, AttributeModifierOp.Add, 6.0),
        new AttributeModifier(CharacterGrowthAttributeIds.MagicPower, AttributeModifierOp.Add, 8.0),
    ]);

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

    private readonly AbilitySystemDefinition _characterAbilitySystemDefinition;
    private readonly List<string> _operationLog = [];
    private readonly string _equipmentCatalogSummaryText;

    private AbilitySystem _abilitySystem;
    private CharacterProgressionController _progression;
    private EquipmentLoadout _equipmentLoadout;
    private ItemContainer _bag;
    private InventoryEquipmentCoordinator _equipmentCoordinator;
    private string? _selectedTargetSlotId;
    private CharacterStateSnapshot? _savedSnapshot;
    private string? _lastRestoreComparisonLine;
    private DemoActionResult _lastFeedback;

    public RpgDemoSession(
        TableDatabase database,
        string? initialCharacterId = null,
        EquipmentSlotLayout? equipmentLayout = null,
        int bagCapacity = DefaultBagCapacity)
    {
        Database = database ?? throw new ArgumentNullException(nameof(database));
        if (bagCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bagCapacity), bagCapacity, "Bag capacity must be at least 1.");
        }

        GasCatalog = database.ToGasSpec();
        ProgressionCatalog = database.ToCharacterProgressionCatalog();
        EquipmentCatalog = database.ToEquipmentCatalog();
        ItemCatalogBridge = DemoItemCatalogBridge.FromDatabase(database, EquipmentCatalog);
        EquipmentLayout = equipmentLayout ?? PalEquipmentSlots.StandardSixSlots;
        BagCapacity = bagCapacity;
        Texts = DemoUiTexts.FromDatabase(database);

        if (ProgressionCatalog.CharacterIds.Count == 0)
        {
            throw new InvalidOperationException("Character progression catalog contains no characters.");
        }

        _characterAbilitySystemDefinition = GasCatalog.CreateAbilitySystemDefinition(
            CharacterProgressionController.RpgCharacterAttributeSetId);

        _equipmentCatalogSummaryText = DemoCatalogSummaryBuilder.Build(database).EquipmentsSummaryText;

        string targetCharacterId = string.IsNullOrWhiteSpace(initialCharacterId)
            ? ProgressionCatalog.CharacterIds[0]
            : initialCharacterId;

        if (!TrySpawnCharacterSession(
                targetCharacterId,
                out AbilitySystem? newSystem,
                out CharacterProgressionController? newProgression,
                out EquipmentLoadout? newLoadout,
                out ItemContainer? newBag,
                out InventoryEquipmentCoordinator? newCoordinator,
                out string errorMessage))
        {
            throw new InvalidOperationException(errorMessage);
        }

        _abilitySystem = newSystem!;
        _progression = newProgression!;
        _equipmentLoadout = newLoadout!;
        _bag = newBag!;
        _equipmentCoordinator = newCoordinator!;
        PopulateStarterBag(_bag, _progression.CharacterId);

        _lastFeedback = new DemoActionResult(true, Texts.ReadyFeedback);
        AppendLog(_lastFeedback);
    }

    public TableDatabase Database { get; }

    public GasCatalogSpec GasCatalog { get; }

    public CharacterProgressionCatalogSpec ProgressionCatalog { get; }

    public EquipmentCatalogSpec EquipmentCatalog { get; }

    public DemoItemCatalogBridge ItemCatalogBridge { get; }

    public EquipmentSlotLayout EquipmentLayout { get; }

    public int BagCapacity { get; }

    public DemoUiTexts Texts { get; }

    public AbilitySystem AbilitySystem => _abilitySystem;

    public CharacterProgressionController Progression => _progression;

    public EquipmentLoadout EquipmentLoadout => _equipmentLoadout;

    public ItemContainer Bag => _bag;

    public InventoryEquipmentCoordinator EquipmentCoordinator => _equipmentCoordinator;

    public string? SelectedTargetSlotId => _selectedTargetSlotId;

    public CharacterStateSnapshot? SavedSnapshot => _savedSnapshot;

    public bool IsExternalBuffActive =>
        _abilitySystem.Attributes.GetModifiersBySource(ExternalBuffSource).Count > 0;

    public DemoActionResult LastFeedback => _lastFeedback;

    public IReadOnlyList<string> OperationLog => _operationLog;

    public void SetSelectedTargetSlot(string? slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId))
        {
            _selectedTargetSlotId = null;
            return;
        }

        if (EquipmentLayout.ContainsSlot(slotId))
        {
            _selectedTargetSlotId = slotId;
        }
    }

    public DemoActionResult SelectCharacter(string characterId)
    {
        if (!TrySpawnCharacterSession(
                characterId,
                out AbilitySystem? newSystem,
                out CharacterProgressionController? newProgression,
                out EquipmentLoadout? newLoadout,
                out ItemContainer? newBag,
                out InventoryEquipmentCoordinator? newCoordinator,
                out string errorMessage))
        {
            return RecordResult(false, errorMessage);
        }

        _abilitySystem = newSystem!;
        _progression = newProgression!;
        _equipmentLoadout = newLoadout!;
        _bag = newBag!;
        _equipmentCoordinator = newCoordinator!;
        PopulateStarterBag(_bag, _progression.CharacterId);

        string displayName = ResolveText(_progression.Profile.NameKey);
        string message = FormatLocalized(
            "demo.msg.character_switched",
            displayName,
            _progression.Level,
            _progression.MaxLevel,
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp)));

        return RecordResult(true, message);
    }

    public DemoActionResult AddExperience(int delta)
    {
        ProgressionOperationResult op = _progression.AddExperience(delta);
        if (op.IsFailure)
        {
            return RecordResult(false, FormatProgressionFailure(op));
        }

        if (delta == 0)
        {
            return RecordResult(
                true,
                FormatLocalized("demo.msg.exp_zero_noop", op.NewLevel, op.NewExp, _progression.ExpToNextLevel));
        }

        if (op.PreviousLevel == _progression.MaxLevel && op.WasCappedAtMaxLevel)
        {
            return RecordResult(
                true,
                FormatLocalized("demo.msg.exp_already_max", op.NewLevel, delta));
        }

        if (op.WasCappedAtMaxLevel)
        {
            return RecordResult(
                true,
                FormatLocalized(
                    "demo.msg.exp_added_max_capped",
                    delta,
                    op.PreviousLevel,
                    op.NewLevel,
                    op.GrantedAbilityIds.Count));
        }

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.exp_added",
                delta,
                op.PreviousLevel,
                op.PreviousExp,
                op.NewLevel,
                op.NewExp,
                _progression.ExpToNextLevel,
                op.GrantedAbilityIds.Count));
    }

    public DemoActionResult AddExperienceFromInput(string? rawInput)
    {
        string trimmed = (rawInput ?? string.Empty).Trim();
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delta))
        {
            return RecordResult(false, FormatLocalized("demo.msg.exp_invalid_input", trimmed));
        }

        return AddExperience(delta);
    }

    public DemoActionResult SetLevel(int targetLevel)
    {
        ProgressionOperationResult op = _progression.SetLevel(targetLevel);
        if (op.IsFailure)
        {
            return RecordResult(false, FormatProgressionFailure(op));
        }

        IReadOnlyList<IneligibleEquippedSlot> ineligible = _equipmentLoadout.GetIneligibleEquippedSlots(
            _progression.CharacterId,
            _progression.Level);

        if (ineligible.Count > 0)
        {
            return RecordResult(
                true,
                FormatLocalized(
                    "demo.msg.level_set_with_ineligible",
                    op.NewLevel,
                    op.PreviousLevel,
                    op.GrantedAbilityIds.Count,
                    op.RevokedAbilityIds.Count,
                    ineligible.Count));
        }

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.level_set",
                op.NewLevel,
                op.PreviousLevel,
                op.GrantedAbilityIds.Count,
                op.RevokedAbilityIds.Count));
    }

    public DemoActionResult SetLevelFromInput(string? rawInput)
    {
        string trimmed = (rawInput ?? string.Empty).Trim();
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int targetLevel))
        {
            return RecordResult(false, FormatLocalized("demo.msg.level_invalid_input", trimmed));
        }

        return SetLevel(targetLevel);
    }

    public DemoActionResult SimulateDamageHp(double amount = DefaultDamageAmount)
    {
        if (!double.IsFinite(amount) || amount <= 0)
        {
            return RecordResult(false, FormatLocalized("demo.msg.hp_damage_invalid", DemoFormatting.FormatNumber(amount)));
        }

        double previousHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        double maxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double nextHp = Math.Max(0.0, previousHp - amount);

        GasResult setResult = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, nextHp);
        if (setResult.IsFailure)
        {
            return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", setResult.Message));
        }

        double actualHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.hp_damaged",
                DemoFormatting.FormatNumber(amount),
                DemoFormatting.FormatNumber(previousHp),
                DemoFormatting.FormatNumber(actualHp),
                DemoFormatting.FormatNumber(maxHp)));
    }

    public DemoActionResult RestoreFullVitals()
    {
        double maxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double maxMp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp);

        using (_abilitySystem.BeginBatch())
        {
            GasResult hpRes = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, maxHp);
            if (hpRes.IsFailure)
            {
                return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", hpRes.Message));
            }

            GasResult mpRes = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, maxMp);
            if (mpRes.IsFailure)
            {
                return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", mpRes.Message));
            }
        }

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.vitals_restored",
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
                DemoFormatting.FormatNumber(maxHp),
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId)),
                DemoFormatting.FormatNumber(maxMp)));
    }

    public DemoActionResult SetExternalBuffEnabled(bool enabled)
    {
        bool currentlyActive = IsExternalBuffActive;
        if (enabled == currentlyActive)
        {
            return RecordResult(
                true,
                ResolveText(enabled ? "demo.msg.external_buff_on" : "demo.msg.external_buff_off"));
        }

        if (enabled)
        {
            var addedHandles = new List<GrantHandle>(ExternalBuffModifiers.Count);
            using (_abilitySystem.BeginBatch())
            {
                foreach (AttributeModifier modifier in ExternalBuffModifiers)
                {
                    GrantResult grant = _abilitySystem.Attributes.AddModifier(modifier, ExternalBuffSource);
                    if (grant.IsFailure)
                    {
                        for (int i = addedHandles.Count - 1; i >= 0; i--)
                        {
                            _ = _abilitySystem.Revoke(addedHandles[i]);
                        }

                        return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", grant.Message));
                    }

                    addedHandles.Add(grant.Handle);
                }
            }

            return RecordResult(true, ResolveText("demo.msg.external_buff_on"));
        }

        AbilitySystemRevocationResult revoke = _abilitySystem.RevokeBySource(ExternalBuffSource);
        if (revoke.IsFailure)
        {
            return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", revoke.Message));
        }

        return RecordResult(true, ResolveText("demo.msg.external_buff_off"));
    }

    public DemoActionResult EquipFromBag(int bagSlotIndex, string? explicitTargetSlotId = null)
    {
        string? targetSlot = explicitTargetSlotId ?? _selectedTargetSlotId;
        BagEquipOperationResult op = string.IsNullOrWhiteSpace(targetSlot)
            ? _equipmentCoordinator.EquipFromBagAutoSlot(bagSlotIndex, _progression.CharacterId, _progression.Level)
            : _equipmentCoordinator.EquipFromBag(bagSlotIndex, targetSlot, _progression.CharacterId, _progression.Level);

        if (op.IsFailure)
        {
            return RecordResult(false, FormatBagEquipFailure(op, isUnequip: false));
        }

        string equippedName = ResolveInventoryItemName(op.EquippedItem);
        string slotLabel = ResolveSlotDisplayName(op.SlotId ?? string.Empty);

        if (op.WasSwap)
        {
            string oldName = ResolveInventoryItemName(op.UnequippedItem);
            return RecordResult(
                true,
                FormatLocalized(
                    "demo.msg.equip_swap_success",
                    equippedName,
                    slotLabel,
                    oldName,
                    op.AppliedEffectIds.Count,
                    op.GrantedAbilityIds.Count));
        }

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.equip_success",
                equippedName,
                slotLabel,
                op.AppliedEffectIds.Count,
                op.GrantedAbilityIds.Count));
    }

    public DemoActionResult UnequipToBag(string slotId)
    {
        BagEquipOperationResult op = _equipmentCoordinator.UnequipToBag(slotId);
        if (op.IsFailure)
        {
            return RecordResult(false, FormatBagEquipFailure(op, isUnequip: true));
        }

        string oldName = ResolveInventoryItemName(op.UnequippedItem);
        string slotLabel = ResolveSlotDisplayName(slotId);
        return RecordResult(
            true,
            FormatLocalized("demo.msg.unequip_success", oldName, slotLabel));
    }

    /// <summary>
    /// Preset 1: Dual equipment granting the same ability (<c>ability_ward_aura</c>) across
    /// <c>Hand</c> (<c>equip_hand_iron_sword</c>) and <c>Wear</c> (<c>equip_wear_ward_pendant</c>).
    /// </summary>
    public DemoActionResult ApplyPresetDualSameAbility()
    {
        if (!ResetCharacterForPreset("hero_xiaoyao", level: 1, out string error))
        {
            return RecordResult(false, error);
        }

        _selectedTargetSlotId = null;
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Hand,
            ItemCatalogBridge.CreateItemInstance("equip_hand_iron_sword"),
            _progression.CharacterId,
            _progression.Level);
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            ItemCatalogBridge.CreateItemInstance("equip_wear_ward_pendant"),
            _progression.CharacterId,
            _progression.Level);

        AddBagItemIfKnown(_bag, "equip_body_vital_armor", 1);
        AddBagItemIfKnown(_bag, "equip_head_circlet", 1);
        AddBagItemIfKnown(_bag, "equip_wear_lucky_charm", 2);

        return RecordResult(true, ResolveText("demo.msg.preset_dual_ability_applied"));
    }

    /// <summary>
    /// Preset 2: 100% full finite-capacity bag with occupied equipment slots so users can test
    /// both full-bag in-place swap (succeeds) and full-bag unequip (rejected with zero loss).
    /// </summary>
    public DemoActionResult ApplyPresetFullBagSwap()
    {
        if (!ResetCharacterForPreset("hero_xiaoyao", level: 3, out string error))
        {
            return RecordResult(false, error);
        }

        _selectedTargetSlotId = null;
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            ItemCatalogBridge.CreateItemInstance("equip_wear_ward_pendant"),
            _progression.CharacterId,
            _progression.Level);
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Hand,
            ItemCatalogBridge.CreateItemInstance("equip_hand_iron_sword"),
            _progression.CharacterId,
            _progression.Level);

        string[] fullBagItems =
        [
            "equip_wear_lucky_charm",
            "equip_head_circlet",
            "equip_body_vital_armor",
            "equip_shoulder_cloak",
            "equip_feet_wind_boots",
            "item_healing_herb",
        ];

        for (int i = 0; i < BagCapacity; i++)
        {
            string tableId = i < fullBagItems.Length ? fullBagItems[i] : "equip_head_circlet";
            int count = string.Equals(tableId, "item_healing_herb", StringComparison.Ordinal) ? 5 : 1;
            AddBagItemToExactSlot(_bag, i, tableId, count);
        }

        return RecordResult(true, ResolveText("demo.msg.preset_full_bag_swap_applied"));
    }

    /// <summary>
    /// Preset 3: Stackable equipment (<c>equip_wear_lucky_charm</c>, <c>MaxStack &gt; 1</c>, x3)
    /// with 1 open bag slot to verify split-1 swap succeeds and moves the old equipped item into the open slot.
    /// </summary>
    public DemoActionResult ApplyPresetStackableEquipment()
    {
        if (!ResetCharacterForPreset("hero_xiaoyao", level: 1, out string error))
        {
            return RecordResult(false, error);
        }

        _selectedTargetSlotId = null;
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            ItemCatalogBridge.CreateItemInstance("equip_wear_ward_pendant"),
            _progression.CharacterId,
            _progression.Level);

        AddBagItemToExactSlot(_bag, 0, "equip_wear_lucky_charm", 3);
        int fillLimit = Math.Max(1, BagCapacity - 1);
        string[] fillers =
        [
            "equip_head_circlet",
            "equip_body_vital_armor",
            "equip_shoulder_cloak",
            "item_healing_herb",
        ];
        for (int i = 1; i < fillLimit; i++)
        {
            string tableId = fillers[(i - 1) % fillers.Length];
            int count = string.Equals(tableId, "item_healing_herb", StringComparison.Ordinal) ? 5 : 1;
            AddBagItemToExactSlot(_bag, i, tableId, count);
        }

        return RecordResult(true, ResolveText("demo.msg.preset_stackable_applied"));
    }

    /// <summary>
    /// Preset 3b: 100% full bag containing a multi-count stackable equipment (<c>equip_wear_lucky_charm</c> x3)
    /// while <c>Wear</c> holds a non-stackable item (<c>equip_wear_ward_pendant</c>), allowing 1-click verification
    /// of atomic rejection when split-1 cannot return the old item to a full bag.
    /// </summary>
    public DemoActionResult ApplyPresetStackableFullBagRejection()
    {
        if (!ResetCharacterForPreset("hero_xiaoyao", level: 1, out string error))
        {
            return RecordResult(false, error);
        }

        _selectedTargetSlotId = null;
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            ItemCatalogBridge.CreateItemInstance("equip_wear_ward_pendant"),
            _progression.CharacterId,
            _progression.Level);

        AddBagItemToExactSlot(_bag, 0, "equip_wear_lucky_charm", 3);
        string[] fillers =
        [
            "equip_head_circlet",
            "equip_body_vital_armor",
            "equip_shoulder_cloak",
            "equip_hand_iron_sword",
            "item_healing_herb",
        ];
        for (int i = 1; i < BagCapacity; i++)
        {
            string tableId = fillers[(i - 1) % fillers.Length];
            int count = string.Equals(tableId, "item_healing_herb", StringComparison.Ordinal) ? 5 : 1;
            AddBagItemToExactSlot(_bag, i, tableId, count);
        }

        return RecordResult(true, ResolveText("demo.msg.preset_stackable_full_applied"));
    }

    /// <summary>
    /// Preset 4: Character-restricted (<c>equip_hand_spirit_staff</c>: <c>hero_linger</c> + Lv.3)
    /// and level-restricted (<c>equip_feet_wind_boots</c>: Lv.2) equipment ready for eligibility rejection
    /// and level-down ineligibility highlighting verification.
    /// </summary>
    public DemoActionResult ApplyPresetEligibilityAndDowngrade()
    {
        if (!ResetCharacterForPreset("hero_xiaoyao", level: 1, out string error))
        {
            return RecordResult(false, error);
        }

        _selectedTargetSlotId = null;
        AddBagItemToExactSlot(_bag, 0, "equip_hand_spirit_staff", 1);
        AddBagItemToExactSlot(_bag, 1, "equip_feet_wind_boots", 1);
        AddBagItemToExactSlot(_bag, 2, "equip_head_circlet", 1);
        AddBagItemToExactSlot(_bag, 3, "equip_hand_iron_sword", 1);

        return RecordResult(true, ResolveText("demo.msg.preset_eligibility_applied"));
    }

    /// <summary>
    /// Runs a live Layer 1 probe on a custom dual-wear <see cref="EquipmentSlotLayout"/> (<c>WearA</c>, <c>WearB</c>)
    /// to verify that equipping the exact same non-stackable <see cref="IInventoryItem"/> reference across two slots
    /// is rejected with <see cref="EquipmentFailureReason.DuplicateNonStackableReference"/> and zero GAS mutation.
    /// </summary>
    public DemoActionResult RunDuplicateNonStackableReferenceProbe()
    {
        var wearCategory = new ItemCategory(EquipmentSlotCategoryMap.GetExpectedCategoryId(
            Pal.Gameplay.TableData.Generated.rpg.EquipSlot.Wear));
        var dualWearLayout = new EquipmentSlotLayout(
        [
            new EquipmentSlotDefinition("WearA", "equip_slot.wear.name", [wearCategory]),
            new EquipmentSlotDefinition("WearB", "equip_slot.wear.name", [wearCategory]),
        ]);

        var probeSystem = new AbilitySystem("probe_dup_ref", _characterAbilitySystemDefinition);
        var probeLoadout = new EquipmentLoadout(dualWearLayout, ItemCatalogBridge, probeSystem);
        IInventoryItem uniquePendant = ItemCatalogBridge.CreateItemInstance("equip_wear_ward_pendant");

        EquipmentOperationResult firstEquip = probeLoadout.Equip(
            "WearA",
            uniquePendant,
            _progression.CharacterId,
            _progression.Level);
        if (firstEquip.IsFailure)
        {
            return RecordResult(false, FormatLocalized("demo.msg.equip_rejected_gas_failed", firstEquip.FailureReason.ToString()));
        }

        int grantsBefore = probeSystem.ActiveGrantCount;
        EquipmentOperationResult duplicateAttempt = probeLoadout.Equip(
            "WearB",
            uniquePendant,
            _progression.CharacterId,
            _progression.Level);
        int grantsAfter = probeSystem.ActiveGrantCount;

        if (duplicateAttempt.IsFailure &&
            duplicateAttempt.FailureReason == EquipmentFailureReason.DuplicateNonStackableReference &&
            grantsBefore == grantsAfter &&
            probeLoadout.GetEquipped("WearB") is null &&
            ReferenceEquals(probeLoadout.GetEquipped("WearA"), uniquePendant))
        {
            string itemName = ResolveInventoryItemName(uniquePendant);
            return RecordResult(
                true,
                FormatLocalized(
                    "demo.msg.dup_ref_probe_passed",
                    itemName,
                    duplicateAttempt.FailureReason.ToString(),
                    grantsAfter));
        }

        return RecordResult(
            false,
            FormatLocalized("demo.msg.equip_rejected_gas_failed", duplicateAttempt.FailureReason.ToString()));
    }

    /// <summary>
    /// Preset 5 (#870): High-HP dynamic <c>MaxHP</c> round-trip acceptance setup.
    /// Equips <c>equip_body_vital_armor</c> (+80 MaxHP), <c>equip_hand_iron_sword</c> (+ward_aura),
    /// and <c>equip_wear_ward_pendant</c> (+25 MaxHP, +ward_aura) on <c>hero_xiaoyao</c> Lv.2 (EXP 60),
    /// sets current <c>HP</c> strictly above bare <c>MaxHP</c> and below equipped <c>MaxHP</c>,
    /// enables <c>ExternalBuff</c>, and populates a sparse bag (4/6).
    /// </summary>
    public DemoActionResult ApplyPresetDynamicMaxHpRoundTrip()
    {
        if (!ResetCharacterForPreset("hero_xiaoyao", level: 2, out string error))
        {
            return RecordResult(false, error);
        }

        _selectedTargetSlotId = null;
        _ = _progression.AddExperience(60);

        double bareMaxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);

        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Body,
            ItemCatalogBridge.CreateItemInstance("equip_body_vital_armor"),
            _progression.CharacterId,
            _progression.Level);
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Hand,
            ItemCatalogBridge.CreateItemInstance("equip_hand_iron_sword"),
            _progression.CharacterId,
            _progression.Level);
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Wear,
            ItemCatalogBridge.CreateItemInstance("equip_wear_ward_pendant"),
            _progression.CharacterId,
            _progression.Level);

        double equippedMaxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double targetHighHp = Math.Floor((bareMaxHp + equippedMaxHp) * 0.5);
        double targetMp = Math.Max(10.0, Math.Floor(GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp) * 0.7));

        using (_abilitySystem.BeginBatch())
        {
            _ = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, targetHighHp);
            _ = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, targetMp);
        }

        ApplyExternalBuffDirect(enabled: true);

        AddBagItemToExactSlot(_bag, 0, "equip_head_circlet", 1);
        AddBagItemToExactSlot(_bag, 1, "equip_shoulder_cloak", 1);
        AddBagItemToExactSlot(_bag, 2, "equip_wear_lucky_charm", 3);
        if (BagCapacity > 4)
        {
            AddBagItemToExactSlot(_bag, 4, "item_healing_herb", 4);
        }
        else if (BagCapacity > 3)
        {
            AddBagItemToExactSlot(_bag, 3, "item_healing_herb", 4);
        }

        string charName = ResolveText(_progression.Profile.NameKey);
        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.preset_high_hp_applied",
                charName,
                _progression.Level,
                _progression.CurrentExp,
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
                DemoFormatting.FormatNumber(bareMaxHp),
                DemoFormatting.FormatNumber(equippedMaxHp),
                _bag.OccupiedSlotCount,
                _bag.Capacity ?? BagCapacity));
    }

    /// <summary>
    /// Exports an immutable pure-memory <see cref="CharacterStateSnapshot"/> covering progression,
    /// equipped slots, bag container, and non-derived GAS runtime state (excluding <c>Equipment</c> and <c>Progression</c>).
    /// </summary>
    public DemoActionResult ExportSnapshot()
    {
        CharacterStateSnapshot snapshot = CharacterStateSnapshotOrchestrator.Export(
            _progression,
            _equipmentLoadout,
            _abilitySystem,
            _bag);

        _savedSnapshot = snapshot;
        _lastRestoreComparisonLine = null;

        string charName = ResolveCharacterDisplayName(snapshot.CharacterId);
        int bagOccupied = snapshot.BagSnapshot?.Slots.Count ?? 0;
        int bagCap = snapshot.BagSnapshot?.Capacity ?? (_bag.Capacity ?? BagCapacity);
        double persistedHp = snapshot.TryGetPersistedBaseValue(CharacterProgressionController.HpAttributeId, out double hpVal) ? hpVal : 0.0;
        double persistedMp = snapshot.TryGetPersistedBaseValue(CharacterProgressionController.MpAttributeId, out double mpVal) ? mpVal : 0.0;
        bool hasExternalBuff = snapshot.CountGasGrantsInCategory(ExternalBuffCategory) > 0;
        int derivedGrants = snapshot.CountExcludedDerivedGasGrants();

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.snapshot_exported",
                charName,
                snapshot.Level,
                snapshot.CurrentExp,
                snapshot.EquippedSlots.Count,
                bagOccupied,
                bagCap,
                DemoFormatting.FormatNumber(persistedHp),
                DemoFormatting.FormatNumber(persistedMp),
                hasExternalBuff ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff,
                derivedGrants));
    }

    /// <summary>
    /// One-click scramble that visibly mutates live progression, equipped slots, bag contents,
    /// vitals (<c>HP</c>/<c>MP</c>), and <c>ExternalBuff</c> so atomic snapshot restoration can be verified in-place.
    /// </summary>
    public DemoActionResult ScrambleState()
    {
        string charName = ResolveText(_progression.Profile.NameKey);
        int prevLevel = _progression.Level;
        int prevEquipped = _equipmentLoadout.EquippedCount;
        int prevBagCount = _bag.OccupiedSlotCount;
        double prevHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        double prevMp = GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId);
        bool prevBuff = IsExternalBuffActive;

        // 1. Toggle external buff to opposite state.
        ApplyExternalBuffDirect(!prevBuff);

        // 2. Unequip all currently worn slots.
        IReadOnlyList<KeyValuePair<string, IInventoryItem>> wornBefore = _equipmentLoadout.GetOrderedEquippedSlots();
        for (int i = 0; i < wornBefore.Count; i++)
        {
            _ = _equipmentLoadout.Unequip(wornBefore[i].Key);
        }

        // 3. Mutate progression level and exp.
        int targetLevel = prevLevel == 1 ? Math.Min(4, _progression.MaxLevel) : 1;
        _ = _progression.SetLevel(targetLevel);
        if (!_progression.IsMaxLevel)
        {
            _ = _progression.AddExperience(15);
        }

        // 4. Equip contrasting universal Lv.1 gear.
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Head,
            ItemCatalogBridge.CreateItemInstance("equip_head_circlet"),
            _progression.CharacterId,
            _progression.Level);
        _ = _equipmentLoadout.Equip(
            PalEquipmentSlots.Shoulder,
            ItemCatalogBridge.CreateItemInstance("equip_shoulder_cloak"),
            _progression.CharacterId,
            _progression.Level);

        // 5. Replace bag contents via normal container operations.
        IReadOnlyList<InventorySlotEntry> existingBagSlots = _bag.GetOccupiedSlots();
        for (int i = 0; i < existingBagSlots.Count; i++)
        {
            _ = _bag.TryRemove(existingBagSlots[i].SlotIndex, existingBagSlots[i].Count, out _);
        }

        AddBagItemToExactSlot(_bag, 0, "item_venom_sac", 2);
        if (BagCapacity > 1)
        {
            AddBagItemToExactSlot(_bag, 1, "item_focus_elixir", 1);
        }

        // 6. Drop HP/MP well below bare limits.
        double curMaxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double curMaxMp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp);
        double targetHp = Math.Min(42.0, curMaxHp);
        double targetMp = Math.Min(10.0, curMaxMp);
        using (_abilitySystem.BeginBatch())
        {
            _ = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, targetHp);
            _ = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, targetMp);
        }

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.snapshot_scrambled",
                charName,
                prevLevel,
                _progression.Level,
                prevEquipped,
                _equipmentLoadout.EquippedCount,
                prevBagCount,
                _bag.OccupiedSlotCount,
                DemoFormatting.FormatNumber(prevHp),
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
                DemoFormatting.FormatNumber(prevMp),
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId)),
                prevBuff ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff,
                IsExternalBuffActive ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff));
    }

    /// <summary>
    /// Atomically restores the last exported in-memory snapshot onto the live session.
    /// </summary>
    public DemoActionResult RestoreSnapshot()
    {
        if (_savedSnapshot is null)
        {
            return RecordResult(false, ResolveText("demo.msg.snapshot_restore_no_snapshot"));
        }

        return RestoreSnapshot(_savedSnapshot);
    }

    /// <summary>
    /// Atomically restores <paramref name="snapshot"/> onto the live session via
    /// <see cref="CharacterStateSnapshotOrchestrator.Restore"/>, recording before/after comparison on success
    /// or structured failure feedback with zero-pollution rollback on failure.
    /// </summary>
    public DemoActionResult RestoreSnapshot(
        CharacterStateSnapshot? snapshot,
        Action<AbilitySystem>? afterDerivedRebuild = null)
    {
        string beforeCharName = ResolveText(_progression.Profile.NameKey);
        int beforeLevel = _progression.Level;
        double beforeHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        double beforeMaxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double beforeMp = GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId);
        double beforeMaxMp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp);
        int beforeEquipped = _equipmentLoadout.EquippedCount;
        int beforeBagCount = _bag.OccupiedSlotCount;
        bool beforeBuff = IsExternalBuffActive;

        SnapshotRestoreResult op = CharacterStateSnapshotOrchestrator.Restore(
            snapshot,
            _progression,
            _equipmentLoadout,
            _abilitySystem,
            _bag,
            afterDerivedRebuild);

        if (op.IsFailure)
        {
            return RecordResult(
                false,
                FormatLocalized(
                    "demo.msg.snapshot_restore_failed",
                    op.FailureReason.ToString(),
                    op.FailureDetail ?? op.FailureReason.ToString()));
        }

        string afterCharName = ResolveText(_progression.Profile.NameKey);
        int afterLevel = _progression.Level;
        double afterHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        double afterMaxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double afterMp = GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId);
        double afterMaxMp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp);
        int afterEquipped = _equipmentLoadout.EquippedCount;
        int afterBagCount = _bag.OccupiedSlotCount;
        bool afterBuff = IsExternalBuffActive;

        string beforeBuffText = beforeBuff ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff;
        string afterBuffText = afterBuff ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff;

        _lastRestoreComparisonLine = FormatLocalized(
            "demo.snapshot.compare_line",
            beforeCharName,
            beforeLevel,
            afterCharName,
            afterLevel,
            DemoFormatting.FormatNumber(beforeHp),
            DemoFormatting.FormatNumber(beforeMaxHp),
            DemoFormatting.FormatNumber(afterHp),
            DemoFormatting.FormatNumber(afterMaxHp),
            DemoFormatting.FormatNumber(beforeMp),
            DemoFormatting.FormatNumber(beforeMaxMp),
            DemoFormatting.FormatNumber(afterMp),
            DemoFormatting.FormatNumber(afterMaxMp),
            beforeEquipped,
            afterEquipped,
            beforeBagCount,
            afterBagCount,
            beforeBuffText,
            afterBuffText);

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.snapshot_restored",
                beforeCharName,
                beforeLevel,
                afterCharName,
                afterLevel,
                _progression.CurrentExp,
                DemoFormatting.FormatNumber(beforeHp),
                DemoFormatting.FormatNumber(beforeMaxHp),
                DemoFormatting.FormatNumber(afterHp),
                DemoFormatting.FormatNumber(afterMaxHp),
                DemoFormatting.FormatNumber(beforeMp),
                DemoFormatting.FormatNumber(beforeMaxMp),
                DemoFormatting.FormatNumber(afterMp),
                DemoFormatting.FormatNumber(afterMaxMp),
                beforeEquipped,
                afterEquipped,
                beforeBagCount,
                afterBagCount,
                beforeBuffText,
                afterBuffText));
    }

    public void ClearOperationLog()
    {
        _operationLog.Clear();
    }

    public DemoSessionViewModel BuildViewModel()
    {
        var characters = new List<DemoCharacterOption>(ProgressionCatalog.CharacterIds.Count);
        foreach (string characterId in ProgressionCatalog.CharacterIds)
        {
            CharacterProgressionProfileSpec profile = ProgressionCatalog.GetProfile(characterId);
            characters.Add(new DemoCharacterOption(
                profile.CharacterId,
                ResolveText(profile.NameKey),
                profile.MaxLevel));
        }

        AttributeBreakdown hpBreakdown = GetRequiredBreakdown(CharacterProgressionController.HpAttributeId);
        AttributeBreakdown maxHpBreakdown = GetRequiredBreakdown(CharacterGrowthAttributeIds.MaxHp);
        AttributeBreakdown mpBreakdown = GetRequiredBreakdown(CharacterProgressionController.MpAttributeId);
        AttributeBreakdown maxMpBreakdown = GetRequiredBreakdown(CharacterGrowthAttributeIds.MaxMp);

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
                $"{hpName} (HP): {DemoFormatting.FormatNumber(hpBreakdown.CurrentValue)} / {DemoFormatting.FormatNumber(maxHpBreakdown.CurrentValue)}  [{Texts.ColBase}: {DemoFormatting.FormatNumber(hpBreakdown.BaseValue)} / {DemoFormatting.FormatNumber(maxHpBreakdown.BaseValue)}]"),
            MpLine: string.Create(
                CultureInfo.InvariantCulture,
                $"{mpName} (MP): {DemoFormatting.FormatNumber(mpBreakdown.CurrentValue)} / {DemoFormatting.FormatNumber(maxMpBreakdown.CurrentValue)}  [{Texts.ColBase}: {DemoFormatting.FormatNumber(mpBreakdown.BaseValue)} / {DemoFormatting.FormatNumber(maxMpBreakdown.BaseValue)}]"));

        var growthAttributes = new List<DemoAttributeBreakdownViewModel>(CharacterProgressionController.GrowthAttributeOrder.Count);
        foreach (string attributeId in CharacterProgressionController.GrowthAttributeOrder)
        {
            growthAttributes.Add(BuildAttributeBreakdownViewModel(attributeId));
        }

        IReadOnlyList<DemoGrantedAbilityViewModel> grantedAbilities = BuildGrantedAbilityViewModels();
        IReadOnlyList<DemoEquipmentSlotViewModel> equipmentSlots = BuildEquipmentSlotViewModels();
        IReadOnlyList<DemoEquipmentTargetSlotOption> targetSlotOptions = BuildTargetSlotOptions();
        IReadOnlyList<DemoBagSlotViewModel> bagSlots = BuildBagSlotViewModels();

        int bagOccupied = _bag.OccupiedSlotCount;
        int bagCapacity = _bag.Capacity ?? BagCapacity;
        bool isBagFull = bagOccupied >= bagCapacity;
        string bagHeaderBase = FormatLocalized("demo.bag.header", bagOccupied, bagCapacity);
        string bagHeaderLine = isBagFull ? $"{bagHeaderBase} [{Texts.BagFullBadge}]" : bagHeaderBase;

        string statusLine = string.Create(
            CultureInfo.InvariantCulture,
            $"{Texts.StatusLoaded} — Characters: {ProgressionCatalog.CharacterIds.Count}, Equipments: {EquipmentCatalog.OrderedEquipments.Count}, Effects: {GasCatalog.Registry.EffectCount}, Abilities: {GasCatalog.Registry.AbilityCount}");

        return new DemoSessionViewModel(
            Texts: Texts,
            StatusLine: statusLine,
            Characters: Array.AsReadOnly(characters.ToArray()),
            SelectedCharacterId: _progression.CharacterId,
            SelectedCharacterDisplayName: ResolveText(_progression.Profile.NameKey),
            Level: _progression.Level,
            MaxLevel: _progression.MaxLevel,
            CurrentExp: _progression.CurrentExp,
            ExpToNextLevel: _progression.ExpToNextLevel,
            IsMaxLevel: _progression.IsMaxLevel,
            GrowthCurveText: BuildCurrentCharacterGrowthCurveText(),
            Vitals: vitals,
            GrowthAttributes: Array.AsReadOnly(growthAttributes.ToArray()),
            IsExternalBuffActive: IsExternalBuffActive,
            GrantedAbilities: grantedAbilities,
            EquipmentSlots: equipmentSlots,
            TargetSlotOptions: targetSlotOptions,
            SelectedTargetSlotId: _selectedTargetSlotId,
            BagOccupiedCount: bagOccupied,
            BagCapacity: bagCapacity,
            IsBagFull: isBagFull,
            BagHeaderLine: bagHeaderLine,
            BagSlots: bagSlots,
            EquipmentCatalogSummaryText: _equipmentCatalogSummaryText,
            Snapshot: BuildSnapshotSummaryViewModel(),
            LastFeedback: _lastFeedback,
            OperationLog: Array.AsReadOnly(_operationLog.ToArray()));
    }

    private DemoSnapshotSummaryViewModel BuildSnapshotSummaryViewModel()
    {
        if (_savedSnapshot is null)
        {
            return new DemoSnapshotSummaryViewModel(
                HasSnapshot: false,
                Line1: Texts.SnapshotEmptySummary,
                Line2: string.Empty,
                DerivedGasGrantCount: 0,
                LastRestoreComparisonLine: _lastRestoreComparisonLine);
        }

        string charName = ResolveCharacterDisplayName(_savedSnapshot.CharacterId);
        int bagOccupied = _savedSnapshot.BagSnapshot?.Slots.Count ?? 0;
        int bagCap = _savedSnapshot.BagSnapshot?.Capacity ?? (_bag.Capacity ?? BagCapacity);
        double persistedHp = _savedSnapshot.TryGetPersistedBaseValue(CharacterProgressionController.HpAttributeId, out double hpVal) ? hpVal : 0.0;
        double persistedMp = _savedSnapshot.TryGetPersistedBaseValue(CharacterProgressionController.MpAttributeId, out double mpVal) ? mpVal : 0.0;
        bool hasExternalBuff = _savedSnapshot.CountGasGrantsInCategory(ExternalBuffCategory) > 0;
        int derivedGrants = _savedSnapshot.CountExcludedDerivedGasGrants();

        string line1 = FormatLocalized(
            "demo.snapshot.summary_line1",
            charName,
            _savedSnapshot.Level,
            _savedSnapshot.CurrentExp,
            _savedSnapshot.EquippedSlots.Count,
            EquipmentLayout.Count,
            bagOccupied,
            bagCap);

        string line2 = FormatLocalized(
            "demo.snapshot.summary_line2",
            DemoFormatting.FormatNumber(persistedHp),
            DemoFormatting.FormatNumber(persistedMp),
            hasExternalBuff ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff,
            derivedGrants);

        return new DemoSnapshotSummaryViewModel(
            HasSnapshot: true,
            Line1: line1,
            Line2: line2,
            DerivedGasGrantCount: derivedGrants,
            LastRestoreComparisonLine: _lastRestoreComparisonLine);
    }

    private void ApplyExternalBuffDirect(bool enabled)
    {
        bool currentlyActive = IsExternalBuffActive;
        if (enabled == currentlyActive)
        {
            return;
        }

        if (enabled)
        {
            using (_abilitySystem.BeginBatch())
            {
                foreach (AttributeModifier modifier in ExternalBuffModifiers)
                {
                    _ = _abilitySystem.Attributes.AddModifier(modifier, ExternalBuffSource);
                }
            }

            return;
        }

        _ = _abilitySystem.RevokeBySource(ExternalBuffSource);
    }

    private string ResolveCharacterDisplayName(string characterId) =>
        ProgressionCatalog.TryGetProfile(characterId, out CharacterProgressionProfileSpec? profile)
            ? ResolveText(profile.NameKey)
            : characterId;

    private bool ResetCharacterForPreset(string characterId, int level, out string errorMessage)
    {
        if (!TrySpawnCharacterSession(
                characterId,
                out AbilitySystem? newSystem,
                out CharacterProgressionController? newProgression,
                out EquipmentLoadout? newLoadout,
                out ItemContainer? newBag,
                out InventoryEquipmentCoordinator? newCoordinator,
                out errorMessage))
        {
            return false;
        }

        if (level > 1)
        {
            ProgressionOperationResult levelResult = newProgression!.SetLevel(level);
            if (levelResult.IsFailure)
            {
                errorMessage = FormatProgressionFailure(levelResult);
                return false;
            }

            using (newSystem!.BeginBatch())
            {
                double maxHp = newSystem.Attributes.GetCurrentValue(CharacterGrowthAttributeIds.MaxHp).Value;
                double maxMp = newSystem.Attributes.GetCurrentValue(CharacterGrowthAttributeIds.MaxMp).Value;
                _ = newSystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, maxHp);
                _ = newSystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, maxMp);
            }
        }

        _abilitySystem = newSystem!;
        _progression = newProgression!;
        _equipmentLoadout = newLoadout!;
        _bag = newBag!;
        _equipmentCoordinator = newCoordinator!;
        errorMessage = string.Empty;
        return true;
    }

    private bool TrySpawnCharacterSession(
        string characterId,
        out AbilitySystem? abilitySystem,
        out CharacterProgressionController? progression,
        out EquipmentLoadout? equipmentLoadout,
        out ItemContainer? bag,
        out InventoryEquipmentCoordinator? coordinator,
        out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(characterId) || !ProgressionCatalog.TryGetProfile(characterId, out _))
        {
            abilitySystem = null;
            progression = null;
            equipmentLoadout = null;
            bag = null;
            coordinator = null;
            errorMessage = FormatLocalized("demo.msg.character_unknown", characterId ?? string.Empty);
            return false;
        }

        var candidateSystem = new AbilitySystem(characterId, _characterAbilitySystemDefinition);
        if (!CharacterProgressionController.TryCreate(
                ProgressionCatalog,
                candidateSystem,
                characterId,
                out CharacterProgressionController? candidateProgression,
                out ProgressionOperationResult initResult,
                initialLevel: 1,
                initialExp: 0) ||
            candidateProgression is null)
        {
            abilitySystem = null;
            progression = null;
            equipmentLoadout = null;
            bag = null;
            coordinator = null;
            errorMessage = FormatProgressionFailure(initResult);
            return false;
        }

        // Initialize fresh spawn vitals once to Lv.1 MaxHP/MaxMP; progression driver itself never touches HP/MP.
        using (candidateSystem.BeginBatch())
        {
            double maxHp = candidateSystem.Attributes.GetCurrentValue(CharacterGrowthAttributeIds.MaxHp).Value;
            double maxMp = candidateSystem.Attributes.GetCurrentValue(CharacterGrowthAttributeIds.MaxMp).Value;
            _ = candidateSystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, maxHp);
            _ = candidateSystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, maxMp);
        }

        var candidateLoadout = new EquipmentLoadout(EquipmentLayout, ItemCatalogBridge, candidateSystem);
        ItemContainer candidateBag = ItemContainer.CreateBounded(DefaultBagContainerId, BagCapacity);
        var candidateCoordinator = new InventoryEquipmentCoordinator(candidateLoadout, candidateBag);

        abilitySystem = candidateSystem;
        progression = candidateProgression;
        equipmentLoadout = candidateLoadout;
        bag = candidateBag;
        coordinator = candidateCoordinator;
        errorMessage = string.Empty;
        return true;
    }

    private void PopulateStarterBag(ItemContainer bag, string characterId)
    {
        if (string.Equals(characterId, "hero_linger", StringComparison.Ordinal))
        {
            AddBagItemIfKnown(bag, "equip_hand_spirit_staff", 1);
            AddBagItemIfKnown(bag, "equip_feet_wind_boots", 1);
            AddBagItemIfKnown(bag, "equip_body_vital_armor", 1);
            AddBagItemIfKnown(bag, "equip_wear_ward_pendant", 1);
            AddBagItemIfKnown(bag, "equip_wear_lucky_charm", 3);
            return;
        }

        AddBagItemIfKnown(bag, "equip_head_circlet", 1);
        AddBagItemIfKnown(bag, "equip_body_vital_armor", 1);
        AddBagItemIfKnown(bag, "equip_hand_iron_sword", 1);
        AddBagItemIfKnown(bag, "equip_wear_ward_pendant", 1);
        AddBagItemIfKnown(bag, "equip_wear_lucky_charm", 3);
    }

    private void AddBagItemIfKnown(ItemContainer bag, string tableItemId, int count)
    {
        if (!ItemCatalogBridge.TryGetInventoryItemId(tableItemId, out ItemId itemId))
        {
            return;
        }

        IInventoryItem item = ItemCatalogBridge.CreateItemInstance(itemId);
        _ = bag.TryAdd(item, count, out _);
    }

    private void AddBagItemToExactSlot(ItemContainer bag, int slotIndex, string tableItemId, int count)
    {
        if (slotIndex < 0 || slotIndex >= bag.SlotCount ||
            !ItemCatalogBridge.TryGetInventoryItemId(tableItemId, out ItemId itemId))
        {
            return;
        }

        IInventoryItem item = ItemCatalogBridge.CreateItemInstance(itemId);
        _ = bag.TryAdd(item, count, out _, targetSlotIndex: slotIndex);
    }

    private IReadOnlyList<DemoEquipmentSlotViewModel> BuildEquipmentSlotViewModels()
    {
        IReadOnlyList<IneligibleEquippedSlot> ineligibleList = _equipmentLoadout.GetIneligibleEquippedSlots(
            _progression.CharacterId,
            _progression.Level);
        var ineligibleBySlot = new Dictionary<string, IneligibleEquippedSlot>(ineligibleList.Count, StringComparer.Ordinal);
        foreach (IneligibleEquippedSlot entry in ineligibleList)
        {
            ineligibleBySlot[entry.SlotId] = entry;
        }

        var result = new List<DemoEquipmentSlotViewModel>(EquipmentLayout.Slots.Count);
        foreach (EquipmentSlotDefinition slotDef in EquipmentLayout.Slots)
        {
            string slotDisplayName = ResolveText(slotDef.DisplayNameKey);
            if (!_equipmentLoadout.TryGetEquipped(slotDef.SlotId, out IInventoryItem? equipped))
            {
                result.Add(new DemoEquipmentSlotViewModel(
                    SlotId: slotDef.SlotId,
                    SlotDisplayName: slotDisplayName,
                    IsOccupied: false,
                    EquippedTableItemId: null,
                    EquippedDisplayName: Texts.EquipmentEmptySlot,
                    DetailSummary: string.Empty,
                    IsIneligible: false,
                    IneligibilityNotice: null));
                continue;
            }

            string? tableItemId = ItemCatalogBridge.TryGetTableItemId(equipped.ItemId, out string? tid) ? tid : null;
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
        var options = new List<DemoEquipmentTargetSlotOption>(EquipmentLayout.Slots.Count + 1)
        {
            new(null, Texts.EquipmentTargetSlotAuto),
        };

        foreach (EquipmentSlotDefinition slotDef in EquipmentLayout.Slots)
        {
            string display = string.Create(
                CultureInfo.InvariantCulture,
                $"{ResolveText(slotDef.DisplayNameKey)} [{slotDef.SlotId}]");
            options.Add(new DemoEquipmentTargetSlotOption(slotDef.SlotId, display));
        }

        return Array.AsReadOnly(options.ToArray());
    }

    private IReadOnlyList<DemoBagSlotViewModel> BuildBagSlotViewModels()
    {
        int capacity = _bag.SlotCount;
        var slots = new List<DemoBagSlotViewModel>(capacity);

        for (int i = 0; i < capacity; i++)
        {
            InventoryItemStack? cell = _bag.GetSlot(i);
            if (!cell.HasValue || !cell.Value.IsValid)
            {
                slots.Add(new DemoBagSlotViewModel(
                    SlotIndex: i,
                    IsEmpty: true,
                    TableItemId: null,
                    DisplayName: Texts.BagEmptyCell,
                    Count: 0,
                    MaxStack: 0,
                    IsEquipment: false,
                    MatchedSlotId: null,
                    WillSwapTarget: false,
                    ActionButtonText: Texts.BagEquipButton,
                    DetailSummary: string.Empty));
                continue;
            }

            IInventoryItem item = cell.Value.Item;
            int count = cell.Value.Count;
            string? tableItemId = ItemCatalogBridge.TryGetTableItemId(item.ItemId, out string? tid) ? tid : null;
            string displayName = ResolveInventoryItemName(item);
            bool isEquipment = ItemCatalogBridge.TryGetEquipmentSpec(item.ItemId, out EquipmentSpec? equipSpec);
            string? matchedSlotId = null;

            if (isEquipment && equipSpec is not null)
            {
                var expectedCat = new ItemCategory(EquipmentSlotCategoryMap.GetExpectedCategoryId(equipSpec.EquipSlot));
                if (EquipmentLayout.TryFindFirstMatchingSlot([expectedCat], out EquipmentSlotDefinition? slotDef))
                {
                    matchedSlotId = slotDef.SlotId;
                }
            }

            string? effectiveTargetSlot = _selectedTargetSlotId ?? matchedSlotId;
            bool willSwap = !string.IsNullOrWhiteSpace(effectiveTargetSlot) &&
                _equipmentLoadout.TryGetEquipped(effectiveTargetSlot, out _);

            string stackTag = item.MaxStack > 1
                ? FormatLocalized("demo.bag.stackable_tag", item.MaxStack)
                : Texts.BagUniqueTag;

            string detailSummary = isEquipment && equipSpec is not null
                ? BuildBagEquipmentTagLine(equipSpec, stackTag)
                : $"{stackTag} | {Texts.BagNonEquipTag}";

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
                ActionButtonText: willSwap ? Texts.BagSwapButton : Texts.BagEquipButton,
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
        if (!ItemCatalogBridge.TryGetEquipmentSpec(itemId, out EquipmentSpec? spec))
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

        return $"{Texts.EquipmentIneligibleBadge}: {string.Join(" / ", reasons)}";
    }

    private DemoAttributeBreakdownViewModel BuildAttributeBreakdownViewModel(string attributeId)
    {
        AttributeBreakdown breakdown = GetRequiredBreakdown(attributeId);
        string displayName = ResolveAttributeDisplayName(attributeId);

        var modifiers = new List<DemoAttributeModifierItem>(breakdown.Modifiers.Count);
        foreach (ActiveAttributeModifier active in breakdown.Modifiers)
        {
            string formattedOp = DemoFormatting.FormatModifierOperation(active.Modifier);
            string line = string.Create(
                CultureInfo.InvariantCulture,
                $"  • {Texts.ColSource}: {active.Source} | {active.Modifier.Operation} {formattedOp} (Handle #{active.Handle.Value})");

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
                $" | {Texts.ColOverride}={DemoFormatting.FormatNumber(breakdown.WinningOverride.Value.Modifier.Magnitude)}")
            : string.Empty;

        string summaryLine = string.Create(
            CultureInfo.InvariantCulture,
            $"{displayName} [{attributeId}]  {Texts.ColBase}={DemoFormatting.FormatNumber(breakdown.BaseValue)}  {Texts.ColAdd}={DemoFormatting.FormatSignedNumber(breakdown.AddSum)}  {Texts.ColMul}={DemoFormatting.FormatPercent(breakdown.MultiplySum)}{overridePart}  ->  {Texts.ColFinal}={DemoFormatting.FormatNumber(breakdown.CurrentValue)}");

        return new DemoAttributeBreakdownViewModel(
            attributeId,
            displayName,
            breakdown,
            summaryLine,
            Array.AsReadOnly(modifiers.ToArray()));
    }

    private IReadOnlyList<DemoGrantedAbilityViewModel> BuildGrantedAbilityViewModels()
    {
        IReadOnlyList<AbilityDefinition> deduplicated = _abilitySystem.Abilities.GetGrantedAbilities();
        var items = new List<DemoGrantedAbilityViewModel>(deduplicated.Count);

        foreach (AbilityDefinition ability in deduplicated)
        {
            string displayName = ResolveAbilityName(ability.AbilityId);
            string description = ResolveAbilityDescription(ability.AbilityId);
            IReadOnlyList<AbilityGrantRecord> grants = _abilitySystem.Abilities.GetAbilityGrants(ability.AbilityId);

            var grantItems = new List<DemoAbilityGrantSourceItem>(grants.Count);
            foreach (AbilityGrantRecord grant in grants)
            {
                string categoryPart = string.IsNullOrEmpty(grant.Source.Category)
                    ? Texts.LabelNone
                    : grant.Source.Category;
                string formatted = string.Create(
                    CultureInfo.InvariantCulture,
                    $"  • {Texts.ColSource}: {categoryPart} / {grant.Source.Id}  (Handle #{grant.Handle.Value})");
                grantItems.Add(new DemoAbilityGrantSourceItem(grant.Handle, grant.Source, formatted));
            }

            string header = string.Create(
                CultureInfo.InvariantCulture,
                $"{displayName} [{ability.AbilityId}]  ({Texts.AbilityGrantsCountLabel}: {grantItems.Count})");

            items.Add(new DemoGrantedAbilityViewModel(
                ability.AbilityId,
                displayName,
                description,
                header,
                Array.AsReadOnly(grantItems.ToArray())));
        }

        return Array.AsReadOnly(items.ToArray());
    }

    private string BuildCurrentCharacterGrowthCurveText()
    {
        var sb = new StringBuilder();
        foreach (CharacterGrowthSpec row in _progression.Profile.Levels)
        {
            string marker = row.Level == _progression.Level ? ">> " : "   ";
            string unlocks = row.UnlockAbilityIds.Count == 0
                ? Texts.LabelNone
                : string.Join(", ", row.UnlockAbilityIds.Select(ResolveAbilityName));

            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{marker}Lv.{row.Level} | Next={row.ExpToNext} | MaxHP={row.MaxHp} MaxMP={row.MaxMp} ATK={row.Attack} MAG={row.MagicPower} DEF={row.Defense} DEX={row.Dexterity} FLEE={row.FleeRate} | +[{unlocks}]"));
        }

        return sb.ToString().TrimEnd();
    }

    private AttributeBreakdown GetRequiredBreakdown(string attributeId)
    {
        AttributeBreakdownResult res = _abilitySystem.Attributes.GetBreakdown(attributeId);
        if (res.IsFailure || res.Breakdown is null)
        {
            throw new InvalidOperationException(
                $"Failed to read GAS breakdown for attribute '{attributeId}': {res.Message}");
        }

        return res.Breakdown;
    }

    private double GetCurrentAttributeValue(string attributeId)
    {
        AttributeValueResult res = _abilitySystem.Attributes.GetCurrentValue(attributeId);
        if (res.IsFailure)
        {
            throw new InvalidOperationException(
                $"Failed to read GAS current value for attribute '{attributeId}': {res.Message}");
        }

        return res.Value;
    }

    private string ResolveAttributeDisplayName(string attributeId) =>
        AttributeDisplayNameKeys.TryGetValue(attributeId, out string? key)
            ? ResolveText(key)
            : attributeId;

    private string ResolveAbilityName(string abilityId) =>
        GasCatalog.AbilityMetadata.TryGetValue(abilityId, out GasAbilityMetadata? meta)
            ? ResolveText(meta.NameKey)
            : abilityId;

    private string ResolveAbilityDescription(string abilityId) =>
        GasCatalog.AbilityMetadata.TryGetValue(abilityId, out GasAbilityMetadata? meta)
            ? ResolveText(meta.DescKey)
            : string.Empty;

    private string ResolveEffectName(string effectId) =>
        GasCatalog.EffectMetadata.TryGetValue(effectId, out GasEffectMetadata? meta)
            ? ResolveText(meta.NameKey)
            : effectId;

    private string ResolveSlotDisplayName(string slotId) =>
        EquipmentLayout.TryGetSlot(slotId, out EquipmentSlotDefinition? slotDef)
            ? $"{ResolveText(slotDef.DisplayNameKey)}/{slotDef.SlotId}"
            : slotId;

    private string ResolveInventoryItemName(IInventoryItem? item)
    {
        if (item is null)
        {
            return Texts.LabelNone;
        }

        if (ItemCatalogBridge.TryGetItemSpec(item.ItemId, out ItemSpec? itemSpec))
        {
            return ResolveText(itemSpec.NameKey);
        }

        return item.ItemId.ToString();
    }

    private string FormatAllowedCharacters(IReadOnlyList<string> characterIds) =>
        characterIds.Count == 0
            ? Texts.LabelUniversal
            : string.Join(", ", characterIds.Select(id =>
                ProgressionCatalog.TryGetProfile(id, out CharacterProgressionProfileSpec? profile)
                    ? ResolveText(profile.NameKey)
                    : id));

    private string ResolveText(string key) =>
        Database.ResolveText(key, TableDatabase.DefaultLanguage);

    private string FormatLocalized(string key, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, ResolveText(key), args);

    private string FormatProgressionFailure(ProgressionOperationResult op) =>
        op.FailureReason switch
        {
            ProgressionFailureReason.UnknownCharacter =>
                FormatLocalized("demo.msg.character_unknown", op.FailureDetail ?? string.Empty),
            ProgressionFailureReason.NegativeExperience =>
                FormatLocalized("demo.msg.exp_negative_rejected", op.FailureDetail ?? op.ExperienceDelta.ToString(CultureInfo.InvariantCulture)),
            ProgressionFailureReason.LevelOutOfRange =>
                FormatLocalized("demo.msg.level_out_of_range", op.FailureDetail ?? string.Empty, _progression?.MaxLevel ?? 0),
            ProgressionFailureReason.MissingAbilityDefinition =>
                FormatLocalized("demo.msg.missing_ability_rejected", op.FailureDetail ?? string.Empty),
            ProgressionFailureReason.MissingAttributeDefinition =>
                FormatLocalized("demo.msg.missing_attribute_rejected", op.FailureDetail ?? string.Empty),
            _ => FormatLocalized("demo.msg.gas_operation_failed", op.FailureDetail ?? op.FailureReason.ToString()),
        };

    private string FormatBagEquipFailure(BagEquipOperationResult op, bool isUnequip)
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
                        _progression.Level),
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

    private DemoActionResult RecordResult(bool isSuccess, string message)
    {
        _lastFeedback = new DemoActionResult(isSuccess, message);
        AppendLog(_lastFeedback);
        return _lastFeedback;
    }

    private void AppendLog(DemoActionResult result)
    {
        string prefix = result.IsSuccess ? Texts.OkPrefix : Texts.ErrPrefix;
        _operationLog.Insert(0, $"{prefix} {result.Message}");
        if (_operationLog.Count > MaxOperationLogEntries)
        {
            _operationLog.RemoveAt(_operationLog.Count - 1);
        }
    }
}
