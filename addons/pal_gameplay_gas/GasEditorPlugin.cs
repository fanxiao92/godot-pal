#nullable enable
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Single-source-of-truth Godot Editor plugin for Pal.Gameplay.GAS.
/// Mounts a bottom "GAS" dock/panel on activation and cleanly tears down all owned controls on exit.
/// </summary>
[Tool]
public partial class GasEditorPlugin : EditorPlugin
{
    public const string BottomPanelTitle = "GAS";
    public const string BottomPanelNodeName = "GasBottomPanel";

    private Control? _bottomPanel;
    private EditorDock? _editorDock;

    public Control? BottomPanel => _bottomPanel;

    public bool IsBottomPanelMounted => _bottomPanel is not null && GodotObject.IsInstanceValid(_bottomPanel);

    public override void _EnterTree()
    {
        if (_bottomPanel is not null || _editorDock is not null)
        {
            TeardownBottomPanel();
        }

        Control panel = CreateBottomPanel();
        MountBottomPanel(panel);
        _bottomPanel = panel;
    }

    public override void _ExitTree()
    {
        TeardownBottomPanel();
    }

    protected virtual Control CreateBottomPanel()
    {
        var panel = new VBoxContainer
        {
            Name = BottomPanelNodeName,
            CustomMinimumSize = new Vector2(0, 180),
        };

        var header = new Label
        {
            Name = "GasBottomPanelHeader",
            Text = "Pal Gameplay GAS",
        };
        panel.AddChild(header);

        return panel;
    }

    private void MountBottomPanel(Control panel)
    {
        if (Engine.IsEditorHint())
        {
            var dock = new EditorDock
            {
                Name = "GasEditorDock",
                Title = BottomPanelTitle,
                DefaultSlot = EditorDock.DockSlot.Bottom,
            };
            dock.AddChild(panel);
            AddDock(dock);
            _editorDock = dock;
            return;
        }

        AddChild(panel);
    }

    private void TeardownBottomPanel()
    {
        Control? panel = _bottomPanel;
        EditorDock? dock = _editorDock;
        _bottomPanel = null;
        _editorDock = null;

        if (dock is not null && GodotObject.IsInstanceValid(dock))
        {
            RemoveDock(dock);
            dock.QueueFree();
            return;
        }

        if (panel is null || !GodotObject.IsInstanceValid(panel))
        {
            return;
        }

        if (panel.GetParent() == this)
        {
            RemoveChild(panel);
        }

        panel.QueueFree();
    }
}
