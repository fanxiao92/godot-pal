using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Cutscene;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Game.Cutscene;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Game.Tests.E2E;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-B6 (#347) T1 headless synthetic soak test (>= 30 rounds):
/// Cycles 0x0059 scene switches (Scene 1 -> Scene 2 -> Scene 3 -> Scene 1), cutscene RNG/FBP playback,
/// bounded BGM/SFX audio rotation, and day/night palette switching across 30 consecutive rounds,
/// asserting zero orphan nodes, deterministic ActiveSceneScope disposal, steady node count,
/// resident RG8 sprite texture reuse, and bounded cache residency.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class SoakLifecycleTests
{
    private const int T1Rounds = 30;
    private const string FakeSha = "3333333333333333333333333333333333333333333333333333333333333333";

    [TestCase(Timeout = 180000)]
    public async Task T1_synthetic_30_round_scene_switch_battle_and_cutscene_soak_maintains_zero_orphans_and_steady_nodes()
    {
        // L0000: end keep
        // Scene 1 Obj 1 trigger (L0001): 0x0059 changeScene 2 -> end
        // Scene 2 onEnter (L0003): 0x0059 changeScene 3 -> end
        // Scene 3 Obj 4 trigger (L0005): 0x0059 changeScene 1 -> end
        const string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeScene","sceneId":2,"next":"L0002","source":{"index":1,"opcode":89,"operands":[2,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"changeScene","sceneId":3,"next":"L0004","source":{"index":3,"opcode":89,"operands":[3,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeScene","sceneId":1,"next":"L0006","source":{"index":5,"opcode":89,"operands":[1,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(
            scene1OnEnter: 0, scene1OnTeleport: 0,
            scene2OnEnter: 3, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0,
            obj1Trigger: 1, obj4Trigger: 5,
            commandsJson: commandsJson);

        // Attach compact synthetic native audio (8 BGM > cap 6, 4 SFX) and cutscene (3 RNG > cap 2, 2 FBP) manifests.
        string audioManifestUri = BuildSyntheticAudioManifest(fixture.RootUri, bgmCount: 8, sfxCount: 4);
        string cutsceneManifestUri = BuildSyntheticCutsceneManifest(fixture.RootUri, rngCount: 3, fbpCount: 2);

        string saveRoot = "user://m10-b6-t1-soak-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.FromArguments(
            "--world-manifest", fixture.ManifestUri,
            "--audio-manifest", audioManifestUri,
            "--cutscene-manifest", cutsceneManifestUri,
            "--story-language", "en",
            "--save-directory", saveRoot,
            "--battle-seed", "1");

        long orphansBefore = GetOrphanNodeCount();
        var samples = new List<SoakRoundSample>(T1Rounds);
        int initialBuilds = 0;
        int finalBuilds = 0;
        int finalCacheHits = 0;
        int finalDisposedCount = 0;
        Map.ActiveSceneScope? finalScope = null;
        GodotObject? finalMapNode = null;

        try
        {
            using (var host = new MultiSceneWorldHostTests.WorldHost(selection))
            {
                host.AssertHealthy();
                await host.Wait(() => host.Updates > 1 && !host.Main.Dynamic!.World.EnteringScene);

                var worldManifest = host.Main.WorldManifest!;
                var audioManifest = host.Main.AudioHost!.Manifest!;
                var cutsceneManifest = host.Main.WorldCutsceneManifest!;
                var cutscenePlayer = host.Main.WorldCutscenePlayer!;

                initialBuilds = worldManifest.ResidentIndexedTextureBuildCount;
                AssertThat(initialBuilds).IsGreater(0);
                AssertThat(host.Main.ActiveSceneDisposedCount).IsEqual(0);

                byte[]? firstCutsceneBuffer = null;
                Image? firstCutsceneImage = null;

                for (int round = 1; round <= T1Rounds; round++)
                {
                    var departingScope = host.Main.ActiveScene!;
                    var departingMapNode = departingScope.MapScene;
                    int switchesBefore = host.Main.WorldSceneSwitches;
                    int disposedBefore = host.Main.ActiveSceneDisposedCount;

                    bool oddRound = (round & 1) == 1;
                    int expectedSceneId = oddRound ? 3 : 1;
                    int expectedSwitchDelta = oddRound ? 2 : 1;

                    // Real input -> 0x0059 scene transition (odd: 1->2->3; even: 3->1)
                    host.Tap(Key.Enter);
                    await host.Wait(() => host.Main.Dynamic!.World.SceneId == expectedSceneId
                        && host.Main.WorldSceneSwitches == switchesBefore + expectedSwitchDelta
                        && !host.Main.Dynamic.World.EnteringScene);

                    AssertThat(departingScope.IsDisposed).IsTrue();
                    AssertThat(GodotObject.IsInstanceValid(departingMapNode)).IsFalse();
                    AssertThat(host.Main.ActiveSceneDisposedCount).IsEqual(disposedBefore + expectedSwitchDelta);

                    // Rotate BGM (8 tracks > default cap 6) and SFX (4 tracks) to exercise bounded audio LRU cache
                    int bgmId = ((round - 1) % 8) + 1;
                    int sfxId = ((round - 1) % 4) + 1;
                    host.Main.Dynamic!.World.Audio.ApplySetMusic(bgmId, 0);
                    host.Main.Dynamic.World.Audio.PlaySound(sfxId, AudioSoundSource.Script, "T1Soak");

                    // Alternate day/night palette to exercise cached palette lookup (R6)
                    bool night = (round & 1) == 1;
                    var palRgb = worldManifest.LoadPaletteRgb(0, night);
                    host.Main.WorldCompositor!.Palette.SetPalette(palRgb);

                    // Every 3rd round: exercise RNG playback (3 movies > cap 2) + FBP + RG8 buffer/Image reuse (R2 & R5)
                    if (round % 3 == 0)
                    {
                        int rngId = (((round / 3) - 1) % 3) + 1;
                        int fbpId = (((round / 3) - 1) % 2) + 1;
                        var canvas = host.Main.Dynamic.World.CutsceneCanvas;

                        bool running = cutscenePlayer.StartRngPlayback(
                            new RngPlaybackSpec(rngId, StartFrame: 0, EndFrame: 1, SpeedFps: 16),
                            canvas,
                            needToFadeIn: false);
                        if (running)
                            cutscenePlayer.AdvanceRngPlayback(deltaMs: 500);
                        cutscenePlayer.StopRngPlayback();

                        AssertThat(cutscenePlayer.ShowFbpImmediate(fbpId, canvas)).IsTrue();
                        if (firstCutsceneBuffer is null)
                        {
                            firstCutsceneBuffer = cutscenePlayer.CanvasRg8Buffer;
                            firstCutsceneImage = cutscenePlayer.CanvasRg8Image;
                            AssertThat(firstCutsceneBuffer).IsNotNull();
                            AssertThat(firstCutsceneImage).IsNotNull();
                        }
                        else
                        {
                            AssertThat(ReferenceEquals(firstCutsceneBuffer, cutscenePlayer.CanvasRg8Buffer)).IsTrue();
                            AssertThat(ReferenceEquals(firstCutsceneImage, cutscenePlayer.CanvasRg8Image)).IsTrue();
                        }
                        cutscenePlayer.ClearOverlay();
                    }

                    // Settle one UpdateCompleted tick so audio sync & rendering complete cleanly
                    int targetUpdates = host.Updates + 1;
                    await host.Wait(() => host.Updates >= targetUpdates);
                    host.AssertHealthy();

                    var snap = ProbeSnapshot.Capture(host.Main, host.Updates);
                    long relOrphans = snap.PerfOrphanNodeCount - orphansBefore;
                    samples.Add(new SoakRoundSample(
                        Round: round,
                        Chapter: $"S{expectedSceneId}",
                        SceneId: expectedSceneId,
                        MapId: host.Main.ActiveScene!.MapId,
                        NightPalette: night,
                        StaticMemoryBytes: snap.PerfStaticMemoryBytes,
                        OrphanNodeCount: relOrphans,
                        NodeCount: snap.PerfNodeCount,
                        VideoMemBytes: snap.PerfVideoMemBytes,
                        GcHeapBytes: snap.PerfGcHeapBytes,
                        ActiveSceneDisposedCount: host.Main.ActiveSceneDisposedCount,
                        LastSceneSwitchMs: host.Main.LastSceneSwitchMs));
                }

                finalBuilds = worldManifest.ResidentIndexedTextureBuildCount;
                finalCacheHits = worldManifest.ResidentIndexedTextureCacheHits;
                finalDisposedCount = host.Main.ActiveSceneDisposedCount;

                // Bounded cache invariants
                AssertThat(audioManifest.CachedBgmCount).IsLessEqual(audioManifest.MaxCachedBgmTracks);
                AssertThat(audioManifest.BgmEvictionCount).IsGreater(0);
                AssertThat(audioManifest.CachedSfxCount).IsLessEqual(audioManifest.MaxCachedSfxTracks);
                AssertThat(cutsceneManifest.CachedRngCount).IsLessEqual(cutsceneManifest.MaxCachedRngMovies);
                AssertThat(cutsceneManifest.RngEvictionCount).IsGreater(0);
                AssertThat(cutsceneManifest.CachedFbpCount).IsLessEqual(cutsceneManifest.MaxCachedFbpImages);
                AssertThat(worldManifest.PaletteLoadDiskCount).IsLessEqual(2);
                AssertThat(worldManifest.PaletteCacheHitCount).IsGreaterEqual(25);

                finalScope = host.Main.ActiveScene!;
                finalMapNode = finalScope.MapScene;
            }

            AssertThat(finalScope!.IsDisposed).IsTrue();
            AssertThat(GodotObject.IsInstanceValid(finalMapNode!)).IsFalse();

            long finalOrphansAfterDispose = GetOrphanNodeCount() - orphansBefore;
            long maxRelOrphans = samples.Max(s => s.OrphanNodeCount);
            double p95Ms = SoakMetrics.ComputePercentile(samples.Select(s => s.LastSceneSwitchMs).ToArray(), 95.0);
            long round5Nodes = samples[4].NodeCount;
            long round30Nodes = samples[^1].NodeCount;

            GD.Print($"PAL_M10B6_T1_SOAK:rounds={samples.Count};orphans={maxRelOrphans};postDisposeOrphans={finalOrphansAfterDispose};disposed={finalDisposedCount};p95Ms={p95Ms:F2};cacheHits={finalCacheHits};nodeR5={round5Nodes};nodeR30={round30Nodes}");

            // Hard assertions per M10-B6 (#347)
            AssertThat(maxRelOrphans).IsEqual(0L);
            AssertThat(finalOrphansAfterDispose).IsEqual(0L);
            AssertThat(finalDisposedCount).IsGreaterEqual(30);
            AssertThat(round30Nodes).IsLessEqual(round5Nodes + 4);
            AssertThat(finalBuilds).IsEqual(initialBuilds);
            AssertThat(finalCacheHits).IsGreaterEqual(25);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    private static string BuildSyntheticAudioManifest(string rootUri, int bgmCount, int sfxCount)
    {
        string bgmDir = ProjectSettings.GlobalizePath(rootUri + "/Audio/Bgm");
        string sfxDir = ProjectSettings.GlobalizePath(rootUri + "/Audio/Sfx");
        Directory.CreateDirectory(bgmDir);
        Directory.CreateDirectory(sfxDir);

        const int sampleRate = 22050;
        const int sampleCount = 256;
        byte[] pcm = new byte[sampleCount * 2];

        var manifest = new PalAudioManifest
        {
            FormatVersion = 1,
            BundleSha256 = FakeSha,
        };

        for (int id = 1; id <= bgmCount; id++)
        {
            string uri = $"{rootUri}/Audio/Bgm/bgm_{id:D4}.res";
            var stream = new AudioStreamWav
            {
                Format = AudioStreamWav.FormatEnum.Format16Bits,
                Stereo = false,
                MixRate = sampleRate,
                LoopMode = AudioStreamWav.LoopModeEnum.Forward,
                LoopBegin = 0,
                LoopEnd = sampleCount,
                Data = pcm,
            };
            Error err = ResourceSaver.Save(stream, uri);
            if (err != Error.Ok) throw new IOException($"Failed to save synthetic BGM {uri}: {err}");

            manifest.BgmTracks.Add(new PalAudioTrackRecord
            {
                TrackId = id,
                StreamUri = uri,
                SampleRate = sampleRate,
                SampleCount = sampleCount,
                LoopEnabled = true,
                LoopBeginSample = 0,
                LoopEndSample = sampleCount,
            });
            manifest.BgmStreamUris[id] = uri;
        }

        for (int id = 1; id <= sfxCount; id++)
        {
            string uri = $"{rootUri}/Audio/Sfx/sfx_{id:D4}.res";
            var stream = new AudioStreamWav
            {
                Format = AudioStreamWav.FormatEnum.Format16Bits,
                Stereo = false,
                MixRate = sampleRate,
                LoopMode = AudioStreamWav.LoopModeEnum.Disabled,
                LoopBegin = 0,
                LoopEnd = 0,
                Data = pcm,
            };
            Error err = ResourceSaver.Save(stream, uri);
            if (err != Error.Ok) throw new IOException($"Failed to save synthetic SFX {uri}: {err}");

            manifest.SfxTracks.Add(new PalAudioTrackRecord
            {
                TrackId = id,
                StreamUri = uri,
                SampleRate = sampleRate,
                SampleCount = sampleCount,
                LoopEnabled = false,
                LoopBeginSample = 0,
                LoopEndSample = 0,
            });
            manifest.SfxStreamUris[id] = uri;
        }

        string manifestUri = rootUri + "/Audio/PalAudioManifest.tres";
        Error manifestErr = ResourceSaver.Save(manifest, manifestUri);
        if (manifestErr != Error.Ok) throw new IOException($"Failed to save synthetic audio manifest {manifestUri}: {manifestErr}");
        return manifestUri;
    }

    private static string BuildSyntheticCutsceneManifest(string rootUri, int rngCount, int fbpCount)
    {
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(rootUri + "/Cutscenes/Rng"));
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(rootUri + "/Cutscenes/Fbp"));

        var manifest = new PalCutsceneManifest
        {
            FormatVersion = 1,
            BundleSha256 = FakeSha,
        };

        for (int id = 1; id <= rngCount; id++)
        {
            byte c0 = (byte)(100 + id);
            byte c1 = (byte)(120 + id);
            byte[] frame0 = [0x06, c0, c1, 0x00];
            byte[] frame1 = [0x02, 0x06, c1, c0, 0x13];
            byte[] blob = [.. frame0, .. frame1];

            string uri = $"{rootUri}/Cutscenes/Rng/rng_{id:D4}.res";
            var movie = new PalRngMovie
            {
                MovieId = id,
                Width = PalFbpImage.ExpectedWidth,
                Height = PalFbpImage.ExpectedHeight,
                FrameCount = 2,
                FrameOffsets = [0, frame0.Length, blob.Length],
                FrameBytecodeBlob = blob,
            };
            Error err = ResourceSaver.Save(movie, uri);
            if (err != Error.Ok) throw new IOException($"Failed to save synthetic RNG {uri}: {err}");

            manifest.RngMovieUris[id] = uri;
            manifest.RngFrameCounts[id] = 2;
        }

        for (int id = 1; id <= fbpCount; id++)
        {
            byte[] indices = new byte[PalFbpImage.ExpectedByteLength];
            Array.Fill(indices, (byte)(id & 0xFF));

            string uri = $"{rootUri}/Cutscenes/Fbp/fbp_{id:D4}.res";
            var fbp = new PalFbpImage
            {
                FbpId = id,
                Width = PalFbpImage.ExpectedWidth,
                Height = PalFbpImage.ExpectedHeight,
                Indices = indices,
            };
            Error err = ResourceSaver.Save(fbp, uri);
            if (err != Error.Ok) throw new IOException($"Failed to save synthetic FBP {uri}: {err}");

            manifest.FbpImageUris[id] = uri;
        }

        string manifestUri = rootUri + "/Cutscenes/PalCutsceneManifest.tres";
        Error manifestErr = ResourceSaver.Save(manifest, manifestUri);
        if (manifestErr != Error.Ok) throw new IOException($"Failed to save synthetic cutscene manifest {manifestUri}: {manifestErr}");
        return manifestUri;
    }

    internal static long GetOrphanNodeCount() =>
        Convert.ToInt64(Math.Round(Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount)));

    internal static void CleanupNamespace(string saveRoot)
    {
        string osPath = ProjectSettings.GlobalizePath(saveRoot);
        if (Directory.Exists(osPath))
            Directory.Delete(osPath, recursive: true);
    }
}

/// <summary>M10-B6 (#347) T3 real-asset GPU soak test (>= 20 rounds):
/// Runs on prepared --scope full real assets via e2e-gpu.runsettings (excluded from headless test game).
/// Cycles 20 real cross-chapter scene switches via seed_save + real System Menu Load across all 8 chapter
/// checkpoints (C1..C8, covering diverse maps, parties, day/night palettes, and BGM) plus periodic real
/// RNG/FBP cutscene presentations, enforces PRD memory/latency thresholds, and emits a sanitized JSON report.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("E2E"), TestCategory("RealAssets")]
public class RealAssetSoakLifecycleTests
{
    private const int T3Rounds = 20;

    private static readonly (string Chapter, string TemplateRelPath, int ExpectedSceneId, bool ExpectedNightPalette)[] ChapterTemplates =
    [
        ("C1", "Templates/c1-yuhang.json", 2, false),
        ("C2", "Templates/c2-suzhou.json", 40, false),
        ("C3", "Templates/c3-baihe-yangzhou.json", 76, true),
        ("C4", "Templates/c4-jingcheng.json", 120, false),
        ("C5", "Templates/c5-shushan-suoyaota.json", 160, false),
        ("C6", "Templates/c6-shenggu-dali.json", 205, false),
        ("C7", "Templates/c7-miaojiang-final.json", 260, false),
        ("C8", "Templates/c8-ending.json", 280, false),
    ];

    [TestCase(Timeout = 300000)]
    public async Task T3_real_full_assets_gpu_20_round_soak_meets_memory_growth_and_p95_switch_thresholds()
    {
        RequireRealFullAssetsPrepared();

        string saveRoot = "user://m10-b6-t3-soak-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.FromArguments(
            "--world-manifest", GameSceneConfiguration.DefaultWorldManifestUri,
            "--dialogue-directory", GameSceneConfiguration.DefaultDialogueDirectoryUri,
            "--audio-manifest", GameSceneConfiguration.DefaultAudioManifestUri,
            "--cutscene-manifest", GameSceneConfiguration.DefaultCutsceneManifestUri,
            "--campaign-data", GameSceneConfiguration.DefaultCampaignDataUri,
            "--story-language", "zh-Hans",
            "--save-directory", saveRoot,
            "--battle-seed", "1",
            "--title-menu");

        long orphansBefore = SoakLifecycleTests.GetOrphanNodeCount();
        var samples = new List<SoakRoundSample>(T3Rounds);
        string manifestSha = "";
        int finalDisposedCount = 0;
        int residentBuilds = 0;
        int residentHits = 0;
        int paletteDiskLoads = 0;
        int paletteCacheHits = 0;
        int cachedBgmCount = 0;
        int bgmEvictionCount = 0;
        int cachedSfxCount = 0;
        int sfxEvictionCount = 0;
        int cachedRngCount = 0;
        int rngEvictionCount = 0;
        int cachedFbpCount = 0;
        int fbpEvictionCount = 0;
        int cachedMgoCount = 0;
        long finalOrphansAfterDispose = 0;

        try
        {
            using (var host = new MultiSceneWorldHostTests.WorldHost(selection))
            {
                host.AssertHealthy();
                await host.Wait(() => host.Updates >= 1 && host.Main.TitleMenuSnapshot is not null, maxFrames: 600);
                manifestSha = host.Main.SaveContentIdentity ?? "";

                // Bootstrap into C1 (Scene 2) via real Title Menu Load so no Scene 1 onEnter intro blocks exploration.
                var initWrite = YamlE2ERunner.SeedSaveFromTemplate(
                    host.Main, ChapterTemplates[0].TemplateRelPath, slot: 1, saveNamespace: saveRoot);
                AssertThat(initWrite.Published).IsTrue();

                await LoadSlotFromTitleMenu(host, expectedSceneId: ChapterTemplates[0].ExpectedSceneId);

                var cutsceneManifest = host.Main.WorldCutsceneManifest;
                var cutscenePlayer = host.Main.WorldCutscenePlayer;
                int[] availableRngIds = cutsceneManifest?.RngMovieUris.Keys.OrderBy(k => k).ToArray() ?? [];
                int[] availableFbpIds = cutsceneManifest?.FbpImageUris.Keys.OrderBy(k => k).ToArray() ?? [];

                for (int round = 1; round <= T3Rounds; round++)
                {
                    // Start at index 1 (C2) so every round switches to a strictly different real scene (2->40->76->120->160->205->260->280->2->...).
                    var target = ChapterTemplates[round % ChapterTemplates.Length];

                    var departingScope = host.Main.ActiveScene!;
                    int switchesBefore = host.Main.WorldSceneSwitches;
                    int disposedBefore = host.Main.ActiveSceneDisposedCount;

                    var seeded = YamlE2ERunner.SeedSaveFromTemplate(
                        host.Main, target.TemplateRelPath, slot: 1, saveNamespace: saveRoot);
                    AssertThat(seeded.Published).IsTrue();

                    await LoadSlotViaSystemMenu(host, slot: 1, expectedSceneId: target.ExpectedSceneId, expectedSwitches: switchesBefore + 1);

                    AssertThat(departingScope.IsDisposed).IsTrue();
                    AssertThat(host.Main.ActiveSceneDisposedCount).IsGreaterEqual(disposedBefore + 1);
                    AssertThat(host.Main.WorldLoadFailureTerminal).IsFalse();

                    // Periodically exercise real RNG/FBP cutscene presentation on GPU and clear overlay cleanly.
                    if (round % 4 == 0 && cutscenePlayer is not null)
                    {
                        var canvas = host.Main.Dynamic!.World.CutsceneCanvas;
                        if (availableRngIds.Length > 0)
                        {
                            int rngId = availableRngIds[((round / 4) - 1) % availableRngIds.Length];
                            bool running = cutscenePlayer.StartRngPlayback(
                                new RngPlaybackSpec(rngId, StartFrame: 0, EndFrame: 2, SpeedFps: 16),
                                canvas,
                                needToFadeIn: false);
                            if (running)
                                cutscenePlayer.AdvanceRngPlayback(deltaMs: 100);
                            cutscenePlayer.StopRngPlayback();
                        }
                        if (availableFbpIds.Length > 0)
                        {
                            int fbpId = availableFbpIds[((round / 4) - 1) % availableFbpIds.Length];
                            cutscenePlayer.ShowFbpImmediate(fbpId, canvas);
                        }
                        cutscenePlayer.ClearOverlay();
                    }

                    // Settle one UpdateCompleted tick after scene switch + cutscene overlay clear.
                    int targetUpdates = host.Updates + 1;
                    await host.Wait(() => host.Updates >= targetUpdates, maxFrames: 600);
                    host.AssertHealthy();

                    var snap = ProbeSnapshot.Capture(host.Main, host.Updates);
                    long relOrphans = snap.PerfOrphanNodeCount - orphansBefore;
                    samples.Add(new SoakRoundSample(
                        Round: round,
                        Chapter: target.Chapter,
                        SceneId: target.ExpectedSceneId,
                        MapId: host.Main.ActiveScene!.MapId,
                        NightPalette: host.Main.WorldAppliedNightPalette,
                        StaticMemoryBytes: snap.PerfStaticMemoryBytes,
                        OrphanNodeCount: relOrphans,
                        NodeCount: snap.PerfNodeCount,
                        VideoMemBytes: snap.PerfVideoMemBytes,
                        GcHeapBytes: snap.PerfGcHeapBytes,
                        ActiveSceneDisposedCount: host.Main.ActiveSceneDisposedCount,
                        LastSceneSwitchMs: host.Main.LastSceneSwitchMs));
                }

                finalDisposedCount = host.Main.ActiveSceneDisposedCount;
                if (host.Main.WorldManifest is { } wm)
                {
                    residentBuilds = wm.ResidentIndexedTextureBuildCount;
                    residentHits = wm.ResidentIndexedTextureCacheHits;
                    paletteDiskLoads = wm.PaletteLoadDiskCount;
                    paletteCacheHits = wm.PaletteCacheHitCount;
                }
                if (host.Main.AudioHost?.Manifest is { } am)
                {
                    cachedBgmCount = am.CachedBgmCount;
                    bgmEvictionCount = am.BgmEvictionCount;
                    cachedSfxCount = am.CachedSfxCount;
                    sfxEvictionCount = am.SfxEvictionCount;
                }
                if (cutsceneManifest is not null)
                {
                    cachedRngCount = cutsceneManifest.CachedRngCount;
                    rngEvictionCount = cutsceneManifest.RngEvictionCount;
                    cachedFbpCount = cutsceneManifest.CachedFbpCount;
                    fbpEvictionCount = cutsceneManifest.FbpEvictionCount;
                    cachedMgoCount = cutsceneManifest.CachedMgoCount;
                }
            }

            finalOrphansAfterDispose = SoakLifecycleTests.GetOrphanNodeCount() - orphansBefore;

            long baselineStaticMem = samples[4].StaticMemoryBytes;
            long finalStaticMem = samples[^1].StaticMemoryBytes;
            double staticMemGrowthPercent = baselineStaticMem > 0
                ? ((finalStaticMem - baselineStaticMem) / (double)baselineStaticMem) * 100.0
                : 0.0;

            double[] switchTimes = samples.Select(s => s.LastSceneSwitchMs).ToArray();
            double switchP50Ms = SoakMetrics.ComputePercentile(switchTimes, 50.0);
            double switchP95Ms = SoakMetrics.ComputePercentile(switchTimes, 95.0);
            double switchMaxMs = switchTimes.Length > 0 ? switchTimes.Max() : 0.0;
            long maxRelOrphans = samples.Max(s => s.OrphanNodeCount);
            long round5Nodes = samples[4].NodeCount;
            long round20Nodes = samples[^1].NodeCount;

            string reportPath = ResolveReportPath();
            WriteSanitizedReport(
                reportPath,
                manifestSha,
                samples,
                baselineStaticMem,
                finalStaticMem,
                staticMemGrowthPercent,
                switchP50Ms,
                switchP95Ms,
                switchMaxMs,
                maxRelOrphans,
                finalOrphansAfterDispose,
                round5Nodes,
                round20Nodes,
                finalDisposedCount,
                residentBuilds,
                residentHits,
                paletteDiskLoads,
                paletteCacheHits,
                cachedBgmCount,
                bgmEvictionCount,
                cachedSfxCount,
                sfxEvictionCount,
                cachedRngCount,
                rngEvictionCount,
                cachedFbpCount,
                fbpEvictionCount,
                cachedMgoCount);

            GD.Print(
                $"PAL_M10B6_T3_SOAK:rounds={samples.Count};orphans={maxRelOrphans};postDisposeOrphans={finalOrphansAfterDispose};" +
                $"disposed={finalDisposedCount};nodeR5={round5Nodes};nodeR20={round20Nodes};" +
                $"staticMemR5={baselineStaticMem};staticMemR20={finalStaticMem};staticGrowthPct={staticMemGrowthPercent:F2};" +
                $"p50Ms={switchP50Ms:F2};p95Ms={switchP95Ms:F2};maxMs={switchMaxMs:F2}");

            // Hard assertions per PRD & docs/milestones/m10/plan.md (#347)
            AssertThat(maxRelOrphans).IsEqual(0L);
            AssertThat(finalOrphansAfterDispose).IsEqual(0L);
            AssertThat(finalDisposedCount).IsGreaterEqual(20);
            AssertThat(round20Nodes).IsLessEqual(round5Nodes + 8);
            AssertThat(staticMemGrowthPercent).IsLessEqual(10.0);
            AssertThat(switchP95Ms).IsLess(500.0);
        }
        finally
        {
            SoakLifecycleTests.CleanupNamespace(saveRoot);
        }
    }

    private static void RequireRealFullAssetsPrepared()
    {
        string dialogueDir = GameSceneConfiguration.DefaultDialogueDirectoryUri.TrimEnd('/');
        string[] required =
        [
            GameSceneConfiguration.DefaultWorldManifestUri,
            $"{dialogueDir}/Font.tres",
            $"{dialogueDir}/Language.zh-Hans.tres",
            GameSceneConfiguration.DefaultAudioManifestUri,
            GameSceneConfiguration.DefaultCutsceneManifestUri,
            GameSceneConfiguration.DefaultCampaignDataUri,
        ];
        string[] missing = required.Where(uri => !ResourceLoader.Exists(uri)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidDataException(
                "T3 real-asset soak requires prepared --scope full native assets, but missing: " +
                string.Join(", ", missing) +
                ". Run `./pal.ps1 assets prepare --scope full` first.");
        }
    }

    private static async Task LoadSlotFromTitleMenu(MultiSceneWorldHostTests.WorldHost host, int expectedSceneId)
    {
        while (host.Main.TitleMenuSnapshot!.Phase != TitleMenuPhase.MainMenu)
        {
            var prevPhase = host.Main.TitleMenuSnapshot.Phase;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase != prevPhase, maxFrames: 600);
        }

        if (host.Main.TitleMenuSnapshot.SelectedOption != TitleMenuOption.LoadGame)
        {
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.LoadGame, maxFrames: 300);
        }

        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect
            && host.Main.TitleMenuSnapshot.SelectedLoadSlot == 1, maxFrames: 300);

        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing
            && host.Main.Dynamic!.World.SceneId == expectedSceneId
            && host.Main.CurrentRecoverySlot == 1, maxFrames: 600);
    }

    private static async Task LoadSlotViaSystemMenu(
        MultiSceneWorldHostTests.WorldHost host,
        int slot,
        int expectedSceneId,
        int expectedSwitches)
    {
        var menu = host.Main.Menu!;
        host.Tap(Key.Escape);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu, maxFrames: 300);

        int guard = 0;
        while (menu.Entries[menu.SelectedEntry].Page != ExplorationMenuPage.System && guard++ < menu.Entries.Count + 2)
        {
            int prev = menu.SelectedEntry;
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedEntry != prev, maxFrames: 300);
        }
        AssertThat(menu.Entries[menu.SelectedEntry].Page).IsEqual(ExplorationMenuPage.System);

        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemItems, maxFrames: 300);

        if (menu.SelectedSystemItem != 1)
        {
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedSystemItem == 1, maxFrames: 300);
        }

        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemMenu
            && menu.SystemIntent == ExplorationSystemIntent.Load, maxFrames: 300);

        while (menu.SelectedSaveSlot < slot)
        {
            int cur = menu.SelectedSaveSlot;
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedSaveSlot > cur, maxFrames: 300);
        }
        while (menu.SelectedSaveSlot > slot)
        {
            int cur = menu.SelectedSaveSlot;
            host.Tap(Key.Up);
            await host.Wait(() => menu.SelectedSaveSlot < cur, maxFrames: 300);
        }

        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed
            && host.Main.Dynamic!.World.SceneId == expectedSceneId
            && host.Main.WorldSceneSwitches == expectedSwitches
            && !host.Main.Dynamic.World.EnteringScene, maxFrames: 600);
    }

    private static string ResolveReportPath()
    {
        string envPath = OS.GetEnvironment("PAL_M10B6_REPORT_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
            return Path.GetFullPath(envPath);

        string projectDir = ProjectSettings.GlobalizePath("res://");
        return Path.GetFullPath(Path.Combine(projectDir, "..", "..", ".artifacts", "pal", "m10b6-soak-report.json"));
    }

    private static void WriteSanitizedReport(
        string reportPath,
        string manifestSha256,
        IReadOnlyList<SoakRoundSample> samples,
        long baselineStaticMem,
        long finalStaticMem,
        double staticMemGrowthPercent,
        double switchP50Ms,
        double switchP95Ms,
        double switchMaxMs,
        long maxRelOrphans,
        long finalOrphansAfterDispose,
        long round5Nodes,
        long round20Nodes,
        int activeSceneDisposedCount,
        int residentBuilds,
        int residentHits,
        int paletteDiskLoads,
        int paletteCacheHits,
        int cachedBgmCount,
        int bgmEvictionCount,
        int cachedSfxCount,
        int sfxEvictionCount,
        int cachedRngCount,
        int rngEvictionCount,
        int cachedFbpCount,
        int fbpEvictionCount,
        int cachedMgoCount)
    {
        string? dir = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var report = new
        {
            schemaVersion = 1,
            suite = "M10-B6-T3-GPU-Soak",
            commitSha = OS.GetEnvironment("PAL_E2E_COMMIT_SHA") ?? "",
            manifestSha256,
            rounds = samples.Count,
            thresholds = new
            {
                maxOrphanNodeCount = 0,
                minActiveSceneDisposedCount = 20,
                maxNodeDriftFromRound5 = 8,
                maxStaticMemGrowthPercent = 10.0,
                maxSwitchP95Ms = 500.0,
            },
            summary = new
            {
                baselineRound5StaticMemoryBytes = baselineStaticMem,
                finalRound20StaticMemoryBytes = finalStaticMem,
                staticMemGrowthPercent = Math.Round(staticMemGrowthPercent, 4),
                switchP50Ms = Math.Round(switchP50Ms, 3),
                switchP95Ms = Math.Round(switchP95Ms, 3),
                switchMaxMs = Math.Round(switchMaxMs, 3),
                maxRelativeOrphanNodeCount = maxRelOrphans,
                finalOrphanNodeCountAfterDispose = finalOrphansAfterDispose,
                round5NodeCount = round5Nodes,
                round20NodeCount = round20Nodes,
                activeSceneDisposedCount,
                residentIndexedTextureBuildCount = residentBuilds,
                residentIndexedTextureCacheHits = residentHits,
                paletteLoadDiskCount = paletteDiskLoads,
                paletteCacheHitCount = paletteCacheHits,
                cachedBgmCount,
                bgmEvictionCount,
                cachedSfxCount,
                sfxEvictionCount,
                cachedRngCount,
                rngEvictionCount,
                cachedFbpCount,
                fbpEvictionCount,
                cachedMgoCount,
            },
            samples = samples.Select(s => new
            {
                round = s.Round,
                chapter = s.Chapter,
                sceneId = s.SceneId,
                mapId = s.MapId,
                nightPalette = s.NightPalette,
                staticMemoryBytes = s.StaticMemoryBytes,
                orphanNodeCount = s.OrphanNodeCount,
                nodeCount = s.NodeCount,
                videoMemBytes = s.VideoMemBytes,
                gcHeapBytes = s.GcHeapBytes,
                activeSceneDisposedCount = s.ActiveSceneDisposedCount,
                lastSceneSwitchMs = Math.Round(s.LastSceneSwitchMs, 3),
            }).ToArray(),
        };

        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(reportPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}

internal readonly record struct SoakRoundSample(
    int Round,
    string Chapter,
    int SceneId,
    int MapId,
    bool NightPalette,
    long StaticMemoryBytes,
    long OrphanNodeCount,
    long NodeCount,
    long VideoMemBytes,
    long GcHeapBytes,
    int ActiveSceneDisposedCount,
    double LastSceneSwitchMs);

internal static class SoakMetrics
{
    internal static double ComputePercentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0)
            return 0.0;
        double[] sorted = values.OrderBy(v => v).ToArray();
        int index = (int)Math.Ceiling(percentile / 100.0 * sorted.Length) - 1;
        index = Math.Clamp(index, 0, sorted.Length - 1);
        return sorted[index];
    }
}
