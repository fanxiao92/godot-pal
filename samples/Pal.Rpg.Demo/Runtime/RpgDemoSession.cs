using System.Globalization;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>Cohesive runtime bundle spawned for an active demo character.</summary>
internal sealed record CharacterRuntimeBundle(
    AbilitySystem AbilitySystem,
    CharacterProgressionController Progression,
    EquipmentLoadout EquipmentLoadout,
    ItemContainer Bag,
    InventoryEquipmentCoordinator Coordinator);

/// <summary>Compact point-in-time overview of live session state for before/after comparisons.</summary>
internal readonly record struct SessionOverviewSnapshot(
    string CharacterName,
    int Level,
    double Hp,
    double MaxHp,
    double Mp,
    double MaxMp,
    int EquippedCount,
    int BagOccupiedCount,
    bool IsExternalBuffActive);

/// <summary>Extracted display metrics from a saved <see cref="CharacterStateSnapshot"/>.</summary>
internal readonly record struct SavedSnapshotMetrics(
    string CharacterName,
    int Level,
    int CurrentExp,
    int EquippedCount,
    int BagOccupiedCount,
    int BagCapacity,
    double PersistedHp,
    double PersistedMp,
    bool HasExternalBuff,
    int DerivedGasGrantCount);

/// <summary>
/// Pure C# non-Node core session coordinator for <c>Pal.Rpg.Demo</c>.
/// Owns loaded <see cref="TableDatabase"/>, <see cref="Pal.Gameplay.GAS.AbilitySystem"/>,
/// <see cref="CharacterProgressionController"/>, <see cref="EquipmentLoadout"/> (Layer 1),
/// finite-capacity <see cref="ItemContainer"/> bag, <see cref="InventoryEquipmentCoordinator"/> (Layer 2),
/// external buff toggle, vital simulation helpers, and atomic save/restore coordination.
/// Delegates acceptance presets to <see cref="DemoAcceptancePresets"/> and view-model/error formatting
/// to <see cref="DemoViewModelProjector"/>.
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

    private readonly AbilitySystemDefinition _characterAbilitySystemDefinition;
    private readonly DemoViewModelProjector _projector;
    private readonly DemoAcceptancePresets _presets;
    private readonly List<string> _operationLog = [];

    private CharacterRuntimeBundle _runtime;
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

        _projector = new DemoViewModelProjector(
            Database,
            GasCatalog,
            ProgressionCatalog,
            EquipmentCatalog,
            ItemCatalogBridge,
            EquipmentLayout,
            Texts);
        _presets = new DemoAcceptancePresets(this, _projector);

        string targetCharacterId = string.IsNullOrWhiteSpace(initialCharacterId)
            ? ProgressionCatalog.CharacterIds[0]
            : initialCharacterId;

        if (!TrySpawnCharacterRuntime(targetCharacterId, out CharacterRuntimeBundle? bundle, out string errorMessage)
            || bundle is null)
        {
            throw new InvalidOperationException(errorMessage);
        }

        _runtime = bundle;
        _presets.PopulateStarterBag(_runtime.Bag, _runtime.Progression.CharacterId);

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

    public AbilitySystem AbilitySystem => _runtime.AbilitySystem;

    public CharacterProgressionController Progression => _runtime.Progression;

    public EquipmentLoadout EquipmentLoadout => _runtime.EquipmentLoadout;

    public ItemContainer Bag => _runtime.Bag;

    public InventoryEquipmentCoordinator EquipmentCoordinator => _runtime.Coordinator;

    public string? SelectedTargetSlotId => _selectedTargetSlotId;

    public CharacterStateSnapshot? SavedSnapshot => _savedSnapshot;

    public bool IsExternalBuffActive =>
        _runtime.AbilitySystem.Attributes.GetModifiersBySource(ExternalBuffSource).Count > 0;

    public DemoActionResult LastFeedback => _lastFeedback;

    public IReadOnlyList<string> OperationLog => _operationLog;

    internal AbilitySystemDefinition CharacterAbilitySystemDefinition => _characterAbilitySystemDefinition;

    internal string? LastRestoreComparisonLine => _lastRestoreComparisonLine;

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
        if (!TrySpawnCharacterRuntime(characterId, out CharacterRuntimeBundle? bundle, out string errorMessage)
            || bundle is null)
        {
            return RecordResult(false, errorMessage);
        }

        _runtime = bundle;
        _presets.PopulateStarterBag(_runtime.Bag, _runtime.Progression.CharacterId);

        string displayName = _projector.ResolveText(_runtime.Progression.Profile.NameKey);
        string message = _projector.FormatLocalized(
            "demo.msg.character_switched",
            displayName,
            _runtime.Progression.Level,
            _runtime.Progression.MaxLevel,
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp)));

        return RecordResult(true, message);
    }

    public DemoActionResult AddExperience(int delta)
    {
        ProgressionOperationResult op = _runtime.Progression.AddExperience(delta);
        if (op.IsFailure)
        {
            return RecordResult(false, _projector.FormatProgressionFailure(op, _runtime.Progression.MaxLevel));
        }

        if (delta == 0)
        {
            return RecordResult(
                true,
                _projector.FormatLocalized("demo.msg.exp_zero_noop", op.NewLevel, op.NewExp, _runtime.Progression.ExpToNextLevel));
        }

        if (op.PreviousLevel == _runtime.Progression.MaxLevel && op.WasCappedAtMaxLevel)
        {
            return RecordResult(
                true,
                _projector.FormatLocalized("demo.msg.exp_already_max", op.NewLevel, delta));
        }

        if (op.WasCappedAtMaxLevel)
        {
            return RecordResult(
                true,
                _projector.FormatLocalized(
                    "demo.msg.exp_added_max_capped",
                    delta,
                    op.PreviousLevel,
                    op.NewLevel,
                    op.GrantedAbilityIds.Count));
        }

        return RecordResult(
            true,
            _projector.FormatLocalized(
                "demo.msg.exp_added",
                delta,
                op.PreviousLevel,
                op.PreviousExp,
                op.NewLevel,
                op.NewExp,
                _runtime.Progression.ExpToNextLevel,
                op.GrantedAbilityIds.Count));
    }

    public DemoActionResult AddExperienceFromInput(string? rawInput)
    {
        string trimmed = (rawInput ?? string.Empty).Trim();
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delta))
        {
            return RecordResult(false, _projector.FormatLocalized("demo.msg.exp_invalid_input", trimmed));
        }

        return AddExperience(delta);
    }

    public DemoActionResult SetLevel(int targetLevel)
    {
        ProgressionOperationResult op = _runtime.Progression.SetLevel(targetLevel);
        if (op.IsFailure)
        {
            return RecordResult(false, _projector.FormatProgressionFailure(op, _runtime.Progression.MaxLevel));
        }

        IReadOnlyList<IneligibleEquippedSlot> ineligible = _runtime.EquipmentLoadout.GetIneligibleEquippedSlots(
            _runtime.Progression.CharacterId,
            _runtime.Progression.Level);

        if (ineligible.Count > 0)
        {
            return RecordResult(
                true,
                _projector.FormatLocalized(
                    "demo.msg.level_set_with_ineligible",
                    op.NewLevel,
                    op.PreviousLevel,
                    op.GrantedAbilityIds.Count,
                    op.RevokedAbilityIds.Count,
                    ineligible.Count));
        }

        return RecordResult(
            true,
            _projector.FormatLocalized(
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
            return RecordResult(false, _projector.FormatLocalized("demo.msg.level_invalid_input", trimmed));
        }

        return SetLevel(targetLevel);
    }

    public DemoActionResult SimulateDamageHp(double amount = DefaultDamageAmount)
    {
        if (!double.IsFinite(amount) || amount <= 0)
        {
            return RecordResult(false, _projector.FormatLocalized("demo.msg.hp_damage_invalid", DemoFormatting.FormatNumber(amount)));
        }

        double previousHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        double maxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double nextHp = Math.Max(0.0, previousHp - amount);

        GasResult setResult = _runtime.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, nextHp);
        if (setResult.IsFailure)
        {
            return RecordResult(false, _projector.FormatLocalized("demo.msg.gas_operation_failed", setResult.Message));
        }

        double actualHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        return RecordResult(
            true,
            _projector.FormatLocalized(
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

        using (_runtime.AbilitySystem.BeginBatch())
        {
            GasResult hpRes = _runtime.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, maxHp);
            if (hpRes.IsFailure)
            {
                return RecordResult(false, _projector.FormatLocalized("demo.msg.gas_operation_failed", hpRes.Message));
            }

            GasResult mpRes = _runtime.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, maxMp);
            if (mpRes.IsFailure)
            {
                return RecordResult(false, _projector.FormatLocalized("demo.msg.gas_operation_failed", mpRes.Message));
            }
        }

        return RecordResult(
            true,
            _projector.FormatLocalized(
                "demo.msg.vitals_restored",
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
                DemoFormatting.FormatNumber(maxHp),
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId)),
                DemoFormatting.FormatNumber(maxMp)));
    }

    public DemoActionResult SetExternalBuffEnabled(bool enabled)
    {
        if (!TrySetExternalBuffEnabled(enabled, out string? errorMessage))
        {
            return RecordResult(false, _projector.FormatLocalized("demo.msg.gas_operation_failed", errorMessage));
        }

        return RecordResult(true, _projector.ResolveText(enabled ? "demo.msg.external_buff_on" : "demo.msg.external_buff_off"));
    }

    public DemoActionResult EquipFromBag(int bagSlotIndex, string? explicitTargetSlotId = null)
    {
        string? targetSlot = explicitTargetSlotId ?? _selectedTargetSlotId;
        BagEquipOperationResult op = string.IsNullOrWhiteSpace(targetSlot)
            ? _runtime.Coordinator.EquipFromBagAutoSlot(bagSlotIndex, _runtime.Progression.CharacterId, _runtime.Progression.Level)
            : _runtime.Coordinator.EquipFromBag(bagSlotIndex, targetSlot, _runtime.Progression.CharacterId, _runtime.Progression.Level);

        if (op.IsFailure)
        {
            return RecordResult(false, _projector.FormatBagEquipFailure(op, isUnequip: false, _runtime.Progression.Level));
        }

        string equippedName = _projector.ResolveInventoryItemName(op.EquippedItem);
        string slotLabel = _projector.ResolveSlotDisplayName(op.SlotId ?? string.Empty);

        if (op.WasSwap)
        {
            string oldName = _projector.ResolveInventoryItemName(op.UnequippedItem);
            return RecordResult(
                true,
                _projector.FormatLocalized(
                    "demo.msg.equip_swap_success",
                    equippedName,
                    slotLabel,
                    oldName,
                    op.AppliedEffectIds.Count,
                    op.GrantedAbilityIds.Count));
        }

        return RecordResult(
            true,
            _projector.FormatLocalized(
                "demo.msg.equip_success",
                equippedName,
                slotLabel,
                op.AppliedEffectIds.Count,
                op.GrantedAbilityIds.Count));
    }

    public DemoActionResult UnequipToBag(string slotId)
    {
        BagEquipOperationResult op = _runtime.Coordinator.UnequipToBag(slotId);
        if (op.IsFailure)
        {
            return RecordResult(false, _projector.FormatBagEquipFailure(op, isUnequip: true, _runtime.Progression.Level));
        }

        string oldName = _projector.ResolveInventoryItemName(op.UnequippedItem);
        string slotLabel = _projector.ResolveSlotDisplayName(slotId);
        return RecordResult(
            true,
            _projector.FormatLocalized("demo.msg.unequip_success", oldName, slotLabel));
    }

    public DemoActionResult ApplyPresetDualSameAbility() => _presets.ApplyPresetDualSameAbility();

    public DemoActionResult ApplyPresetFullBagSwap() => _presets.ApplyPresetFullBagSwap();

    public DemoActionResult ApplyPresetStackableEquipment() => _presets.ApplyPresetStackableEquipment();

    public DemoActionResult ApplyPresetStackableFullBagRejection() => _presets.ApplyPresetStackableFullBagRejection();

    public DemoActionResult ApplyPresetEligibilityAndDowngrade() => _presets.ApplyPresetEligibilityAndDowngrade();

    public DemoActionResult RunDuplicateNonStackableReferenceProbe() => _presets.RunDuplicateNonStackableReferenceProbe();

    public DemoActionResult ApplyPresetDynamicMaxHpRoundTrip() => _presets.ApplyPresetDynamicMaxHpRoundTrip();

    public DemoActionResult ScrambleState() => _presets.ScrambleState();

    /// <summary>
    /// Exports an immutable pure-memory <see cref="CharacterStateSnapshot"/> covering progression,
    /// equipped slots, bag container, and non-derived GAS runtime state (excluding <c>Equipment</c> and <c>Progression</c>).
    /// </summary>
    public DemoActionResult ExportSnapshot()
    {
        CharacterStateSnapshot snapshot = CharacterStateSnapshotOrchestrator.Export(
            _runtime.Progression,
            _runtime.EquipmentLoadout,
            _runtime.AbilitySystem,
            _runtime.Bag);

        _savedSnapshot = snapshot;
        _lastRestoreComparisonLine = null;

        SavedSnapshotMetrics metrics = _projector.ExtractSavedSnapshotMetrics(
            snapshot,
            _runtime.Bag.Capacity ?? BagCapacity);

        return RecordResult(
            true,
            _projector.FormatLocalized(
                "demo.msg.snapshot_exported",
                metrics.CharacterName,
                metrics.Level,
                metrics.CurrentExp,
                metrics.EquippedCount,
                metrics.BagOccupiedCount,
                metrics.BagCapacity,
                DemoFormatting.FormatNumber(metrics.PersistedHp),
                DemoFormatting.FormatNumber(metrics.PersistedMp),
                metrics.HasExternalBuff ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff,
                metrics.DerivedGasGrantCount));
    }

    /// <summary>Atomically restores the last exported in-memory snapshot onto the live session.</summary>
    public DemoActionResult RestoreSnapshot()
    {
        if (_savedSnapshot is null)
        {
            return RecordResult(false, _projector.ResolveText("demo.msg.snapshot_restore_no_snapshot"));
        }

        return RestoreSnapshot(_savedSnapshot);
    }

    /// <summary>
    /// Atomically restores <paramref name="snapshot"/> onto the live session via
    /// <see cref="CharacterStateSnapshotOrchestrator.Restore"/>, recording before/after comparison on success
    /// or structured failure feedback with zero-pollution rollback on failure.
    /// </summary>
    public DemoActionResult RestoreSnapshot(CharacterStateSnapshot? snapshot)
    {
        SessionOverviewSnapshot before = CaptureOverviewSnapshot();

        SnapshotRestoreResult op = CharacterStateSnapshotOrchestrator.Restore(
            snapshot,
            _runtime.Progression,
            _runtime.EquipmentLoadout,
            _runtime.AbilitySystem,
            _runtime.Bag);

        if (op.IsFailure)
        {
            return RecordResult(
                false,
                _projector.FormatLocalized(
                    "demo.msg.snapshot_restore_failed",
                    op.FailureReason.ToString(),
                    op.FailureDetail ?? op.FailureReason.ToString()));
        }

        SessionOverviewSnapshot after = CaptureOverviewSnapshot();
        string beforeBuffText = before.IsExternalBuffActive ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff;
        string afterBuffText = after.IsExternalBuffActive ? Texts.SnapshotBuffOn : Texts.SnapshotBuffOff;

        _lastRestoreComparisonLine = _projector.FormatLocalized(
            "demo.snapshot.compare_line",
            before.CharacterName,
            before.Level,
            after.CharacterName,
            after.Level,
            DemoFormatting.FormatNumber(before.Hp),
            DemoFormatting.FormatNumber(before.MaxHp),
            DemoFormatting.FormatNumber(after.Hp),
            DemoFormatting.FormatNumber(after.MaxHp),
            DemoFormatting.FormatNumber(before.Mp),
            DemoFormatting.FormatNumber(before.MaxMp),
            DemoFormatting.FormatNumber(after.Mp),
            DemoFormatting.FormatNumber(after.MaxMp),
            before.EquippedCount,
            after.EquippedCount,
            before.BagOccupiedCount,
            after.BagOccupiedCount,
            beforeBuffText,
            afterBuffText);

        return RecordResult(
            true,
            _projector.FormatLocalized(
                "demo.msg.snapshot_restored",
                before.CharacterName,
                before.Level,
                after.CharacterName,
                after.Level,
                _runtime.Progression.CurrentExp,
                DemoFormatting.FormatNumber(before.Hp),
                DemoFormatting.FormatNumber(before.MaxHp),
                DemoFormatting.FormatNumber(after.Hp),
                DemoFormatting.FormatNumber(after.MaxHp),
                DemoFormatting.FormatNumber(before.Mp),
                DemoFormatting.FormatNumber(before.MaxMp),
                DemoFormatting.FormatNumber(after.Mp),
                DemoFormatting.FormatNumber(after.MaxMp),
                before.EquippedCount,
                after.EquippedCount,
                before.BagOccupiedCount,
                after.BagOccupiedCount,
                beforeBuffText,
                afterBuffText));
    }

    public void ClearOperationLog()
    {
        _operationLog.Clear();
    }

    public DemoSessionViewModel BuildViewModel() => _projector.BuildViewModel(this);

    internal void ClearSelectedTargetSlot() => _selectedTargetSlotId = null;

    internal bool TrySetExternalBuffEnabled(bool enabled, out string? errorMessage)
    {
        if (enabled == IsExternalBuffActive)
        {
            errorMessage = null;
            return true;
        }

        if (enabled)
        {
            var addedHandles = new List<GrantHandle>(ExternalBuffModifiers.Count);
            using (_runtime.AbilitySystem.BeginBatch())
            {
                foreach (AttributeModifier modifier in ExternalBuffModifiers)
                {
                    GrantResult grant = _runtime.AbilitySystem.Attributes.AddModifier(modifier, ExternalBuffSource);
                    if (grant.IsFailure)
                    {
                        for (int i = addedHandles.Count - 1; i >= 0; i--)
                        {
                            _ = _runtime.AbilitySystem.Revoke(addedHandles[i]);
                        }

                        errorMessage = grant.Message;
                        return false;
                    }

                    addedHandles.Add(grant.Handle);
                }
            }

            errorMessage = null;
            return true;
        }

        AbilitySystemRevocationResult revoke = _runtime.AbilitySystem.RevokeBySource(ExternalBuffSource);
        if (revoke.IsFailure)
        {
            errorMessage = revoke.Message;
            return false;
        }

        errorMessage = null;
        return true;
    }

    internal bool ResetCharacterForPreset(string characterId, int level, out string errorMessage)
    {
        if (!TrySpawnCharacterRuntime(characterId, out CharacterRuntimeBundle? bundle, out errorMessage)
            || bundle is null)
        {
            return false;
        }

        if (level > 1)
        {
            ProgressionOperationResult levelResult = bundle.Progression.SetLevel(level);
            if (levelResult.IsFailure)
            {
                errorMessage = _projector.FormatProgressionFailure(levelResult, bundle.Progression.MaxLevel);
                return false;
            }

            using (bundle.AbilitySystem.BeginBatch())
            {
                double maxHp = bundle.AbilitySystem.Attributes.GetCurrentValue(CharacterGrowthAttributeIds.MaxHp).Value;
                double maxMp = bundle.AbilitySystem.Attributes.GetCurrentValue(CharacterGrowthAttributeIds.MaxMp).Value;
                _ = bundle.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, maxHp);
                _ = bundle.AbilitySystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, maxMp);
            }
        }

        _runtime = bundle;
        errorMessage = string.Empty;
        return true;
    }

    internal SessionOverviewSnapshot CaptureOverviewSnapshot() =>
        new(
            CharacterName: _projector.ResolveText(_runtime.Progression.Profile.NameKey),
            Level: _runtime.Progression.Level,
            Hp: GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId),
            MaxHp: GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp),
            Mp: GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId),
            MaxMp: GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp),
            EquippedCount: _runtime.EquipmentLoadout.EquippedCount,
            BagOccupiedCount: _runtime.Bag.OccupiedSlotCount,
            IsExternalBuffActive: IsExternalBuffActive);

    internal double GetCurrentAttributeValue(string attributeId)
    {
        AttributeValueResult res = _runtime.AbilitySystem.Attributes.GetCurrentValue(attributeId);
        if (res.IsFailure)
        {
            throw new InvalidOperationException(
                $"Failed to read GAS current value for attribute '{attributeId}': {res.Message}");
        }

        return res.Value;
    }

    internal DemoActionResult RecordResult(bool isSuccess, string message)
    {
        _lastFeedback = new DemoActionResult(isSuccess, message);
        AppendLog(_lastFeedback);
        return _lastFeedback;
    }

    private bool TrySpawnCharacterRuntime(
        string characterId,
        out CharacterRuntimeBundle? bundle,
        out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(characterId) || !ProgressionCatalog.TryGetProfile(characterId, out _))
        {
            bundle = null;
            errorMessage = _projector.FormatLocalized("demo.msg.character_unknown", characterId ?? string.Empty);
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
            bundle = null;
            errorMessage = _projector.FormatProgressionFailure(initResult, maxLevel: 0);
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

        bundle = new CharacterRuntimeBundle(
            candidateSystem,
            candidateProgression,
            candidateLoadout,
            candidateBag,
            candidateCoordinator);
        errorMessage = string.Empty;
        return true;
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
