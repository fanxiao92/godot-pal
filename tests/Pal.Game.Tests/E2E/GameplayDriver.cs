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
public sealed partial class GameplayDriver
{
    internal UiQaPlan? UiQa { get; init; }
    private readonly Main main;
    private readonly PlaytestRunBudget runBudget;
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
        PlaytestRunBudget runBudget,
        double defaultTolerancePercent = 1.0,
        bool defaultRequireGolden = false,
        string? defaultSaveNamespace = null,
        string? defaultCheckpointDir = null,
        ScenarioRunResult? scenarioResult = null,
        Func<ulong, Task<Image>>? capturePostDrawAsync = null)
    {
        this.main = main ?? throw new ArgumentNullException(nameof(main));
        this.runBudget = runBudget ?? throw new ArgumentNullException(nameof(runBudget));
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
            runBudget.ObserveMain(main, artifactsDir, Time.GetTicksMsec());
            runBudget.Check(Time.GetTicksMsec());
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
        ulong stepStartedAt = Time.GetTicksMsec();
        ulong excludedAtStepStart = runBudget.ExcludedBattleTime(stepStartedAt);
        ulong stepDeadline = Math.Min(deadline, stepStartedAt + (ulong)Math.Max(200, action.TimeoutMs));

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
            case "battle_attack_rounds":
            case "world_battle_rounds":
            {
                string cond = string.IsNullOrWhiteSpace(action.Condition)
                    ? kind == "battle_attack_rounds" ? "battle.active == false" : "worldBattle.active == false"
                    : action.Condition!;
                await RunSolvedBattlesAsync(action, deadline, cond);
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
                await WalkToAsync(action, stepDeadline, deadline, excludedAtStepStart);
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
            case "menu_cast_magic":
            {
                if (action.ObjectId is not int magicObjId || magicObjId <= 0)
                    throw new InvalidDataException("menu_cast_magic requires a positive objectId.");
                await CastMagicViaMenuAsync(magicObjId, action.TargetSlot, stepDeadline);
                scenarioResult?.Assertions.Add($"[menu_cast_magic] objectId={magicObjId} roleSlot={action.TargetSlot}");
                return null;
            }
            case "ui_select_item" when UiQa is not null && action.ObjectId is int item:
                await SelectUseItemAsync(item, stepDeadline);
                return null;
            case "ui_open_equipment" when UiQa is not null:
                await OpenMenuPageAsync(ExplorationMenuPage.Equipment, stepDeadline);
                return null;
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
                if (!action.AllowBlackFrame)
                {
                    while (main.ActiveWorldTransition is { Spec.Kind: Pal.Core.State.ScreenTransitionKind.FadeIn } && Time.GetTicksMsec() < stepDeadline)
                        await awaitFrame();
                }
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
                cmp.Verification = E2EVerificationOrigin.Capture(main, segmentName);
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
                UiQa?.Observe(main, snap, img, cmp, goldenDir);

                DiagnosticBundleWriter.AppendCheckpoint(
                    artifactsDir,
                    scenarioName,
                    commitSha,
                    new DiagnosticCheckpointEntry
                    {
                        Verification = cmp.Verification,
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

    private async Task WalkToAsync(PlaytestAction action, ulong stepDeadline, ulong deadline, ulong excludedAtStepStart)
    {
        ulong originalStepDeadline = stepDeadline;
        Key? heldKey = null;
        bool SmoothStepInFlight() => main.Dynamic is { MovementMode: ExplorationMovementMode.Smooth, IsStepping: true };

        // Landing can start another step in the very same update. Release at takeoff,
        // even when the frame await resumes after more than one production update.
        void ReleaseAtTakeoff()
        {
            if (heldKey is not Key key || !SmoothStepInFlight()) return;
            sendKey(key, false);
            heldKey = null;
        }

        main.UpdateCompleted += ReleaseAtTakeoff;
        try
        {
            while (true)
            {
                CheckBattleDeadline(deadline);
                ulong excluded = runBudget.ExcludedBattleTime(Time.GetTicksMsec()) - excludedAtStepStart;
                stepDeadline = Math.Min(deadline, checked(originalStepDeadline + excluded));
                var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                bool interrupted = snap.DialogueActive || snap.WorldEnteringScene || snap.DynamicTriggerActive
                    || snap.WorldBattleActive || snap.BattleActive || snap.ShopActive || snap.WorldConfirmActive
                    || (snap.DynamicPhase is not null && snap.DynamicPhase != "Exploring");
                bool inFlight = SmoothStepInFlight();
                if ((!inFlight || interrupted) && !string.IsNullOrWhiteSpace(action.Condition) && snap.Evaluate(action.Condition, out var cDiag))
                {
                    if (heldKey is Key hk) { sendKey(hk, false); heldKey = null; }
                    scenarioResult?.Assertions.Add($"[walk_to] {cDiag}");
                    return;
                }

                // Pause walking automatically if a trigger/dialogue/scene transition/Returning phase interrupted us
                if (interrupted)
                {
                    if (heldKey is Key hk) { sendKey(hk, false); heldKey = null; await awaitFrame(); continue; }
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver walk_to({action.TargetX},{action.TargetY}) interrupted by active event/transition at ({snap.LeaderX},{snap.LeaderY}) [scene={snap.WorldSceneId}, dlg={snap.DialogueActive}, enter={snap.WorldEnteringScene}, trig={snap.DynamicTriggerActive}, wBattle={snap.WorldBattleActive}, battle={snap.BattleActive}, shop={snap.ShopActive}, confirm={snap.WorldConfirmActive}, phase={snap.DynamicPhase}].");
                    if ((snap.WorldBattleActive || snap.BattleActive)
                        && (action.Condition is null || (!action.Condition.Contains("worldBattle.active", StringComparison.Ordinal)
                            && !action.Condition.Contains("battle.active", StringComparison.Ordinal))))
                    {
                        await RunSolvedBattlesAsync(action, deadline,
                            snap.WorldBattleActive ? "worldBattle.active == false" : "battle.active == false",
                            failFastOnUnexpectedLoss: true);
                    }
                    else
                    {
                        await awaitFrame();
                    }
                    continue;
                }

                if (inFlight)
                {
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver walk_to({action.TargetX},{action.TargetY}) waiting for landing at ({snap.LeaderX},{snap.LeaderY}).");
                    await awaitFrame();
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
                // A smooth turn can land on a passable object's search tile without matching its raw coordinates.
                // Only stop for a current-tile search that would actually select the requested object.
                bool canSearchHere = action.InteractOnArrival
                    && main.Dynamic is { MovementMode: ExplorationMovementMode.Smooth } session
                    && SameSearchTile(curX, curY, targetX, targetY)
                    && rules?.FindSearchTarget(session.World.Leader) is { SampleIndex: 0 } match
                    && (action.ObjectId is not > 0 || match.ObjectId == action.ObjectId);
                var plan = PlanIsometricStep(rules, curX, curY, targetX, targetY, action.InteractOnArrival,
                    canSearchHere, requireExactTarget: !action.InteractOnArrival && hasCondition);
                if (plan.Arrived)
                {
                    if (heldKey is Key hk) { sendKey(hk, false); heldKey = null; await awaitFrame(); }
                    if (action.InteractOnArrival)
                    {
                        if (plan.FaceDir is int faceDir && snap.LeaderDirection != faceDir)
                        {
                            Key fk = DirectionToKey(faceDir);
                            heldKey = fk;
                            sendKey(fk, true);
                            ulong turnDeadline = Math.Min(stepDeadline, Time.GetTicksMsec() + 1000);
                            while (Time.GetTicksMsec() < turnDeadline)
                            {
                                await awaitFrame();
                                var turned = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                                if (heldKey is null || turned.LeaderDirection == faceDir)
                                    break;
                            }
                            // Turning towards a passable object can itself start a smooth step.
                            if (heldKey is null) continue;
                            sendKey(fk, false);
                            heldKey = null;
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
                    if (heldKey is Key oldKey)
                    {
                        sendKey(oldKey, false);
                        heldKey = null;
                        await awaitFrame();
                        // Replan from the completed update instead of sending a stale direction.
                        continue;
                    }
                    heldKey = desiredKey;
                    sendKey(desiredKey, true);
                }
                await awaitFrame();
            }
        }
        finally
        {
            main.UpdateCompleted -= ReleaseAtTakeoff;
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
        bool canSearchHere,
        bool requireExactTarget = false)
    {
        if (interactOnArrival)
        {
            // Check if already standing on target or directly adjacent facing target
            if (startX == targetX && startY == targetY)
                return (true, 0, null, "arrived-exact");
            if (canSearchHere)
                return (true, 0, null, "arrived-search-tile");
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
            List<(int X, int Y, int Threshold)>? avoidTriggers = null;
            foreach (var obj in rules.Objects)
            {
                // Auto-trigger teleporters/warps (State == 1, TriggerMode >= 4) that are NOT our walk_to target.
                if (obj.State == 1 && obj.TriggerMode >= 4
                    && (Math.Abs(obj.X - targetX) > 32 || Math.Abs(obj.Y - targetY) > 24))
                {
                    int threshold = (obj.TriggerMode - 4) * 32 + 16;
                    avoidTriggers ??= new List<(int X, int Y, int Threshold)>();
                    avoidTriggers.Add((obj.X, obj.Y, threshold));
                }
            }

            static bool HitsAvoidTrigger(int x, int y, List<(int X, int Y, int Threshold)>? triggers)
            {
                if (triggers is null) return false;
                for (int i = 0; i < triggers.Count; i++)
                {
                    var (ox, oy, th) = triggers[i];
                    if (Math.Abs(x - ox) + Math.Abs(y - oy) * 2 < th)
                        return true;
                }
                return false;
            }

            int startPass = avoidTriggers is not null ? 0 : 1;
            for (int pass = startPass; pass < 4; pass++)
            {
                bool checkObjects = pass < 2;
                bool avoidAutoTriggers = pass is 0 or 2;
                // Isometric BFS on 16x8 diamond grid:
                // pass 0: full collision + avoid non-target auto-triggers
                // pass 1: full collision (never walk into blocking NPCs in towns just to dodge nearby door triggers)
                // pass 2: static map (route through corridor-blocking enemies) + avoid non-target auto-triggers
                // pass 3: static map only
                var queue = new Queue<(int X, int Y, int FirstDir)>();
                var visited = new HashSet<(int X, int Y)> { (startX, startY) };
                int openStartDirs = 0;
                for (int d = 0; d < 4; d++)
                {
                    (int nx, int ny) = StepDelta(startX, startY, d);
                    if (!rules.IsBlocked(nx, ny, checkObjects: checkObjects)
                        && (!avoidAutoTriggers || !HitsAvoidTrigger(nx, ny, avoidTriggers))
                        && visited.Add((nx, ny)))
                    {
                        queue.Enqueue((nx, ny, d));
                        openStartDirs++;
                    }
                }

                int? secondaryFallbackFirstDir = null;
                int? secondaryAlreadyHereDir = interactOnArrival ? FindSecondaryFacingDir(startX, startY, targetX, targetY) : null;
                int expanded = 0;
                int bestX = startX, bestY = startY;
                int? bestFirstDir = null;
                long bestDistSq = (long)(targetX - startX) * (targetX - startX) + (long)(targetY - startY) * (targetY - startY);
                bool allowAdjacentWhenTargetBlocked = requireExactTarget && rules.IsBlocked(targetX, targetY, checkObjects: checkObjects);
                string tag = pass switch { 0 => "-safe", 1 => "", 2 => "-safe-static", _ => "-static" };
                while (queue.Count > 0 && expanded < 16384)
                {
                    var (cx, cy, firstDir) = queue.Dequeue();
                    expanded++;
                    long dSq = (long)(targetX - cx) * (targetX - cx) + (long)(targetY - cy) * (targetY - cy);
                    if (dSq < bestDistSq) { bestDistSq = dSq; bestX = cx; bestY = cy; bestFirstDir = firstDir; }
                    if (interactOnArrival)
                    {
                        if (SameSearchTile(cx, cy, targetX, targetY))
                            return (false, firstDir, null, $"ok{tag} exp={expanded}");
                        if (FindAdjacentFacingDir(cx, cy, targetX, targetY) is not null)
                            return (false, firstDir, null, $"ok-adj{tag} exp={expanded}");
                        secondaryFallbackFirstDir ??= FindSecondaryFacingDir(cx, cy, targetX, targetY) is not null ? firstDir : null;
                    }
                    else if (cx == targetX && cy == targetY)
                    {
                        return (false, firstDir, null, $"ok{tag} exp={expanded}");
                    }
                    else if ((!requireExactTarget || allowAdjacentWhenTargetBlocked)
                             && Math.Abs(targetX - cx) <= 16 && Math.Abs(targetY - cy) <= 8)
                    {
                        return (false, firstDir, null, $"ok-near{tag} exp={expanded}");
                    }

                    for (int d = 0; d < 4; d++)
                    {
                        (int nx, int ny) = StepDelta(cx, cy, d);
                        if (!visited.Add((nx, ny))) continue;
                        if (rules.IsBlocked(nx, ny, checkObjects: checkObjects)) continue;
                        if (avoidAutoTriggers && HitsAvoidTrigger(nx, ny, avoidTriggers)) continue;
                        queue.Enqueue((nx, ny, firstDir));
                    }
                }

                if (interactOnArrival)
                {
                    if (secondaryAlreadyHereDir is int sd)
                        return (true, sd, sd, $"arrived-sec{tag}");
                    if (secondaryFallbackFirstDir is int sfd)
                        return (false, sfd, null, $"ok-sec{tag} exp={expanded}");
                }
                if (pass == 3)
                {
                    if (bestFirstDir is int bfd)
                        return (false, bfd, null, $"best-approach{tag} exp={expanded} best=({bestX},{bestY})");
                    bfsDiag = $"fail exp={expanded} open={openStartDirs} tgtBlk={rules.IsBlocked(targetX, targetY)} curBlk={rules.IsBlocked(startX, startY)} best=({bestX},{bestY})";
                }
            }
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

    private async Task SelectGridObjectAsync(ExplorationMenuSession menu, (int ObjectId, bool Enabled)[] rows,
        int objectId, ulong stepDeadline)
    {
        int target = Array.FindIndex(rows, row => row.ObjectId == objectId && row.Enabled);
        if (target < 0)
            throw new InvalidOperationException($"Object {objectId} is missing or disabled in {menu.Mode}.");
        while (true)
        {
            int current = menu.Mode == ExplorationMenuMode.MagicList
                ? Array.FindIndex(rows, row => row.ObjectId == menu.SelectedMagic)
                : menu.SelectedEquipItem;
            if (current == target) return;
            if (current < 0 || Time.GetTicksMsec() > stepDeadline)
                throw new TimeoutException($"Cannot select {objectId} in {menu.Mode} (target {target}, current {current}).");
            int delta = target - current;
            await tapKey(Math.Abs(delta) >= ExplorationMenuSession.GridColumns
                ? (delta > 0 ? Key.Down : Key.Up)
                : (delta > 0 ? Key.Right : Key.Left));
        }
    }

    private async Task SelectUseItemAsync(int objectId, ulong stepDeadline)
    {
        await OpenMenuPageAsync(ExplorationMenuPage.Items, stepDeadline);
        var menu = main.Menu!;
        while (menu.Mode != ExplorationMenuMode.Items)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out entering Items menu.");
            await awaitFrame();
        }

        await SelectGridObjectAsync(menu, menu.ItemsView().Select(r => (r.ObjectId, r.Enabled)).ToArray(), objectId, stepDeadline);
    }

    private async Task UseItemViaMenuAsync(int objectId, int targetPartyIndex, ulong stepDeadline)
    {
        await SelectUseItemAsync(objectId, stepDeadline);
        var menu = main.Menu!;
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

    private async Task CastMagicViaMenuAsync(int objectId, int targetPartyIndex, ulong stepDeadline)
    {
        await OpenMenuPageAsync(ExplorationMenuPage.Magic, stepDeadline);
        var menu = main.Menu!;
        while (menu.Mode is not (ExplorationMenuMode.MagicCasters or ExplorationMenuMode.MagicList))
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out entering Magic menu.");
            await awaitFrame();
        }
        if (menu.Mode == ExplorationMenuMode.MagicCasters)
        {
            int casterIndex = Math.Clamp(targetPartyIndex, 0, Math.Max(0, menu.Party.Count - 1));
            while (menu.SelectedMagicCaster != casterIndex)
            {
                if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out selecting magic caster slot {casterIndex}.");
                await tapKey(menu.SelectedMagicCaster < casterIndex ? Key.Down : Key.Up);
            }
            await tapKey(Key.Enter);
            while (menu.Mode == ExplorationMenuMode.MagicCasters)
            {
                if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException("Timed out confirming magic caster.");
                await awaitFrame();
            }
        }

        await SelectGridObjectAsync(menu, menu.MagicListView().Select(r => (r.ObjectId, r.Enabled)).ToArray(), objectId, stepDeadline);

        await tapKey(Key.Enter);
        for (int f = 0; f < 6 && menu.Mode == ExplorationMenuMode.MagicList; f++)
            await awaitFrame();
        if (menu.Mode == ExplorationMenuMode.MagicTargets)
        {
            int clampedRole = Math.Clamp(targetPartyIndex, 0, Math.Max(0, menu.Party.Count - 1));
            while (menu.SelectedMagicTarget != clampedRole)
            {
                if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out selecting magic target role {clampedRole}.");
                await tapKey(menu.SelectedMagicTarget < clampedRole ? Key.Down : Key.Up);
            }
            await tapKey(Key.Enter);
            await awaitFrame();
        }

        int ticks = 0;
        while (menu.Mode is ExplorationMenuMode.MagicOnUse or ExplorationMenuMode.MagicOnSuccess)
        {
            if (Time.GetTicksMsec() > stepDeadline) throw new TimeoutException($"Timed out casting magic {objectId}.");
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

        await SelectGridObjectAsync(menu, menu.EquipItemsView().Select(r => (r.ObjectId, r.Enabled)).ToArray(), objectId, stepDeadline);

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
