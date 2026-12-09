using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Cutscene;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Game.Cutscene;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.E2E;

/// <summary>M10-B5 (#346) real-GPU full-campaign C1-C8 chapter regression suite on prepared
/// canonical external <c>.pck</c> native assets (<c>res://Assets/Pal/...</c>).
/// Excluded from normal headless CI (<c>TestCategory!=RealAssets&amp;TestCategory!=E2E</c>) and
/// executed serially by the coordinator on real GPU.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("E2E"), TestCategory("RealAssets")]
public class M10B5ChapterRegressionTests
{
    private sealed record ChapterCheckpointSpec(
        string Chapter,
        string Template,
        int ExpectedSceneId,
        int[] ExpectedPartyRoles,
        bool ExpectedNightPalette,
        int ExpectedMusicId,
        int ExpectedLeaderLevel);

    private sealed class ChapterRegressionRecord
    {
        public string Chapter { get; init; } = "";
        public string Template { get; init; } = "";
        public int SceneId { get; set; }
        public int PartyCount { get; set; }
        public bool LoadSucceeded { get; set; }
        public string ObservableOutcome { get; set; } = "";
        public bool Passed { get; set; }
        public long ElapsedMs { get; set; }
    }

    private sealed class ChapterRegressionReport
    {
        public int SchemaVersion { get; init; } = 1;
        public string Suite { get; init; } = "M10-B5-C1-C8";
        public string? SaveContentIdentity { get; set; }
        public int NewGameSceneSwitches { get; set; }
        public long TotalElapsedMs { get; set; }
        public long OrphanNodeCount { get; set; }
        public bool AllPassed { get; set; }
        public string? FailureSummary { get; set; }
        public List<ChapterRegressionRecord> Chapters { get; } = [];
    }

    private static readonly ChapterCheckpointSpec[] CanonicalChapters =
    [
        new("C1", "Templates/c1-yuhang.json", 2, [0], false, 4, 1),
        new("C2", "Templates/c2-suzhou.json", 40, [0, 1], false, 12, 8),
        new("C3", "Templates/c3-baihe-yangzhou.json", 76, [0, 1, 2], true, 21, 14),
        new("C4", "Templates/c4-jingcheng.json", 120, [0, 2], false, 26, 20),
        new("C5", "Templates/c5-shushan-suoyaota.json", 160, [0, 2], false, 31, 28),
        new("C6", "Templates/c6-shenggu-dali.json", 205, [0, 4], false, 36, 35),
        new("C7", "Templates/c7-miaojiang-final.json", 260, [0, 1, 3], false, 44, 56),
        new("C8", "Templates/c8-ending.json", 280, [0, 1, 3], false, 49, 60),
    ];

    [TestCase(Timeout = 300000)]
    public async Task M10_B5_all_eight_chapters_C1_through_C8_load_and_advance_on_real_full_assets()
    {
        GameProjectMount.EnsureMounted(includeRealAssets: true);
        string runId = Guid.NewGuid().ToString("N");
        string saveNs = "user://m10-b5-chapters-" + runId;
        string settingsPath = "user://m10-b5-settings-" + runId + ".json";
        var totalSw = Stopwatch.StartNew();
        var report = new ChapterRegressionReport();
        ChapterRegressionHost? host = null;

        try
        {
            CleanupSaveNamespace(saveNs);
            var config = GameSceneConfiguration.Create(
                titleMenu: true,
                saveDirectory: saveNs,
                settingsPath: settingsPath);

            host = new ChapterRegressionHost(config);
            await host.Wait(() => host.Updates >= 1, timeoutMs: 25000);
            host.AssertHealthy();

            AssertThat(host.Main.WorldManifest).IsNotNull();
            AssertThat(host.Main.TitleMenuSnapshot).IsNotNull();
            AssertThat(host.Main.AudioHost).IsNotNull();
            AssertThat(host.Main.WorldCutscenePlayer).IsNotNull();
            AssertThat(string.IsNullOrWhiteSpace(host.Main.SaveContentIdentity)).IsFalse();
            report.SaveContentIdentity = host.Main.SaveContentIdentity;

            // 1. C1 Normal New Game from real Title Menu ("新的故事") -> Scene 1 -> Scene 2
            await AdvanceTitleToMainMenuAsync(host);
            AssertThat(host.Main.TitleMenuSnapshot!.SelectedOption).IsEqual(TitleMenuOption.NewGame);
            // Selecting "新的故事" on full real assets may play 3.ogv (TitleMenuPhase.NewGameIntro / TitleVideoStage.NewGame3)
            // with TitleMenuOverlay hidden; tap Confirm once per frame until Playing is entered.
            ulong newGameDeadline = Time.GetTicksMsec() + 30000;
            bool tappedNewGame = false;
            while (host.Main.TitleMenuSnapshot!.Phase != TitleMenuPhase.Playing)
            {
                host.AssertHealthy();
                if (Time.GetTicksMsec() > newGameDeadline)
                    throw new TimeoutException($"Timed out entering Playing from NewGame; phase={host.Main.TitleMenuSnapshot.Phase}");
                if (tappedNewGame && host.Main.TitleMenuSnapshot.Phase == TitleMenuPhase.NewGameIntro)
                {
                    AssertThat(host.Main.WorldTitleMenuOverlay!.Visible).IsFalse();
                }
                host.Tap(Key.Enter);
                tappedNewGame = true;
                await host.AwaitFrame();
                await host.AwaitFrame();
            }
            await host.Wait(
                () => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing
                      && host.Main.Dynamic?.World.SceneId == 1,
                timeoutMs: 25000);

            await AdvanceDialogueUntilAsync(
                host,
                () => host.Main.Dynamic?.World.SceneId == 2 && host.Main.WorldSceneSwitches >= 1,
                timeoutMs: 60000);
            await AdvanceDialogueUntilAsync(
                host,
                () => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring, Trigger: null, PendingTrigger: null }
                      && host.Main.Dynamic.World.SceneId == 2
                      && !host.Main.Dynamic.World.EnteringScene,
                timeoutMs: 90000);

            AssertThat(host.Main.Failure).IsNull();
            AssertThat(host.Main.WorldSceneSwitches >= 1).IsTrue();
            AssertThat(host.Main.WorldRenderPlan is { Commands.Count: > 0 }).IsTrue();
            report.NewGameSceneSwitches = host.Main.WorldSceneSwitches;

            // 2. C1-C8 Sparse Template Menu Load & Progression
            foreach (var spec in CanonicalChapters)
            {
                var chapterSw = Stopwatch.StartNew();
                var record = new ChapterRegressionRecord
                {
                    Chapter = spec.Chapter,
                    Template = spec.Template,
                };
                report.Chapters.Add(record);

                // Seed sparse PlayerSaveV2 template into Slot 1 with live manifest SHA256
                PlayerSaveWriteResult written = YamlE2ERunner.SeedSaveFromTemplate(
                    host.Main,
                    spec.Template,
                    slot: 1,
                    saveNamespace: saveNs);
                AssertThat(written.Published).IsTrue();
                AssertThat(host.Main.SaveStorage!.SlotExists(1)).IsTrue();

                // Load Slot 1 through the REAL System Menu
                await EnsureExploringReadyAsync(host);
                await LoadSlotViaSystemMenuAsync(host, slot: 1, expectedSceneId: spec.ExpectedSceneId);

                // Verify core post-load invariants
                AssertThat(host.Main.Failure).IsNull();
                AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);
                AssertThat(host.Main.WorldLoadFailureTerminal).IsFalse();
                AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(spec.ExpectedSceneId);
                AssertThat(host.Main.Dynamic.World.PartyRoles.ToArray()).ContainsExactly(spec.ExpectedPartyRoles);
                AssertThat(host.Main.WorldAppliedNightPalette).IsEqual(spec.ExpectedNightPalette);
                AssertThat(host.Main.Dynamic.World.Audio.MusicId).IsEqual(spec.ExpectedMusicId);
                AssertThat(host.Main.WorldRenderPlan is { Commands.Count: > 0 }).IsTrue();

                ProbeSnapshot postLoadSnap = ProbeSnapshot.Capture(host.Main, host.Updates, host.EndingSignals);
                AssertThat(postLoadSnap.Failure).IsNull();
                AssertThat(postLoadSnap.WorldSceneId).IsEqual(spec.ExpectedSceneId);
                AssertThat(postLoadSnap.WorldNightPalette).IsEqual(spec.ExpectedNightPalette);
                AssertThat(postLoadSnap.WorldLoadFailureTerminal).IsFalse();
                await CaptureAndInspectChapterFrameAsync(host, spec.Chapter, postLoadSnap);

                record.SceneId = host.Main.Dynamic.World.SceneId;
                record.PartyCount = host.Main.Dynamic.World.PartyRoles.Count;
                record.LoadSucceeded = true;

                // Chapter-specific observable gameplay/progression verification
                record.ObservableOutcome = await VerifyChapterProgressionAsync(host, spec, postLoadSnap);
                record.Passed = true;

                chapterSw.Stop();
                record.ElapsedMs = chapterSw.ElapsedMilliseconds;
                host.AssertHealthy();
            }

            // Allow any deferred Godot QueueFree() calls to settle before measuring orphan nodes
            await host.AwaitFrame();
            await host.AwaitFrame();
            long activeOrphans = CaptureOrphanNodeCount();
            AssertThat(activeOrphans).IsEqual(0L);

            // Dispose runner cleanly and verify zero orphan nodes remain
            host.Dispose();
            host = null;
            long postDisposeOrphans = CaptureOrphanNodeCount();
            report.OrphanNodeCount = postDisposeOrphans;
            AssertThat(postDisposeOrphans).IsEqual(0L);

            report.AllPassed = report.Chapters.Count == CanonicalChapters.Length
                               && report.Chapters.All(c => c.Passed);
            AssertThat(report.AllPassed).IsTrue();
        }
        catch (Exception ex)
        {
            report.AllPassed = false;
            report.FailureSummary = $"{ex.GetType().Name}: {ex.Message}";
            throw;
        }
        finally
        {
            totalSw.Stop();
            report.TotalElapsedMs = totalSw.ElapsedMilliseconds;
            host?.Dispose();
            CleanupSaveNamespace(saveNs);
            CleanupSettingsFile(settingsPath);
            WriteSanitizedReport(report);
        }
    }

    private static async Task CaptureAndInspectChapterFrameAsync(
        ChapterRegressionHost host,
        string chapter,
        ProbeSnapshot probe)
    {
        if (DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase))
            return;

        await host.AwaitFrame();
        var viewport = host.Main.GetViewport();
        var img = viewport?.GetTexture()?.GetImage();
        if (img is null)
            throw new InvalidDataException($"M10B5 chapter '{chapter}' viewport GetImage() returned null.");
        if (img.GetWidth() != L3PixelInspector.ExpectedWidth || img.GetHeight() != L3PixelInspector.ExpectedHeight)
            img.Resize(L3PixelInspector.ExpectedWidth, L3PixelInspector.ExpectedHeight, Image.Interpolation.Nearest);

        string artifactsDir = OS.GetEnvironment("PAL_E2E_ARTIFACTS_DIR");
        if (string.IsNullOrWhiteSpace(artifactsDir))
            artifactsDir = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "..", ".artifacts", "pal", "m10-b5"));

        string screenshotDir = Path.Combine(artifactsDir, "screenshots", "m10-b5");
        Directory.CreateDirectory(screenshotDir);
        string frameName = $"{chapter.ToLowerInvariant()}-post-load";
        string fullPath = Path.Combine(screenshotDir, frameName + ".png");
        if (img.SavePng(fullPath) != Error.Ok)
            throw new IOException($"Failed to save M10B5 chapter screenshot: {fullPath}");

        var metrics = L3PixelInspector.InspectAndEnforce(img, $"m10-b5/{frameName}", allowBlackFrame: false);
        string relPath = Path.GetRelativePath(artifactsDir, fullPath).Replace('\\', '/');
        DiagnosticBundleWriter.AppendCheckpoint(
            artifactsDir,
            "m10-b5",
            OS.GetEnvironment("PAL_E2E_COMMIT_SHA") ?? "",
            new DiagnosticCheckpointEntry
            {
                CheckpointId = $"m10-b5/{frameName}",
                Scenario = "m10-b5",
                SegmentName = chapter,
                FrameName = frameName,
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                ScreenshotPath = relPath,
                ExpectedGoal = $"Chapter {chapter} loaded and rendered on GPU",
                PixelMetrics = metrics,
                L2VisibilityInvariants = probe.ValidateUiVisibilityInvariants().ToList(),
                RecentActions = [$"load:{chapter}"],
                Probe = probe
            });
    }

    private static async Task<string> VerifyChapterProgressionAsync(
        ChapterRegressionHost host,
        ChapterCheckpointSpec spec,
        ProbeSnapshot postLoadSnap)
    {
        switch (spec.Chapter)
        {
            case "C1":
            {
                await PerformExplorationStepAsync(host, Key.Right);
                var status = await InspectStatusPageAndCloseAsync(host);
                AssertThat(status.Level).IsEqual(spec.ExpectedLeaderLevel);
                return $"newGameSwitches>=1;loadScene=2;exploreStepOk;statusLv={status.Level}";
            }
            case "C2":
            {
                await PerformExplorationStepAsync(host, Key.Down);
                var status = await InspectStatusPageAndCloseAsync(host);
                AssertThat(status.Level).IsEqual(spec.ExpectedLeaderLevel);
                int itemCount = await InspectItemsCountAndCloseAsync(host);
                AssertThat(itemCount >= 1).IsTrue();
                return $"party=2;exploreStepOk;statusLv={status.Level};items={itemCount}";
            }
            case "C3":
            {
                AssertThat(host.Main.WorldAppliedNightPalette).IsTrue();
                AssertThat(host.Main.WorldCompositor).IsNotNull();
                AssertThat(host.Main.WorldCompositor!.Palette.LutUpdateCount >= 1).IsTrue();
                await PerformExplorationStepAsync(host, Key.Left);
                var status = await InspectStatusPageAndCloseAsync(host);
                AssertThat(status.Level).IsEqual(spec.ExpectedLeaderLevel);
                return $"nightPalette=true;lutUpdates={host.Main.WorldCompositor.Palette.LutUpdateCount};party=3;statusLv={status.Level}";
            }
            case "C4":
            {
                AssertThat(postLoadSnap.WorldObjects is not null && postLoadSnap.WorldObjects.ContainsKey(1)).IsTrue();
                var obj1 = postLoadSnap.WorldObjects![1];
                AssertThat(obj1.State).IsEqual(1);
                AssertThat(obj1.X).IsEqual(800);
                AssertThat(obj1.Y).IsEqual(544);

                // Verify real System Menu Save (Slot 2) + Load (Slot 2) round-trip preserves sparse object state
                await SaveSlotViaSystemMenuAsync(host, slot: 2);
                AssertThat(host.Main.CurrentRecoverySlot).IsEqual(2);
                AssertThat(host.Main.SaveStorage!.SlotExists(2)).IsTrue();

                await LoadSlotViaSystemMenuAsync(host, slot: 2, expectedSceneId: spec.ExpectedSceneId);
                AssertThat(host.Main.CurrentRecoverySlot).IsEqual(2);
                ProbeSnapshot roundTripSnap = ProbeSnapshot.Capture(host.Main, host.Updates, host.EndingSignals);
                AssertThat(roundTripSnap.WorldObjects is not null && roundTripSnap.WorldObjects.ContainsKey(1)).IsTrue();
                AssertThat(roundTripSnap.WorldObjects![1].State).IsEqual(1);
                return "sparseObj1State=1;saveLoadSlot2RoundTripOk";
            }
            case "C5":
            {
                AssertThat(host.Main.ActiveScene).IsNotNull();
                AssertThat(host.Main.ActiveScene!.MapId).IsEqual(160);
                await PerformExplorationStepAsync(host, Key.Up);
                var status = await InspectStatusPageAndCloseAsync(host);
                AssertThat(status.Level).IsEqual(spec.ExpectedLeaderLevel);
                return $"dynamicMapId={host.Main.ActiveScene.MapId};renderCmds={host.Main.WorldRenderPlan!.Commands.Count};statusLv={status.Level}";
            }
            case "C6":
            {
                AssertThat(host.Main.AudioHost).IsNotNull();
                AssertThat(host.Main.WorldCutscenePlayer).IsNotNull();
                AssertThat(host.Main.WorldCutscenePlayer!.IsOverlayVisible).IsFalse();
                AssertThat(host.Main.WorldCutscenePlayer.IsRngPlaying).IsFalse();

                (int casters, int magics) = await InspectMagicPageAndCloseAsync(host);
                AssertThat(casters).IsEqual(2);
                AssertThat(magics >= 2).IsTrue();
                return $"casters={casters};leaderMagics={magics};audioBgm={host.Main.Dynamic!.World.Audio.MusicId};cutsceneReady=true";
            }
            case "C7":
            {
                var status = await InspectStatusPageAndCloseAsync(host);
                AssertThat(status.Level).IsEqual(spec.ExpectedLeaderLevel);
                (int casters, int magics) = await InspectMagicPageAndCloseAsync(host);
                AssertThat(casters).IsEqual(3);
                AssertThat(magics >= 4).IsTrue();
                int itemCount = await InspectItemsCountAndCloseAsync(host);
                AssertThat(itemCount >= 3).IsTrue();
                return $"endgameParty=3;statusLv={status.Level};casters={casters};leaderMagics={magics};items={itemCount}";
            }
            case "C8":
            {
                // Trigger 0x00A0 ending -> advance to Title Main Menu -> start SECOND fresh New Game -> verify full reset
                AssertThat(host.Main.StartWorldEndingForHost(rngId: 0)).IsTrue();
                AssertThat(host.Main.WorldEndingActive).IsTrue();

                ulong endingDeadline = Time.GetTicksMsec() + 90000UL;
                while (!(host.Main.WorldEndingCompleted
                         && host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu))
                {
                    host.AssertHealthy();
                    if (Time.GetTicksMsec() > endingDeadline)
                        throw new TimeoutException(
                            $"C8 ending did not return to Title MainMenu within 90s; completed={host.Main.WorldEndingCompleted}; phase={host.Main.TitleMenuSnapshot?.Phase}");

                    bool pressAny = host.Main.WorldCutscenePlayer!.WaitingForEndingKey
                        || host.Main.WorldCutscenePlayer.IsVideoPlaying;
                    host.Main.StepWorldEndingForHost(600, anyKeyPressed: pressAny);
                    await host.AwaitFrame();
                }

                AssertThat(host.Main.WorldEndingCompleted).IsTrue();
                AssertThat(host.Main.WorldEndingCompletedCount >= 1).IsTrue();
                AssertThat(host.Main.WorldEndingStopped).IsFalse();
                AssertThat(host.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
                AssertThat(host.Main.CurrentRecoverySlot).IsNull();
                AssertThat(host.Main.WorldSceneSwitches).IsEqual(0);
                AssertThat(host.Main.WorldMapReloads).IsEqual(0);

                // Start a SECOND fresh New Game from Title Main Menu (skip 3.ogv if present on --scope full)
                if (host.Main.TitleMenuSnapshot.SelectedOption != TitleMenuOption.NewGame)
                {
                    host.Tap(Key.Up);
                    await host.Wait(() => host.Main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.NewGame);
                }
                ulong secondNewGameDeadline = Time.GetTicksMsec() + 25000UL;
                while (!(host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing
                         && host.Main.Dynamic?.World.SceneId == 1
                         && !host.Main.WorldCutscenePlayer!.IsOverlayVisible))
                {
                    host.AssertHealthy();
                    if (Time.GetTicksMsec() > secondNewGameDeadline)
                        throw new TimeoutException(
                            $"C8 second New Game did not enter Scene 1 within 25s; phase={host.Main.TitleMenuSnapshot?.Phase}; scene={host.Main.Dynamic?.World.SceneId}");
                    if (host.Main.TitleMenuSnapshot!.Phase != TitleMenuPhase.Playing)
                        host.Tap(Key.Enter);
                    await host.AwaitFrame();
                }

                AssertThat(host.Main.Failure).IsNull();
                AssertThat(host.Main.CurrentRecoverySlot).IsNull();
                AssertThat(host.Main.WorldSceneSwitches).IsEqual(0);
                AssertThat(host.Main.WorldMapReloads).IsEqual(0);
                AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(1);
                AssertThat(host.Main.Dynamic.World.PartyRoles.ToArray()).ContainsExactly(0);
                AssertThat(host.Main.WorldAppliedNightPalette).IsFalse();
                AssertThat(host.Main.WorldCutscenePlayer!.IsEndingActive).IsFalse();
                AssertThat(host.Main.WorldCutscenePlayer.IsOverlayVisible).IsFalse();
                AssertThat(host.Main.WorldBattleActive).IsFalse();
                AssertThat(host.Main.Shop).IsNull();
                return "ending0x00A0Completed;returnedToTitle;secondNewGameFullResetOk";
            }
            default:
                throw new InvalidOperationException($"Unexpected chapter '{spec.Chapter}'.");
        }
    }

    private static async Task AdvanceTitleToMainMenuAsync(ChapterRegressionHost host)
    {
        while (host.Main.TitleMenuSnapshot!.Phase != TitleMenuPhase.MainMenu)
        {
            var prevPhase = host.Main.TitleMenuSnapshot.Phase;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase != prevPhase, timeoutMs: 15000);
        }
    }

    private static async Task AdvanceDialogueUntilAsync(
        ChapterRegressionHost host,
        Func<bool> predicate,
        int timeoutMs)
    {
        ulong deadline = Time.GetTicksMsec() + (ulong)Math.Max(1000, timeoutMs);
        int ticks = 0;
        while (!predicate())
        {
            host.AssertHealthy();
            if (Time.GetTicksMsec() > deadline)
                throw new TimeoutException(
                    $"AdvanceDialogueUntilAsync timed out after {timeoutMs}ms; scene={host.Main.Dynamic?.World.SceneId}; switches={host.Main.WorldSceneSwitches}; phase={host.Main.Dynamic?.Phase}");

            var snap = ProbeSnapshot.Capture(host.Main, host.Updates, host.EndingSignals);
            if (snap.DialogueActive && (snap.DialoguePhase == "WaitingForAdvance" || (ticks & 7) == 0))
            {
                host.Tap(Key.Enter);
                await host.AwaitFrame();
            }
            else if (host.Main.Dynamic?.Trigger?.PendingTransition?.Kind == "waitForAnyKey"
                     || host.Main.Dynamic?.PendingAutoTransition?.Kind == "waitForAnyKey")
            {
                host.Tap(Key.Enter);
                await host.AwaitFrame();
            }
            else
            {
                await host.AwaitFrame();
            }
            ticks++;
        }
        host.AssertHealthy();
    }

    private static async Task EnsureExploringReadyAsync(ChapterRegressionHost host)
    {
        if (host.Main.Menu is { Mode: not ExplorationMenuMode.Closed })
        {
            await CloseMenuAsync(host);
        }

        await AdvanceDialogueUntilAsync(
            host,
            () => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring, Trigger: null, PendingTrigger: null }
                  && !host.Main.Dynamic.World.EnteringScene,
            timeoutMs: 20000);
    }

    private static async Task PerformExplorationStepAsync(ChapterRegressionHost host, Key directionKey)
    {
        int startUpdates = host.Updates;
        host.Press(directionKey);
        try
        {
            await host.Wait(() => host.Updates >= startUpdates + 3, timeoutMs: 8000);
        }
        finally
        {
            host.Release(directionKey);
            await host.AwaitFrame();
        }
        AssertThat(host.Main.Failure).IsNull();
        AssertThat(host.Main.WorldRenderPlan is { Commands.Count: > 0 }).IsTrue();
    }

    private static async Task OpenMainMenuAndSelectPageAsync(ChapterRegressionHost host, ExplorationMenuPage targetPage)
    {
        var menu = host.Main.Menu ?? throw new InvalidOperationException("Main.Menu is null.");
        if (menu.Mode == ExplorationMenuMode.Closed)
        {
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu, timeoutMs: 8000);
        }

        int targetIndex = -1;
        for (int i = 0; i < menu.Entries.Count; i++)
        {
            if (menu.Entries[i].Page == targetPage)
            {
                targetIndex = i;
                break;
            }
        }
        if (targetIndex < 0)
            throw new InvalidOperationException($"Menu page {targetPage} not present in Main.Menu.Entries.");

        while (menu.SelectedEntry != targetIndex)
        {
            int prev = menu.SelectedEntry;
            host.Tap(menu.SelectedEntry < targetIndex ? Key.Down : Key.Up);
            await host.Wait(() => menu.SelectedEntry != prev, timeoutMs: 5000);
        }
    }

    private static async Task CloseMenuAsync(ChapterRegressionHost host)
    {
        while (host.Main.Menu is { Mode: not ExplorationMenuMode.Closed })
        {
            var prev = host.Main.Menu.Mode;
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode != prev, timeoutMs: 5000);
        }
    }

    private static async Task<ExplorationMenuStatusView> InspectStatusPageAndCloseAsync(ChapterRegressionHost host)
    {
        await OpenMainMenuAndSelectPageAsync(host, ExplorationMenuPage.Status);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Status, timeoutMs: 5000);
        var status = host.Main.Menu!.StatusView();
        await CloseMenuAsync(host);
        return status;
    }

    private static async Task<int> InspectItemsCountAndCloseAsync(ChapterRegressionHost host)
    {
        await OpenMainMenuAndSelectPageAsync(host, ExplorationMenuPage.Items);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Items, timeoutMs: 5000);
        int count = host.Main.Menu!.ItemsView().Count;
        await CloseMenuAsync(host);
        return count;
    }

    private static async Task<(int Casters, int LeaderMagics)> InspectMagicPageAndCloseAsync(ChapterRegressionHost host)
    {
        await OpenMainMenuAndSelectPageAsync(host, ExplorationMenuPage.Magic);
        host.Tap(Key.Enter);
        await host.Wait(
            () => host.Main.Menu!.Mode is ExplorationMenuMode.MagicCasters or ExplorationMenuMode.MagicList,
            timeoutMs: 5000);

        int casters;
        if (host.Main.Menu!.Mode == ExplorationMenuMode.MagicCasters)
        {
            casters = host.Main.Menu.MagicCastersView().Count;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MagicList, timeoutMs: 5000);
        }
        else
        {
            casters = host.Main.Dynamic!.World.PartyRoles.Count;
        }

        int magics = host.Main.Menu.MagicListView().Count;
        await CloseMenuAsync(host);
        return (casters, magics);
    }

    private static async Task SaveSlotViaSystemMenuAsync(ChapterRegressionHost host, int slot)
    {
        await OpenMainMenuAndSelectPageAsync(host, ExplorationMenuPage.System);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.SystemItems, timeoutMs: 5000);

        var menu = host.Main.Menu!;
        while (menu.SelectedSystemItem != 0)
        {
            int prev = menu.SelectedSystemItem;
            host.Tap(Key.Up);
            await host.Wait(() => menu.SelectedSystemItem != prev, timeoutMs: 5000);
        }
        host.Tap(Key.Enter);
        await host.Wait(
            () => menu.Mode == ExplorationMenuMode.SystemMenu && menu.SystemIntent == ExplorationSystemIntent.Save,
            timeoutMs: 5000);

        while (menu.SelectedSaveSlot != slot)
        {
            int prev = menu.SelectedSaveSlot;
            host.Tap(menu.SelectedSaveSlot < slot ? Key.Down : Key.Up);
            await host.Wait(() => menu.SelectedSaveSlot != prev, timeoutMs: 5000);
        }
        host.Tap(Key.Enter);
        await host.Wait(
            () => host.Main.CurrentRecoverySlot == slot && menu.PendingSave is null,
            timeoutMs: 15000);
        await CloseMenuAsync(host);
    }

    private static async Task LoadSlotViaSystemMenuAsync(ChapterRegressionHost host, int slot, int expectedSceneId)
    {
        await OpenMainMenuAndSelectPageAsync(host, ExplorationMenuPage.System);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.SystemItems, timeoutMs: 5000);

        var menu = host.Main.Menu!;
        // Index 1 = Load is invariant in ExplorationSystemItemKind
        while (menu.SelectedSystemItem != 1)
        {
            int prev = menu.SelectedSystemItem;
            host.Tap(menu.SelectedSystemItem < 1 ? Key.Down : Key.Up);
            await host.Wait(() => menu.SelectedSystemItem != prev, timeoutMs: 5000);
        }
        host.Tap(Key.Enter);
        await host.Wait(
            () => menu.Mode == ExplorationMenuMode.SystemMenu && menu.SystemIntent == ExplorationSystemIntent.Load,
            timeoutMs: 5000);

        while (menu.SelectedSaveSlot != slot)
        {
            int prev = menu.SelectedSaveSlot;
            host.Tap(menu.SelectedSaveSlot < slot ? Key.Down : Key.Up);
            await host.Wait(() => menu.SelectedSaveSlot != prev, timeoutMs: 5000);
        }
        host.Tap(Key.Enter);

        // Main.Menu is replaced with a fresh session upon load completion; always read host.Main.Menu!
        await host.Wait(
            () => host.Main.Menu!.Mode == ExplorationMenuMode.Closed
                  && host.Main.CurrentRecoverySlot == slot
                  && host.Main.Dynamic?.World.SceneId == expectedSceneId
                  && !host.Main.Dynamic.World.EnteringScene,
            timeoutMs: 25000);
    }

    private static long CaptureOrphanNodeCount() =>
        Convert.ToInt64(Math.Round(Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount)));

    private static void WriteSanitizedReport(ChapterRegressionReport report)
    {
        string envPath = OS.GetEnvironment("PAL_M10B5_REPORT_PATH") ?? "";
        string reportPath;
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            reportPath = Path.GetFullPath(envPath);
        }
        else
        {
            string repoRoot = Path.GetFullPath(Path.Combine(GameProjectMount.TestProjectRoot, "..", ".."));
            reportPath = Path.Combine(repoRoot, ".artifacts", "pal", "m10b5-chapters-report.json");
        }

        string? dir = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        File.WriteAllText(reportPath, JsonSerializer.Serialize(report, options) + "\n", new UTF8Encoding(false));
    }

    private static void CleanupSaveNamespace(string saveNamespace)
    {
        string path = ProjectSettings.GlobalizePath(saveNamespace);
        if (Directory.Exists(path))
            Directory.Delete(path, true);
    }

    private static void CleanupSettingsFile(string settingsPath)
    {
        string path = ProjectSettings.GlobalizePath(settingsPath);
        if (File.Exists(path))
            File.Delete(path);
    }

    private sealed class ChapterRegressionHost : IDisposable
    {
        private readonly ISceneRunner runner;
        private readonly HashSet<Key> heldKeys = [];
        private bool disposed;

        public Main Main { get; }
        public List<string> Failures { get; } = [];
        public int Updates { get; private set; }
        public int EndingSignals { get; private set; }

        public ChapterRegressionHost(GameSceneConfiguration selection)
        {
            Main = new Main();
            Main.Configure(selection);
            Main.Failed += OnFailed;
            Main.UpdateCompleted += OnUpdated;
            Main.EndingCompleted += OnEndingCompleted;
            try
            {
                runner = ISceneRunner.Load(Main, autoFree: true);
            }
            catch
            {
                Main.Failed -= OnFailed;
                Main.UpdateCompleted -= OnUpdated;
                Main.EndingCompleted -= OnEndingCompleted;
                if (GodotObject.IsInstanceValid(Main))
                    Main.Free();
                throw;
            }
        }

        private void OnFailed(string msg) => Failures.Add(msg);
        private void OnUpdated() => Updates++;
        private void OnEndingCompleted() => EndingSignals++;

        public void AssertHealthy()
        {
            AssertThat(Main.Failure).IsNull();
            AssertThat(Failures.Count).IsEqual(0);
        }

        public void Press(Key key)
        {
            runner.SimulateKeyPress(key);
            heldKeys.Add(key);
        }

        public void Release(Key key)
        {
            runner.SimulateKeyRelease(key);
            heldKeys.Remove(key);
        }

        public void Tap(Key key)
        {
            runner.SimulateKeyPress(key);
            runner.SimulateKeyRelease(key);
        }

        public async Task AwaitFrame()
        {
            AssertHealthy();
            await runner.AwaitIdleFrame();
            AssertHealthy();
        }

        public async Task Wait(Func<bool> predicate, int timeoutMs = 10000)
        {
            ulong start = Time.GetTicksMsec();
            while (!predicate())
            {
                AssertHealthy();
                if (Time.GetTicksMsec() - start > (ulong)timeoutMs)
                    throw new TimeoutException(
                        $"Timed out after {timeoutMs}ms; updates={Updates}; scene={Main.Dynamic?.World.SceneId}; failure={Main.Failure}");
                await runner.AwaitIdleFrame();
            }
            AssertHealthy();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Main.Failed -= OnFailed;
            Main.UpdateCompleted -= OnUpdated;
            Main.EndingCompleted -= OnEndingCompleted;
            foreach (Key key in heldKeys.ToArray())
                runner.SimulateKeyRelease(key);
            heldKeys.Clear();
            runner.Dispose();
            if (GodotObject.IsInstanceValid(Main))
                Main.Free();
        }
    }
}
