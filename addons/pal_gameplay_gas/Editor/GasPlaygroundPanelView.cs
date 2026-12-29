#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Tab 2 view ("免启游戏试跑" / GAS Playground) of <see cref="GasBottomPanel"/>.
/// Strictly thin view layer over <see cref="GasPlaygroundSession"/>:
/// gates entry on static validation (blocking errors with jump-to-diagnostics banner; showing
/// clear <c>Unverified</c> banner when <c>tag_catalog.tres</c> is absent), renders unit roster,
/// step controls, <see cref="GasUnitInspectorView"/>, <see cref="GasCasterAbilitiesView"/>, and
/// the read-only operation log without duplicating any GAS formula or rule logic.
/// </summary>
[Tool]
public partial class GasPlaygroundPanelView : VBoxContainer
{
    private readonly List<TargetRowBinding> _targetRowBindings = new();

    // Validation Gate banners
    private Label _notLoadedLabel = null!;
    private HBoxContainer _errorBannerContainer = null!;
    private Label _errorBannerLabel = null!;
    private Button _jumpToDiagnosticsButton = null!;
    private PanelContainer _unverifiedBannerContainer = null!;
    private Label _unverifiedBannerLabel = null!;

    // Interactive body (visible only when session.IsReady)
    private VBoxContainer _interactiveBody = null!;
    private Label _feedbackLabel = null!;

    // Left pane: Roster + Step controls
    private Button _resetSandboxButton = null!;
    private Label _globalStepLabel = null!;
    private OptionButton _stepScopeOption = null!;
    private Button _stepPlusOneButton = null!;
    private SpinBox _stepCountSpinBox = null!;
    private Button _stepPlusNButton = null!;
    private Button _inspectCasterButton = null!;
    private LineEdit _newTargetNameEdit = null!;
    private Button _addTargetButton = null!;
    private Button _selectAllTargetsButton = null!;
    private Button _clearSelectionButton = null!;
    private VBoxContainer _targetRowsContainer = null!;

    // Center pane: Inspected Unit + Caster Abilities
    private TabContainer _workspaceTabs = null!;
    private GasUnitInspectorView _unitInspectorView = null!;
    private GasCasterAbilitiesView _casterAbilitiesView = null!;

    // Right pane: Read-only Operation Log
    private Label _operationLogHeaderLabel = null!;
    private Button _clearLogButton = null!;
    private TextEdit _operationLogEdit = null!;

    private GasPlaygroundSession? _session;
    private bool _isRefreshing;
    private bool _isCleanedUp;

    public GasPlaygroundPanelView()
    {
        Name = "PlaygroundView";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        BuildUi();
    }

    public event Action? JumpToValidationRequested;

    public bool IsBlockedByErrors { get; private set; }

    public HBoxContainer ErrorBannerContainer => _errorBannerContainer;

    public Button JumpToDiagnosticsButton => _jumpToDiagnosticsButton;

    public PanelContainer UnverifiedBannerContainer => _unverifiedBannerContainer;

    public VBoxContainer InteractiveBody => _interactiveBody;

    public Button ResetSandboxButton => _resetSandboxButton;

    public OptionButton StepScopeOption => _stepScopeOption;

    public Button StepPlusOneButton => _stepPlusOneButton;

    public SpinBox StepCountSpinBox => _stepCountSpinBox;

    public Button StepPlusNButton => _stepPlusNButton;

    public Button InspectCasterButton => _inspectCasterButton;

    public LineEdit NewTargetNameEdit => _newTargetNameEdit;

    public Button AddTargetButton => _addTargetButton;

    public Button SelectAllTargetsButton => _selectAllTargetsButton;

    public Button ClearSelectionButton => _clearSelectionButton;

    public GasUnitInspectorView UnitInspectorView => _unitInspectorView;

    public GasCasterAbilitiesView CasterAbilitiesView => _casterAbilitiesView;

    public TextEdit OperationLogEdit => _operationLogEdit;

    public Button ClearLogButton => _clearLogButton;

    public Label FeedbackLabel => _feedbackLabel;

    public void Refresh(GasPlaygroundSession? session)
    {
        if (_isCleanedUp)
        {
            return;
        }

        _session = session;
        _unitInspectorView.Bind(session, ReportFeedback);
        _casterAbilitiesView.Bind(session, ReportFeedback);

        _isRefreshing = true;
        try
        {
            GasResourceValidationReport? report = session?.ValidationReport;
            if (session is null || report is null)
            {
                IsBlockedByErrors = false;
                _notLoadedLabel.Visible = true;
                _errorBannerContainer.Visible = false;
                _unverifiedBannerContainer.Visible = false;
                _interactiveBody.Visible = false;
                ClearTargetRowBindings();
                return;
            }

            _notLoadedLabel.Visible = false;
            if (report.HasErrors || !session.IsReady)
            {
                IsBlockedByErrors = true;
                _errorBannerContainer.Visible = true;
                _errorBannerLabel.Text =
                    $"GAS Playground blocked: {report.ErrorCount} validation error(s) in '{report.RootDirectory}'. " +
                    "Fix all errors in the Validation & Diagnostics tab and click Reload.";
                _unverifiedBannerContainer.Visible = false;
                _interactiveBody.Visible = false;
                ClearTargetRowBindings();
                return;
            }

            IsBlockedByErrors = false;
            _errorBannerContainer.Visible = false;
            _unverifiedBannerContainer.Visible = session.IsUnverified;
            _unverifiedBannerLabel.Text =
                "Unverified: tag_catalog.tres was not found in this GAS Config Directory. " +
                "Playground is active in memory without full GameplayTag catalog verification.";
            _interactiveBody.Visible = true;

            _globalStepLabel.Text = $"Global Steps: {session.GlobalStepCount}";
            bool casterInspected = string.Equals(
                session.InspectedUnitId,
                GasPlaygroundSession.CasterUnitId,
                StringComparison.OrdinalIgnoreCase);
            _inspectCasterButton.Text = casterInspected ? "[Inspected] Caster" : "Caster";

            RebuildTargetRows(session);
            _unitInspectorView.Refresh(session);
            _casterAbilitiesView.Refresh(session);
            RefreshOperationLog(session);
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    /// <summary>
    /// Triggers the roster Inspect button for <paramref name="unitId"/> through the same UI callback
    /// path clicked by a user in the Editor.
    /// </summary>
    public bool TriggerInspectUnit(string unitId)
    {
        if (_isCleanedUp || _session is null || !_session.IsReady)
        {
            return false;
        }

        if (string.Equals(unitId, GasPlaygroundSession.CasterUnitId, StringComparison.OrdinalIgnoreCase))
        {
            _inspectCasterButton.EmitSignal(BaseButton.SignalName.Pressed);
            return true;
        }

        for (int i = 0; i < _targetRowBindings.Count; i++)
        {
            if (string.Equals(_targetRowBindings[i].UnitId, unitId, StringComparison.OrdinalIgnoreCase))
            {
                _targetRowBindings[i].InspectButton.EmitSignal(BaseButton.SignalName.Pressed);
                return true;
            }
        }

        return false;
    }

    public bool TriggerSetTargetChecked(string targetUnitId, bool isChecked)
    {
        if (_isCleanedUp || _session is null || !_session.IsReady)
        {
            return false;
        }

        for (int i = 0; i < _targetRowBindings.Count; i++)
        {
            if (string.Equals(_targetRowBindings[i].UnitId, targetUnitId, StringComparison.OrdinalIgnoreCase))
            {
                _targetRowBindings[i].Check.ButtonPressed = isChecked;
                return true;
            }
        }

        return false;
    }

    public bool TriggerRemoveTarget(string targetUnitId)
    {
        if (_isCleanedUp || _session is null || !_session.IsReady)
        {
            return false;
        }

        for (int i = 0; i < _targetRowBindings.Count; i++)
        {
            if (string.Equals(_targetRowBindings[i].UnitId, targetUnitId, StringComparison.OrdinalIgnoreCase))
            {
                _targetRowBindings[i].RemoveButton.EmitSignal(BaseButton.SignalName.Pressed);
                return true;
            }
        }

        return false;
    }

    public void Cleanup()
    {
        if (_isCleanedUp)
        {
            return;
        }

        _isCleanedUp = true;
        JumpToValidationRequested = null;
        _session = null;

        ClearTargetRowBindings();

        if (_jumpToDiagnosticsButton is not null && GodotObject.IsInstanceValid(_jumpToDiagnosticsButton))
        {
            _jumpToDiagnosticsButton.Pressed -= OnJumpToDiagnosticsPressed;
        }

        if (_resetSandboxButton is not null && GodotObject.IsInstanceValid(_resetSandboxButton))
        {
            _resetSandboxButton.Pressed -= OnResetSandboxPressed;
        }

        if (_stepPlusOneButton is not null && GodotObject.IsInstanceValid(_stepPlusOneButton))
        {
            _stepPlusOneButton.Pressed -= OnStepPlusOnePressed;
        }

        if (_stepPlusNButton is not null && GodotObject.IsInstanceValid(_stepPlusNButton))
        {
            _stepPlusNButton.Pressed -= OnStepPlusNPressed;
        }

        if (_inspectCasterButton is not null && GodotObject.IsInstanceValid(_inspectCasterButton))
        {
            _inspectCasterButton.Pressed -= OnInspectCasterPressed;
        }

        if (_addTargetButton is not null && GodotObject.IsInstanceValid(_addTargetButton))
        {
            _addTargetButton.Pressed -= OnAddTargetPressed;
        }

        if (_selectAllTargetsButton is not null && GodotObject.IsInstanceValid(_selectAllTargetsButton))
        {
            _selectAllTargetsButton.Pressed -= OnSelectAllTargetsPressed;
        }

        if (_clearSelectionButton is not null && GodotObject.IsInstanceValid(_clearSelectionButton))
        {
            _clearSelectionButton.Pressed -= OnClearSelectionPressed;
        }

        if (_clearLogButton is not null && GodotObject.IsInstanceValid(_clearLogButton))
        {
            _clearLogButton.Pressed -= OnClearLogPressed;
        }

        if (_unitInspectorView is not null && GodotObject.IsInstanceValid(_unitInspectorView))
        {
            _unitInspectorView.Cleanup();
        }

        if (_casterAbilitiesView is not null && GodotObject.IsInstanceValid(_casterAbilitiesView))
        {
            _casterAbilitiesView.Cleanup();
        }
    }

    public override void _ExitTree()
    {
        Cleanup();
    }

    private void BuildUi()
    {
        _notLoadedLabel = new Label
        {
            Name = "NotLoadedLabel",
            Text = "Load a GAS Config Directory from the top bar to launch the in-memory GAS Playground.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        AddChild(_notLoadedLabel);

        // Error Gate Banner
        _errorBannerContainer = new HBoxContainer
        {
            Name = "ErrorBannerContainer",
            Visible = false,
        };
        _errorBannerLabel = new Label
        {
            Name = "ErrorBannerLabel",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _errorBannerLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.45f, 0.45f));
        _errorBannerContainer.AddChild(_errorBannerLabel);

        _jumpToDiagnosticsButton = new Button
        {
            Name = "JumpToDiagnosticsButton",
            Text = "View Diagnostics",
        };
        _jumpToDiagnosticsButton.Pressed += OnJumpToDiagnosticsPressed;
        _errorBannerContainer.AddChild(_jumpToDiagnosticsButton);
        AddChild(_errorBannerContainer);

        // Unverified Banner
        _unverifiedBannerContainer = new PanelContainer
        {
            Name = "UnverifiedBannerContainer",
            Visible = false,
        };
        _unverifiedBannerLabel = new Label
        {
            Name = "UnverifiedBannerLabel",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _unverifiedBannerLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.85f, 0.35f));
        _unverifiedBannerContainer.AddChild(_unverifiedBannerLabel);
        AddChild(_unverifiedBannerContainer);

        // Interactive Body
        _interactiveBody = new VBoxContainer
        {
            Name = "InteractiveBody",
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        AddChild(_interactiveBody);

        _feedbackLabel = new Label
        {
            Name = "FeedbackLabel",
            Visible = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _feedbackLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.65f, 0.35f));
        _interactiveBody.AddChild(_feedbackLabel);

        var outerSplit = new HSplitContainer
        {
            Name = "PlaygroundOuterSplit",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _interactiveBody.AddChild(outerSplit);

        outerSplit.AddChild(BuildLeftRosterAndStepPane());

        var rightSplit = new HSplitContainer
        {
            Name = "PlaygroundRightSplit",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        outerSplit.AddChild(rightSplit);

        rightSplit.AddChild(BuildCenterWorkspacePane());
        rightSplit.AddChild(BuildRightOperationLogPane());
    }

    private Control BuildLeftRosterAndStepPane()
    {
        var left = new VBoxContainer
        {
            Name = "RosterAndStepPane",
            CustomMinimumSize = new Vector2(250, 0),
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };

        var topControls = new HBoxContainer { Name = "SandboxHeaderControls" };
        _globalStepLabel = new Label
        {
            Name = "GlobalStepLabel",
            Text = "Global Steps: 0",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        topControls.AddChild(_globalStepLabel);

        _resetSandboxButton = new Button
        {
            Name = "ResetSandboxButton",
            Text = "Reset Sandbox",
        };
        _resetSandboxButton.Pressed += OnResetSandboxPressed;
        topControls.AddChild(_resetSandboxButton);
        left.AddChild(topControls);

        // Step advancement controls
        var stepScopeRow = new HBoxContainer { Name = "StepScopeRow" };
        stepScopeRow.AddChild(new Label { Text = "Step Scope:" });
        _stepScopeOption = new OptionButton
        {
            Name = "StepScopeOption",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _stepScopeOption.AddItem("Global (All Units)", (int)GasPlaygroundStepScope.Global);
        _stepScopeOption.AddItem("Inspected Unit", (int)GasPlaygroundStepScope.InspectedUnit);
        _stepScopeOption.Selected = (int)GasPlaygroundStepScope.Global;
        stepScopeRow.AddChild(_stepScopeOption);
        left.AddChild(stepScopeRow);

        var stepButtonsRow = new HBoxContainer { Name = "StepButtonsRow" };
        _stepPlusOneButton = new Button
        {
            Name = "StepPlusOneButton",
            Text = "+1 Step",
        };
        _stepPlusOneButton.Pressed += OnStepPlusOnePressed;
        stepButtonsRow.AddChild(_stepPlusOneButton);

        _stepCountSpinBox = new SpinBox
        {
            Name = "StepCountSpinBox",
            MinValue = 1,
            MaxValue = 999,
            Step = 1,
            Value = 2,
            CustomMinimumSize = new Vector2(68, 0),
        };
        stepButtonsRow.AddChild(_stepCountSpinBox);

        _stepPlusNButton = new Button
        {
            Name = "StepPlusNButton",
            Text = "+N Steps",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _stepPlusNButton.Pressed += OnStepPlusNPressed;
        stepButtonsRow.AddChild(_stepPlusNButton);
        left.AddChild(stepButtonsRow);

        left.AddChild(new HSeparator());

        // Caster inspect button
        _inspectCasterButton = new Button
        {
            Name = "InspectCasterButton",
            Text = "[Inspected] Caster",
        };
        _inspectCasterButton.Pressed += OnInspectCasterPressed;
        left.AddChild(_inspectCasterButton);

        // Target toolbar
        var addTargetRow = new HBoxContainer { Name = "AddTargetRow" };
        _newTargetNameEdit = new LineEdit
        {
            Name = "NewTargetNameEdit",
            PlaceholderText = "Optional target name",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        addTargetRow.AddChild(_newTargetNameEdit);

        _addTargetButton = new Button
        {
            Name = "AddTargetButton",
            Text = "+ Target",
        };
        _addTargetButton.Pressed += OnAddTargetPressed;
        addTargetRow.AddChild(_addTargetButton);
        left.AddChild(addTargetRow);

        var selectRow = new HBoxContainer { Name = "TargetSelectionRow" };
        _selectAllTargetsButton = new Button
        {
            Name = "SelectAllTargetsButton",
            Text = "Select All",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _selectAllTargetsButton.Pressed += OnSelectAllTargetsPressed;
        selectRow.AddChild(_selectAllTargetsButton);

        _clearSelectionButton = new Button
        {
            Name = "ClearSelectionButton",
            Text = "Clear",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _clearSelectionButton.Pressed += OnClearSelectionPressed;
        selectRow.AddChild(_clearSelectionButton);
        left.AddChild(selectRow);

        var scroll = new ScrollContainer
        {
            Name = "TargetRowsScroll",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 90),
        };
        _targetRowsContainer = new VBoxContainer
        {
            Name = "TargetRowsContainer",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        scroll.AddChild(_targetRowsContainer);
        left.AddChild(scroll);

        return left;
    }

    private Control BuildCenterWorkspacePane()
    {
        _workspaceTabs = new TabContainer
        {
            Name = "PlaygroundWorkspaceTabs",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(460, 0),
        };

        _unitInspectorView = new GasUnitInspectorView();
        _workspaceTabs.AddChild(_unitInspectorView);
        _workspaceTabs.SetTabTitle(0, "Inspected Unit");

        _casterAbilitiesView = new GasCasterAbilitiesView();
        _workspaceTabs.AddChild(_casterAbilitiesView);
        _workspaceTabs.SetTabTitle(1, "Caster Abilities");

        return _workspaceTabs;
    }

    private Control BuildRightOperationLogPane()
    {
        var right = new VBoxContainer
        {
            Name = "OperationLogPane",
            CustomMinimumSize = new Vector2(240, 0),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };

        var header = new HBoxContainer { Name = "OperationLogHeader" };
        _operationLogHeaderLabel = new Label
        {
            Name = "OperationLogHeaderLabel",
            Text = "Operation Log (0)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        header.AddChild(_operationLogHeaderLabel);

        _clearLogButton = new Button
        {
            Name = "ClearLogButton",
            Text = "Clear Log",
        };
        _clearLogButton.Pressed += OnClearLogPressed;
        header.AddChild(_clearLogButton);
        right.AddChild(header);

        _operationLogEdit = new TextEdit
        {
            Name = "OperationLogEdit",
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        right.AddChild(_operationLogEdit);

        return right;
    }

    private void RebuildTargetRows(GasPlaygroundSession session)
    {
        IReadOnlyList<GasPlaygroundUnitSummary> targets = session.Targets;
        if (TargetsMatchCurrentRows(targets))
        {
            for (int i = 0; i < targets.Count; i++)
            {
                GasPlaygroundUnitSummary target = targets[i];
                TargetRowBinding binding = _targetRowBindings[i];
                binding.Check.SetPressedNoSignal(target.IsSelectedForTargeting);
                binding.InspectButton.Text = target.IsInspected
                    ? $"[Inspected] {target.DisplayName}"
                    : target.DisplayName;
            }

            return;
        }

        ClearTargetRowBindings();

        for (int i = 0; i < targets.Count; i++)
        {
            GasPlaygroundUnitSummary target = targets[i];
            string capturedUnitId = target.UnitId;

            var row = new HBoxContainer
            {
                Name = $"TargetRow_{capturedUnitId}",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };

            var check = new CheckBox
            {
                Name = $"Check_{capturedUnitId}",
                ButtonPressed = target.IsSelectedForTargeting,
                TooltipText = $"Include {target.DisplayName} in ability activation targets",
            };
            CheckBox.ToggledEventHandler onToggled = pressed =>
            {
                if (!_isRefreshing && !_isCleanedUp)
                {
                    _session?.SetTargetSelected(capturedUnitId, pressed);
                }
            };
            check.Toggled += onToggled;
            row.AddChild(check);

            var inspectBtn = new Button
            {
                Name = $"Inspect_{capturedUnitId}",
                Text = target.IsInspected ? $"[Inspected] {target.DisplayName}" : target.DisplayName,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            Action onInspect = () =>
            {
                if (!_isRefreshing && !_isCleanedUp)
                {
                    _session?.SelectInspectedUnit(capturedUnitId);
                }
            };
            inspectBtn.Pressed += onInspect;
            row.AddChild(inspectBtn);

            var removeBtn = new Button
            {
                Name = $"Remove_{capturedUnitId}",
                Text = "X",
                TooltipText = $"Remove {target.DisplayName}",
            };
            Action onRemove = () =>
            {
                if (!_isRefreshing && !_isCleanedUp)
                {
                    _session?.RemoveTarget(capturedUnitId);
                }
            };
            removeBtn.Pressed += onRemove;
            row.AddChild(removeBtn);

            _targetRowsContainer.AddChild(row);
            _targetRowBindings.Add(new TargetRowBinding(
                capturedUnitId,
                row,
                check,
                inspectBtn,
                removeBtn,
                onToggled,
                onInspect,
                onRemove));
        }
    }

    private bool TargetsMatchCurrentRows(IReadOnlyList<GasPlaygroundUnitSummary> targets)
    {
        if (targets.Count != _targetRowBindings.Count)
        {
            return false;
        }

        for (int i = 0; i < targets.Count; i++)
        {
            if (!string.Equals(targets[i].UnitId, _targetRowBindings[i].UnitId, StringComparison.OrdinalIgnoreCase) ||
                !GodotObject.IsInstanceValid(_targetRowBindings[i].Row))
            {
                return false;
            }
        }

        return true;
    }

    private void ClearTargetRowBindings()
    {
        for (int i = 0; i < _targetRowBindings.Count; i++)
        {
            TargetRowBinding binding = _targetRowBindings[i];
            if (GodotObject.IsInstanceValid(binding.Check))
            {
                binding.Check.Toggled -= binding.OnToggled;
            }

            if (GodotObject.IsInstanceValid(binding.InspectButton))
            {
                binding.InspectButton.Pressed -= binding.OnInspect;
            }

            if (GodotObject.IsInstanceValid(binding.RemoveButton))
            {
                binding.RemoveButton.Pressed -= binding.OnRemove;
            }

            if (GodotObject.IsInstanceValid(binding.Row))
            {
                if (binding.Row.GetParent() == _targetRowsContainer)
                {
                    _targetRowsContainer.RemoveChild(binding.Row);
                }

                binding.Row.QueueFree();
            }
        }

        _targetRowBindings.Clear();
    }

    private void RefreshOperationLog(GasPlaygroundSession session)
    {
        IReadOnlyList<GasPlaygroundLogEntry> entries = session.OperationLog;
        _operationLogHeaderLabel.Text = $"Operation Log ({entries.Count})";

        if (entries.Count == 0)
        {
            _operationLogEdit.Text = string.Empty;
            return;
        }

        var sb = new StringBuilder();
        for (int i = 0; i < entries.Count; i++)
        {
            GasPlaygroundLogEntry entry = entries[i];
            if (i > 0)
            {
                sb.AppendLine();
            }

            sb.Append("[#")
              .Append(entry.SequenceNumber)
              .Append(" | S")
              .Append(entry.TotalGlobalSteps)
              .Append(" | ")
              .Append(entry.Kind)
              .Append(" | ")
              .Append(entry.IsSuccess ? "OK" : "FAIL")
              .Append("] ")
              .Append(entry.Summary);
        }

        _operationLogEdit.Text = sb.ToString();
    }

    private void ReportFeedback(string message)
    {
        if (_isCleanedUp)
        {
            return;
        }

        _feedbackLabel.Text = message;
        _feedbackLabel.Visible = !string.IsNullOrWhiteSpace(message);
    }

    private void OnJumpToDiagnosticsPressed()
    {
        JumpToValidationRequested?.Invoke();
    }

    private void OnResetSandboxPressed()
    {
        ReportFeedback(string.Empty);
        _session?.Reset();
    }

    private void OnStepPlusOnePressed()
    {
        ReportFeedback(string.Empty);
        var scope = (GasPlaygroundStepScope)_stepScopeOption.Selected;
        _session?.AdvanceStep(1, scope);
    }

    private void OnStepPlusNPressed()
    {
        ReportFeedback(string.Empty);
        var scope = (GasPlaygroundStepScope)_stepScopeOption.Selected;
        int steps = (int)Math.Round(_stepCountSpinBox.Value);
        _session?.AdvanceStep(steps, scope);
    }

    private void OnInspectCasterPressed()
    {
        _session?.SelectInspectedUnit(GasPlaygroundSession.CasterUnitId);
    }

    private void OnAddTargetPressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        string? customName = string.IsNullOrWhiteSpace(_newTargetNameEdit.Text)
            ? null
            : _newTargetNameEdit.Text.Trim();
        _newTargetNameEdit.Text = string.Empty;
        _session.AddTarget(customName, selectedForTargeting: true);
    }

    private void OnSelectAllTargetsPressed()
    {
        _session?.SelectAllTargets();
    }

    private void OnClearSelectionPressed()
    {
        _session?.ClearTargetSelection();
    }

    private void OnClearLogPressed()
    {
        _session?.ClearLog();
    }

    private sealed class TargetRowBinding
    {
        public TargetRowBinding(
            string unitId,
            HBoxContainer row,
            CheckBox check,
            Button inspectButton,
            Button removeButton,
            CheckBox.ToggledEventHandler onToggled,
            Action onInspect,
            Action onRemove)
        {
            UnitId = unitId;
            Row = row;
            Check = check;
            InspectButton = inspectButton;
            RemoveButton = removeButton;
            OnToggled = onToggled;
            OnInspect = onInspect;
            OnRemove = onRemove;
        }

        public string UnitId { get; }

        public HBoxContainer Row { get; }

        public CheckBox Check { get; }

        public Button InspectButton { get; }

        public Button RemoveButton { get; }

        public CheckBox.ToggledEventHandler OnToggled { get; }

        public Action OnInspect { get; }

        public Action OnRemove { get; }
    }
}
