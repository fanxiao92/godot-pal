using Godot;
using Pal.Gameplay.TableData;
using Pal.Rpg.Demo.Runtime;
using Pal.Rpg.Demo.Verification;

namespace Pal.Rpg.Demo.UI;

/// <summary>
/// Thin native Godot <see cref="Control"/> binding layer for <c>Pal.Rpg.Demo</c>.
/// Delegates all progression, GAS synchronization, equipment/bag coordination, and atomic save/restore
/// logic to pure C# <see cref="RpgDemoSession"/> and renders its read-only view model.
/// Panel layout and rendering are split across partial files by panel responsibility.
/// </summary>
public partial class DemoMainController : Control
{
    private const string FallbackLoadFailedPrefix = "加载 TableData 导出 JSON 失败";

    private static readonly Color SuccessColor = new(0.55f, 0.90f, 0.62f);
    private static readonly Color ErrorColor = new(0.98f, 0.52f, 0.48f);
    private static readonly Color WarningColor = new(1.0f, 0.78f, 0.36f);
    private static readonly Color ModifierColor = new(0.75f, 0.87f, 1.0f);
    private static readonly Color MutedColor = new(0.68f, 0.72f, 0.78f);

    private RpgDemoSession? _session;
    private bool _isRendering;

    // Header & feedback controls
    private Label? _titleLabel;
    private Label? _statusLabel;
    private Label? _feedbackLabel;

    public override void _Ready()
    {
        if (DemoLaunchArguments.ShouldRunInteractionVerification(OS.GetCmdlineUserArgs()))
        {
            CallDeferred(MethodName.BeginHeadlessVerification);
            return;
        }

        BindSceneNodes();
        InitializeSession();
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

    private void InitializeSession()
    {
        TableDatabase? database = null;
        try
        {
            string projectDir = ProjectSettings.GlobalizePath("res://");
            database = DemoTableDataLoader.LoadFromRepositoryRoot(projectDir);
            _session = new RpgDemoSession(database);
            ApplyStaticTexts(_session.Texts);
            RenderViewModel(_session.BuildViewModel());
        }
        catch (Exception ex) when (ex is TableDataLoadException or DirectoryNotFoundException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
        {
            string prefix = database is not null &&
                database.TryResolveText("demo.status.load_failed", TableDatabase.DefaultLanguage, out string? localizedPrefix)
                ? localizedPrefix
                : FallbackLoadFailedPrefix;
            string detail = ex is TableDataLoadException ? ex.Message : ex.GetType().Name;
            string sanitizedMessage = $"{prefix}：{detail}";

            if (_statusLabel is not null)
            {
                _statusLabel.Text = sanitizedMessage;
            }

            if (_feedbackLabel is not null)
            {
                _feedbackLabel.Text = sanitizedMessage;
                _feedbackLabel.AddThemeColorOverride("font_color", ErrorColor);
            }
        }
    }

    private void ApplyStaticTexts(DemoUiTexts texts)
    {
        SetText(_titleLabel, texts.WindowTitle);
        ApplyProgressionPanelTexts(texts);
        ApplyAttributesPanelTexts(texts);
        ApplyEquipmentPanelTexts(texts);
        ApplySnapshotPanelTexts(texts);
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

            RenderProgressionPanel(vm);
            RenderAttributesPanel(vm);
            RenderEquipmentPanel(vm);
            RenderSnapshotPanel(vm);
        }
        finally
        {
            _isRendering = false;
        }
    }

    private static Label CreateSectionHeader()
    {
        var label = new Label();
        label.AddThemeFontSizeOverride("font_size", 16);
        return label;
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
