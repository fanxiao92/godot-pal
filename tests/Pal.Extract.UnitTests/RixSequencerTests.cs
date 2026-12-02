using System.Buffers.Binary;
using Pal.Core.Audio;
using Xunit;

namespace Pal.Extract.Tests;

public class RixSequencerTests
{
    [Fact]
    public void RenderTwoPassLoop_renders_22050hz_mono_16bit_pcm_for_synthetic_melodic_rix()
    {
        byte[] rix = BuildSyntheticRix(
            rhythmMode: false,
            instruments: [BuildSineInstrument(carrierTl: 0, releaseRate: 8)],
            patternWords:
            [
                0x9000, // Select instrument 0 on channel 0
                0xB07F, // Max volume on channel 0
                0xC03C, // Note C4 on channel 0
                0x0010, // Wait 16 ticks (16 * 315 = 5040 samples)
                0xC000, // Key-off channel 0
                0x0008, // Wait 8 ticks (8 * 315 = 2520 samples)
                0x8000  // Loop / EOF
            ]);

        RixRenderedAudio rendered = RixSequencer.RenderTwoPassLoop(rix);

        Assert.Equal(22050, rendered.SampleRate);
        Assert.Equal(1, rendered.Channels);
        Assert.Equal(16, rendered.BitsPerSample);
        Assert.False(rendered.RhythmMode);
        Assert.Equal(1, rendered.InstrumentCount);
        Assert.Equal(2, rendered.PassCount);
        Assert.Equal(24, rendered.TotalTicksPerPass);
        Assert.Equal(24 * RixSequencer.SamplesPerTick, rendered.Samples.Length);
        Assert.Equal(0, rendered.LoopBeginSample);
        Assert.Equal(rendered.Samples.Length, rendered.LoopEndSample);
        Assert.Contains(rendered.Samples, s => Math.Abs((int)s) > 500);
    }

    [Fact]
    public void Two_pass_loop_carries_ringing_envelope_tail_across_loop_boundary_into_pass_2()
    {
        // Pattern starts with 10 ticks of silence BEFORE the note is triggered, then plays a note
        // that is still sustaining/ringing at the 0x8000 loop point!
        // In Pass 1 (cold start), the first 10 ticks are 100% silent.
        // In Pass 2 (warm start after 0x8000 wrap), the ringing note from Pass 1 carries over into the first 10 ticks!
        byte[] rix = BuildSyntheticRix(
            rhythmMode: false,
            instruments: [BuildSineInstrument(carrierTl: 0, releaseRate: 4)],
            patternWords:
            [
                0x000A, // Wait 10 ticks before any note on channel 0
                0x9000, // Select instrument 0 on channel 0
                0xB07F, // Max volume
                0xC045, // Note A4 on channel 0 (stays keyed on across 0x8000!)
                0x000A, // Wait 10 ticks
                0x8000  // Loop / EOF
            ]);

        RixRenderedAudio pass1 = RixSequencer.Render(rix, twoPassLoop: false);
        RixRenderedAudio pass2 = RixSequencer.RenderTwoPassLoop(rix);

        Assert.Equal(pass1.Samples.Length, pass2.Samples.Length);

        int leadSamples = 10 * RixSequencer.SamplesPerTick;
        // Pass 1 lead-in must be completely silent.
        Assert.All(pass1.Samples[..leadSamples], s => Assert.Equal((short)0, s));
        // Pass 2 lead-in must contain the carried-over ringing tail from Pass 1!
        Assert.Contains(pass2.Samples[..leadSamples], s => Math.Abs((int)s) > 500);
    }

    [Fact]
    public void RenderTwoPassLoop_supports_rhythm_mode_percussion_and_pitch_bend_and_volume()
    {
        byte[] rix = BuildSyntheticRix(
            rhythmMode: true,
            instruments: [BuildSineInstrument(carrierTl: 0, releaseRate: 10)],
            patternWords:
            [
                0x9600, // Select instrument 0 on Bass Drum (channel 6)
                0xB67F, // Max volume on BD
                0xC624, // Trigger BD
                0x9000, // Melodic ch 0
                0xB040, // Half volume
                0xC03C, // C4
                0xA0FF, // Pitch bend +1 semitone
                0x0008, // Wait 8 ticks
                0xC600, // Release BD
                0x0004, // Wait 4 ticks
                0x8000  // Loop / EOF
            ]);

        RixRenderedAudio rendered = RixSequencer.RenderTwoPassLoop(rix);

        Assert.True(rendered.RhythmMode);
        Assert.Equal(12, rendered.TotalTicksPerPass);
        Assert.Equal(12 * RixSequencer.SamplesPerTick, rendered.Samples.Length);
        Assert.Contains(rendered.Samples, s => Math.Abs((int)s) > 200);
    }

    [Fact]
    public void RenderTwoPassLoop_rejects_malformed_headers_and_bad_offsets()
    {
        Assert.Throws<InvalidDataException>(() => RixSequencer.RenderTwoPassLoop([]));
        Assert.Throws<InvalidDataException>(() => RixSequencer.RenderTwoPassLoop(new byte[10]));

        // Wrong magic bytes.
        byte[] badMagic = new byte[32];
        badMagic[0] = 0x12;
        badMagic[1] = 0x34;
        Assert.Throws<InvalidDataException>(() => RixSequencer.RenderTwoPassLoop(badMagic));

        // Pattern offset out of bounds.
        byte[] badOffset = new byte[32];
        badOffset[0] = 0xAA;
        badOffset[1] = 0x55;
        BinaryPrimitives.WriteUInt16LittleEndian(badOffset.AsSpan(0x08, 2), 0x0014);
        BinaryPrimitives.WriteUInt16LittleEndian(badOffset.AsSpan(0x0C, 2), 0x0100);
        Assert.Throws<InvalidDataException>(() => RixSequencer.RenderTwoPassLoop(badOffset));
    }

    private static byte[] BuildSineInstrument(byte carrierTl, byte releaseRate)
    {
        // 64-byte RIX instrument chunk (AdLib .INS bytes $02..$41):
        // 13 UINT16LE words modulator + 13 UINT16LE words carrier + 2 UINT16LE waveforms + 4 UINT16LE padding.
        byte[] ins = new byte[64];
        // Modulator: AR=0 (off), TL=63, CON=1 (additive)
        WriteWord(ins, 0, 0);  // KSL
        WriteWord(ins, 1, 1);  // MULT
        WriteWord(ins, 2, 0);  // Feedback
        WriteWord(ins, 3, 0);  // AR = 0 (off)
        WriteWord(ins, 4, 15); // SL
        WriteWord(ins, 5, 1);  // EG
        WriteWord(ins, 6, 0);  // DR
        WriteWord(ins, 7, 15); // RR
        WriteWord(ins, 8, 63); // TL
        WriteWord(ins, 12, 1); // CON = 1 (additive)

        // Carrier (words 13..25)
        WriteWord(ins, 13 + 0, 0);           // KSL
        WriteWord(ins, 13 + 1, 1);           // MULT = 1
        WriteWord(ins, 13 + 3, 15);          // AR = 15 (instant)
        WriteWord(ins, 13 + 4, 0);           // SL = 0 (full sustain)
        WriteWord(ins, 13 + 5, 1);           // EG = 1 (sustain)
        WriteWord(ins, 13 + 6, 0);           // DR = 0
        WriteWord(ins, 13 + 7, releaseRate); // RR
        WriteWord(ins, 13 + 8, carrierTl);   // TL

        // Waveforms (words 26..27) = 0 (sine)
        WriteWord(ins, 26, 0);
        WriteWord(ins, 27, 0);
        return ins;
    }

    private static byte[] BuildSyntheticRix(bool rhythmMode, byte[][] instruments, ushort[] patternWords)
    {
        const ushort insOffset = 0x0014;
        int insBytes = instruments.Length * 64;
        ushort patternOffset = (ushort)(insOffset + insBytes);
        byte[] data = new byte[patternOffset + patternWords.Length * 2];

        data[0] = 0xAA;
        data[1] = 0x55;
        data[2] = rhythmMode ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x08, 2), insOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x0C, 2), patternOffset);

        for (int i = 0; i < instruments.Length; i++)
            instruments[i].CopyTo(data.AsSpan(insOffset + i * 64, 64));

        for (int i = 0; i < patternWords.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(patternOffset + i * 2, 2), patternWords[i]);

        return data;
    }

    private static void WriteWord(byte[] buffer, int wordIndex, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(wordIndex * 2, 2), value);
}
