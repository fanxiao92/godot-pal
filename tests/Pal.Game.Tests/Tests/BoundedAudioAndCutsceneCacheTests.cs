using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Cutscene;
using Pal.Extract;
using Pal.Game.Audio;
using Pal.Game.Cutscene;
using Pal.Game.Editor;
using Pal.Game.Profiles;
using Pal.Game.Rendering;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-B2 (#343, R1-R2) Headless integration tests verifying bounded LRU caches for
/// NativeAudioManifest (BGM count cap, SFX count &amp; byte budget) and NativeCutsceneManifest
/// (RNG/FBP/MGO caps + ClearTransientCache), clean reload/replay after eviction, and
/// bounded deduplicated AVI fallbacks in PalCutscenePlayer.</summary>
[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Audio")]
[TestCategory("Cutscene")]
public class BoundedAudioAndCutsceneCacheTests
{
    [TestCase(Timeout = 20000)]
    public async Task Audio_manifest_bounds_bgm_and_sfx_caches_with_lru_eviction_and_replays_evicted_tracks_cleanly()
    {
        using var audio = new SyntheticAudioBundleFixture(
            bgmSpecs:
            [
                (1, 22050, 1000, 200, 1000),
                (2, 22050, 1000, 200, 1000),
                (3, 22050, 1000, 200, 1000),
                (4, 22050, 1000, 200, 1000),
                (5, 22050, 1000, 200, 1000),
                (6, 22050, 1000, 200, 1000),
            ],
            sfxSpecs:
            [
                (11, 22050, 1000),
                (12, 22050, 1000),
                (13, 22050, 1000),
                (14, 22050, 1000),
                (15, 22050, 1000),
            ]);

        // Verify defaults first
        var defaultManifest = NativeAudioManifest.Load(audio.ManifestUri);
        AssertThat(defaultManifest.MaxCachedBgmTracks).IsEqual(NativeAudioManifest.DefaultMaxCachedBgmTracks);
        AssertThat(defaultManifest.MaxCachedSfxTracks).IsEqual(NativeAudioManifest.DefaultMaxCachedSfxTracks);
        AssertThat(defaultManifest.MaxCachedSfxBytes).IsEqual(NativeAudioManifest.DefaultMaxCachedSfxBytes);

        // Configure tight count limits for deterministic LRU eviction testing
        var manifest = NativeAudioManifest.Load(
            audio.ManifestUri,
            maxCachedBgmTracks: 3,
            maxCachedSfxTracks: 3,
            maxCachedSfxBytes: 1024 * 1024);

        // Load BGM 1, 2, 3 -> fills cache without eviction
        AssertThat(manifest.LoadBgmStream(1)).IsNotNull();
        AssertThat(manifest.LoadBgmStream(2)).IsNotNull();
        AssertThat(manifest.LoadBgmStream(3)).IsNotNull();
        AssertThat(manifest.CachedBgmCount).IsEqual(3);
        AssertThat(manifest.BgmEvictionCount).IsEqual(0);

        // Touch BGM 1 to promote it to MRU so BGM 2 becomes LRU
        AssertThat(manifest.LoadBgmStream(1)).IsNotNull();
        AssertThat(manifest.BgmEvictionCount).IsEqual(0);

        // Load BGM 4, 5, 6 -> triggers 3 evictions while keeping CachedBgmCount <= MaxCachedBgmTracks
        for (int id = 4; id <= 6; id++)
        {
            AudioStreamWav? stream = manifest.LoadBgmStream(id);
            AssertThat(stream).IsNotNull();
            AssertThat(manifest.CachedBgmCount).IsLessEqual(manifest.MaxCachedBgmTracks);
        }
        AssertThat(manifest.CachedBgmCount).IsEqual(3);
        AssertThat(manifest.BgmEvictionCount).IsEqual(3);

        // Load SFX 11..15 -> triggers 2 count-based evictions while keeping CachedSfxCount <= 3
        long expectedQoaBytesPerSfx = QoaContainer.ComputeMonoEncodedByteLength(1000);
        for (int id = 11; id <= 15; id++)
        {
            AudioStreamWav? sfx = manifest.LoadSfxStream(id);
            AssertThat(sfx).IsNotNull();
            AssertThat(sfx!.Format).IsEqual(AudioStreamWav.FormatEnum.Qoa);
            AssertThat(manifest.CachedSfxCount).IsLessEqual(manifest.MaxCachedSfxTracks);
        }
        AssertThat(manifest.CachedSfxCount).IsEqual(3);
        AssertThat(manifest.SfxEvictionCount).IsEqual(2);
        AssertThat(manifest.CachedSfxBytes).IsEqual(3L * expectedQoaBytesPerSfx);

        // Replay evicted BGM 2 and evicted SFX 11 via PalAudioHost under --audio-driver Dummy
        var state = new AudioStateMachine();
        var host = new PalAudioHost(sfxPoolSize: 4);
        using var runner = ISceneRunner.Load(host, autoFree: true);
        await runner.AwaitIdleFrame();

        host.Bind(state, manifest);
        int bgmEvictionsBeforeReplay = manifest.BgmEvictionCount;
        int sfxEvictionsBeforeReplay = manifest.SfxEvictionCount;

        state.ApplySetMusic(2, 0);
        state.PlaySound(11, AudioSoundSource.Script, "EvictedReplay");
        host.Sync(0.0);

        PalAudioHostSnapshot snap = host.GetSnapshot();
        AssertThat(snap.CurrentBgmId).IsEqual(2);
        AssertThat(snap.IsPlaying).IsTrue();
        AssertThat(snap.BgmStreamLoaded).IsTrue();
        AssertThat(snap.BgmStreamUri).EndsWith("/Bgm/bgm_0002.res");
        AssertThat(snap.TotalSfxDispatched).IsEqual(1L);
        AssertThat(snap.RecentSfxEvents[0].SoundId).IsEqual(11);
        AssertThat(snap.RecentSfxEvents[0].StreamLoaded).IsTrue();
        AssertThat(snap.RecentSfxEvents[0].StreamUri).EndsWith("/Sfx/sfx_0011.res");

        // Evicted tracks were reloaded from .res (evicting current LRU entries) with exact payloads preserved
        AssertThat(manifest.BgmEvictionCount).IsEqual(bgmEvictionsBeforeReplay + 1);
        AssertThat(manifest.SfxEvictionCount).IsEqual(sfxEvictionsBeforeReplay + 1);
        AssertThat(manifest.CachedBgmCount).IsEqual(3);
        AssertThat(manifest.CachedSfxCount).IsEqual(3);
        AssertThat(manifest.LoadBgmStream(2)!.Data.SequenceEqual(audio.ExpectedBgmPcm[2])).IsTrue();
        AssertThat(manifest.LoadSfxStream(11)!.Data.SequenceEqual(audio.ExpectedSfxQoa[11])).IsTrue();

        // Byte-budget enforcement on SFX (each QOA SFX is 432 bytes; cap at 960 bytes -> max 2 cached)
        manifest.ClearTransientCache();
        AssertThat(manifest.CachedBgmCount).IsEqual(0);
        AssertThat(manifest.CachedSfxCount).IsEqual(0);
        AssertThat(manifest.CachedSfxBytes).IsEqual(0L);

        manifest.MaxCachedSfxTracks = 16;
        manifest.MaxCachedSfxBytes = expectedQoaBytesPerSfx * 2 + 100;
        int evictionsBeforeByteTest = manifest.SfxEvictionCount;
        for (int id = 11; id <= 15; id++)
        {
            AudioStreamWav? sfx = manifest.LoadSfxStream(id);
            AssertThat(sfx).IsNotNull();
            AssertThat(manifest.CachedSfxBytes).IsLessEqual(manifest.MaxCachedSfxBytes);
            AssertThat(manifest.CachedSfxCount).IsLessEqual(2);
        }
        AssertThat(manifest.SfxEvictionCount).IsGreaterEqual(evictionsBeforeByteTest + 3);

        // Reloading evicted SFX 11 still succeeds with byte budget respected
        AudioStreamWav reloadedSfx11 = manifest.LoadSfxStream(11)!;
        AssertThat(reloadedSfx11.Data.SequenceEqual(audio.ExpectedSfxQoa[11])).IsTrue();
        AssertThat(manifest.CachedSfxBytes).IsLessEqual(manifest.MaxCachedSfxBytes);
    }

    [TestCase(Timeout = 20000)]
    public void Cutscene_manifest_bounds_rng_fbp_mgo_caches_and_replays_evicted_assets_cleanly()
    {
        using var cutscenes = new SyntheticCutsceneBundleFixture(
            rngIds: [1, 2, 3, 4],
            fbpIds: [10, 11, 12, 13, 14],
            mgoIds: [20, 21, 22, 23, 24]);

        var manifest = NativeCutsceneManifest.Load(
            cutscenes.ManifestUri,
            maxCachedRngMovies: 2,
            maxCachedFbpImages: 3,
            maxCachedMgoSprites: 3);

        // 1. RNG bounded LRU cache (cap 2) + eviction + reload & playback via PalCutscenePlayer
        AssertThat(manifest.LoadRngMovie(1)).IsNotNull();
        AssertThat(manifest.LoadRngMovie(2)).IsNotNull();
        AssertThat(manifest.CachedRngCount).IsEqual(2);
        AssertThat(manifest.RngEvictionCount).IsEqual(0);

        // Promote RNG 1 so RNG 2 is evicted first
        AssertThat(manifest.LoadRngMovie(1)).IsNotNull();
        AssertThat(manifest.LoadRngMovie(3)).IsNotNull();
        AssertThat(manifest.LoadRngMovie(4)).IsNotNull();
        AssertThat(manifest.CachedRngCount).IsEqual(2);
        AssertThat(manifest.RngEvictionCount).IsEqual(2);

        // 2. FBP bounded LRU cache (cap 3)
        for (int id = 10; id <= 14; id++)
        {
            AssertThat(manifest.LoadFbpImage(id)).IsNotNull();
            AssertThat(manifest.CachedFbpCount).IsLessEqual(manifest.MaxCachedFbpImages);
        }
        AssertThat(manifest.CachedFbpCount).IsEqual(3);
        AssertThat(manifest.FbpEvictionCount).IsEqual(2);

        // 3. MGO bounded LRU cache (cap 3)
        for (int id = 20; id <= 24; id++)
        {
            AssertThat(manifest.LoadMgoSprite(id)).IsNotNull();
            AssertThat(manifest.CachedMgoCount).IsLessEqual(manifest.MaxCachedMgoSprites);
        }
        AssertThat(manifest.CachedMgoCount).IsEqual(3);
        AssertThat(manifest.MgoEvictionCount).IsEqual(2);

        // 4. Replay evicted RNG 2, evicted FBP 10, and evicted MGO 20 through PalCutscenePlayer
        var compositor = new PalOffscreenCompositor();
        using var player = new PalCutscenePlayer(compositor, manifest);
        try
        {
            var canvas = new IndexedCanvas64K();

            int rngEvictionsBefore = manifest.RngEvictionCount;
            var spec = new RngPlaybackSpec(RngId: 2, StartFrame: 0, EndFrame: 1, SpeedFps: 16);
            bool running = player.StartRngPlayback(spec, canvas, needToFadeIn: false);
            if (running)
                player.AdvanceRngPlayback(deltaMs: 500);
            AssertThat(player.RngFramesPresented).IsGreaterEqual(1);
            AssertThat(manifest.RngEvictionCount).IsEqual(rngEvictionsBefore + 1);
            AssertThat(manifest.CachedRngCount).IsEqual(2);
            // RNG 2 frame 0 writes pixel 0 = (byte)(100 + 2)
            AssertThat(canvas.Pixels[0]).IsEqual((byte)102);

            int fbpEvictionsBefore = manifest.FbpEvictionCount;
            AssertThat(player.ShowFbpImmediate(10, canvas)).IsTrue();
            AssertThat(player.FbpFramesPresented).IsEqual(1);
            AssertThat(manifest.FbpEvictionCount).IsEqual(fbpEvictionsBefore + 1);
            AssertThat(manifest.CachedFbpCount).IsEqual(3);
            AssertThat(canvas.Pixels[0]).IsEqual((byte)10);

            int mgoEvictionsBefore = manifest.MgoEvictionCount;
            PalCutsceneSprite? reloadedMgo = manifest.LoadMgoSprite(20);
            AssertThat(reloadedMgo).IsNotNull();
            AssertThat(manifest.MgoEvictionCount).IsEqual(mgoEvictionsBefore + 1);
            AssertThat(manifest.CachedMgoCount).IsEqual(3);
            PalCutsceneSpriteFrame frame0 = reloadedMgo!.GetFrame(0);
            AssertThat(frame0.Indices.Span[0]).IsEqual((byte)20);
            player.PresentWithSprites(canvas.Pixels, new CutsceneSpriteOverlay(frame0, 0, 0));
            AssertThat(player.IsOverlayVisible).IsTrue();

            // 5. ClearTransientCache releases all cached entries and subsequent loads succeed
            manifest.ClearTransientCache();
            AssertThat(manifest.CachedRngCount).IsEqual(0);
            AssertThat(manifest.CachedFbpCount).IsEqual(0);
            AssertThat(manifest.CachedMgoCount).IsEqual(0);
            AssertThat(player.ShowFbpImmediate(14, canvas)).IsTrue();
            AssertThat(manifest.CachedFbpCount).IsEqual(1);
            AssertThat(canvas.Pixels[0]).IsEqual((byte)14);
        }
        finally
        {
            compositor.Free();
        }
    }

    [TestCase(Timeout = 15000)]
    public void Cutscene_player_deduplicates_and_bounds_avi_fallback_names()
    {
        var compositor = new PalOffscreenCompositor();
        using var player = new PalCutscenePlayer(
            compositor,
            manifest: null,
            videoDirectory: "res://Assets/NonexistentVideos",
            maxAviFallbackNames: 4);
        try
        {
            // Repeated calls with same name (including differing case) stay deduplicated
            for (int i = 0; i < 20; i++)
            {
                AssertThat(player.TryStartAviPlayback("1.avi", out _)).IsFalse();
                AssertThat(player.TryStartAviPlayback("1.AVI", out _)).IsFalse();
                AssertThat(player.TryStartAviPlayback("2.avi", out _)).IsFalse();
            }
            AssertThat(player.AviFallbackNames).ContainsExactly("1.avi", "2.avi");

            // Distinct names beyond MaxAviFallbackNames (4) evict oldest and stay bounded
            for (int n = 3; n <= 10; n++)
            {
                AssertThat(player.TryStartAviPlayback($"{n}.avi", out _)).IsFalse();
                AssertThat(player.AviFallbackNames.Count).IsLessEqual(player.MaxAviFallbackNames);
            }
            AssertThat(player.AviFallbackNames).ContainsExactly("7.avi", "8.avi", "9.avi", "10.avi");

            // Reset clears recorded fallbacks cleanly
            player.Reset();
            AssertThat(player.AviFallbackNames.Count).IsEqual(0);
        }
        finally
        {
            compositor.Free();
        }
    }

    private sealed class SyntheticAudioBundleFixture : IDisposable
    {
        private readonly string inputDir;
        private readonly string outputDir;
        public string OutputUri { get; }
        public string ManifestUri => PrepareResult.ManifestUri;
        public PrepareAudioResult PrepareResult { get; }
        public Dictionary<int, byte[]> ExpectedBgmPcm { get; } = new();
        public Dictionary<int, byte[]> ExpectedSfxQoa { get; } = new();

        public SyntheticAudioBundleFixture(
            (int Id, int SampleRate, int SampleCount, int LoopBegin, int LoopEnd)[] bgmSpecs,
            (int Id, int SampleRate, int SampleCount)[] sfxSpecs)
        {
            string id = Guid.NewGuid().ToString("N");
            inputDir = Path.Combine(Path.GetTempPath(), "pal-bounded-audio-in-" + id);
            OutputUri = "res://Assets/RuntimeTests/bounded-audio-out-" + id;
            outputDir = ProjectSettings.GlobalizePath(OutputUri);

            Directory.CreateDirectory(Path.Combine(inputDir, "bgm"));
            Directory.CreateDirectory(Path.Combine(inputDir, "sfx"));

            var bgmJson = new List<object>();
            foreach (var spec in bgmSpecs)
            {
                (byte[] wav, byte[] pcm) = BuildSyntheticWav(spec.SampleRate, spec.SampleCount, 220.0 + spec.Id * 25.0);
                ExpectedBgmPcm[spec.Id] = pcm;
                string rel = $"bgm/bgm_{spec.Id:D4}.wav";
                File.WriteAllBytes(Path.Combine(inputDir, rel), wav);
                bgmJson.Add(new
                {
                    id = spec.Id,
                    wavPath = rel,
                    format = "pcm_s16le",
                    sampleRate = spec.SampleRate,
                    channels = 1,
                    bitsPerSample = 16,
                    sampleCount = spec.SampleCount,
                    durationSeconds = Math.Round(spec.SampleCount / (double)spec.SampleRate, 6),
                    loop = new { mode = "forward", renderPasses = 2, beginSample = spec.LoopBegin, endSample = spec.LoopEnd, ticksPerPass = 7, tickRateHz = 70 },
                    rhythmMode = false,
                    instrumentCount = 1,
                    sourceArchive = "mus.mkf",
                    sourceChunkBytes = 64,
                    sourceSha256 = new string('a', 64),
                    wavSha256 = Convert.ToHexStringLower(SHA256.HashData(wav))
                });
            }

            var sfxJson = new List<object>();
            foreach (var spec in sfxSpecs)
            {
                (byte[] wav, byte[] pcm) = BuildSyntheticWav(spec.SampleRate, spec.SampleCount, 600.0 + spec.Id * 15.0);
                ExpectedSfxQoa[spec.Id] = QoaEncoder.EncodeMono16Pcm(pcm, spec.SampleRate);
                string rel = $"sfx/sfx_{spec.Id:D4}.wav";
                File.WriteAllBytes(Path.Combine(inputDir, rel), wav);
                sfxJson.Add(new
                {
                    id = spec.Id,
                    wavPath = rel,
                    format = "pcm_s16le",
                    sampleRate = spec.SampleRate,
                    channels = 1,
                    bitsPerSample = 16,
                    sourceBitsPerSample = 16,
                    normalizedFrom8BitUnsigned = false,
                    sampleCount = spec.SampleCount,
                    durationSeconds = Math.Round(spec.SampleCount / (double)spec.SampleRate, 6),
                    loop = new { mode = "none", beginSample = 0, endSample = 0 },
                    sourceArchive = "sounds.mkf",
                    sourceChunkBytes = wav.Length,
                    sourceSha256 = new string('b', 64),
                    wavSha256 = Convert.ToHexStringLower(SHA256.HashData(wav))
                });
            }

            File.WriteAllText(Path.Combine(inputDir, "audio-manifest.json"), JsonSerializer.Serialize(new
            {
                formatVersion = 1,
                command = "export-audio",
                selection = new
                {
                    bgm = "explicit",
                    bgmIds = bgmSpecs.Select(s => s.Id).ToArray(),
                    sfx = "explicit",
                    sfxIds = sfxSpecs.Select(s => s.Id).ToArray()
                },
                sources = new
                {
                    musMkf = new { archive = "mus.mkf", byteLength = 512, sha256 = new string('1', 64), chunkCount = 40 },
                    soundsMkf = new { archive = "sounds.mkf", byteLength = 1024, sha256 = new string('2', 64), chunkCount = 300 }
                },
                bgm = bgmJson,
                emptyBgmIds = Array.Empty<int>(),
                sfx = sfxJson,
                emptySfxIds = Array.Empty<int>(),
                summary = new
                {
                    bgmExported = bgmSpecs.Length,
                    bgmEmpty = 0,
                    sfxExported = sfxSpecs.Length,
                    sfxEmpty = 0,
                    sfxUpgradedFrom8Bit = 0
                }
            }));

            PrepareResult = PrepareAudio.Prepare(inputDir, outputDir);
        }

        private static (byte[] Wav, byte[] Pcm) BuildSyntheticWav(int sampleRate, int sampleCount, double freqHz)
        {
            int dataBytes = sampleCount * 2;
            byte[] pcm = new byte[dataBytes];
            for (int i = 0; i < sampleCount; i++)
            {
                short sample = (short)Math.Round(Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * 10000.0);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), sample);
            }

            byte[] wav = new byte[44 + dataBytes];
            Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
            Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
            Encoding.ASCII.GetBytes("fmt ").CopyTo(wav, 12);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), 1);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * 2);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), 2);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), 16);
            Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);
            Buffer.BlockCopy(pcm, 0, wav, 44, dataBytes);
            return (wav, pcm);
        }

        public void Dispose()
        {
            var errors = new List<Exception>();
            foreach (string dir in new[] { inputDir, outputDir })
            {
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 0) throw new AggregateException(errors);
        }
    }

    private sealed class SyntheticCutsceneBundleFixture : IDisposable
    {
        private readonly string inputDir;
        private readonly string outputDir;
        public string OutputUri { get; }
        public string ManifestUri => PrepareResult.ManifestUri;
        public PrepareCutscenesResult PrepareResult { get; }

        public SyntheticCutsceneBundleFixture(int[] rngIds, int[] fbpIds, int[] mgoIds)
        {
            string id = Guid.NewGuid().ToString("N");
            inputDir = Path.Combine(Path.GetTempPath(), "pal-bounded-cutscene-in-" + id);
            OutputUri = "res://Assets/RuntimeTests/bounded-cutscene-out-" + id;
            outputDir = ProjectSettings.GlobalizePath(OutputUri);

            Directory.CreateDirectory(Path.Combine(inputDir, "rng"));
            Directory.CreateDirectory(Path.Combine(inputDir, "fbp"));
            Directory.CreateDirectory(Path.Combine(inputDir, "sprites"));

            var rngEntries = new List<object>();
            foreach (int rngId in rngIds)
            {
                byte c0 = (byte)(100 + rngId);
                byte c1 = (byte)(120 + rngId);
                byte[] frame0 = [0x06, c0, c1, 0x00];
                byte[] frame1 = [0x02, 0x06, c1, c0, 0x13];
                byte[] prng = SerializePrngV1(frame0, frame1);
                string rel = $"rng/rng_{rngId:D4}.bin";
                File.WriteAllBytes(Path.Combine(inputDir, rel), prng);
                rngEntries.Add(new
                {
                    id = rngId,
                    binaryPath = rel,
                    format = "prng-v1",
                    width = 320,
                    height = 200,
                    frameCount = 2,
                    totalBytecodeBytes = frame0.Length + frame1.Length,
                    binaryByteLength = prng.Length,
                    sourceArchive = "rng.mkf",
                    sourceChunkBytes = 64,
                    sourceSha256 = new string('1', 64),
                    binarySha256 = Sha256Hex(prng)
                });
            }

            var fbpEntries = new List<object>();
            foreach (int fbpId in fbpIds)
            {
                byte[] fbp = new byte[64000];
                Array.Fill(fbp, (byte)(fbpId & 0xFF));
                string rel = $"fbp/fbp_{fbpId:D4}.bin";
                File.WriteAllBytes(Path.Combine(inputDir, rel), fbp);
                fbpEntries.Add(new
                {
                    id = fbpId,
                    indicesPath = rel,
                    format = "indexed-8bit-raw",
                    width = 320,
                    height = 200,
                    byteLength = 64000,
                    sourceArchive = "fbp.mkf",
                    sourceChunkBytes = 1000,
                    sourceSha256 = new string('3', 64),
                    indicesSha256 = Sha256Hex(fbp)
                });
            }

            var mgoEntries = new List<object>();
            foreach (int mgoId in mgoIds)
            {
                string rel = $"sprites/mgo_{mgoId:D4}.json";
                byte[] mgoBytes = WriteMgoSprite(Path.Combine(inputDir, rel), mgoId, 4, 4, (byte)(mgoId & 0xFF), frameCount: 2);
                mgoEntries.Add(new
                {
                    id = mgoId,
                    spritePath = rel,
                    frameCount = 2,
                    sourceArchive = "mgo.mkf",
                    sourceChunkBytes = 64,
                    sourceSha256 = new string('5', 64),
                    spriteSha256 = Sha256Hex(mgoBytes)
                });
            }

            File.WriteAllText(Path.Combine(inputDir, "cutscene-manifest.json"), JsonSerializer.Serialize(new
            {
                formatVersion = 1,
                command = "export-cutscenes",
                sources = new
                {
                    rngMkf = new { archive = "rng.mkf", byteLength = 512, sha256 = new string('a', 64), chunkCount = 12 },
                    fbpMkf = new { archive = "fbp.mkf", byteLength = 1024, sha256 = new string('b', 64), chunkCount = 80 },
                    mgoMkf = new { archive = "mgo.mkf", byteLength = 2048, sha256 = new string('c', 64), chunkCount = 640 }
                },
                rngMovies = rngEntries,
                emptyRngIds = Array.Empty<int>(),
                fbpImages = fbpEntries,
                emptyFbpIds = Array.Empty<int>(),
                mgoSprites = mgoEntries,
                emptyMgoIds = Array.Empty<int>()
            }));

            PrepareResult = PrepareCutscenes.Prepare(inputDir, outputDir);
        }

        private static byte[] SerializePrngV1(params byte[][] frames)
        {
            int totalPayload = frames.Sum(f => f.Length);
            byte[] output = new byte[12 + frames.Length * 4 + totalPayload];
            Encoding.ASCII.GetBytes("PRNG").CopyTo(output, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(6, 2), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), (uint)frames.Length);
            int dataPos = 12 + frames.Length * 4;
            for (int i = 0; i < frames.Length; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12 + i * 4, 4), (uint)frames[i].Length);
                frames[i].CopyTo(output, dataPos);
                dataPos += frames[i].Length;
            }
            return output;
        }

        private static byte[] WriteMgoSprite(string path, int id, int width, int height, byte color, int frameCount)
        {
            var frames = new object[frameCount];
            for (int f = 0; f < frameCount; f++)
            {
                byte[] idx = new byte[width * height];
                Array.Fill(idx, (byte)(color + f));
                byte[] alpha = new byte[width * height];
                Array.Fill(alpha, (byte)255);
                frames[f] = new
                {
                    frameIndex = f,
                    width,
                    height,
                    indicesBase64 = Convert.ToBase64String(idx),
                    alphaBase64 = Convert.ToBase64String(alpha)
                };
            }
            string json = JsonSerializer.Serialize(new
            {
                formatVersion = 1,
                id,
                sourceArchive = "mgo.mkf",
                encoding = "Windows YJ2",
                frameCount,
                frames
            });
            File.WriteAllText(path, json);
            return File.ReadAllBytes(path);
        }

        private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

        public void Dispose()
        {
            var errors = new List<Exception>();
            foreach (string dir in new[] { inputDir, outputDir })
            {
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 0) throw new AggregateException(errors);
        }
    }
}
