using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;
using Pal.Rpg.Demo.Verification;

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

    private bool _isPanelInitialized;
    private int _stageGeneration;
    private int _logSequence;
    private int _renderBatchDepth;
    private bool _renderPending;
    private int _physicsRefreshVersion;
    private bool _isExternalCandidateMode;
    private bool _isRebuilding;
    private bool _rebuildSpawnOnFloorPlate = true;
    private InteractionSessionId? _cachedStaleSessionId;
    private bool _staleSessionLockedFromUnload;
    private string _lastFeedback = "舞台已就绪：请先观察坏配置诊断或移动主角后显式执行检查。";
    private bool _lastFeedbackSuccess = true;

    public InteractionSystem InteractionSystem => _interactionSystem;

    public InteractionStageController? Stage => IsLive(_stage) ? _stage : null;

    public int StageGeneration => _stageGeneration;

    public bool IsExternalCandidateMode => _isExternalCandidateMode;

    public InteractionSessionId? CachedStaleSessionId => _cachedStaleSessionId;

    public IReadOnlyList<string> EventLog => _eventLog;

    public override void _EnterTree()
    {
        base._EnterTree();
        if (_isPanelInitialized)
        {
            SubscribeSystemEvents();
        }
    }

    public override void _Ready()
    {
        if (DemoShellController.IsInsideBootstrapVerificationHost(this))
        {
            return;
        }

        _stageViewport = GetNode<SubViewport>("%StageViewport");
        VBoxContainer controlContent = GetNode<VBoxContainer>("%ControlContent");

        BuildControlPanel(controlContent);
        _isPanelInitialized = true;
        SubscribeSystemEvents();

        _stagePackedScene = GD.Load<PackedScene>(StageScenePath);
        RunBatched(() => MountStageInstance(spawnOnFloorPlate: false));
    }

    public override void _ExitTree()
    {
        UnsubscribeSystemEvents();
        base._ExitTree();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UnsubscribeSystemEvents();
        }

        base.Dispose(disposing);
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

        RunBatched(() =>
        {
            stage.MovePlayerBy(delta);
            SetFeedback(true, $"主角移动至 ({stage.PlayerPosition.X:F0}, {stage.PlayerPosition.Y:F0})，朝向 ({stage.PlayerFacing.X:F1}, {stage.PlayerFacing.Y:F1})；物理重叠仅更新原始集合，未自动触发选择。");
            RequestRenderPanel();
        });
        SchedulePostMoveSummaryRefresh();
    }

    public void TeleportPlayer(Vector2 position, Vector2 facing, string presetName)
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        RunBatched(() =>
        {
            stage.SetPlayerPose(position, facing);
            AppendLog($"[Move] 快速定位 -> {presetName} pos=({position.X:F0},{position.Y:F0}) facing=({facing.X:F1},{facing.Y:F1})");
            SetFeedback(true, $"已定位至【{presetName}】，请点击【执行 Manual 检查】或【执行 Contact 检查】拉取候选。");
            RequestRenderPanel();
        });
        SchedulePostMoveSummaryRefresh();
    }

    public SceneInteractionSyncResult? ExecuteManualCheck() =>
        RunBatched(() =>
        {
            InteractionStageController? stage = Stage;
            if (stage is null)
            {
                SetFeedback(false, "当前无活跃交互舞台。");
                RequestRenderPanel();
                return null;
            }

            if (_isExternalCandidateMode)
            {
                return FeedExternalCandidates();
            }

            if (stage.SensorAdapter is null)
            {
                SetFeedback(false, "2D 双区传感器适配器未就绪。");
                RequestRenderPanel();
                return null;
            }

            SceneInteractionSyncResult sync = stage.Host.SyncSelection(PlayerInteractorId, InteractionSource.Manual, stage.SensorAdapter);
            string focusText = FormatFocusSummary(sync.SelectionResult.Value);
            AppendLog($"[Pull:Manual] submitted={sync.SubmittedCandidates.Count} -> {focusText}");
            SetFeedback(sync.SelectionResult.IsSuccess, $"Manual 检查完成：提交 {sync.SubmittedCandidates.Count} 个候选，当前焦点：{focusText}。");
            RequestRenderPanel();
            return sync;
        });

    public SceneInteractionSyncResult? ExecuteContactCheck() =>
        RunBatched(() =>
        {
            InteractionStageController? stage = Stage;
            if (stage is null || stage.SensorAdapter is null)
            {
                SetFeedback(false, "当前无活跃交互舞台或传感器适配器未就绪。");
                RequestRenderPanel();
                return null;
            }

            SceneInteractionSyncResult sync = stage.Host.SyncSelection(PlayerInteractorId, InteractionSource.Contact, stage.SensorAdapter);
            string focusText = FormatFocusSummary(sync.SelectionResult.Value);
            AppendLog($"[Pull:Contact] submitted={sync.SubmittedCandidates.Count} -> {focusText}");
            SetFeedback(sync.SelectionResult.IsSuccess, $"Contact 检查完成：提交 {sync.SubmittedCandidates.Count} 个候选，当前焦点：{focusText}。");
            RequestRenderPanel();
            return sync;
        });

    public SceneInteractionSyncResult? FeedExternalCandidates() =>
        RunBatched(() =>
        {
            InteractionStageController? stage = Stage;
            if (stage is null)
            {
                SetFeedback(false, "当前无活跃交互舞台。");
                RequestRenderPanel();
                return null;
            }

            InteractionCandidate[] candidates =
            [
                new InteractionCandidate(InteractionStageController.ChestId, Priority: 50),
                new InteractionCandidate(InteractionStageController.NpcId, Priority: 10),
            ];

            SceneInteractionSyncResult sync = stage.Host.SubmitExternalCandidates(PlayerInteractorId, InteractionSource.Manual, candidates);
            string focusText = FormatFocusSummary(sync.SelectionResult.Value);
            AppendLog($"[ExternalFeed:Manual] submitted=[chest(50), npc(10)] -> {focusText}");
            SetFeedback(sync.SelectionResult.IsSuccess, $"外部候选直投完成（无需物理移动）：当前 Manual 焦点为 {focusText}。");
            RequestRenderPanel();
            return sync;
        });

    public void ToggleExternalCandidateMode() =>
        RunBatched(() =>
        {
            _isExternalCandidateMode = !_isExternalCandidateMode;
            AppendLog($"[Mode] 外部候选直投模式 -> {(_isExternalCandidateMode ? "开启" : "关闭")}");
            SetFeedback(true, _isExternalCandidateMode
                ? "已开启外部候选直投模式：执行 Manual 检查或点击【投喂外部候选】将直接提交非物理候选列表。"
                : "已恢复 2D 双 Area2D 空间传感器拉取模式。");
            RequestRenderPanel();
        });

    public InteractionRequestResult? RequestDefaultInteraction(InteractionSource source) =>
        RunBatched<InteractionRequestResult?>(() =>
        {
            InteractionStageController? stage = Stage;
            if (stage is null)
            {
                SetFeedback(false, "当前无活跃交互舞台。");
                RequestRenderPanel();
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

            RequestRenderPanel();
            return result;
        });

    public InteractionResult<InteractionSession>? ApproveLatestPendingRequest() =>
        RunBatched<InteractionResult<InteractionSession>?>(() =>
        {
            IReadOnlyList<InteractionRequest> pending = _interactionSystem.GetPendingRequests(PlayerInteractorId);
            if (pending.Count == 0)
            {
                SetFeedback(false, "当前没有待决请求可供批准。");
                RequestRenderPanel();
                return null;
            }

            InteractionRequest targetRequest = pending[^1];
            InteractionResult<InteractionSession> result = _interactionSystem.ApproveRequest(targetRequest.RequestId);
            if (result.IsSuccess && result.Value is not null)
            {
                InteractionSession session = result.Value;
                if (!_staleSessionLockedFromUnload)
                {
                    _cachedStaleSessionId = session.SessionId;
                }

                AppendLog($"[Approve] req=#{targetRequest.RequestId.Value} -> session=#{session.SessionId.Value} mode={session.CompletionMode} status={session.Status}");

                if (session.InteractableId == InteractionStageController.DoorId
                    && session.OptionId == InteractionStageController.DoorInspectLockOptionId)
                {
                    SetFeedback(true, $"已批准瞬发会话 #{session.SessionId.Value}：业务层提示【北门已上锁，需先切换门锁条件为已解锁】。");
                }
                else if (_staleSessionLockedFromUnload && _cachedStaleSessionId.HasValue)
                {
                    SetFeedback(true, $"已批准请求 #{targetRequest.RequestId.Value}，新会话 #{session.SessionId.Value}（{session.CompletionMode}/{session.Status}）；卸载前旧句柄 #{_cachedStaleSessionId.Value.Value} 保持锁存可用于验证不误关新会话。");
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

            RequestRenderPanel();
            return result;
        });

    public InteractionResult<InteractionRequest>? DenyLatestPendingRequest() =>
        RunBatched<InteractionResult<InteractionRequest>?>(() =>
        {
            IReadOnlyList<InteractionRequest> pending = _interactionSystem.GetPendingRequests(PlayerInteractorId);
            if (pending.Count == 0)
            {
                SetFeedback(false, "当前没有待决请求可供拒绝。");
                RequestRenderPanel();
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

            RequestRenderPanel();
            return result;
        });

    public InteractionResult<InteractionSession>? CompleteActiveSession() => TerminateActiveSession(cancel: false);

    public InteractionResult<InteractionSession>? CancelActiveSession() => TerminateActiveSession(cancel: true);

    private InteractionResult<InteractionSession>? TerminateActiveSession(bool cancel) =>
        RunBatched<InteractionResult<InteractionSession>?>(() =>
        {
            string actionLabel = cancel ? "取消" : "完成";
            if (!_interactionSystem.TryGetActiveSession(PlayerInteractorId, out InteractionSession? session))
            {
                SetFeedback(false, $"当前没有活跃会话可供{actionLabel}。");
                RequestRenderPanel();
                return null;
            }

            InteractionResult<InteractionSession> result = cancel
                ? _interactionSystem.CancelSession(session.SessionId, "demo_user_cancelled")
                : _interactionSystem.CompleteSession(session.SessionId);

            string logTag = cancel ? "CancelSession" : "CompleteSession";
            string targetState = cancel ? "Cancelled" : "Completed";
            if (result.IsSuccess)
            {
                AppendLog($"[{logTag}] session=#{session.SessionId.Value} -> {targetState}");
                SetFeedback(true, cancel
                    ? $"已取消会话 #{session.SessionId.Value}（旧句柄 #{_cachedStaleSessionId?.Value ?? session.SessionId.Value} 仍保留，可点击测试滞留旧回调）。"
                    : $"已完成会话 #{session.SessionId.Value}（{session.InteractableId}.{session.OptionId}）。");
            }
            else
            {
                AppendLog($"[{logTag}] session=#{session.SessionId.Value} Failed reason={result.FailureReason}");
                SetFeedback(false, $"{actionLabel}会话失败：{result.FailureReason}。");
            }

            RequestRenderPanel();
            return result;
        });

    public InteractionResult<InteractionSession>? TestStaleSessionCallback(bool useCancel = false) =>
        RunBatched<InteractionResult<InteractionSession>?>(() =>
        {
            if (!_cachedStaleSessionId.HasValue || !_cachedStaleSessionId.Value.IsValid)
            {
                SetFeedback(false, "尚未缓存任何旧 SessionId（请先批准至少一次交互请求）。");
                RequestRenderPanel();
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

            RequestRenderPanel();
            return result;
        });

    public void SetDoorUnlocked(bool unlocked)
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        RunBatched(() =>
        {
            stage.SetDoorUnlocked(unlocked);
            AppendLog($"[Condition] LockedDoor -> {(unlocked ? "已解锁 (enter + inspect_lock)" : "上锁 (仅 inspect_lock)")}");
            SetFeedback(true, $"门锁条件已切换为【{(unlocked ? "已解锁" : "上锁")}】，请重新执行 Manual 检查观察可用行为变化。");
            RequestRenderPanel();
        });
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

        RunBatched(() =>
        {
            stage.SetFloorPlateArmed(armed);
            AppendLog($"[Condition] FloorPlate -> {(armed ? "已激活 (step_activate)" : "未激活 (返回空行为被滤除)")}");
            SetFeedback(true, $"踏板动态条件已切换为【{(armed ? "已激活" : "未激活")}】，无需移动即可直接执行 Contact 检查验证原地转真。");
            RequestRenderPanel();
        });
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

        RunBatched(() =>
        {
            stage.SetChestOpened(false);
            AppendLog("[Condition] TreasureChest -> 已重置为未开状态");
            SetFeedback(true, "宝箱已重置为【未开】，再次执行 Manual 检查可重新出现 open 行为。");
            RequestRenderPanel();
        });
    }

    public void ToggleTreasureChestNode()
    {
        InteractionStageController? stage = Stage;
        if (stage is null)
        {
            return;
        }

        RunBatched(() =>
        {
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

            RequestRenderPanel();
        });
    }

    public SceneInteractionValidationReport? RunValidateScene() =>
        RunBatched(() =>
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
            RequestRenderPanel();
            return report;
        });

    public InteractionResult? RepairBrokenConfiguration() =>
        RunBatched<InteractionResult?>(() =>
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
            RequestRenderPanel();
            return result;
        });

    public InteractionResult? RestoreBrokenConfiguration() =>
        RunBatched<InteractionResult?>(() =>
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
            RequestRenderPanel();
            return result;
        });

    public async Task RebuildStageAsync(bool? spawnOnFloorPlateOverride = null)
    {
        if (_isRebuilding || !CanOperateStageViewport())
        {
            return;
        }

        _isRebuilding = true;
        bool spawnOnPlate = spawnOnFloorPlateOverride ?? _rebuildSpawnOnFloorPlate;
        try
        {
            RunBatched(() =>
            {
                if (IsLive(_stage))
                {
                    InteractionStageController oldStage = _stage!;
                    _stage = null;
                    LatchStaleSessionForUnload();
                    // Explicitly run atomic UnloadCleanup() before RemoveChild so InteractionSystem.Clear()
                    // executes before individual child _ExitTree() callbacks can emit transient focus fallback.
                    oldStage.Host.UnloadCleanup();
                    DemoNodeCleanup.DetachAndQueueFree(oldStage, _stageViewport);
                }
            });

            if (!CanOperateStageViewport())
            {
                return;
            }

            SceneTree tree = GetTree();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (!CanOperateStageViewport())
            {
                return;
            }

            RunBatched(() => MountStageInstance(spawnOnPlate));

            await tree.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
            if (!CanOperateStageViewport())
            {
                return;
            }

            await tree.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
            if (!CanOperateStageViewport())
            {
                return;
            }

            RunBatched(() =>
            {
                AppendLog($"[Rebuild] 第 #{_stageGeneration} 代舞台已重建（注入同一外层 InteractionSystem，出生在踏板={spawnOnPlate}，重建期间未自动触发焦点/请求）");
                SetFeedback(true, spawnOnPlate
                    ? $"舞台已重建（第 #{_stageGeneration} 代）：主角出生即重叠已激活踏板且未误触！旧回调仍失效，可显式执行 Contact 检查验证命中。"
                    : $"舞台已重建（第 #{_stageGeneration} 代）：外层 InteractionSystem 单调句柄继续递增，重建不误触。");
                RequestRenderPanel();
            });
        }
        finally
        {
            _isRebuilding = false;
            if (IsInsideTree() && GodotObject.IsInstanceValid(this))
            {
                RequestRenderPanel();
            }
        }
    }

    private void OnRebuildStageButtonPressed()
    {
        _ = RebuildStageFromUiAsync();
    }

    private async Task RebuildStageFromUiAsync()
    {
        try
        {
            await RebuildStageAsync();
        }
        catch (Exception ex)
        {
            DemoProtocolOutput.WriteError($"[InteractionDemoTab] RebuildStageAsync failed: {ex}");
            if (IsInsideTree() && GodotObject.IsInstanceValid(this))
            {
                RunBatched(() =>
                {
                    AppendLog($"[Rebuild:Error] {ex.GetType().Name}: {ex.Message}");
                    SetFeedback(false, $"舞台重建异常：{ex.Message}");
                    RequestRenderPanel();
                });
            }
        }
    }

    private void LatchStaleSessionForUnload()
    {
        if (_interactionSystem.TryGetActiveSession(PlayerInteractorId, out InteractionSession? activeSession))
        {
            _cachedStaleSessionId = activeSession.SessionId;
            _staleSessionLockedFromUnload = true;
        }
        else if (_cachedStaleSessionId.HasValue && _cachedStaleSessionId.Value.IsValid)
        {
            _staleSessionLockedFromUnload = true;
        }
    }

    private void MountStageInstance(bool spawnOnFloorPlate)
    {
        if (_stageViewport is null || !GodotObject.IsInstanceValid(_stageViewport) || _stagePackedScene is null)
        {
            SetFeedback(false, $"无法加载舞台场景：{StageScenePath}");
            RequestRenderPanel();
            return;
        }

        InteractionStageController? stage = _stagePackedScene.InstantiateOrNull<InteractionStageController>();
        if (stage is null)
        {
            SetFeedback(false, $"实例化 {StageScenePath} 失败。");
            RequestRenderPanel();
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
        RequestRenderPanel();
    }

    private void SubscribeSystemEvents()
    {
        if (_subscriptions.Count > 0)
        {
            return;
        }

        _subscriptions.Add(_interactionSystem.SubscribeSelectionChanged(OnSelectionChanged));
        _subscriptions.Add(_interactionSystem.SubscribeRequestChanged(OnRequestChanged));
        _subscriptions.Add(_interactionSystem.SubscribeSessionChanged(OnSessionChanged));
    }

    private void UnsubscribeSystemEvents()
    {
        for (int i = 0; i < _subscriptions.Count; i++)
        {
            _subscriptions[i].Dispose();
        }

        _subscriptions.Clear();
    }

    private void OnSelectionChanged(InteractionSelectionChangedEvent evt)
    {
        string prev = evt.Previous.HasFocus ? evt.Previous.FocusedInteractableId?.Value ?? "none" : "none";
        string next = evt.Current.HasFocus ? evt.Current.FocusedInteractableId?.Value ?? "none" : "none";
        AppendLog($"[Event:Selection] {evt.Source} {prev} -> {next} (options={evt.Current.AvailableOptions.Count})");
        RequestRenderPanel();
    }

    private void OnRequestChanged(InteractionRequestChangedEvent evt)
    {
        AppendLog($"[Event:Request] #{evt.Request.RequestId.Value} {evt.PreviousStatus} -> {evt.CurrentStatus} ({evt.Request.InteractableId}.{evt.Request.OptionId})");
        RequestRenderPanel();
    }

    private void OnSessionChanged(InteractionSessionChangedEvent evt)
    {
        AppendLog($"[Event:Session] #{evt.Session.SessionId.Value} {evt.PreviousStatus} -> {evt.CurrentStatus} ({evt.Session.InteractableId}.{evt.Session.OptionId}, {evt.Session.CompletionMode})");

        if (evt.CurrentStatus == InteractionSessionStatus.Invalidated)
        {
            _cachedStaleSessionId = evt.Session.SessionId;
            _staleSessionLockedFromUnload = true;
        }
        else if (evt.CurrentStatus == InteractionSessionStatus.Active && !_staleSessionLockedFromUnload)
        {
            _cachedStaleSessionId = evt.Session.SessionId;
        }
        else if (evt.CurrentStatus == InteractionSessionStatus.Completed
            && evt.Session.InteractableId == InteractionStageController.ChestId
            && evt.Session.OptionId == InteractionStageController.ChestOpenOptionId)
        {
            Stage?.SetChestOpened(true);
        }

        RequestRenderPanel();
    }

    private void SchedulePostMoveSummaryRefresh()
    {
        if (!IsInsideTree())
        {
            return;
        }

        int version = ++_physicsRefreshVersion;
        _ = RefreshSummaryAfterPhysicsFrameAsync(version);
    }

    private async Task RefreshSummaryAfterPhysicsFrameAsync(int version)
    {
        try
        {
            SceneTree? tree = GetTree();
            if (tree is null)
            {
                return;
            }

            await tree.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
            if (version != _physicsRefreshVersion || !IsInsideTree() || !GodotObject.IsInstanceValid(this))
            {
                return;
            }

            await tree.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
            if (version != _physicsRefreshVersion || !IsInsideTree() || !GodotObject.IsInstanceValid(this))
            {
                return;
            }

            // Refresh only the read-only stage summary line (raw overlap counts); never call SyncSelection.
            RenderStageSummaryOnly();
        }
        catch (ObjectDisposedException)
        {
            // Node or SceneTree was torn down while awaiting physics frames.
        }
        catch (Exception ex)
        {
            DemoProtocolOutput.WriteError($"[InteractionDemoTab] Post-move summary refresh failed: {ex.Message}");
        }
    }

    private void RunBatched(Action action)
    {
        _renderBatchDepth++;
        try
        {
            action();
        }
        finally
        {
            _renderBatchDepth--;
            if (_renderBatchDepth == 0 && _renderPending)
            {
                _renderPending = false;
                RenderPanel();
            }
        }
    }

    private T RunBatched<T>(Func<T> action)
    {
        _renderBatchDepth++;
        try
        {
            return action();
        }
        finally
        {
            _renderBatchDepth--;
            if (_renderBatchDepth == 0 && _renderPending)
            {
                _renderPending = false;
                RenderPanel();
            }
        }
    }

    private void RequestRenderPanel()
    {
        if (_renderBatchDepth > 0)
        {
            _renderPending = true;
            return;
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
        if (IsInsideTree() && GodotObject.IsInstanceValid(this))
        {
            RequestRenderPanel();
        }
    }

    private bool CanOperateStageViewport() =>
        IsInsideTree()
        && GodotObject.IsInstanceValid(this)
        && _stageViewport is not null
        && GodotObject.IsInstanceValid(_stageViewport);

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

    private static string FormatFocusSummary(InteractionSelectionSnapshot? snapshot) =>
        snapshot?.HasFocus == true
            ? $"{snapshot.FocusedInteractableId} (default={snapshot.DefaultOption?.OptionId})"
            : "无焦点";

    private static bool IsLive(InteractionStageController? stage) =>
        stage is not null && GodotObject.IsInstanceValid(stage) && !stage.IsQueuedForDeletion();
}
