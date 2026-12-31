using System.Globalization;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>Localized UI labels resolved strictly from <c>l10n.TbText</c> stable text keys.</summary>
public sealed record DemoUiTexts(
    string WindowTitle,
    string StatusLoaded,
    string LabelNone,
    string LabelUniversal,
    string PanelProgressionTitle,
    string PanelAttributesTitle,
    string PanelEquipmentTitle,
    string PanelSnapshotTitle,
    string CharacterLabel,
    string LevelLabel,
    string ExpLabel,
    string MaxLevelBadge,
    string AddExpSmallButton,
    string AddExpLargeButton,
    string AddExpMaxButton,
    string CustomExpLabel,
    string CustomExpApplyButton,
    string TestNegativeExpButton,
    string SetLevelLabel,
    string SetLevelApplyButton,
    string TestInvalidLevelButton,
    string CurveHeader,
    string VitalsHeader,
    string DamageHpButton,
    string RestoreVitalsButton,
    string ExternalBuffToggle,
    string BreakdownHeader,
    string AbilitiesHeader,
    string AbilityGrantsCountLabel,
    string NoModifiersLabel,
    string NoAbilitiesLabel,
    string ColBase,
    string ColFinal,
    string ColRaw,
    string ColAdd,
    string ColMul,
    string ColOverride,
    string ColSource,
    string EquipmentSlotsHeader,
    string EquipmentEmptySlot,
    string EquipmentUnequipButton,
    string EquipmentIneligibleBadge,
    string EquipmentTargetSlotLabel,
    string EquipmentTargetSlotAuto,
    string BagFullBadge,
    string BagEmptyCell,
    string BagEquipButton,
    string BagSwapButton,
    string BagUniqueTag,
    string BagNonEquipTag,
    string PresetsHeader,
    string PresetDualAbilityButton,
    string PresetFullBagSwapButton,
    string PresetStackableButton,
    string PresetStackableFullButton,
    string PresetEligibilityButton,
    string PresetDupRefProbeButton,
    string SnapshotSetupHighHpButton,
    string SnapshotExportButton,
    string SnapshotScrambleButton,
    string SnapshotRestoreButton,
    string SnapshotSummaryHeader,
    string SnapshotEmptySummary,
    string SnapshotBuffOn,
    string SnapshotBuffOff,
    string SnapshotCompareHeader,
    string SnapshotCompareNone,
    string LogHeader,
    string ClearLogButton,
    string ReadyFeedback,
    string OkPrefix,
    string ErrPrefix)
{
    public static DemoUiTexts FromDatabase(TableDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        string lang = TableDatabase.DefaultLanguage;
        string T(string key) => database.ResolveText(key, lang);

        return new DemoUiTexts(
            WindowTitle: T("demo.title"),
            StatusLoaded: T("demo.status.loaded"),
            LabelNone: T("demo.label.none"),
            LabelUniversal: T("demo.label.universal"),
            PanelProgressionTitle: T("demo.panel.progression.title"),
            PanelAttributesTitle: T("demo.panel.attributes.title"),
            PanelEquipmentTitle: T("demo.panel.equipment.title"),
            PanelSnapshotTitle: T("demo.panel.snapshot.title"),
            CharacterLabel: T("demo.progression.character_label"),
            LevelLabel: T("demo.progression.level_label"),
            ExpLabel: T("demo.progression.exp_label"),
            MaxLevelBadge: T("demo.progression.max_level_badge"),
            AddExpSmallButton: T("demo.progression.add_exp_small"),
            AddExpLargeButton: T("demo.progression.add_exp_large"),
            AddExpMaxButton: T("demo.progression.add_exp_max"),
            CustomExpLabel: T("demo.progression.custom_exp_label"),
            CustomExpApplyButton: T("demo.progression.custom_exp_apply"),
            TestNegativeExpButton: T("demo.progression.test_negative_exp"),
            SetLevelLabel: T("demo.progression.set_level_label"),
            SetLevelApplyButton: T("demo.progression.set_level_apply"),
            TestInvalidLevelButton: T("demo.progression.test_invalid_level"),
            CurveHeader: T("demo.progression.curve_header"),
            VitalsHeader: T("demo.attributes.vitals_header"),
            DamageHpButton: T("demo.attributes.damage_hp_btn"),
            RestoreVitalsButton: T("demo.attributes.restore_vitals_btn"),
            ExternalBuffToggle: T("demo.attributes.external_buff_toggle"),
            BreakdownHeader: T("demo.attributes.breakdown_header"),
            AbilitiesHeader: T("demo.attributes.abilities_header"),
            AbilityGrantsCountLabel: T("demo.attributes.ability_grants_count"),
            NoModifiersLabel: T("demo.attributes.no_modifiers"),
            NoAbilitiesLabel: T("demo.attributes.no_abilities"),
            ColBase: T("demo.attributes.col_base"),
            ColFinal: T("demo.attributes.col_final"),
            ColRaw: T("demo.attributes.col_raw"),
            ColAdd: T("demo.attributes.col_add"),
            ColMul: T("demo.attributes.col_mul"),
            ColOverride: T("demo.attributes.col_override"),
            ColSource: T("demo.attributes.col_source"),
            EquipmentSlotsHeader: T("demo.equipment.slots_header"),
            EquipmentEmptySlot: T("demo.equipment.empty_slot"),
            EquipmentUnequipButton: T("demo.equipment.unequip_btn"),
            EquipmentIneligibleBadge: T("demo.equipment.ineligible_badge"),
            EquipmentTargetSlotLabel: T("demo.equipment.target_slot_label"),
            EquipmentTargetSlotAuto: T("demo.equipment.target_slot_auto"),
            BagFullBadge: T("demo.bag.full_badge"),
            BagEmptyCell: T("demo.bag.empty_cell"),
            BagEquipButton: T("demo.bag.equip_btn"),
            BagSwapButton: T("demo.bag.swap_btn"),
            BagUniqueTag: T("demo.bag.unique_tag"),
            BagNonEquipTag: T("demo.bag.non_equip_tag"),
            PresetsHeader: T("demo.presets.header"),
            PresetDualAbilityButton: T("demo.presets.dual_ability"),
            PresetFullBagSwapButton: T("demo.presets.full_bag_swap"),
            PresetStackableButton: T("demo.presets.stackable"),
            PresetStackableFullButton: T("demo.presets.stackable_full"),
            PresetEligibilityButton: T("demo.presets.eligibility"),
            PresetDupRefProbeButton: T("demo.presets.dup_ref_probe"),
            SnapshotSetupHighHpButton: T("demo.snapshot.setup_high_hp_btn"),
            SnapshotExportButton: T("demo.snapshot.export_btn"),
            SnapshotScrambleButton: T("demo.snapshot.scramble_btn"),
            SnapshotRestoreButton: T("demo.snapshot.restore_btn"),
            SnapshotSummaryHeader: T("demo.snapshot.summary_header"),
            SnapshotEmptySummary: T("demo.snapshot.empty_summary"),
            SnapshotBuffOn: T("demo.snapshot.buff_on"),
            SnapshotBuffOff: T("demo.snapshot.buff_off"),
            SnapshotCompareHeader: T("demo.snapshot.compare_header"),
            SnapshotCompareNone: T("demo.snapshot.compare_none"),
            LogHeader: T("demo.log.header"),
            ClearLogButton: T("demo.log.clear_btn"),
            ReadyFeedback: T("demo.feedback.ready"),
            OkPrefix: T("demo.msg.ok_prefix"),
            ErrPrefix: T("demo.msg.err_prefix"));
    }
}

/// <summary>Result of a UI-triggered session action with localized user-facing feedback.</summary>
public sealed record DemoActionResult(bool IsSuccess, string Message)
{
    public bool IsFailure => !IsSuccess;
}

/// <summary>Selectable character option for the progression panel.</summary>
public sealed record DemoCharacterOption(string CharacterId, string DisplayName, int MaxLevel);

/// <summary>Selectable target equipment slot option for bag equip actions (<c>SlotId == null</c> means auto-match).</summary>
public sealed record DemoEquipmentTargetSlotOption(string? SlotId, string DisplayLabel);

/// <summary>Read-only view model for a single equipment slot.</summary>
public sealed record DemoEquipmentSlotViewModel(
    string SlotId,
    string SlotDisplayName,
    bool IsOccupied,
    string? EquippedTableItemId,
    string EquippedDisplayName,
    string DetailSummary,
    bool IsIneligible,
    string? IneligibilityNotice);

/// <summary>Read-only view model for a single finite-capacity bag slot.</summary>
public sealed record DemoBagSlotViewModel(
    int SlotIndex,
    bool IsEmpty,
    string? TableItemId,
    string DisplayName,
    int Count,
    int MaxStack,
    bool IsEquipment,
    string? MatchedSlotId,
    bool WillSwapTarget,
    string ActionButtonText,
    string DetailSummary);

/// <summary>Read-only modifier provenance entry for attribute breakdown rendering.</summary>
public sealed record DemoAttributeModifierItem(
    GrantHandle Handle,
    GrantSource Source,
    AttributeModifierOp Operation,
    double Magnitude,
    int Priority,
    string FormattedLine);

/// <summary>Read-only attribute breakdown view model projected from GAS <see cref="AttributeBreakdown"/>.</summary>
public sealed record DemoAttributeBreakdownViewModel(
    string AttributeId,
    string DisplayName,
    AttributeBreakdown Breakdown,
    string SummaryLine,
    IReadOnlyList<DemoAttributeModifierItem> Modifiers);

/// <summary>Read-only vitals summary (<c>HP/MaxHP</c> and <c>MP/MaxMP</c>).</summary>
public sealed record DemoVitalsViewModel(
    string HpDisplayName,
    string MaxHpDisplayName,
    string MpDisplayName,
    string MaxMpDisplayName,
    AttributeBreakdown HpBreakdown,
    AttributeBreakdown MaxHpBreakdown,
    AttributeBreakdown MpBreakdown,
    AttributeBreakdown MaxMpBreakdown,
    string HpLine,
    string MpLine);

/// <summary>Read-only grant provenance item for an ability.</summary>
public sealed record DemoAbilityGrantSourceItem(
    GrantHandle Handle,
    GrantSource Source,
    string FormattedLine);

/// <summary>Deduplicated granted ability view model with all active <see cref="GrantSource"/> entries.</summary>
public sealed record DemoGrantedAbilityViewModel(
    string AbilityId,
    string DisplayName,
    string Description,
    string HeaderLine,
    IReadOnlyList<DemoAbilityGrantSourceItem> Grants);

/// <summary>Read-only summary of the exported in-memory snapshot and latest restore comparison.</summary>
public sealed record DemoSnapshotSummaryViewModel(
    bool HasSnapshot,
    string Line1,
    string Line2,
    int DerivedGasGrantCount,
    string? LastRestoreComparisonLine);

/// <summary>Complete read-only snapshot rendered by the thin Godot UI layer.</summary>
public sealed record DemoSessionViewModel(
    DemoUiTexts Texts,
    string StatusLine,
    IReadOnlyList<DemoCharacterOption> Characters,
    string SelectedCharacterId,
    string SelectedCharacterDisplayName,
    int Level,
    int MaxLevel,
    int CurrentExp,
    int ExpToNextLevel,
    bool IsMaxLevel,
    string GrowthCurveText,
    DemoVitalsViewModel Vitals,
    IReadOnlyList<DemoAttributeBreakdownViewModel> GrowthAttributes,
    bool IsExternalBuffActive,
    IReadOnlyList<DemoGrantedAbilityViewModel> GrantedAbilities,
    IReadOnlyList<DemoEquipmentSlotViewModel> EquipmentSlots,
    IReadOnlyList<DemoEquipmentTargetSlotOption> TargetSlotOptions,
    string? SelectedTargetSlotId,
    int BagOccupiedCount,
    int BagCapacity,
    bool IsBagFull,
    string BagHeaderLine,
    IReadOnlyList<DemoBagSlotViewModel> BagSlots,
    string EquipmentCatalogSummaryText,
    DemoSnapshotSummaryViewModel Snapshot,
    DemoActionResult LastFeedback,
    IReadOnlyList<string> OperationLog);

/// <summary>Pure C# numeric and GAS breakdown formatting helpers.</summary>
internal static class DemoFormatting
{
    public static string FormatNumber(double value)
    {
        double rounded = Math.Round(value, 2);
        return Math.Abs(rounded - Math.Round(rounded)) < 0.0001
            ? Math.Round(rounded).ToString("0", CultureInfo.InvariantCulture)
            : rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public static string FormatSignedNumber(double value)
    {
        string formatted = FormatNumber(value);
        return value >= 0 ? "+" + formatted : formatted;
    }

    public static string FormatPercent(double multiplier)
    {
        double pct = multiplier * 100.0;
        string formatted = FormatNumber(pct);
        return pct >= 0 ? "+" + formatted + "%" : formatted + "%";
    }

    public static string FormatModifierOperation(AttributeModifier modifier) =>
        modifier.Operation switch
        {
            AttributeModifierOp.Add => FormatSignedNumber(modifier.Magnitude),
            AttributeModifierOp.Multiply => FormatPercent(modifier.Magnitude),
            AttributeModifierOp.Override => string.Create(
                CultureInfo.InvariantCulture,
                $"={FormatNumber(modifier.Magnitude)} (P{modifier.Priority})"),
            _ => modifier.Magnitude.ToString(CultureInfo.InvariantCulture),
        };
}
