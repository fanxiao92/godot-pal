#nullable enable
using GdUnit4;
using Godot;
using Pal.Gameplay.GAS;
using Pal.Gameplay.GAS.Godot;
using static GdUnit4.Assertions;

namespace Pal.Gameplay.GAS.GodotTests;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
public sealed class GasEditorPluginLifecycleTests
{
    [TestCase]
    public void Plugin_EnterAndExitTree_MountsAndCleansUpBottomPanelWithoutLeaks()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        Window root = tree.Root;
        int initialRootChildren = root.GetChildCount();

        var plugin = new GasEditorPlugin();
        AssertThat(plugin.IsBottomPanelMounted).IsFalse();
        AssertThat(plugin.BottomPanel).IsNull();

        root.AddChild(plugin);
        Control? panel = plugin.BottomPanel;
        try
        {
            AssertThat(plugin.IsBottomPanelMounted).IsTrue();
            AssertThat(panel).IsNotNull();
            AssertThat(panel!.Name.ToString()).IsEqual(GasEditorPlugin.BottomPanelNodeName);
            AssertThat(panel.IsInsideTree()).IsTrue();
            AssertThat(panel.GetParent()).IsEqual(plugin);
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }
        }

        AssertThat(plugin.IsBottomPanelMounted).IsFalse();
        AssertThat(plugin.BottomPanel).IsNull();
        AssertThat(plugin.GetChildCount()).IsEqual(0);
        AssertThat(panel!.IsInsideTree()).IsFalse();
        AssertThat(panel.IsQueuedForDeletion()).IsTrue();
        AssertThat(root.GetChildCount()).IsEqual(initialRootChildren);

        GasGodotTestHelpers.FreeDetached(panel);
        GasGodotTestHelpers.FreeDetached(plugin);
    }

    [TestCase]
    public void Plugin_RepeatedEnableDisableCycle_RebuildsAndDisposesCleanly()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        Window root = tree.Root;
        var plugin = new GasEditorPlugin();
        Control? firstPanel = null;
        Control? secondPanel = null;

        try
        {
            root.AddChild(plugin);
            firstPanel = plugin.BottomPanel;
            AssertThat(firstPanel).IsNotNull();
            root.RemoveChild(plugin);
            AssertThat(plugin.IsBottomPanelMounted).IsFalse();
            AssertThat(firstPanel!.IsQueuedForDeletion()).IsTrue();

            root.AddChild(plugin);
            secondPanel = plugin.BottomPanel;
            AssertThat(secondPanel).IsNotNull();
            AssertThat(secondPanel).IsNotEqual(firstPanel);
            AssertThat(secondPanel!.IsInsideTree()).IsTrue();
            root.RemoveChild(plugin);

            AssertThat(plugin.IsBottomPanelMounted).IsFalse();
            AssertThat(plugin.BottomPanel).IsNull();
            AssertThat(plugin.GetChildCount()).IsEqual(0);
            AssertThat(secondPanel.IsQueuedForDeletion()).IsTrue();
        }
        finally
        {
            if (plugin.GetParent() == root)
            {
                root.RemoveChild(plugin);
            }

            GasGodotTestHelpers.FreeDetached(firstPanel);
            GasGodotTestHelpers.FreeDetached(secondPanel);
            GasGodotTestHelpers.FreeDetached(plugin);
        }
    }

    [TestCase]
    public void ConfigureBottomDock_AllowsHorizontalBottomSlotLayout()
    {
        var dock = new EditorDock();
        try
        {
            GasEditorPlugin.ConfigureBottomDock(dock);

            AssertThat(dock.Title).IsEqual(GasEditorPlugin.BottomPanelTitle);
            AssertThat(dock.DefaultSlot).IsEqual(EditorDock.DockSlot.Bottom);
            AssertThat((dock.AvailableLayouts & EditorDock.DockLayout.Horizontal) != 0).IsTrue();
            AssertThat((dock.AvailableLayouts & EditorDock.DockLayout.Floating) != 0).IsTrue();
        }
        finally
        {
            GasGodotTestHelpers.FreeDetached(dock);
        }
    }

    [TestCase]
    public void PluginCfg_IsMirroredIntoSmokeProject_AndPureGasCoreIsReachable()
    {
        const string cfgPath = "res://addons/pal_gameplay_gas/plugin.cfg";
        const string scriptPath = "res://addons/pal_gameplay_gas/GasEditorPlugin.cs";

        AssertThat(FileAccess.FileExists(cfgPath)).IsTrue();
        AssertThat(FileAccess.FileExists(scriptPath)).IsTrue();

        var config = new ConfigFile();
        Error loadError = config.Load(cfgPath);
        AssertThat(loadError).IsEqual(Error.Ok);
        AssertThat(config.GetValue("plugin", "name", "").AsString()).IsEqual("Pal Gameplay GAS");
        AssertThat(config.GetValue("plugin", "script", "").AsString()).IsEqual("GasEditorPlugin.cs");

        var source = new GrantSource("gas.godot.smoke", "smoke");
        AssertThat(source.IsValid).IsTrue();
        AssertThat(source.Id).IsEqual("gas.godot.smoke");
    }
}
