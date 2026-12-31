using Godot;
using Pal.Rpg.Demo.Runtime;

namespace Pal.Rpg.Demo.UI;

public partial class DemoMainController
{
    private readonly HashSet<string> _collapsedAbilityIds = new(StringComparer.Ordinal);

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

    private void ApplyAttributesPanelTexts(DemoUiTexts texts)
    {
        SetText(_attributesHeaderLabel, texts.PanelAttributesTitle);
        SetText(_vitalsHeaderLabel, texts.VitalsHeader);
        SetText(_damageHpButton, texts.DamageHpButton);
        SetText(_restoreVitalsButton, texts.RestoreVitalsButton);
        SetText(_externalBuffToggle, texts.ExternalBuffToggle);
        SetText(_breakdownHeaderLabel, texts.BreakdownHeader);
        SetText(_abilitiesHeaderLabel, texts.AbilitiesHeader);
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

    private void RenderAttributesPanel(DemoSessionViewModel vm)
    {
        SetText(_hpLabel, vm.Vitals.HpLine);
        SetText(_mpLabel, vm.Vitals.MpLine);

        if (_externalBuffToggle is not null)
        {
            _externalBuffToggle.ButtonPressed = vm.IsExternalBuffActive;
        }

        RenderAttributeBreakdowns(vm);
        RenderGrantedAbilities(vm);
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
}
