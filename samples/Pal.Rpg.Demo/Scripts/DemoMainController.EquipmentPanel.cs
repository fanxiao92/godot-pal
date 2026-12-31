using System.Globalization;
using Godot;
using Pal.Rpg.Demo.Runtime;

namespace Pal.Rpg.Demo.UI;

public partial class DemoMainController
{
    private readonly List<string?> _targetSlotOptionIds = [];

    // Panel 3: 6-Slot Equipment & Finite-Capacity Bag controls (#869)
    private Label? _equipmentHeaderLabel;
    private Label? _presetsHeaderLabel;
    private Button? _presetDualAbilityButton;
    private Button? _presetFullBagSwapButton;
    private Button? _presetStackableButton;
    private Button? _presetStackableFullButton;
    private Button? _presetEligibilityButton;
    private Button? _presetDupRefProbeButton;
    private Label? _equipmentSlotsHeaderLabel;
    private VBoxContainer? _equipmentSlotsList;
    private Label? _targetSlotLabel;
    private OptionButton? _targetSlotOption;
    private Label? _bagHeaderLabel;
    private VBoxContainer? _bagSlotsList;

    private void BuildEquipmentAndBagPanel(VBoxContainer parent)
    {
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 8);
        parent.AddChild(headerRow);

        _equipmentHeaderLabel = CreateSectionHeader();
        _equipmentHeaderLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        headerRow.AddChild(_equipmentHeaderLabel);

        _presetsHeaderLabel = new Label();
        _presetsHeaderLabel.AddThemeColorOverride("font_color", MutedColor);
        _presetsHeaderLabel.AddThemeFontSizeOverride("font_size", 12);
        headerRow.AddChild(_presetsHeaderLabel);

        var presetRow1 = new HBoxContainer();
        presetRow1.AddThemeConstantOverride("separation", 6);
        parent.AddChild(presetRow1);

        _presetDualAbilityButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _presetDualAbilityButton.Pressed += () => ExecuteAction(session => session.ApplyPresetDualSameAbility());
        presetRow1.AddChild(_presetDualAbilityButton);

        _presetFullBagSwapButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _presetFullBagSwapButton.Pressed += () => ExecuteAction(session => session.ApplyPresetFullBagSwap());
        presetRow1.AddChild(_presetFullBagSwapButton);

        _presetStackableButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _presetStackableButton.Pressed += () => ExecuteAction(session => session.ApplyPresetStackableEquipment());
        presetRow1.AddChild(_presetStackableButton);

        var presetRow2 = new HBoxContainer();
        presetRow2.AddThemeConstantOverride("separation", 6);
        parent.AddChild(presetRow2);

        _presetStackableFullButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _presetStackableFullButton.Pressed += () => ExecuteAction(session => session.ApplyPresetStackableFullBagRejection());
        presetRow2.AddChild(_presetStackableFullButton);

        _presetEligibilityButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _presetEligibilityButton.Pressed += () => ExecuteAction(session => session.ApplyPresetEligibilityAndDowngrade());
        presetRow2.AddChild(_presetEligibilityButton);

        _presetDupRefProbeButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _presetDupRefProbeButton.Pressed += () => ExecuteAction(session => session.RunDuplicateNonStackableReferenceProbe());
        presetRow2.AddChild(_presetDupRefProbeButton);

        parent.AddChild(new HSeparator());

        var splitRow = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        splitRow.AddThemeConstantOverride("separation", 10);
        parent.AddChild(splitRow);

        // Left column: 6 equipped slots
        var slotsColumn = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.0f,
        };
        slotsColumn.AddThemeConstantOverride("separation", 4);
        splitRow.AddChild(slotsColumn);

        _equipmentSlotsHeaderLabel = new Label();
        _equipmentSlotsHeaderLabel.AddThemeColorOverride("font_color", MutedColor);
        slotsColumn.AddChild(_equipmentSlotsHeaderLabel);

        var slotsScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        slotsColumn.AddChild(slotsScroll);

        _equipmentSlotsList = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _equipmentSlotsList.AddThemeConstantOverride("separation", 4);
        slotsScroll.AddChild(_equipmentSlotsList);

        splitRow.AddChild(new VSeparator());

        // Right column: target slot selector + finite-capacity bag
        var bagColumn = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.15f,
        };
        bagColumn.AddThemeConstantOverride("separation", 4);
        splitRow.AddChild(bagColumn);

        var bagTopRow = new HBoxContainer();
        bagTopRow.AddThemeConstantOverride("separation", 6);
        bagColumn.AddChild(bagTopRow);

        _bagHeaderLabel = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        bagTopRow.AddChild(_bagHeaderLabel);

        _targetSlotLabel = new Label();
        _targetSlotLabel.AddThemeColorOverride("font_color", MutedColor);
        bagTopRow.AddChild(_targetSlotLabel);

        _targetSlotOption = new OptionButton();
        _targetSlotOption.ItemSelected += OnTargetSlotSelected;
        bagTopRow.AddChild(_targetSlotOption);

        var bagScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        bagColumn.AddChild(bagScroll);

        _bagSlotsList = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _bagSlotsList.AddThemeConstantOverride("separation", 4);
        bagScroll.AddChild(_bagSlotsList);
    }

    private void ApplyEquipmentPanelTexts(DemoUiTexts texts)
    {
        SetText(_equipmentHeaderLabel, texts.PanelEquipmentTitle);
        SetText(_presetsHeaderLabel, texts.PresetsHeader);
        SetText(_presetDualAbilityButton, texts.PresetDualAbilityButton);
        SetText(_presetFullBagSwapButton, texts.PresetFullBagSwapButton);
        SetText(_presetStackableButton, texts.PresetStackableButton);
        SetText(_presetStackableFullButton, texts.PresetStackableFullButton);
        SetText(_presetEligibilityButton, texts.PresetEligibilityButton);
        SetText(_presetDupRefProbeButton, texts.PresetDupRefProbeButton);
        SetText(_equipmentSlotsHeaderLabel, texts.EquipmentSlotsHeader);
        SetText(_targetSlotLabel, texts.EquipmentTargetSlotLabel);
    }

    private void OnTargetSlotSelected(long index)
    {
        if (_session is null || _isRendering)
        {
            return;
        }

        int idx = (int)index;
        if (idx < 0 || idx >= _targetSlotOptionIds.Count)
        {
            return;
        }

        _session.SetSelectedTargetSlot(_targetSlotOptionIds[idx]);
        RenderViewModel(_session.BuildViewModel());
    }

    private void RenderEquipmentPanel(DemoSessionViewModel vm)
    {
        SyncTargetSlotSelector(vm);
        RenderEquipmentSlots(vm);
        RenderBagSlots(vm);
    }

    private void SyncTargetSlotSelector(DemoSessionViewModel vm)
    {
        if (_targetSlotOption is null)
        {
            return;
        }

        if (_targetSlotOptionIds.Count != vm.TargetSlotOptions.Count)
        {
            _targetSlotOption.Clear();
            _targetSlotOptionIds.Clear();
            foreach (DemoEquipmentTargetSlotOption option in vm.TargetSlotOptions)
            {
                _targetSlotOptionIds.Add(option.SlotId);
                _targetSlotOption.AddItem(option.DisplayLabel);
            }
        }

        int selectedIndex = _targetSlotOptionIds.FindIndex(id =>
            string.Equals(id, vm.SelectedTargetSlotId, StringComparison.Ordinal));
        if (selectedIndex < 0)
        {
            selectedIndex = 0;
        }

        if (_targetSlotOption.Selected != selectedIndex)
        {
            _targetSlotOption.Selected = selectedIndex;
        }
    }

    private void RenderEquipmentSlots(DemoSessionViewModel vm)
    {
        if (_equipmentSlotsList is null)
        {
            return;
        }

        ClearChildren(_equipmentSlotsList);
        foreach (DemoEquipmentSlotViewModel slot in vm.EquipmentSlots)
        {
            string slotId = slot.SlotId;

            var card = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            card.AddThemeConstantOverride("separation", 1);
            _equipmentSlotsList.AddChild(card);

            var topRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            topRow.AddThemeConstantOverride("separation", 6);
            card.AddChild(topRow);

            string headerText = string.Create(
                CultureInfo.InvariantCulture,
                $"[{slot.SlotDisplayName}/{slot.SlotId}] {slot.EquippedDisplayName}");

            var titleLabel = new Label
            {
                Text = headerText,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            if (!slot.IsOccupied)
            {
                titleLabel.AddThemeColorOverride("font_color", MutedColor);
            }
            else if (slot.IsIneligible)
            {
                titleLabel.AddThemeColorOverride("font_color", WarningColor);
            }

            topRow.AddChild(titleLabel);

            var unequipBtn = new Button
            {
                Text = vm.Texts.EquipmentUnequipButton,
                Disabled = !slot.IsOccupied,
            };
            unequipBtn.Pressed += () => ExecuteAction(session => session.UnequipToBag(slotId));
            topRow.AddChild(unequipBtn);

            if (slot.IsIneligible && !string.IsNullOrWhiteSpace(slot.IneligibilityNotice))
            {
                var warnLabel = new Label
                {
                    Text = $"  ⚠ {slot.IneligibilityNotice}",
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                };
                warnLabel.AddThemeColorOverride("font_color", ErrorColor);
                warnLabel.AddThemeFontSizeOverride("font_size", 12);
                card.AddChild(warnLabel);
            }

            if (slot.IsOccupied && !string.IsNullOrWhiteSpace(slot.DetailSummary))
            {
                var detailLabel = new Label
                {
                    Text = $"  {slot.DetailSummary}",
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                };
                detailLabel.AddThemeColorOverride("font_color", ModifierColor);
                detailLabel.AddThemeFontSizeOverride("font_size", 11);
                card.AddChild(detailLabel);
            }
        }
    }

    private void RenderBagSlots(DemoSessionViewModel vm)
    {
        if (_bagHeaderLabel is not null)
        {
            _bagHeaderLabel.Text = vm.BagHeaderLine;
            _bagHeaderLabel.AddThemeColorOverride("font_color", vm.IsBagFull ? WarningColor : MutedColor);
        }

        if (_bagSlotsList is null)
        {
            return;
        }

        ClearChildren(_bagSlotsList);
        foreach (DemoBagSlotViewModel cell in vm.BagSlots)
        {
            int bagSlotIndex = cell.SlotIndex;

            var card = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            card.AddThemeConstantOverride("separation", 1);
            _bagSlotsList.AddChild(card);

            var topRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            topRow.AddThemeConstantOverride("separation", 6);
            card.AddChild(topRow);

            string titleText = cell.IsEmpty
                ? string.Create(CultureInfo.InvariantCulture, $"[#{cell.SlotIndex}] {cell.DisplayName}")
                : string.Create(CultureInfo.InvariantCulture, $"[#{cell.SlotIndex}] {cell.DisplayName} x{cell.Count}");

            var titleLabel = new Label
            {
                Text = titleText,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            if (cell.IsEmpty)
            {
                titleLabel.AddThemeColorOverride("font_color", MutedColor);
            }

            topRow.AddChild(titleLabel);

            var equipBtn = new Button
            {
                Text = cell.ActionButtonText,
                Disabled = cell.IsEmpty,
            };
            equipBtn.Pressed += () => ExecuteAction(session => session.EquipFromBag(bagSlotIndex));
            topRow.AddChild(equipBtn);

            if (!cell.IsEmpty && !string.IsNullOrWhiteSpace(cell.DetailSummary))
            {
                var detailLabel = new Label
                {
                    Text = $"  {cell.DetailSummary}",
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                };
                detailLabel.AddThemeColorOverride("font_color", cell.IsEquipment ? ModifierColor : MutedColor);
                detailLabel.AddThemeFontSizeOverride("font_size", 11);
                card.AddChild(detailLabel);
            }
        }
    }
}
