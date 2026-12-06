using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Save;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.E2E;

/// <summary>
/// M12-4 (#378) controlled C1 subsegment ExternalPolicyBridge + offline ReplayTrace GPU verification.
/// Executed serially on local GPU via `./pal.ps1 test e2e --gpu --scope full --filter ...`.
/// </summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("E2E"), TestCategory("RealAssets")]
public class M12ControlledAiAndC1Tests
{
    [TestCase(Timeout = 180000)]
    public async Task M12_4_controlled_C1_subsegment_ExternalPolicyBridge_and_ReplayTrace_offline_replay()
    {
        GameProjectMount.EnsureMounted(includeRealAssets: true);
        if (DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("M12-4 GPU test requires a graphical renderer.");

        string repoRoot = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", ".."));
        string demoScript = Path.Combine(repoRoot, "scripts", "pal", "Invoke-C1DemoPolicy.ps1");
        AssertThat(File.Exists(demoScript)).IsTrue();

        string artifactsDir = OS.GetEnvironment("PAL_E2E_ARTIFACTS_DIR");
        if (string.IsNullOrWhiteSpace(artifactsDir))
            artifactsDir = Path.Combine(repoRoot, ".artifacts", "pal", "m12-4-ai");
        Directory.CreateDirectory(artifactsDir);
        string goldenDir = Path.Combine(artifactsDir, "goldens");
        Directory.CreateDirectory(goldenDir);

        string runId = Guid.NewGuid().ToString("N");
        string saveNs = "user://m12-4-ai-" + runId;
        string settingsPath = "user://m12-4-settings-" + runId + ".json";

        string[] args =
        [
            "--world-manifest", GameSceneConfiguration.DefaultWorldManifestUri,
            "--dialogue-directory", GameSceneConfiguration.DefaultDialogueDirectoryUri,
            "--audio-manifest", GameSceneConfiguration.DefaultAudioManifestUri,
            "--cutscene-manifest", GameSceneConfiguration.DefaultCutsceneManifestUri,
            "--campaign-data", GameSceneConfiguration.DefaultCampaignDataUri,
            "--save-directory", saveNs,
            "--settings-path", settingsPath
        ];

        // Phase 1: Drive controlled C1 subsegment via out-of-process ExternalPolicyBridge & record ReplayTrace
        ReplayTraceDocument recordedTrace;
        {
            var config = GameSceneConfiguration.FromArguments(args);
            var main = new Main();
            int updates = 0;
            int endingSignals = 0;
            var failures = new List<string>();
            main.Failed += msg => failures.Add(msg);
            main.UpdateCompleted += () => updates++;
            main.EndingCompleted += () => endingSignals++;
            main.Configure(config);
            var runBudget = new PlaytestRunBudget(Time.GetTicksMsec(), 90_000, battleCapacity: 0, maximumBattleMilliseconds: 90_000);
            using var budgetBinding = runBudget.Bind(main, artifactsDir);

            var container = new Node();
            container.AddChild(main);
            using var runner = ISceneRunner.Load(container, autoFree: true);
            using var boundBudgetLifetime = budgetBinding;
            ulong deadline = Time.GetTicksMsec() + 90000UL;

            void AssertHealthy()
            {
                if (failures.Count > 0 || main.Failure is not null)
                    throw new InvalidOperationException($"Main failed: {main.Failure ?? failures[0]}");
                if (main.WorldLoadFailureTerminal)
                    throw new InvalidOperationException($"WorldLoadFailureTerminal=true: {main.WorldLoadFailure}");
                if (Time.GetTicksMsec() > deadline)
                    throw new TimeoutException("M12-4 AI phase timed out.");
            }

            async Task AwaitFrame()
            {
                AssertHealthy();
                await runner.AwaitIdleFrame();
                AssertHealthy();
            }

            async Task TapKey(Key key)
            {
                runner.SimulateKeyPress(key);
                await AwaitFrame();
                runner.SimulateKeyRelease(key);
                await AwaitFrame();
            }

            // Wait for Scene 1 and advance opening intro dialogue into Scene 2 (Inn Room) exploring
            while (updates < 1 || main.Dynamic is null)
                await AwaitFrame();
            int ticks = 0;
            while (main.Dynamic.World.SceneId != 2 || main.Dynamic.Phase != DynamicEventPhase.Exploring || main.Dynamic.Trigger is not null || main.Dynamic.World.EnteringScene)
            {
                var snap = ProbeSnapshot.Capture(main, updates, endingSignals);
                if (snap.DialogueActive || (ticks & 3) == 0)
                    await TapKey(Key.Enter);
                else
                    await AwaitFrame();
                ticks++;
            }

            var driver = new GameplayDriver(
                main, runner, () => updates, () => endingSignals, AssertHealthy, AwaitFrame, TapKey,
                (k, p) => { if (p) runner.SimulateKeyPress(k); else runner.SimulateKeyRelease(k); },
                artifactsDir, goldenDir, updateGolden: false, commitSha: OS.GetEnvironment("PAL_E2E_COMMIT_SHA") ?? "", runBudget: runBudget);

            using var bridge = new ExternalPolicyBridge(
                "c1-demo-ai",
                "pwsh",
                ["-NoProfile", "-NonInteractive", "-File", demoScript],
                stepTimeoutMs: 15000);

            recordedTrace = await driver.RunPolicyAsync(
                bridge, "m12-4-c1-subsegment", "S0-inn-ai", "Explore inn room and capture L3 verified frame", deadline, maxSteps: 10);

            AssertThat(recordedTrace.Entries.Count >= 2).IsTrue();
            string tracePath = Path.Combine(artifactsDir, "replay-traces", "m12-4-c1-subsegment-S0-inn-ai.trace.json");
            AssertThat(File.Exists(tracePath)).IsTrue();

            // Phase 2: Offline replay using ReplayTracePolicy (zero external process!) on the exact same live host
            var reloadedTrace = ReplayTraceDocument.Load(tracePath);
            var replayPolicy = new ReplayTracePolicy(reloadedTrace);
            var replayed = await driver.RunPolicyAsync(
                replayPolicy, "m12-4-c1-subsegment-replay", "S0-inn-replay", "Offline deterministic ReplayTrace verification", deadline, maxSteps: 10);

            AssertThat(replayed.Entries.Count).IsEqual(recordedTrace.Entries.Count);

            // Verify Diagnostic Bundle captured both AI and offline-replay L3-passing checkpoints
            var manifest = DiagnosticBundleWriter.ReadManifest(artifactsDir);
            AssertThat(manifest.Checkpoints.Count >= 2).IsTrue();
            AssertThat(manifest.Checkpoints.All(c => c.PixelMetrics is { Passed: true })).IsTrue();
        }
    }
}
