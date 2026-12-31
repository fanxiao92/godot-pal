using Godot;
using Pal.Gameplay.TableData;
using Pal.Rpg.Demo.Runtime;

namespace Pal.Rpg.Demo.UI;

/// <summary>
/// Minimal single-page native Godot <see cref="Control"/> entry point verifying end-to-end
/// read-only TableData loading and catalog presentation on F5 launch.
/// </summary>
public partial class DemoMainController : Control
{
    private Label? _titleLabel;
    private Label? _statusLabel;
    private Label? _charactersHeaderLabel;
    private TextEdit? _charactersText;
    private Label? _equipmentsHeaderLabel;
    private TextEdit? _equipmentsText;

    public override void _Ready()
    {
        BuildLayout();
        LoadAndRenderTableData();
    }

    private void BuildLayout()
    {
        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 16);
        margin.AddThemeConstantOverride("margin_top", 16);
        margin.AddThemeConstantOverride("margin_right", 16);
        margin.AddThemeConstantOverride("margin_bottom", 16);
        AddChild(margin);

        var rootVBox = new VBoxContainer();
        rootVBox.AddThemeConstantOverride("separation", 10);
        margin.AddChild(rootVBox);

        _titleLabel = new Label
        {
            Text = "Pal.Rpg.Demo",
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 22);
        rootVBox.AddChild(_titleLabel);

        _statusLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        rootVBox.AddChild(_statusLabel);

        var columns = new HBoxContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        columns.AddThemeConstantOverride("separation", 12);
        rootVBox.AddChild(columns);

        (_charactersHeaderLabel, _charactersText) = CreateSummaryPanel(columns);
        (_equipmentsHeaderLabel, _equipmentsText) = CreateSummaryPanel(columns);
    }

    private static (Label Header, TextEdit Body) CreateSummaryPanel(Control parent)
    {
        var panel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        parent.AddChild(panel);

        var innerMargin = new MarginContainer();
        innerMargin.AddThemeConstantOverride("margin_left", 10);
        innerMargin.AddThemeConstantOverride("margin_top", 10);
        innerMargin.AddThemeConstantOverride("margin_right", 10);
        innerMargin.AddThemeConstantOverride("margin_bottom", 10);
        panel.AddChild(innerMargin);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 6);
        innerMargin.AddChild(vbox);

        var header = new Label();
        header.AddThemeFontSizeOverride("font_size", 16);
        vbox.AddChild(header);

        var body = new TextEdit
        {
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        vbox.AddChild(body);

        return (header, body);
    }

    private void LoadAndRenderTableData()
    {
        try
        {
            string projectDir = ProjectSettings.GlobalizePath("res://");
            TableDatabase database = DemoTableDataLoader.LoadFromRepositoryRoot(projectDir);
            DemoCatalogSummary summary = DemoCatalogSummaryBuilder.Build(database);

            if (_titleLabel is not null)
            {
                _titleLabel.Text = summary.TitleText;
            }

            if (_statusLabel is not null)
            {
                _statusLabel.Text = summary.StatusText;
            }

            if (_charactersHeaderLabel is not null)
            {
                _charactersHeaderLabel.Text = summary.CharactersSectionTitle;
            }

            if (_charactersText is not null)
            {
                _charactersText.Text = summary.CharactersSummaryText;
            }

            if (_equipmentsHeaderLabel is not null)
            {
                _equipmentsHeaderLabel.Text = summary.EquipmentsSectionTitle;
            }

            if (_equipmentsText is not null)
            {
                _equipmentsText.Text = summary.EquipmentsSummaryText;
            }
        }
        catch (Exception ex) when (ex is TableDataLoadException or DirectoryNotFoundException or IOException or UnauthorizedAccessException or KeyNotFoundException)
        {
            if (_statusLabel is not null)
            {
                _statusLabel.Text = $"TableData load error: {ex.Message}";
            }
        }
    }
}
