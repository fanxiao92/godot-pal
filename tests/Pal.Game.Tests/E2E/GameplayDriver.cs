using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GdUnit4;
using Godot;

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
        string commitSha)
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
                ? action.Kind
                : $"{action.Kind}:{action.Key}";
            recentActions.Enqueue(desc);
            while (recentActions.Count > 10) recentActions.Dequeue();

            lastFrameRel = await ExecuteActionAsync(action, scenarioName, segmentName, deadline);
        }

        string tracePath = Path.Combine(artifactsDir, "replay-traces", $"{scenarioName}-{segmentName}.trace.json");
        trace.Save(tracePath);
        return trace;
    }

    private async Task<string?> ExecuteActionAsync(
        PlaytestAction action,
        string scenarioName,
        string segmentName,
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
                    ulong endMs = Math.Min(stepDeadline, Time.GetTicksMsec() + (ulong)Math.Max(50, action.HoldMs));
                    while (Time.GetTicksMsec() < endMs)
                        await awaitFrame();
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
                        return null;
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
                        return null;
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException($"GameplayDriver advance_dialogue timed out: {diag}");
                    if (snap.DialogueActive && (snap.DialoguePhase == "WaitingForAdvance" || (ticks & 7) == 0))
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
                        return null;
                    if (Time.GetTicksMsec() > stepDeadline)
                        throw new TimeoutException("GameplayDriver world_confirm timed out waiting for confirm dialog to close.");
                    if (snap.WorldConfirmSelectionIsYes != action.ConfirmYes)
                        await tapKey(Key.Down);
                    else
                        await tapKey(Key.Enter);
                }
            }
            case "world_battle_rounds":
            {
                int rounds = 0;
                string cond = string.IsNullOrWhiteSpace(action.Condition) ? "worldBattle.active == false" : action.Condition!;
                while (true)
                {
                    var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (snap.Evaluate(cond, out var diag))
                        return null;
                    if (Time.GetTicksMsec() > stepDeadline || rounds > action.MaxRounds)
                        throw new TimeoutException($"GameplayDriver world_battle_rounds stopped (rounds={rounds}): {diag}");
                    if (snap.DialogueActive && snap.DialoguePhase == "WaitingForAdvance")
                        await tapKey(Key.Enter);
                    else if (snap.WorldBattleMode is "AttackMenu" or "TargetMenu" or "Settlement")
                    {
                        await tapKey(Key.Enter);
                        rounds++;
                    }
                    else
                        await awaitFrame();
                }
            }
            case "assert":
            {
                if (!string.IsNullOrWhiteSpace(action.Condition))
                {
                    var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
                    if (!snap.Evaluate(action.Condition, out var diag))
                        throw new InvalidOperationException($"GameplayDriver assertion failed: {diag}");
                }
                return null;
            }
            case "capture":
            {
                await awaitFrame();
                var viewport = main.GetViewport();
                var img = viewport?.GetTexture()?.GetImage();
                if (img is null)
                    throw new InvalidDataException("GameplayDriver capture returned null image.");
                if (img.GetWidth() != L3PixelInspector.ExpectedWidth || img.GetHeight() != L3PixelInspector.ExpectedHeight)
                    img.Resize(L3PixelInspector.ExpectedWidth, L3PixelInspector.ExpectedHeight, Image.Interpolation.Nearest);
                string frameName = string.IsNullOrWhiteSpace(action.FrameName) ? $"driver-{getUpdates()}" : action.FrameName!;
                var cmp = GoldenComparator.CompareOrUpdate(
                    img, scenarioName, "1", frameName, 1.0, artifactsDir, goldenDir, updateGolden, commitSha,
                    allowBlackFrame: action.AllowBlackFrame, requireGolden: false);
                if (cmp.Status == "failed")
                    throw new InvalidOperationException($"GameplayDriver L3 capture failed: {cmp.Error}");
                var snap = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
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
                        ExpectedGoal = action.Note ?? segmentName,
                        PixelMetrics = cmp.PixelMetrics,
                        L2VisibilityInvariants = snap.ValidateUiVisibilityInvariants().ToList(),
                        RecentActions = recentActions.ToList(),
                        Probe = snap
                    });
                return cmp.ActualPath;
            }
            default:
                await awaitFrame();
                return null;
        }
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
