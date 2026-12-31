using System.Globalization;
using Godot;
using Pal.Gameplay.TableData;
using Pal.Rpg.Demo.Runtime;

namespace Pal.Rpg.Demo.UI;

/// <summary>
/// Thin native Godot <see cref="Control"/> binding layer for <c>Pal.Rpg.Demo</c>.
/// Delegates all progression, GAS synchronization, external buff toggling, vital simulation,
/// and text resolution to pure C# <see cref="RpgDemoSession"/> and renders its read-only view model.
/// </summary>
public partial class DemoMainController : Control
{
    private static readonly Color SuccessColor = new(0.55f, 0.90f, 0.62f);
    private static readonly Color ErrorColor = new(0.98f, 0.52f, 0.48f);
    private static readonly Color WarningColor = new(1.0f, 0.78f, 0.36f);
    private static readonly Color ModifierColor = new(0.75f, 0.87f, 1.0f);
    private static readonly Color MutedColor = new(0.68f, 0.72f, 0.78f);

    private readonly HashSet<string> _collapsedAbilityIds = new(StringComparer.Ordinal);
    private readonly List<string> _characterOptionIds = [];
    private readonly List<string?> _targetSlotOptionIds = [];

    private RpgDemoSession? _session;
    private bool _isRendering;
    private int _renderedQuickLevelMax;

    // Header & feedback controls
    private Label? _titleLabel;
    private Label? _statusLabel;
    private Label? _feedbackLabel;

    // Panel 1: Progression controls
    private Label? _progressionHeaderLabel;
    private Label? _characterPromptLabel;
    private OptionButton? _characterOption;
    private Label? _levelValueLabel;
    private Label? _expValueLabel;
    private Button? _addExpSmallButton;
    private Button? _addExpLargeButton;
    private Button? _addExpMaxButton;
    private Label? _customExpLabel;
    private LineEdit? _customExpInput;
    private Button? _applyCustomExpButton;
    private Button? _testNegativeExpButton;
    private Label? _setLevelLabel;
    private HBoxContainer? _quickLevelButtonsRow;
    private LineEdit? _setLevelInput;
    private Button? _applySetLevelButton;
    private Button? _testInvalidLevelButton;
    private Label? _curveHeaderLabel;
    private TextEdit? _growthCurveText;

    // Panel 2: Attributes & Abilities controls
    private Label? _attributesHeaderLabel;
    private Label? _vitalsHeaderLabel;
    private Label? _hpLabel;
    private Label? _mpLabel;
    private Button? _damageHpButton;
    private Button? _restoreVitalsButton;
    private CheckButton? _externalBuffToggle;
    private Label? _breakdownHeaderLabel;
    private VBoxContainer? _attributeBreakdownList;
    private Label? _abilitiesHeaderLabel;
    private VBoxContainer? _abilitiesList;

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

    // Panel 4: Atomic Snapshot & Operation Log controls (#870)
    private Label? _snapshotHeaderLabel;
    private Button? _snapshotSetupHighHpButton;
    private Button? _snapshotExportButton;
    private Button? _snapshotScrambleButton;
    private Button? _snapshotRestoreButton;
    private Label? _snapshotSummaryHeaderLabel;
    private Label? _snapshotSummaryLine1Label;
    private Label? _snapshotSummaryLine2Label;
    private Label? _snapshotCompareHeaderLabel;
    private Label? _snapshotCompareLabel;
    private Label? _logHeaderLabel;
    private Button? _clearLogButton;
    private TextEdit? _operationLogText;

    public override void _Ready()
    {
        BindSceneNodes();
        InitializeSession();
    }

    private void BindSceneNodes()
    {
        _titleLabel = GetNode<Label>("%TitleLabel");
        _statusLabel = GetNode<Label>("%StatusLabel");
        _feedbackLabel = GetNode<Label>("%FeedbackLabel");

        var progressionContent = GetNode<VBoxContainer>("%ProgressionContent");
        var attributesContent = GetNode<VBoxContainer>("%AttributesContent");
        var equipmentContent = GetNode<VBoxContainer>("%EquipmentContent");
        var snapshotContent = GetNode<VBoxContainer>("%SnapshotContent");

        BuildProgressionPanel(progressionContent);
        BuildAttributesPanel(attributesContent);
        BuildEquipmentAndBagPanel(equipmentContent);
        BuildSnapshotAndLogPanel(snapshotContent);
    }

    private void BuildProgressionPanel(VBoxContainer parent)
    {
        _progressionHeaderLabel = CreateSectionHeader();
        parent.AddChild(_progressionHeaderLabel);

        var charRow = new HBoxContainer();
        charRow.AddThemeConstantOverride("separation", 8);
        parent.AddChild(charRow);

        _characterPromptLabel = new Label();
        charRow.AddChild(_characterPromptLabel);

        _characterOption = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _characterOption.ItemSelected += OnCharacterSelected;
        charRow.AddChild(_characterOption);

        _levelValueLabel = new Label();
        _levelValueLabel.AddThemeFontSizeOverride("font_size", 15);
        parent.AddChild(_levelValueLabel);

        _expValueLabel = new Label();
        parent.AddChild(_expValueLabel);

        var quickExpRow = new HBoxContainer();
        quickExpRow.AddThemeConstantOverride("separation", 6);
        parent.AddChild(quickExpRow);

        _addExpSmallButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _addExpSmallButton.Pressed += () => ExecuteAction(session => session.AddExperience(50));
        quickExpRow.AddChild(_addExpSmallButton);

        _addExpLargeButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _addExpLargeButton.Pressed += () => ExecuteAction(session => session.AddExperience(400));
        quickExpRow.AddChild(_addExpLargeButton);

        _addExpMaxButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _addExpMaxButton.Pressed += () => ExecuteAction(session => session.AddExperience(2000));
        quickExpRow.AddChild(_addExpMaxButton);

        var customExpRow = new HBoxContainer();
        customExpRow.AddThemeConstantOverride("separation", 6);
        parent.AddChild(customExpRow);

        _customExpLabel = new Label();
        customExpRow.AddChild(_customExpLabel);

        _customExpInput = new LineEdit
        {
            Text = "120",
            CustomMinimumSize = new Vector2(88, 0),
        };
        _customExpInput.TextSubmitted += text => ExecuteAction(session => session.AddExperienceFromInput(text));
        customExpRow.AddChild(_customExpInput);

        _applyCustomExpButton = new Button();
        _applyCustomExpButton.Pressed += () =>
            ExecuteAction(session => session.AddExperienceFromInput(_customExpInput?.Text));
        customExpRow.AddChild(_applyCustomExpButton);

        _testNegativeExpButton = new Button();
        _testNegativeExpButton.Pressed += () => ExecuteAction(session => session.AddExperience(-50));
        customExpRow.AddChild(_testNegativeExpButton);

        parent.AddChild(new HSeparator());

        var setLevelHeaderRow = new HBoxContainer();
        setLevelHeaderRow.AddThemeConstantOverride("separation", 6);
        parent.AddChild(setLevelHeaderRow);

        _setLevelLabel = new Label();
        setLevelHeaderRow.AddChild(_setLevelLabel);

        _setLevelInput = new LineEdit
        {
            Text = "1",
            CustomMinimumSize = new Vector2(64, 0),
        };
        _setLevelInput.TextSubmitted += text => ExecuteAction(session => session.SetLevelFromInput(text));
        setLevelHeaderRow.AddChild(_setLevelInput);

        _applySetLevelButton = new Button();
        _applySetLevelButton.Pressed += () =>
            ExecuteAction(session => session.SetLevelFromInput(_setLevelInput?.Text));
        setLevelHeaderRow.AddChild(_applySetLevelButton);

        _testInvalidLevelButton = new Button();
        _testInvalidLevelButton.Pressed += () => ExecuteAction(session => session.SetLevel(99));
        setLevelHeaderRow.AddChild(_testInvalidLevelButton);

        _quickLevelButtonsRow = new HBoxContainer();
        _quickLevelButtonsRow.AddThemeConstantOverride("separation", 6);
        parent.AddChild(_quickLevelButtonsRow);

        parent.AddChild(new HSeparator());

        _curveHeaderLabel = new Label();
        _curveHeaderLabel.AddThemeColorOverride("font_color", MutedColor);
        parent.AddChild(_curveHeaderLabel);

        _growthCurveText = new TextEdit
        {
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.None,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        parent.AddChild(_growthCurveText);
    }

    private void BuildAttributesPanel(VBoxContainer parent)
    {
        _attributesHeaderLabel = CreateSectionHeader();
        parent.AddChild(_attributesHeaderLabel);

        _vitalsHeaderLabel = new Label();
        _vitalsHeaderLabel.AddThemeColorOverride("font_color", MutedColor);
        parent.AddChild(_vitalsHeaderLabel);

        var vitalsRow = new HBoxContainer();
        vitalsRow.AddThemeConstantOverride("separation", 8);
        parent.AddChild(vitalsRow);

        var vitalsLabels = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        vitalsLabels.AddThemeConstantOverride("separation", 2);
        vitalsRow.AddChild(vitalsLabels);

        _hpLabel = new Label();
        _hpLabel.AddThemeFontSizeOverride("font_size", 14);
        vitalsLabels.AddChild(_hpLabel);

        _mpLabel = new Label();
        _mpLabel.AddThemeFontSizeOverride("font_size", 14);
        vitalsLabels.AddChild(_mpLabel);

        var vitalsButtons = new HBoxContainer();
        vitalsButtons.AddThemeConstantOverride("separation", 6);
        vitalsRow.AddChild(vitalsButtons);

        _damageHpButton = new Button();
        _damageHpButton.Pressed += () => ExecuteAction(session => session.SimulateDamageHp(RpgDemoSession.DefaultDamageAmount));
        vitalsButtons.AddChild(_damageHpButton);

        _restoreVitalsButton = new Button();
        _restoreVitalsButton.Pressed += () => ExecuteAction(session => session.RestoreFullVitals());
        vitalsButtons.AddChild(_restoreVitalsButton);

        _externalBuffToggle = new CheckButton();
        _externalBuffToggle.Toggled += OnExternalBuffToggled;
        parent.AddChild(_externalBuffToggle);

        parent.AddChild(new HSeparator());

        _breakdownHeaderLabel = new Label();
        _breakdownHeaderLabel.AddThemeColorOverride("font_color", MutedColor);
        parent.AddChild(_breakdownHeaderLabel);

        var breakdownScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.4f,
        };
        parent.AddChild(breakdownScroll);

        _attributeBreakdownList = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _attributeBreakdownList.AddThemeConstantOverride("separation", 4);
        breakdownScroll.AddChild(_attributeBreakdownList);

        parent.AddChild(new HSeparator());

        _abilitiesHeaderLabel = new Label();
        _abilitiesHeaderLabel.AddThemeColorOverride("font_color", MutedColor);
        parent.AddChild(_abilitiesHeaderLabel);

        var abilitiesScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.0f,
        };
        parent.AddChild(abilitiesScroll);

        _abilitiesList = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _abilitiesList.AddThemeConstantOverride("separation", 4);
        abilitiesScroll.AddChild(_abilitiesList);
    }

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

    private void BuildSnapshotAndLogPanel(VBoxContainer parent)
    {
        _snapshotHeaderLabel = CreateSectionHeader();
        parent.AddChild(_snapshotHeaderLabel);

        var row1 = new HBoxContainer();
        row1.AddThemeConstantOverride("separation", 6);
        parent.AddChild(row1);

        _snapshotSetupHighHpButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _snapshotSetupHighHpButton.Pressed += () => ExecuteAction(session => session.ApplyPresetDynamicMaxHpRoundTrip());
        row1.AddChild(_snapshotSetupHighHpButton);

        _snapshotExportButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _snapshotExportButton.Pressed += () => ExecuteAction(session => session.ExportSnapshot());
        row1.AddChild(_snapshotExportButton);

        var row2 = new HBoxContainer();
        row2.AddThemeConstantOverride("separation", 6);
        parent.AddChild(row2);

        _snapshotScrambleButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _snapshotScrambleButton.Pressed += () => ExecuteAction(session => session.ScrambleState());
        row2.AddChild(_snapshotScrambleButton);

        _snapshotRestoreButton = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _snapshotRestoreButton.Pressed += () => ExecuteAction(session => session.RestoreSnapshot());
        row2.AddChild(_snapshotRestoreButton);

        var summaryPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        parent.AddChild(summaryPanel);

        var summaryMargin = new MarginContainer();
        summaryMargin.AddThemeConstantOverride("margin_left", 8);
        summaryMargin.AddThemeConstantOverride("margin_top", 4);
        summaryMargin.AddThemeConstantOverride("margin_right", 8);
        summaryMargin.AddThemeConstantOverride("margin_bottom", 4);
        summaryPanel.AddChild(summaryMargin);

        var summaryBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        summaryBox.AddThemeConstantOverride("separation", 2);
        summaryMargin.AddChild(summaryBox);

        _snapshotSummaryHeaderLabel = new Label();
        _snapshotSummaryHeaderLabel.AddThemeColorOverride("font_color", MutedColor);
        _snapshotSummaryHeaderLabel.AddThemeFontSizeOverride("font_size", 12);
        summaryBox.AddChild(_snapshotSummaryHeaderLabel);

        _snapshotSummaryLine1Label = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _snapshotSummaryLine1Label.AddThemeFontSizeOverride("font_size", 12);
        summaryBox.AddChild(_snapshotSummaryLine1Label);

        _snapshotSummaryLine2Label = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
        };
        _snapshotSummaryLine2Label.AddThemeColorOverride("font_color", ModifierColor);
        _snapshotSummaryLine2Label.AddThemeFontSizeOverride("font_size", 12);
        summaryBox.AddChild(_snapshotSummaryLine2Label);

        _snapshotCompareHeaderLabel = new Label();
        _snapshotCompareHeaderLabel.AddThemeColorOverride("font_color", MutedColor);
        _snapshotCompareHeaderLabel.AddThemeFontSizeOverride("font_size", 12);
        summaryBox.AddChild(_snapshotCompareHeaderLabel);

        _snapshotCompareLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _snapshotCompareLabel.AddThemeFontSizeOverride("font_size", 11);
        summaryBox.AddChild(_snapshotCompareLabel);

        parent.AddChild(new HSeparator());

        var logHeaderRow = new HBoxContainer();
        logHeaderRow.AddThemeConstantOverride("separation", 8);
        parent.AddChild(logHeaderRow);

        _logHeaderLabel = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        logHeaderRow.AddChild(_logHeaderLabel);

        _clearLogButton = new Button();
        _clearLogButton.Pressed += OnClearLogPressed;
        logHeaderRow.AddChild(_clearLogButton);

        _operationLogText = new TextEdit
        {
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        parent.AddChild(_operationLogText);
    }

    private static Label CreateSectionHeader()
    {
        var label = new Label();
        label.AddThemeFontSizeOverride("font_size", 16);
        return label;
    }

    private void InitializeSession()
    {
        try
        {
            string projectDir = ProjectSettings.GlobalizePath("res://");
            TableDatabase database = DemoTableDataLoader.LoadFromRepositoryRoot(projectDir);
            _session = new RpgDemoSession(database);
            ApplyStaticTexts(_session.Texts);
            RenderViewModel(_session.BuildViewModel());
        }
        catch (Exception ex) when (ex is TableDataLoadException or DirectoryNotFoundException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
        {
            if (_statusLabel is not null)
            {
                _statusLabel.Text = $"TableData load error: {ex.Message}";
            }

            if (_feedbackLabel is not null)
            {
                _feedbackLabel.Text = ex.Message;
                _feedbackLabel.AddThemeColorOverride("font_color", ErrorColor);
            }
        }
    }

    private void ApplyStaticTexts(DemoUiTexts texts)
    {
        SetText(_titleLabel, texts.WindowTitle);
        SetText(_progressionHeaderLabel, texts.PanelProgressionTitle);
        SetText(_characterPromptLabel, texts.CharacterLabel);
        SetText(_addExpSmallButton, texts.AddExpSmallButton);
        SetText(_addExpLargeButton, texts.AddExpLargeButton);
        SetText(_addExpMaxButton, texts.AddExpMaxButton);
        SetText(_customExpLabel, texts.CustomExpLabel);
        SetText(_applyCustomExpButton, texts.CustomExpApplyButton);
        SetText(_testNegativeExpButton, texts.TestNegativeExpButton);
        SetText(_setLevelLabel, texts.SetLevelLabel);
        SetText(_applySetLevelButton, texts.SetLevelApplyButton);
        SetText(_testInvalidLevelButton, texts.TestInvalidLevelButton);
        SetText(_curveHeaderLabel, texts.CurveHeader);

        SetText(_attributesHeaderLabel, texts.PanelAttributesTitle);
        SetText(_vitalsHeaderLabel, texts.VitalsHeader);
        SetText(_damageHpButton, texts.DamageHpButton);
        SetText(_restoreVitalsButton, texts.RestoreVitalsButton);
        SetText(_externalBuffToggle, texts.ExternalBuffToggle);
        SetText(_breakdownHeaderLabel, texts.BreakdownHeader);
        SetText(_abilitiesHeaderLabel, texts.AbilitiesHeader);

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

        SetText(_snapshotHeaderLabel, texts.PanelSnapshotTitle);
        SetText(_snapshotSetupHighHpButton, texts.SnapshotSetupHighHpButton);
        SetText(_snapshotExportButton, texts.SnapshotExportButton);
        SetText(_snapshotScrambleButton, texts.SnapshotScrambleButton);
        SetText(_snapshotRestoreButton, texts.SnapshotRestoreButton);
        SetText(_snapshotSummaryHeaderLabel, texts.SnapshotSummaryHeader);
        SetText(_snapshotCompareHeaderLabel, texts.SnapshotCompareHeader);
        SetText(_logHeaderLabel, texts.LogHeader);
        SetText(_clearLogButton, texts.ClearLogButton);
    }

    private void ExecuteAction(Func<RpgDemoSession, DemoActionResult> action)
    {
        if (_session is null || _isRendering)
        {
            return;
        }

        _ = action(_session);
        RenderViewModel(_session.BuildViewModel());
    }

    private void OnCharacterSelected(long index)
    {
        if (_session is null || _isRendering)
        {
            return;
        }

        int idx = (int)index;
        if (idx < 0 || idx >= _characterOptionIds.Count)
        {
            return;
        }

        string characterId = _characterOptionIds[idx];
        _ = _session.SelectCharacter(characterId);
        RenderViewModel(_session.BuildViewModel());
    }

    private void OnExternalBuffToggled(bool toggledOn)
    {
        if (_session is null || _isRendering)
        {
            return;
        }

        _ = _session.SetExternalBuffEnabled(toggledOn);
        RenderViewModel(_session.BuildViewModel());
    }

    private void OnClearLogPressed()
    {
        if (_session is null || _isRendering)
        {
            return;
        }

        _session.ClearOperationLog();
        RenderViewModel(_session.BuildViewModel());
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

    private void OnAbilityTogglePressed(string abilityId)
    {
        if (_session is null)
        {
            return;
        }

        if (!_collapsedAbilityIds.Add(abilityId))
        {
            _collapsedAbilityIds.Remove(abilityId);
        }

        RenderViewModel(_session.BuildViewModel());
    }

    private void RenderViewModel(DemoSessionViewModel vm)
    {
        _isRendering = true;
        try
        {
            SetText(_statusLabel, vm.StatusLine);

            if (_feedbackLabel is not null)
            {
                string prefix = vm.LastFeedback.IsSuccess ? vm.Texts.OkPrefix : vm.Texts.ErrPrefix;
                _feedbackLabel.Text = $"{prefix} {vm.LastFeedback.Message}";
                _feedbackLabel.AddThemeColorOverride("font_color", vm.LastFeedback.IsSuccess ? SuccessColor : ErrorColor);
            }

            SyncCharacterSelector(vm);
            SyncQuickLevelButtons(vm.MaxLevel);

            string maxBadge = vm.IsMaxLevel ? $"  [{vm.Texts.MaxLevelBadge}]" : string.Empty;
            SetText(_levelValueLabel, string.Create(
                CultureInfo.InvariantCulture,
                $"{vm.Texts.LevelLabel}: Lv.{vm.Level} / {vm.MaxLevel}{maxBadge}"));
            SetText(_expValueLabel, string.Create(
                CultureInfo.InvariantCulture,
                $"{vm.Texts.ExpLabel}: {vm.CurrentExp} / {vm.ExpToNextLevel}"));

            if (_setLevelInput is not null)
            {
                _setLevelInput.Text = vm.Level.ToString(CultureInfo.InvariantCulture);
            }

            if (_growthCurveText is not null)
            {
                _growthCurveText.Text = vm.GrowthCurveText;
            }

            SetText(_hpLabel, vm.Vitals.HpLine);
            SetText(_mpLabel, vm.Vitals.MpLine);

            if (_externalBuffToggle is not null)
            {
                _externalBuffToggle.ButtonPressed = vm.IsExternalBuffActive;
            }

            RenderAttributeBreakdowns(vm);
            RenderGrantedAbilities(vm);
            SyncTargetSlotSelector(vm);
            RenderEquipmentSlots(vm);
            RenderBagSlots(vm);
            RenderSnapshotSummary(vm);

            if (_operationLogText is not null)
            {
                _operationLogText.Text = string.Join("\n", vm.OperationLog);
            }
        }
        finally
        {
            _isRendering = false;
        }
    }

    private void SyncCharacterSelector(DemoSessionViewModel vm)
    {
        if (_characterOption is null)
        {
            return;
        }

        if (_characterOptionIds.Count != vm.Characters.Count)
        {
            _characterOption.Clear();
            _characterOptionIds.Clear();
            foreach (DemoCharacterOption option in vm.Characters)
            {
                _characterOptionIds.Add(option.CharacterId);
                _characterOption.AddItem(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{option.DisplayName} [{option.CharacterId}] (Lv.1..{option.MaxLevel})"));
            }
        }

        int selectedIndex = _characterOptionIds.FindIndex(id => string.Equals(id, vm.SelectedCharacterId, StringComparison.Ordinal));
        if (selectedIndex >= 0 && _characterOption.Selected != selectedIndex)
        {
            _characterOption.Selected = selectedIndex;
        }
    }

    private void SyncQuickLevelButtons(int maxLevel)
    {
        if (_quickLevelButtonsRow is null || _renderedQuickLevelMax == maxLevel)
        {
            return;
        }

        ClearChildren(_quickLevelButtonsRow);
        for (int lv = 1; lv <= maxLevel; lv++)
        {
            int targetLevel = lv;
            var btn = new Button
            {
                Text = string.Create(CultureInfo.InvariantCulture, $"Lv.{targetLevel}"),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            btn.Pressed += () => ExecuteAction(session => session.SetLevel(targetLevel));
            _quickLevelButtonsRow.AddChild(btn);
        }

        _renderedQuickLevelMax = maxLevel;
    }

    private void RenderAttributeBreakdowns(DemoSessionViewModel vm)
    {
        if (_attributeBreakdownList is null)
        {
            return;
        }

        ClearChildren(_attributeBreakdownList);
        foreach (DemoAttributeBreakdownViewModel attr in vm.GrowthAttributes)
        {
            var entryBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            entryBox.AddThemeConstantOverride("separation", 1);
            _attributeBreakdownList.AddChild(entryBox);

            var summaryLabel = new Label
            {
                Text = attr.SummaryLine,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            entryBox.AddChild(summaryLabel);

            if (attr.Modifiers.Count == 0)
            {
                var noneLabel = new Label
                {
                    Text = $"  • {vm.Texts.NoModifiersLabel}",
                };
                noneLabel.AddThemeColorOverride("font_color", MutedColor);
                noneLabel.AddThemeFontSizeOverride("font_size", 12);
                entryBox.AddChild(noneLabel);
            }
            else
            {
                foreach (DemoAttributeModifierItem mod in attr.Modifiers)
                {
                    var modLabel = new Label
                    {
                        Text = mod.FormattedLine,
                        AutowrapMode = TextServer.AutowrapMode.WordSmart,
                    };
                    modLabel.AddThemeColorOverride("font_color", ModifierColor);
                    modLabel.AddThemeFontSizeOverride("font_size", 12);
                    entryBox.AddChild(modLabel);
                }
            }
        }
    }

    private void RenderGrantedAbilities(DemoSessionViewModel vm)
    {
        if (_abilitiesList is null)
        {
            return;
        }

        ClearChildren(_abilitiesList);
        if (vm.GrantedAbilities.Count == 0)
        {
            var emptyLabel = new Label
            {
                Text = vm.Texts.NoAbilitiesLabel,
            };
            emptyLabel.AddThemeColorOverride("font_color", MutedColor);
            _abilitiesList.AddChild(emptyLabel);
            return;
        }

        foreach (DemoGrantedAbilityViewModel ability in vm.GrantedAbilities)
        {
            bool isExpanded = !_collapsedAbilityIds.Contains(ability.AbilityId);
            string marker = isExpanded ? "▼" : "▶";
            string abilityId = ability.AbilityId;

            var card = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            card.AddThemeConstantOverride("separation", 2);
            _abilitiesList.AddChild(card);

            var toggleBtn = new Button
            {
                Text = $"{marker} {ability.HeaderLine}",
                Alignment = HorizontalAlignment.Left,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            toggleBtn.Pressed += () => OnAbilityTogglePressed(abilityId);
            card.AddChild(toggleBtn);

            if (isExpanded)
            {
                if (!string.IsNullOrWhiteSpace(ability.Description))
                {
                    var descLabel = new Label
                    {
                        Text = $"  {ability.Description}",
                        AutowrapMode = TextServer.AutowrapMode.WordSmart,
                    };
                    descLabel.AddThemeColorOverride("font_color", MutedColor);
                    descLabel.AddThemeFontSizeOverride("font_size", 12);
                    card.AddChild(descLabel);
                }

                foreach (DemoAbilityGrantSourceItem grant in ability.Grants)
                {
                    var grantLabel = new Label
                    {
                        Text = grant.FormattedLine,
                        AutowrapMode = TextServer.AutowrapMode.WordSmart,
                    };
                    grantLabel.AddThemeColorOverride("font_color", ModifierColor);
                    grantLabel.AddThemeFontSizeOverride("font_size", 12);
                    card.AddChild(grantLabel);
                }
            }
        }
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

            string itemLabel = slot.IsOccupied
                ? $"{slot.EquippedDisplayName}"
                : slot.EquippedDisplayName;
            string headerText = string.Create(
                CultureInfo.InvariantCulture,
                $"[{slot.SlotDisplayName}/{slot.SlotId}] {itemLabel}");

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

    private void RenderSnapshotSummary(DemoSessionViewModel vm)
    {
        if (_snapshotRestoreButton is not null)
        {
            _snapshotRestoreButton.Disabled = !vm.Snapshot.HasSnapshot;
        }

        if (_snapshotSummaryLine1Label is not null)
        {
            _snapshotSummaryLine1Label.Text = vm.Snapshot.Line1;
            _snapshotSummaryLine1Label.AddThemeColorOverride(
                "font_color",
                vm.Snapshot.HasSnapshot ? SuccessColor : MutedColor);
        }

        if (_snapshotSummaryLine2Label is not null)
        {
            bool showLine2 = vm.Snapshot.HasSnapshot && !string.IsNullOrWhiteSpace(vm.Snapshot.Line2);
            _snapshotSummaryLine2Label.Visible = showLine2;
            _snapshotSummaryLine2Label.Text = showLine2 ? vm.Snapshot.Line2 : string.Empty;
            _snapshotSummaryLine2Label.AddThemeColorOverride(
                "font_color",
                vm.Snapshot.DerivedGasGrantCount == 0 ? ModifierColor : ErrorColor);
        }

        if (_snapshotCompareLabel is not null)
        {
            bool hasCompare = !string.IsNullOrWhiteSpace(vm.Snapshot.LastRestoreComparisonLine);
            _snapshotCompareLabel.Text = hasCompare
                ? vm.Snapshot.LastRestoreComparisonLine!
                : vm.Texts.SnapshotCompareNone;
            _snapshotCompareLabel.AddThemeColorOverride(
                "font_color",
                hasCompare ? SuccessColor : MutedColor);
        }
    }

    private static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static void SetText(Label? label, string text)
    {
        if (label is not null)
        {
            label.Text = text;
        }
    }

    private static void SetText(Button? button, string text)
    {
        if (button is not null)
        {
            button.Text = text;
        }
    }
}
