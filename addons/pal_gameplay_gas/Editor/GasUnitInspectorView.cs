#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Thin inspected-unit view inside <see cref="GasPlaygroundPanelView"/> rendering pure .NET
/// <see cref="GasPlaygroundUnitSnapshot"/> data across three sub-tabs (Attributes, Tags, Effects)
/// and forwarding every mutation directly to <see cref="GasPlaygroundSession"/>.
/// </summary>
[Tool]
public partial class GasUnitInspectorView : VBoxContainer
{
    private readonly List<string> _attributeIds = new();
    private readonly List<AttributeBreakdown> _breakdowns = new();
    private readonly List<string> _declaredTags = new();
    private readonly List<GasPlaygroundTagGrantInfo> _tagGrants = new();
    private readonly List<string> _availableEffectIds = new();
    private readonly List<ActiveEffectInstance> _effectiveEffects = new();
    private readonly List<ActiveEffectInstance> _suppressedEffects = new();

    private Label _inspectedUnitHeaderLabel = null!;
    private TabContainer _sectionTabs = null!;

    // Attributes section
    private Tree _attributesTree = null!;
    private OptionButton _attributeOption = null!;
    private LineEdit _baseValueEdit = null!;
    private Button _applyBaseValueButton = null!;

    // Tags section
    private Label _activeTagsSummaryLabel = null!;
    private Tree _tagsTree = null!;
    private OptionButton _declaredTagOption = null!;
    private LineEdit _tagInputEdit = null!;
    private LineEdit _tagSourceIdEdit = null!;
    private LineEdit _tagSourceCategoryEdit = null!;
    private Button _grantTagButton = null!;
    private Button _revokeSelectedTagHandleButton = null!;
    private Button _revokeTagsBySourceButton = null!;

    // Effects section
    private Label _effectiveEffectsHeaderLabel = null!;
    private Tree _effectiveEffectsTree = null!;
    private Label _suppressedEffectsHeaderLabel = null!;
    private Tree _suppressedEffectsTree = null!;
    private Button _revokeSelectedEffectHandleButton = null!;
    private Button _revokeEffectsBySourceButton = null!;
    private OptionButton _effectIdOption = null!;
    private LineEdit _effectSourceIdEdit = null!;
    private LineEdit _effectSourceCategoryEdit = null!;
    private OptionButton _durationModeOption = null!;
    private SpinBox _durationStepsSpinBox = null!;
    private LineEdit _effectParametersEdit = null!;
    private Button _applyEffectButton = null!;

    private GasPlaygroundSession? _session;
    private Action<string>? _reportFeedback;
    private ActiveEffectInstance? _lastSelectedEffect;
    private bool _isRefreshing;
    private bool _isCleanedUp;

    public GasUnitInspectorView()
    {
        Name = "UnitInspectorView";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        BuildUi();
    }

    public Label InspectedUnitHeaderLabel => _inspectedUnitHeaderLabel;

    public TabContainer SectionTabs => _sectionTabs;

    public Tree AttributesTree => _attributesTree;

    public OptionButton AttributeOption => _attributeOption;

    public LineEdit BaseValueEdit => _baseValueEdit;

    public Button ApplyBaseValueButton => _applyBaseValueButton;

    public Label ActiveTagsSummaryLabel => _activeTagsSummaryLabel;

    public Tree TagsTree => _tagsTree;

    public OptionButton DeclaredTagOption => _declaredTagOption;

    public LineEdit TagInputEdit => _tagInputEdit;

    public LineEdit TagSourceIdEdit => _tagSourceIdEdit;

    public LineEdit TagSourceCategoryEdit => _tagSourceCategoryEdit;

    public Button GrantTagButton => _grantTagButton;

    public Button RevokeSelectedTagHandleButton => _revokeSelectedTagHandleButton;

    public Button RevokeTagsBySourceButton => _revokeTagsBySourceButton;

    public Tree EffectiveEffectsTree => _effectiveEffectsTree;

    public Tree SuppressedEffectsTree => _suppressedEffectsTree;

    public Button RevokeSelectedEffectHandleButton => _revokeSelectedEffectHandleButton;

    public Button RevokeEffectsBySourceButton => _revokeEffectsBySourceButton;

    public OptionButton EffectIdOption => _effectIdOption;

    public LineEdit EffectSourceIdEdit => _effectSourceIdEdit;

    public LineEdit EffectSourceCategoryEdit => _effectSourceCategoryEdit;

    public OptionButton DurationModeOption => _durationModeOption;

    public SpinBox DurationStepsSpinBox => _durationStepsSpinBox;

    public LineEdit EffectParametersEdit => _effectParametersEdit;

    public Button ApplyEffectButton => _applyEffectButton;

    public void Bind(GasPlaygroundSession? session, Action<string>? reportFeedback)
    {
        _session = session;
        _reportFeedback = reportFeedback;
    }

    public void Refresh(GasPlaygroundSession? session)
    {
        if (_isCleanedUp)
        {
            return;
        }

        _session = session;
        _isRefreshing = true;
        try
        {
            GasPlaygroundUnitSnapshot? snapshot = session is { IsReady: true }
                ? session.GetInspectedUnitSnapshot()
                : null;

            _inspectedUnitHeaderLabel.Text = snapshot is null
                ? "Inspected Unit: (none)"
                : $"Inspected Unit: {snapshot.DisplayName} [{snapshot.UnitId}] ({snapshot.Kind})";

            RefreshAttributes(snapshot);
            RefreshTags(session, snapshot);
            RefreshEffects(session, snapshot);
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    public bool SelectAttributeForEdit(string attributeId)
    {
        for (int i = 0; i < _attributeIds.Count; i++)
        {
            if (string.Equals(_attributeIds[i], attributeId, StringComparison.OrdinalIgnoreCase))
            {
                _attributeOption.Selected = i;
                if (i < _breakdowns.Count)
                {
                    _baseValueEdit.Text = GasPlaygroundInputParser.FormatNumber(_breakdowns[i].BaseValue);
                }

                return true;
            }
        }

        return false;
    }

    public bool SelectEffectForApply(string effectId)
    {
        for (int i = 0; i < _availableEffectIds.Count; i++)
        {
            if (string.Equals(_availableEffectIds[i], effectId, StringComparison.OrdinalIgnoreCase))
            {
                _effectIdOption.Selected = i;
                return true;
            }
        }

        return false;
    }

    public bool SelectTagGrantRow(int index)
    {
        if (_isCleanedUp || index < 0 || index >= _tagGrants.Count)
        {
            return false;
        }

        TreeItem? row = GetTreeChildAt(_tagsTree, index);
        if (row is null)
        {
            return false;
        }

        row.Select(0);
        return true;
    }

    public bool SelectEffectiveEffectRow(int index)
    {
        if (_isCleanedUp || index < 0 || index >= _effectiveEffects.Count)
        {
            return false;
        }

        TreeItem? row = GetTreeChildAt(_effectiveEffectsTree, index);
        if (row is null)
        {
            return false;
        }

        row.Select(0);
        _lastSelectedEffect = _effectiveEffects[index];
        return true;
    }

    public bool SelectSuppressedEffectRow(int index)
    {
        if (_isCleanedUp || index < 0 || index >= _suppressedEffects.Count)
        {
            return false;
        }

        TreeItem? row = GetTreeChildAt(_suppressedEffectsTree, index);
        if (row is null)
        {
            return false;
        }

        row.Select(0);
        _lastSelectedEffect = _suppressedEffects[index];
        return true;
    }

    private static TreeItem? GetTreeChildAt(Tree tree, int index)
    {
        TreeItem? root = tree.GetRoot();
        if (root is null)
        {
            return null;
        }

        TreeItem? current = root.GetFirstChild();
        int i = 0;
        while (current is not null)
        {
            if (i == index)
            {
                return current;
            }

            i++;
            current = current.GetNext();
        }

        return null;
    }

    public void Cleanup()
    {
        if (_isCleanedUp)
        {
            return;
        }

        _isCleanedUp = true;
        _session = null;
        _reportFeedback = null;
        _lastSelectedEffect = null;
        _attributeIds.Clear();
        _breakdowns.Clear();
        _declaredTags.Clear();
        _tagGrants.Clear();
        _availableEffectIds.Clear();
        _effectiveEffects.Clear();
        _suppressedEffects.Clear();

        if (_attributesTree is not null && GodotObject.IsInstanceValid(_attributesTree))
        {
            _attributesTree.ItemSelected -= OnAttributeRowSelected;
        }

        if (_attributeOption is not null && GodotObject.IsInstanceValid(_attributeOption))
        {
            _attributeOption.ItemSelected -= OnAttributeOptionSelected;
        }

        if (_applyBaseValueButton is not null && GodotObject.IsInstanceValid(_applyBaseValueButton))
        {
            _applyBaseValueButton.Pressed -= OnApplyBaseValuePressed;
        }

        if (_declaredTagOption is not null && GodotObject.IsInstanceValid(_declaredTagOption))
        {
            _declaredTagOption.ItemSelected -= OnDeclaredTagPicked;
        }

        if (_grantTagButton is not null && GodotObject.IsInstanceValid(_grantTagButton))
        {
            _grantTagButton.Pressed -= OnGrantTagPressed;
        }

        if (_revokeSelectedTagHandleButton is not null && GodotObject.IsInstanceValid(_revokeSelectedTagHandleButton))
        {
            _revokeSelectedTagHandleButton.Pressed -= OnRevokeSelectedTagHandlePressed;
        }

        if (_revokeTagsBySourceButton is not null && GodotObject.IsInstanceValid(_revokeTagsBySourceButton))
        {
            _revokeTagsBySourceButton.Pressed -= OnRevokeTagsBySourcePressed;
        }

        if (_effectiveEffectsTree is not null && GodotObject.IsInstanceValid(_effectiveEffectsTree))
        {
            _effectiveEffectsTree.ItemSelected -= OnEffectiveEffectSelected;
        }

        if (_suppressedEffectsTree is not null && GodotObject.IsInstanceValid(_suppressedEffectsTree))
        {
            _suppressedEffectsTree.ItemSelected -= OnSuppressedEffectSelected;
        }

        if (_revokeSelectedEffectHandleButton is not null && GodotObject.IsInstanceValid(_revokeSelectedEffectHandleButton))
        {
            _revokeSelectedEffectHandleButton.Pressed -= OnRevokeSelectedEffectHandlePressed;
        }

        if (_revokeEffectsBySourceButton is not null && GodotObject.IsInstanceValid(_revokeEffectsBySourceButton))
        {
            _revokeEffectsBySourceButton.Pressed -= OnRevokeEffectsBySourcePressed;
        }

        if (_durationModeOption is not null && GodotObject.IsInstanceValid(_durationModeOption))
        {
            _durationModeOption.ItemSelected -= OnDurationModeChanged;
        }

        if (_applyEffectButton is not null && GodotObject.IsInstanceValid(_applyEffectButton))
        {
            _applyEffectButton.Pressed -= OnApplyEffectPressed;
        }
    }

    public override void _ExitTree()
    {
        Cleanup();
    }

    private void BuildUi()
    {
        _inspectedUnitHeaderLabel = new Label
        {
            Name = "InspectedUnitHeaderLabel",
            Text = "Inspected Unit: (none)",
        };
        AddChild(_inspectedUnitHeaderLabel);

        _sectionTabs = new TabContainer
        {
            Name = "UnitInspectorTabs",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        AddChild(_sectionTabs);

        _sectionTabs.AddChild(BuildAttributesTab());
        _sectionTabs.SetTabTitle(0, "Attributes");

        _sectionTabs.AddChild(BuildTagsTab());
        _sectionTabs.SetTabTitle(1, "Tags");

        _sectionTabs.AddChild(BuildEffectsTab());
        _sectionTabs.SetTabTitle(2, "Effects");
    }

    private Control BuildAttributesTab()
    {
        var tab = new VBoxContainer
        {
            Name = "AttributesTab",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };

        _attributesTree = new Tree
        {
            Name = "AttributesTree",
            Columns = 8,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 120),
        };
        _attributesTree.SetColumnTitle(0, "Attribute");
        _attributesTree.SetColumnTitle(1, "Base");
        _attributesTree.SetColumnTitle(2, "Add");
        _attributesTree.SetColumnTitle(3, "Mult");
        _attributesTree.SetColumnTitle(4, "Override");
        _attributesTree.SetColumnTitle(5, "Raw");
        _attributesTree.SetColumnTitle(6, "Current");
        _attributesTree.SetColumnTitle(7, "Active Modifiers (Handle @ Source)");
        _attributesTree.SetColumnExpand(0, false);
        _attributesTree.SetColumnCustomMinimumWidth(0, 90);
        for (int col = 1; col <= 6; col++)
        {
            _attributesTree.SetColumnExpand(col, false);
            _attributesTree.SetColumnCustomMinimumWidth(col, 68);
        }

        _attributesTree.SetColumnExpand(7, true);
        _attributesTree.ItemSelected += OnAttributeRowSelected;
        tab.AddChild(_attributesTree);

        var editRow = new HBoxContainer { Name = "BaseValueEditRow" };
        editRow.AddChild(new Label { Text = "Edit In-Memory BaseValue:" });

        _attributeOption = new OptionButton
        {
            Name = "AttributeOption",
            CustomMinimumSize = new Vector2(120, 0),
        };
        _attributeOption.ItemSelected += OnAttributeOptionSelected;
        editRow.AddChild(_attributeOption);

        _baseValueEdit = new LineEdit
        {
            Name = "BaseValueEdit",
            PlaceholderText = "BaseValue",
            CustomMinimumSize = new Vector2(100, 0),
        };
        editRow.AddChild(_baseValueEdit);

        _applyBaseValueButton = new Button
        {
            Name = "ApplyBaseValueButton",
            Text = "Set BaseValue",
        };
        _applyBaseValueButton.Pressed += OnApplyBaseValuePressed;
        editRow.AddChild(_applyBaseValueButton);

        tab.AddChild(editRow);
        return tab;
    }

    private Control BuildTagsTab()
    {
        var tab = new VBoxContainer
        {
            Name = "TagsTab",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };

        _activeTagsSummaryLabel = new Label
        {
            Name = "ActiveTagsSummaryLabel",
            Text = "Active Tags: (none)",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        tab.AddChild(_activeTagsSummaryLabel);

        _tagsTree = new Tree
        {
            Name = "TagsTree",
            Columns = 4,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 100),
        };
        _tagsTree.SetColumnTitle(0, "Handle");
        _tagsTree.SetColumnTitle(1, "Tag");
        _tagsTree.SetColumnTitle(2, "GrantSource");
        _tagsTree.SetColumnTitle(3, "Origin");
        _tagsTree.SetColumnExpand(0, false);
        _tagsTree.SetColumnCustomMinimumWidth(0, 70);
        _tagsTree.SetColumnExpand(1, true);
        _tagsTree.SetColumnExpand(2, true);
        _tagsTree.SetColumnExpand(3, false);
        _tagsTree.SetColumnCustomMinimumWidth(3, 95);
        tab.AddChild(_tagsTree);

        var grantRow = new HBoxContainer { Name = "TagGrantRow" };
        _declaredTagOption = new OptionButton
        {
            Name = "DeclaredTagOption",
            CustomMinimumSize = new Vector2(130, 0),
        };
        _declaredTagOption.ItemSelected += OnDeclaredTagPicked;
        grantRow.AddChild(_declaredTagOption);

        _tagInputEdit = new LineEdit
        {
            Name = "TagInputEdit",
            PlaceholderText = "Tag (e.g. State.Burning)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        grantRow.AddChild(_tagInputEdit);

        _tagSourceIdEdit = new LineEdit
        {
            Name = "TagSourceIdEdit",
            PlaceholderText = "GrantSource Id",
            Text = "playground.manual",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        grantRow.AddChild(_tagSourceIdEdit);

        _tagSourceCategoryEdit = new LineEdit
        {
            Name = "TagSourceCategoryEdit",
            PlaceholderText = "Category",
            CustomMinimumSize = new Vector2(90, 0),
        };
        grantRow.AddChild(_tagSourceCategoryEdit);

        _grantTagButton = new Button
        {
            Name = "GrantTagButton",
            Text = "Grant Tag",
        };
        _grantTagButton.Pressed += OnGrantTagPressed;
        grantRow.AddChild(_grantTagButton);
        tab.AddChild(grantRow);

        var revokeRow = new HBoxContainer { Name = "TagRevokeRow" };
        _revokeSelectedTagHandleButton = new Button
        {
            Name = "RevokeSelectedTagHandleButton",
            Text = "Revoke Selected Direct Tag (Handle)",
        };
        _revokeSelectedTagHandleButton.Pressed += OnRevokeSelectedTagHandlePressed;
        revokeRow.AddChild(_revokeSelectedTagHandleButton);

        _revokeTagsBySourceButton = new Button
        {
            Name = "RevokeTagsBySourceButton",
            Text = "Revoke All By Source",
        };
        _revokeTagsBySourceButton.Pressed += OnRevokeTagsBySourcePressed;
        revokeRow.AddChild(_revokeTagsBySourceButton);
        tab.AddChild(revokeRow);

        return tab;
    }

    private Control BuildEffectsTab()
    {
        var tab = new VBoxContainer
        {
            Name = "EffectsTab",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };

        var listsSplit = new HSplitContainer
        {
            Name = "EffectsListsSplit",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };

        var effectiveBox = new VBoxContainer
        {
            Name = "EffectiveEffectsBox",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _effectiveEffectsHeaderLabel = new Label
        {
            Name = "EffectiveEffectsHeaderLabel",
            Text = "Effective Effects (0)",
        };
        effectiveBox.AddChild(_effectiveEffectsHeaderLabel);

        _effectiveEffectsTree = CreateEffectTree("EffectiveEffectsTree");
        _effectiveEffectsTree.ItemSelected += OnEffectiveEffectSelected;
        effectiveBox.AddChild(_effectiveEffectsTree);
        listsSplit.AddChild(effectiveBox);

        var suppressedBox = new VBoxContainer
        {
            Name = "SuppressedEffectsBox",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _suppressedEffectsHeaderLabel = new Label
        {
            Name = "SuppressedEffectsHeaderLabel",
            Text = "Suppressed Effects (0)",
        };
        suppressedBox.AddChild(_suppressedEffectsHeaderLabel);

        _suppressedEffectsTree = CreateEffectTree("SuppressedEffectsTree");
        _suppressedEffectsTree.ItemSelected += OnSuppressedEffectSelected;
        suppressedBox.AddChild(_suppressedEffectsTree);
        listsSplit.AddChild(suppressedBox);

        tab.AddChild(listsSplit);

        var revokeRow = new HBoxContainer { Name = "EffectRevokeRow" };
        _revokeSelectedEffectHandleButton = new Button
        {
            Name = "RevokeSelectedEffectHandleButton",
            Text = "Revoke Selected Handle",
        };
        _revokeSelectedEffectHandleButton.Pressed += OnRevokeSelectedEffectHandlePressed;
        revokeRow.AddChild(_revokeSelectedEffectHandleButton);

        _revokeEffectsBySourceButton = new Button
        {
            Name = "RevokeEffectsBySourceButton",
            Text = "Revoke Selected / Input Source",
        };
        _revokeEffectsBySourceButton.Pressed += OnRevokeEffectsBySourcePressed;
        revokeRow.AddChild(_revokeEffectsBySourceButton);
        tab.AddChild(revokeRow);

        var applyRow1 = new HBoxContainer { Name = "EffectApplyRow1" };
        applyRow1.AddChild(new Label { Text = "Effect:" });
        _effectIdOption = new OptionButton
        {
            Name = "EffectIdOption",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        applyRow1.AddChild(_effectIdOption);

        _effectSourceIdEdit = new LineEdit
        {
            Name = "EffectSourceIdEdit",
            PlaceholderText = "GrantSource Id",
            Text = "playground.manual",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        applyRow1.AddChild(_effectSourceIdEdit);

        _effectSourceCategoryEdit = new LineEdit
        {
            Name = "EffectSourceCategoryEdit",
            PlaceholderText = "Category",
            CustomMinimumSize = new Vector2(90, 0),
        };
        applyRow1.AddChild(_effectSourceCategoryEdit);
        tab.AddChild(applyRow1);

        var applyRow2 = new HBoxContainer { Name = "EffectApplyRow2" };
        applyRow2.AddChild(new Label { Text = "Duration:" });
        _durationModeOption = new OptionButton
        {
            Name = "DurationModeOption",
            CustomMinimumSize = new Vector2(140, 0),
        };
        _durationModeOption.AddItem("Default", (int)GasEffectDurationOverrideMode.Default);
        _durationModeOption.AddItem("Permanent (Infinite)", (int)GasEffectDurationOverrideMode.Infinite);
        _durationModeOption.AddItem("Positive Steps", (int)GasEffectDurationOverrideMode.PositiveSteps);
        _durationModeOption.Selected = (int)GasEffectDurationOverrideMode.Default;
        _durationModeOption.ItemSelected += OnDurationModeChanged;
        applyRow2.AddChild(_durationModeOption);

        _durationStepsSpinBox = new SpinBox
        {
            Name = "DurationStepsSpinBox",
            MinValue = 1,
            MaxValue = 999,
            Step = 1,
            Value = 1,
            Editable = false,
            CustomMinimumSize = new Vector2(72, 0),
        };
        applyRow2.AddChild(_durationStepsSpinBox);

        _effectParametersEdit = new LineEdit
        {
            Name = "EffectParametersEdit",
            PlaceholderText = "Params: key=value, ...",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        applyRow2.AddChild(_effectParametersEdit);

        _applyEffectButton = new Button
        {
            Name = "ApplyEffectButton",
            Text = "Apply Effect",
        };
        _applyEffectButton.Pressed += OnApplyEffectPressed;
        applyRow2.AddChild(_applyEffectButton);
        tab.AddChild(applyRow2);

        return tab;
    }

    private static Tree CreateEffectTree(string nodeName)
    {
        var tree = new Tree
        {
            Name = nodeName,
            Columns = 6,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 85),
        };
        tree.SetColumnTitle(0, "EffectId");
        tree.SetColumnTitle(1, "Handle");
        tree.SetColumnTitle(2, "Source");
        tree.SetColumnTitle(3, "Remaining");
        tree.SetColumnTitle(4, "Period");
        tree.SetColumnTitle(5, "Modifiers");
        tree.SetColumnExpand(0, true);
        tree.SetColumnExpand(1, false);
        tree.SetColumnCustomMinimumWidth(1, 60);
        tree.SetColumnExpand(2, true);
        tree.SetColumnExpand(3, false);
        tree.SetColumnCustomMinimumWidth(3, 80);
        tree.SetColumnExpand(4, false);
        tree.SetColumnCustomMinimumWidth(4, 60);
        tree.SetColumnExpand(5, true);
        return tree;
    }

    private void RefreshAttributes(GasPlaygroundUnitSnapshot? snapshot)
    {
        string previousAttrId = GetSelectedAttributeId();
        _attributeIds.Clear();
        _breakdowns.Clear();
        _attributesTree.Clear();
        _attributeOption.Clear();
        TreeItem root = _attributesTree.CreateItem();

        if (snapshot is null)
        {
            _baseValueEdit.Text = string.Empty;
            return;
        }

        int restoredIndex = 0;
        for (int i = 0; i < snapshot.Attributes.Count; i++)
        {
            AttributeBreakdown b = snapshot.Attributes[i];
            _attributeIds.Add(b.AttributeId);
            _breakdowns.Add(b);
            _attributeOption.AddItem(b.AttributeId, i);

            if (string.Equals(b.AttributeId, previousAttrId, StringComparison.OrdinalIgnoreCase))
            {
                restoredIndex = i;
            }

            TreeItem row = _attributesTree.CreateItem(root);
            row.SetMetadata(0, i);
            row.SetText(0, b.AttributeId);
            row.SetText(1, GasPlaygroundInputParser.FormatNumber(b.BaseValue));
            row.SetText(2, GasPlaygroundInputParser.FormatNumber(b.AddSum));
            row.SetText(3, GasPlaygroundInputParser.FormatNumber(b.MultiplySum));
            row.SetText(4, b.WinningOverride.HasValue
                ? $"{GasPlaygroundInputParser.FormatNumber(b.WinningOverride.Value.Modifier.Magnitude)} (#{b.WinningOverride.Value.Handle.Value})"
                : "-");
            row.SetText(5, GasPlaygroundInputParser.FormatNumber(b.RawValue));
            row.SetText(6, GasPlaygroundInputParser.FormatNumber(b.CurrentValue));
            row.SetText(7, GasPlaygroundInputParser.FormatAttributeModifiers(b.Modifiers));
        }

        if (_attributeIds.Count > 0)
        {
            _attributeOption.Selected = restoredIndex;
            _baseValueEdit.Text = GasPlaygroundInputParser.FormatNumber(_breakdowns[restoredIndex].BaseValue);
        }
        else
        {
            _baseValueEdit.Text = string.Empty;
        }
    }

    private void RefreshTags(GasPlaygroundSession? session, GasPlaygroundUnitSnapshot? snapshot)
    {
        _declaredTags.Clear();
        _declaredTagOption.Clear();
        _declaredTagOption.AddItem("(Pick Declared Tag)", 0);
        if (session is { IsReady: true })
        {
            for (int i = 0; i < session.DeclaredTags.Count; i++)
            {
                string tagVal = session.DeclaredTags[i].Value;
                _declaredTags.Add(tagVal);
                _declaredTagOption.AddItem(tagVal, i + 1);
            }
        }

        _declaredTagOption.Selected = 0;

        _tagGrants.Clear();
        _tagsTree.Clear();
        TreeItem root = _tagsTree.CreateItem();

        if (snapshot is null)
        {
            _activeTagsSummaryLabel.Text = "Active Tags: (none)";
            return;
        }

        if (snapshot.ActiveTags.Count == 0)
        {
            _activeTagsSummaryLabel.Text = "Active Tags (0): (none)";
        }
        else
        {
            var sb = new StringBuilder();
            sb.Append("Active Tags (").Append(snapshot.ActiveTags.Count).Append("): ");
            for (int i = 0; i < snapshot.ActiveTags.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(snapshot.ActiveTags[i].Value);
            }

            _activeTagsSummaryLabel.Text = sb.ToString();
        }

        for (int i = 0; i < snapshot.TagGrants.Count; i++)
        {
            GasPlaygroundTagGrantInfo grant = snapshot.TagGrants[i];
            _tagGrants.Add(grant);

            TreeItem row = _tagsTree.CreateItem(root);
            row.SetMetadata(0, i);
            row.SetText(0, $"#{grant.Handle.Value}");
            row.SetText(1, grant.Tag.Value);
            row.SetText(2, GasPlaygroundInputParser.FormatGrantSource(grant.Source));
            row.SetText(3, grant.IsDirectGrant ? "Direct" : "Effect-Derived");
        }
    }

    private void RefreshEffects(GasPlaygroundSession? session, GasPlaygroundUnitSnapshot? snapshot)
    {
        string previousEffectId = GetSelectedAvailableEffectId();
        _availableEffectIds.Clear();
        _effectIdOption.Clear();
        if (session is { IsReady: true })
        {
            int restoredIndex = 0;
            for (int i = 0; i < session.AvailableEffectIds.Count; i++)
            {
                string id = session.AvailableEffectIds[i];
                _availableEffectIds.Add(id);
                _effectIdOption.AddItem(id, i);
                if (string.Equals(id, previousEffectId, StringComparison.OrdinalIgnoreCase))
                {
                    restoredIndex = i;
                }
            }

            if (_availableEffectIds.Count > 0)
            {
                _effectIdOption.Selected = restoredIndex;
            }
        }

        _effectiveEffects.Clear();
        _suppressedEffects.Clear();
        _lastSelectedEffect = null;

        _effectiveEffectsTree.Clear();
        TreeItem effRoot = _effectiveEffectsTree.CreateItem();

        _suppressedEffectsTree.Clear();
        TreeItem supRoot = _suppressedEffectsTree.CreateItem();

        if (snapshot is null)
        {
            _effectiveEffectsHeaderLabel.Text = "Effective Effects (0)";
            _suppressedEffectsHeaderLabel.Text = "Suppressed Effects (0)";
            return;
        }

        _effectiveEffectsHeaderLabel.Text = $"Effective Effects ({snapshot.EffectiveEffects.Count})";
        for (int i = 0; i < snapshot.EffectiveEffects.Count; i++)
        {
            ActiveEffectInstance inst = snapshot.EffectiveEffects[i];
            _effectiveEffects.Add(inst);
            PopulateEffectRow(_effectiveEffectsTree, effRoot, i, inst, isEffective: true);
        }

        _suppressedEffectsHeaderLabel.Text = $"Suppressed Effects ({snapshot.SuppressedEffects.Count})";
        for (int i = 0; i < snapshot.SuppressedEffects.Count; i++)
        {
            ActiveEffectInstance inst = snapshot.SuppressedEffects[i];
            _suppressedEffects.Add(inst);
            PopulateEffectRow(_suppressedEffectsTree, supRoot, i, inst, isEffective: false);
        }
    }

    private static void PopulateEffectRow(
        Tree tree,
        TreeItem root,
        int index,
        ActiveEffectInstance inst,
        bool isEffective)
    {
        TreeItem row = tree.CreateItem(root);
        row.SetMetadata(0, index);
        row.SetText(0, inst.EffectId);
        row.SetText(1, $"#{inst.Handle.Value}");
        row.SetText(2, GasPlaygroundInputParser.FormatGrantSource(inst.Source));
        row.SetText(3, GasPlaygroundInputParser.FormatDuration(inst));
        row.SetText(4, GasPlaygroundInputParser.FormatPeriod(inst));
        row.SetText(5, GasPlaygroundInputParser.FormatResolvedModifiers(inst.ResolvedModifiers));
        row.SetCustomColor(0, isEffective
            ? new Color(0.55f, 0.95f, 0.60f)
            : new Color(0.95f, 0.78f, 0.42f));
    }

    private void OnAttributeRowSelected()
    {
        if (_isRefreshing || _isCleanedUp)
        {
            return;
        }

        TreeItem? selected = _attributesTree.GetSelected();
        if (selected is null)
        {
            return;
        }

        Variant meta = selected.GetMetadata(0);
        if (meta.VariantType != Variant.Type.Int)
        {
            return;
        }

        int index = meta.AsInt32();
        if (index >= 0 && index < _breakdowns.Count)
        {
            _attributeOption.Selected = index;
            _baseValueEdit.Text = GasPlaygroundInputParser.FormatNumber(_breakdowns[index].BaseValue);
        }
    }

    private void OnAttributeOptionSelected(long index)
    {
        if (_isRefreshing || _isCleanedUp)
        {
            return;
        }

        int idx = (int)index;
        if (idx >= 0 && idx < _breakdowns.Count)
        {
            _baseValueEdit.Text = GasPlaygroundInputParser.FormatNumber(_breakdowns[idx].BaseValue);
        }
    }

    private void OnApplyBaseValuePressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        string attrId = GetSelectedAttributeId();
        if (string.IsNullOrEmpty(attrId))
        {
            _reportFeedback?.Invoke("No attribute selected.");
            return;
        }

        if (!GasPlaygroundInputParser.TryParseFiniteNumber(_baseValueEdit.Text, out double value, out string? error))
        {
            _reportFeedback?.Invoke(error!);
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.SetBaseValue(attrId, value);
    }

    private void OnDeclaredTagPicked(long index)
    {
        if (_isRefreshing || _isCleanedUp)
        {
            return;
        }

        int declaredIndex = (int)index - 1;
        if (declaredIndex >= 0 && declaredIndex < _declaredTags.Count)
        {
            _tagInputEdit.Text = _declaredTags[declaredIndex];
        }
    }

    private void OnGrantTagPressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        if (!GasPlaygroundInputParser.TryParseGrantSource(
                _tagSourceIdEdit.Text,
                _tagSourceCategoryEdit.Text,
                out GrantSource source,
                out string? error))
        {
            _reportFeedback?.Invoke(error!);
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.GrantTag(_tagInputEdit.Text.Trim(), source);
    }

    private void OnRevokeSelectedTagHandlePressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        GasPlaygroundTagGrantInfo? selected = GetSelectedTagGrant();
        if (selected is null)
        {
            _reportFeedback?.Invoke("Select a tag grant row to revoke by handle.");
            return;
        }

        if (!selected.IsDirectGrant)
        {
            _reportFeedback?.Invoke(
                $"Tag '{selected.Tag.Value}' (#{selected.Handle.Value}) is effect-derived; revoke its owning effect instead.");
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.RevokeHandle(selected.Handle);
    }

    private void OnRevokeTagsBySourcePressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        GasPlaygroundTagGrantInfo? selected = GetSelectedTagGrant();
        GrantSource source;
        if (selected is not null)
        {
            source = selected.Source;
        }
        else if (!GasPlaygroundInputParser.TryParseGrantSource(
                     _tagSourceIdEdit.Text,
                     _tagSourceCategoryEdit.Text,
                     out source,
                     out string? error))
        {
            _reportFeedback?.Invoke(error!);
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.RevokeBySource(source);
    }

    private void OnEffectiveEffectSelected()
    {
        if (_isRefreshing || _isCleanedUp)
        {
            return;
        }

        TreeItem? selected = _effectiveEffectsTree.GetSelected();
        if (selected is null)
        {
            return;
        }

        Variant meta = selected.GetMetadata(0);
        if (meta.VariantType == Variant.Type.Int)
        {
            int idx = meta.AsInt32();
            if (idx >= 0 && idx < _effectiveEffects.Count)
            {
                _lastSelectedEffect = _effectiveEffects[idx];
            }
        }
    }

    private void OnSuppressedEffectSelected()
    {
        if (_isRefreshing || _isCleanedUp)
        {
            return;
        }

        TreeItem? selected = _suppressedEffectsTree.GetSelected();
        if (selected is null)
        {
            return;
        }

        Variant meta = selected.GetMetadata(0);
        if (meta.VariantType == Variant.Type.Int)
        {
            int idx = meta.AsInt32();
            if (idx >= 0 && idx < _suppressedEffects.Count)
            {
                _lastSelectedEffect = _suppressedEffects[idx];
            }
        }
    }

    private void OnRevokeSelectedEffectHandlePressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        if (_lastSelectedEffect is null)
        {
            _reportFeedback?.Invoke("Select an effective or suppressed effect row to revoke by handle.");
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.RevokeHandle(_lastSelectedEffect.Handle);
    }

    private void OnRevokeEffectsBySourcePressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        GrantSource source;
        if (_lastSelectedEffect is not null)
        {
            source = _lastSelectedEffect.Source;
        }
        else if (!GasPlaygroundInputParser.TryParseGrantSource(
                     _effectSourceIdEdit.Text,
                     _effectSourceCategoryEdit.Text,
                     out source,
                     out string? error))
        {
            _reportFeedback?.Invoke(error!);
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.RevokeBySource(source);
    }

    private void OnDurationModeChanged(long index)
    {
        var mode = (GasEffectDurationOverrideMode)(int)index;
        _durationStepsSpinBox.Editable = mode == GasEffectDurationOverrideMode.PositiveSteps;
    }

    private void OnApplyEffectPressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        string effectId = GetSelectedAvailableEffectId();
        if (string.IsNullOrEmpty(effectId))
        {
            _reportFeedback?.Invoke("No effect available to apply.");
            return;
        }

        if (!GasPlaygroundInputParser.TryParseGrantSource(
                _effectSourceIdEdit.Text,
                _effectSourceCategoryEdit.Text,
                out GrantSource source,
                out string? sourceError))
        {
            _reportFeedback?.Invoke(sourceError!);
            return;
        }

        if (!GasPlaygroundInputParser.TryParseNamedParameters(
                _effectParametersEdit.Text,
                out IReadOnlyDictionary<string, double>? parameters,
                out string? paramError))
        {
            _reportFeedback?.Invoke(paramError!);
            return;
        }

        var mode = (GasEffectDurationOverrideMode)_durationModeOption.Selected;
        EffectDurationOverride? durationOverride = mode switch
        {
            GasEffectDurationOverrideMode.Infinite => EffectDurationOverride.Infinite,
            GasEffectDurationOverrideMode.PositiveSteps => EffectDurationOverride.Steps((int)Math.Round(_durationStepsSpinBox.Value)),
            _ => null,
        };

        _reportFeedback?.Invoke(string.Empty);
        _session.ApplyEffect(effectId, source, durationOverride, parameters);
    }

    private string GetSelectedAttributeId()
    {
        int selected = _attributeOption.Selected;
        return selected >= 0 && selected < _attributeIds.Count
            ? _attributeIds[selected]
            : string.Empty;
    }

    private string GetSelectedAvailableEffectId()
    {
        int selected = _effectIdOption.Selected;
        return selected >= 0 && selected < _availableEffectIds.Count
            ? _availableEffectIds[selected]
            : string.Empty;
    }

    private GasPlaygroundTagGrantInfo? GetSelectedTagGrant()
    {
        TreeItem? selected = _tagsTree.GetSelected();
        if (selected is null)
        {
            return null;
        }

        Variant meta = selected.GetMetadata(0);
        if (meta.VariantType != Variant.Type.Int)
        {
            return null;
        }

        int idx = meta.AsInt32();
        return idx >= 0 && idx < _tagGrants.Count ? _tagGrants[idx] : null;
    }
}
