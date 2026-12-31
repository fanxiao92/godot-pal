using System.Globalization;
using Godot;
using Pal.Rpg.Demo.Runtime;

namespace Pal.Rpg.Demo.UI;

public partial class DemoMainController
{
    private readonly List<string> _characterOptionIds = [];
    private int _renderedQuickLevelMax;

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

    private void ApplyProgressionPanelTexts(DemoUiTexts texts)
    {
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

    private void RenderProgressionPanel(DemoSessionViewModel vm)
    {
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
}
