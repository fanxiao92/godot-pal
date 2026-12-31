using Godot;
using Pal.Rpg.Demo.Verification;

namespace Pal.Rpg.Demo.UI;

/// <summary>
/// Top-level dual-tab shell for <c>Pal.Rpg.Demo</c>.
/// Preserves Tab 1 (<see cref="DemoMainController"/>) untouched while hosting Tab 2
/// (<see cref="InteractionDemoTabController"/>). When launched as the main scene with
/// <c>--verify-interaction</c>, suppresses interactive tab initialization on the bootstrap
/// host and executes the headless verification suite before exiting cleanly.
/// </summary>
public partial class DemoShellController : Control
{
    public const string CharacterTabTitle = "角色养成与快照 (GAS + Inventory + TableData)";
    public const string InteractionTabTitle = "交互验收舞台 (Interaction 2D)";

    private bool _isBootstrapVerificationHost;

    public bool IsBootstrapVerificationHost => _isBootstrapVerificationHost;

    public TabContainer? MainTabs { get; private set; }

    public DemoMainController? CharacterRpgTab { get; private set; }

    public InteractionDemoTabController? InteractionStageTab { get; private set; }

    /// <summary>
    /// Returns <see langword="true"/> only when <paramref name="node"/> belongs to the outer
    /// headless verification bootstrap root (never for scenes instantiated inside a verification scenario).
    /// </summary>
    public static bool IsInsideBootstrapVerificationHost(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);

        Node? cursor = node.GetParent();
        while (cursor is not null && GodotObject.IsInstanceValid(cursor))
        {
            if (cursor is DemoShellController shell)
            {
                return shell.IsBootstrapVerificationHost;
            }

            cursor = cursor.GetParent();
        }

        return false;
    }

    public override void _EnterTree()
    {
        base._EnterTree();

        SceneTree? tree = GetTree();
        bool isSceneTreeRootChild = tree is not null && ReferenceEquals(GetParent(), tree.Root);
        _isBootstrapVerificationHost = isSceneTreeRootChild
            && DemoLaunchArguments.ShouldRunInteractionVerification(OS.GetCmdlineUserArgs());
    }

    public override void _Ready()
    {
        if (_isBootstrapVerificationHost)
        {
            CallDeferred(MethodName.BeginHeadlessVerification);
            return;
        }

        MainTabs = GetNode<TabContainer>("%MainTabs");
        CharacterRpgTab = MainTabs.GetNodeOrNull<DemoMainController>("CharacterRpgTab");
        InteractionStageTab = MainTabs.GetNodeOrNull<InteractionDemoTabController>("InteractionStageTab");

        if (MainTabs.GetTabCount() >= 1)
        {
            MainTabs.SetTabTitle(0, CharacterTabTitle);
        }

        if (MainTabs.GetTabCount() >= 2)
        {
            MainTabs.SetTabTitle(1, InteractionTabTitle);
        }
    }

    private void BeginHeadlessVerification()
    {
        _ = RunHeadlessVerificationAndQuitAsync();
    }

    private async Task RunHeadlessVerificationAndQuitAsync()
    {
        int exitCode = 1;
        Node? verificationHost = null;
        try
        {
            SceneTree tree = GetTree();
            verificationHost = new Node { Name = "VerificationHost" };
            AddChild(verificationHost);

            var runner = new DemoVerificationRunner(DemoVerificationRegistry.CreateDefaultScenarios());
            exitCode = await runner.RunAsync(tree, verificationHost);
        }
        catch (Exception ex)
        {
            DemoVerificationRunner.EmitFatalFailure(ex);
            exitCode = 1;
        }
        finally
        {
            if (verificationHost is not null && GodotObject.IsInstanceValid(verificationHost))
            {
                if (verificationHost.GetParent() == this)
                {
                    RemoveChild(verificationHost);
                }

                verificationHost.QueueFree();
            }

            if (IsInsideTree())
            {
                SceneTree tree = GetTree();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                tree.Quit(exitCode);
            }
        }
    }
}
