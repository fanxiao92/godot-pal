using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Events;
using Pal.Core.Save;

namespace Pal.Core.Audio;

/// <summary>Phase of the serial fade-out -> switch -> fade-in transition (rixplay.cpp:94-150).</summary>
public enum AudioFadePhase
{
    Idle,
    FadingOut,
    FadingIn
}

/// <summary>Origin of a one-shot SFX playback request.</summary>
public enum AudioSoundSource
{
    Script,
    Battle,
    System
}

/// <summary>One-shot SFX playback request queued by script 0x0047 or implicit battle events.</summary>
public sealed record AudioSoundEvent(int SoundId, AudioSoundSource Source, string? Tag = null);

/// <summary>Immutable snapshot of the explicit-time audio state machine for hosts and test probes.</summary>
public sealed record AudioStateSnapshot(
    int MusicId,
    int? PendingMusicId,
    bool Loop,
    bool PendingLoop,
    int? CdTrack,
    AudioFadePhase FadePhase,
    double CurrentGain,
    double EffectiveGain,
    bool IsPlaying,
    bool MusicEnabled,
    bool SoundEnabled,
    int PersistedMusicId,
    int PersistedMusicMode,
    int BattleMusicId,
    int PendingSoundCount);

/// <summary>Pure .NET explicit-time-driven audio control state machine for Pal.Core.
/// Models RIX/CD BGM switching, serial fade-out/fade-in timing (rixplay.cpp:94-150, 332-364),
/// 5 script audio opcodes (0x0043/0x0045/0x0047/0x0077/0x00A3), lifecycle BGM contracts
/// (title/new-game/save-load/scene/battle), mute toggles, and a FIFO one-shot SFX queue.</summary>
public sealed class AudioStateMachine
{
    /// <summary>main.c:46 NUM_RIX_TITLE (0x05).</summary>
    public const int TitleSplashMusicId = 5;
    /// <summary>main.c:290 title splash CD track 7.</summary>
    public const int TitleSplashCdTrack = 7;
    /// <summary>ui.h:47 RIX_NUM_OPENINGMENU (4).</summary>
    public const int OpeningMenuMusicId = 4;
    /// <summary>battle.c:1032 boss battle victory fanfare RIX track.</summary>
    public const int BossBattleWinMusicId = 2;
    /// <summary>battle.c:1032 normal battle victory fanfare RIX track.</summary>
    public const int NormalBattleWinMusicId = 3;

    private readonly ILogger<AudioStateMachine> _logger;
    private readonly List<AudioSoundEvent> soundQueue = new();
    private double fadeOutDuration;
    private double fadeInDuration;
    private double fadeElapsed;
    private double fadeStartGain = 1.0;

    // A null catalog keeps the legacy all-or-nothing capability for standalone callers.
    private HashSet<int>? cdTracks;
    private int cdFallbackMusicId;
    public bool CdAvailable { get; set; }
    public int MusicId { get; private set; }
    public int? PendingMusicId { get; private set; }
    public bool Loop { get; private set; }
    public bool PendingLoop { get; private set; }
    public int? CdTrack { get; private set; }
    public AudioFadePhase FadePhase { get; private set; } = AudioFadePhase.Idle;
    public double CurrentGain { get; private set; }
    public bool MusicEnabled { get; private set; } = true;
    public bool SoundEnabled { get; private set; } = true;
    public TriggerMusicState? PersistedMusic { get; private set; }
    public int BattleMusicId { get; private set; }

    /// <summary>True when either a RIX track or a CD track is active.</summary>
    public bool IsPlaying => MusicId > 0 || CdTrack is > 0;

    /// <summary>Effective linear BGM gain (0.0 when muted or silent).</summary>
    public double EffectiveGain => MusicEnabled && IsPlaying ? (CdTrack is > 0 ? 1.0 : CurrentGain) : 0.0;

    /// <summary>Queued one-shot SFX events not yet drained by the audio host.</summary>
    public IReadOnlyList<AudioSoundEvent> PendingSounds => soundQueue.AsReadOnly();

    public AudioStateMachine(bool cdAvailable = false, ILoggerFactory? loggerFactory = null)
    {
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<AudioStateMachine>();
        CdAvailable = cdAvailable;
    }

    private AudioStateMachine(AudioStateMachine source)
    {
        _logger = source._logger;
        CdAvailable = source.CdAvailable;
        cdTracks = source.cdTracks; // Replaced as a whole, never mutated.
        cdFallbackMusicId = source.cdFallbackMusicId;
        MusicId = source.MusicId;
        PendingMusicId = source.PendingMusicId;
        Loop = source.Loop;
        PendingLoop = source.PendingLoop;
        CdTrack = source.CdTrack;
        FadePhase = source.FadePhase;
        CurrentGain = source.CurrentGain;
        MusicEnabled = source.MusicEnabled;
        SoundEnabled = source.SoundEnabled;
        PersistedMusic = source.PersistedMusic;
        BattleMusicId = source.BattleMusicId;
        fadeOutDuration = source.fadeOutDuration;
        fadeInDuration = source.fadeInDuration;
        fadeElapsed = source.fadeElapsed;
        fadeStartGain = source.fadeStartGain;
        soundQueue.AddRange(source.soundQueue);
    }

    /// <summary>Creates an independent copy of this audio state machine for isolated world snapshots.</summary>
    public AudioStateMachine Clone() => new(this);

    public AudioScriptState CaptureScriptState() => new(PersistedMusic, BattleMusicId);

    /// <summary>Commits script words without restarting playback, fades or queued sounds.</summary>
    public void RestoreScriptState(AudioScriptState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        PersistedMusic = state.Music;
        BattleMusicId = state.BattleMusicId;
    }

    /// <summary>Presents an owned script output while its persistent words remain private until commit.</summary>
    public void PresentScript(ScriptAudioIntent intent)
    {
        var persistent = CaptureScriptState();
        try { intent.ApplyTo(this); }
        finally { RestoreScriptState(persistent); }
    }

    /// <summary>Advances the explicit-time BGM fade state machine by <paramref name="deltaSeconds"/>.</summary>
    public void Advance(double deltaSeconds)
    {
        if (double.IsNaN(deltaSeconds) || double.IsInfinity(deltaSeconds) || deltaSeconds < 0.0)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "deltaSeconds must be a finite non-negative number.");
        if (deltaSeconds == 0.0 || FadePhase == AudioFadePhase.Idle)
            return;

        double remainingDelta = deltaSeconds;
        while (remainingDelta > 0.0 && FadePhase != AudioFadePhase.Idle)
        {
            if (FadePhase == AudioFadePhase.FadingOut)
            {
                double remainingOut = fadeOutDuration - fadeElapsed;
                if (remainingDelta < remainingOut)
                {
                    fadeElapsed += remainingDelta;
                    CurrentGain = Math.Clamp(fadeStartGain * (1.0 - fadeElapsed / fadeOutDuration), 0.0, 1.0);
                    return;
                }

                remainingDelta -= Math.Max(0.0, remainingOut);
                CompleteFadeOutSwitch();
            }
            else if (FadePhase == AudioFadePhase.FadingIn)
            {
                double remainingIn = fadeInDuration - fadeElapsed;
                if (remainingDelta < remainingIn)
                {
                    fadeElapsed += remainingDelta;
                    CurrentGain = Math.Clamp(fadeElapsed / fadeInDuration, 0.0, 1.0);
                    return;
                }

                remainingDelta -= Math.Max(0.0, remainingIn);
                FadePhase = AudioFadePhase.Idle;
                CurrentGain = MusicId > 0 ? 1.0 : 0.0;
                fadeElapsed = 0.0;
                fadeInDuration = 0.0;
            }
        }
    }

    /// <summary>Low-level AUDIO_PlayMusic(iNumRIX, fLoop, flFadeTime) transition.</summary>
    public void PlayMusic(int musicId, bool loop, double fadeSeconds)
    {
        if (double.IsNaN(fadeSeconds) || double.IsInfinity(fadeSeconds) || fadeSeconds < 0.0)
            throw new ArgumentOutOfRangeException(nameof(fadeSeconds), "fadeSeconds must be a finite non-negative number.");

        int targetId = musicId < 0 ? 0 : musicId;
        CdTrack = null;

        if (targetId == MusicId && PendingMusicId is null)
        {
            Loop = loop;
            return;
        }

        // A replacement track may change the incoming fade, never the outgoing clock.
        // Explicit immediate stops (including handoff to CD) still silence the current track.
        double halfFade = fadeSeconds / 2.0;
        if (FadePhase == AudioFadePhase.FadingOut && (targetId > 0 || fadeSeconds > 0.0))
        {
            PendingMusicId = targetId;
            PendingLoop = loop;
            fadeInDuration = halfFade;
            AudioLog.MusicTransition(_logger, targetId, loop, fadeSeconds, FadePhase);
            return;
        }

        if (fadeSeconds == 0.0)
        {
            MusicId = targetId;
            Loop = loop;
            PendingMusicId = null;
            PendingLoop = false;
            FadePhase = AudioFadePhase.Idle;
            CurrentGain = targetId > 0 ? 1.0 : 0.0;
            fadeOutDuration = 0.0;
            fadeInDuration = 0.0;
            fadeElapsed = 0.0;
            fadeStartGain = 1.0;
            AudioLog.MusicTransition(_logger, MusicId, Loop, fadeSeconds, FadePhase);
            return;
        }

        // rixplay.cpp:115: no currently playing music skips fade-out and enters fade-in directly.
        if (MusicId <= 0)
        {
            if (targetId <= 0)
            {
                MusicId = 0;
                Loop = false;
                PendingMusicId = null;
                FadePhase = AudioFadePhase.Idle;
                CurrentGain = 0.0;
                return;
            }

            MusicId = targetId;
            Loop = loop;
            PendingMusicId = null;
            PendingLoop = false;
            FadePhase = AudioFadePhase.FadingIn;
            fadeOutDuration = 0.0;
            fadeInDuration = halfFade;
            fadeElapsed = 0.0;
            CurrentGain = 0.0;
            AudioLog.MusicTransition(_logger, MusicId, Loop, fadeSeconds, FadePhase);
            return;
        }

        // Idle or FadingIn -> begin FadingOut proportionally from current gain.
        double startGain = FadePhase == AudioFadePhase.FadingIn ? CurrentGain : 1.0;
        double outDuration = FadePhase == AudioFadePhase.FadingIn ? halfFade * startGain : halfFade;
        PendingMusicId = targetId;
        PendingLoop = loop;
        fadeStartGain = startGain;
        fadeOutDuration = outDuration;
        fadeInDuration = halfFade;
        fadeElapsed = 0.0;
        FadePhase = AudioFadePhase.FadingOut;
        AudioLog.MusicTransition(_logger, targetId, loop, fadeSeconds, FadePhase);

        if (fadeOutDuration <= 0.0)
            CompleteFadeOutSwitch();
    }

    /// <summary>script.c 0x0043 setMusic: op[1]==1 plays once, else loops; op[1]==3 && op[0]!=9 fades over 3.0s.</summary>
    public void ApplySetMusic(int musicId, int mode)
    {
        int normalizedId = Math.Max(0, musicId);
        PersistedMusic = new TriggerMusicState(normalizedId, mode);
        bool loop = mode != 1;
        double fadeSeconds = mode == 3 && normalizedId != 9 ? 3.0 : 0.0;
        PlayMusic(normalizedId, loop, fadeSeconds);
    }

    /// <summary>script.c 0x0045 setBattleMusic: stores wNumBattleMusic without interrupting world BGM.</summary>
    public void ApplySetBattleMusic(int battleMusicId)
    {
        BattleMusicId = Math.Max(0, battleMusicId);
    }

    /// <summary>script.c 0x0077 stopMusic: fades out over (fadeUnits==0 ? 2.0 : fadeUnits*3.0) and clears wNumMusic.</summary>
    public void ApplyStopMusic(int fadeUnits)
    {
        int units = Math.Max(0, fadeUnits);
        double fadeSeconds = units == 0 ? 2.0 : units * 3.0;
        PersistedMusic = new TriggerMusicState(0, 0);
        CdTrack = null;
        PlayMusic(0, loop: false, fadeSeconds);
    }

    /// <summary>Replaces the host's available CD track numbers, falling back if the active track was removed.</summary>
    public void SetAvailableCdTracks(IEnumerable<int> tracks)
    {
        cdTracks = tracks.Where(track => track is > 0 and <= short.MaxValue).ToHashSet();
        CdAvailable = cdTracks.Count > 0;
        if (CdTrack is int active && !cdTracks.Contains(active))
            PlayMusic(cdFallbackMusicId, loop: cdFallbackMusicId > 0, fadeSeconds: 0.0);
    }

    private bool TryPlayCdTrack(int track, int fallbackMusicId)
    {
        if (!CdAvailable || track <= 0 || (cdTracks is not null && !cdTracks.Contains(track)))
            return false;

        PlayMusic(0, loop: false, fadeSeconds: 0.0);
        CdTrack = track;
        cdFallbackMusicId = fallbackMusicId;
        return true;
    }

    /// <summary>script.c 0x00A3 playCdMusic: persists fallbackMusicId; uses CD when available, else falls back to RIX.</summary>
    public void ApplyPlayCdMusic(int track, int fallbackMusicId)
    {
        int normalizedFallback = Math.Max(0, fallbackMusicId);
        PersistedMusic = new TriggerMusicState(normalizedFallback, 0);

        int effectiveTrack = unchecked((short)track);
        if (CdAvailable && effectiveTrack is -1 or -2 && CdTrack is > 0)
        {
            cdFallbackMusicId = normalizedFallback;
            return;
        }

        if (!TryPlayCdTrack(effectiveTrack, normalizedFallback))
            PlayMusic(normalizedFallback, loop: true, fadeSeconds: 0.0);
    }

    /// <summary>Enqueues a one-shot SFX request (script.c 0x0047 / battle implicit SFX). Uses abs(soundId).</summary>
    public void PlaySound(int soundId, AudioSoundSource source = AudioSoundSource.Script, string? tag = null)
    {
        if (!SoundEnabled)
            return;

        int normalized = soundId == int.MinValue ? 0 : Math.Abs(soundId);
        soundQueue.Add(new AudioSoundEvent(normalized, source, tag));
        AudioLog.SoundQueued(_logger, normalized, source);
    }

    /// <summary>Drains all queued one-shot SFX requests in FIFO order.</summary>
    public IReadOnlyList<AudioSoundEvent> DrainSounds()
    {
        if (soundQueue.Count == 0)
            return [];

        var copy = soundQueue.ToArray();
        soundQueue.Clear();
        return copy;
    }

    /// <summary>Notifies the state machine that a non-looping track has reached its end.</summary>
    public void NotifyTrackFinished()
    {
        if (Loop || MusicId <= 0)
            return;

        if (FadePhase == AudioFadePhase.FadingOut)
        {
            CompleteFadeOutSwitch();
            return;
        }

        MusicId = 0;
        FadePhase = AudioFadePhase.Idle;
        CurrentGain = 0.0;
        fadeElapsed = 0.0;
        fadeOutDuration = 0.0;
        fadeInDuration = 0.0;
    }

    public void SetMusicEnabled(bool enabled) => MusicEnabled = enabled;

    public void SetSoundEnabled(bool enabled) => SoundEnabled = enabled;

    /// <summary>main.c:290-294: title splash tries CD track 7, falling back to RIX track 5 with 2.0s fade.</summary>
    public void EnterTitleSplash()
    {
        if (!TryPlayCdTrack(TitleSplashCdTrack, TitleSplashMusicId))
            PlayMusic(TitleSplashMusicId, loop: true, fadeSeconds: 2.0);
    }

    /// <summary>uigame.c:114: opening title menu plays RIX track 4 looping with 1.0s fade.</summary>
    public void EnterTitleMenu()
    {
        CdTrack = null;
        PlayMusic(OpeningMenuMusicId, loop: true, fadeSeconds: 1.0);
    }

    /// <summary>uigame.c:157: leaving title menu fades out BGM over 1.0s.</summary>
    public void ExitTitleMenu()
    {
        CdTrack = null;
        PlayMusic(0, loop: false, fadeSeconds: 1.0);
    }

    /// <summary>global.c:435 + res.c:223: new game resets world/battle music to 0 (scene 1 onEnter sets initial BGM).</summary>
    public void StartNewGame()
    {
        PersistedMusic = new TriggerMusicState(0, 0);
        BattleMusicId = 0;
        CdTrack = null;
        PlayMusic(0, loop: false, fadeSeconds: 0.0);
    }

    /// <summary>res.c:223 + global.c:607-608: restores saved world music and battle music with 1.0s fade.</summary>
    public void RestoreFromSave(PlayerSaveMusic? music, int battleMusicId) =>
        RestoreFromSave(music is null ? null : new TriggerMusicState(music.MusicId, music.Mode), battleMusicId);

    /// <summary>res.c:223 + global.c:607-608: restores saved world music and battle music with 1.0s fade.</summary>
    public void RestoreFromSave(TriggerMusicState? music, int battleMusicId)
    {
        BattleMusicId = Math.Max(0, battleMusicId);
        PersistedMusic = music;
        CdTrack = null;
        int musicId = music?.MusicId ?? 0;
        // A one-shot flag belongs to the script request, not to resumed scene playback.
        PlayMusic(musicId, loop: musicId > 0, fadeSeconds: 1.0);
    }

    /// <summary>play.c:56-76: scene transitions preserve current world BGM seamlessly until onEnter changes it.</summary>
    public void OnSceneTransition()
    {
        // Intentionally preserves MusicId / PersistedMusic / FadePhase; scene onEnter owns any track switch.
    }

    /// <summary>battle.c:717: pre-battle fade-out of exploration BGM over 1.0s.</summary>
    public void BeginBattleFadeOut()
    {
        CdTrack = null;
        PlayMusic(0, loop: false, fadeSeconds: 1.0);
    }

    /// <summary>battle.c:728: starts battle BGM (preserving persisted world BGM for post-battle restore).</summary>
    public void EnterBattle(int? battleMusicOverride = null)
    {
        CdTrack = null;
        int track = battleMusicOverride ?? BattleMusicId;
        AudioLog.BattleAudioStateChanged(_logger, "EnterBattle", track);
        PlayMusic(track, loop: true, fadeSeconds: 0.0);
    }

    /// <summary>battle.c:1032: plays one-shot battle victory fanfare (2 for boss, 3 for normal) when EXP is gained.</summary>
    public void EnterBattleVictory(bool isBoss, bool expGained = true)
    {
        if (!expGained)
            return;

        CdTrack = null;
        int track = isBoss ? BossBattleWinMusicId : NormalBattleWinMusicId;
        AudioLog.BattleAudioStateChanged(_logger, "BattleVictory", track);
        PlayMusic(track, loop: false, fadeSeconds: 0.0);
    }

    /// <summary>Fades out battle BGM on defeat over 1.0s.</summary>
    public void EnterBattleDefeat()
    {
        CdTrack = null;
        AudioLog.BattleAudioStateChanged(_logger, "BattleDefeat", 0);
        PlayMusic(0, loop: false, fadeSeconds: 1.0);
    }

    /// <summary>battle.c:1849: restores persisted world BGM with 1.0s fade when exiting battle.</summary>
    public void ExitBattle() => ExitBattle(CaptureScriptState());

    /// <summary>Restores the settled script's world track before the outer trigger continues.</summary>
    public void ExitBattle(AudioScriptState state)
    {
        CdTrack = null;
        int worldMusic = state.Music?.MusicId ?? 0;
        AudioLog.BattleAudioStateChanged(_logger, "ExitBattle", worldMusic);
        PlayMusic(worldMusic, loop: true, fadeSeconds: 1.0);
    }

    /// <summary>Returns an immutable snapshot of the current audio state.</summary>
    public AudioStateSnapshot GetSnapshot() => new(
        MusicId: MusicId,
        PendingMusicId: PendingMusicId,
        Loop: Loop,
        PendingLoop: PendingLoop,
        CdTrack: CdTrack,
        FadePhase: FadePhase,
        CurrentGain: CurrentGain,
        EffectiveGain: EffectiveGain,
        IsPlaying: IsPlaying,
        MusicEnabled: MusicEnabled,
        SoundEnabled: SoundEnabled,
        PersistedMusicId: PersistedMusic?.MusicId ?? 0,
        PersistedMusicMode: PersistedMusic?.Mode ?? 0,
        BattleMusicId: BattleMusicId,
        PendingSoundCount: soundQueue.Count);

    private void CompleteFadeOutSwitch()
    {
        int nextId = PendingMusicId ?? 0;
        bool nextLoop = PendingLoop;
        PendingMusicId = null;
        PendingLoop = false;
        fadeOutDuration = 0.0;
        fadeElapsed = 0.0;
        fadeStartGain = 1.0;

        MusicId = nextId;
        Loop = nextLoop;

        if (MusicId <= 0)
        {
            MusicId = 0;
            FadePhase = AudioFadePhase.Idle;
            CurrentGain = 0.0;
            fadeInDuration = 0.0;
        }
        else if (fadeInDuration > 0.0)
        {
            FadePhase = AudioFadePhase.FadingIn;
            CurrentGain = 0.0;
        }
        else
        {
            FadePhase = AudioFadePhase.Idle;
            CurrentGain = 1.0;
        }

        AudioLog.FadeSwitchCompleted(_logger, MusicId, Loop, FadePhase);
    }
}
