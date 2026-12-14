using System;
using System.Buffers.Binary;
using Godot;
using Pal.Core.Audio;
using Pal.Game.Resources;

namespace Pal.Game.Tests.Synthetic;

/// <summary>Pure C# copyright-free audio resource generator producing valid minimal RIX tracks
/// (<see cref="PalRixTrack"/> passing <see cref="RixSequencer.Validate"/>) and 16-bit mono PCM
/// SFX streams (<see cref="AudioStreamWav"/>).</summary>
public static class SyntheticAudio
{
    public const int DefaultRixSampleRate = 49716;
    public const int DefaultSfxSampleRate = 22050;
    public const int DefaultSfxSampleCount = 64;
    public const string DefaultSourceIdentity = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    /// <summary>Builds a minimal valid Softstar RIX byte buffer (header + 1 silent instrument +
    /// 1 short delay + 0x8000 end marker) that passes <see cref="RixSequencer.Validate"/>.</summary>
    public static byte[] CreateMinimalRixBytes()
    {
        const int headerSize = 16;
        const int instrumentSize = 64; // RixSequencer.InstrumentByteLength
        const int patternOffset = headerSize + instrumentSize;
        const int patternSize = 4; // 2-byte delay (1 tick) + 2-byte end marker (0x8000)

        var data = new byte[patternOffset + patternSize];
        data[0] = 0xAA;
        data[1] = 0x55;
        data[2] = 0x00; // melodic mode
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x08, 2), headerSize);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x0C, 2), patternOffset);
        // Delay 1 tick (param=0x01, cmd=0x00), then end-of-track (param=0x00, cmd=0x80).
        data[patternOffset + 0] = 0x01;
        data[patternOffset + 1] = 0x00;
        data[patternOffset + 2] = 0x00;
        data[patternOffset + 3] = 0x80;
        return data;
    }

    public static PalRixTrack CreateRixTrack(
        int trackId = 1,
        int sampleRate = DefaultRixSampleRate,
        string sourceIdentity = DefaultSourceIdentity) =>
        new()
        {
            TrackId = trackId,
            SampleRate = sampleRate,
            RixBytes = CreateMinimalRixBytes(),
            SourceArchive = "mus.mkf",
            SourceSha256 = sourceIdentity,
        };

    public static AudioStreamWav CreateSfxWav(
        int sampleRate = DefaultSfxSampleRate,
        int sampleCount = DefaultSfxSampleCount)
    {
        var pcm = new byte[sampleCount * 2];
        for (int i = 0; i < sampleCount; i++)
        {
            short sample = (short)(Math.Sin(i * 0.25) * 1024);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), sample);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            Stereo = false,
            MixRate = sampleRate,
            LoopMode = AudioStreamWav.LoopModeEnum.Disabled,
            LoopBegin = 0,
            LoopEnd = 0,
            Data = pcm,
        };
    }
}
