using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Audio;
using Pal.Game.Profiles;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Audio;

/// <summary>One dispatched SFX event recorded by <see cref="PalAudioHost"/> for deterministic T1/T3 probes.</summary>
public sealed record PalAudioSfxRecord(
    long Sequence,
    int SoundId,
    AudioSoundSource Source,
    string? Tag,
    bool StreamLoaded,
    string? StreamUri,
    int PoolSlot);

/// <summary>Read-only runtime audio host snapshot for deterministic assertions under --audio-driver Dummy and GPU runs.</summary>
public sealed record PalAudioHostSnapshot(
    int CurrentBgmId,
    int? PendingBgmId,
    bool BgmLoop,
    int? CdTrack,
    bool IsPlaying,
    bool BgmStreamLoaded,
    string? BgmStreamUri,
    bool BgmPlayerPlaying,
    AudioFadePhase FadePhase,
    double CurrentGain,
    double EffectiveGain,
    float BgmVolumeDb,
    bool MusicEnabled,
    bool SoundEnabled,
    int PersistedMusicId,
    int PersistedMusicMode,
    int BattleMusicId,
    int ActiveSfxVoiceCount,
    long TotalSfxDispatched,
    IReadOnlyList<PalAudioSfxRecord> RecentSfxEvents,
    double MasterVolume = 1.0,
    double BgmVolume = 1.0,
    double SfxVolume = 1.0,
    bool MusicMuted = false,
    bool SoundMuted = false,
    bool BgmUsesRixSynth = false,
    bool LifecycleSuspended = false,
    bool BgmStreamPaused = false);

/// <summary>Godot audio playback host consuming <see cref="AudioStateMachine"/> and <see cref="NativeAudioManifest"/>.
/// Drives one BGM <see cref="AudioStreamPlayer"/> (track switching, seamless loop, fade-in/out volume)
/// and a concurrent pool of one-shot SFX <see cref="AudioStreamPlayer"/> voices, while exposing a
/// read-only observable state snapshot for T1/T3 verification under --audio-driver Dummy.</summary>
public partial class PalAudioHost : Node
{
    public const int DefaultSfxPoolSize = 8;
    public const int DefaultRecentSfxCapacity = 64;
    public const float SilenceDb = -80.0f;
    public const float RixGeneratorBufferSeconds = 0.4f;
    private const int RixPushChunkFrames = 512;
    // CD tracks occupy their own range in the native music catalog (PAL_CDTRACK_BASE).
    private const int CdTrackBase = 10000;
    // Workaround for Godot 4.7.2-stable upstream bug (godotengine/godot#92349):
    // AudioStreamGeneratorPlayback stores a raw non-owning AudioStreamGenerator* pointer while
    // AudioServer fades out stopped playbacks asynchronously on the audio thread. Releasing the
    // only Ref<AudioStreamGenerator> on Stop()+Stream=null or _ExitTree() frees the generator
    // mid-mix, reading garbage mix_rate -> NaN -> mix_increment=2^63 -> infinite loop holding
    // AudioDriver::lock(). AudioStreamGenerator is stateless config (mix_rate + buffer_length),
    // so sharing one immutable instance per sample rate keeps the pointer valid across fades.
    private static readonly Dictionary<int, AudioStreamGenerator> RixGeneratorsBySampleRate = new();

    private readonly AudioStreamPlayer bgmPlayer;
    private readonly AudioStreamPlayer[] sfxPool;
    private readonly List<PalAudioSfxRecord> recentSfxEvents = new();
    private readonly int recentSfxCapacity;
    private readonly short[] rixSampleScratch = new short[RixPushChunkFrames];
    private readonly Vector2[] rixFrameScratch = new Vector2[RixPushChunkFrames];

    private int activeBgmId = -1;
    private bool activeBgmLoop;
    private string? activeStreamUri;
    private RixStreamPlayer? activeRixPlayer;
    private AudioStreamGeneratorPlayback? activeRixPlayback;
    private int rixBufferCapacity;
    private bool drainingRix;
    private int? drainedFadeSource;
    private int sfxPoolCursor;
    private int lastSfxId;
    private AudioStreamPlayer? lastSfxVoice;
    private long totalSfxDispatched;
    private bool lifecycleSuspended;

    public AudioStateMachine? StateMachine { get; private set; }
    public NativeAudioManifest? Manifest { get; private set; }
    public AudioStreamPlayer BgmPlayer => bgmPlayer;
    public IReadOnlyList<AudioStreamPlayer> SfxPlayers => sfxPool;
    public int SfxPoolSize => sfxPool.Length;
    public double MasterVolume { get; private set; } = 1.0;
    public double BgmVolume { get; private set; } = 1.0;
    public double SfxVolume { get; private set; } = 1.0;
    public bool MusicMuted { get; private set; }
    public bool SoundMuted { get; private set; }
    /// <summary>True while the system lifecycle audio suspend layer is active (mutes Master bus and pauses streams without mutating user settings).</summary>
    public bool IsLifecycleSuspended => lifecycleSuspended;

    public PalAudioHost() : this(DefaultSfxPoolSize, DefaultRecentSfxCapacity)
    {
    }

    public PalAudioHost(int sfxPoolSize, int recentSfxCapacity = DefaultRecentSfxCapacity)
    {
        if (sfxPoolSize < 1)
            throw new ArgumentOutOfRangeException(nameof(sfxPoolSize), "SFX pool size must be at least 1.");
        if (recentSfxCapacity < 1)
            throw new ArgumentOutOfRangeException(nameof(recentSfxCapacity), "Recent SFX capacity must be at least 1.");

        Name = "PalAudioHost";
        this.recentSfxCapacity = recentSfxCapacity;

        bgmPlayer = new AudioStreamPlayer
        {
            Name = "BgmPlayer",
            VolumeDb = SilenceDb,
        };
        bgmPlayer.Finished += OnBgmPlayerFinished;
        AddChild(bgmPlayer);

        sfxPool = new AudioStreamPlayer[sfxPoolSize];
        for (int i = 0; i < sfxPoolSize; i++)
        {
            var voice = new AudioStreamPlayer
            {
                Name = $"SfxPlayer{i}",
                VolumeDb = 0.0f,
            };
            sfxPool[i] = voice;
            AddChild(voice);
        }
    }

    public override void _Ready()
    {
        if (StateMachine is not null)
            Sync(0.0);
    }

    public override void _Process(double delta)
    {
        if (lifecycleSuspended)
            return;
        FillRixBuffer();
    }

    /// <summary>Activates or releases the independent system lifecycle audio suspend layer (#669).
    /// Mutes the Master bus and sets <see cref="AudioStreamPlayer.StreamPaused"/> on BGM/SFX voices
    /// to preserve exact playback breakpoints without mutating persisted volume or mute settings.</summary>
    public void SetLifecycleSuspended(bool suspended)
    {
        if (lifecycleSuspended == suspended)
            return;

        lifecycleSuspended = suspended;
        ApplyMasterBusVolume();
        bgmPlayer.StreamPaused = suspended;
        for (int i = 0; i < sfxPool.Length; i++)
            sfxPool[i].StreamPaused = suspended;

        if (!suspended)
            FillRixBuffer();
    }

    /// <summary>Binds this host to a Core <see cref="AudioStateMachine"/> and an optional native <see cref="NativeAudioManifest"/>.
    /// Automatically replays <see cref="MusicMuted"/> / <see cref="SoundMuted"/> and reapplies bus/player gains so desktop
    /// audio settings survive New Game, Load Save, and Return to Title.</summary>
    public void Bind(AudioStateMachine stateMachine, NativeAudioManifest? manifest = null)
    {
        ArgumentNullException.ThrowIfNull(stateMachine);
        StateMachine = stateMachine;
        // A world rebind keeps the SFX pool playing, including its last voice.
        if (manifest is null || !ReferenceEquals(manifest, Manifest))
            lastSfxVoice = null;
        BindManifest(manifest);
        activeBgmLoop = false;
        activeStreamUri = null;
        activeRixPlayer = null;
        activeRixPlayback = null;
        if (bgmPlayer.Playing)
            bgmPlayer.Stop();
        bgmPlayer.Stream = null;
        bgmPlayer.VolumeDb = SilenceDb;
        StateMachine.SetMusicEnabled(!MusicMuted);
        StateMachine.SetSoundEnabled(!SoundMuted);
        ApplyMasterBusVolume();
        ApplySfxPoolVolume();
        Sync(0.0);
    }

    /// <summary>Applies desktop audio settings (Master/BGM/SFX volumes and Music/Sound mutes) to
    /// <see cref="AudioServer"/> Master bus (uniformly covering BGM, SFX, and cutscene VideoStreamPlayer),
    /// <see cref="BgmPlayer"/>, <see cref="SfxPlayers"/>, and the bound <see cref="AudioStateMachine"/>.</summary>
    public void ApplySettings(DesktopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        DesktopSettings normalized = settings.Normalize();
        MasterVolume = normalized.MasterVolume;
        BgmVolume = normalized.BgmVolume;
        SfxVolume = normalized.SfxVolume;
        MusicMuted = normalized.MusicMuted;
        SoundMuted = normalized.SoundMuted;

        ApplyMasterBusVolume();
        ApplySfxPoolVolume();
        if (StateMachine is not null)
        {
            StateMachine.SetMusicEnabled(!MusicMuted);
            StateMachine.SetSoundEnabled(!SoundMuted);
            bgmPlayer.VolumeDb = GainToDb(StateMachine.EffectiveGain * BgmVolume);
        }
    }

    /// <summary>Replaces the loaded native audio manifest and re-syncs the active track.</summary>
    public void SetManifest(NativeAudioManifest? manifest)
    {
        lastSfxVoice = null;
        BindManifest(manifest);
        Sync(0.0);
    }

    private void BindManifest(NativeAudioManifest? manifest)
    {
        Manifest = manifest;
        drainedFadeSource = null;
        activeBgmId = -1;
        StateMachine?.SetAvailableCdTracks(EnumerateCdTracks(manifest));
    }

    private static IEnumerable<int> EnumerateCdTracks(NativeAudioManifest? manifest)
    {
        if (manifest is null)
            yield break;
        foreach (int id in manifest.BgmTracksById.Keys)
        {
            if (id > CdTrackBase)
                yield return id - CdTrackBase;
        }
    }

    /// <summary>Advances the bound <see cref="AudioStateMachine"/> by <paramref name="deltaSeconds"/>,
    /// applies BGM track/loop/fade gain to <see cref="BgmPlayer"/>, and dispatches all drained SFX events
    /// to the concurrent <see cref="SfxPlayers"/> pool.</summary>
    public void Sync(double deltaSeconds)
    {
        if (StateMachine is null || lifecycleSuspended)
            return;

        if (deltaSeconds > 0.0)
            StateMachine.Advance(deltaSeconds);

        AudioStateSnapshot core = StateMachine.GetSnapshot();
        ApplyBgmState(core);
        FillRixBuffer();
        DispatchPendingSounds();
    }

    /// <summary>Returns an immutable read-only snapshot of the audio host state.</summary>
    public PalAudioHostSnapshot GetSnapshot()
    {
        AudioStateSnapshot core = StateMachine?.GetSnapshot() ?? new AudioStateSnapshot(
            MusicId: 0,
            PendingMusicId: null,
            Loop: false,
            PendingLoop: false,
            CdTrack: null,
            FadePhase: AudioFadePhase.Idle,
            CurrentGain: 0.0,
            EffectiveGain: 0.0,
            IsPlaying: false,
            MusicEnabled: true,
            SoundEnabled: true,
            PersistedMusicId: 0,
            PersistedMusicMode: 0,
            BattleMusicId: 0,
            PendingSoundCount: 0);

        int activeVoices = 0;
        for (int i = 0; i < sfxPool.Length; i++)
        {
            if (sfxPool[i].Playing)
                activeVoices++;
        }

        return new PalAudioHostSnapshot(
            CurrentBgmId: core.MusicId,
            PendingBgmId: core.PendingMusicId,
            BgmLoop: core.CdTrack is > 0 || core.Loop,
            CdTrack: core.CdTrack,
            IsPlaying: core.IsPlaying,
            BgmStreamLoaded: bgmPlayer.Stream is not null,
            BgmStreamUri: activeStreamUri,
            BgmPlayerPlaying: bgmPlayer.Playing,
            FadePhase: core.FadePhase,
            CurrentGain: core.CurrentGain,
            EffectiveGain: core.EffectiveGain,
            BgmVolumeDb: bgmPlayer.VolumeDb,
            MusicEnabled: core.MusicEnabled,
            SoundEnabled: core.SoundEnabled,
            PersistedMusicId: core.PersistedMusicId,
            PersistedMusicMode: core.PersistedMusicMode,
            BattleMusicId: core.BattleMusicId,
            ActiveSfxVoiceCount: activeVoices,
            TotalSfxDispatched: totalSfxDispatched,
            RecentSfxEvents: recentSfxEvents.ToArray(),
            MasterVolume: MasterVolume,
            BgmVolume: BgmVolume,
            SfxVolume: SfxVolume,
            MusicMuted: MusicMuted,
            SoundMuted: SoundMuted,
            BgmUsesRixSynth: activeRixPlayer is not null,
            LifecycleSuspended: lifecycleSuspended,
            BgmStreamPaused: bgmPlayer.StreamPaused);
    }

    public override void _ExitTree()
    {
        bgmPlayer.Finished -= OnBgmPlayerFinished;
        if (lifecycleSuspended)
        {
            lifecycleSuspended = false;
            ApplyMasterBusVolume();
        }
        bgmPlayer.StreamPaused = false;
        activeRixPlayer = null;
        activeRixPlayback = null;
        if (bgmPlayer.Playing)
            bgmPlayer.Stop();
        for (int i = 0; i < sfxPool.Length; i++)
        {
            sfxPool[i].StreamPaused = false;
            if (sfxPool[i].Playing)
                sfxPool[i].Stop();
        }
    }

    private static AudioStreamGenerator GetOrCreateRixGenerator(int sampleRate)
    {
        if (RixGeneratorsBySampleRate.TryGetValue(sampleRate, out AudioStreamGenerator? cached)
            && GodotObject.IsInstanceValid(cached))
            return cached;

        var created = new AudioStreamGenerator
        {
            MixRate = sampleRate,
            BufferLength = RixGeneratorBufferSeconds,
        };
        RixGeneratorsBySampleRate[sampleRate] = created;
        return created;
    }

    private static void ApplyWavLoop(AudioStreamWav wav, PalAudioTrackRecord record, bool loop)
    {
        if (loop)
        {
            wav.LoopBegin = record.LoopEnabled ? record.LoopBeginSample : 0;
            wav.LoopEnd = record.LoopEnabled ? record.LoopEndSample : record.SampleCount;
        }
        wav.LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled;
    }

    private static int BgmStreamId(AudioStateSnapshot core) =>
        core.CdTrack is int track ? CdTrackBase + track : core.MusicId;

    // Bind runs Sync(0): resolve only the current stream, not a pending fade target.
    internal void ValidateCandidateBgm(AudioStateMachine candidate)
    {
        if (Manifest is null) return;
        candidate.SetAvailableCdTracks(EnumerateCdTracks(Manifest));
        int streamId = BgmStreamId(candidate.GetSnapshot());
        if (streamId <= 0 || !Manifest.BgmTracksById.TryGetValue(streamId, out var record)) return;
        if (NativeAudioManifest.IsRixTrack(record))
            Manifest.LoadBgmRixTrack(streamId);
        else
            Manifest.LoadBgmStream(streamId);
    }

    private void ApplyBgmState(AudioStateSnapshot core)
    {
        int streamId = BgmStreamId(core);
        // A degenerate loop can run out of samples before its outgoing fade expires.
        // Keep the clock and latest target, but don't restart the exhausted source.
        if (drainedFadeSource == streamId && core.PendingMusicId is not null)
            return;
        drainedFadeSource = null;
        bool loop = core.CdTrack is > 0 || core.Loop;
        if (streamId == activeBgmId && loop != activeBgmLoop)
        {
            activeBgmLoop = loop;
            if (activeRixPlayer is not null)
            {
                activeRixPlayer.Loop = activeBgmLoop;
                if (!activeRixPlayer.IsFinished)
                    drainingRix = false;
            }
            else if (bgmPlayer.Stream is AudioStreamWav current && Manifest is not null)
                ApplyWavLoop(current, Manifest.BgmTracksById[activeBgmId], activeBgmLoop);
        }

        if (streamId != activeBgmId)
        {
            activeBgmId = streamId;
            activeBgmLoop = loop;
            activeRixPlayer = null;
            activeRixPlayback = null;

            if (activeBgmId <= 0)
            {
                if (bgmPlayer.Playing)
                    bgmPlayer.Stop();
                bgmPlayer.Stream = null;
                activeStreamUri = null;
            }
            else if (Manifest is not null && Manifest.BgmTracksById.TryGetValue(activeBgmId, out PalAudioTrackRecord? record))
            {
                if (NativeAudioManifest.IsRixTrack(record))
                {
                    PalRixTrack? rix = Manifest.LoadBgmRixTrack(activeBgmId);
                    if (rix is not null)
                    {
                        if (bgmPlayer.Playing)
                            bgmPlayer.Stop();
                        int sampleRate = rix.SampleRate > 0 ? rix.SampleRate : RixSequencer.OutputSampleRate;
                        activeRixPlayer = new RixStreamPlayer(rix.RixBytes, sampleRate, loop: activeBgmLoop);
                        bgmPlayer.Stream = GetOrCreateRixGenerator(sampleRate);
                        activeStreamUri = record.StreamUri;
                        bgmPlayer.VolumeDb = GainToDb(core.EffectiveGain * BgmVolume);
                        PalAssetConsumptionProbe.RecordAudioBgm(activeBgmId);
                        if (IsInsideTree())
                            bgmPlayer.Play();
                    }
                    else
                    {
                        if (bgmPlayer.Playing)
                            bgmPlayer.Stop();
                        bgmPlayer.Stream = null;
                        activeStreamUri = null;
                    }
                }
                else
                {
                    AudioStreamWav? wav = Manifest.LoadBgmStream(activeBgmId);
                    if (wav is not null)
                    {
                        ApplyWavLoop(wav, record, activeBgmLoop);
                        bgmPlayer.Stream = wav;
                        activeStreamUri = record.StreamUri;
                        bgmPlayer.VolumeDb = GainToDb(core.EffectiveGain * BgmVolume);
                        PalAssetConsumptionProbe.RecordAudioBgm(activeBgmId);
                        if (IsInsideTree())
                            bgmPlayer.Play();
                    }
                    else
                    {
                        if (bgmPlayer.Playing)
                            bgmPlayer.Stop();
                        bgmPlayer.Stream = null;
                        activeStreamUri = null;
                    }
                }
            }
            else
            {
                if (bgmPlayer.Playing)
                    bgmPlayer.Stop();
                bgmPlayer.Stream = null;
                activeStreamUri = null;
            }
        }
        else if (activeBgmId > 0 && bgmPlayer.Stream is not null && !bgmPlayer.Playing && IsInsideTree() && core.IsPlaying)
        {
            bgmPlayer.Play();
            activeRixPlayback = null;
        }

        bgmPlayer.VolumeDb = GainToDb(core.EffectiveGain * BgmVolume);
        if (!core.IsPlaying && bgmPlayer.Playing)
        {
            bgmPlayer.Stop();
            activeRixPlayback = null;
        }
    }

    private void FillRixBuffer()
    {
        if (activeRixPlayer is null || !bgmPlayer.Playing)
            return;

        if (activeRixPlayback is null)
        {
            activeRixPlayback = bgmPlayer.GetStreamPlayback() as AudioStreamGeneratorPlayback;
            if (activeRixPlayback is null)
                return;
            rixBufferCapacity = activeRixPlayback.GetFramesAvailable();
            drainingRix = false;
        }

        int framesAvailable = activeRixPlayback.GetFramesAvailable();
        if (drainingRix)
        {
            // A successful final push only queues PCM. Wait for this generator to consume it.
            if (framesAvailable == rixBufferCapacity)
            {
                bgmPlayer.Stop();
                bgmPlayer.Stream = null;
                activeRixPlayer = null;
                activeRixPlayback = null;
                activeStreamUri = null;
                if (StateMachine is { } state && BgmStreamId(state.GetSnapshot()) == activeBgmId)
                {
                    if (state.CdTrack is null && !state.Loop)
                        state.NotifyTrackFinished();
                    else if (state.PendingMusicId is not null)
                        drainedFadeSource = activeBgmId;
                    else
                        state.PlayMusic(0, loop: false, fadeSeconds: 0);
                }
                activeBgmId = -1;
            }
            return;
        }
        while (framesAvailable >= RixPushChunkFrames)
        {
            activeRixPlayer.RenderSamples(rixSampleScratch);
            for (int i = 0; i < RixPushChunkFrames; i++)
            {
                float sample = rixSampleScratch[i] * (1.0f / 32768.0f);
                rixFrameScratch[i] = new Vector2(sample, sample);
            }

            if (!activeRixPlayback.PushBuffer(rixFrameScratch))
                break;

            framesAvailable -= RixPushChunkFrames;
            if (activeRixPlayer.IsFinished)
            {
                drainingRix = true;
                break;
            }
        }
    }

    private void DispatchPendingSounds()
    {
        if (StateMachine is null)
            return;

        IReadOnlyList<AudioSoundEvent> events = StateMachine.DrainSounds();
        if (events.Count == 0)
            return;

        for (int i = 0; i < events.Count; i++)
        {
            AudioSoundEvent evt = events[i];
            if (evt.SoundId == lastSfxId && lastSfxVoice is { Playing: true })
                continue;

            int slot = SelectSfxSlot();
            AudioStreamWav? wav = Manifest?.LoadSfxStream(evt.SoundId);
            string? uri = Manifest is not null && Manifest.SfxTracksById.TryGetValue(evt.SoundId, out var rec)
                ? rec.StreamUri
                : null;

            if (wav is not null)
            {
                AudioStreamPlayer player = sfxPool[slot];
                player.Stream = wav;
                player.VolumeDb = EffectiveSfxVolumeDb();
                if (IsInsideTree())
                {
                    player.Play();
                    lastSfxId = evt.SoundId;
                    lastSfxVoice = player;
                }
                PalAssetConsumptionProbe.RecordAudioSfx(evt.SoundId);
            }

            totalSfxDispatched++;
            recentSfxEvents.Add(new PalAudioSfxRecord(
                Sequence: totalSfxDispatched,
                SoundId: evt.SoundId,
                Source: evt.Source,
                Tag: evt.Tag,
                StreamLoaded: wav is not null,
                StreamUri: uri,
                PoolSlot: slot));

            if (recentSfxEvents.Count > recentSfxCapacity)
                recentSfxEvents.RemoveAt(0);
        }
    }

    private int SelectSfxSlot()
    {
        for (int i = 0; i < sfxPool.Length; i++)
        {
            int idx = (sfxPoolCursor + i) % sfxPool.Length;
            if (!sfxPool[idx].Playing)
            {
                sfxPoolCursor = (idx + 1) % sfxPool.Length;
                return idx;
            }
        }

        int fallback = sfxPoolCursor;
        sfxPoolCursor = (sfxPoolCursor + 1) % sfxPool.Length;
        return fallback;
    }

    private void OnBgmPlayerFinished()
    {
        if (StateMachine is { Loop: false, MusicId: > 0 })
        {
            StateMachine.NotifyTrackFinished();
            activeBgmId = -1;
            activeStreamUri = null;
        }
    }

    private void ApplyMasterBusVolume()
    {
        if (AudioServer.BusCount <= 0)
            return;
        AudioServer.SetBusVolumeDb(0, GainToDb(MasterVolume));
        AudioServer.SetBusMute(0, lifecycleSuspended || MasterVolume <= 0.0001);
    }

    private void ApplySfxPoolVolume()
    {
        float db = EffectiveSfxVolumeDb();
        for (int i = 0; i < sfxPool.Length; i++)
            sfxPool[i].VolumeDb = db;
    }

    private float EffectiveSfxVolumeDb() => SoundMuted ? SilenceDb : GainToDb(SfxVolume);

    public static float GainToDb(double linearGain)
    {
        if (linearGain <= 0.0001)
            return SilenceDb;
        return (float)Math.Clamp(Mathf.LinearToDb(linearGain), SilenceDb, 0.0);
    }
}
