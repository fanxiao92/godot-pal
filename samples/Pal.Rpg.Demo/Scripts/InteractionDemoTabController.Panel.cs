using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.UI;

public partial class InteractionDemoTabController
{
    private Label? _feedbackLabel;
    private Label? _stageSummaryLabel;
    private Label? _manualFocusLabel;
    private Label? _contactFocusLabel;
    private Label? _requestSessionLabel;
    private Label? _diagnosticsSummaryLabel;
    private Label? _diagnosticsDetailLabel;

    private Button? _repairButton;
    private Button? _breakDemoButton;
    private Button? _doorToggleButton;
    private Button? _plateToggleButton;
    private Button? _externalModeButton;
    private Button? _chestLifecycleButton;
    private Button? _staleCompleteButton;
    private Button? _staleCancelButton;
    private CheckBox? _rebuildOnPlateCheckBox;
    private TextEdit? _eventLogText;

    private void BuildControlPanel(VBoxContainer parent)
    {
        var feedbackPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        parent.AddChild(feedbackPanel);

        var feedbackMargin = new MarginContainer();
        feedbackMargin.AddThemeConstantOverride("margin_left", 8);
        feedbackMargin.AddThemeConstantOverride("margin_top", 4);
        feedbackMargin.AddThemeConstantOverride("margin_right", 8);
        feedbackMargin.AddThemeConstantOverride("margin_bottom", 4);
        feedbackPanel.AddChild(feedbackMargin);

        _feedbackLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _feedbackLabel.AddThemeFontSizeOverride("font_size", 12);
        feedbackMargin.AddChild(_feedbackLabel);

        // Section 1: Live Focus, Request & Session State
        parent.AddChild(CreateHeader("1. 实时状态（双源焦点 / 待决请求 / 活跃会话）"));

        _stageSummaryLabel = CreateInfoLabel(AccentColor);
        parent.AddChild(_stageSummaryLabel);

        _manualFocusLabel = CreateInfoLabel(Colors.White);
        parent.AddChild(_manualFocusLabel);

        _contactFocusLabel = CreateInfoLabel(Colors.White);
        parent.AddChild(_contactFocusLabel);

        _requestSessionLabel = CreateInfoLabel(WarningColor);
        parent.AddChild(_requestSessionLabel);

        parent.AddChild(new HSeparator());

        // Section 2: Authoring Diagnostics & One-Click Repair
        parent.AddChild(CreateHeader("2. 场景配置诊断与一键修正"));

        _diagnosticsSummaryLabel = CreateInfoLabel(WarningColor);
        parent.AddChild(_diagnosticsSummaryLabel);

        _diagnosticsDetailLabel = CreateInfoLabel(MutedColor);
        parent.AddChild(_diagnosticsDetailLabel);

        HBoxContainer diagButtons = CreateRow(parent);
        AddButton(diagButtons, "重新校验 (ValidateScene)", () => _ = RunValidateScene());
        _repairButton = AddButton(diagButtons, "一键修正坏配置并 Revalidate", () => _ = RepairBrokenConfiguration());
        _breakDemoButton = AddButton(diagButtons, "复现坏配置", () => _ = RestoreBrokenConfiguration());

        parent.AddChild(new HSeparator());

        // Section 3: Movement, Facing & Sensor Pull
        parent.AddChild(CreateHeader("3. 移动转向与显式双源检查（拉取边界）"));

        HBoxContainer moveRow = CreateRow(parent);
        AddButton(moveRow, "↑ 上", () => MovePlayer(Vector2.Up * KeyboardStepDistance));
        AddButton(moveRow, "↓ 下", () => MovePlayer(Vector2.Down * KeyboardStepDistance));
        AddButton(moveRow, "← 左", () => MovePlayer(Vector2.Left * KeyboardStepDistance));
        AddButton(moveRow, "→ 右", () => MovePlayer(Vector2.Right * KeyboardStepDistance));

        HBoxContainer presetRow1 = CreateRow(parent);
        AddButton(presetRow1, "出生点", () => TeleportPlayer(InteractionStageController.SpawnPosition, Vector2.Up, "出生点"));
        AddButton(presetRow1, "去 NPC", () => TeleportPlayer(InteractionStageController.NpcFrontPosition, Vector2.Left, "NPC 前"));
        AddButton(presetRow1, "去宝箱", () => TeleportPlayer(InteractionStageController.ChestFrontPosition, Vector2.Right, "宝箱前"));
        AddButton(presetRow1, "去锁门", () => TeleportPlayer(InteractionStageController.DoorFrontPosition, Vector2.Right, "锁门前"));

        HBoxContainer presetRow2 = CreateRow(parent);
        AddButton(presetRow2, "踩踏板", () => TeleportPlayer(InteractionStageController.FloorPlatePosition, Vector2.Down, "踏板机关"));
        AddButton(presetRow2, "去路牌", () => TeleportPlayer(InteractionStageController.SignpostFrontPosition, Vector2.Down, "故障路牌前"));
        AddButton(presetRow2, "贴障碍(L1)", () => TeleportPlayer(InteractionStageController.ObstacleFrontPosition, Vector2.Up, "非交互障碍"));

        HBoxContainer checkRow = CreateRow(parent);
        AddButton(checkRow, "执行 Manual 检查", () => _ = ExecuteManualCheck());
        AddButton(checkRow, "执行 Contact 检查", () => _ = ExecuteContactCheck());

        parent.AddChild(new HSeparator());

        // Section 4: Request, Session & Stale Callback
        parent.AddChild(CreateHeader("4. 请求 / 会话操控与滞留旧回调"));

        HBoxContainer reqRow = CreateRow(parent);
        AddButton(reqRow, "发起默认交互 (Manual)", () => _ = RequestDefaultInteraction(InteractionSource.Manual));
        AddButton(reqRow, "发起默认交互 (Contact)", () => _ = RequestDefaultInteraction(InteractionSource.Contact));

        HBoxContainer decisionRow = CreateRow(parent);
        AddButton(decisionRow, "批准请求", () => _ = ApproveLatestPendingRequest());
        AddButton(decisionRow, "拒绝请求", () => _ = DenyLatestPendingRequest());
        AddButton(decisionRow, "完成会话", () => _ = CompleteActiveSession());
        AddButton(decisionRow, "取消会话", () => _ = CancelActiveSession());

        HBoxContainer staleRow = CreateRow(parent);
        _staleCompleteButton = AddButton(staleRow, "滞留旧回调 Complete", () => _ = TestStaleSessionCallback(useCancel: false));
        _staleCancelButton = AddButton(staleRow, "滞留旧回调 Cancel", () => _ = TestStaleSessionCallback(useCancel: true));

        parent.AddChild(new HSeparator());

        // Section 5: Dynamic Conditions, External Feed & Lifecycle Rebuild
        parent.AddChild(CreateHeader("5. 动态条件 / 外部直投 / 生命周期与舞台重建"));

        HBoxContainer condRow = CreateRow(parent);
        _doorToggleButton = AddButton(condRow, "切换门锁", ToggleDoorUnlocked);
        _plateToggleButton = AddButton(condRow, "切换踏板条件", ToggleFloorPlateArmed);
        AddButton(condRow, "重置宝箱", ResetChest);

        HBoxContainer extRow = CreateRow(parent);
        _externalModeButton = AddButton(extRow, "外部候选模式: 关", ToggleExternalCandidateMode);
        AddButton(extRow, "投喂外部候选", () => _ = FeedExternalCandidates());
        _chestLifecycleButton = AddButton(extRow, "移除宝箱节点", ToggleTreasureChestNode);

        HBoxContainer rebuildRow = CreateRow(parent);
        _rebuildOnPlateCheckBox = new CheckBox
        {
            Text = "重建时出生在踏板(验不误触)",
            ButtonPressed = _rebuildSpawnOnFloorPlate,
            FocusMode = FocusModeEnum.None,
        };
        _rebuildOnPlateCheckBox.Toggled += pressed => _rebuildSpawnOnFloorPlate = pressed;
        rebuildRow.AddChild(_rebuildOnPlateCheckBox);
        AddButton(rebuildRow, "卸载并重建舞台", OnRebuildStageButtonPressed);

        parent.AddChild(new HSeparator());

        // Section 6: FIFO Event Log
        HBoxContainer logHeaderRow = CreateRow(parent);
        Label logHeader = CreateHeader("6. 事件与操作日志（FIFO 同步派发）");
        logHeader.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        logHeaderRow.AddChild(logHeader);
        AddButton(logHeaderRow, "清空日志", ClearEventLog, expand: false);

        _eventLogText = new TextEdit
        {
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 120f),
        };
        parent.AddChild(_eventLogText);
    }

    private void ClearEventLog()
    {
        _eventLog.Clear();
        RequestRenderPanel();
    }

    private void RenderStageSummaryOnly()
    {
        InteractionStageController? stage = Stage;
        int registeredCount = stage?.Host.RegisteredNodeCount ?? 0;
        string modeText = _isExternalCandidateMode ? "外部直投" : "2D双区拉取";
        string posText = stage is not null
            ? $"({stage.PlayerPosition.X:F0},{stage.PlayerPosition.Y:F0})"
            : "(-,-)";
        int rawManual = stage?.SensorAdapter?.RawManualOverlapCount ?? 0;
        int rawContact = stage?.SensorAdapter?.RawContactOverlapCount ?? 0;

        SetText(
            _stageSummaryLabel,
            $"舞台代数: #{_stageGeneration} | 已注册对象: {registeredCount} | 模式: {modeText} | 位置: {posText} | 原始重叠(M/C): {rawManual}/{rawContact}");
    }

    private void RenderPanel()
    {
        if (_feedbackLabel is not null)
        {
            string prefix = _lastFeedbackSuccess ? "[OK]" : "[ERR]";
            _feedbackLabel.Text = $"{prefix} {_lastFeedback}";
            _feedbackLabel.AddThemeColorOverride("font_color", _lastFeedbackSuccess ? SuccessColor : ErrorColor);
        }

        InteractionStageController? stage = Stage;
        RenderStageSummaryOnly();

        InteractionSelectionSnapshot manual = _interactionSystem.GetSelection(PlayerInteractorId, InteractionSource.Manual);
        InteractionSelectionSnapshot contact = _interactionSystem.GetSelection(PlayerInteractorId, InteractionSource.Contact);

        SetText(_manualFocusLabel, FormatSelectionLine("Manual 焦点", manual));
        SetText(_contactFocusLabel, FormatSelectionLine("Contact 焦点", contact));

        IReadOnlyList<InteractionRequest> pending = _interactionSystem.GetPendingRequests(PlayerInteractorId);
        string pendingText = pending.Count == 0
            ? "无"
            : string.Join(", ", pending.Select(r => $"#{r.RequestId.Value} {r.InteractableId}.{r.OptionId} ({r.Source})"));

        string activeSessionText = _interactionSystem.TryGetActiveSession(PlayerInteractorId, out InteractionSession? activeSession)
            ? $"#{activeSession.SessionId.Value} {activeSession.InteractableId}.{activeSession.OptionId} [{activeSession.CompletionMode}/{activeSession.Status}]"
            : "无";

        string cachedText = _cachedStaleSessionId.HasValue ? $"#{_cachedStaleSessionId.Value.Value}" : "无";
        SetText(_requestSessionLabel, $"待决请求: {pendingText} | 活跃会话: {activeSessionText} | 缓存旧句柄: {cachedText}");

        // Diagnostics panel
        SceneInteractionValidationReport report = stage?.Host.LastValidationReport ?? SceneInteractionValidationReport.Empty;
        if (_diagnosticsSummaryLabel is not null)
        {
            _diagnosticsSummaryLabel.Text = report.IsValid
                ? $"校验状态: 通过 ({report.ValidNodeCount}/{report.InspectedNodeCount} 合法，0 条告警)"
                : $"校验状态: 发现 {report.Diagnostics.Count} 条诊断 ({report.ValidNodeCount} 合法 / {report.InvalidNodeCount} 异常)";
            _diagnosticsSummaryLabel.AddThemeColorOverride("font_color", report.IsValid ? SuccessColor : ErrorColor);
        }

        if (_diagnosticsDetailLabel is not null)
        {
            _diagnosticsDetailLabel.Text = report.Diagnostics.Count == 0
                ? "无诊断告警。"
                : string.Join("\n", report.Diagnostics.Select(d => $"• [{d.Code}] 节点 '{d.NodePath}' ({d.InteractableId}): {d.Message}"));
            _diagnosticsDetailLabel.AddThemeColorOverride("font_color", report.Diagnostics.Count == 0 ? MutedColor : WarningColor);
        }

        if (_repairButton is not null)
        {
            _repairButton.Disabled = stage is null || report.IsValid;
        }

        if (_breakDemoButton is not null)
        {
            _breakDemoButton.Disabled = stage is null || !report.IsValid;
        }

        if (_doorToggleButton is not null)
        {
            _doorToggleButton.Text = stage?.IsDoorUnlocked == true ? "锁门 (当前:已解锁)" : "解锁门 (当前:上锁)";
        }

        if (_plateToggleButton is not null)
        {
            _plateToggleButton.Text = stage?.IsFloorPlateArmed == true ? "关闭踏板 (当前:已激活)" : "激活踏板 (当前:未激活)";
        }

        if (_externalModeButton is not null)
        {
            _externalModeButton.Text = _isExternalCandidateMode ? "外部候选模式: 开" : "外部候选模式: 关";
        }

        if (_chestLifecycleButton is not null)
        {
            _chestLifecycleButton.Text = stage?.IsTreasureChestPresent == true ? "移除宝箱节点" : "重注册宝箱节点";
        }

        bool hasCachedSession = _cachedStaleSessionId.HasValue && _cachedStaleSessionId.Value.IsValid;
        if (_staleCompleteButton is not null)
        {
            _staleCompleteButton.Disabled = !hasCachedSession;
        }

        if (_staleCancelButton is not null)
        {
            _staleCancelButton.Disabled = !hasCachedSession;
        }

        if (_eventLogText is not null)
        {
            _eventLogText.Text = string.Join("\n", _eventLog);
        }

        SyncStageFocusVisuals();
    }

    private static string FormatSelectionLine(string title, InteractionSelectionSnapshot snapshot)
    {
        if (!snapshot.HasFocus)
        {
            return $"{title}: 无焦点";
        }

        string options = string.Join(
            ", ",
            snapshot.AvailableOptions.Select(o => $"{o.OptionId}(p={o.Priority},{o.CompletionMode})"));
        return $"{title}: {snapshot.FocusedInteractableId} | 默认={snapshot.DefaultOption?.OptionId} | 可用=[{options}]";
    }

    private static Label CreateHeader(string text)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", 14);
        return label;
    }

    private static Label CreateInfoLabel(Color color)
    {
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeFontSizeOverride("font_size", 12);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static HBoxContainer CreateRow(VBoxContainer parent)
    {
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 6);
        parent.AddChild(row);
        return row;
    }

    private static Button AddButton(HBoxContainer row, string text, Action onPressed, bool expand = true)
    {
        var button = new Button
        {
            Text = text,
            SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkEnd,
            FocusMode = FocusModeEnum.None,
        };
        button.Pressed += onPressed;
        row.AddChild(button);
        return button;
    }

    private static void SetText(Label? label, string text)
    {
        if (label is not null)
        {
            label.Text = text;
        }
    }
}
