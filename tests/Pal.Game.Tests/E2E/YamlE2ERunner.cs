using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using GdUnit4;
using Pal.Core.Battle;
using Pal.Core.Cutscene;
using Pal.Core.Dialogue;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Resources;

namespace Pal.Game.Tests.E2E;

public sealed class ScenarioRunResult
{
    public string Scenario { get; init; } = "";
    public string Version { get; init; } = "1";
    public int PhaseIndex { get; init; }
    public string Status { get; set; } = "passed";
    public string? Error { get; set; }
    public double DurationSec { get; set; }
    public bool ProbePassed { get; set; } = true;
    public bool L1Passed { get; set; } = true;
    public List<string> L1Anomalies { get; } = new();
    public long OrphanNodeCountAtEnd { get; set; }
    public List<string> Assertions { get; } = new();
    public List<FrameComparisonResult> Frames { get; } = new();
}

public static class YamlE2ERunner
{
    /// <summary>Placeholder token replaced by live <see cref="Main.SaveContentIdentity"/> (or an
    /// explicit negative-test override) when hydrating sparse <see cref="PlayerSaveV2"/> templates.</summary>
    public const string ActiveManifestSha256Placeholder = "__ACTIVE_MANIFEST_SHA256__";

    public static async Task<ScenarioRunResult> RunAsync(
        YamlScenarioDocument doc,
        int phaseIndex,
        string artifactsDir,
        string goldenDir,
        bool updateGolden,
        string commitSha)
    {
        GameProjectMount.EnsureMounted(includeRealAssets: true);
        if (DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("T3 E2E GPU runner requires a graphical renderer (DisplayServer is headless).");

        var sw = Stopwatch.StartNew();
        var result = new ScenarioRunResult
        {
            Scenario = doc.Name,
            Version = doc.Version,
            PhaseIndex = phaseIndex
        };

        ulong deadline = Time.GetTicksMsec() + (ulong)Math.Max(10, doc.TimeoutSeconds) * 1000UL;
        var sessions = doc.ResolveSessionsForPhase(phaseIndex);

        try
        {
            foreach (var session in sessions)
            {
                await RunSessionAsync(doc, session, deadline, artifactsDir, goldenDir, updateGolden, commitSha, result);
            }

            if (result.Frames.Any(f => f.Status == "failed"))
            {
                result.Status = "failed";
                var failed = result.Frames.First(f => f.Status == "failed");
                result.Error = $"{failed.FrameName}: {failed.Error}";
            }
        }
        catch (Exception ex)
        {
            result.Status = "failed";
            result.ProbePassed = false;
            result.Error = $"{ex.GetType().Name}: {ex.Message}";
            throw;
        }
        finally
        {
            sw.Stop();
            result.DurationSec = Math.Round(sw.Elapsed.TotalSeconds, 2);
            SaveScenarioResult(artifactsDir, doc.Name, phaseIndex, result);
            GoldenComparator.BuildContactSheet(artifactsDir);
        }

        if (result.Status != "passed")
            throw new InvalidOperationException($"Scenario '{doc.Name}' failed: {result.Error}");

        return result;
    }

    private static async Task RunSessionAsync(
        YamlScenarioDocument doc,
        YamlScenarioSession session,
        ulong deadline,
        string artifactsDir,
        string goldenDir,
        bool updateGolden,
        string commitSha,
        ScenarioRunResult result)
    {
        if (session.CleanupSaveBefore && !string.IsNullOrWhiteSpace(session.SaveNamespace))
            CleanupSaveNamespace(session.SaveNamespace);

        var effectiveArgs = ResolveSessionArgs(session.Args);
        var config = GameSceneConfiguration.FromArguments(effectiveArgs);
        var main = new Main();
        int updates = 0;
        int endingSignals = 0;
        PalStoryBattleView? activeBattleView = null;
        var failures = new List<string>();
        void OnFailed(string msg) => failures.Add(msg);
        void OnUpdateCompleted() => updates++;
        void OnEndingCompleted() => endingSignals++;
        main.Failed += OnFailed;
        main.UpdateCompleted += OnUpdateCompleted;
        main.EndingCompleted += OnEndingCompleted;
        main.StoryBattleViewFactory = () =>
        {
            activeBattleView = new PalStoryBattleView();
            return activeBattleView;
        };
        main.Configure(config);

        var window = ((SceneTree)Engine.GetMainLoop()).Root;
        var origMinSize = window.MinSize;
        var origSize = window.Size;
        var origFocus = window.GuiGetFocusOwner();
        var heldKeys = new HashSet<Key>();

        ISceneRunner? runner = null;
        try
        {
            var container = new Node();
            container.AddChild(main);
            runner = ISceneRunner.Load(container, autoFree: true);

            void AssertHealthy()
            {
                if (failures.Count > 0 || main.Failure is not null)
                {
                    string msg = $"Main failed in '{doc.Name}/{session.Name}': {main.Failure ?? failures[0]}";
                    result.L1Passed = false;
                    result.L1Anomalies.Add(msg);
                    throw new InvalidOperationException(msg);
                }
                if (main.WorldLoadFailureTerminal)
                {
                    string msg = $"WorldLoadFailureTerminal=true in '{doc.Name}/{session.Name}': {main.WorldLoadFailure ?? "unknown"}";
                    result.L1Passed = false;
                    result.L1Anomalies.Add(msg);
                    throw new InvalidOperationException(msg);
                }
                if (Time.GetTicksMsec() > deadline)
                    throw new TimeoutException($"Scenario '{doc.Name}/{session.Name}' exceeded liveness timeout ({doc.TimeoutSeconds}s).");
            }

            async Task AwaitFrame()
            {
                AssertHealthy();
                await runner.AwaitIdleFrame();
                AssertHealthy();
            }

            void SendKey(Key key, bool pressed)
            {
                if (pressed)
                {
                    runner.SimulateKeyPress(key);
                    heldKeys.Add(key);
                }
                else
                {
                    runner.SimulateKeyRelease(key);
                    heldKeys.Remove(key);
                }
            }

            async Task TapKey(Key key)
            {
                SendKey(key, true);
                await AwaitFrame();
                SendKey(key, false);
                await AwaitFrame();
            }

            if (doc.UsePolicyDriver)
            {
                var driver = new GameplayDriver(
                    main,
                    runner,
                    () => updates,
                    () => endingSignals,
                    AssertHealthy,
                    AwaitFrame,
                    TapKey,
                    SendKey,
                    artifactsDir,
                    goldenDir,
                    updateGolden,
                    commitSha,
                    defaultTolerancePercent: doc.TolerancePercent,
                    defaultRequireGolden: doc.RequireGolden,
                    defaultSaveNamespace: session.SaveNamespace,
                    defaultCheckpointDir: doc.CheckpointDir,
                    scenarioResult: result,
                    capturePostDrawAsync: dl => CaptureNextFramePostDrawAsync(main, runner, dl));
                var effectiveSteps = ApplyDevResumeSlice(doc.Name, session.Name, session.Steps, artifactsDir);
                var policy = new ScriptedYamlPolicy(doc.Name, effectiveSteps);
                await driver.RunPolicyAsync(
                    policy,
                    doc.Name,
                    session.Name,
                    doc.Description,
                    deadline,
                    maxSteps: Math.Max(1, effectiveSteps.Count + 4));
                return;
            }

            var recentActions = new Queue<string>();
            void RecordAction(string desc)
            {
                recentActions.Enqueue(desc);
                while (recentActions.Count > 10)
                    recentActions.Dequeue();
            }

            foreach (var step in session.Steps)
            {
                AssertHealthy();
                string action = (step.Action ?? "").Trim().ToLowerInvariant();
                RecordAction(string.IsNullOrWhiteSpace(step.Name) ? action : $"{action}:{step.Name}");
                switch (action)
                {
                    case "wait":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(100, step.TimeoutMs));
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (snap.Evaluate(step.Condition ?? "", out var diag))
                            {
                                result.Assertions.Add($"[wait] {diag}");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"Wait condition timed out after {step.TimeoutMs}ms: {diag}");
                            await AwaitFrame();
                        }
                        break;
                    }
                    case "key_tap":
                    {
                        Key key = ParseKey(step.Key);
                        int repeat = Math.Max(1, step.Repeat);
                        for (int i = 0; i < repeat; i++)
                            await TapKey(key);
                        break;
                    }
                    case "key_hold":
                    {
                        Key key = ParseKey(step.Key);
                        SendKey(key, true);
                        try
                        {
                            ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(100, step.TimeoutMs));
                            if (!string.IsNullOrWhiteSpace(step.Condition))
                            {
                                while (true)
                                {
                                    var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                                    if (snap.Evaluate(step.Condition, out var diag))
                                    {
                                        result.Assertions.Add($"[key_hold:{key}] {diag}");
                                        break;
                                    }
                                    if (Time.GetTicksMsec() > stepDeadline)
                                        throw new TimeoutException($"key_hold({key}) timed out: {diag}");
                                    await AwaitFrame();
                                }
                            }
                            else if (step.HoldUpdates > 0)
                            {
                                int targetUpdates = updates + step.HoldUpdates;
                                while (updates < targetUpdates)
                                {
                                    if (Time.GetTicksMsec() > stepDeadline)
                                        throw new TimeoutException($"key_hold({key}) timed out waiting for {step.HoldUpdates} updates.");
                                    await AwaitFrame();
                                }
                            }
                            else
                            {
                                ulong endMs = Time.GetTicksMsec() + (ulong)Math.Max(100, step.HoldMs);
                                while (Time.GetTicksMsec() < endMs)
                                    await AwaitFrame();
                            }
                        }
                        finally
                        {
                            SendKey(key, false);
                            await AwaitFrame();
                        }
                        break;
                    }
                    case "advance_dialogue":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(500, step.TimeoutMs));
                        int ticks = 0;
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (snap.Evaluate(step.Condition ?? "dialogue.active == false", out var diag))
                            {
                                result.Assertions.Add($"[advance_dialogue] {diag}");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"advance_dialogue timed out: {diag}");
                            if (snap.DialogueActive && (snap.DialoguePhase == "WaitingForAdvance" || (ticks & 7) == 0))
                                await TapKey(Key.Enter);
                            else if (main.Dynamic?.Trigger?.PendingTransition?.Kind == "waitForAnyKey"
                                     || main.Dynamic?.PendingAutoTransition?.Kind == "waitForAnyKey")
                                await TapKey(Key.Enter);
                            else
                                await AwaitFrame();
                            ticks++;
                        }
                        break;
                    }
                    case "battle_attack_rounds":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(1000, step.TimeoutMs));
                        int rounds = 0;
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (snap.Evaluate(step.Condition ?? "battle.active == false", out var diag))
                            {
                                result.Assertions.Add($"[battle_attack_rounds] {diag}");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline || rounds > step.MaxRounds)
                                throw new TimeoutException($"battle_attack_rounds stopped (rounds={rounds}): {diag}");
                            if (snap.DialogueActive && snap.DialoguePhase == "WaitingForAdvance")
                                await TapKey(Key.Enter);
                            else if (snap.BattleMode is "AttackMenu" or "TargetMenu" or "Settlement")
                            {
                                await TapKey(Key.Enter);
                                rounds++;
                            }
                            else
                                await AwaitFrame();
                        }
                        break;
                    }
                    case "assert":
                    {
                        var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                        var checks = step.Assertions.Count > 0 ? step.Assertions : (string.IsNullOrWhiteSpace(step.Condition) ? new List<string>() : new List<string> { step.Condition });
                        foreach (var expr in checks)
                        {
                            bool ok = snap.Evaluate(expr, out var diag);
                            result.Assertions.Add($"[assert] {diag}");
                            if (!ok)
                            {
                                result.ProbePassed = false;
                                throw new InvalidOperationException($"Probe assertion failed: {diag}");
                            }
                        }
                        break;
                    }
                    case "probe_dump":
                    {
                        var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                        string probeDir = Path.Combine(artifactsDir, "probes", doc.Name);
                        Directory.CreateDirectory(probeDir);
                        string dumpName = string.IsNullOrWhiteSpace(step.Name) ? $"probe-{updates}" : step.Name;
                        File.WriteAllText(
                            Path.Combine(probeDir, dumpName + ".json"),
                            JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }) + "\n",
                            new UTF8Encoding(false));
                        break;
                    }
                    case "seed_save":
                    {
                        if (string.IsNullOrWhiteSpace(step.Template))
                            throw new InvalidDataException("seed_save requires a non-empty 'template' path.");
                        SeedSaveFromTemplate(
                            main,
                            step.Template,
                            step.Slot,
                            step.SaveNamespace ?? session.SaveNamespace,
                            step.ContentIdentity);
                        result.Assertions.Add($"[seed_save] template={step.Template} slot={step.Slot} identityOverride={!string.IsNullOrWhiteSpace(step.ContentIdentity)}");
                        await AwaitFrame();
                        break;
                    }
                    case "world_confirm":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(500, step.TimeoutMs));
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (!snap.WorldConfirmActive)
                            {
                                result.Assertions.Add($"[world_confirm] confirmed={step.ConfirmYes}");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"world_confirm timed out waiting for confirm dialog to close.");
                            if (snap.WorldConfirmSelectionIsYes != step.ConfirmYes)
                                await TapKey(Key.Down);
                            else
                                await TapKey(Key.Enter);
                        }
                        break;
                    }
                    case "shop_interact":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(500, step.TimeoutMs));
                        string shopOp = (step.ShopAction ?? "close").Trim().ToLowerInvariant();
                        if (shopOp == "buy")
                        {
                            for (int i = 0; i < Math.Max(0, step.ItemIndex); i++)
                                await TapKey(Key.Down);
                            await TapKey(Key.Enter); // enter BuyConfirm
                            await TapKey(Key.Down);  // cursor defaults to No -> move to Yes
                            await TapKey(Key.Enter); // confirm purchase
                        }
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (!snap.ShopActive)
                            {
                                result.Assertions.Add($"[shop_interact] op={shopOp} closed");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"shop_interact({shopOp}) timed out waiting for shop to close.");
                            await TapKey(Key.Escape);
                        }
                        break;
                    }
                    case "world_battle_rounds":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(1000, step.TimeoutMs));
                        int rounds = 0;
                        string cond = string.IsNullOrWhiteSpace(step.Condition) ? "worldBattle.active == false" : step.Condition!;
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (snap.Evaluate(cond, out var diag))
                            {
                                result.Assertions.Add($"[world_battle_rounds] {diag}");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline || rounds > step.MaxRounds)
                                throw new TimeoutException($"world_battle_rounds stopped (rounds={rounds}): {diag}");
                            if (snap.DialogueActive && snap.DialoguePhase == "WaitingForAdvance")
                                await TapKey(Key.Enter);
                            else if (snap.WorldBattleMode is "AttackMenu" or "TargetMenu" or "Settlement")
                            {
                                await TapKey(Key.Enter);
                                rounds++;
                            }
                            else
                                await AwaitFrame();
                        }
                        break;
                    }
                    case "skip_cutscene":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(500, step.TimeoutMs));
                        string cond = string.IsNullOrWhiteSpace(step.Condition)
                            ? "cutscene.videoPlaying == false && cutscene.rngPlaying == false"
                            : step.Condition!;
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (snap.Evaluate(cond, out var diag))
                            {
                                result.Assertions.Add($"[skip_cutscene] {diag}");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"skip_cutscene timed out: {diag}");
                            await TapKey(Key.Enter);
                        }
                        break;
                    }
                    case "walk_to":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(500, step.TimeoutMs));
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (!string.IsNullOrWhiteSpace(step.Condition) && snap.Evaluate(step.Condition, out var cDiag))
                            {
                                result.Assertions.Add($"[walk_to] {cDiag}");
                                break;
                            }
                            int dx = step.TargetX - (snap.LeaderX ?? step.TargetX);
                            int dy = step.TargetY - (snap.LeaderY ?? step.TargetY);
                            if (Math.Abs(dx) <= 16 && Math.Abs(dy) <= 16)
                            {
                                if (step.InteractOnArrival)
                                    await TapKey(Key.Enter);
                                result.Assertions.Add($"[walk_to] reached ({snap.LeaderX},{snap.LeaderY}) near ({step.TargetX},{step.TargetY})");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"walk_to({step.TargetX},{step.TargetY}) timed out at ({snap.LeaderX},{snap.LeaderY}).");
                            Key moveKey = Math.Abs(dx) >= Math.Abs(dy)
                                ? (dx > 0 ? Key.Right : Key.Left)
                                : (dy > 0 ? Key.Down : Key.Up);
                            SendKey(moveKey, true);
                            await AwaitFrame();
                            await AwaitFrame();
                            SendKey(moveKey, false);
                            await AwaitFrame();
                        }
                        break;
                    }
                    case "export_checkpoint":
                    {
                        string chkDir = ResolveCheckpointDir(artifactsDir, step.CheckpointDir);
                        string segName = string.IsNullOrWhiteSpace(step.CheckpointName) ? session.Name : step.CheckpointName!;
                        var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                        var meta = SegmentCheckpointStore.ExportFromLiveSlot(main, chkDir, segName, step.Slot, snap);
                        result.Assertions.Add($"[export_checkpoint] segment={segName} scene={meta.SceneId} sha256={meta.SaveSha256[..12]}");
                        break;
                    }
                    case "import_checkpoint":
                    {
                        string chkDir = ResolveCheckpointDir(artifactsDir, step.CheckpointDir);
                        if (string.IsNullOrWhiteSpace(step.CheckpointName))
                            throw new InvalidDataException("import_checkpoint requires checkpointName.");
                        var meta = SegmentCheckpointStore.ImportIntoSaveSlot(
                            main, chkDir, step.CheckpointName!, step.Slot, step.SaveNamespace ?? session.SaveNamespace);
                        result.Assertions.Add($"[import_checkpoint] segment={step.CheckpointName} slot={step.Slot} sha256={meta.SaveSha256[..12]}");
                        await AwaitFrame();
                        break;
                    }
                    case "capture":
                    {
                        string frameName = string.IsNullOrWhiteSpace(step.Name)
                            ? $"frame-{result.Frames.Count + 1:00}"
                            : step.Name;
                        int settle = Math.Max(0, step.SettleFrames);
                        for (int i = 0; i < settle; i++) await AwaitFrame();
                        var image = await CaptureNextFramePostDrawAsync(main, runner, deadline);
                        double tol = step.TolerancePercent ?? doc.TolerancePercent;
                        bool requireGolden = step.RequireGolden ?? doc.RequireGolden;
                        var cmp = GoldenComparator.CompareOrUpdate(
                            image, doc.Name, doc.Version, frameName, tol,
                            artifactsDir, goldenDir, updateGolden, commitSha,
                            allowBlackFrame: step.AllowBlackFrame,
                            requireGolden: requireGolden);
                        result.Frames.Add(cmp);
                        // Also dump probe state alongside capture for 1:1 traceability
                        var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                        string probeDir = Path.Combine(artifactsDir, "probes", doc.Name);
                        Directory.CreateDirectory(probeDir);
                        string probeFullPath = Path.Combine(probeDir, frameName + ".json");
                        File.WriteAllText(
                            probeFullPath,
                            JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }) + "\n",
                            new UTF8Encoding(false));
                        string probeRelPath = Path.GetRelativePath(artifactsDir, probeFullPath).Replace('\\', '/');
                        var l2Issues = snap.ValidateUiVisibilityInvariants().ToList();
                        DiagnosticBundleWriter.AppendCheckpoint(
                            artifactsDir,
                            doc.Name,
                            commitSha,
                            new DiagnosticCheckpointEntry
                            {
                                CheckpointId = $"{doc.Name}/{frameName}",
                                Scenario = doc.Name,
                                SegmentName = string.IsNullOrWhiteSpace(step.SegmentName) ? session.Name : step.SegmentName!,
                                FrameName = frameName,
                                TimestampUtc = DateTime.UtcNow.ToString("O"),
                                ScreenshotPath = cmp.ActualPath,
                                ProbePath = probeRelPath,
                                ExpectedGoal = step.ExpectedGoal ?? doc.Description,
                                PixelMetrics = cmp.PixelMetrics,
                                L2VisibilityInvariants = l2Issues,
                                RecentActions = recentActions.ToList(),
                                Probe = snap
                            });
                        if (l2Issues.Count > 0)
                        {
                            result.ProbePassed = false;
                            throw new InvalidOperationException($"L2 UI visibility invariant failed at '{frameName}': {string.Join("; ", l2Issues)}");
                        }
                        break;
                    }
                    case "set_wave":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("set_wave requires --world-manifest mode.");
                        world.SetScreenWave(step.Level, step.Progression);
                        await AwaitFrame();
                        break;
                    }
                    case "set_shake":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("set_shake requires --world-manifest mode.");
                        int times = step.Level > 0 ? Math.Max(1, step.Repeat) : 0;
                        world.SetScreenShake(times, step.Level);
                        await AwaitFrame();
                        break;
                    }
                    case "set_night_palette":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("set_night_palette requires --world-manifest mode.");
                        world.SetNightPalette(step.Night);
                        await AwaitFrame();
                        break;
                    }
                    case "apply_color_fade":
                    {
                        var comp = main.WorldCompositor ?? throw new InvalidOperationException("apply_color_fade requires --world-manifest Route C compositor.");
                        var currentRgb = comp.Palette.CopyActivePalette();
                        var spec = ScreenTransitionSpec.ColorFade(
                            (byte)Math.Clamp(step.ColorIndex, 0, 255),
                            delay: 1,
                            fromColor: false,
                            paletteId: main.WorldAppliedPaletteId,
                            nightPalette: main.WorldAppliedNightPalette);
                        var fadeSession = ScreenTransitionSession.Start(spec, currentRgb, currentRgb);
                        int targetStep = step.Step >= 0 ? Math.Clamp(step.Step, 0, spec.StepCount) : spec.StepCount / 2;
                        fadeSession.Advance(targetStep * spec.StepIntervalMs);
                        comp.Palette.SetPalette(fadeSession.CurrentPalette);
                        await AwaitFrame();
                        break;
                    }
                    case "backup_screen":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("backup_screen requires --world-manifest mode.");
                        world.RequestScreenBackup();
                        await AwaitFrame();
                        // Ensure UpdateMode.Once GPU copy has rendered before subsequent steps mutate the scene.
                        await AwaitFrame();
                        break;
                    }
                    case "restore_screen":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("restore_screen requires --world-manifest mode.");
                        world.RequestScreenRestore();
                        await AwaitFrame();
                        break;
                    }
                    case "set_fade_step":
                    {
                        var comp = main.WorldCompositor ?? throw new InvalidOperationException("set_fade_step requires --world-manifest Route C compositor.");
                        comp.SetFadeStep(step.Step);
                        await AwaitFrame();
                        break;
                    }
                    case "audio_play_bgm":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("audio_play_bgm requires --world-manifest mode.");
                        world.Audio.PlayMusic(step.BgmId, step.Loop, step.FadeSeconds);
                        await AwaitFrame();
                        break;
                    }
                    case "audio_play_sfx":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("audio_play_sfx requires --world-manifest mode.");
                        world.Audio.PlaySound(step.SfxId);
                        await AwaitFrame();
                        break;
                    }
                    case "audio_stop_bgm":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("audio_stop_bgm requires --world-manifest mode.");
                        world.Audio.PlayMusic(0, false, 0.0);
                        await AwaitFrame();
                        break;
                    }
                    case "play_rng":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("play_rng requires --world-manifest mode.");
                        var player = main.WorldCutscenePlayer ?? throw new InvalidOperationException("play_rng requires PalCutscenePlayer.");
                        var spec = new RngPlaybackSpec(step.RngId, step.StartFrame, step.EndFrame, Math.Max(1, step.SpeedFps), IsSkippable: true);
                        bool started = player.StartRngPlayback(spec, world.CutsceneCanvas, needToFadeIn: false);
                        if (!started)
                            throw new InvalidOperationException($"play_rng failed to start RNG {step.RngId} from CutsceneManifest.");
                        int frameStepMs = Math.Max(16, 1000 / Math.Max(1, step.SpeedFps));
                        int maxSteps = Math.Max(1, step.Repeat);
                        for (int i = 0; i < maxSteps && player.IsRngPlaying; i++)
                        {
                            player.AdvanceRngPlayback(frameStepMs);
                            await AwaitFrame();
                        }
                        break;
                    }
                    case "rng_dialog_backup":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("rng_dialog_backup requires --world-manifest mode.");
                        world.CutsceneCanvas.Backup();
                        world.RequestScreenBackup();
                        await AwaitFrame();
                        break;
                    }
                    case "rng_restore_and_clear":
                    {
                        var world = main.Dynamic?.World ?? throw new InvalidOperationException("rng_restore_and_clear requires --world-manifest mode.");
                        var player = main.WorldCutscenePlayer ?? throw new InvalidOperationException("rng_restore_and_clear requires PalCutscenePlayer.");
                        world.CutsceneCanvas.Restore();
                        world.RequestScreenRestore();
                        world.RequestClearScreen();
                        player.PresentCanvas(world.CutsceneCanvas);
                        await AwaitFrame();
                        break;
                    }
                    case "trigger_ending":
                    {
                        if (!main.StartWorldEndingForHost(step.RngId))
                            throw new InvalidOperationException("trigger_ending failed to start 0x00A0 ending on --world-manifest host.");
                        await AwaitFrame();
                        break;
                    }
                    case "advance_ending":
                    {
                        ulong stepDeadline = Math.Min(deadline, Time.GetTicksMsec() + (ulong)Math.Max(1000, step.TimeoutMs));
                        int stepMs = Math.Max(16, step.StepMs);
                        string cond = string.IsNullOrWhiteSpace(step.Condition) ? "ending.completed == true" : step.Condition;
                        while (true)
                        {
                            var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                            if (snap.Evaluate(cond, out var diag))
                            {
                                result.Assertions.Add($"[advance_ending] {diag}");
                                break;
                            }
                            if (Time.GetTicksMsec() > stepDeadline)
                                throw new TimeoutException($"advance_ending timed out: {diag}");
                            bool pressAny = snap.EndingWaitingForKey && !cond.Contains("ending.waitingForKey", StringComparison.Ordinal);
                            main.StepWorldEndingForHost(stepMs, anyKeyPressed: pressAny);
                            await AwaitFrame();
                        }
                        break;
                    }
                    case "battle_demo_spell":
                    {
                        var battle = main.StoryBattle ?? throw new InvalidOperationException("battle_demo_spell requires active story battle.");
                        var view = activeBattleView ?? throw new InvalidOperationException("battle_demo_spell requires captured PalStoryBattleView.");
                        if (main.AudioHost is not null) view.AttachAudio(main.Dynamic?.World?.Audio);

                        int spriteFrameCount = 1;
                        if (!string.IsNullOrWhiteSpace(step.FireEffectUri))
                        {
                            var fireSprite = ResourceLoader.Load<PalSprite>(step.FireEffectUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
                                ?? throw new InvalidDataException($"Could not load FIRE PalSprite: {step.FireEffectUri}");
                            view.RegisterFireEffectSprite(step.EffectId, fireSprite);
                            spriteFrameCount = Math.Max(1, fireSprite.Frames.Count);
                        }
                        if (!string.IsNullOrWhiteSpace(step.SummonSpriteUri))
                        {
                            var summonSprite = ResourceLoader.Load<PalSprite>(step.SummonSpriteUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
                                ?? throw new InvalidDataException($"Could not load F.MKF summon PalSprite: {step.SummonSpriteUri}");
                            view.RegisterSummonSprite(step.SummonChunk, summonSprite);
                        }

                        var magicType = Enum.TryParse<BattleMagicType>(step.MagicType ?? "Normal", ignoreCase: true, out var parsedType)
                            ? parsedType : BattleMagicType.Normal;
                        var spec = new BattleMagicVisualSpec(
                            MagicObjectId: 300 + step.EffectId,
                            MagicNumber: Math.Max(1, step.EffectId),
                            Type: magicType,
                            Effect: step.EffectId,
                            XOffset: 0,
                            YOffset: 0,
                            LayerOffset: (short)step.LayerOffset,
                            SummonEffect: step.SummonChunk >= 10 ? step.SummonChunk - 10 : 0,
                            Speed: 2,
                            KeepEffect: step.KeepEffect ? 0xFFFF : 0,
                            FireDelay: 0,
                            EffectTimes: (short)(magicType == BattleMagicType.Summon ? 4 : 0),
                            Shake: step.Shake,
                            Wave: step.Wave,
                            SoundId: (short)step.SfxId);

                        var combat = battle.Current.Combat;
                        var playerPos = Enumerable.Range(0, combat.Players.Count)
                            .Select(i => new Vector2(210 - i * 32, 165 - i * 16)).ToArray();
                        var enemyPos = Enumerable.Range(0, combat.Enemies.Count)
                            .Select(i => new Vector2(88 + i * 48, 108 + i * 12)).ToArray();
                        var idle = Enumerable.Range(0, combat.Enemies.Count)
                            .Select(_ => new StoryEnemyIdleState(0, 0)).ToArray();

                        uint t = 1000u;
                        var spellDriver = new StoryBattleSpellPresentation(
                            spec, step.CasterIsPlayer, step.TargetSlot, spriteFrameCount, playerPos, enemyPos, startedAtMs: t);
                        int advanceSteps = step.Step < 0 ? Math.Max(0, spec.ComputeTotalFrames(spriteFrameCount) - 1) : step.Step;
                        main.SetProcess(false);
                        if (advanceSteps > 0)
                        {
                            // Present frame 0 first so wSound triggers on frame 0
                            view.Present(combat, StoryBattlePresentation.Feedback, idle, spellPresentation: spellDriver.Current, wavePhase: 4);
                            for (int i = 0; i < advanceSteps && !spellDriver.IsCompleted; i++)
                            {
                                t += 70u;
                                spellDriver.Advance(t);
                            }
                        }
                        view.Present(combat, StoryBattlePresentation.Feedback, idle, spellPresentation: spellDriver.Current, wavePhase: 4);
                        await AwaitFrame();
                        break;
                    }
                    case "battle_demo_0x0092":
                    {
                        var battle = main.StoryBattle ?? throw new InvalidOperationException("battle_demo_0x0092 requires active story battle.");
                        var view = activeBattleView ?? throw new InvalidOperationException("battle_demo_0x0092 requires captured PalStoryBattleView.");
                        var combat = battle.Current.Combat;
                        var idle = Enumerable.Range(0, combat.Enemies.Count)
                            .Select(_ => new StoryEnemyIdleState(0, 0)).ToArray();

                        var castSpec = new BattleMagicCastSegmentSpec(
                            PartyIndex: 0,
                            RoleId: 0,
                            IncludePreMagicAnim: true,
                            PreMagicFrames: BattleMagicCastSegmentSpec.CanonicalPreMagicFrames,
                            PreMagicSoundId: step.SfxId,
                            PostPreMagicPlayerFrame: BattleMagicCastSegmentSpec.CanonicalPostPreMagicFrame,
                            PartyColorShiftSteps: BattleMagicCastSegmentSpec.CanonicalColorShiftSteps,
                            RequiresBackupScreen: true,
                            RequiresUpdateFighters: true,
                            FadeOuterPasses: BattleSpellFrameClock.BattleFadeOuterPasses,
                            FadeInterleavePhases: BattleSpellFrameClock.BattleFadeInterleavePhases,
                            FadeStepMs: BattleSpellFrameClock.BattleFadeStepMs);
                        uint t = 5000u;
                        var castDriver = new StoryBattleMagicCastDriver(Guid.NewGuid(), castSpec, combat.Players.Count, startedAtMs: t);
                        int advanceSteps = Math.Max(0, step.Step);
                        for (int i = 0; i < advanceSteps && !castDriver.IsCompleted; i++)
                        {
                            t += 40u;
                            castDriver.Advance(t);
                        }
                        main.SetProcess(false);
                        view.Present(combat, StoryBattlePresentation.HookDialogue, idle, castSegmentPresentation: castDriver.Current);
                        await AwaitFrame();
                        break;
                    }
                    case "battle_clear_spell":
                    {
                        var battle = main.StoryBattle ?? throw new InvalidOperationException("battle_clear_spell requires active story battle.");
                        var view = activeBattleView ?? throw new InvalidOperationException("battle_clear_spell requires captured PalStoryBattleView.");
                        var combat = battle.Current.Combat;
                        var idle = Enumerable.Range(0, combat.Enemies.Count)
                            .Select(_ => new StoryEnemyIdleState(0, 0)).ToArray();
                        view.Present(combat, StoryBattlePresentation.AttackMenu, idle);
                        main.SetProcess(true);
                        await AwaitFrame();
                        break;
                    }
                    default:
                        throw new InvalidDataException($"Unknown YAML step action '{step.Action}'.");
                }
            }
        }
        finally
        {
            main.Failed -= OnFailed;
            main.UpdateCompleted -= OnUpdateCompleted;
            main.EndingCompleted -= OnEndingCompleted;
            if (runner is not null)
            {
                foreach (var key in heldKeys.ToArray())
                    runner.SimulateKeyRelease(key);
            }
            runner?.Dispose();
            if (GodotObject.IsInstanceValid(main)) main.Free();
            window.MinSize = origMinSize;
            window.Size = origSize;
            if (GodotObject.IsInstanceValid(origFocus)) origFocus!.GrabFocus();
            if (session.CleanupSaveAfter && !string.IsNullOrWhiteSpace(session.SaveNamespace))
                CleanupSaveNamespace(session.SaveNamespace);
        }
    }

    private static async Task<Image> CaptureNextFramePostDrawAsync(Main main, ISceneRunner runner, ulong deadline)
    {
        Image? captured = null;
        void OnPostDraw()
        {
            if (captured is not null) return;
            captured = main.GetViewport().GetTexture().GetImage();
        }
        RenderingServer.FramePostDraw += OnPostDraw;
        try
        {
            while (captured is null)
            {
                if (Time.GetTicksMsec() > deadline)
                    throw new TimeoutException("Timed out waiting for RenderingServer.FramePostDraw screenshot.");
                await runner.AwaitIdleFrame();
            }
            return captured;
        }
        finally
        {
            RenderingServer.FramePostDraw -= OnPostDraw;
        }
    }

    public static string ResolveTemplatePath(string templatePath)
    {
        if (string.IsNullOrWhiteSpace(templatePath))
            throw new ArgumentException("Template path cannot be empty.", nameof(templatePath));

        if (templatePath.StartsWith("res://", StringComparison.Ordinal))
            return Path.GetFullPath(ProjectSettings.GlobalizePath(templatePath));

        if (Path.IsPathRooted(templatePath))
            return Path.GetFullPath(templatePath);

        string e2eRoot = Path.Combine(ProjectSettings.GlobalizePath("res://"), "E2E");
        string candidate = Path.GetFullPath(Path.Combine(e2eRoot, templatePath));
        if (File.Exists(candidate))
            return candidate;

        string resCandidate = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), templatePath));
        if (File.Exists(resCandidate))
            return resCandidate;

        return candidate;
    }

    public static byte[] HydrateSaveTemplateBytes(string templatePath, string contentIdentity, int slot = 1)
    {
        if (string.IsNullOrWhiteSpace(contentIdentity))
            throw new InvalidDataException("seed_save requires a non-empty contentIdentity.");

        string resolvedPath = ResolveTemplatePath(templatePath);
        if (!File.Exists(resolvedPath))
            throw new FileNotFoundException($"seed_save template not found: '{templatePath}' (resolved: '{resolvedPath}').", resolvedPath);

        string rawJson = File.ReadAllText(resolvedPath, Encoding.UTF8);
        string hydratedJson = rawJson.Replace(ActiveManifestSha256Placeholder, contentIdentity, StringComparison.Ordinal);
        byte[] hydratedBytes = Encoding.UTF8.GetBytes(hydratedJson);

        // Strictly validate against PlayerSaveContract + PlayerSaveJson before publishing.
        PlayerSaveV2 decoded = PlayerSaveJson.Decode(hydratedBytes, contentIdentity);
        PlayerSaveV2 saveForSlot = decoded.SaveSlot == slot
            ? decoded
            : new PlayerSaveV2(
                decoded.FormatVersion,
                slot,
                decoded.SavedTimes,
                decoded.ContentIdentity,
                decoded.Roles,
                decoded.PartyRoleIds,
                decoded.Inventory,
                decoded.Cash,
                decoded.World);

        return PlayerSaveJson.EncodeToUtf8(saveForSlot);
    }

    public static PlayerSaveWriteResult SeedSaveFromTemplate(
        Main main,
        string templatePath,
        int slot = 1,
        string? saveNamespace = null,
        string? contentIdentityOverride = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        string targetIdentity = !string.IsNullOrWhiteSpace(contentIdentityOverride)
            ? contentIdentityOverride
            : (main.SaveContentIdentity
                ?? throw new InvalidOperationException("seed_save requires an active SaveContentIdentity on Main (or an explicit contentIdentity override)."));

        string effectiveNamespace = !string.IsNullOrWhiteSpace(saveNamespace)
            ? saveNamespace
            : (main.SaveStorage?.Root ?? PlayerSaveStorage.DefaultRoot);

        byte[] encodedBytes = HydrateSaveTemplateBytes(templatePath, targetIdentity, slot);
        var storage = new PlayerSaveStorage(effectiveNamespace);
        PlayerSaveWriteResult writeResult = storage.WriteSlot(slot, encodedBytes);
        if (!writeResult.Published)
            throw new IOException($"seed_save failed to write slot {slot} in '{effectiveNamespace}': {writeResult.Reason ?? "unknown"}.");

        return writeResult;
    }

    public static string[] ResolveSessionArgs(
        IReadOnlyList<string> sessionArgs,
        string? envAudioManifest = null,
        string? envCutsceneManifest = null,
        string? envVideoDirectory = null)
    {
        var merged = new List<string>(sessionArgs.Count + 6);
        merged.AddRange(sessionArgs);

        string audioManifest = envAudioManifest ?? OS.GetEnvironment("PAL_E2E_AUDIO_MANIFEST") ?? "";
        if (!string.IsNullOrWhiteSpace(audioManifest))
        {
            bool supportsAudioManifest = merged.Any(a =>
                a is "--world-manifest" or "--story-profile" or "--dynamic-profile");
            bool alreadyHasAudioManifest = merged.Any(a =>
                string.Equals(a, "--audio-manifest", StringComparison.Ordinal));
            if (supportsAudioManifest && !alreadyHasAudioManifest
                && (envAudioManifest is not null || ResourceLoader.Exists(audioManifest)))
            {
                merged.Add("--audio-manifest");
                merged.Add(audioManifest);
            }
        }

        bool isWorldMode = merged.Any(a => string.Equals(a, "--world-manifest", StringComparison.Ordinal));
        if (isWorldMode)
        {
            string cutsceneManifest = envCutsceneManifest ?? OS.GetEnvironment("PAL_E2E_CUTSCENE_MANIFEST") ?? "";
            if (!string.IsNullOrWhiteSpace(cutsceneManifest))
            {
                bool alreadyHasCutscene = merged.Any(a =>
                    string.Equals(a, "--cutscene-manifest", StringComparison.Ordinal));
                if (!alreadyHasCutscene
                    && (envCutsceneManifest is not null || ResourceLoader.Exists(cutsceneManifest)))
                {
                    merged.Add("--cutscene-manifest");
                    merged.Add(cutsceneManifest);
                }
            }

            string videoDir = envVideoDirectory ?? OS.GetEnvironment("PAL_E2E_VIDEO_DIRECTORY") ?? "";
            if (!string.IsNullOrWhiteSpace(videoDir))
            {
                bool alreadyHasVideoDir = merged.Any(a =>
                    string.Equals(a, "--video-directory", StringComparison.Ordinal));
                if (!alreadyHasVideoDir
                    && (envVideoDirectory is not null || DirAccess.DirExistsAbsolute(videoDir)))
                {
                    merged.Add("--video-directory");
                    merged.Add(videoDir);
                }
            }
        }

        return merged.ToArray();
    }

    private static Key ParseKey(string? name) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "enter" or "return" => Key.Enter,
        "escape" or "esc" => Key.Escape,
        "space" => Key.Space,
        "up" => Key.Up,
        "down" => Key.Down,
        "left" => Key.Left,
        "right" => Key.Right,
        "w" => Key.W,
        "a" => Key.A,
        "s" => Key.S,
        "d" => Key.D,
        "q" => Key.Q,
        _ => throw new ArgumentException($"Unsupported key name '{name}'.")
    };

    internal static List<YamlScenarioStep> ApplyDevResumeSlice(
        string scenarioName,
        string sessionName,
        List<YamlScenarioStep> steps,
        string artifactsDir,
        string? explicitResumeFrom = null)
    {
        for (int i = 0; i < steps.Count; i++)
            steps[i].SourceStepIndex = i;

        string resumeFrom = (explicitResumeFrom ?? OS.GetEnvironment("PAL_E2E_RESUME_FROM") ?? "").Trim();
        if (string.IsNullOrWhiteSpace(resumeFrom))
            return steps;

        string devDir = Path.Combine(artifactsDir, "dev-checkpoints");
        int startIndex = -1;
        int matchIdx = steps.FindIndex(s =>
            string.Equals(s.Action, "capture", StringComparison.OrdinalIgnoreCase)
            && string.Equals(s.Name, resumeFrom, StringComparison.OrdinalIgnoreCase));
        if (matchIdx >= 0)
        {
            startIndex = matchIdx + 1;
        }
        else
        {
            string metaPath = SegmentCheckpointStore.GetMetadataPath(devDir, resumeFrom);
            if (File.Exists(metaPath))
            {
                var meta = JsonSerializer.Deserialize<SegmentCheckpointMetadata>(File.ReadAllText(metaPath, Encoding.UTF8));
                if (meta?.ResumeStepIndex is int rsi && rsi >= 0 && rsi < steps.Count)
                    startIndex = rsi;
            }
        }
        if (startIndex < 0)
            throw new InvalidDataException($"PAL_E2E_RESUME_FROM='{resumeFrom}' was not found as a capture step or indexed dev-checkpoint (e.g. 'lastBattle') in '{scenarioName}/{sessionName}'.");

        var sliced = new List<YamlScenarioStep>
        {
            new() { Action = "import_checkpoint", CheckpointDir = devDir, CheckpointName = resumeFrom, Slot = 1 },
            new() { Action = "wait", Condition = "updates >= 1 && title.active == true && title.phase == IntroLogo", TimeoutMs = 25000 },
            new() { Action = "key_tap", Key = "Enter" },
            new() { Action = "wait", Condition = "title.phase == IntroTitleSplash", TimeoutMs = 10000 },
            new() { Action = "key_tap", Key = "Enter" },
            new() { Action = "wait", Condition = "title.phase == MainMenu && slot1.exists == true", TimeoutMs = 10000 },
            new() { Action = "key_tap", Key = "Down" },
            new() { Action = "wait", Condition = "title.selectedOption == LoadGame", TimeoutMs = 5000 },
            new() { Action = "key_tap", Key = "Enter" },
            new() { Action = "wait", Condition = "title.phase == LoadSlotSelect && title.selectedLoadSlot == 1", TimeoutMs = 5000 },
            new() { Action = "key_tap", Key = "Enter" },
            new() { Action = "wait", Condition = "title.phase == Playing && world.enteringScene == false && dynamic.phase == Exploring", TimeoutMs = 25000 },
        };
        for (int i = startIndex; i < steps.Count; i++)
            sliced.Add(steps[i]);
        return sliced;
    }

    private static string ResolveCheckpointDir(string artifactsDir, string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.IsPathRooted(overrideDir) ? overrideDir : Path.GetFullPath(Path.Combine(artifactsDir, overrideDir));
        string envDir = OS.GetEnvironment("PAL_E2E_CHECKPOINT_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            return Path.GetFullPath(envDir);
        return Path.Combine(artifactsDir, "checkpoints");
    }

    private static void SaveScenarioResult(string artifactsDir, string scenarioName, int phaseIndex, ScenarioRunResult result)
    {
        string dir = Path.Combine(artifactsDir, "e2e-results");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"{scenarioName}.phase{phaseIndex}.json");
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(file, json + "\n", new UTF8Encoding(false));
    }

    private static void CleanupSaveNamespace(string root)
    {
        if (!DirAccess.DirExistsAbsolute(root)) return;
        RemoveDirectoryRecursive(root);
        DirAccess.RemoveAbsolute(root);
    }

    private static void RemoveDirectoryRecursive(string directory)
    {
        var dir = DirAccess.Open(directory);
        if (dir is null) return;
        dir.ListDirBegin();
        string entry = dir.GetNext();
        while (entry.Length > 0)
        {
            if (entry is not "." and not "..")
            {
                string child = directory + "/" + entry;
                if (dir.CurrentIsDir()) RemoveDirectoryRecursive(child);
                else DirAccess.RemoveAbsolute(child);
            }
            entry = dir.GetNext();
        }
        dir.ListDirEnd();
    }
}
