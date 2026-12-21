using System;
using System.Buffers.Binary;
using System.IO;
using Pal.Core.Audio;
using Xunit;

namespace Pal.Core.UnitTests;

public class RixStreamPlayerTests
{
    [Theory]
    [InlineData(44100, 1, 13, 630, 630, 630)]
    [InlineData(22050, 1, 13, 315, 315, 315)]
    [InlineData(48000, 1, 13, 685, 685, 685)]
    [InlineData(44100, 14, 0, 630, 630, 630)]
    [InlineData(22050, 14, 0, 315, 315, 315)]
    [InlineData(48000, 14, 0, 685, 685, 685)]
    [InlineData(44100, 140, 0, 6300, 6300, 6300)]
    [InlineData(22050, 140, 0, 3150, 3150, 3150)]
    [InlineData(48000, 140, 0, 6850, 6850, 6850)]
    [InlineData(44100, 15, 14, 1260, 1890, 1260)]
    [InlineData(22050, 15, 14, 630, 945, 630)]
    [InlineData(48000, 15, 14, 1370, 2055, 1370)]
    [InlineData(44100, 1, 0, 630, 630, 0)]
    [InlineData(22050, 1, 0, 315, 315, 0)]
    [InlineData(48000, 1, 0, 685, 685, 0)]
    public void Rix_reference_updates_and_loop_carry(int rate, int first, int second, int beforeNote, int pass1, int pass2)
    {
        // 1 + 13 leaves no time for the note; 15 + 14 leaves -13 on rewind.
        ushort[] words = second == 0
            ? [(ushort)first, 0x8000]
            : [(ushort)first, 0x9000, 0xB07F, 0xC045, (ushort)second, 0x8000];
        byte[] rix = BuildSyntheticRix(false, words);
        var cold = RixSequencer.Render(rix, false, rate);
        var warm = RixSequencer.RenderTwoPassLoop(rix, rate);
        var stream = new RixStreamPlayer(rix, rate);
        Assert.Equal(pass1, cold.Samples.Length);
        Assert.Equal(pass2, warm.Samples.Length);
        Assert.Equal(pass1 / (rate / 70), cold.TotalTicksPerPass);
        Assert.Equal(pass2 / (rate / 70), warm.TotalTicksPerPass);

        short[] pcm = new short[pass1 + pass2 + 1];
        Assert.Equal(pass1, stream.RenderSamples(pcm.AsSpan(0, pass1)));
        Assert.Equal(0, stream.LoopWrapCount);
        Assert.Equal(beforeNote == pass1 ? -1 : beforeNote, Array.FindIndex(pcm, 0, pass1, s => s != 0));
        Assert.Equal(cold.Samples, pcm[..pass1]);

        // Probe the next event before disabling further wraps. A one-unit loop
        // cannot produce a frame on its second pass and must stop on its own.
        int next = stream.RenderSamples(pcm.AsSpan(pass1, 1));
        Assert.Equal(pass2 == 0 ? 0 : 1, next);
        Assert.Equal(1, stream.LoopWrapCount);
        Assert.Equal(pass2 == 0, stream.IsFinished);
        stream.Loop = false;
        Assert.Equal(pass2 - next, stream.RenderSamples(pcm.AsSpan(pass1 + next)));
        Assert.True(stream.IsFinished);
        Assert.Equal(pass1 + pass2, stream.TotalSamplesRendered);
        Assert.Equal(warm.Samples, pcm[pass1..^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Enabling_loop_at_a_buffered_one_shot_tail_continues_with_the_signed_delay_carry(bool bufferedTail)
    {
        byte[] rix = BuildSyntheticRix(false, [15, 0x9000, 0xB07F, 0xC045, 14, 0x8000]);
        var player = new RixStreamPlayer(rix, 48000, loop: !bufferedTail);
        short[] first = new short[bufferedTail ? 2056 : 2055];
        Assert.Equal(2055, player.RenderSamples(first));
        Assert.Equal(bufferedTail, player.IsFinished);
        player.Loop = true;
        short[] next = new short[1370];
        Assert.Equal(1370, player.RenderSamples(next));
        Assert.Equal(1, player.LoopWrapCount);
        Assert.Equal(3425, player.TotalSamplesRendered);
        Assert.Equal(RixSequencer.RenderTwoPassLoop(rix, 48000).Samples, next);
    }

    [Fact]
    public void Streaming_pass1_and_pass2_match_RixSequencer_sample_for_sample_across_arbitrary_chunks()
    {
        byte[] rix = BuildSyntheticRix(
            rhythmMode: false,
            patternWords:
            [
                140,    // 10 ticks initial silence
                0x9000, // Instrument 0 on ch 0
                0xB07F, // Max volume
                0xC045, // Note A4 (stays keyed on across 0x8000 loop boundary)
                140,    // 10 ticks
                0x8000  // Loop / EOF
            ]);

        RixRenderedAudio pass1Expected = RixSequencer.Render(rix, twoPassLoop: false);
        RixRenderedAudio pass2Expected = RixSequencer.RenderTwoPassLoop(rix);
        int passLength = pass1Expected.Samples.Length;
        Assert.Equal(passLength, pass2Expected.Samples.Length);

        var player = new RixStreamPlayer(rix, loop: true);
        short[] combined = new short[passLength * 2];

        // Render in odd-sized chunks to verify chunk boundary invariance.
        int offset = 0;
        int[] chunkSizes = [73, 512, 19, 1024, 315, 257];
        int step = 0;
        while (offset < combined.Length)
        {
            int size = Math.Min(chunkSizes[step++ % chunkSizes.Length], combined.Length - offset);
            int written = player.RenderSamples(combined.AsSpan(offset, size));
            Assert.Equal(size, written);
            offset += written;
        }

        Assert.Equal(pass1Expected.Samples, combined[..passLength]);
        Assert.Equal(pass2Expected.Samples, combined[passLength..]);
        Assert.True(player.LoopWrapCount >= 1);
        Assert.False(player.IsFinished);
    }

    [Fact]
    public void Non_looping_stream_finishes_cleanly_and_zero_pads_tail()
    {
        byte[] rix = BuildSyntheticRix(
            rhythmMode: false,
            patternWords:
            [
                0x9000,
                0xB07F,
                0xC03C,
                56,     // 4 * 315 = 1260 samples
                0x8000
            ]);

        var player = new RixStreamPlayer(rix, loop: false);
        short[] buffer = new short[2048];
        Array.Fill(buffer, (short)1234);

        int written = player.RenderSamples(buffer);
        Assert.Equal(4 * RixSequencer.SamplesPerTick, written);
        Assert.True(player.IsFinished);
        Assert.All(buffer[written..], s => Assert.Equal((short)0, s));
    }

    [Fact]
    public void Max_ticks_cuts_at_the_next_update_not_the_raw_delay_or_next_note()
    {
        byte[] rix = BuildSyntheticRix(false, [15, 0x9000, 0xC045, 140, 0x8000]);
        var silent = RixSequencer.Render(rix, false, 48000, maxTicksPerPass: 2);
        var audible = RixSequencer.Render(rix, false, 48000, maxTicksPerPass: 3);
        Assert.Equal(2, silent.TotalTicksPerPass);
        Assert.Equal(1370, silent.Samples.Length);
        Assert.All(silent.Samples, s => Assert.Equal((short)0, s));
        Assert.Equal(3, audible.TotalTicksPerPass);
        Assert.Equal(2055, audible.Samples.Length);
        Assert.Equal(1370, Array.FindIndex(audible.Samples, s => s != 0));
    }

    [Fact]
    public void Rate_below_one_frame_per_update_stops_without_spinning()
    {
        byte[] rix = BuildSyntheticRix(false, [140, 0x8000]);
        var player = new RixStreamPlayer(rix, 69);
        short[] buffer = [1];
        Assert.Equal(0, player.RenderSamples(buffer));
        Assert.True(player.IsFinished);
        Assert.Equal((short)0, buffer[0]);
        Assert.Empty(RixSequencer.RenderTwoPassLoop(rix, 69).Samples);
    }

    [Fact]
    public void Zero_tick_looping_pattern_terminates_instead_of_spinning_forever()
    {
        byte[] rix = BuildSyntheticRix(
            rhythmMode: false,
            patternWords: [0x9000, 0x8000]);

        var player = new RixStreamPlayer(rix, loop: true);
        short[] buffer = new short[256];
        int written = player.RenderSamples(buffer);

        Assert.Equal(0, written);
        Assert.True(player.IsFinished);
        Assert.All(buffer, s => Assert.Equal((short)0, s));
    }

    [Fact]
    public void Validate_rejects_invalid_magic_and_accepts_valid_rix()
    {
        byte[] valid = BuildSyntheticRix(rhythmMode: false, patternWords: [0x0001, 0x8000]);
        RixTrackInfo info = RixSequencer.Validate(valid);
        Assert.False(info.RhythmMode);
        Assert.Equal(1, info.InstrumentCount);
        Assert.Equal(4, info.PatternByteLength);

        byte[] invalid = [0x00, 0x00, 0x00, 0x00];
        Assert.Throws<InvalidDataException>(() => RixSequencer.Validate(invalid));
    }

    private static byte[] BuildSyntheticRix(bool rhythmMode, ushort[] patternWords)
    {
        const int insOffset = 0x10;
        const int insSize = 64;
        int patternOffset = insOffset + insSize;
        byte[] data = new byte[patternOffset + patternWords.Length * 2];

        data[0] = 0xAA;
        data[1] = 0x55;
        data[2] = rhythmMode ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x08, 2), insOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x0C, 2), (ushort)patternOffset);

        // Simple audible carrier instrument: Mult=1, Attack=15, Decay=0, Sustain=0, Release=6, TL=0, ModTL=63
        Span<byte> ins = data.AsSpan(insOffset, insSize);
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice(1 * 2, 2), 1);  // Mod Mult
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice(8 * 2, 2), 63); // Mod TL (silent mod)
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice((13 + 1) * 2, 2), 1);  // Car Mult
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice((13 + 3) * 2, 2), 15); // Car Attack
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice((13 + 7) * 2, 2), 6);  // Car Release
        BinaryPrimitives.WriteUInt16LittleEndian(ins.Slice((13 + 8) * 2, 2), 0);  // Car TL

        for (int i = 0; i < patternWords.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(patternOffset + i * 2, 2), patternWords[i]);

        return data;
    }
}
