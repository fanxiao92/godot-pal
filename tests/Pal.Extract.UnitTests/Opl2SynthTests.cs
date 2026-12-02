using Pal.Core.Audio;
using Xunit;

namespace Pal.Extract.Tests;

public class Opl2SynthTests
{
    private const int SampleRate = 22050;

    [Fact]
    public void Fresh_and_reset_synth_renders_silence()
    {
        var synth = new Opl2Synth(SampleRate);
        short[] buffer = new short[256];
        synth.RenderSamples(buffer);
        Assert.All(buffer, sample => Assert.Equal((short)0, sample));

        ConfigureSimpleTone(synth, channel: 0, fNum: 577, block: 4, carrierTl: 0, waveform: 0, enableWaveformSelect: false);
        synth.RenderSamples(buffer);
        Assert.Contains(buffer, sample => sample != 0);

        synth.Reset();
        synth.RenderSamples(buffer);
        Assert.All(buffer, sample => Assert.Equal((short)0, sample));
    }

    [Fact]
    public void Channel_tone_matches_ym3812_frequency_formula_and_is_deterministic()
    {
        // YM3812: f = Fnum * (3579545 / 72) / 2^(20 - Block).
        // For Block = 4, Fnum = 577 => f ≈ 577 * 49715.9028 / 65536 ≈ 437.7 Hz.
        var synthA = new Opl2Synth(SampleRate);
        var synthB = new Opl2Synth(SampleRate);
        ConfigureSimpleTone(synthA, channel: 0, fNum: 577, block: 4, carrierTl: 0, waveform: 0, enableWaveformSelect: false);
        ConfigureSimpleTone(synthB, channel: 0, fNum: 577, block: 4, carrierTl: 0, waveform: 0, enableWaveformSelect: false);

        short[] bufferA = new short[SampleRate / 2]; // 0.5 seconds
        short[] bufferB = new short[SampleRate / 2];
        synthA.RenderSamples(bufferA);
        synthB.RenderSamples(bufferB);

        Assert.Equal(bufferA, bufferB);

        // Count positive-going zero crossings in the steady-state second half of the buffer.
        int start = bufferA.Length / 4;
        int crossings = 0;
        for (int i = start + 1; i < bufferA.Length; i++)
        {
            if (bufferA[i - 1] <= 0 && bufferA[i] > 0)
                crossings++;
        }

        double durationSeconds = (bufferA.Length - start) / (double)SampleRate;
        double measuredHz = crossings / durationSeconds;
        Assert.InRange(measuredHz, 430.0, 446.0);
    }

    [Fact]
    public void Envelope_decays_after_key_off_to_silence()
    {
        var synth = new Opl2Synth(SampleRate);
        ConfigureSimpleTone(synth, channel: 0, fNum: 577, block: 4, carrierTl: 0, waveform: 0, enableWaveformSelect: false, releaseRate: 10);

        short[] attackAndSustain = new short[512];
        synth.RenderSamples(attackAndSustain);
        int sustainPeak = PeakAbs(attackAndSustain);
        Assert.True(sustainPeak > 500, $"Expected audible sustain peak, got {sustainPeak}.");

        // Key-off channel 0 (bit 5 = 0).
        synth.WriteRegister(0xB0, (byte)((4 << 2) | (577 >> 8)));

        short[] releaseEarly = new short[2048];
        short[] releaseLate = new short[8192];
        synth.RenderSamples(releaseEarly);
        synth.RenderSamples(releaseLate);

        int tailPeak = PeakAbs(releaseLate.AsSpan(releaseLate.Length - 256));
        Assert.True(tailPeak < sustainPeak / 4, $"Expected release tail ({tailPeak}) to decay well below sustain ({sustainPeak}).");
    }

    [Fact]
    public void Waveform_select_is_gated_by_register_0x01_bit_5()
    {
        // Waveform 1 = half-sine (zero on negative half-cycle).
        var gatedOff = new Opl2Synth(SampleRate);
        ConfigureSimpleTone(gatedOff, channel: 0, fNum: 577, block: 4, carrierTl: 0, waveform: 1, enableWaveformSelect: false);
        short[] fullSineBuffer = new short[512];
        gatedOff.RenderSamples(fullSineBuffer);
        Assert.Contains(fullSineBuffer, s => s < -100);

        var gatedOn = new Opl2Synth(SampleRate);
        ConfigureSimpleTone(gatedOn, channel: 0, fNum: 577, block: 4, carrierTl: 0, waveform: 1, enableWaveformSelect: true);
        short[] halfSineBuffer = new short[512];
        gatedOn.RenderSamples(halfSineBuffer);
        Assert.Contains(halfSineBuffer, s => s > 100);
        Assert.All(halfSineBuffer, s => Assert.True(s >= 0, $"Half-sine waveform should be non-negative, got {s}."));
    }

    [Fact]
    public void Carrier_total_level_attenuates_output_and_fm_modulator_shapes_waveform()
    {
        var loud = new Opl2Synth(SampleRate);
        ConfigureSimpleTone(loud, channel: 0, fNum: 577, block: 4, carrierTl: 0, waveform: 0, enableWaveformSelect: false);
        short[] loudBuf = new short[512];
        loud.RenderSamples(loudBuf);

        var quiet = new Opl2Synth(SampleRate);
        ConfigureSimpleTone(quiet, channel: 0, fNum: 577, block: 4, carrierTl: 16, waveform: 0, enableWaveformSelect: false);
        short[] quietBuf = new short[512];
        quiet.RenderSamples(quietBuf);

        Assert.True(PeakAbs(quietBuf) > 0);
        Assert.True(PeakAbs(quietBuf) < PeakAbs(loudBuf) / 2);

        // Now test FM modulation (con = 0, modulator TL = 0, MULT = 2).
        var fm = new Opl2Synth(SampleRate);
        fm.WriteRegister(0x20, 0x22); // Modulator: EGT=1, MULT=2
        fm.WriteRegister(0x40, 0x00); // Modulator: TL=0 (strong modulation)
        fm.WriteRegister(0x60, 0xF0); // Modulator: AR=15, DR=0
        fm.WriteRegister(0x80, 0x0F); // Modulator: SL=0, RR=15
        fm.WriteRegister(0x23, 0x21); // Carrier: EGT=1, MULT=1
        fm.WriteRegister(0x43, 0x00); // Carrier: TL=0
        fm.WriteRegister(0x63, 0xF0); // Carrier: AR=15, DR=0
        fm.WriteRegister(0x83, 0x0F); // Carrier: SL=0, RR=15
        fm.WriteRegister(0xC0, 0x00); // FM connection (bit 0 = 0)
        fm.WriteRegister(0xA0, (byte)(577 & 0xFF));
        fm.WriteRegister(0xB0, (byte)(0x20 | (4 << 2) | (577 >> 8)));

        short[] fmBuf = new short[512];
        fm.RenderSamples(fmBuf);
        Assert.NotEqual(loudBuf, fmBuf);
        Assert.True(PeakAbs(fmBuf) > 500);
    }

    [Fact]
    public void Rhythm_mode_triggers_percussion_channels_on_0xBD_write()
    {
        var synth = new Opl2Synth(SampleRate);
        // Set up Bass Drum (ch 6: slots 0x10 mod, 0x13 car) and Snare (ch 7: slot 0x14 car).
        synth.WriteRegister(0x30, 0x01); // ch6 mod MULT=1
        synth.WriteRegister(0x50, 0x10); // ch6 mod TL=16
        synth.WriteRegister(0x70, 0xF8); // ch6 mod AR=15, DR=8
        synth.WriteRegister(0x90, 0x48); // ch6 mod SL=4, RR=8
        synth.WriteRegister(0x33, 0x01); // ch6 car MULT=1
        synth.WriteRegister(0x53, 0x00); // ch6 car TL=0
        synth.WriteRegister(0x73, 0xF6); // ch6 car AR=15, DR=6
        synth.WriteRegister(0x93, 0x48); // ch6 car SL=4, RR=8
        synth.WriteRegister(0xA6, 0x50);
        synth.WriteRegister(0xB6, 0x04); // block 1, no melodic key-on

        synth.WriteRegister(0x34, 0x01); // ch7 car (Snare) MULT=1
        synth.WriteRegister(0x54, 0x00); // ch7 car TL=0
        synth.WriteRegister(0x74, 0xFA); // ch7 car AR=15, DR=10
        synth.WriteRegister(0x94, 0x4A); // ch7 car SL=4, RR=10
        synth.WriteRegister(0xA7, 0x80);
        synth.WriteRegister(0xB7, 0x0C);

        // Enable rhythm mode (bit 5 = 0x20) + Bass Drum (0x10) + Snare Drum (0x08).
        synth.WriteRegister(0xBD, 0x38);

        short[] buffer = new short[1024];
        synth.RenderSamples(buffer);
        Assert.True(PeakAbs(buffer) > 500, "Expected audible percussion output in rhythm mode.");
    }

    private static void ConfigureSimpleTone(
        Opl2Synth synth,
        int channel,
        int fNum,
        int block,
        byte carrierTl,
        byte waveform,
        bool enableWaveformSelect,
        byte releaseRate = 15)
    {
        synth.WriteRegister(0x01, enableWaveformSelect ? (byte)0x20 : (byte)0x00);

        byte modOffset = ModSlotOffset(channel);
        byte carOffset = CarSlotOffset(channel);

        // Keep modulator off (AR=0) in additive mode so carrier outputs a pure waveform.
        synth.WriteRegister((byte)(0x20 + modOffset), 0x21);
        synth.WriteRegister((byte)(0x40 + modOffset), 0x3F);
        synth.WriteRegister((byte)(0x60 + modOffset), 0x00);
        synth.WriteRegister((byte)(0x80 + modOffset), 0xFF);

        synth.WriteRegister((byte)(0x20 + carOffset), 0x21); // EGT=1, MULT=1
        synth.WriteRegister((byte)(0x40 + carOffset), (byte)(carrierTl & 0x3F));
        synth.WriteRegister((byte)(0x60 + carOffset), 0xF0); // AR=15, DR=0
        synth.WriteRegister((byte)(0x80 + carOffset), (byte)(releaseRate & 0x0F)); // SL=0, RR
        synth.WriteRegister((byte)(0xE0 + carOffset), (byte)(waveform & 0x03));

        synth.WriteRegister((byte)(0xC0 + channel), 0x01); // Additive (con=1), feedback=0
        synth.WriteRegister((byte)(0xA0 + channel), (byte)(fNum & 0xFF));
        synth.WriteRegister((byte)(0xB0 + channel), (byte)(0x20 | ((block & 0x07) << 2) | ((fNum >> 8) & 0x03)));
    }

    private static byte ModSlotOffset(int ch) => (byte)(ch is < 3 ? ch : ch < 6 ? ch + 5 : ch + 10);
    private static byte CarSlotOffset(int ch) => (byte)(ModSlotOffset(ch) + 3);

    private static int PeakAbs(ReadOnlySpan<short> samples)
    {
        int peak = 0;
        foreach (short s in samples)
        {
            int abs = s == short.MinValue ? 32768 : Math.Abs(s);
            if (abs > peak) peak = abs;
        }
        return peak;
    }
}
