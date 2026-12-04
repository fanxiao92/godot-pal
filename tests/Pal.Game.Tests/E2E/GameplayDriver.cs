using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Exploration;
using Pal.Core.Menu;

namespace Pal.Game.Tests.E2E;

/// <summary>
/// Decoupled GameplayDriver (Observation -> Policy -> Action, ADR-0013 / M12-3 #377):
/// Executes PlaytestActions from any IPlaytestPolicy (ScriptedYamlPolicy, ReplayTracePolicy,
/// or ExternalPolicyBridge), records an offline ReplayTraceDocument, and enforces L1/L2/L3 gates.
/// </summary>
public sealed class GameplayDriver
{
    private readonly Main main;
    private readonly ISceneRunner runner;
    private readonly Func<int> getUpdates;
    private readonly Func<int> getEndingSignals;
    private readonly Action assertHealthy;
    private readonly Func<Task> awaitFrame;
    private readonly Func<Key, Task> tapKey;
    private readonly Action<Key, bool> sendKey;
    private readonly string artifactsDir;
    private readonly string goldenDir;
    private readonly bool updateGolden;
    private readonly string commitSha;
    private readonly double defaultTolerancePercent;
    private readonly bool defaultRequireGolden;
    private readonly string? defaultSaveNamespace;
    private readonly string? defaultCheckpointDir;
    private readonly ScenarioRunResult? scenarioResult;
    private readonly Func<ulong, Task<Image>>? capturePostDrawAsync;
    private readonly Queue<string> recentActions = new();

    public GameplayDriver(
        Main main,
        ISceneRunner runner,
        Func<int> getUpdates,
        Func<int> getEndingSignals,
        Action assertHealthy,
        Func<Task> awaitFrame,
        Func<Key, Task> tapKey,
        Action<Key, bool> sendKey,
        string artifactsDir,
        string goldenDir,
        bool updateGolden,
        string commitSha,
        double defaultTolerancePercent = 1.0,
        bool defaultRequireGolden = false,
        string? defaultSaveNamespace = null,
        string? defaultCheckpointDir = null,
        ScenarioRunResult? scenarioResult = null,
        Func<ulong, Task<Image>>? capturePostDrawAsync = null)
    {
        this.main = main ?? throw new ArgumentNullException(nameof(main));
        this.runner = runner ?? throw new ArgumentNullException(nameof(runner));
        this.getUpdates = getUpdates;
        this.getEndingSignals = getEndingSignals;
        this.assertHealthy = assertHealthy;
        this.awaitFrame = awaitFrame;
        this.tapKey = tapKey;
        this.sendKey = sendKey;
        this.artifactsDir = artifactsDir;
        this.goldenDir = goldenDir;
        this.updateGolden = updateGolden;
        this.commitSha = commitSha;
        this.defaultTolerancePercent = defaultTolerancePercent;
        this.defaultRequireGolden = defaultRequireGolden;
        this.defaultSaveNamespace = defaultSaveNamespace;
        this.defaultCheckpointDir = defaultCheckpointDir;
        this.scenarioResult = scenarioResult;
        this.capturePostDrawAsync = capturePostDrawAsync;
    }

    public async Task<ReplayTraceDocument> RunPolicyAsync(
        IPlaytestPolicy policy,
        string scenarioName,
        string segmentName,
        string subGoal,
        ulong deadline,
        int maxSteps = 200,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var trace = new ReplayTraceDocument
        {
            SchemaVersion = 1,
            PolicyName = policy.Name,
            Scenario = scenarioName,
            SegmentName = segmentName,
            RecordedAtUtc = DateTime.UtcNow.ToString("O")
        };

        string progressPath = Path.Combine(artifactsDir, "e2e-results", $"{scenarioName}-{segmentName}.progress.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(progressPath)!);
        var progressSw = System.Diagnostics.Stopwatch.StartNew();
        void AppendProgress(int idx, string phase, string kind, int? sceneId, int? lx, int? ly, PlaytestAction? act = null)
        {
            string targetPart = act is not null && string.Equals(kind, "walk_to", StringComparison.OrdinalIgnoreCase)
                ? $",\"tx\":{act.TargetX},\"ty\":{act.TargetY}"
                : "";
            string line = $"{{\"step\":{idx},\"phase\":\"{phase}\",\"kind\":\"{kind}\",\"scene\":{(sceneId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null")},\"x\":{(lx?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null")},\"y\":{(ly?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null")}{targetPart},\"sec\":{Math.Round(progressSw.Elapsed.TotalSeconds, 2).ToString(System.Globalization.CultureInfo.InvariantCulture)}}}\n";
            File.AppendAllText(progressPath, line, new UTF8Encoding(false));
        }

        string? lastFrameRel = null;
        for (int stepIdx = 0; stepIdx < maxSteps; stepIdx++)
        {
            assertHealthy();
            ct.ThrowIfCancellationRequested();

            var probe = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
            var obs = new PlaytestObservation
            {
                SchemaVersion = 1,
                StepIndex = stepIdx,
                Scenario = scenarioName,
                SegmentName = segmentName,
                SubGoal = subGoal,
                FramePath = lastFrameRel,
                Probe = probe,
                RecentActions = recentActions.ToList()
            };

            PlaytestAction? action = await policy.DecideNextAsync(obs, ct);
            if (action is null || string.Equals(action.Kind, "stop", StringComparison.OrdinalIgnoreCase))
                break;

            trace.Entries.Add(new ReplayTraceEntry
            {
                StepIndex = stepIdx,
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                SceneId = probe.WorldSceneId,
                LeaderX = probe.LeaderX,
                LeaderY = probe.LeaderY,
                Action = action
            });

            string desc = string.IsNullOrWhiteSpace(action.Key)
                ? (string.IsNullOrWhiteSpace(action.FrameName) ? action.Kind : $"{action.Kind}:{action.FrameName}")
                : $"{action.Kind}:{action.Key}";
            recentActions.Enqueue(desc);
            while (recentActions.Count > 10) recentActions.Dequeue();

            string effectiveSegment = string.IsNullOrWhiteSpace(action.SegmentName) ? segmentName : action.SegmentName!;
            AppendProgress(stepIdx, "start", action.Kind ?? "wait", probe.WorldSceneId, probe.LeaderX, probe.LeaderY, action);
            try
            {
                lastFrameRel = await ExecuteActionAsync(action, scenarioName, effectiveSegment, subGoal, deadline);
            }
            catch (Exception ex)
            {
                var errSnap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                Console.Error.WriteLine($"[E2E_FAIL_SUMMARY] scenario={scenarioName}/{effectiveSegment} step={stepIdx} kind={action.Kind} target=({action.TargetX},{action.TargetY})");
                Console.Error.WriteLine($"[E2E_FAIL_STATE] scene={errSnap.WorldSceneId} pos=({errSnap.LeaderX},{errSnap.LeaderY}) phase={errSnap.DynamicPhase} battle={errSnap.WorldBattleActive}({errSnap.WorldBattleMode}) dlg={errSnap.DialogueActive}");
                Console.Error.WriteLine($"[E2E_FAIL_ERROR] {ex.GetType().Name}: {ex.Message}");
                throw;
            }
            var afterProbe = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
            AppendProgress(stepIdx, "done", action.Kind ?? "wait", afterProbe.WorldSceneId, afterProbe.LeaderX, afterProbe.LeaderY, action);
        }

        string tracePath = Path.Combine(artifactsDir, "replay-traces", $"{scenarioName}-{segmentName}.trace.json");
        trace.Save(tracePath);
        return trace;
    }

    private async Task<string?> ExecuteActionAsync(
        PlaytestAction action,
        string scenarioName,
        string segmentName,
        string defaultGoal,
        ulong deadline)
    {
        string kind = (action.Kind ?? "wait").Trim().ToLowerInvariant();
        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(200, action.TimeoutMs));

        switch (kind)
        {
            case "key_tap":
            {
                Key key = ParseKeyOrDefault(action.Key, Key.Enter);
                int rep = Math.Max(1, action.Repeat);
                for (int i = 0; i < rep; i++)
                    await tapKey(key);
                return null;
            }
            case "key_hold":
            {
                Key key = ParseKeyOrDefault(action.Key, Key.Right);
                sendKey(key, true);
                try
                {
                    if (!string.IsNullOrWhiteSpace(action.Condition))
                    {
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                            if (snap.Evaluate(action.Condition, out var diag))
                            {
                                scenarioResult?.Assertions.Add($"[key_hold:{key}] {diag}");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"GameplayDriver key_hold({key}) timed out: {diag}");
                            await awaitFrame();
                        }
                    }
                    else if (action.HoldUpdates > 0)
                    {
                        int targetUpdates = getUpdates() + action.HoldUpdates;
                        while (getUpdates() < targetUpdates)
                        {
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"GameplayDriver key_hold({key}) timed out waiting for {action.HoldUpdates} updates.");
                            await awaitFrame();
                        }
                    }
                    else
                    {
                        ulong endMs = Math.Min(stepDeadline, Time.GetTicksMsec() + (ulong)Math.Max(50, action.HoldMs));
                        while (Time.GetTicksMsec() < endMs)
                            await awaitFrame();
                    }
                }
                finally
                {
                    sendKey(key, false);
                    await awaitFrame();
                }
                return null;
            }
            case "wait":
            {
                if (string.IsNullOrWhiteSpace(action.Condition))
                {
                    await awaitFrame();
                    return null;
                }
                while (true)
                {
                    var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (snap.Evaluate(action.Condition, out var diag))
                    {
                        scenarioResult?.Assertions.Add($"[wait] {diag}");
                        return null;
                    }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver wait timed out: {diag}");
                    await awaitFrame();
                }
            }
            case "advance_dialogue":
            {
                int ticks = 0;
                string cond = string.IsNullOrWhiteSpace(action.Condition) ? "dialogue.active == false" : action.Condition!;
                while (true)
                {
                    var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (snap.Evaluate(cond, out var diag))
                    {
                        scenarioResult?.Assertions.Add($"[advance_dialogue] {diag}");
                        return null;
                    }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver advance_dialogue timed out: {diag}");
                    if (snap.DialogueActive && (snap.DialoguePhase == "WaitingForAdvance" || (ticks & 7) == 0))
                        await tapKey(Key.Enter);
                    else if (main.Dynamic?.Trigger?.PendingTransition?.Kind == "waitForAnyKey"
                             || main.Dynamic?.PendingAutoTransition?.Kind == "waitForAnyKey")
                        await tapKey(Key.Enter);
                    else
                        await awaitFrame();
                    ticks++;
                }
            }
            case "world_confirm":
            {
                while (true)
                {
                    var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (!snap.WorldConfirmActive)
                    {
                        scenarioResult?.Assertions.Add($"[world_confirm] confirmed={action.ConfirmYes}");
                        return null;
                    }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException("GameplayDriver world_confirm timed out waiting for confirm dialog to close.");
                    if (snap.WorldConfirmSelectionIsYes != action.ConfirmYes)
                        await tapKey(Key.Down);
                    else
                        await tapKey(Key.Enter);
                }
            }
            case "shop_interact":
            {
                string shopOp = (action.ShopAction ?? "close").Trim().ToLowerInvariant();
                if (shopOp == "buy")
                {
                    while (true)
                    {
                        var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                        if (snap.ShopActive) break;
                        if (Time.GetTicksMsec() > stepDeadline)
                            throw new TimeoutException("GameplayDriver shop_interact(buy) timed out waiting for shop to open.");
                        if (snap.DialogueActive) await tapKey(Key.Enter);
                        else await awaitFrame();
                    }
                    for (int i = 0; i < Math.Max(0, action.ItemIndex); i++)
                        await tapKey(Key.Down);
                    await tapKey(Key.Enter); // enter BuyConfirm
                    await tapKey(Key.Down);  // cursor defaults to No -> Yes
                    await tapKey(Key.Enter); // confirm purchase
                }
                while (true)
                {
                    var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (!snap.ShopActive)
                    {
                        scenarioResult?.Assertions.Add($"[shop_interact] op={shopOp} closed");
                        return null;
                    }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver shop_interact({shopOp}) timed out waiting for shop to close.");
                    await tapKey(Key.Escape);
                }
            }
            case "world_battle_rounds":
            {
                string cond = string.IsNullOrWhiteSpace(action.Condition) ? "worldBattle.active == false" : action.Condition!;
                await RunWorldBattleRoundsAsync(stepDeadline, action.MaxRounds, cond);
                return null;
            }
            case "advance_ending":
            {
                string cond = string.IsNullOrWhiteSpace(action.Condition)
                    ? "ending.completed == true && ending.signalCount >= 1"
                    : action.Condition!;
                int ticks = 0;
                while (true)
                {
                    var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (snap.Evaluate(cond, out var diag))
                    {
                        scenarioResult?.Assertions.Add($"[advance_ending] {diag}");
                        return null;
                    }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver advance_ending timed out: {diag}");
                    if (snap.DialogueActive || (ticks & 3) == 0)
                        await tapKey(Key.Enter);
                    else
                        await awaitFrame();
                    ticks++;
                }
            }
            case "field_heal":
            {
                await FieldHealViaMenuAsync(Math.Clamp(action.HealThresholdPercent, 10, 99), stepDeadline);
                return null;
            }
            case "skip_cutscene":
            {
                string cond = string.IsNullOrWhiteSpace(action.Condition)
                    ? "cutscene.videoPlaying == false && cutscene.rngPlaying == false"
                    : action.Condition!;
                while (true)
                {
                    var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (snap.Evaluate(cond, out var diag))
                    {
                        scenarioResult?.Assertions.Add($"[skip_cutscene] {diag}");
                        return null;
                    }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver skip_cutscene timed out: {diag}");
                    await tapKey(Key.Enter);
                }
            }
            case "walk_to":
            {
                // Auto-save 'lastBattle' dev checkpoint right before walking into a plot battle trigger (avoids re-walking maps when debugging battles).
                if (OS.GetEnvironment("PAL_E2E_DEV_SNAPSHOT") == "1"
                    && !string.IsNullOrWhiteSpace(action.Condition)
                    && action.Condition.Contains("worldBattle.active", StringComparison.OrdinalIgnoreCase)
                    && action.SourceStepIndex is int srcIdx
                    && main.Menu is not null)
                {
                    var preSnap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (preSnap.DynamicPhase == "Exploring"
                        && !preSnap.DynamicTriggerActive
                        && !preSnap.DialogueActive
                        && !preSnap.WorldBattleActive
                        && !preSnap.UiTitleOverlayVisible
                        && (preSnap.TitlePhase is null or "Playing"))
                    {
                        await SaveSlotViaMenuAsync(5, stepDeadline);
                        string devDir = Path.Combine(artifactsDir, "dev-checkpoints");
                        var devMeta = SegmentCheckpointStore.ExportFromLiveSlot(main, devDir, "lastBattle", 5, preSnap, resumeStepIndex: srcIdx);
                        scenarioResult?.Assertions.Add($"[dev_snapshot] frame=lastBattle scene={devMeta.SceneId} resumeStep={srcIdx} sha256={devMeta.SaveSha256[..12]}");
                    }
                }
                await WalkToAsync(action, stepDeadline);
                return null;
            }
            case "menu_save":
            {
                await SaveSlotViaMenuAsync(action.Slot, stepDeadline);
                scenarioResult?.Assertions.Add($"[menu_save] slot={action.Slot}");
                return null;
            }
            case "menu_load":
            {
                await LoadSlotViaMenuAsync(action.Slot, stepDeadline);
                scenarioResult?.Assertions.Add($"[menu_load] slot={action.Slot}");
                return null;
            }
            case "menu_use_item":
            {
                if (action.ObjectId is not int itemObjId || itemObjId <= 0)
                    throw new InvalidDataException("menu_use_item requires a positive objectId.");
                await UseItemViaMenuAsync(itemObjId, action.TargetSlot, stepDeadline);
                scenarioResult?.Assertions.Add($"[menu_use_item] objectId={itemObjId}");
                return null;
            }
            case "menu_equip_item":
            {
                if (action.ObjectId is not int equipObjId || equipObjId <= 0)
                    throw new InvalidDataException("menu_equip_item requires a positive objectId.");
                await EquipItemViaMenuAsync(equipObjId, action.TargetSlot, stepDeadline);
                scenarioResult?.Assertions.Add($"[menu_equip_item] objectId={equipObjId} roleSlot={action.TargetSlot}");
                return null;
            }
            case "export_checkpoint":
            {
                string chkDir = ResolveCheckpointDir(action.CheckpointDir);
                string segName = string.IsNullOrWhiteSpace(action.CheckpointName) ? segmentName : action.CheckpointName!;
                var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                var meta = SegmentCheckpointStore.ExportFromLiveSlot(main, chkDir, segName, action.Slot, snap);
                scenarioResult?.Assertions.Add($"[export_checkpoint] segment={segName} scene={meta.SceneId} sha256={meta.SaveSha256[..12]}");
                return null;
            }
            case "import_checkpoint":
            {
                string chkDir = ResolveCheckpointDir(action.CheckpointDir);
                if (string.IsNullOrWhiteSpace(action.CheckpointName))
                    throw new InvalidDataException("import_checkpoint requires checkpointName.");
                var meta = SegmentCheckpointStore.ImportIntoSaveSlot(
                    main, chkDir, action.CheckpointName!, action.Slot, action.SaveNamespace ?? defaultSaveNamespace);
                scenarioResult?.Assertions.Add($"[import_checkpoint] segment={action.CheckpointName} slot={action.Slot} sha256={meta.SaveSha256[..12]}");
                await awaitFrame();
                return null;
            }
            case "probe_dump":
            {
                var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                string probeDir = Path.Combine(artifactsDir, "probes", scenarioName);
                Directory.CreateDirectory(probeDir);
                string dumpName = string.IsNullOrWhiteSpace(action.FrameName) ? $"probe-{getUpdates()}" : action.FrameName!;
                File.WriteAllText(
                    Path.Combine(probeDir, dumpName + ".json"),
                    JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }) + "\n",
                    new UTF8Encoding(false));
                return null;
            }
            case "assert":
            {
                var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                var checks = action.Assertions is { Count: > 0 }
                    ? action.Assertions
                    : (string.IsNullOrWhiteSpace(action.Condition) ? [] : [action.Condition!]);
                foreach (var expr in checks)
                {
                    if (!snap.Evaluate(expr, out var diag))
                    {
                        if (scenarioResult is not null) scenarioResult.ProbePassed = false;
                        throw new InvalidOperationException($"GameplayDriver assertion failed: {diag}");
                    }
                    scenarioResult?.Assertions.Add($"[assert] {diag}");
                }
                return null;
            }
            case "capture":
            {
                string frameName = string.IsNullOrWhiteSpace(action.FrameName) ? $"driver-{getUpdates()}" : action.FrameName!;
                int settle = Math.Max(0, action.SettleFrames);
                for (int i = 0; i < settle; i++) await awaitFrame();

                Image? img;
                if (capturePostDrawAsync is not null)
                {
                    img = await capturePostDrawAsync(stepDeadline);
                }
                else
                {
                    await awaitFrame();
                    img = main.GetViewport()?.GetTexture()?.GetImage();
                }
                if (img is null)
                    throw new InvalidDataException("GameplayDriver capture returned null image.");
                if (img.GetWidth() != L3PixelInspector.ExpectedWidth || img.GetHeight() != L3PixelInspector.ExpectedHeight)
                    img.Resize(L3PixelInspector.ExpectedWidth, L3PixelInspector.ExpectedHeight, Image.Interpolation.Nearest);

                var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                var l2Issues = snap.ValidateUiVisibilityInvariants().ToList();
                if (l2Issues.Count > 0)
                    throw new InvalidOperationException($"GameplayDriver L2 UI visibility invariant failed at '{frameName}': {string.Join("; ", l2Issues)}");

                double tol = action.TolerancePercent ?? defaultTolerancePercent;
                bool reqGolden = action.RequireGolden ?? defaultRequireGolden;
                var cmp = GoldenComparator.CompareOrUpdate(
                    img, scenarioName, "1", frameName, tol, artifactsDir, goldenDir, updateGolden, commitSha,
                    allowBlackFrame: action.AllowBlackFrame, requireGolden: reqGolden);
                scenarioResult?.Frames.Add(cmp);
                if (cmp.Status == "failed")
                    throw new InvalidOperationException($"GameplayDriver L3 capture failed: {cmp.Error}");

                string probeDir = Path.Combine(artifactsDir, "probes", scenarioName);
                Directory.CreateDirectory(probeDir);
                string probeFullPath = Path.Combine(probeDir, frameName + ".json");
                File.WriteAllText(
                    probeFullPath,
                    JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }) + "\n",
                    new UTF8Encoding(false));
                string probeRelPath = Path.GetRelativePath(artifactsDir, probeFullPath).Replace('\\', '/');

                DiagnosticBundleWriter.AppendCheckpoint(
                    artifactsDir,
                    scenarioName,
                    commitSha,
                    new DiagnosticCheckpointEntry
                    {
                        CheckpointId = $"{scenarioName}/{frameName}",
                        Scenario = scenarioName,
                        SegmentName = segmentName,
                        FrameName = frameName,
                        TimestampUtc = DateTime.UtcNow.ToString("O"),
                        ScreenshotPath = cmp.ActualPath,
                        ProbePath = probeRelPath,
                        ExpectedGoal = action.Note ?? defaultGoal,
                        PixelMetrics = cmp.PixelMetrics,
                        L2VisibilityInvariants = l2Issues,
                        RecentActions = recentActions.ToList(),
                        Probe = snap
                    });

                // Optional dev-only snapshot after clean Exploring captures (enables fast --resume-from debugging).
                if (OS.GetEnvironment("PAL_E2E_DEV_SNAPSHOT") == "1"
                    && snap.DynamicPhase == "Exploring"
                    && !snap.DynamicTriggerActive
                    && !snap.DialogueActive
                    && !snap.WorldBattleActive
                    && !snap.UiTitleOverlayVisible
                    && (snap.TitlePhase is null or "Playing")
                    && main.Menu is not null)
                {
                    await SaveSlotViaMenuAsync(5, stepDeadline);
                    string devDir = Path.Combine(artifactsDir, "dev-checkpoints");
                    var devMeta = SegmentCheckpointStore.ExportFromLiveSlot(main, devDir, frameName, 5, snap);
                    scenarioResult?.Assertions.Add($"[dev_snapshot] frame={frameName} scene={devMeta.SceneId} sha256={devMeta.SaveSha256[..12]}");
                }
                return cmp.ActualPath;
            }
            default:
                throw new InvalidDataException($"GameplayDriver unsupported action kind '{action.Kind}'.");
        }
    }

    private async Task RunWorldBattleRoundsAsync(ulong stepDeadline, int maxRounds, string cond)
    {
        int rounds = 0;
        int? lastSelectingMember = null;
        bool triedMagicForSelection = false;
        bool triedItemForSelection = false;
        bool healedThisRound = false;
        bool pendingIsRevive = false;
        bool pendingIsProtect = false;
        var unaffordableMagics = new HashSet<int>();
        int? pendingConfirmMagicId = null;
        var battleTrace = new Queue<string>(16);
        ulong lastBattleProgressAt = Time.GetTicksMsec();
        int lastObsRound = -1, lastObsEnemyHp = -1, lastObsPlayerHp = -1;
        string? lastObsMode = null;
        void LogBattleAction(string tag)
        {
            var ps = main.WorldBattle?.Current.Combat.Players;
            var es = main.WorldBattle?.Current.Combat.Enemies;
            string pStr = ps is null ? "-" : string.Join(",", ps.Select(p => $"{p.Hp}/{p.Mp}"));
            string eStr = es is null ? "-" : string.Join(",", es.Select(e => e.Hp));
            if (battleTrace.Count >= 14) battleTrace.Dequeue();
            battleTrace.Enqueue($"r{rounds}:{tag} P[{pStr}] E[{eStr}]");
        }
        while (true)
        {
            var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
            if (snap.Evaluate(cond, out var diag))
            {
                scenarioResult?.Assertions.Add($"[world_battle_rounds] {diag}");
                return;
            }
            ulong nowTicks = Time.GetTicksMsec();
            int obsRound = main.WorldBattle?.Current.Combat.Round ?? -1;
            if (obsRound != lastObsRound || snap.WorldBattleEnemyHpTotal != lastObsEnemyHp
                || snap.WorldBattlePlayerHpTotal != lastObsPlayerHp || snap.WorldBattleMode != lastObsMode)
            {
                lastObsRound = obsRound;
                lastObsEnemyHp = snap.WorldBattleEnemyHpTotal;
                lastObsPlayerHp = snap.WorldBattlePlayerHpTotal;
                lastObsMode = snap.WorldBattleMode;
                lastBattleProgressAt = nowTicks;
            }
            if (nowTicks > lastBattleProgressAt + 35000UL)
                throw new TimeoutException($"GameplayDriver world_battle_rounds stalled (no progress for 35s, rounds={rounds}): {diag} | trace={string.Join(" ; ", battleTrace)}");
            if (nowTicks > stepDeadline || rounds > maxRounds || (!snap.WorldBattleActive && snap.WorldBattleLastOutcome == "Lost"))
                throw new TimeoutException($"GameplayDriver world_battle_rounds stopped (rounds={rounds}): {diag} | trace={string.Join(" ; ", battleTrace)}");
            if (snap.DialogueActive && (snap.DialoguePhase == "WaitingForAdvance" || snap.WorldBattleMode == "HookDialogue"))
                await tapKey(Key.Enter);
            else if (snap.WorldBattleMode == "AttackMenu")
            {
                pendingConfirmMagicId = null;
                int? sel = main.WorldBattle?.Current.Combat.SelectingPlayerIndex;
                if (sel != lastSelectingMember)
                {
                    lastSelectingMember = sel;
                    triedMagicForSelection = false;
                    triedItemForSelection = false;
                    unaffordableMagics.Clear();
                }
                var players = main.WorldBattle?.Current.Combat.Players;
                var enemies = main.WorldBattle?.Current.Combat.Enemies;
                bool anyDead = players is not null && players.Any(p => p.Hp <= 0);
                bool anyLowHp = sel is int hpSel && BattleTactics.ShouldHeal(hpSel, players, enemies, healedThisRound);
                bool lowMp = sel is int mpIdx && BattleTactics.ShouldRestoreMp(mpIdx, players, enemies);
                if (!triedMagicForSelection && sel is int sIdx && main.WorldBattle is { } wb && wb.CanCastMagic(sIdx))
                {
                    triedMagicForSelection = true;
                    await tapKey(Key.M);
                }
                else if (!triedItemForSelection && (anyDead || anyLowHp || lowMp))
                {
                    triedItemForSelection = true;
                    await tapKey(Key.I);
                }
                else
                {
                    await tapKey(Key.Enter);
                    rounds++;
                }
            }
            else if (snap.WorldBattleMode == "MagicMenu")
            {
                if (pendingConfirmMagicId is int failedMagicId)
                {
                    unaffordableMagics.Add(failedMagicId);
                    pendingConfirmMagicId = null;
                }
                var choices = main.WorldBattleMagicChoices;
                var players = main.WorldBattle?.Current.Combat.Players;
                var enemies = main.WorldBattle?.Current.Combat.Enemies;
                int? sel = main.WorldBattle?.Current.Combat.SelectingPlayerIndex;
                int curMp = (sel is int sIdx && players is not null && sIdx < players.Count) ? players[sIdx].Mp : int.MaxValue;
                bool anyDead = players is not null && players.Any(p => p.Hp <= 0);
                int livingEnemies = BattleTactics.CountLivingEnemies(enemies, snap.WorldBattleEnemyCount);
                bool needHeal = BattleTactics.ShouldHeal(sel ?? 0, players, enemies, healedThisRound);
                bool needProtect = BattleTactics.ShouldCastProtect(players, enemies);
                var decision = BattleTactics.SelectMagic(
                    choices, curMp, anyDead, needHeal, livingEnemies, unaffordableMagics,
                    main.Dynamic?.Trigger?.ObjectTable, main.Dynamic?.Trigger?.MagicTable,
                    main.Dynamic?.Trigger?.Events, needProtect);
                if (decision.ChoiceIndex < 0)
                {
                    await tapKey(Key.Escape);
                }
                else if (main.WorldBattleSelectedMagicIndex != decision.ChoiceIndex)
                {
                    await tapKey(Key.Down);
                }
                else
                {
                    pendingConfirmMagicId = decision.ObjectId;
                    pendingIsRevive = decision.IsRevive;
                    pendingIsProtect = decision.IsProtect;
                    if (decision.IsHeal && decision.IsPartyScope) healedThisRound = true;
                    LogBattleAction($"S{sel}:M{decision.ObjectId}");
                    await tapKey(Key.Enter);
                }
            }
            else if (snap.WorldBattleMode == "ItemMenu")
            {
                var choices = main.WorldBattleItemChoices;
                var players = main.WorldBattle?.Current.Combat.Players;
                var enemies = main.WorldBattle?.Current.Combat.Enemies;
                int? sel = main.WorldBattle?.Current.Combat.SelectingPlayerIndex;
                bool anyDead = players is not null && players.Any(p => p.Hp <= 0);
                bool anyLowHp = BattleTactics.ShouldHeal(sel ?? 0, players, enemies, healedThisRound);
                int desiredIdx = -1;
                if (anyDead) desiredIdx = FindFirstMatchingChoice(choices, BattleTactics.ReviveItems);
                if (desiredIdx < 0 && anyLowHp) desiredIdx = FindFirstMatchingChoice(choices, BattleTactics.HealItems);
                if (desiredIdx < 0) desiredIdx = FindFirstMatchingChoice(choices, BattleTactics.MpItems);
                if (desiredIdx < 0)
                {
                    await tapKey(Key.Escape);
                }
                else if (main.WorldBattleSelectedItemIndex != desiredIdx)
                {
                    await tapKey(Key.Down);
                }
                else
                {
                    pendingIsRevive = BattleTactics.ReviveItems.Contains(choices[desiredIdx]);
                    pendingIsProtect = false;
                    await tapKey(Key.Enter);
                }
            }
            else if (snap.WorldBattleMode == "AllyTargetMenu")
            {
                pendingConfirmMagicId = null;
                int targetAlly = BattleTactics.SelectAllyTarget(main.WorldBattle?.Current.Combat.Players, pendingIsRevive, pendingIsProtect);
                if (main.WorldBattleSelectedAllySlot != targetAlly)
                    await tapKey(Key.Down);
                else
                {
                    if (!pendingIsProtect && (main.WorldBattle?.Current.Combat.SelectingPlayerIndex ?? 0) > 0)
                        healedThisRound = true;
                    pendingIsRevive = false;
                    pendingIsProtect = false;
                    await tapKey(Key.Enter);
                    rounds++;
                }
            }
            else if (snap.WorldBattleMode == "TargetMenu")
            {
                pendingConfirmMagicId = null;
                pendingIsRevive = false;
                int targetEnemy = BattleTactics.SelectLowestHpLivingEnemy(main.WorldBattle?.Current.Combat.Enemies, main.WorldBattleSelectedTargetSlot);
                if (main.WorldBattleSelectedTargetSlot != targetEnemy)
                    await tapKey(Key.Down);
                else
                {
                    await tapKey(Key.Enter);
                    rounds++;
                }
            }
            else if (snap.WorldBattleMode == "Settlement")
            {
                pendingConfirmMagicId = null;
                pendingIsRevive = false;
                await tapKey(Key.Enter);
                rounds++;
            }
            else
            {
                lastSelectingMember = null;
                triedMagicForSelection = false;
                triedItemForSelection = false;
                healedThisRound = false;
                pendingIsRevive = false;
                pendingConfirmMagicId = null;
                unaffordableMagics.Clear();
                await awaitFrame();
            }
        }
    }

    private async Task FieldHealViaMenuAsync(int thresholdPercent, ulong stepDeadline)
    {
        var partyRoles = main.Dynamic?.World.PartyRoles;
        var roleState = main.RoleLiveState;
        if (partyRoles is null || partyRoles.Count == 0 || roleState is null || main.Menu is null)
            return;

        int healsApplied = 0;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            if (Time.GetTicksMsec() > stepDeadline)
                throw new TimeoutException("GameplayDriver field_heal timed out.");
            int injuredSlot = -1;
            double lowestRatio = 1.0;
            for (int i = 0; i < partyRoles.Count; i++)
            {
                if (!roleState.Roles.TryGetValue(partyRoles[i], out var rec) || rec.MaxHp <= 0 || rec.Hp <= 0)
                    continue;
                double ratio = (double)rec.Hp / rec.MaxHp;
                if (ratio * 100.0 < thresholdPercent && ratio < lowestRatio)
                {
                    lowestRatio = ratio;
                    injuredSlot = i;
                }
            }
            if (injuredSlot < 0) break;

            int healObjId = 0;
            var items = main.Menu.ItemsView();
            foreach (int candidate in BattleTactics.HealItems)
            {
                if (items.Any(r => r.ObjectId == candidate && r.Amount > 0))
                {
                    healObjId = candidate;
                    break;
                }
            }
            if (healObjId <= 0) break;

            await UseItemViaMenuAsync(healObjId, injuredSlot, stepDeadline);
            healsApplied++;
        }
        scenarioResult?.Assertions.Add($"[field_heal] threshold={thresholdPercent}% healsApplied={healsApplied}");
    }

    private static int FindFirstMatchingChoice(IReadOnlyList<int> choices, int[] preferred)
    {
        foreach (int id in preferred)
            for (int i = 0; i < choices.Count; i++)
                if (choices[i] == id) return i;
        return -1;
    }

    private async Task WalkToAsync(PlaytestAction action, ulong stepDeadline)
    {
        Key? heldKey = null;
        try
        {
            while (true)
            {
                var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                if (!string.IsNullOrWhiteSpace(action.Condition) && snap.Evaluate(action.Condition, out var cDiag))
                {
                    if (heldKey is Key hk) { sendKey(hk, false); heldKey = null; }
                    scenarioResult?.Assertions.Add($"[walk_to] {cDiag}");
                    return;
                }

                // Pause walking automatically if a trigger/dialogue/scene transition interrupted us
                if (snap.DialogueActive || snap.WorldEnteringScene || snap.DynamicTriggerActive
                    || snap.WorldBattleActive || snap.ShopActive || snap.WorldConfirmActive)
                {
                    if (heldKey is Key hk) { sendKey(hk, false); heldKey = null; }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver walk_to({action.TargetX},{action.TargetY}) interrupted by active event/transition at ({snap.LeaderX},{snap.LeaderY}).");
                    if (snap.WorldBattleActive
                        && (action.Condition is null || !action.Condition.Contains("worldBattle.active", StringComparison.Ordinal)))
                    {
                        if (action.AutoBattleOnEncounter)
                        {
                            await RunWorldBattleRoundsAsync(stepDeadline, action.MaxRounds, "worldBattle.active == false");
                        }
                        else if (snap.DialogueActive && (snap.DialoguePhase == "WaitingForAdvance" || snap.WorldBattleMode == "HookDialogue"))
                            await tapKey(Key.Enter);
                        else if (snap.WorldBattleMode is "AttackMenu" or "TargetMenu" or "Settlement")
                            await tapKey(Key.Enter);
                        else
                            await awaitFrame();
                    }
                    else
                    {
                        await awaitFrame();
                    }
                    continue;
                }

                int targetX = action.TargetX;
                int targetY = action.TargetY;
                if (action.ObjectId is int objId && objId > 0 && snap.WorldObjects is not null
                    && snap.WorldObjects.TryGetValue(objId, out var trackedObj))
                {
                    targetX = trackedObj.X;
                    targetY = trackedObj.Y;
                }
                int curX = snap.LeaderX ?? targetX;
                int curY = snap.LeaderY ?? targetY;
                var rules = main.Dynamic?.World.ActiveRules ?? main.ActiveScene?.Rules;

                bool hasCondition = !string.IsNullOrWhiteSpace(action.Condition);
                var plan = PlanIsometricStep(rules, curX, curY, targetX, targetY, action.InteractOnArrival, requireExactTarget: !action.InteractOnArrival && hasCondition);
                if (plan.Arrived)
                {
                    if (heldKey is Key hk) { sendKey(hk, false); heldKey = null; await awaitFrame(); }
                    if (action.InteractOnArrival)
                    {
                        if (plan.FaceDir is int faceDir && snap.LeaderDirection != faceDir)
                        {
                            Key fk = DirectionToKey(faceDir);
                            sendKey(fk, true);
                            ulong turnDeadline = Math.Min(stepDeadline, Time.GetTicksMsec() + 1000);
                            while (Time.GetTicksMsec() < turnDeadline)
                            {
                                await awaitFrame();
                                var turned = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                                if (turned.LeaderDirection == faceDir)
                                    break;
                            }
                            sendKey(fk, false);
                            await awaitFrame();
                        }
                        ulong readyDeadline = Math.Min(stepDeadline, Time.GetTicksMsec() + 500);
                        while (Time.GetTicksMsec() < readyDeadline)
                        {
                            var ready = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                            if (ready.DynamicPhase == "Exploring")
                                break;
                            await awaitFrame();
                        }
                        await tapKey(Key.Enter);
                        bool triggered = false;
                        for (int retry = 0; retry < 2 && !triggered; retry++)
                        {
                            ulong ackDeadline = Math.Min(stepDeadline, Time.GetTicksMsec() + 300);
                            while (Time.GetTicksMsec() < ackDeadline)
                            {
                                await awaitFrame();
                                var post = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                                if (post.DynamicTriggerActive || post.DialogueActive || post.ShopActive
                                    || post.WorldConfirmActive || post.WorldBattleActive || post.WorldEnteringScene
                                    || (hasCondition && post.Evaluate(action.Condition!, out _)))
                                {
                                    triggered = true;
                                    break;
                                }
                            }
                            if (!triggered && retry == 0 && Time.GetTicksMsec() < stepDeadline)
                                await tapKey(Key.Enter);
                        }
                    }
                    if (!hasCondition)
                    {
                        scenarioResult?.Assertions.Add($"[walk_to] reached ({curX},{curY}) near ({targetX},{targetY})");
                        return;
                    }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver walk_to({targetX},{targetY}) timed out waiting for condition '{action.Condition}' at ({curX},{curY}).");
                    await awaitFrame();
                    continue;
                }

                if (Time.GetTicksMsec() > stepDeadline)
                {
                    var nxt = StepDelta(curX, curY, plan.NextDir);
                    throw new TimeoutException(
                        $"GameplayDriver walk_to({targetX},{targetY}) timed out at ({curX},{curY}) nextDir={plan.NextDir} next=({nxt.X},{nxt.Y}) nextBlocked={rules?.IsBlocked(nxt.X, nxt.Y)} face={snap.LeaderDirection} phase={snap.DynamicPhase} bfs=[{plan.BfsDiag}].");
                }

                Key desiredKey = DirectionToKey(plan.NextDir);
                if (heldKey != desiredKey)
                {
                    if (heldKey is Key oldKey) { sendKey(oldKey, false); await awaitFrame(); }
                    sendKey(desiredKey, true);
                    heldKey = desiredKey;
                }
                await awaitFrame();
            }
        }
        finally
        {
            if (heldKey is Key hk)
            {
                sendKey(hk, false);
                await awaitFrame();
            }
        }
    }

    private static (bool Arrived, int NextDir, int? FaceDir, string BfsDiag) PlanIsometricStep(
        StaticSceneRules? rules,
        int startX,
        int startY,
        int targetX,
        int targetY,
        bool interactOnArrival,
        bool requireExactTarget = false)
    {
        if (interactOnArrival)
        {
            // Check if already standing on target or directly adjacent facing target
            if (startX == targetX && startY == targetY)
                return (true, 0, null, "arrived-exact");
            int? adjDir = FindAdjacentFacingDir(startX, startY, targetX, targetY);
            if (adjDir is int fd)
                return (true, fd, fd, "arrived-adj");
        }
        else if (startX == targetX && startY == targetY)
        {
            return (true, 0, null, "arrived-exact");
        }
        else if (!requireExactTarget && Math.Abs(targetX - startX) <= 16 && Math.Abs(targetY - startY) <= 8)
        {
            return (true, 0, null, "arrived-near");
        }
        else if (requireExactTarget && Math.Abs(targetX - startX) <= 16 && Math.Abs(targetY - startY) <= 8
                 && rules is not null && rules.IsBlocked(targetX, targetY))
        {
            return (true, 0, null, "arrived-adj-blocked");
        }

        string bfsDiag = "no-rules";
        if (rules is not null)
        {
            // Isometric BFS on 16x8 diamond grid
            var queue = new Queue<(int X, int Y, int FirstDir)>();
            var visited = new HashSet<(int X, int Y)> { (startX, startY) };
            int openStartDirs = 0;
            for (int d = 0; d < 4; d++)
            {
                (int nx, int ny) = StepDelta(startX, startY, d);
                if (!rules.IsBlocked(nx, ny) && visited.Add((nx, ny)))
                {
                    queue.Enqueue((nx, ny, d));
                    openStartDirs++;
                }
            }

            int? secondaryFallbackFirstDir = null;
            int? secondaryAlreadyHereDir = interactOnArrival ? FindSecondaryFacingDir(startX, startY, targetX, targetY) : null;
            int expanded = 0;
            int bestX = startX, bestY = startY;
            long bestDistSq = (long)(targetX - startX) * (targetX - startX) + (long)(targetY - startY) * (targetY - startY);
            bool allowAdjacentWhenTargetBlocked = requireExactTarget && rules.IsBlocked(targetX, targetY);
            while (queue.Count > 0 && expanded < 16384)
            {
                var (cx, cy, firstDir) = queue.Dequeue();
                expanded++;
                long dSq = (long)(targetX - cx) * (targetX - cx) + (long)(targetY - cy) * (targetY - cy);
                if (dSq < bestDistSq) { bestDistSq = dSq; bestX = cx; bestY = cy; }
                if (interactOnArrival)
                {
                    if (SameSearchTile(cx, cy, targetX, targetY))
                        return (false, firstDir, null, $"ok exp={expanded}");
                    if (FindAdjacentFacingDir(cx, cy, targetX, targetY) is not null)
                        return (false, firstDir, null, $"ok-adj exp={expanded}");
                    secondaryFallbackFirstDir ??= FindSecondaryFacingDir(cx, cy, targetX, targetY) is not null ? firstDir : null;
                }
                else if (cx == targetX && cy == targetY)
                {
                    return (false, firstDir, null, $"ok exp={expanded}");
                }
                else if ((!requireExactTarget || allowAdjacentWhenTargetBlocked)
                         && Math.Abs(targetX - cx) <= 16 && Math.Abs(targetY - cy) <= 8)
                {
                    return (false, firstDir, null, $"ok-near exp={expanded}");
                }

                for (int d = 0; d < 4; d++)
                {
                    (int nx, int ny) = StepDelta(cx, cy, d);
                    if (!visited.Add((nx, ny))) continue;
                    if (rules.IsBlocked(nx, ny)) continue;
                    queue.Enqueue((nx, ny, firstDir));
                }
            }

            if (interactOnArrival)
            {
                if (secondaryAlreadyHereDir is int sd)
                    return (true, sd, sd, "arrived-sec");
                if (secondaryFallbackFirstDir is int sfd)
                    return (false, sfd, null, $"ok-sec exp={expanded}");
            }
            bfsDiag = $"fail exp={expanded} open={openStartDirs} tgtBlk={rules.IsBlocked(targetX, targetY)} curBlk={rules.IsBlocked(startX, startY)} best=({bestX},{bestY})";
        }

        // Fallback isometric quadrant steering when rules unavailable or target is across an obstacle edge
        int dx = targetX - startX;
        int dy = targetY - startY;
        int fallbackDir = dx >= 0
            ? (dy >= 0 ? 3 : 2)
            : (dy >= 0 ? 0 : 1);
        return (false, fallbackDir, interactOnArrival ? fallbackDir : null, bfsDiag);
    }

    private static bool SameSearchTile(int x, int y, int targetX, int targetY) =>
        x / 32 == targetX / 32 && y / 16 == targetY / 16 && (x % 32 != 0) == (targetX % 32 != 0);

    private static int? FindAdjacentFacingDir(int x, int y, int targetX, int targetY)
    {
        for (int d = 0; d < 4; d++)
        {
            (int nx, int ny) = StepDelta(x, y, d);
            if (SameSearchTile(nx, ny, targetX, targetY))
                return d;
        }
        return null;
    }

    private static int? FindSecondaryFacingDir(int x, int y, int targetX, int targetY)
    {
        for (int d = 0; d < 4; d++)
        {
            int ox = d is 2 or 3 ? 16 : -16;
            int oy = d is 0 or 3 ? 8 : -8;
            if (SameSearchTile(x, y + oy * 2, targetX, targetY) || SameSearchTile(x + ox * 2, y, targetX, targetY))
                return d;
        }
        return null;
    }

    private static (int X, int Y) StepDelta(int x, int y, int dir) =>
        (x + (dir is 0 or 1 ? -16 : 16), y + (dir is 1 or 2 ? -8 : 8));

    private static Key DirectionToKey(int dir) => dir switch
    {
        0 => Key.Down,
        1 => Key.Left,
        2 => Key.Up,
        _ => Key.Right
    };

    private async Task OpenMenuPageAsync(ExplorationMenuPage page, ulong stepDeadline)
    {
        var menu = main.Menu ?? throw new InvalidOperationException("Main.Menu is null.");
        while (menu.Mode == ExplorationMenuMode.Closed)
        {
            if (Time.GetTicksMsec() > stepDeadline)
                throw new TimeoutException("GameplayDriver timed out opening exploration menu.");
            await tapKey(Key.Escape);
        }

        int targetIdx = -1;
        for (int i = 0; i < menu.Entries.Count; i++)
        {
            if (menu.Entries[i].Page == page) { targetIdx = i; break; }
        }
        if (targetIdx < 0)
            throw new InvalidOperationException($"Menu page {page} not present in Main.Menu.Entries.");

        while (menu.SelectedEntry != targetIdx)
        {
            if (Time.GetTicksMsec() > stepDeadline)
                throw new TimeoutException($"GameplayDriver timed out selecting menu page {page}.");
            await tapKey(menu.SelectedEntry < targetIdx ? Key.Down : Key.Up);
        }
        await tapKey(Key.Enter);
    }

    private async Task CloseMenuAsync(ulong stepDeadline)
    {
        while (main.Menu is { Mode: not ExplorationMenuMode.Closed })
        {
            if (Time.GetTicksMsec() > stepDeadline)
                throw new TimeoutException("GameplayDriver timed out closing exploration menu.");
            await tapKey(Key.Escape);
        }
    }

    private async Task SaveSlotViaMenuAsync(int slot, ulong stepDeadline)
    {
        await OpenMenuPageAsync(ExplorationMenuPage.System, stepDeadline);
        var menu = main.Menu!;
        while (menu.Mode != ExplorationMenuMode.SystemItems)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out entering SystemItems.");
            await awaitFrame();
        }
        while (menu.SelectedSystemItem != 0)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out selecting Save row.");
            await tapKey(Key.Up);
        }
        await tapKey(Key.Enter);
        while (!(menu.Mode == ExplorationMenuMode.SystemMenu && menu.SystemIntent == ExplorationSystemIntent.Save))
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out entering Save slot list.");
            await awaitFrame();
        }
        while (menu.SelectedSaveSlot != slot)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out selecting save slot {slot}.");
            await tapKey(menu.SelectedSaveSlot < slot ? Key.Down : Key.Up);
        }
        await tapKey(Key.Enter);
        while (!(main.CurrentRecoverySlot == slot && menu.PendingSave is null))
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out waiting for slot {slot} save completion.");
            await awaitFrame();
        }
        await CloseMenuAsync(stepDeadline);
    }

    private async Task LoadSlotViaMenuAsync(int slot, ulong stepDeadline)
    {
        await OpenMenuPageAsync(ExplorationMenuPage.System, stepDeadline);
        var menu = main.Menu!;
        while (menu.Mode != ExplorationMenuMode.SystemItems)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out entering SystemItems.");
            await awaitFrame();
        }
        while (menu.SelectedSystemItem != 1)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out selecting Load row.");
            await tapKey(menu.SelectedSystemItem < 1 ? Key.Down : Key.Up);
        }
        await tapKey(Key.Enter);
        while (!(menu.Mode == ExplorationMenuMode.SystemMenu && menu.SystemIntent == ExplorationSystemIntent.Load))
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out entering Load slot list.");
            await awaitFrame();
        }
        while (menu.SelectedSaveSlot != slot)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out selecting load slot {slot}.");
            await tapKey(menu.SelectedSaveSlot < slot ? Key.Down : Key.Up);
        }
        await tapKey(Key.Enter);
        while (!(main.Menu!.Mode == ExplorationMenuMode.Closed
                 && main.CurrentRecoverySlot == slot
                 && main.Dynamic?.World.EnteringScene == false))
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out waiting for slot {slot} load completion.");
            await awaitFrame();
        }
    }

    private async Task UseItemViaMenuAsync(int objectId, int targetPartyIndex, ulong stepDeadline)
    {
        await OpenMenuPageAsync(ExplorationMenuPage.Items, stepDeadline);
        var menu = main.Menu!;
        while (menu.Mode != ExplorationMenuMode.Items)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out entering Items menu.");
            await awaitFrame();
        }

        var rows = menu.ItemsView();
        int targetRow = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].ObjectId == objectId) { targetRow = i; break; }
        }
        if (targetRow < 0)
            throw new InvalidOperationException($"Item objectId={objectId} not found in ExplorationMenu ItemsView.");

        while (menu.SelectedEquipItem != targetRow)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out selecting item {objectId} (row {targetRow}, current {menu.SelectedEquipItem}).");
            await tapKey(menu.SelectedEquipItem < targetRow ? Key.Down : Key.Up);
        }

        await tapKey(Key.Enter);
        for (int f = 0; f < 6 && menu.Mode == ExplorationMenuMode.Items; f++)
            await awaitFrame();
        if (menu.Mode == ExplorationMenuMode.ItemTargets)
        {
            int clampedRole = Math.Clamp(targetPartyIndex, 0, Math.Max(0, menu.Party.Count - 1));
            while (menu.SelectedUseRole != clampedRole)
            {
                if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out selecting item target role {clampedRole}.");
                await tapKey(menu.SelectedUseRole < clampedRole ? Key.Down : Key.Up);
            }
            await tapKey(Key.Enter);
            // Non-dialogue item scripts (e.g. healing) complete within the same frame and return to ItemTargets/Items.
            await awaitFrame();
        }

        int ticks = 0;
        while (menu.Mode == ExplorationMenuMode.ItemScript)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out running ItemScript for {objectId}.");
            var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
            if (snap.DialogueActive && (snap.DialoguePhase == "WaitingForAdvance" || (ticks & 7) == 0))
                await tapKey(Key.Enter);
            else
                await awaitFrame();
            ticks++;
        }
        await CloseMenuAsync(stepDeadline);
    }

    private async Task EquipItemViaMenuAsync(int objectId, int targetPartyIndex, ulong stepDeadline)
    {
        await OpenMenuPageAsync(ExplorationMenuPage.Equipment, stepDeadline);
        var menu = main.Menu!;
        while (menu.Mode != ExplorationMenuMode.EquipItems)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out entering EquipItems menu.");
            await awaitFrame();
        }

        var rows = menu.EquipItemsView();
        int targetRow = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].ObjectId == objectId) { targetRow = i; break; }
        }
        if (targetRow < 0)
            throw new InvalidOperationException($"Equip item objectId={objectId} not found in ExplorationMenu EquipItemsView.");

        while (menu.SelectedEquipItem != targetRow)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out selecting equip item {objectId} (row {targetRow}, current {menu.SelectedEquipItem}).");
            await tapKey(menu.SelectedEquipItem < targetRow ? Key.Down : Key.Up);
        }

        await tapKey(Key.Enter);
        while (menu.Mode == ExplorationMenuMode.EquipItems)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out confirming equip item {objectId}.");
            await awaitFrame();
        }
        if (menu.Mode == ExplorationMenuMode.EquipRoles)
        {
            int clampedRole = Math.Clamp(targetPartyIndex, 0, Math.Max(0, menu.Party.Count - 1));
            while (menu.SelectedEquipRole != clampedRole)
            {
                if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out selecting equip role slot {clampedRole}.");
                await tapKey(menu.SelectedEquipRole < clampedRole ? Key.Down : Key.Up);
            }
            await tapKey(Key.Enter);
            // If equipping displaced an older item onto EquipSelection, leave EquipRoles cleanly.
            ulong settleDeadline = Math.Min(stepDeadline, Time.GetTicksMsec() + 500);
            while (menu.Mode == ExplorationMenuMode.EquipRoles && Time.GetTicksMsec() < settleDeadline)
                await awaitFrame();
        }
        await CloseMenuAsync(stepDeadline);
    }

    private string ResolveCheckpointDir(string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.IsPathRooted(overrideDir) ? overrideDir : Path.GetFullPath(Path.Combine(artifactsDir, overrideDir));
        if (!string.IsNullOrWhiteSpace(defaultCheckpointDir))
            return Path.IsPathRooted(defaultCheckpointDir) ? defaultCheckpointDir : Path.GetFullPath(Path.Combine(artifactsDir, defaultCheckpointDir));
        string envDir = OS.GetEnvironment("PAL_E2E_CHECKPOINT_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            return Path.GetFullPath(envDir);
        return Path.Combine(artifactsDir, "checkpoints");
    }

    private static Key ParseKeyOrDefault(string? raw, Key fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return raw.Trim().ToLowerInvariant() switch
        {
            "enter" or "return" or "confirm" => Key.Enter,
            "escape" or "esc" or "cancel" => Key.Escape,
            "space" => Key.Space,
            "up" or "w" => Key.Up,
            "down" or "s" => Key.Down,
            "left" or "a" => Key.Left,
            "right" or "d" => Key.Right,
            _ => fallback
        };
    }
}
