using Godot;
using Pal.Rpg.Demo.Runtime;

namespace Pal.Rpg.Demo.UI;

public partial class DemoMainController
{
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

    private void ApplySnapshotPanelTexts(DemoUiTexts texts)
    {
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

    private void OnClearLogPressed()
    {
        if (_session is null || _isRendering)
        {
            return;
        }

        _session.ClearOperationLog();
        RenderViewModel(_session.BuildViewModel());
    }

    private void RenderSnapshotPanel(DemoSessionViewModel vm)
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

        if (_operationLogText is not null)
        {
            _operationLogText.Text = string.Join("\n", vm.OperationLog);
        }
    }
}
