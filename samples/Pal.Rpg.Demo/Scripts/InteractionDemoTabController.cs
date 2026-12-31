using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.UI;

/// <summary>
/// Tab 2 controller for <c>Pal.Rpg.Demo</c>: mounts <c>InteractionStage2D.tscn</c> inside a dedicated
/// 2D <see cref="SubViewport"/>, owns a long-lived <see cref="InteractionSystem"/> across stage
/// unload/rebuild cycles, subscribes to FIFO interaction events, and binds the right-hand
/// diagnostics and interactive acceptance panel.
/// </summary>
public partial class InteractionDemoTabController : Control
{
    public const string StageScenePath = "res://Scenes/InteractionStage2D.tscn";
    public static readonly InteractorId PlayerInteractorId = InteractorId.Parse("demo.player");

    private const float KeyboardStepDistance = 18f;
    private const int MaxLogEntries = 140;

    private static readonly Color SuccessColor = new(0.55f, 0.90f, 0.62f);
    private static readonly Color ErrorColor = new(0.98f, 0.52f, 0.48f);
    private static readonly Color WarningColor = new(1.0f, 0.78f, 0.36f);
    private static readonly Color AccentColor = new(0.68f, 0.86f, 1.0f);
    private static readonly Color MutedColor = new(0.68f, 0.72f, 0.78f);

    private readonly InteractionSystem _interactionSystem = new();
    private readonly List<IDisposable> _subscriptions = [];
    private readonly List<string> _eventLog = [];

    private SubViewport? _stageViewport;
    private PackedScene? _stagePackedScene;
    private InteractionStageController? _stage;

    private int _stageGeneration;
    private int _logSequence;
    private bool _isExternalCandidateMode;
    private bool _isRebuilding;
    private bool _rebuildSpawnOnFloorPlate = true;
    private InteractionSessionId? _cachedStaleSessionId;
    private string _lastFeedback = "舞台已就绪：请先观察坏配置诊断或移动主角后显式执行检查。";
    private bool _lastFeedbackSuccess = true;

    public InteractionSystem InteractionSystem => _interactionSystem;

    public InteractionStageController? Stage => IsLive(_stage) ? _stage : null;

    public int StageGeneration => _stageGeneration;

    public bool IsExternalCandidateMode => _isExternalCandidateMode;

    public InteractionSessionId? CachedStaleSessionId => _cachedStaleSessionId;

    public IReadOnlyList<string> EventLog => _eventLog;

    public override void _Ready()
    {
        if (DemoShellController.IsInsideBootstrapVerificationHost(this))
        {
            return;
        }

        _stageViewport = GetNode<SubViewport>("%StageViewport");
        VBoxContainer controlContent = GetNode<VBoxContainer>("%ControlContent");

        BuildControlPanel(controlContent);
        SubscribeSystemEvents();

        _stagePackedScene = GD.Load<PackedScene>(StageScenePath);
        MountStageInstance(spawnOnFloorPlate: false);
        RenderPanel();
    }

    public override void _ExitTree()
    {
        for (int i = 0; i < _subscriptions.Count; i++)
        {
            _subscriptions[i].Dispose();
        }

        _subscriptions.Clear();
        base._ExitTree();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!IsVisibleInTree() || _isRebuilding || Stage is null)
        {
            return;
        }

        if (@event is not InputEventKey keyEvent || !keyEvent.Pressed || keyEvent.Echo)
        {
            return;
        }

        Vector2 delta = keyEvent.Keycode switch
        {
            Key.W or Key.Up => Vector2.Up,
            Key.S or Key.Down => Vector2.Down,
            Key.A or Key.Left => Vector2.Left,
            Key.D or Key.Right => Vector2.Right,
            _ => Vector2.Zero,
        };

        if (delta == Vector2.Zero)
        {
            return;
        }

        MovePlayer(delta * KeyboardStepDistance);
        GetViewport().SetInputAsHandled();
    }

    public void MovePlayer(Vector2 delta)
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        stage.MovePlayerBy(delta);
        SetFeedback(true, $"主角移动至 ({stage.PlayerPosition.X:F0}, {stage.PlayerPosition.Y:F0})，朝向 ({stage.PlayerFacing.X:F1}, {stage.PlayerFacing.Y:F1})；物理重叠仅更新原始集合，未自动触发选择。");
        RenderPanel();
    }

    public void TeleportPlayer(Vector2 position, Vector2 facing, string presetName)
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        stage.SetPlayerPose(position, facing);
        AppendLog($"[Move] 快速定位 -> {presetName} pos=({position.X:F0},{position.Y:F0}) facing=({facing.X:F1},{facing.Y:F1})");
        SetFeedback(true, $"已定位至【{presetName}】，请点击【执行 Manual 检查】或【执行 Contact 检查】拉取候选。");
        RenderPanel();
    }

    public SceneInteractionSyncResult? ExecuteManualCheck()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            SetFeedback(false, "当前无活跃交互舞台。");
            RenderPanel();
            return null;
        }

        if (_isExternalCandidateMode)
        {
            return FeedExternalCandidates();
        }

        if (stage.SensorAdapter is null)
        {
            SetFeedback(false, "2D 双区传感器适配器未就绪。");
            RenderPanel();
            return null;
        }

        SceneInteractionSyncResult sync = stage.Host.SyncSelection(PlayerInteractorId, InteractionSource.Manual, stage.SensorAdapter);
        string focusText = sync.SelectionResult.Value?.HasFocus == true
            ? $"{sync.SelectionResult.Value.FocusedInteractableId} (default={sync.SelectionResult.Value.DefaultOption?.OptionId})"
            : "无焦点";
        AppendLog($"[Pull:Manual] submitted={sync.SubmittedCandidates.Count} -> {focusText}");
        SetFeedback(sync.SelectionResult.IsSuccess, $"Manual 检查完成：提交 {sync.SubmittedCandidates.Count} 个候选，当前焦点：{focusText}。");
        RenderPanel();
        return sync;
    }

    public SceneInteractionSyncResult? ExecuteContactCheck()
    {
        InteractionStageController? stage = Stage;
        if (stage is null || stage.SensorAdapter is null)
        {
            SetFeedback(false, "当前无活跃交互舞台或传感器适配器未就绪。");
            RenderPanel();
            return null;
        }

        SceneInteractionSyncResult sync = stage.Host.SyncSelection(PlayerInteractorId, InteractionSource.Contact, stage.SensorAdapter);
        string focusText = sync.SelectionResult.Value?.HasFocus == true
            ? $"{sync.SelectionResult.Value.FocusedInteractableId} (default={sync.SelectionResult.Value.DefaultOption?.OptionId})"
            : "无焦点";
        AppendLog($"[Pull:Contact] submitted={sync.SubmittedCandidates.Count} -> {focusText}");
        SetFeedback(sync.SelectionResult.IsSuccess, $"Contact 检查完成：提交 {sync.SubmittedCandidates.Count} 个候选，当前焦点：{focusText}。");
        RenderPanel();
        return sync;
    }

    public SceneInteractionSyncResult? FeedExternalCandidates()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            SetFeedback(false, "当前无活跃交互舞台。");
            RenderPanel();
            return null;
        }

        InteractionCandidate[] candidates =
        [
            new InteractionCandidate(InteractableId.Parse(InteractionStageController.ChestInteractableId), Priority: 50),
            new InteractionCandidate(InteractableId.Parse(InteractionStageController.NpcInteractableId), Priority: 10),
        ];

        SceneInteractionSyncResult sync = stage.Host.SubmitExternalCandidates(PlayerInteractorId, InteractionSource.Manual, candidates);
        string focusText = sync.SelectionResult.Value?.HasFocus == true
            ? $"{sync.SelectionResult.Value.FocusedInteractableId} (default={sync.SelectionResult.Value.DefaultOption?.OptionId})"
            : "无焦点";
        AppendLog($"[ExternalFeed:Manual] submitted=[chest(50), npc(10)] -> {focusText}");
        SetFeedback(sync.SelectionResult.IsSuccess, $"外部候选直投完成（无需物理移动）：当前 Manual 焦点为 {focusText}。");
        RenderPanel();
        return sync;
    }

    public void ToggleExternalCandidateMode()
    {
        _isExternalCandidateMode = !_isExternalCandidateMode;
        AppendLog($"[Mode] 外部候选直投模式 -> {(_isExternalCandidateMode ? "开启" : "关闭")}");
        SetFeedback(true, _isExternalCandidateMode
            ? "已开启外部候选直投模式：执行 Manual 检查或点击【投喂外部候选】将直接提交非物理候选列表。"
            : "已恢复 2D 双 Area2D 空间传感器拉取模式。");
        RenderPanel();
    }

    public InteractionRequestResult? RequestDefaultInteraction(InteractionSource source)
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            SetFeedback(false, "当前无活跃交互舞台。");
            RenderPanel();
            return null;
        }

        InteractionRequestResult result = stage.Host.RequestFocusedInteraction(PlayerInteractorId, source);
        if (result.IsSuccess && result.Request is not null)
        {
            AppendLog($"[Request:{source}] Pending id=#{result.Request.RequestId.Value} target={result.Request.InteractableId} option={result.Request.OptionId}");
            SetFeedback(true, $"已发起 {source} 默认交互请求 #{result.Request.RequestId.Value}：{result.Request.InteractableId}.{result.Request.OptionId}。");
        }
        else
        {
            AppendLog($"[Request:{source}] Failed reason={result.FailureReason} ({result.Message})");
            SetFeedback(false, $"发起 {source} 请求失败：{result.FailureReason}（{result.Message}）。");
        }

        RenderPanel();
        return result;
    }

    public InteractionResult<InteractionSession>? ApproveLatestPendingRequest()
    {
        IReadOnlyList<InteractionRequest> pending = _interactionSystem.GetPendingRequests(PlayerInteractorId);
        if (pending.Count == 0)
        {
            SetFeedback(false, "当前没有待决请求可供批准。");
            RenderPanel();
            return null;
        }

        InteractionRequest targetRequest = pending[^1];
        InteractionResult<InteractionSession> result = _interactionSystem.ApproveRequest(targetRequest.RequestId);
        if (result.IsSuccess && result.Value is not null)
        {
            InteractionSession session = result.Value;
            _cachedStaleSessionId = session.SessionId;
            AppendLog($"[Approve] req=#{targetRequest.RequestId.Value} -> session=#{session.SessionId.Value} mode={session.CompletionMode} status={session.Status}");

            if (session.InteractableId == InteractableId.Parse(InteractionStageController.DoorInteractableId)
                && session.OptionId == InteractionOptionId.Parse("inspect_lock"))
            {
                SetFeedback(true, $"已批准瞬发会话 #{session.SessionId.Value}：业务层提示【北门已上锁，需先切换门锁条件为已解锁】。");
            }
            else
            {
                SetFeedback(true, $"已批准请求 #{targetRequest.RequestId.Value}，会话 #{session.SessionId.Value}（{session.CompletionMode}/{session.Status}），已缓存用于滞留旧回调测试。");
            }
        }
        else
        {
            AppendLog($"[Approve] req=#{targetRequest.RequestId.Value} Failed reason={result.FailureReason} ({result.Message})");
            SetFeedback(false, $"批准请求失败：{result.FailureReason}（{result.Message}）。");
        }

        RenderPanel();
        return result;
    }

    public InteractionResult<InteractionRequest>? DenyLatestPendingRequest()
    {
        IReadOnlyList<InteractionRequest> pending = _interactionSystem.GetPendingRequests(PlayerInteractorId);
        if (pending.Count == 0)
        {
            SetFeedback(false, "当前没有待决请求可供拒绝。");
            RenderPanel();
            return null;
        }

        InteractionRequest targetRequest = pending[^1];
        InteractionResult<InteractionRequest> result = _interactionSystem.DenyRequest(targetRequest.RequestId, "demo_user_denied");
        if (result.IsSuccess)
        {
            AppendLog($"[Deny] req=#{targetRequest.RequestId.Value} -> Denied");
            SetFeedback(true, $"已拒绝请求 #{targetRequest.RequestId.Value}。");
        }
        else
        {
            AppendLog($"[Deny] req=#{targetRequest.RequestId.Value} Failed reason={result.FailureReason}");
            SetFeedback(false, $"拒绝请求失败：{result.FailureReason}。");
        }

        RenderPanel();
        return result;
    }

    public InteractionResult<InteractionSession>? CompleteActiveSession()
    {
        if (!_interactionSystem.TryGetActiveSession(PlayerInteractorId, out InteractionSession? session))
        {
            SetFeedback(false, "当前没有活跃会话可供完成。");
            RenderPanel();
            return null;
        }

        InteractionResult<InteractionSession> result = _interactionSystem.CompleteSession(session.SessionId);
        if (result.IsSuccess)
        {
            AppendLog($"[CompleteSession] session=#{session.SessionId.Value} -> Completed");
            SetFeedback(true, $"已完成会话 #{session.SessionId.Value}（{session.InteractableId}.{session.OptionId}）。");
        }
        else
        {
            AppendLog($"[CompleteSession] session=#{session.SessionId.Value} Failed reason={result.FailureReason}");
            SetFeedback(false, $"完成会话失败：{result.FailureReason}。");
        }

        RenderPanel();
        return result;
    }

    public InteractionResult<InteractionSession>? CancelActiveSession()
    {
        if (!_interactionSystem.TryGetActiveSession(PlayerInteractorId, out InteractionSession? session))
        {
            SetFeedback(false, "当前没有活跃会话可供取消。");
            RenderPanel();
            return null;
        }

        InteractionResult<InteractionSession> result = _interactionSystem.CancelSession(session.SessionId, "demo_user_cancelled");
        if (result.IsSuccess)
        {
            AppendLog($"[CancelSession] session=#{session.SessionId.Value} -> Cancelled");
            SetFeedback(true, $"已取消会话 #{session.SessionId.Value}（旧句柄 #{session.SessionId.Value} 仍保留，可点击测试滞留旧回调）。");
        }
        else
        {
            AppendLog($"[CancelSession] session=#{session.SessionId.Value} Failed reason={result.FailureReason}");
            SetFeedback(false, $"取消会话失败：{result.FailureReason}。");
        }

        RenderPanel();
        return result;
    }

    public InteractionResult<InteractionSession>? TestStaleSessionCallback(bool useCancel = false)
    {
        if (!_cachedStaleSessionId.HasValue || !_cachedStaleSessionId.Value.IsValid)
        {
            SetFeedback(false, "尚未缓存任何旧 SessionId（请先批准至少一次交互请求）。");
            RenderPanel();
            return null;
        }

        InteractionSessionId staleId = _cachedStaleSessionId.Value;
        InteractionResult<InteractionSession> result = useCancel
            ? _interactionSystem.CancelSession(staleId, "stale_callback_cancel")
            : _interactionSystem.CompleteSession(staleId);

        string opName = useCancel ? "CancelSession" : "CompleteSession";
        if (result.IsSuccess)
        {
            AppendLog($"[StaleCallback:{opName}] session=#{staleId.Value} SUCCEEDED (session was still active)");
            SetFeedback(true, $"句柄 #{staleId.Value} 当前仍为活跃会话，{opName} 正常执行；请在取消/完成/卸载重建后再测过期拦截。");
        }
        else
        {
            AppendLog($"[StaleCallback:{opName}] session=#{staleId.Value} safely rejected: {result.FailureReason}");
            SetFeedback(true, $"滞留旧回调 #{staleId.Value} 已被安全拦截（{result.FailureReason}），未影响当前新会话！");
        }

        RenderPanel();
        return result;
    }

    public void SetDoorUnlocked(bool unlocked)
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        stage.SetDoorUnlocked(unlocked);
        AppendLog($"[Condition] LockedDoor -> {(unlocked ? "已解锁 (enter + inspect_lock)" : "上锁 (仅 inspect_lock)")}");
        SetFeedback(true, $"门锁条件已切换为【{(unlocked ? "已解锁" : "上锁")}】，请重新执行 Manual 检查观察可用行为变化。");
        RenderPanel();
    }

    public void ToggleDoorUnlocked()
    {
        InteractionStageController? stage = Stage;
        if (stage is not null)
        {
            SetDoorUnlocked(!stage.IsDoorUnlocked);
        }
    }

    public void SetFloorPlateArmed(bool armed)
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        stage.SetFloorPlateArmed(armed);
        AppendLog($"[Condition] FloorPlate -> {(armed ? "已激活 (step_activate)" : "未激活 (返回空行为被滤除)")}");
        SetFeedback(true, $"踏板动态条件已切换为【{(armed ? "已激活" : "未激活")}】，无需移动即可直接执行 Contact 检查验证原地转真。");
        RenderPanel();
    }

    public void ToggleFloorPlateArmed()
    {
        InteractionStageController? stage = Stage;
        if (stage is not null)
        {
            SetFloorPlateArmed(!stage.IsFloorPlateArmed);
        }
    }

    public void ResetChest()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        stage.SetChestOpened(false);
        AppendLog("[Condition] TreasureChest -> 已重置为未开状态");
        SetFeedback(true, "宝箱已重置为【未开】，再次执行 Manual 检查可重新出现 open 行为。");
        RenderPanel();
    }

    public void ToggleTreasureChestNode()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        if (stage.IsTreasureChestPresent)
        {
            if (stage.RemoveTreasureChest())
            {
                AppendLog("[NodeLifecycle] QueueFree(TreasureChest) -> 离树自动注销并使相关请求/会话失效");
                SetFeedback(true, "已对宝箱执行 QueueFree：下一帧自动注销、关联请求/会话立即 Invalidated。");
                CallDeferred(MethodName.DeferredRenderPanel);
            }
        }
        else if (stage.RestoreTreasureChest())
        {
            AppendLog("[NodeLifecycle] Restore(TreasureChest) -> 入树自动重注册");
            SetFeedback(true, "已重新实例化宝箱节点并挂载至 InteractionHost（自动重注册）。");
        }

        RenderPanel();
    }

    public SceneInteractionValidationReport? RunValidateScene()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return null;
        }

        SceneInteractionValidationReport report = stage.Host.ValidateScene();
        AppendLog($"[Validate] inspected={report.InspectedNodeCount} valid={report.ValidNodeCount} invalid={report.InvalidNodeCount} diagnostics={report.Diagnostics.Count}");
        SetFeedback(report.IsValid, report.IsValid
            ? $"场景校验通过：{report.ValidNodeCount}/{report.InspectedNodeCount} 节点合法，告警清零。"
            : $"检测到 {report.Diagnostics.Count} 条坏配置诊断（请查看诊断区节点路径与诊断码）。");
        RenderPanel();
        return report;
    }

    public InteractionResult? RepairBrokenConfiguration()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return null;
        }

        InteractionResult result = stage.RepairBrokenSignpost();
        SceneInteractionValidationReport report = stage.Host.LastValidationReport;
        AppendLog($"[Repair] BrokenSignpost.DefaultOptionId='read' + RevalidateAndRegister -> ok={result.IsSuccess} diagnostics={report.Diagnostics.Count} registered={stage.Host.RegisteredNodeCount}");
        SetFeedback(result.IsSuccess && report.IsValid, result.IsSuccess && report.IsValid
            ? $"一键修正成功：BrokenSignpost 已重注册，当前诊断告警清零（已注册 {stage.Host.RegisteredNodeCount} 个对象）。"
            : $"修正返回：{result.FailureReason}（剩余诊断 {report.Diagnostics.Count} 条）。");
        RenderPanel();
        return result;
    }

    public InteractionResult? RestoreBrokenConfiguration()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return null;
        }

        InteractionResult result = stage.BreakSignpostForDemo();
        SceneInteractionValidationReport report = stage.Host.LastValidationReport;
        AppendLog($"[DemoBreak] BrokenSignpost.DefaultOptionId='missing_option' -> diagnostics={report.Diagnostics.Count}");
        SetFeedback(true, $"已恢复坏配置（DefaultOptionId='missing_option'），诊断区已重新捕获 {report.Diagnostics.Count} 条错误。");
        RenderPanel();
        return result;
    }

    public async Task RebuildStageAsync(bool? spawnOnFloorPlateOverride = null)
    {
        if (_isRebuilding)
        {
            return;
        }

        _isRebuilding = true;
        bool spawnOnPlate = spawnOnFloorPlateOverride ?? _rebuildSpawnOnFloorPlate;
        try
        {
            if (IsLive(_stage))
            {
                InteractionStageController oldStage = _stage!;
                _stage = null;
                if (oldStage.GetParent() == _stageViewport)
                {
                    _stageViewport!.RemoveChild(oldStage);
                }

                oldStage.QueueFree();
            }

            SceneTree tree = GetTree();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

            MountStageInstance(spawnOnPlate);

            await tree.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);

            AppendLog($"[Rebuild] 第 #{_stageGeneration} 代舞台已重建（注入同一外层 InteractionSystem，出生在踏板={spawnOnPlate}，重建期间未自动触发焦点/请求）");
            SetFeedback(true, spawnOnPlate
                ? $"舞台已重建（第 #{_stageGeneration} 代）：主角出生即重叠已激活踏板且未误触！旧回调仍失效，可显式执行 Contact 检查验证命中。"
                : $"舞台已重建（第 #{_stageGeneration} 代）：外层 InteractionSystem 单调句柄继续递增，重建不误触。");
        }
        finally
        {
            _isRebuilding = false;
            RenderPanel();
        }
    }

    private void MountStageInstance(bool spawnOnFloorPlate)
    {
        if (_stageViewport is null || _stagePackedScene is null)
        {
            SetFeedback(false, $"无法加载舞台场景：{StageScenePath}");
            return;
        }

        InteractionStageController? stage = _stagePackedScene.InstantiateOrNull<InteractionStageController>();
        if (stage is null)
        {
            SetFeedback(false, $"实例化 {StageScenePath} 失败。");
            return;
        }

        stage.InjectInteractionSystem(_interactionSystem);
        if (spawnOnFloorPlate)
        {
            stage.ConfigureInitialState(InteractionStageController.FloorPlatePosition, Vector2.Down, armFloorPlate: true);
        }

        _stageGeneration++;
        _stageViewport.AddChild(stage);
        _stage = stage;
    }

    private void SubscribeSystemEvents()
    {
        _subscriptions.Add(_interactionSystem.SubscribeSelectionChanged(OnSelectionChanged));
        _subscriptions.Add(_interactionSystem.SubscribeRequestChanged(OnRequestChanged));
        _subscriptions.Add(_interactionSystem.SubscribeSessionChanged(OnSessionChanged));
    }

    private void OnSelectionChanged(InteractionSelectionChangedEvent evt)
    {
        string prev = evt.Previous.HasFocus ? evt.Previous.FocusedInteractableId.ToString() : "none";
        string next = evt.Current.HasFocus ? evt.Current.FocusedInteractableId.ToString() : "none";
        AppendLog($"[Event:Selection] {evt.Source} {prev} -> {next} (options={evt.Current.AvailableOptions.Count})");
        SyncStageFocusVisuals();
        RenderPanel();
    }

    private void OnRequestChanged(InteractionRequestChangedEvent evt)
    {
        AppendLog($"[Event:Request] #{evt.Request.RequestId.Value} {evt.PreviousStatus} -> {evt.CurrentStatus} ({evt.Request.InteractableId}.{evt.Request.OptionId})");
        RenderPanel();
    }

    private void OnSessionChanged(InteractionSessionChangedEvent evt)
    {
        AppendLog($"[Event:Session] #{evt.Session.SessionId.Value} {evt.PreviousStatus} -> {evt.CurrentStatus} ({evt.Session.InteractableId}.{evt.Session.OptionId}, {evt.Session.CompletionMode})");

        if (evt.CurrentStatus == InteractionSessionStatus.Active)
        {
            _cachedStaleSessionId = evt.Session.SessionId;
        }
        else if (evt.CurrentStatus == InteractionSessionStatus.Completed
            && evt.Session.InteractableId == InteractableId.Parse(InteractionStageController.ChestInteractableId)
            && evt.Session.OptionId == InteractionOptionId.Parse("open"))
        {
            Stage?.SetChestOpened(true);
        }

        RenderPanel();
    }

    private void SyncStageFocusVisuals()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        InteractionSelectionSnapshot manual = _interactionSystem.GetSelection(PlayerInteractorId, InteractionSource.Manual);
        InteractionSelectionSnapshot contact = _interactionSystem.GetSelection(PlayerInteractorId, InteractionSource.Contact);
        stage.UpdateFocusVisuals(
            manual.HasFocus ? manual.FocusedInteractableId : null,
            contact.HasFocus ? contact.FocusedInteractableId : null);
    }

    private void DeferredRenderPanel()
    {
        SyncStageFocusVisuals();
        RenderPanel();
    }

    private void SetFeedback(bool isSuccess, string message)
    {
        _lastFeedbackSuccess = isSuccess;
        _lastFeedback = message;
    }

    private void AppendLog(string entry)
    {
        _logSequence++;
        _eventLog.Add($"{_logSequence:D3}. {entry}");
        if (_eventLog.Count > MaxLogEntries)
        {
            _eventLog.RemoveRange(0, _eventLog.Count - MaxLogEntries);
        }
    }

    private static bool IsLive(InteractionStageController? stage) =>
        stage is not null && GodotObject.IsInstanceValid(stage) && !stage.IsQueuedForDeletion();
}
