using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.State;
using Pal.Extract;
using Pal.Game.Audio;
using Pal.Game.Editor;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M9-5 (#310) Headless integration tests under --audio-driver Dummy:
/// - Offline PrepareAudio -> binary AudioStreamWav (.res) + PalAudioManifest.res checked roundtrip
/// - Seamless BGM forward loop bounds and mono 16-bit PCM fidelity
/// - PalAudioHost BGM fade-in/out volume, track switching, mute toggles, and concurrent SFX pool
/// - Main (world + audio manifest) executing all 5 audio opcodes (0x0043/0x0045/0x0047/0x0077/0x00A3)
/// - ClassicBattleLifecycleSession attached to AudioStateMachine + PalAudioHost emitting battle BGM and implicit SFX probes.</summary>
[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Audio")]
public class AudioPipelineAndHostTests
{
    [TestCase("unlisted", Timeout = 25000)]
    [TestCase("cold", Timeout = 25000)]
    [TestCase("cached", Timeout = 25000)]
    [TestCase("missing", Timeout = 25000)]
    [TestCase("wrong id", Timeout = 25000)]
    public async Task World_switch_reads_registered_Rix_on_demand_and_releases_the_failed_host(string scenario)
    {
        var builder = SyntheticCampaignFixture.Create().WithEventObject1Trigger(1).WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setMusic","musicId":1,"mode":0,"next":"L0002","source":{"index":1,"opcode":67,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"advance","next":"L0003","source":{"index":2,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0003","op":"setMusic","musicId":7,"mode":0,"next":"L0004","source":{"index":3,"opcode":67,"operands":[7,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """);
        bool listed = scenario != "unlisted";
        if (listed) builder.WithBgmTracks(7);
        using var fixture = builder.Build();
        string saves = $"user://world-switch-track-{Guid.NewGuid():N}";
        var config = fixture.CreateConfiguration("en", saves, battleSeed: 0, settingsPath: $"{saves}/settings.json");
        try
        {
            string uri = $"{fixture.RootUri}/Audio/Bgm/bgm_0007.res";
            using (var host = new WorldBoundaryHost(config))
            {
                await StartFirstTrack(host);
                var main = host.Main;
                var scene = main.ActiveScene!;
                var audio = main.AudioHost!;
                var player = audio.BgmPlayer;
                var manifest = audio.Manifest!;
                AssertThat(manifest.HasBgm(7)).IsEqual(listed);
                AssertThat(manifest.CachedBgmCount).IsEqual(1);
                if (scenario == "cached") AssertThat(manifest.LoadBgmRixTrack(7)!.TrackId).IsEqual(7);
                if (scenario is "missing" or "cached") File.Delete(ProjectSettings.GlobalizePath(uri));
                if (scenario == "wrong id") AssertThat(ResourceSaver.Save(SyntheticAudio.CreateRixTrack(8), uri, ResourceSaver.SaverFlags.Compress)).IsEqual(Error.Ok);

                host.Tap(Key.Enter);
                await host.WaitFor(() => main.AudioSnapshot?.CurrentBgmId == 7, "second search switches music",
                    expectFailure: scenario is "missing" or "wrong id");
                if (scenario is not ("missing" or "wrong id"))
                {
                    host.AssertHealthy();
                    var snapshot = main.AudioSnapshot!;
                    AssertThat(snapshot.BgmStreamLoaded).IsEqual(listed);
                    AssertThat(snapshot.BgmUsesRixSynth).IsEqual(listed);
                    if (listed) AssertThat(snapshot.BgmStreamUri).IsEqual(uri);
                    else AssertThat(snapshot.BgmStreamUri).IsNull();
                    AssertThat(manifest.CachedBgmCount).IsEqual(listed ? 2 : 1);
                    await host.AwaitUpdates(1);
                    return;
                }

                AssertThat(main.Failure!).Contains("Exploration update failed: " + uri);
                AssertThat(main.Failure!).Contains(scenario == "missing" ? "missing native BGM" : "TrackId mismatch (8 != 7)");
                AssertThat(main.Failure!.Split("make assets-pack").Length).IsEqual(scenario == "missing" ? 2 : 1);
                AssertThat(manifest.CachedBgmCount).IsEqual(1);
                AssertThat(main.WorldLoadFailureTerminal).IsFalse();
                AssertThat(main.ProcessMode).IsEqual(Node.ProcessModeEnum.Disabled);
                AssertThat(main.ActiveScene).IsNull();
                AssertThat(scene.IsDisposed).IsTrue();
                AssertThat(main.WorldRenderPlan).IsNull();
                AssertThat(main.AudioHost).IsNull();
                AssertThat(GodotObject.IsInstanceValid(audio)).IsFalse();
                AssertThat(GodotObject.IsInstanceValid(player)).IsFalse();
            }

            AssertThat(ResourceSaver.Save(SyntheticAudio.CreateRixTrack(7), uri, ResourceSaver.SaverFlags.Compress)).IsEqual(Error.Ok);
            using var restarted = new WorldBoundaryHost(config);
            await StartFirstTrack(restarted);
            restarted.Tap(Key.Enter);
            await restarted.WaitFor(() => restarted.Main.AudioSnapshot?.BgmStreamUri == uri, "fresh host plays repaired track");
            AssertThat(restarted.Main.AudioSnapshot!.BgmUsesRixSynth).IsTrue();
            restarted.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }

        static async Task StartFirstTrack(WorldBoundaryHost host)
        {
            await host.AwaitUpdates(1);
            host.Tap(Key.Enter);
            await host.WaitFor(() => host.Main.AudioSnapshot?.CurrentBgmId == 1 && !host.Main.Dynamic!.BlocksSceneUpdates,
                "first search starts music and returns to exploration");
            AssertThat(host.Main.AudioSnapshot!.BgmStreamUri).EndsWith("/bgm_0001.res");
        }
    }

    [TestCase(Timeout = 15000)]
    public void PrepareAudio_and_NativeAudioManifest_roundtrip_preserves_pcm_and_seamless_loop_bounds()
    {
        using var audio = new SyntheticAudioFixture(
            bgmSpecs: [(5, 22050, 4410, 2205, 4410), (9, 22050, 2205, 1102, 2205)],
            sfxSpecs: [(45, 22050, 1102), (78, 11025, 551)]);

        var manifest = NativeAudioManifest.Load(audio.ManifestUri);
        AssertThat(manifest.Manifest.FormatVersion).IsEqual(2);
        AssertThat(manifest.Manifest.BundleSha256).IsEqual(audio.PrepareResult.BundleSha256);
        AssertThat(manifest.BgmTracksById.Count).IsEqual(2);
        AssertThat(manifest.SfxTracksById.Count).IsEqual(2);
        AssertThat(manifest.HasBgm(5)).IsTrue();
        AssertThat(manifest.HasBgm(999)).IsFalse();
        AssertThat(manifest.HasSfx(45)).IsTrue();
        AssertThat(manifest.HasSfx(999)).IsFalse();

        AudioStreamWav bgm5 = manifest.LoadBgmStream(5)!;
        AssertThat(bgm5).IsNotNull();
        AssertThat(bgm5.Format).IsEqual(AudioStreamWav.FormatEnum.Format16Bits);
        AssertThat(bgm5.Stereo).IsFalse();
        AssertThat(bgm5.MixRate).IsEqual(22050);
        AssertThat(bgm5.LoopMode).IsEqual(AudioStreamWav.LoopModeEnum.Forward);
        AssertThat(bgm5.LoopBegin).IsEqual(2205);
        AssertThat(bgm5.LoopEnd).IsEqual(4410);
        AssertThat(bgm5.Data.SequenceEqual(audio.ExpectedBgmPcm[5])).IsTrue();

        AudioStreamWav sfx78 = manifest.LoadSfxStream(78)!;
        AssertThat(sfx78).IsNotNull();
        AssertThat(sfx78.Format).IsEqual(AudioStreamWav.FormatEnum.Qoa);
        AssertThat(sfx78.Stereo).IsFalse();
        AssertThat(sfx78.MixRate).IsEqual(11025);
        AssertThat(sfx78.LoopMode).IsEqual(AudioStreamWav.LoopModeEnum.Disabled);
        AssertThat(sfx78.LoopBegin).IsEqual(0);
        AssertThat(sfx78.LoopEnd).IsEqual(0);
        AssertThat(manifest.SfxTracksById[78].Format).IsEqual("qoa");
        AssertThat(sfx78.Data.SequenceEqual(QoaEncoder.EncodeMono16Pcm(audio.ExpectedSfxPcm[78], 11025))).IsTrue();
        AssertThat(sfx78.GetLength()).IsGreater(0.0);

        // Fail-closed on missing manifest URI
        AssertThrown(() => NativeAudioManifest.Load(audio.OutputUri + "/MissingManifest.res"))
            .IsInstanceOf<InvalidDataException>();
    }

    [TestCase(Timeout = 15000)]
    public void NativeAudioManifest_rejects_pcm_sfx_even_when_the_record_advertises_wav()
    {
        using var audio = new SyntheticAudioFixture(bgmSpecs: [], sfxSpecs: [(45, 22050, 551)]);
        var manifest = NativeAudioManifest.Load(audio.ManifestUri);
        var record = manifest.SfxTracksById[45];
        var pcm = new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = record.SampleRate,
            Data = audio.ExpectedSfxPcm[45],
        };
        SyntheticCampaignFixture.RewriteDomainResource(pcm, record.StreamUri);
        AssertThrown(() => manifest.LoadSfxStream(45)).IsInstanceOf<InvalidDataException>();

        record.Format = "wav";
        AssertThat(ResourceSaver.Save(manifest.Manifest, audio.ManifestUri, ResourceSaver.SaverFlags.Compress)).IsEqual(Error.Ok);
        AssertThrown(() => NativeAudioManifest.Load(audio.ManifestUri)).IsInstanceOf<InvalidDataException>();
    }

    [TestCase(Timeout = 15000)]
    public void PrepareAudio_and_PalAudioHost_preserve_qoa_sfx_loop_points_play_natively_and_reject_corrupt_qoa()
    {
        using (var staging = new PrepareAudioStagingScope())
        {
            string input = staging.InputDir;
            const int sampleRate = 22050;
            const int sampleCount = 4410;
            const int loopBegin = 512;
            const int loopEnd = 4096;
            object sfxRecord = WriteSfxRecord(input, sampleRate, sampleCount, 660.0, loopBegin, loopEnd);

            File.WriteAllText(Path.Combine(input, "audio-manifest.json"), JsonSerializer.Serialize(new
            {
                formatVersion = 2,
                command = "export-audio",
                sources = new
                {
                    soundsMkf = new { archive = "sounds.mkf", byteLength = 2048, sha256 = new string('b', 64), chunkCount = 100 }
                },
                bgm = Array.Empty<object>(),
                emptyBgmIds = Array.Empty<int>(),
                sfx = new[] { sfxRecord },
                emptySfxIds = Array.Empty<int>()
            }));

            PrepareAudioResult prep = PrepareAudio.Prepare(input, staging.OutputDir);
            var manifest = NativeAudioManifest.Load(prep.ManifestUri);
            AudioStreamWav sfx = manifest.LoadSfxStream(45)!;
            AssertThat(sfx.Format).IsEqual(AudioStreamWav.FormatEnum.Qoa);
            AssertThat(sfx.Stereo).IsFalse();
            AssertThat(sfx.MixRate).IsEqual(sampleRate);
            AssertThat(sfx.LoopMode).IsEqual(AudioStreamWav.LoopModeEnum.Forward);
            AssertThat(sfx.LoopBegin).IsEqual(loopBegin);
            AssertThat(sfx.LoopEnd).IsEqual(loopEnd);
            AssertThat(sfx.Data.Length).IsEqual(QoaContainer.ComputeMonoEncodedByteLength(sampleCount));
            AssertThat(Math.Abs(sfx.GetLength() - (sampleCount / (double)sampleRate))).IsLess(0.01);

            // Play QOA SFX natively through PalAudioHost under --audio-driver Dummy
            var state = new AudioStateMachine();
            var host = new PalAudioHost(sfxPoolSize: 2);
            using var runner = ISceneRunner.Load(host, autoFree: true);
            AssertThat(host.IsNodeReady()).IsTrue();

            host.Bind(state, manifest);
            AudioServer.Lock();
            try
            {
                state.PlaySound(45, AudioSoundSource.Script, "QoaNative");
                host.Sync(0.0);

                PalAudioHostSnapshot snap = host.GetSnapshot();
                AssertThat(snap.TotalSfxDispatched).IsEqual(1L);
                AssertThat(snap.ActiveSfxVoiceCount).IsEqual(1);
                AssertThat(snap.RecentSfxEvents[0].StreamLoaded).IsTrue();
                var player = host.SfxPlayers[snap.RecentSfxEvents[0].PoolSlot];
                AssertThat(player.Playing).IsTrue();
                AssertThat(((AudioStreamWav)player.Stream).Format).IsEqual(AudioStreamWav.FormatEnum.Qoa);
                var playback = player.GetStreamPlayback();
                AssertThat(playback).IsNotNull();
                Vector2[] mixed = playback.MixAudio(AudioServer.GetMixRate() / sampleRate, sampleCount + 512);
                AssertThat(mixed.Length).IsEqual(sampleCount + 512);
                AssertThat(mixed.Skip(sampleCount).Any(frame => frame.X != 0 && frame.X == frame.Y)).IsTrue();
            }
            finally
            {
                AudioServer.Unlock();
            }

            // Corrupt the QOA payload on disk and verify NativeAudioManifest fails closed
            string sfxUri = manifest.SfxTracksById[45].StreamUri;
            byte[] badData = [.. sfx.Data];
            badData[0] = (byte)'X';
            var corrupted = new AudioStreamWav
            {
                Format = AudioStreamWav.FormatEnum.Qoa,
                Stereo = false,
                MixRate = sampleRate,
                LoopMode = AudioStreamWav.LoopModeEnum.Forward,
                LoopBegin = loopBegin,
                LoopEnd = loopEnd,
                Data = badData,
            };
            AssertThat(ResourceSaver.Save(corrupted, sfxUri, ResourceSaver.SaverFlags.Compress)).IsEqual(Error.Ok);
            manifest.ClearTransientCache();
            AssertThrown(() => manifest.LoadSfxStream(45)).IsInstanceOf<InvalidDataException>();
        }
    }

    [TestCase(Timeout = 15000)]
    public void PrepareAudio_and_PalAudioHost_support_v2_rix_bgm_streaming_and_compressed_sfx()
    {
        using (var staging = new PrepareAudioStagingScope())
        {
            string input = staging.InputDir;
            Directory.CreateDirectory(Path.Combine(input, "bgm"));

            byte[] rixBytes = BuildSyntheticRix(0x9000, 0xB07F, 0xC03C, 112, 0x8000); // Eight updates per loop.
            File.WriteAllBytes(Path.Combine(input, "bgm", "bgm_0005.rix"), rixBytes);
            string rixSha = Convert.ToHexStringLower(SHA256.HashData(rixBytes));
            object sfxRecord = WriteSfxRecord(input, 22050, 1102, 880.0);

            File.WriteAllText(Path.Combine(input, "audio-manifest.json"), JsonSerializer.Serialize(new
            {
                formatVersion = 2,
                command = "export-audio",
                sources = new
                {
                    musMkf = new { archive = "mus.mkf", byteLength = 1024, sha256 = new string('a', 64), chunkCount = 10 },
                    soundsMkf = new { archive = "sounds.mkf", byteLength = 2048, sha256 = new string('b', 64), chunkCount = 100 }
                },
                bgm = new object[]
                {
                    new
                    {
                        id = 5,
                        rixPath = "bgm/bgm_0005.rix",
                        format = "rix",
                        sampleRate = 22050,
                        byteLength = rixBytes.Length,
                        rhythmMode = false,
                        instrumentCount = 1,
                        sourceArchive = "mus.mkf",
                        sourceSha256 = rixSha,
                        rixSha256 = rixSha
                    }
                },
                emptyBgmIds = Array.Empty<int>(),
                sfx = new[] { sfxRecord },
                emptySfxIds = Array.Empty<int>()
            }));

            PrepareAudioResult prep = PrepareAudio.Prepare(input, staging.OutputDir);
            var manifest = NativeAudioManifest.Load(prep.ManifestUri);
            AssertThat(manifest.Manifest.FormatVersion).IsEqual(2);
            AssertThat(manifest.HasBgm(5)).IsTrue();
            AssertThat(manifest.LoadBgmStream(5)).IsNull();

            PalRixTrack? rixTrack = manifest.LoadBgmRixTrack(5);
            AssertThat(rixTrack).IsNotNull();
            AssertThat(rixTrack!.RixBytes.SequenceEqual(rixBytes)).IsTrue();

            AudioStreamWav? sfxStream = manifest.LoadSfxStream(45);
            AssertThat(sfxStream).IsNotNull();
            AssertThat(sfxStream!.Format).IsEqual(AudioStreamWav.FormatEnum.Qoa);
            AssertThat(sfxStream.MixRate).IsEqual(22050);

            var state = new AudioStateMachine();
            var host = new PalAudioHost(sfxPoolSize: 2);
            using var runner = ISceneRunner.Load(host, autoFree: true);
            AssertThat(host.IsNodeReady()).IsTrue();

            host.Bind(state, manifest);
            state.ApplySetMusic(5, 0);
            state.PlaySound(45, AudioSoundSource.Script, "0x0047");
            host.Sync(0.0);

            PalAudioHostSnapshot snap = host.GetSnapshot();
            AssertThat(snap.CurrentBgmId).IsEqual(5);
            AssertThat(snap.BgmStreamLoaded).IsTrue();
            AssertThat(snap.BgmUsesRixSynth).IsTrue();
            AssertThat(snap.BgmStreamUri).EndsWith("/Bgm/bgm_0005.res");
            AssertThat(host.BgmPlayer.Stream).IsInstanceOf<AudioStreamGenerator>();
            AssertThat(snap.TotalSfxDispatched).IsEqual(1L);
            AssertThat(snap.RecentSfxEvents[0].StreamLoaded).IsTrue();
        }
    }

    [TestCase(Timeout = 15000)]
    public void PalAudioHost_waits_at_511_free_frames_then_submits_the_next_512_before_underrun()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(data.ObjectVariant).IsEqual("win95");
        var manifest = NativeAudioManifest.Load(fixture.AudioManifestUri);
        string uri = manifest.BgmTracksById[1].StreamUri;
        var track = ResourceLoader.Load<PalRixTrack>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(track.SourceSha256).IsEqual(data.SourceSha256);
        AssertThat(track.SampleRate).IsEqual(49716);
        // 46 silent updates, then one audible update: 32660 + 710 frames.
        track.RixBytes = BuildSyntheticRix(644, 0x9000, 0xB07F, 0xC03C, 14, 0x8000);
        AssertThat(ResourceSaver.Save(track, uri, ResourceSaver.SaverFlags.Compress)).IsEqual(Error.Ok);
        var state = new AudioStateMachine();
        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, manifest);
        state.ApplySetMusic(1, 1);

        // Advance the actual generator explicitly, without racing the Dummy mixer.
        AudioServer.Lock();
        try
        {
            host.Sync(0.0);
            var playback = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            var generator = (AudioStreamGenerator)host.BgmPlayer.Stream;
            AssertThat(generator.MixRate).IsEqual(49716f);
            float scale = AudioServer.GetMixRate() / generator.MixRate;
            // Initial fill is 63 complete chunks (32256 frames). No further chunk fits.
            AssertThat(playback.GetFramesAvailable()).IsEqual(511);
            int skips = playback.GetSkips();
            host.Sync(0.0);
            AssertThat(playback.GetFramesAvailable()).IsEqual(511);
            Vector2[] lead = playback.MixAudio(scale, 2048);
            AssertThat(lead.Length).IsEqual(2048);
            AssertThat(lead.All(frame => frame == Vector2.Zero)).IsTrue();
            AssertThat(playback.PushBuffer(new Vector2[playback.GetFramesAvailable() - 512])).IsTrue();
            AssertThat(playback.GetFramesAvailable()).IsEqual(512);
            host.Sync(0.0);
            AssertThat(playback.GetFramesAvailable()).IsEqual(0);
            AssertThat(playback.GetSkips()).IsEqual(skips);
            AssertThat(host.GetSnapshot().BgmPlayerPlaying).IsTrue();

            // The accepted block crosses note-on. Only a separate over-read causes skips.
            Vector2[] mixed = playback.MixAudio(scale, 65536);
            AssertThat(mixed.Any(frame => frame.X != 0 && frame.X == frame.Y)).IsTrue();
            AssertThat(playback.GetSkips() > skips).IsTrue();
            int available = playback.GetFramesAvailable();
            host.Sync(0.0);
            // 602 source frames remain: one full block and one padded final block.
            AssertThat(available - playback.GetFramesAvailable()).IsEqual(1024);

            state.ApplySetMusic(2, 0);
            host.Sync(0.0);
            AssertThat(host.GetSnapshot().CurrentBgmId).IsEqual(2);
            AssertThat(host.GetSnapshot().BgmLoop).IsTrue();
            var loop = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            AssertThat(loop.GetInstanceId() != playback.GetInstanceId()).IsTrue();
            AssertThat(loop.GetFramesAvailable()).IsEqual(511);
        }
        finally
        {
            AudioServer.Unlock();
        }
    }

    [TestCase(false, Timeout = 15000)]
    [TestCase(true, Timeout = 15000)]
    public void PalAudioHost_drains_the_last_Rix_block_before_completing_a_one_shot(bool loop)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var manifest = NativeAudioManifest.Load(fixture.AudioManifestUri);
        SetRixPhrase(manifest, 56);
        var state = new AudioStateMachine();
        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, manifest);
        state.ApplySetMusic(1, loop ? 0 : 1);
        AudioServer.Lock();
        try
        {
            host.Sync(0);
            AssertThat(host.BgmPlayer.Playing).IsTrue();
            var playback = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            float scale = AudioServer.GetMixRate() / ((AudioStreamGenerator)host.BgmPlayer.Stream).MixRate;
            // 4 updates at 49716 Hz: 2840 source frames, padded to six chunks.
            AssertThat(playback.GetFramesAvailable()).IsEqual(loop ? 511 : 32767 - 3072);
            var first = playback.MixAudio(scale, 512);
            AssertThat(first.Any(frame => frame.X != 0)).IsTrue();
            int partial = playback.GetFramesAvailable();
            AssertThat(partial).IsBetween(32767 - (loop ? 32256 : 3072) + 1, 32766);
            host.Sync(0);
            AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(playback.GetInstanceId());
            if (!loop) AssertThat(playback.GetFramesAvailable()).IsEqual(partial);
            var tail = playback.MixAudio(scale, 4096);
            AssertThat(tail.Skip(1536).Any(frame => frame.X != 0)).IsTrue();
            if (!loop) AssertThat(playback.GetFramesAvailable()).IsEqual(32767);
            AssertThat(state.MusicId).IsEqual(1);
            host.Sync(0);
            AssertThat(state.MusicId).IsEqual(loop ? 1 : 0);
            AssertThat(host.BgmPlayer.Playing).IsEqual(loop);
            host.Sync(0);
            AssertThat(host.GetSnapshot().BgmStreamLoaded).IsEqual(loop);
            AssertThat(host.GetSnapshot().PersistedMusicId).IsEqual(1);
        }
        finally { AudioServer.Unlock(); }
    }

    [TestCase(0, Timeout = 15000)]
    [TestCase(1, Timeout = 15000)]
    [TestCase(14, Timeout = 15000)]
    public void PalAudioHost_stops_a_loop_that_cannot_produce_another_Rix_update(int delay)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var manifest = NativeAudioManifest.Load(fixture.AudioManifestUri);
        SetRixPhrase(manifest, (ushort)delay);
        var state = new AudioStateMachine();
        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, manifest);
        AudioServer.Lock();
        try
        {
            state.ApplySetMusic(1, 0);
            host.Sync(0);
            var playback = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            // Zero duration, one update then signed carry absorbs a pass, or a live loop.
            int queued = delay switch { 0 => 512, 1 => 1024, _ => 32256 };
            AssertThat(playback.GetFramesAvailable()).IsEqual(32767 - queued);
            var mixed = playback.MixAudio(1, 65536);
            AssertThat(mixed.Any(frame => frame.X != 0)).IsEqual(delay != 0);
            host.Sync(0);
            host.Sync(0);
            var snapshot = host.GetSnapshot();
            AssertThat(snapshot.CurrentBgmId).IsEqual(delay == 14 ? 1 : 0);
            AssertThat(snapshot.PersistedMusicId).IsEqual(1);
            AssertThat(snapshot.BgmPlayerPlaying).IsEqual(delay == 14);
            AssertThat(playback.GetFramesAvailable()).IsEqual(delay == 14 ? 511 : 32767);
        }
        finally { AudioServer.Unlock(); }
    }

    [TestCase(1, Timeout = 15000)]
    [TestCase(14, Timeout = 15000)]
    public void PalAudioHost_keeps_the_outgoing_loop_clock_when_a_zero_second_request_replaces_the_target(int delay)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var manifest = NativeAudioManifest.Load(fixture.AudioManifestUri);
        SetRixPhrase(manifest, (ushort)delay);
        var state = new AudioStateMachine();
        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, manifest);
        AudioServer.Lock();
        try
        {
            state.ApplySetMusic(1, 0);
            host.Sync(0);
            var old = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            state.ApplySetMusic(2, 3);
            host.Sync(0.5);
            state.ApplySetMusic(3, 0);
            old.MixAudio(1, 65536);
            AssertThat(old.GetFramesAvailable()).IsEqual(32767);
            host.Sync(0.25);
            AssertThat(state.PendingMusicId).IsEqual(3);
            AssertThat(state.CurrentGain).IsEqual(0.5);
            AssertThat(state.FadePhase).IsEqual(AudioFadePhase.FadingOut);
            AssertThat(old.GetFramesAvailable()).IsEqual(delay == 14 ? 511 : 32767);
            AssertThat(host.BgmPlayer.Playing).IsEqual(delay == 14);
            host.Sync(0);
            AssertThat(host.BgmPlayer.Playing).IsEqual(delay == 14);
            AssertThat(state.MusicId).IsEqual(1);
            AssertThat(state.PendingMusicId).IsEqual(3);
            AssertThat(state.CurrentGain).IsEqual(0.5);
            host.Sync(0.75);
            AssertThat(state.MusicId).IsEqual(3);
            AssertThat(state.PendingMusicId).IsNull();
            AssertThat(state.CurrentGain).IsEqual(1.0);
            AssertThat(host.GetSnapshot().BgmStreamUri).EndsWith("/bgm_0003.res");
            var next = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            AssertThat(next.GetInstanceId()).IsNotEqual(old.GetInstanceId());
            AssertThat(next.GetFramesAvailable()).IsEqual(511);
            host.Sync(0);
            AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(next.GetInstanceId());
            AssertThat(manifest.CachedBgmCount).IsEqual(2);
        }
        finally { AudioServer.Unlock(); }
    }

    [TestCase("loop", Timeout = 15000)]
    [TestCase("switch", Timeout = 15000)]
    [TestCase("stop", Timeout = 15000)]
    [TestCase("rebind", Timeout = 15000)]
    [TestCase("fade", Timeout = 15000)]
    public void PalAudioHost_hands_off_a_buffered_Rix_one_shot_without_replaying_its_tail(string action)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var manifest = NativeAudioManifest.Load(fixture.AudioManifestUri);
        SetRixPhrase(manifest, 56);
        var state = new AudioStateMachine();
        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, manifest);
        AudioServer.Lock();
        try
        {
            state.ApplySetMusic(1, 1);
            host.Sync(0);
            var old = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            AssertThat(old.GetFramesAvailable()).IsEqual(32767 - 3072);
            switch (action)
            {
                case "loop": state.ApplySetMusic(1, 0); break;
                case "switch": state.ApplySetMusic(2, 0); break;
                case "stop": state.PlayMusic(0, false, 0); break;
                case "rebind":
                    state = new AudioStateMachine();
                    state.ApplySetMusic(2, 0);
                    host.Bind(state, manifest);
                    break;
                case "fade": state.ApplySetMusic(2, 3); break;
            }
            host.Sync(0);
            if (action == "stop")
            {
                AssertThat(host.BgmPlayer.Playing).IsFalse();
                AssertThat(host.BgmPlayer.Stream).IsNull();
                AssertThat(state.MusicId).IsEqual(0);
                return;
            }
            if (action == "loop")
            {
                AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(old.GetInstanceId());
                AssertThat(old.GetFramesAvailable()).IsEqual(511);
                var mixed = old.MixAudio(1, 8192);
                AssertThat(mixed.Skip(4096).Any(frame => frame.X != 0)).IsTrue();
                state.ApplySetMusic(1, 1);
                host.Sync(0);
                AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(old.GetInstanceId());
                old.MixAudio(1, 65536);
                host.Sync(0);
                AssertThat(state.MusicId).IsEqual(0);
                return;
            }
            if (action == "fade")
            {
                AssertThat(state.PendingMusicId).IsEqual(2);
                AssertThat(old.GetFramesAvailable()).IsEqual(32767 - 3072);
                old.MixAudio(1, 8192);
                host.Sync(0.25);
                AssertThat(state.FadePhase).IsEqual(AudioFadePhase.FadingIn);
                AssertThat(state.PendingMusicId).IsNull();
                AssertThat(state.MusicId).IsEqual(2);
            }
            host.Sync(0);
            var next = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            AssertThat(next.GetInstanceId()).IsNotEqual(old.GetInstanceId());
            AssertThat(next.GetFramesAvailable()).IsEqual(511);
            AssertThat(host.GetSnapshot().BgmStreamUri).EndsWith("/bgm_0002.res");
            host.Sync(0);
            AssertThat(state.MusicId).IsEqual(2);
            AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(next.GetInstanceId());
        }
        finally { AudioServer.Unlock(); }
    }

    [TestCase(0, Timeout = 15000)]
    [TestCase(1, Timeout = 15000)]
    [TestCase(14, Timeout = 15000)]
    public void PalAudioHost_does_not_restart_a_drained_CD_Rix_or_treat_it_as_a_failed_request(int delay)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithBgmTracks(10004, 22).Build();
        var manifest = NativeAudioManifest.Load(fixture.AudioManifestUri);
        SetRixPhrase(manifest, (ushort)delay, 10004);
        var state = new AudioStateMachine();
        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, manifest);
        AudioServer.Lock();
        try
        {
            state.ApplySetMusic(1, 0);
            host.Sync(0);
            state.ApplyPlayCdMusic(4, 22);
            host.Sync(0);
            AssertThat(state.CdTrack).IsEqual(4);
            AssertThat(state.MusicId).IsEqual(0);
            AssertThat(host.GetSnapshot().BgmStreamUri).EndsWith("/bgm_10004.res");
            var cd = (AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback();
            AssertThat(cd.GetFramesAvailable()).IsEqual(delay switch { 0 => 32255, 1 => 31743, _ => 511 });
            state.ApplyPlayCdMusic(-2, 22);
            host.Sync(0);
            AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(cd.GetInstanceId());
            cd.MixAudio(1, 65536);
            host.Sync(0);
            host.Sync(0);
            AssertThat(state.CdTrack == 4).IsEqual(delay == 14);
            AssertThat(state.IsPlaying).IsEqual(delay == 14);
            AssertThat(host.BgmPlayer.Playing).IsEqual(delay == 14);
            AssertThat(cd.GetFramesAvailable()).IsEqual(delay == 14 ? 511 : 32767);
            AssertThat(state.CdAvailable).IsTrue();
            AssertThat(state.MusicId).IsEqual(0);
            AssertThat(host.GetSnapshot().PersistedMusicId).IsEqual(22);
            AssertThat(host.GetSnapshot().PersistedMusicMode).IsEqual(0);
            AssertThat(manifest.CachedBgmCount).IsEqual(2);
            state.ApplyPlayCdMusic(4, 22);
            host.Sync(0);
            AssertThat(state.CdTrack).IsEqual(4);
            if (delay != 14) AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsNotEqual(cd.GetInstanceId());
            state.ApplyPlayCdMusic(5, 22);
            host.Sync(0);
            AssertThat(state.CdTrack).IsNull();
            AssertThat(state.MusicId).IsEqual(22);
            AssertThat(state.Loop).IsTrue();
            AssertThat(host.GetSnapshot().BgmStreamUri).EndsWith("/bgm_0022.res");
            AssertThat(((AudioStreamGeneratorPlayback)host.BgmPlayer.GetStreamPlayback()).GetFramesAvailable()).IsEqual(511);
        }
        finally { AudioServer.Unlock(); }
    }

    private static void SetRixPhrase(NativeAudioManifest manifest, ushort delay, int id = 1)
    {
        string uri = manifest.BgmTracksById[id].StreamUri;
        var track = ResourceLoader.Load<PalRixTrack>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(track.SampleRate).IsEqual(49716);
        track.RixBytes = BuildSyntheticRix(0x9000, 0xB07F, 0xC03C, delay, 0x8000);
        AssertThat(ResourceSaver.Save(track, uri, ResourceSaver.SaverFlags.Compress)).IsEqual(Error.Ok);
    }

    private static byte[] BuildSyntheticRix(params ushort[] patternWords)
    {
        const int insOffset = 0x10;
        const int insSize = 64;
        int patternOffset = insOffset + insSize;
        byte[] data = new byte[patternOffset + patternWords.Length * 2];
        data[0] = 0xAA;
        data[1] = 0x55;
        data[2] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x08, 2), insOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x0C, 2), (ushort)patternOffset);
        Span<byte> ins = data.AsSpan(insOffset, insSize);
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice(1 * 2, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice(8 * 2, 2), 63);
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice((13 + 1) * 2, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice((13 + 3) * 2, 2), 15);
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice((13 + 7) * 2, 2), 6);
        for (int i = 0; i < patternWords.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(patternOffset + i * 2, 2), patternWords[i]);
        return data;
    }

    private static object WriteSfxRecord(string input, int sampleRate, int sampleCount, double freqHz,
        int loopBegin = 0, int loopEnd = 0)
    {
        const string wavPath = "sfx/sfx_0045.wav";
        byte[] wav = EncodeMono16Wav(sampleRate, sampleCount, freqHz);
        Directory.CreateDirectory(Path.Combine(input, "sfx"));
        File.WriteAllBytes(Path.Combine(input, wavPath), wav);
        return new
        {
            id = 45,
            wavPath,
            format = "pcm_s16le",
            sampleRate,
            channels = 1,
            bitsPerSample = 16,
            sampleCount,
            loop = new { mode = loopEnd > 0 ? "forward" : "none", beginSample = loopBegin, endSample = loopEnd },
            sourceArchive = "sounds.mkf",
            sourceSha256 = new string('c', 64),
            wavSha256 = Convert.ToHexStringLower(SHA256.HashData(wav))
        };
    }

    private static byte[] EncodeMono16Wav(int sampleRate, int sampleCount, double freqHz)
    {
        int dataBytes = sampleCount * 2;
        byte[] wav = new byte[44 + dataBytes];
        Encoding.ASCII.GetBytes("RIFF", wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVE", wav.AsSpan(8, 4));
        Encoding.ASCII.GetBytes("fmt ", wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data", wav.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);
        for (int i = 0; i < sampleCount; i++)
        {
            short s = (short)(Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * 12000.0);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2, 2), s);
        }
        return wav;
    }

    [TestCase(Timeout = 15000)]
    public void PalAudioHost_uses_distinct_cd_tracks_and_falls_back_when_the_requested_track_is_missing()
    {
        using var audio = new SyntheticAudioFixture(
            bgmSpecs: [(7, 22050, 4410, 2205, 4410), (9, 22050, 4410, 2205, 4410),
                (10007, 22050, 4410, 2205, 4410)],
            sfxSpecs: [(45, 22050, 2205)]);
        using var withoutCd = new SyntheticAudioFixture(
            bgmSpecs: [(9, 22050, 4410, 2205, 4410)],
            sfxSpecs: [(45, 22050, 2205)]);
        var state = new AudioStateMachine();
        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, NativeAudioManifest.Load(audio.ManifestUri));

        state.ApplyPlayCdMusic(7, fallbackMusicId: 9);
        host.Sync(0.0);
        var cd = host.GetSnapshot();
        AssertThat(cd.CdTrack).IsEqual(7);
        AssertThat(cd.CurrentBgmId).IsEqual(0);
        AssertThat(cd.BgmStreamUri).EndsWith("/Bgm/bgm_10007.res");
        AssertThat(cd.BgmPlayerPlaying).IsTrue();
        AssertThat(cd.BgmLoop).IsTrue();
        ulong playback = host.BgmPlayer.GetStreamPlayback().GetInstanceId();
        state.ApplyPlayCdMusic(0xFFFF, fallbackMusicId: 9);
        host.Sync(0.0);
        AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(playback);

        state.ApplyPlayCdMusic(8, fallbackMusicId: 9);
        host.Sync(0.0);
        AssertThat(host.GetSnapshot().CdTrack).IsNull();
        AssertThat(host.GetSnapshot().BgmStreamUri).EndsWith("/Bgm/bgm_0009.res");
        state.ApplyPlayCdMusic(7, fallbackMusicId: 9);
        host.Sync(0.0);
        host.SetManifest(NativeAudioManifest.Load(withoutCd.ManifestUri));
        AssertThat(state.CdAvailable).IsFalse();
        AssertThat(host.GetSnapshot().CdTrack).IsNull();
        AssertThat(host.GetSnapshot().BgmStreamUri).IsEqual(withoutCd.OutputUri + "/Bgm/bgm_0009.res");
    }

    [TestCase(Timeout = 15000)]
    public void PalAudioHost_changes_loop_mode_without_restarting_the_same_track()
    {
        using var audio = new SyntheticAudioFixture(
            bgmSpecs: [(5, 22050, 44100, 22050, 44100)],
            sfxSpecs: [(45, 22050, 2205)]);
        var state = new AudioStateMachine();
        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, NativeAudioManifest.Load(audio.ManifestUri));
        state.ApplySetMusic(5, 0);
        host.Sync(0.0);
        ulong playback = host.BgmPlayer.GetStreamPlayback().GetInstanceId();
        var wav = (AudioStreamWav)host.BgmPlayer.Stream;

        state.ApplySetMusic(5, 1);
        host.Sync(0.0);
        AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(playback);
        AssertThat(wav.LoopMode).IsEqual(AudioStreamWav.LoopModeEnum.Disabled);

        state.ApplySetMusic(5, 0);
        host.Sync(0.0);
        AssertThat(host.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(playback);
        AssertThat(wav.LoopMode).IsEqual(AudioStreamWav.LoopModeEnum.Forward);
        AssertThat(wav.LoopBegin).IsEqual(22050);
        AssertThat(wav.LoopEnd).IsEqual(44100);
    }

    [TestCase("unchanged", Timeout = 15000)]
    [TestCase("same", Timeout = 15000)]
    [TestCase("different", Timeout = 15000)]
    [TestCase("set", Timeout = 15000)]
    [TestCase("stopped", Timeout = 15000)]
    public void PalAudioHost_keeps_the_last_playing_voice_across_same_manifest_Bind(string scenario)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var manifest = NativeAudioManifest.Load(fixture.AudioManifestUri);
        var state = new AudioStateMachine();
        var host = new PalAudioHost(sfxPoolSize: 2);
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, manifest);
        AudioServer.Lock();
        try
        {
            state.PlaySound(45);
            host.Sync(0);
            var first = host.SfxPlayers[0];
            ulong playback = first.GetStreamPlayback().GetInstanceId();
            if (scenario == "stopped") first.Stop();
            if (scenario == "set") host.SetManifest(manifest);
            else if (scenario != "unchanged")
            {
                state = new AudioStateMachine();
                host.Bind(state, scenario == "different" ? NativeAudioManifest.Load(fixture.AudioManifestUri) : manifest);
            }
            state.PlaySound(45);
            host.Sync(0);
            bool duplicate = scenario is "unchanged" or "same";
            var snapshot = host.GetSnapshot();
            AssertThat(snapshot.TotalSfxDispatched).IsEqual(duplicate ? 1L : 2L);
            AssertThat(snapshot.ActiveSfxVoiceCount).IsEqual(duplicate || scenario == "stopped" ? 1 : 2);
            if (scenario != "stopped") AssertThat(first.GetStreamPlayback().GetInstanceId()).IsEqual(playback);
            AssertThat(host.SfxPlayers[1].Playing).IsEqual(!duplicate);
            if (!duplicate) AssertThat(host.SfxPlayers[1].GetStreamPlayback().GetInstanceId()).IsNotEqual(playback);
        }
        finally { AudioServer.Unlock(); }
    }

    [TestCase(Timeout = 15000)]
    public void PalAudioHost_skips_repeated_sound_only_while_the_last_voice_is_playing()
    {
        using var audio = new SyntheticAudioFixture(
            bgmSpecs: [(5, 22050, 4410, 2205, 4410)],
            sfxSpecs: [(45, 22050, 44100)]);
        var state = new AudioStateMachine();
        var host = new PalAudioHost(sfxPoolSize: 2);
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, NativeAudioManifest.Load(audio.ManifestUri));

        state.PlaySound(45);
        state.PlaySound(45);
        host.Sync(0.0);
        state.PlaySound(45, AudioSoundSource.Battle);
        host.Sync(0.0);
        var first = host.GetSnapshot();
        AssertThat(first.TotalSfxDispatched).IsEqual(1L);
        AssertThat(first.ActiveSfxVoiceCount).IsEqual(1);

        host.SfxPlayers[first.RecentSfxEvents[0].PoolSlot].Stop();
        state.PlaySound(45);
        host.Sync(0.0);
        var replay = host.GetSnapshot();
        AssertThat(replay.TotalSfxDispatched).IsEqual(2L);
        AssertThat(replay.ActiveSfxVoiceCount).IsEqual(1);
        AssertThat(replay.RecentSfxEvents[1].PoolSlot).IsNotEqual(first.RecentSfxEvents[0].PoolSlot);
    }

    [TestCase(Timeout = 15000)]
    public void PalAudioHost_drives_bgm_fade_switching_mute_and_concurrent_sfx_pool_under_dummy_driver()
    {
        using var audio = new SyntheticAudioFixture(
            bgmSpecs: [(5, 22050, 4410, 2205, 4410), (9, 22050, 4410, 2205, 4410)],
            sfxSpecs: [(45, 22050, 2205), (78, 22050, 2205)]);

        var manifest = NativeAudioManifest.Load(audio.ManifestUri);
        var state = new AudioStateMachine();
        var host = new PalAudioHost(sfxPoolSize: 4);
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();

        host.Bind(state, manifest);

        // 0x0043 setMusic(5, 0) -> immediate looping BGM 5 at unity gain
        state.ApplySetMusic(5, 0);
        host.Sync(0.0);
        PalAudioHostSnapshot s1 = host.GetSnapshot();
        AssertThat(s1.CurrentBgmId).IsEqual(5);
        AssertThat(s1.BgmLoop).IsTrue();
        AssertThat(s1.IsPlaying).IsTrue();
        AssertThat(s1.BgmStreamLoaded).IsTrue();
        AssertThat(s1.BgmStreamUri).EndsWith("/Bgm/bgm_0005.res");
        AssertThat(s1.FadePhase).IsEqual(AudioFadePhase.Idle);
        AssertThat(s1.EffectiveGain).IsEqual(1.0);
        AssertThat(s1.BgmVolumeDb).IsEqual(0.0f);

        // 0x0043 setMusic(9, 3) -> 3.0s serial fade-out (1.5s) -> switch -> fade-in (1.5s)
        // Wait: 0x0043 mode=3 skips fade when musicId==9 per original script.c; test explicit PlayMusic(9, true, 3.0)
        state.PlayMusic(9, loop: true, fadeSeconds: 3.0);
        host.Sync(0.75);
        PalAudioHostSnapshot sMidOut = host.GetSnapshot();
        AssertThat(sMidOut.CurrentBgmId).IsEqual(5);
        AssertThat(sMidOut.PendingBgmId).IsEqual(9);
        AssertThat(sMidOut.FadePhase).IsEqual(AudioFadePhase.FadingOut);
        AssertThat(sMidOut.CurrentGain).IsBetween(0.49, 0.51);
        AssertThat(sMidOut.BgmVolumeDb).IsLess(-5.0f);

        // Cross fade-out boundary into fade-in of BGM 9
        host.Sync(0.75);
        PalAudioHostSnapshot sSwitch = host.GetSnapshot();
        AssertThat(sSwitch.CurrentBgmId).IsEqual(9);
        AssertThat(sSwitch.PendingBgmId).IsNull();
        AssertThat(sSwitch.FadePhase).IsEqual(AudioFadePhase.FadingIn);
        AssertThat(sSwitch.BgmStreamLoaded).IsTrue();
        AssertThat(sSwitch.BgmStreamUri).EndsWith("/Bgm/bgm_0009.res");

        // Complete fade-in
        host.Sync(1.5);
        PalAudioHostSnapshot sDone = host.GetSnapshot();
        AssertThat(sDone.CurrentBgmId).IsEqual(9);
        AssertThat(sDone.FadePhase).IsEqual(AudioFadePhase.Idle);
        AssertThat(sDone.EffectiveGain).IsEqual(1.0);
        AssertThat(sDone.BgmVolumeDb).IsEqual(0.0f);

        // Mute toggle silences BGM output while preserving track identity
        state.SetMusicEnabled(false);
        host.Sync(0.0);
        PalAudioHostSnapshot sMuted = host.GetSnapshot();
        AssertThat(sMuted.CurrentBgmId).IsEqual(9);
        AssertThat(sMuted.MusicEnabled).IsFalse();
        AssertThat(sMuted.EffectiveGain).IsEqual(0.0);
        AssertThat(sMuted.BgmVolumeDb).IsEqual(PalAudioHost.SilenceDb);
        state.SetMusicEnabled(true);
        host.Sync(0.0);

        // Concurrent SFX pool dispatches multiple simultaneous one-shots across distinct slots
        state.PlaySound(45, AudioSoundSource.Script, "0x0047");
        state.PlaySound(78, AudioSoundSource.Battle, "BattleUiReady");
        state.PlaySound(45, AudioSoundSource.Script, "0x0047");
        host.Sync(0.0);

        PalAudioHostSnapshot sSfx = host.GetSnapshot();
        AssertThat(sSfx.TotalSfxDispatched).IsEqual(3L);
        AssertThat(sSfx.RecentSfxEvents.Count).IsEqual(3);
        AssertThat(sSfx.RecentSfxEvents[0].SoundId).IsEqual(45);
        AssertThat(sSfx.RecentSfxEvents[0].StreamLoaded).IsTrue();
        AssertThat(sSfx.RecentSfxEvents[0].StreamUri).EndsWith("/Sfx/sfx_0045.res");
        AssertThat(sSfx.RecentSfxEvents[1].SoundId).IsEqual(78);
        AssertThat(sSfx.RecentSfxEvents[1].Source).IsEqual(AudioSoundSource.Battle);
        AssertThat(sSfx.RecentSfxEvents[1].Tag).IsEqual("BattleUiReady");
        AssertThat(sSfx.RecentSfxEvents[1].PoolSlot).IsNotEqual(sSfx.RecentSfxEvents[0].PoolSlot);
        AssertThat(sSfx.RecentSfxEvents[2].PoolSlot).IsNotEqual(sSfx.RecentSfxEvents[1].PoolSlot);
    }

    [TestCase(Timeout = 30000)]
    public async Task World_entry_submits_exported_rix_and_mono_qoa_on_the_first_audio_update()
    {
        // PrepareAudio requires a fresh output under res://Assets; use the audio world's isolated root.
        using var world = new AudioWorldFixture(1, 5, BuildFiveAudioOpcodesCommands());
        using var staging = new ExportAudioStagingScope();
        byte[] rix = BuildSyntheticRix(0x9000, 0xB07F, 0xC03C, 112, 0x8000);
        byte[] wav = EncodeMono16Wav(22050, 22050, 880.0);
        WriteSingleTrackArchive(Path.Combine(staging.ArchivesDir, "MUS.MKF"), 5, rix);
        WriteSingleTrackArchive(Path.Combine(staging.ArchivesDir, "Sounds.mkf"), 45, wav);
        var all = new AudioIdSelection(AudioSelectionMode.All, []);
        AudioExporter.Export(staging.ArchivesDir, staging.ExportDir, all, all);
        string output = ProjectSettings.GlobalizePath(world.AssetRootUri + "/Audio");
        Directory.Delete(output, recursive: true); // Remove only the fixture's default synthetic audio.
        var prepared = PrepareAudio.Prepare(staging.ExportDir, output);

        var config = GameSceneConfiguration.Create(world.AssetRootUri, titleMenu: false, language: "en",
            saveDirectory: staging.SavesUri, settingsPath: staging.SavesUri + "/settings.json", battleSeed: 19);
        AssertThat(prepared.ManifestUri).IsEqual(config.AudioManifest);
        using var worldHost = new MultiSceneWorldHostTests.WorldHost(config);
        PalAudioHostSnapshot? first = null;
        int freeFrames = int.MaxValue;
        await worldHost.Wait(() =>
        {
            // The independent setBattleMusic command marks the entry script, not playback success.
            if (first is not null) return true;
            if (worldHost.Main.AudioSnapshot is not { BattleMusicId: 11 } snapshot) return false;
            first = snapshot;
            if (snapshot.BgmPlayerPlaying && worldHost.Main.AudioHost!.BgmPlayer.GetStreamPlayback() is AudioStreamGeneratorPlayback playback)
                freeFrames = playback.GetFramesAvailable();
            return true;
        });
        worldHost.AssertHealthy();
        var audio = worldHost.Main.AudioHost!;
        AssertThat(first!.CurrentBgmId).IsEqual(5);
        AssertThat(first.BgmStreamUri).IsEqual(world.AssetRootUri + "/Audio/Bgm/bgm_0005.res");
        AssertThat(first.BgmUsesRixSynth).IsTrue();
        AssertThat(first.BgmPlayerPlaying).IsTrue();
        var generator = (AudioStreamGenerator)audio.BgmPlayer.Stream;
        var empty = (AudioStreamGeneratorPlayback)generator.InstantiatePlayback();
        AssertThat(freeFrames).IsLess(empty.GetFramesAvailable());
        AssertThat(first.TotalSfxDispatched).IsEqual(1L);
        AssertThat(first.ActiveSfxVoiceCount).IsEqual(1);
        var sound = first.RecentSfxEvents.Single();
        AssertThat(sound.SoundId).IsEqual(45);
        AssertThat(sound.StreamUri).IsEqual(world.AssetRootUri + "/Audio/Sfx/sfx_0045.res");
        var stream = (AudioStreamWav)audio.SfxPlayers[sound.PoolSlot].Stream;
        AssertThat(stream.Format).IsEqual(AudioStreamWav.FormatEnum.Qoa);
        AssertThat(stream.Stereo).IsFalse();
        AssertThat(stream.Data.AsSpan().SequenceEqual(QoaEncoder.EncodeMono16Pcm(wav.AsSpan(44), stream.MixRate))).IsTrue();
    }

    [TestCase(Timeout = 15000)]
    public void PalAudioHost_reuses_stateless_rix_generator_across_stop_and_host_teardown()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var manifest = NativeAudioManifest.Load(fixture.AudioManifestUri);

        AudioStreamGenerator firstGenerator;
        {
            var state = new AudioStateMachine();
            var host = new PalAudioHost(sfxPoolSize: 2);
            using var runner = ISceneRunner.Load(host, autoFree: true);
            host.Bind(state, manifest);
            state.ApplySetMusic(1, 0);
            host.Sync(0.0);

            firstGenerator = (AudioStreamGenerator)host.BgmPlayer.Stream;
            AssertThat(firstGenerator.MixRate).IsEqual(49716.0f);
            AssertThat(host.BgmPlayer.GetStreamPlayback()).IsInstanceOf<AudioStreamGeneratorPlayback>();

            state.PlayMusic(0, loop: false, fadeSeconds: 0);
            host.Sync(0.0);
            AssertThat(host.GetSnapshot().BgmStreamLoaded).IsFalse();
            AssertThat(host.BgmPlayer.Stream).IsNull();
            AssertThat(GodotObject.IsInstanceValid(firstGenerator)).IsTrue();
        }

        // Godot 4.7.2 AudioStreamGeneratorPlayback retains a raw AudioStreamGenerator* during async fade-out
        // (godotengine/godot#92349); the shared stateless generator must remain valid after host teardown.
        AssertThat(GodotObject.IsInstanceValid(firstGenerator)).IsTrue();

        {
            var state = new AudioStateMachine();
            var host = new PalAudioHost(sfxPoolSize: 2);
            using var runner = ISceneRunner.Load(host, autoFree: true);
            host.Bind(state, manifest);
            state.ApplySetMusic(1, 0);
            host.Sync(0.0);

            AssertThat(ReferenceEquals(firstGenerator, host.BgmPlayer.Stream)).IsTrue();
            AssertThat(host.GetSnapshot().BgmPlayerPlaying).IsTrue();
        }
    }

    private static string AudioStagingPath(string id)
    {
        // PrepareAudio requires input outside res:// (tests/Pal.Game.Tests), but still under tests/.
        string projectRoot = Path.TrimEndingDirectorySeparator(ProjectSettings.GlobalizePath("res://"));
        string testsDir = Directory.GetParent(projectRoot)?.FullName
            ?? throw new InvalidOperationException("Cannot resolve tests/ parent directory.");
        return Path.Combine(testsDir, ".audio-staging-" + id);
    }

    private sealed class PrepareAudioStagingScope : IDisposable
    {
        public string InputDir { get; }
        public string OutputUri { get; }
        public string OutputDir { get; }

        public PrepareAudioStagingScope(string? outputUri = null)
        {
            string id = Guid.NewGuid().ToString("N");
            InputDir = AudioStagingPath(id);
            OutputUri = outputUri ?? ("res://Assets/RuntimeTests/audio-" + id);
            OutputDir = ProjectSettings.GlobalizePath(OutputUri);
        }

        public void Dispose()
        {
            var errors = new List<Exception>();
            foreach (string dir in new[] { InputDir, OutputDir })
            {
                try { Directory.Delete(dir, recursive: true); }
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 0) throw new AggregateException(errors);
        }
    }

    private sealed class ExportAudioStagingScope : IDisposable
    {
        private readonly string rootDir;
        public string ArchivesDir { get; }
        public string ExportDir { get; }
        public string SavesUri { get; }

        public ExportAudioStagingScope()
        {
            string id = Guid.NewGuid().ToString("N");
            rootDir = AudioStagingPath(id);
            ArchivesDir = Directory.CreateDirectory(Path.Combine(rootDir, "mkf")).FullName;
            ExportDir = Path.Combine(rootDir, "export");
            SavesUri = "user://world-audio-" + id;
        }

        public void Dispose()
        {
            var errors = new List<Exception>();
            try { CleanUserDir(SavesUri); }
            catch (Exception ex) { errors.Add(ex); }
            try
            {
                if (Directory.Exists(rootDir)) Directory.Delete(rootDir, true);
            }
            catch (Exception ex) { errors.Add(ex); }
            if (errors.Count > 0)
                throw new AggregateException($"Failed to clean up audio export staging '{rootDir}'.", errors);
        }
    }

    private static void WriteSingleTrackArchive(string path, int id, byte[] payload)
    {
        using var writer = new BinaryWriter(File.Create(path));
        int start = (id + 2) * sizeof(int);
        for (int i = 0; i <= id; i++) writer.Write(start);
        writer.Write(start + payload.Length);
        writer.Write(payload);
    }

    [TestCase(Timeout = 30000)]
    public async Task World_host_wires_all_five_audio_opcodes_to_audio_host_observable_snapshot()
    {
        // Scene 1 onEnter (L0001):
        //   L0001: 0x0043 setMusic(5, 0)
        //   L0002: 0x0045 setBattleMusic(11)
        //   L0003: 0x0047 playSound(45)
        //   L0004: end keep
        // Object 1 Search trigger (L0005):
        //   L0005: 0x00A3 playCdMusic(track=7, musicId=9)  -> CD unavailable, falls back to RIX 9
        //   L0006: 0x0077 stopMusic(fadeUnits=1)           -> clears persisted music, starts 1.5s fade-out
        //   L0007: end keep
        using var worldFixture = new AudioWorldFixture(
            scene1OnEnter: 1,
            obj1Trigger: 5,
            commandsJson: BuildFiveAudioOpcodesCommands());

        using var audio = new SyntheticAudioFixture(
            bgmSpecs: [(5, 22050, 4410, 2205, 4410), (9, 22050, 4410, 2205, 4410)],
            sfxSpecs: [(45, 22050, 1102)],
            outputUri: worldFixture.AssetRootUri + "/Audio");

        string saveRoot = "user://m9-audio-opcodes-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: worldFixture.AssetRootUri,
            titleMenu: false,
            language: "en",
            saveDirectory: saveRoot,
            battleSeed: 19);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            host.AssertHealthy();
            AssertThat(host.Main.AudioHost).IsNotNull();

            // Wait for onEnter to run 0x0043, 0x0045, 0x0047
            await host.Wait(() =>
            {
                var snap = host.Main.AudioSnapshot;
                return snap is not null
                    && snap.CurrentBgmId == 5
                    && snap.BattleMusicId == 11
                    && snap.TotalSfxDispatched >= 1;
            }, 5000);

            PalAudioHostSnapshot afterEnter = host.Main.AudioSnapshot!;
            AssertThat(afterEnter.CurrentBgmId).IsEqual(5);
            AssertThat(afterEnter.PersistedMusicId).IsEqual(5);
            AssertThat(afterEnter.BattleMusicId).IsEqual(11);
            AssertThat(afterEnter.BgmStreamLoaded).IsTrue();
            AssertThat(afterEnter.BgmStreamUri).EndsWith("/Bgm/bgm_0005.res");
            AssertThat(afterEnter.RecentSfxEvents.Any(e => e.SoundId == 45 && e.Source == AudioSoundSource.Script && e.Tag == "0x0047" && e.StreamLoaded)).IsTrue();

            // Observe 0x00A3 (fallback to BGM 9) + 0x0077 (fade-out to 0) on Search trigger
            bool sawFadingOutFromBgm9 = false;
            void ObserveAudio()
            {
                var snap = host.Main.AudioSnapshot;
                if (snap is { CurrentBgmId: 9, FadePhase: AudioFadePhase.FadingOut, PersistedMusicId: 0 })
                    sawFadingOutFromBgm9 = true;
            }
            host.Main.UpdateCompleted += ObserveAudio;
            try
            {
                host.Tap(Key.Space);
                await host.Wait(() => sawFadingOutFromBgm9, 5000);
                // Wait for 0x0077 fade-out (1.5s half-fade) to finish silencing BGM
                await host.Wait(() => host.Main.AudioSnapshot is { CurrentBgmId: 0, IsPlaying: false, FadePhase: AudioFadePhase.Idle }, 5000);
            }
            finally
            {
                host.Main.UpdateCompleted -= ObserveAudio;
            }

            PalAudioHostSnapshot afterStop = host.Main.AudioSnapshot!;
            AssertThat(sawFadingOutFromBgm9).IsTrue();
            AssertThat(afterStop.CurrentBgmId).IsEqual(0);
            AssertThat(afterStop.PersistedMusicId).IsEqual(0);
            AssertThat(afterStop.IsPlaying).IsFalse();
            AssertThat(afterStop.BgmStreamLoaded).IsFalse();
        }
        finally
        {
            CleanUserDir(saveRoot);
        }
    }

    [TestCase(Timeout = 15000)]
    public void Battle_lifecycle_attached_to_audio_host_emits_bgm_transitions_and_implicit_battle_sfx_probes()
    {
        using var audio = new SyntheticAudioFixture(
            bgmSpecs:
            [
                (5, 22050, 2205, 1102, 2205),   // World BGM
                (33, 22050, 2205, 1102, 2205),  // Battle BGM
                (AudioStateMachine.NormalBattleWinMusicId, 22050, 2205, 1102, 2205), // Victory fanfare (3)
            ],
            sfxSpecs:
            [
                (BattleSfxIds.EnemiesCleared, 22050, 551),
                (BattleSfxIds.BattleUiReady, 22050, 551),
                (101, 22050, 551), // Player attack
                (102, 22050, 551), // Player critical
                (103, 22050, 551), // Player weapon
                (204, 22050, 551), // Enemy death
            ]);

        var manifest = NativeAudioManifest.Load(audio.ManifestUri);
        var state = new AudioStateMachine();
        state.ApplySetMusic(5, 0);
        state.ApplySetBattleMusic(33);

        var host = new PalAudioHost();
        using var runner = ISceneRunner.Load(host, autoFree: true);
        AssertThat(host.IsNodeReady()).IsTrue();
        host.Bind(state, manifest);

        var role = new BattleRoleSnapshot(
            0, 1, 100, 100, 50, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal)
            {
                ["health"] = new(0, 1, 0),
                ["magic"] = new(0, 1, 0),
                ["attack"] = new(0, 1, 0),
                ["magicPower"] = new(0, 1, 0),
                ["defense"] = new(0, 1, 0),
                ["dexterity"] = new(0, 1, 0),
                ["flee"] = new(0, 1, 0),
            },
            [0, 0, 0, 0, 0, 0],
            new int[32],
            [0, 0, 0, 0, 0, 0, 0, 0, 0],
            0);
        int[] levelExp = Enumerable.Range(0, 100).Select(i => Math.Max(1, i * 50)).ToArray();
        var growth = new ClassicBattleGrowthData(levelExp, []);
        var player = new ClassicBattlePlayer(0, 100, 100, 120, 20, 80)
        {
            AttackSound = 101,
            CriticalSound = 102,
            WeaponSound = 103,
        };
        var enemy = new ClassicBattleEnemy(20, Level: 1, Hp: 10, Attack: 10, Defense: 0, Dexterity: 1, PhysicalResistance: 0)
        {
            ObjectId = 20,
            Experience = 120,
            Cash = 50,
            DeathSound = 204,
        };

        var lifecycle = new ClassicBattleLifecycleSession(role, player, enemy, growth, new DeterministicBattleRandom(5, 0, 0, 1));
        lifecycle.AttachAudio(state, startBattleMusic: true);
        host.Sync(0.0);

        PalAudioHostSnapshot battleStart = host.GetSnapshot();
        AssertThat(battleStart.CurrentBgmId).IsEqual(33);
        AssertThat(battleStart.BgmStreamUri).EndsWith("/Bgm/bgm_0033.res");

        lifecycle.SelectAttack(0, 0);
        AssertThat(lifecycle.ResolveNextAction()).IsTrue();
        host.Sync(0.0);

        PalAudioHostSnapshot battleWon = host.GetSnapshot();
        AssertThat(battleWon.CurrentBgmId).IsEqual(AudioStateMachine.NormalBattleWinMusicId);
        AssertThat(battleWon.BgmLoop).IsFalse();
        AssertThat(battleWon.BgmStreamUri).EndsWith("/Bgm/bgm_0003.res");
        AssertThat(battleWon.RecentSfxEvents.Any(e => (e.SoundId == 101 || e.SoundId == 102) && e.Source == AudioSoundSource.Battle && e.StreamLoaded)).IsTrue();
        AssertThat(battleWon.RecentSfxEvents.Any(e => e.SoundId == 103 && e.Source == AudioSoundSource.Battle && e.StreamLoaded)).IsTrue();
        AssertThat(battleWon.RecentSfxEvents.Any(e => e.SoundId == 204 && e.Source == AudioSoundSource.Battle && e.StreamLoaded)).IsTrue();
        AssertThat(battleWon.RecentSfxEvents.Any(e => e.SoundId == BattleSfxIds.EnemiesCleared && e.Source == AudioSoundSource.Battle && e.StreamLoaded)).IsTrue();

        lifecycle.NotifyBattleExited();
        host.Sync(1.0);
        PalAudioHostSnapshot restored = host.GetSnapshot();
        AssertThat(restored.CurrentBgmId).IsEqual(5);
        AssertThat(restored.BgmLoop).IsTrue();
        AssertThat(restored.BgmStreamUri).EndsWith("/Bgm/bgm_0005.res");
    }

    private static string BuildFiveAudioOpcodesCommands()
    {
        var cmds = new JsonArray();
        const int total = 8;
        AddCmd(cmds, 0, 0x0000, """{"op":"end","mode":"keep"}""", total);
        AddCmd(cmds, 1, 0x0043, """{"op":"setMusic","musicId":5,"mode":0}""", total);
        AddCmd(cmds, 2, 0x0045, """{"op":"setBattleMusic","battleMusicId":11}""", total);
        AddCmd(cmds, 3, 0x0047, """{"op":"playSound","soundId":45}""", total);
        AddCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", total);
        AddCmd(cmds, 5, 0x00A3, """{"op":"playCdMusic","track":7,"musicId":9}""", total);
        AddCmd(cmds, 6, 0x0077, """{"op":"stopMusic","fadeUnits":1}""", total);
        AddCmd(cmds, 7, 0x0000, """{"op":"end","mode":"keep"}""", total);
        return cmds.ToJsonString();
    }

    private static void AddCmd(JsonArray cmds, int index, int opcode, string bodyJson, int total)
    {
        var node = JsonNode.Parse(bodyJson)!.AsObject();
        node["label"] = $"L{index:D4}";
        node["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
        cmds.Add(node);
    }

    private sealed class DeterministicBattleRandom(params int[] ints) : IBattleRandom
    {
        private int index;
        public int NextInclusive(int from, int to)
        {
            if (from == to) return from;
            int raw = index < ints.Length ? ints[index++] : from;
            return Math.Clamp(raw, from, to);
        }
        public float NextInclusive(float from, float to) => from;
    }

    private static void CleanUserDir(string userUri)
    {
        string path = ProjectSettings.GlobalizePath(userUri);
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    /// <summary>100% synthetic WAV + audio-manifest.json fixture run through production PrepareAudio.Prepare.</summary>
    private sealed class SyntheticAudioFixture : IDisposable
    {
        private readonly PrepareAudioStagingScope staging;

        public string OutputUri => staging.OutputUri;
        public string ManifestUri => PrepareResult.ManifestUri;
        public PrepareAudioResult PrepareResult { get; }
        public Dictionary<int, byte[]> ExpectedBgmPcm { get; } = new();
        public Dictionary<int, byte[]> ExpectedSfxPcm { get; } = new();

        public SyntheticAudioFixture(
            (int Id, int SampleRate, int SampleCount, int LoopBegin, int LoopEnd)[] bgmSpecs,
            (int Id, int SampleRate, int SampleCount)[] sfxSpecs,
            string? outputUri = null)
        {
            staging = new PrepareAudioStagingScope(outputUri);
            if (outputUri is not null && Directory.Exists(staging.OutputDir)) Directory.Delete(staging.OutputDir, true);
            try { PrepareResult = Prepare(bgmSpecs, sfxSpecs); }
            catch (Exception failure)
            {
                try { staging.Dispose(); }
                catch (AggregateException cleanup) { throw new AggregateException(failure, cleanup); }
                throw;
            }
        }

        private PrepareAudioResult Prepare(
            (int Id, int SampleRate, int SampleCount, int LoopBegin, int LoopEnd)[] bgmSpecs,
            (int Id, int SampleRate, int SampleCount)[] sfxSpecs)
        {
            string inputDir = staging.InputDir;

            Directory.CreateDirectory(Path.Combine(inputDir, "bgm"));
            Directory.CreateDirectory(Path.Combine(inputDir, "sfx"));

            var bgmJson = new List<object>();
            foreach (var spec in bgmSpecs)
            {
                (byte[] wav, byte[] pcm) = BuildSyntheticWav(spec.SampleRate, spec.SampleCount, 330.0 + spec.Id * 15.0);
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
                (byte[] wav, byte[] pcm) = BuildSyntheticWav(spec.SampleRate, spec.SampleCount, 700.0 + spec.Id * 5.0);
                ExpectedSfxPcm[spec.Id] = pcm;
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

            return PrepareAudio.Prepare(inputDir, staging.OutputDir);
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

        public void Dispose() => staging.Dispose();
    }

    /// <summary>Minimal synthetic single-scene PalWorldManifest fixture for testing the 5 audio opcodes in Main.</summary>
    private sealed class AudioWorldFixture : IDisposable
    {
        private const string FakeSha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        public string AssetRootUri { get; }
        public string RootUri => AssetRootUri + "/World";
        public string ManifestUri => RootUri + "/WorldManifest.res";

        public AudioWorldFixture(int scene1OnEnter, int obj1Trigger, string commandsJson)
        {
            AssetRootUri = "res://Assets/RuntimeTests/audio-world-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));

            var pal0Day = new PalPalette
            {
                PaletteId = 0, Lighting = "day", SelectedLighting = "day",
                Rgb = Enumerable.Range(0, 768).Select(i => (byte)(i & 255)).ToArray(),
            };
            Save(pal0Day, "Palettes/Palette-0.res");

            var map1 = SaveMap(1);
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in new[] { 1, 2, 3, 4, 5, 6, 10 })
            {
                string rel = $"Sprites/Sprite-{sid}.res";
                sprites[sid] = SaveSprite(sid, rel);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            var globalObjs = new[]
            {
                new PalGlobalEventObject
                {
                    OwnerId = 1, X = 144, Y = 120, State = 1, VanishTime = 0, Layer = 0,
                    TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1, Direction = 0, CurrentFrame = 0,
                }
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.res");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive
            {
                FormatVersion = 1,
                SourceIdentity = FakeSha,
                InstructionCount = instructionCount,
                IndexText = indexText,
            };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.res");

            var scene1 = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 1, BundleSha256 = FakeSha,
                SpriteIds = [10], Map = map1, Palette = pal0Day,
            };
            scene1.Sprites.Add(sprites[10]);
            Save(scene1, "Scenes/Scene-1.res");

            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1, SceneId = 1, EnteringScene = true,
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = [0],
            };
            for (int r = 0; r < 6; r++)
            {
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, SpriteNum = r + 1, Level = r + 1, MaxHp = 100, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], AttackStrength = 20, MagicStrength = 15, Defense = 10,
                    Dexterity = 12, FleeRate = 10, WalkFrames = 3, Magic = [],
                });
            }

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1,
                BundleSha256 = FakeSha,
                ScenesSelection = "1",
                TotalSceneCount = 1,
                SelectedSceneIds = [1],
                DefaultPaletteId = 0,
                DefaultLighting = "day",
                SpriteUris = spriteUris,
                PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3],
                PartyRoleNameWords = [0, 0, 0, 0, 0, 0],
                FollowerSpriteIds = [],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.res",
                EventArchiveUri = RootUri + "/EventArchive.res",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.res";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.res", TilesResourceUri = RootUri + "/Tiles/Tiles-1.res" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 1, Selected = true, SpriteIds = [10], SceneResourceUri = RootUri + "/Scenes/Scene-1.res" });
            Save(manifest, "WorldManifest.res");
            Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.EnsureMissingDomains(AssetRootUri);
        }

        private PalMap SaveMap(int mapId)
        {
            var tiles = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
            {
                var img = Image.CreateEmpty(32, 15, false, Image.Format.Rgba8);
                img.Fill(new Color(0.2f, 0.3f, 0.4f, 1f));
                tiles.Frames.Add(new PalFrame
                {
                    Index = f, Width = 32, Height = 15,
                    Indices = Enumerable.Repeat((byte)(0x10 + f), 32 * 15).ToArray(),
                    Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            Save(tiles, $"Tiles/Tiles-{mapId}.res");
            const int cells = 16384;
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2,
                DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                Tiles = tiles,
                RawCells = new int[cells],
            };
            return Save(map, $"Maps/Map-{mapId}.res");
        }

        private PalSprite SaveSprite(int spriteId, string rel)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color(0.5f, 0.5f, 0.5f, 1f));
                sprite.Frames.Add(new PalFrame
                {
                    Index = f, SourceOffset = f * 16, Width = 16, Height = 24,
                    Indices = Enumerable.Repeat((byte)(0x40 + f), 16 * 24).ToArray(),
                    Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            return Save(sprite, rel);
        }

        private T Save<T>(T resource, string rel) where T : Resource
        {
            string uri = RootUri + "/" + rel;
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var err = ResourceSaver.Save(resource, uri, ResourceSaver.SaverFlags.Compress);
            if (err != Error.Ok) throw new InvalidOperationException($"Failed to save {uri}: {err}");
            resource.SetPathCache(uri);
            return resource;
        }

        public void Dispose()
        {
            string full = ProjectSettings.GlobalizePath(AssetRootUri);
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
