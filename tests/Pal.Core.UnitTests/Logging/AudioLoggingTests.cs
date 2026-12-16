using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using Pal.Core.Audio;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Core.UnitTests.Logging;

public sealed class AudioLoggingTests
{
    [Fact]
    public void AudioStateMachine_logs_music_transitions_and_sound_events()
    {
        var loggerFactory = new FakeLoggerFactory();
        var audio = new AudioStateMachine(cdAvailable: false, loggerFactory: loggerFactory);

        audio.PlayMusic(musicId: 12, loop: true, fadeSeconds: 0.0);
        audio.PlaySound(soundId: 7, source: AudioSoundSource.Script);
        audio.EnterBattle(battleMusicOverride: 21);

        var category = typeof(AudioStateMachine).FullName!;
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == category
            && e.Level == LogLevel.Information
            && e.EventId.Name == "MusicTransition"
            && Equals(e.Properties["MusicId"], 12));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == category
            && e.Level == LogLevel.Debug
            && e.EventId.Name == "SoundQueued"
            && Equals(e.Properties["SoundId"], 7));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == category
            && e.Level == LogLevel.Information
            && e.EventId.Name == "BattleAudioStateChanged"
            && Equals(e.Properties["MusicId"], 21));
    }

    [Fact]
    public void RixStreamPlayer_logs_initialization_and_completion_without_binary_payloads()
    {
        var loggerFactory = new FakeLoggerFactory();
        byte[] rix = BuildSyntheticRix([0x9000, 0xB07F, 0xC045, 0x0002, 0x8000]);

        var player = new RixStreamPlayer(rix, loop: false, loggerFactory: loggerFactory);
        short[] buffer = new short[4096];
        while (!player.IsFinished)
            player.RenderSamples(buffer);

        var category = typeof(RixStreamPlayer).FullName!;
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == category
            && e.Level == LogLevel.Debug
            && e.EventId.Name == "RixStreamInitialized"
            && Equals(e.Properties["InstrumentCount"], 1));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == category
            && e.Level == LogLevel.Debug
            && e.EventId.Name == "RixStreamFinished"
            && (long)e.Properties["TotalSamplesRendered"]! > 0);
    }

    private static byte[] BuildSyntheticRix(ushort[] patternWords)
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

        for (int i = 0; i < patternWords.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(patternOffset + i * 2, 2), patternWords[i]);

        return data;
    }
}
