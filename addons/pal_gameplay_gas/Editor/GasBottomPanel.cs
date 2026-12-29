#nullable enable
using System;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Root bottom panel <see cref="Control"/> mounted by <see cref="GasEditorPlugin"/>.
/// Provides the GAS Config Directory top bar (path input, Browse, Validate/Load, Reload, and
/// validation status summary) and two primary tabs:
/// <list type="number">
/// <item><description>静态校验与诊断 (<see cref="GasValidationPanelView"/>) with click-to-jump navigation.</description></item>
/// <item><description>免启游戏试跑 (<see cref="GasPlaygroundPanelView"/>) strictly delegating to <see cref="GasPlaygroundSession"/>.</description></item>
/// </list>
/// </summary>
[Tool]
public partial class GasBottomPanel : VBoxContainer
{
    public const int ValidationTabIndex = 0;
    public const int PlaygroundTabIndex = 1;

    private GasPlaygroundSession? _session;
    private LineEdit _directoryPathEdit = null!;
    private Button _browseButton = null!;
    private Button _validateButton = null!;
    private Button _reloadButton = null!;
    private Label _statusSummaryLabel = null!;
    private TabContainer _mainTabs = null!;
    private GasValidationPanelView _validationView = null!;
    private GasPlaygroundPanelView _playgroundView = null!;
    private EditorFileDialog? _editorDirectoryDialog;
    private FileDialog? _fallbackDirectoryDialog;
    private bool _isCleanedUp;

    public GasBottomPanel()
    {
        Name = GasEditorPlugin.BottomPanelNodeName;
        CustomMinimumSize = new Vector2(0, 260);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        _session = new GasPlaygroundSession();
        _session.StateChanged += OnSessionStateChanged;

        DiagnosticNavigator = diag => GasEditorNavigation.NavigateToDiagnostic(diag);

        BuildUi();
        RefreshAllViews();
    }

    public GasPlaygroundSession? Session => _session;

    public bool IsCleanedUp => _isCleanedUp;

    /// <summary>
    /// Injectable navigation handler invoked when a diagnostic row is clicked/selected.
    /// Defaults to <see cref="GasEditorNavigation.NavigateToDiagnostic"/>.
    /// </summary>
    public Action<GasResourceValidationDiagnostic>? DiagnosticNavigator { get; set; }

    public LineEdit DirectoryPathEdit => _directoryPathEdit;

    public Button BrowseButton => _browseButton;

    public Button ValidateButton => _validateButton;

    public Button ReloadButton => _reloadButton;

    public Label StatusSummaryLabel => _statusSummaryLabel;

    public TabContainer MainTabs => _mainTabs;

    public GasValidationPanelView ValidationView => _validationView;

    public GasPlaygroundPanelView PlaygroundView => _playgroundView;

    public GasResourceValidationReport? LoadDirectory(
        string rootDirectory,
        Func<string, AbilityExecutionCallback?>? executorResolver = null)
    {
        if (_isCleanedUp || _session is null)
        {
            return null;
        }

        string normalized = rootDirectory?.Trim() ?? string.Empty;
        _directoryPathEdit.Text = normalized;
        return _session.Load(normalized, executorResolver);
    }

    public GasResourceValidationReport? ReloadCurrentDirectory()
    {
        if (_isCleanedUp || _session is null)
        {
            return null;
        }

        string normalizedCurrent = GasConfigDirectoryLayout.NormalizePath(_directoryPathEdit.Text);
        string normalizedSessionRoot = GasConfigDirectoryLayout.NormalizePath(_session.RootDirectory);
        if (!string.IsNullOrEmpty(normalizedCurrent) &&
            !string.Equals(normalizedCurrent, normalizedSessionRoot, StringComparison.Ordinal))
        {
            return _session.Load(normalizedCurrent);
        }

        return _session.Reload();
    }

    public void ShowValidationTab()
    {
        if (!_isCleanedUp && _mainTabs is not null && GodotObject.IsInstanceValid(_mainTabs))
        {
            _mainTabs.CurrentTab = ValidationTabIndex;
        }
    }

    public void ShowPlaygroundTab()
    {
        if (!_isCleanedUp && _mainTabs is not null && GodotObject.IsInstanceValid(_mainTabs))
        {
            _mainTabs.CurrentTab = PlaygroundTabIndex;
        }
    }

    /// <summary>
    /// Deterministically unsubscribes all UI signals and <see cref="GasPlaygroundSession.StateChanged"/>,
    /// cleans up child views and file dialogs, and releases the in-memory session reference.
    /// Safe to invoke multiple times.
    /// </summary>
    public void Cleanup()
    {
        if (_isCleanedUp)
        {
            return;
        }

        _isCleanedUp = true;

        GasPlaygroundSession? session = _session;
        _session = null;
        if (session is not null)
        {
            session.StateChanged -= OnSessionStateChanged;
        }

        DiagnosticNavigator = null;

        if (_directoryPathEdit is not null && GodotObject.IsInstanceValid(_directoryPathEdit))
        {
            _directoryPathEdit.TextSubmitted -= OnDirectoryTextSubmitted;
        }

        if (_browseButton is not null && GodotObject.IsInstanceValid(_browseButton))
        {
            _browseButton.Pressed -= OnBrowsePressed;
        }

        if (_validateButton is not null && GodotObject.IsInstanceValid(_validateButton))
        {
            _validateButton.Pressed -= OnValidatePressed;
        }

        if (_reloadButton is not null && GodotObject.IsInstanceValid(_reloadButton))
        {
            _reloadButton.Pressed -= OnReloadPressed;
        }

        if (_validationView is not null && GodotObject.IsInstanceValid(_validationView))
        {
            _validationView.DiagnosticNavigationRequested -= OnDiagnosticNavigationRequested;
            _validationView.Cleanup();
        }

        if (_playgroundView is not null && GodotObject.IsInstanceValid(_playgroundView))
        {
            _playgroundView.JumpToValidationRequested -= ShowValidationTab;
            _playgroundView.Cleanup();
        }

        CleanupDirectoryDialogs();
    }

    public override void _ExitTree()
    {
        Cleanup();
    }

    private void BuildUi()
    {
        var topBar = new HBoxContainer { Name = "GasTopBar" };
        topBar.AddChild(new Label { Text = "GAS Config Dir:" });

        _directoryPathEdit = new LineEdit
        {
            Name = "DirectoryPathEdit",
            PlaceholderText = "res://path/to/gas_config_dir",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _directoryPathEdit.TextSubmitted += OnDirectoryTextSubmitted;
        topBar.AddChild(_directoryPathEdit);

        _browseButton = new Button
        {
            Name = "BrowseButton",
            Text = "Browse...",
        };
        _browseButton.Pressed += OnBrowsePressed;
        topBar.AddChild(_browseButton);

        _validateButton = new Button
        {
            Name = "ValidateButton",
            Text = "Validate / Load",
        };
        _validateButton.Pressed += OnValidatePressed;
        topBar.AddChild(_validateButton);

        _reloadButton = new Button
        {
            Name = "ReloadButton",
            Text = "Reload",
        };
        _reloadButton.Pressed += OnReloadPressed;
        topBar.AddChild(_reloadButton);

        _statusSummaryLabel = new Label
        {
            Name = "StatusSummaryLabel",
            Text = "Status: Not Loaded",
            CustomMinimumSize = new Vector2(260, 0),
        };
        topBar.AddChild(_statusSummaryLabel);

        AddChild(topBar);

        _mainTabs = new TabContainer
        {
            Name = "GasMainTabs",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        AddChild(_mainTabs);

        _validationView = new GasValidationPanelView();
        _validationView.DiagnosticNavigationRequested += OnDiagnosticNavigationRequested;
        _mainTabs.AddChild(_validationView);
        _mainTabs.SetTabTitle(ValidationTabIndex, "静态校验与诊断 (Validation)");

        _playgroundView = new GasPlaygroundPanelView();
        _playgroundView.JumpToValidationRequested += ShowValidationTab;
        _mainTabs.AddChild(_playgroundView);
        _mainTabs.SetTabTitle(PlaygroundTabIndex, "免启游戏试跑 (GAS Playground)");
    }

    private void OnSessionStateChanged()
    {
        if (_isCleanedUp)
        {
            return;
        }

        RefreshAllViews();
    }

    private void RefreshAllViews()
    {
        if (_isCleanedUp)
        {
            return;
        }

        GasResourceValidationReport? report = _session?.ValidationReport;
        UpdateStatusSummary(report);
        _validationView.Refresh(report);
        _playgroundView.Refresh(_session);
    }

    private void UpdateStatusSummary(GasResourceValidationReport? report)
    {
        if (report is null)
        {
            _statusSummaryLabel.Text = "Status: Not Loaded | Errors: 0 | Warnings: 0 | Info: 0";
            _statusSummaryLabel.RemoveThemeColorOverride("font_color");
            return;
        }

        _statusSummaryLabel.Text =
            $"Status: {report.Status} | Errors: {report.ErrorCount} | Warnings: {report.WarningCount} | Info: {report.InfoCount}";

        Color color = report.Status switch
        {
            GasValidationStatus.Valid => new Color(0.55f, 0.95f, 0.55f),
            GasValidationStatus.Unverified => new Color(1.0f, 0.85f, 0.35f),
            _ => new Color(1.0f, 0.45f, 0.45f),
        };
        _statusSummaryLabel.AddThemeColorOverride("font_color", color);
    }

    private void OnDirectoryTextSubmitted(string submittedPath)
    {
        LoadDirectory(submittedPath);
    }

    private void OnValidatePressed()
    {
        LoadDirectory(_directoryPathEdit.Text);
    }

    private void OnReloadPressed()
    {
        ReloadCurrentDirectory();
    }

    private void OnBrowsePressed()
    {
        if (_isCleanedUp)
        {
            return;
        }

        if (Engine.IsEditorHint())
        {
            if (_editorDirectoryDialog is null || !GodotObject.IsInstanceValid(_editorDirectoryDialog))
            {
                _editorDirectoryDialog = new EditorFileDialog
                {
                    Name = "GasConfigEditorFileDialog",
                    Title = "Select GAS Config Directory",
                    FileMode = EditorFileDialog.FileModeEnum.OpenDir,
                    Access = EditorFileDialog.AccessEnum.Resources,
                };
                _editorDirectoryDialog.DirSelected += OnDirectoryDialogSelected;
                AddChild(_editorDirectoryDialog);
            }

            if (!string.IsNullOrWhiteSpace(_directoryPathEdit.Text))
            {
                _editorDirectoryDialog.CurrentDir = _directoryPathEdit.Text.Trim();
            }

            _editorDirectoryDialog.PopupCenteredRatio(0.6f);
            return;
        }

        if (_fallbackDirectoryDialog is null || !GodotObject.IsInstanceValid(_fallbackDirectoryDialog))
        {
            _fallbackDirectoryDialog = new FileDialog
            {
                Name = "GasConfigFileDialog",
                Title = "Select GAS Config Directory",
                FileMode = FileDialog.FileModeEnum.OpenDir,
                Access = FileDialog.AccessEnum.Resources,
            };
            _fallbackDirectoryDialog.DirSelected += OnDirectoryDialogSelected;
            AddChild(_fallbackDirectoryDialog);
        }

        if (!string.IsNullOrWhiteSpace(_directoryPathEdit.Text))
        {
            _fallbackDirectoryDialog.CurrentDir = _directoryPathEdit.Text.Trim();
        }

        _fallbackDirectoryDialog.PopupCenteredRatio(0.6f);
    }

    private void OnDirectoryDialogSelected(string selectedDir)
    {
        if (_isCleanedUp)
        {
            return;
        }

        LoadDirectory(selectedDir);
    }

    private void OnDiagnosticNavigationRequested(GasResourceValidationDiagnostic diagnostic)
    {
        if (_isCleanedUp)
        {
            return;
        }

        DiagnosticNavigator?.Invoke(diagnostic);
    }

    private void CleanupDirectoryDialogs()
    {
        if (_editorDirectoryDialog is not null)
        {
            EditorFileDialog dialog = _editorDirectoryDialog;
            _editorDirectoryDialog = null;
            if (GodotObject.IsInstanceValid(dialog))
            {
                dialog.DirSelected -= OnDirectoryDialogSelected;
                if (dialog.GetParent() == this)
                {
                    RemoveChild(dialog);
                }

                dialog.QueueFree();
            }
        }

        if (_fallbackDirectoryDialog is not null)
        {
            FileDialog dialog = _fallbackDirectoryDialog;
            _fallbackDirectoryDialog = null;
            if (GodotObject.IsInstanceValid(dialog))
            {
                dialog.DirSelected -= OnDirectoryDialogSelected;
                if (dialog.GetParent() == this)
                {
                    RemoveChild(dialog);
                }

                dialog.QueueFree();
            }
        }
    }
}
