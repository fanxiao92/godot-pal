using System.Buffers.Binary;

namespace Pal.Core.Audio;

public sealed record RixTrackInfo(
    bool RhythmMode,
    int InstrumentCount,
    int PatternByteLength);

/// <summary>TotalTicksPerPass counts actual 70 Hz updates in the returned pass, not raw RIX delay units.</summary>
public sealed record RixRenderedAudio(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    short[] Samples,
    int LoopBeginSample,
    int LoopEndSample,
    int TotalTicksPerPass,
    bool RhythmMode,
    int InstrumentCount,
    int PassCount);

/// <summary>
/// Cleanroom Softstar RIX OPL2 music sequencer with 2-pass seamless loop rendering.
/// Implemented strictly from public RIX binary format documentation and Yamaha YM3812 specs.
/// </summary>
public static class RixSequencer
{
    public const int OutputSampleRate = Opl2Synth.DefaultSampleRate; // 22050 Hz
    public const int TickRateHz = 70;
    private const int DelayUnitsPerTick = 14;
    public const int SamplesPerTick = OutputSampleRate / TickRateHz; // 315 samples/tick exact
    private const int MinimumHeaderBytes = 14;
    private const int InstrumentByteLength = 64;
    private const double NativeOplClockHz = 3_579_545.0 / 72.0;

    // YM3812 operator slot register offsets per melodic channel 0..8.
    private static readonly byte[] ModSlotOffset = [0x00, 0x01, 0x02, 0x08, 0x09, 0x0A, 0x10, 0x11, 0x12];
    private static readonly byte[] CarSlotOffset = [0x03, 0x04, 0x05, 0x0B, 0x0C, 0x0D, 0x13, 0x14, 0x15];

    public static RixTrackInfo Validate(ReadOnlySpan<byte> rixBytes)
    {
        RixHeader header = ParseHeader(rixBytes);
        int instrumentCount = (header.PatternOffset - header.InstrumentOffset) / InstrumentByteLength;
        return new RixTrackInfo(header.RhythmMode, instrumentCount, rixBytes.Length - header.PatternOffset);
    }

    /// <summary>Returns the warm pass. The cap counts 70 Hz updates per pass; signed delay carry can change the second pass length.</summary>
    public static RixRenderedAudio RenderTwoPassLoop(
        ReadOnlySpan<byte> rixBytes,
        int sampleRate = OutputSampleRate,
        int maxTicksPerPass = TickRateHz * 600) =>
        Render(rixBytes, twoPassLoop: true, sampleRate: sampleRate, maxTicksPerPass: maxTicksPerPass);

    /// <summary>Each of at most maxTicksPerPass updates produces sampleRate / 70 whole frames, with no fractional frame carry.</summary>
    public static RixRenderedAudio Render(
        ReadOnlySpan<byte> rixBytes,
        bool twoPassLoop = true,
        int sampleRate = OutputSampleRate,
        int maxTicksPerPass = TickRateHz * 600)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
        if (maxTicksPerPass <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxTicksPerPass), maxTicksPerPass, "Max ticks must be positive.");

        RixHeader header = ParseHeader(rixBytes);
        RixInstrument[] instruments = ParseInstruments(rixBytes, header.InstrumentOffset, header.PatternOffset);
        ReadOnlySpan<byte> patternBytes = rixBytes[header.PatternOffset..];

        var synth = new Opl2Synth(sampleRate);
        synth.WriteRegister(0x01, 0x20); // Enable YM3812 waveform select
        synth.WriteRegister(0x08, 0x00);
        byte rhythmReg = header.RhythmMode ? (byte)0x20 : (byte)0x00;
        synth.WriteRegister(0xBD, rhythmReg);

        var channelStates = new ChannelSeqState[16];
        for (int i = 0; i < channelStates.Length; i++)
            channelStates[i] = new ChannelSeqState();

        int delayRemainder = 0;
        // Pass 1: warm-up (or final output when twoPassLoop == false).
        (short[] pass1Samples, int pass1Ticks) = RunPass(
            patternBytes,
            instruments,
            header.RhythmMode,
            synth,
            channelStates,
            ref rhythmReg,
            ref delayRemainder,
            sampleRate,
            maxTicksPerPass,
            captureSamples: !twoPassLoop);

        if (!twoPassLoop)
        {
            return new RixRenderedAudio(
                SampleRate: sampleRate,
                Channels: 1,
                BitsPerSample: 16,
                Samples: pass1Samples,
                LoopBeginSample: 0,
                LoopEndSample: pass1Samples.Length,
                TotalTicksPerPass: pass1Ticks,
                RhythmMode: header.RhythmMode,
                InstrumentCount: instruments.Length,
                PassCount: 1);
        }

        // Pass 2: seamlessly continues from Pass 1's synth & envelope state across the 0x8000 loop boundary.
        (short[] pass2Samples, int pass2Ticks) = RunPass(
            patternBytes,
            instruments,
            header.RhythmMode,
            synth,
            channelStates,
            ref rhythmReg,
            ref delayRemainder,
            sampleRate,
            maxTicksPerPass,
            captureSamples: true);

        return new RixRenderedAudio(
            SampleRate: sampleRate,
            Channels: 1,
            BitsPerSample: 16,
            Samples: pass2Samples,
            LoopBeginSample: 0,
            LoopEndSample: pass2Samples.Length,
            TotalTicksPerPass: pass2Ticks,
            RhythmMode: header.RhythmMode,
            InstrumentCount: instruments.Length,
            PassCount: 2);
    }

    internal static RixHeader ParseHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < MinimumHeaderBytes)
            throw new InvalidDataException($"RIX header is truncated (requires at least {MinimumHeaderBytes} bytes, got {data.Length}).");

        if (data[0] != 0xAA || data[1] != 0x55)
            throw new InvalidDataException($"Invalid RIX magic signature: 0x{data[0]:X2} 0x{data[1]:X2} (expected 0xAA 0x55).");

        byte mode = data[2];
        if (mode is not (0 or 1))
            throw new InvalidDataException($"Unsupported RIX sound mode {mode} (expected 0 = melodic or 1 = rhythm).");

        ushort insOffset = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0x08, 2));
        ushort patternOffset = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0x0C, 2));

        if (insOffset < MinimumHeaderBytes || insOffset > data.Length)
            throw new InvalidDataException($"RIX instrument offset 0x{insOffset:X4} is out of bounds for {data.Length}-byte payload.");
        if (patternOffset < insOffset || patternOffset >= data.Length)
            throw new InvalidDataException($"RIX pattern offset 0x{patternOffset:X4} is out of bounds for {data.Length}-byte payload.");

        return new RixHeader(mode == 1, insOffset, patternOffset);
    }

    internal static RixInstrument[] ParseInstruments(ReadOnlySpan<byte> data, int insOffset, int patternOffset)
    {
        int availableBytes = patternOffset - insOffset;
        int count = availableBytes / InstrumentByteLength;
        var instruments = new RixInstrument[count];

        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> slice = data.Slice(insOffset + i * InstrumentByteLength, InstrumentByteLength);
            var mod = ParseOperator(slice, 0);
            var car = ParseOperator(slice, 13);
            byte modWave = (byte)(BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(26 * 2, 2)) & 0x03);
            byte carWave = (byte)(BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(27 * 2, 2)) & 0x03);
            instruments[i] = new RixInstrument(mod, car, modWave, carWave);
        }

        return instruments;
    }

    private static RixOperatorParams ParseOperator(ReadOnlySpan<byte> slice, int wordBase)
    {
        return new RixOperatorParams(
            Ksl: (byte)(ReadWord(slice, wordBase, 0) & 0x03),
            Mult: (byte)(ReadWord(slice, wordBase, 1) & 0x0F),
            Feedback: (byte)(ReadWord(slice, wordBase, 2) & 0x07),
            Attack: (byte)(ReadWord(slice, wordBase, 3) & 0x0F),
            Sustain: (byte)(ReadWord(slice, wordBase, 4) & 0x0F),
            Egt: (ReadWord(slice, wordBase, 5) & 0x01) != 0,
            Decay: (byte)(ReadWord(slice, wordBase, 6) & 0x0F),
            Release: (byte)(ReadWord(slice, wordBase, 7) & 0x0F),
            TotalLevel: (byte)(ReadWord(slice, wordBase, 8) & 0x3F),
            Am: (ReadWord(slice, wordBase, 9) & 0x01) != 0,
            Vib: (ReadWord(slice, wordBase, 10) & 0x01) != 0,
            Ksr: (ReadWord(slice, wordBase, 11) & 0x01) != 0,
            Additive: (ReadWord(slice, wordBase, 12) & 0x01) != 0);
    }

    private static ushort ReadWord(ReadOnlySpan<byte> slice, int wordBase, int index) =>
        BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice((wordBase + index) * 2, 2));

    // int_08h_entry consumes 14 units per successful update. A nonpositive balance
    // advances directly to the next event, including after a seamless rewind.
    internal static int ConsumeDelay(int delay, ref int remainder)
    {
        remainder += delay;
        if (remainder <= 0)
            return 0;

        int ticks = (remainder + DelayUnitsPerTick - 1) / DelayUnitsPerTick;
        remainder -= ticks * DelayUnitsPerTick;
        return ticks;
    }

    private static (short[] Samples, int TotalTicks) RunPass(
        ReadOnlySpan<byte> patternBytes,
        RixInstrument[] instruments,
        bool rhythmMode,
        Opl2Synth synth,
        ChannelSeqState[] channels,
        ref byte rhythmReg,
        ref int delayRemainder,
        int sampleRate,
        int maxTicksPerPass,
        bool captureSamples)
    {
        var output = captureSamples ? new List<short>(16384) : null;
        int samplesPerTick = sampleRate / TickRateHz;
        int totalTicks = 0;

        int pos = 0;
        while (pos + 2 <= patternBytes.Length)
        {
            byte param = patternBytes[pos];
            byte command = patternBytes[pos + 1];
            pos += 2;

            if (command < 0x80)
            {
                int ticks = ConsumeDelay(param | (command << 8), ref delayRemainder);
                int remaining = maxTicksPerPass - totalTicks;
                if (ticks > remaining)
                {
                    // A forced cut discards the unplayed delay, not a natural loop boundary.
                    ticks = remaining;
                    delayRemainder = 0;
                }
                totalTicks += ticks;
                RenderChunk(synth, checked(ticks * samplesPerTick), output);
                if (totalTicks >= maxTicksPerPass)
                    break;
                continue;
            }

            int opcode = command & 0xF0;
            int ch = command & 0x0F;

            if (opcode == 0x80)
            {
                // 0x8000 (or 0x8x): End of track / loop boundary.
                break;
            }

            switch (opcode)
            {
                case 0x90: // Instrument select
                    channels[ch].InstrumentIndex = param;
                    if (param < instruments.Length)
                        ApplyInstrument(synth, ch, rhythmMode, instruments[param], channels[ch]);
                    break;

                case 0xA0: // Pitch bend (0x00 = -1 semitone, 0x80 = 0, 0xFF = +1 semitone)
                    channels[ch].PitchBend = param;
                    if (channels[ch].ActiveNote > 0)
                        UpdateChannelFrequency(synth, ch, rhythmMode, channels[ch], keyOn: true);
                    break;

                case 0xB0: // Volume (0x00..0x7F)
                    channels[ch].Volume = Math.Min(param, (byte)0x7F);
                    if (channels[ch].InstrumentIndex >= 0 && channels[ch].InstrumentIndex < instruments.Length)
                        ApplyVolume(synth, ch, rhythmMode, instruments[channels[ch].InstrumentIndex], channels[ch].Volume);
                    break;

                case 0xC0: // Note on / off
                    HandleNoteEvent(synth, ch, rhythmMode, param, channels[ch], ref rhythmReg);
                    break;
            }
        }

        return (output is null ? [] : output.ToArray(), totalTicks);
    }

    private static void RenderChunk(Opl2Synth synth, int sampleCount, List<short>? output)
    {
        if (sampleCount <= 0)
            return;

        if (output is null)
        {
            Span<short> scratch = stackalloc short[512];
            int remaining = sampleCount;
            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, scratch.Length);
                synth.RenderSamples(scratch[..chunk]);
                remaining -= chunk;
            }
            return;
        }

        int oldCount = output.Count;
        short[] chunkBuf = new short[sampleCount];
        synth.RenderSamples(chunkBuf);
        output.EnsureCapacity(oldCount + sampleCount);
        output.AddRange(chunkBuf);
    }

    internal static void ApplyInstrument(
        Opl2Synth synth,
        int ch,
        bool rhythmMode,
        RixInstrument ins,
        ChannelSeqState state)
    {
        if (!rhythmMode)
        {
            if (ch >= 9) return;
            WriteMelodicInstrument(synth, ch, ins, state.Volume);
            return;
        }

        if (ch < 6)
        {
            WriteMelodicInstrument(synth, ch, ins, state.Volume);
            return;
        }

        // Rhythm mode percussion slots: 6=BD (ch6 mod+car), 7=SD (ch7 car), 8=TOM (ch8 mod), 9=TC (ch8 car), 10=HH (ch7 mod).
        switch (ch)
        {
            case 6:
                WriteMelodicInstrument(synth, 6, ins, state.Volume);
                break;
            case 7:
                WriteOperator(synth, CarSlotOffset[7], ins.Modulator, ins.ModWave, ScaleTotalLevel(ins.Modulator.TotalLevel, state.Volume));
                break;
            case 8:
                WriteOperator(synth, ModSlotOffset[8], ins.Modulator, ins.ModWave, ScaleTotalLevel(ins.Modulator.TotalLevel, state.Volume));
                break;
            case 9:
                WriteOperator(synth, CarSlotOffset[8], ins.Modulator, ins.ModWave, ScaleTotalLevel(ins.Modulator.TotalLevel, state.Volume));
                break;
            case 10:
                WriteOperator(synth, ModSlotOffset[7], ins.Modulator, ins.ModWave, ScaleTotalLevel(ins.Modulator.TotalLevel, state.Volume));
                break;
        }
    }

    private static void WriteMelodicInstrument(Opl2Synth synth, int ch, RixInstrument ins, byte volume)
    {
        byte modTl = ins.Modulator.Additive ? ScaleTotalLevel(ins.Modulator.TotalLevel, volume) : ins.Modulator.TotalLevel;
        byte carTl = ScaleTotalLevel(ins.Carrier.TotalLevel, volume);

        WriteOperator(synth, ModSlotOffset[ch], ins.Modulator, ins.ModWave, modTl);
        WriteOperator(synth, CarSlotOffset[ch], ins.Carrier, ins.CarWave, carTl);

        byte c0 = (byte)(((ins.Modulator.Feedback & 0x07) << 1) | (ins.Modulator.Additive ? 0x01 : 0x00));
        synth.WriteRegister((byte)(0xC0 + ch), c0);
    }

    private static void WriteOperator(Opl2Synth synth, byte slotOffset, RixOperatorParams op, byte waveform, byte effectiveTl)
    {
        byte r20 = (byte)(
            (op.Am ? 0x80 : 0) |
            (op.Vib ? 0x40 : 0) |
            (op.Egt ? 0x20 : 0) |
            (op.Ksr ? 0x10 : 0) |
            (op.Mult & 0x0F));
        byte r40 = (byte)(((op.Ksl & 0x03) << 6) | (effectiveTl & 0x3F));
        byte r60 = (byte)(((op.Attack & 0x0F) << 4) | (op.Decay & 0x0F));
        byte r80 = (byte)(((op.Sustain & 0x0F) << 4) | (op.Release & 0x0F));

        synth.WriteRegister((byte)(0x20 + slotOffset), r20);
        synth.WriteRegister((byte)(0x40 + slotOffset), r40);
        synth.WriteRegister((byte)(0x60 + slotOffset), r60);
        synth.WriteRegister((byte)(0x80 + slotOffset), r80);
        synth.WriteRegister((byte)(0xE0 + slotOffset), (byte)(waveform & 0x03));
    }

    internal static void ApplyVolume(Opl2Synth synth, int ch, bool rhythmMode, RixInstrument ins, byte volume)
    {
        if (!rhythmMode || ch < 6)
        {
            if (ch >= 9) return;
            if (ins.Modulator.Additive)
            {
                byte modTl = ScaleTotalLevel(ins.Modulator.TotalLevel, volume);
                synth.WriteRegister((byte)(0x40 + ModSlotOffset[ch]), (byte)(((ins.Modulator.Ksl & 0x03) << 6) | modTl));
            }
            byte carTl = ScaleTotalLevel(ins.Carrier.TotalLevel, volume);
            synth.WriteRegister((byte)(0x40 + CarSlotOffset[ch]), (byte)(((ins.Carrier.Ksl & 0x03) << 6) | carTl));
            return;
        }

        switch (ch)
        {
            case 6:
                byte bdTl = ScaleTotalLevel(ins.Carrier.TotalLevel, volume);
                synth.WriteRegister((byte)(0x40 + CarSlotOffset[6]), (byte)(((ins.Carrier.Ksl & 0x03) << 6) | bdTl));
                break;
            case 7:
                synth.WriteRegister((byte)(0x40 + CarSlotOffset[7]), (byte)(((ins.Modulator.Ksl & 0x03) << 6) | ScaleTotalLevel(ins.Modulator.TotalLevel, volume)));
                break;
            case 8:
                synth.WriteRegister((byte)(0x40 + ModSlotOffset[8]), (byte)(((ins.Modulator.Ksl & 0x03) << 6) | ScaleTotalLevel(ins.Modulator.TotalLevel, volume)));
                break;
            case 9:
                synth.WriteRegister((byte)(0x40 + CarSlotOffset[8]), (byte)(((ins.Modulator.Ksl & 0x03) << 6) | ScaleTotalLevel(ins.Modulator.TotalLevel, volume)));
                break;
            case 10:
                synth.WriteRegister((byte)(0x40 + ModSlotOffset[7]), (byte)(((ins.Modulator.Ksl & 0x03) << 6) | ScaleTotalLevel(ins.Modulator.TotalLevel, volume)));
                break;
        }
    }

    internal static void HandleNoteEvent(
        Opl2Synth synth,
        int ch,
        bool rhythmMode,
        byte note,
        ChannelSeqState state,
        ref byte rhythmReg)
    {
        if (!rhythmMode || ch < 6)
        {
            if (ch >= 9) return;
            if (note == 0)
            {
                state.ActiveNote = 0;
                synth.WriteRegister((byte)(0xB0 + ch), (byte)(state.LastB0 & ~0x20));
                state.LastB0 = (byte)(state.LastB0 & ~0x20);
                return;
            }

            // Key-off first so repeated notes retrigger attack cleanly.
            synth.WriteRegister((byte)(0xB0 + ch), (byte)(state.LastB0 & ~0x20));
            state.ActiveNote = note;
            UpdateChannelFrequency(synth, ch, rhythmMode, state, keyOn: true);
            return;
        }

        // Rhythm channels 6..10 map to 0xBD bits 4..0.
        byte mask = ch switch
        {
            6 => 0x10, // BD
            7 => 0x08, // SD
            8 => 0x04, // TOM
            9 => 0x02, // TC
            10 => 0x01, // HH
            _ => 0x00
        };
        if (mask == 0) return;

        if (note == 0)
        {
            state.ActiveNote = 0;
            rhythmReg = (byte)(rhythmReg & ~mask);
            synth.WriteRegister(0xBD, rhythmReg);
            return;
        }

        state.ActiveNote = note;
        int targetOplCh = ch switch
        {
            6 => 6,
            7 or 10 => 7,
            _ => 8
        };
        (int fNum, int block) = NoteToOplFrequency(note, state.PitchBend);
        synth.WriteRegister((byte)(0xA0 + targetOplCh), (byte)(fNum & 0xFF));
        synth.WriteRegister((byte)(0xB0 + targetOplCh), (byte)(((block & 0x07) << 2) | ((fNum >> 8) & 0x03)));

        // Toggle percussion key bit off then on to trigger attack.
        rhythmReg = (byte)(rhythmReg & ~mask);
        synth.WriteRegister(0xBD, rhythmReg);
        rhythmReg = (byte)(rhythmReg | 0x20 | mask);
        synth.WriteRegister(0xBD, rhythmReg);
    }

    internal static void UpdateChannelFrequency(Opl2Synth synth, int ch, bool rhythmMode, ChannelSeqState state, bool keyOn)
    {
        if (rhythmMode && ch >= 6) return;
        if (ch >= 9 || state.ActiveNote == 0) return;

        (int fNum, int block) = NoteToOplFrequency(state.ActiveNote, state.PitchBend);
        byte b0 = (byte)((keyOn ? 0x20 : 0x00) | ((block & 0x07) << 2) | ((fNum >> 8) & 0x03));
        state.LastB0 = b0;
        synth.WriteRegister((byte)(0xA0 + ch), (byte)(fNum & 0xFF));
        synth.WriteRegister((byte)(0xB0 + ch), b0);
    }

    private static (int FNum, int Block) NoteToOplFrequency(byte note, byte pitchBend)
    {
        // Note 0x3C (60) = C4 (261.6256 Hz); 0x45 (69) = A4 (440.0 Hz).
        // Pitch bend: 0x80 = 0 semitones, 0x00 = -1 semitone, 0xFF = +1 semitone.
        double semitoneOffset = (pitchBend - 128) / 128.0;
        double midiNote = note + semitoneOffset;
        double freqHz = 440.0 * Math.Pow(2.0, (midiNote - 69.0) / 12.0);

        int block = 0;
        double fNum = freqHz * (1 << 20) / NativeOplClockHz;
        while (fNum >= 1024.0 && block < 7)
        {
            fNum *= 0.5;
            block++;
        }

        int clampedFNum = Math.Clamp((int)Math.Round(fNum), 0, 1023);
        return (clampedFNum, block);
    }

    private static byte ScaleTotalLevel(byte baseTl, byte volume)
    {
        // Volume 0x7F -> baseTl (no extra attenuation); Volume 0x00 -> 63 (max attenuation).
        int extraAtten = ((127 - volume) * (63 - baseTl)) / 127;
        return (byte)Math.Clamp(baseTl + extraAtten, 0, 63);
    }

    internal readonly record struct RixHeader(bool RhythmMode, int InstrumentOffset, int PatternOffset);

    internal readonly record struct RixOperatorParams(
        byte Ksl,
        byte Mult,
        byte Feedback,
        byte Attack,
        byte Sustain,
        bool Egt,
        byte Decay,
        byte Release,
        byte TotalLevel,
        bool Am,
        bool Vib,
        bool Ksr,
        bool Additive);

    internal readonly record struct RixInstrument(
        RixOperatorParams Modulator,
        RixOperatorParams Carrier,
        byte ModWave,
        byte CarWave);

    internal sealed class ChannelSeqState
    {
        public int InstrumentIndex = -1;
        public byte Volume = 0x7F;
        public byte PitchBend = 0x80;
        public byte ActiveNote;
        public byte LastB0;
    }
}
