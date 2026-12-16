using Microsoft.Extensions.Logging;

namespace Pal.Core.Audio;

internal static partial class AudioLog
{
    [LoggerMessage(
        EventName = "MusicTransition",
        Level = LogLevel.Information,
        Message = "Audio music transition: Track={MusicId}, Loop={Loop}, FadeSeconds={FadeSeconds}, FadePhase={FadePhase}")]
    public static partial void MusicTransition(
        ILogger logger,
        int musicId,
        bool loop,
        double fadeSeconds,
        AudioFadePhase fadePhase);

    [LoggerMessage(
        EventName = "FadeSwitchCompleted",
        Level = LogLevel.Debug,
        Message = "Audio fade-out switch completed: Track={MusicId}, Loop={Loop}, FadePhase={FadePhase}")]
    public static partial void FadeSwitchCompleted(
        ILogger logger,
        int musicId,
        bool loop,
        AudioFadePhase fadePhase);

    [LoggerMessage(
        EventName = "SoundQueued",
        Level = LogLevel.Debug,
        Message = "Audio SFX queued: SoundId={SoundId}, Source={Source}")]
    public static partial void SoundQueued(
        ILogger logger,
        int soundId,
        AudioSoundSource source);

    [LoggerMessage(
        EventName = "BattleAudioStateChanged",
        Level = LogLevel.Information,
        Message = "Audio battle state {Transition}: Track={MusicId}")]
    public static partial void BattleAudioStateChanged(
        ILogger logger,
        string transition,
        int musicId);

    [LoggerMessage(
        EventName = "RixStreamInitialized",
        Level = LogLevel.Debug,
        Message = "RIX stream initialized: SampleRate={SampleRate}, InstrumentCount={InstrumentCount}, PatternBytes={PatternBytes}, RhythmMode={RhythmMode}, Loop={Loop}")]
    public static partial void RixStreamInitialized(
        ILogger logger,
        int sampleRate,
        int instrumentCount,
        int patternBytes,
        bool rhythmMode,
        bool loop);

    [LoggerMessage(
        EventName = "RixStreamFinished",
        Level = LogLevel.Debug,
        Message = "RIX stream finished: TotalSamplesRendered={TotalSamplesRendered}, LoopWrapCount={LoopWrapCount}")]
    public static partial void RixStreamFinished(
        ILogger logger,
        long totalSamplesRendered,
        int loopWrapCount);

    [LoggerMessage(
        EventName = "RixDegenerateZeroTickLoop",
        Level = LogLevel.Warning,
        Message = "RIX stream stopped looping due to degenerate zero-tick pass (LoopWrapCount={LoopWrapCount})")]
    public static partial void RixDegenerateZeroTickLoop(
        ILogger logger,
        int loopWrapCount);
}
