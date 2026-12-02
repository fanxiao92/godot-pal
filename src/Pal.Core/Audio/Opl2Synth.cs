namespace Pal.Core.Audio;

/// <summary>
/// Cleanroom Yamaha YM3812 (OPL2) 2-operator FM synthesizer implemented strictly from
/// published YM3812 hardware specifications. Pure .NET, deterministic, zero external dependencies.
/// </summary>
public sealed class Opl2Synth
{
    public const int DefaultSampleRate = 22050;
    private const double NativeClockHz = 3_579_545.0 / 72.0; // ~49715.9028 Hz
    private const double SilenceDb = 96.0;
    private const double CarrierScale = 4096.0;
    private const double ModulationCycles = 2.0; // Normalized [0..1) phase cycles at 0 dB modulator

    // YM3812 register offset (0x00..0x15) -> (channel 0..8, isCarrier). -1 = unmapped hole.
    private static readonly int[] SlotToChannel =
    [
        0, 1, 2, 0, 1, 2, -1, -1,
        3, 4, 5, 3, 4, 5, -1, -1,
        6, 7, 8, 6, 7, 8
    ];

    private static readonly bool[] SlotIsCarrier =
    [
        false, false, false, true, true, true, false, false,
        false, false, false, true, true, true, false, false,
        false, false, false, true, true, true
    ];

    // YM3812 frequency multiplier table (MULT register 0..15).
    private static readonly double[] Multipliers =
    [
        0.5, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0,
        8.0, 9.0, 10.0, 10.0, 12.0, 12.0, 15.0, 15.0
    ];

    // YM3812 Key Scale Level base attenuation table (in dB) for F-Number top 4 bits (0..15) at Block 7.
    private static readonly double[] KslBaseDb =
    [
        0.000, 18.000, 24.000, 27.750,
        30.000, 32.250, 33.750, 35.250,
        36.000, 37.500, 38.250, 39.000,
        39.750, 40.500, 41.250, 42.000
    ];

    // YM3812 KSL register bit scaling: 00 = 0, 01 = 3.0 dB/oct (0.5x), 10 = 1.5 dB/oct (0.25x), 11 = 6.0 dB/oct (1.0x).
    private static readonly double[] KslShiftScale = [0.0, 0.5, 0.25, 1.0];

    // Fractional rate multipliers for (effectiveRate & 3).
    private static readonly double[] RateQuarterStep = [1.0, 1.25, 1.5, 1.75];

    private readonly int _sampleRate;
    private readonly double _samplePeriodSeconds;
    private readonly double _nativeClocksPerSample;
    private readonly ChannelState[] _channels = new ChannelState[9];

    private bool _waveformSelectEnabled;
    private bool _noteSelect;
    private bool _amDepthHigh;
    private bool _vibDepthHigh;
    private bool _rhythmMode;
    private byte _rhythmKeyMask;

    private double _amPhase;
    private double _vibPhase;
    private uint _noiseLfsr = 0x7FFFFFu;

    public Opl2Synth(int sampleRate = DefaultSampleRate)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");

        _sampleRate = sampleRate;
        _samplePeriodSeconds = 1.0 / sampleRate;
        _nativeClocksPerSample = NativeClockHz / sampleRate;

        for (int i = 0; i < _channels.Length; i++)
            _channels[i] = new ChannelState();

        Reset();
    }

    public int SampleRate => _sampleRate;

    public void Reset()
    {
        _waveformSelectEnabled = false;
        _noteSelect = false;
        _amDepthHigh = false;
        _vibDepthHigh = false;
        _rhythmMode = false;
        _rhythmKeyMask = 0;
        _amPhase = 0.0;
        _vibPhase = 0.0;
        _noiseLfsr = 0x7FFFFFu;

        for (int i = 0; i < _channels.Length; i++)
            _channels[i].Reset();
    }

    public void WriteRegister(byte register, byte value)
    {
        switch (register)
        {
            case 0x01:
                _waveformSelectEnabled = (value & 0x20) != 0;
                return;
            case 0x08:
                _noteSelect = (value & 0x40) != 0;
                return;
            case 0xBD:
                HandleRhythmAndDepthRegister(value);
                return;
        }

        if (register is >= 0x20 and <= 0x35)
        {
            if (TryGetOperator(register - 0x20, out OperatorState op))
            {
                op.Am = (value & 0x80) != 0;
                op.Vib = (value & 0x40) != 0;
                op.Egt = (value & 0x20) != 0;
                op.Ksr = (value & 0x10) != 0;
                op.Mult = value & 0x0F;
            }
            return;
        }

        if (register is >= 0x40 and <= 0x55)
        {
            if (TryGetOperator(register - 0x40, out OperatorState op))
            {
                op.Ksl = (value >> 6) & 0x03;
                op.TotalLevel = value & 0x3F;
            }
            return;
        }

        if (register is >= 0x60 and <= 0x75)
        {
            if (TryGetOperator(register - 0x60, out OperatorState op))
            {
                op.AttackRate = (value >> 4) & 0x0F;
                op.DecayRate = value & 0x0F;
            }
            return;
        }

        if (register is >= 0x80 and <= 0x95)
        {
            if (TryGetOperator(register - 0x80, out OperatorState op))
            {
                int sl = (value >> 4) & 0x0F;
                op.SustainLevelDb = sl == 15 ? 93.0 : sl * 3.0;
                op.ReleaseRate = value & 0x0F;
            }
            return;
        }

        if (register is >= 0xE0 and <= 0xF5)
        {
            if (TryGetOperator(register - 0xE0, out OperatorState op))
            {
                op.Waveform = value & 0x03;
            }
            return;
        }

        if (register is >= 0xA0 and <= 0xA8)
        {
            int ch = register - 0xA0;
            _channels[ch].FNum = (_channels[ch].FNum & 0x300) | value;
            return;
        }

        if (register is >= 0xB0 and <= 0xB8)
        {
            int ch = register - 0xB0;
            ChannelState channel = _channels[ch];
            channel.FNum = (channel.FNum & 0x0FF) | ((value & 0x03) << 8);
            channel.Block = (value >> 2) & 0x07;
            bool keyOn = (value & 0x20) != 0;

            if (keyOn != channel.MelodicKeyOn)
            {
                channel.MelodicKeyOn = keyOn;
                UpdateOperatorKeyState(channel.Modulator, channel.MelodicKeyOn || channel.Modulator.RhythmKeyOn);
                UpdateOperatorKeyState(channel.Carrier, channel.MelodicKeyOn || channel.Carrier.RhythmKeyOn);
            }
            return;
        }

        if (register is >= 0xC0 and <= 0xC8)
        {
            int ch = register - 0xC0;
            _channels[ch].Feedback = (value >> 1) & 0x07;
            _channels[ch].Additive = (value & 0x01) != 0;
        }
    }

    public void RenderSamples(Span<short> buffer)
    {
        double amStep = 3.7 * _samplePeriodSeconds;
        double vibStep = 6.07 * _samplePeriodSeconds;

        for (int i = 0; i < buffer.Length; i++)
        {
            _amPhase += amStep;
            if (_amPhase >= 1.0) _amPhase -= 1.0;

            _vibPhase += vibStep;
            if (_vibPhase >= 1.0) _vibPhase -= 1.0;

            // Triangle AM LFO in [0..amDepthDb] attenuation.
            double amTriangle = 1.0 - Math.Abs(2.0 * _amPhase - 1.0);
            double amDb = amTriangle * (_amDepthHigh ? 4.8 : 1.0);

            // Sinusoidal vibrato multiplier (~7 cents or ~14 cents).
            double vibDepth = _vibDepthHigh ? 0.0081 : 0.00405;
            double vibMultiplier = 1.0 + Math.Sin(2.0 * Math.PI * _vibPhase) * vibDepth;

            bool noiseBit = StepNoiseLfsr();

            double mix = 0.0;
            int melodicCount = _rhythmMode ? 6 : 9;
            for (int ch = 0; ch < melodicCount; ch++)
                mix += RenderMelodicChannel(_channels[ch], amDb, vibMultiplier);

            if (_rhythmMode)
                mix += RenderRhythmChannels(amDb, vibMultiplier, noiseBit);

            int sample = (int)Math.Round(mix * CarrierScale);
            buffer[i] = (short)Math.Clamp(sample, short.MinValue, short.MaxValue);
        }
    }

    private void HandleRhythmAndDepthRegister(byte value)
    {
        _amDepthHigh = (value & 0x80) != 0;
        _vibDepthHigh = (value & 0x40) != 0;
        bool newRhythmMode = (value & 0x20) != 0;
        byte newMask = newRhythmMode ? (byte)(value & 0x1F) : (byte)0;

        _rhythmMode = newRhythmMode;
        if (newMask == _rhythmKeyMask)
            return;

        _rhythmKeyMask = newMask;

        // Bit 4: Bass Drum (ch 6 mod + car)
        bool bd = (newMask & 0x10) != 0;
        SetRhythmKey(_channels[6], _channels[6].Modulator, bd);
        SetRhythmKey(_channels[6], _channels[6].Carrier, bd);

        // Bit 3: Snare Drum (ch 7 car)
        bool sd = (newMask & 0x08) != 0;
        SetRhythmKey(_channels[7], _channels[7].Carrier, sd);

        // Bit 2: Tom-Tom (ch 8 mod)
        bool tom = (newMask & 0x04) != 0;
        SetRhythmKey(_channels[8], _channels[8].Modulator, tom);

        // Bit 1: Top Cymbal (ch 8 car)
        bool tc = (newMask & 0x02) != 0;
        SetRhythmKey(_channels[8], _channels[8].Carrier, tc);

        // Bit 0: Hi-Hat (ch 7 mod)
        bool hh = (newMask & 0x01) != 0;
        SetRhythmKey(_channels[7], _channels[7].Modulator, hh);
    }

    private static void SetRhythmKey(ChannelState channel, OperatorState op, bool rhythmOn)
    {
        if (op.RhythmKeyOn == rhythmOn)
            return;
        op.RhythmKeyOn = rhythmOn;
        UpdateOperatorKeyState(op, channel.MelodicKeyOn || op.RhythmKeyOn);
    }

    private static void UpdateOperatorKeyState(OperatorState op, bool keyOn)
    {
        if (keyOn)
        {
            op.Phase = 0.0;
            if (op.AttackRate == 15)
            {
                op.EnvDb = 0.0;
                op.Stage = EnvelopeStage.Decay;
            }
            else if (op.AttackRate > 0)
            {
                op.Stage = EnvelopeStage.Attack;
            }
        }
        else if (op.Stage != EnvelopeStage.Off)
        {
            op.Stage = EnvelopeStage.Release;
        }
    }

    private double RenderMelodicChannel(ChannelState ch, double amDb, double vibMultiplier)
    {
        int keyCode = ComputeKeyCode(ch.Block, ch.FNum);
        double kslRawDb = ComputeKslBaseDb(ch.Block, ch.FNum);

        double feedbackPhase = ch.Feedback == 0
            ? 0.0
            : (ch.PrevMod0 + ch.PrevMod1) * 0.5 * (1 << (ch.Feedback - 1)) / 32.0;

        double modOut = StepOperator(ch.Modulator, ch.FNum, ch.Block, keyCode, kslRawDb, amDb, vibMultiplier, feedbackPhase);
        ch.PrevMod1 = ch.PrevMod0;
        ch.PrevMod0 = modOut;

        if (ch.Additive)
        {
            double carOut = StepOperator(ch.Carrier, ch.FNum, ch.Block, keyCode, kslRawDb, amDb, vibMultiplier, 0.0);
            return (modOut + carOut) * 0.5;
        }

        double modulationPhase = modOut * ModulationCycles;
        return StepOperator(ch.Carrier, ch.FNum, ch.Block, keyCode, kslRawDb, amDb, vibMultiplier, modulationPhase);
    }

    private double RenderRhythmChannels(double amDb, double vibMultiplier, bool noiseBit)
    {
        double sum = 0.0;

        // Bass Drum (channel 6: standard 2-op FM or additive).
        sum += RenderMelodicChannel(_channels[6], amDb, vibMultiplier);

        // Channel 7: Modulator = Hi-Hat (noise-modulated), Carrier = Snare Drum (noise-modulated).
        ChannelState ch7 = _channels[7];
        int kc7 = ComputeKeyCode(ch7.Block, ch7.FNum);
        double ksl7 = ComputeKslBaseDb(ch7.Block, ch7.FNum);
        double hhPhaseMod = noiseBit ? 0.25 : 0.75;
        double hhOut = StepOperator(ch7.Modulator, ch7.FNum, ch7.Block, kc7, ksl7, amDb, vibMultiplier, hhPhaseMod);
        double sdPhaseMod = noiseBit ? 0.25 : 0.0;
        double sdOut = StepOperator(ch7.Carrier, ch7.FNum, ch7.Block, kc7, ksl7, amDb, vibMultiplier, sdPhaseMod);
        sum += (hhOut + sdOut) * 0.7;

        // Channel 8: Modulator = Tom-Tom (tone), Carrier = Top Cymbal (metallic noise).
        ChannelState ch8 = _channels[8];
        int kc8 = ComputeKeyCode(ch8.Block, ch8.FNum);
        double ksl8 = ComputeKslBaseDb(ch8.Block, ch8.FNum);
        double tomOut = StepOperator(ch8.Modulator, ch8.FNum, ch8.Block, kc8, ksl8, amDb, vibMultiplier, 0.0);
        double tcPhaseMod = ((ch7.Modulator.Phase >= 0.5) ^ (ch8.Carrier.Phase >= 0.5) ^ noiseBit) ? 0.25 : 0.75;
        double tcOut = StepOperator(ch8.Carrier, ch8.FNum, ch8.Block, kc8, ksl8, amDb, vibMultiplier, tcPhaseMod);
        sum += (tomOut + tcOut) * 0.7;

        return sum;
    }

    private double StepOperator(
        OperatorState op,
        int fNum,
        int block,
        int keyCode,
        double kslRawDb,
        double amDb,
        double vibMultiplier,
        double phaseModulation)
    {
        if (op.Stage == EnvelopeStage.Off)
            return 0.0;

        StepEnvelope(op, keyCode);
        if (op.Stage == EnvelopeStage.Off)
            return 0.0;

        // Phase increment in normalized [0..1) cycles per output sample.
        double freqMult = Multipliers[op.Mult];
        double vib = op.Vib ? vibMultiplier : 1.0;
        double phaseInc = (fNum * (1 << block) * freqMult * vib / 1_048_576.0) * _nativeClocksPerSample;
        op.Phase += phaseInc;
        op.Phase -= Math.Floor(op.Phase);

        double effectivePhase = op.Phase + phaseModulation;
        effectivePhase -= Math.Floor(effectivePhase);

        double wave = EvaluateWaveform(effectivePhase, _waveformSelectEnabled ? op.Waveform : 0);

        double totalDb = op.EnvDb
            + op.TotalLevel * 0.75
            + kslRawDb * KslShiftScale[op.Ksl]
            + (op.Am ? amDb : 0.0);

        if (totalDb >= SilenceDb)
            return 0.0;

        double linearGain = Math.Pow(10.0, -totalDb / 20.0);
        return wave * linearGain;
    }

    private void StepEnvelope(OperatorState op, int keyCode)
    {
        int rof = op.Ksr ? keyCode : keyCode >> 2;

        switch (op.Stage)
        {
            case EnvelopeStage.Attack:
                if (op.AttackRate == 0)
                    return;
                int ar = Math.Min(63, op.AttackRate * 4 + rof);
                if (ar >= 60)
                {
                    op.EnvDb = 0.0;
                    op.Stage = EnvelopeStage.Decay;
                    return;
                }
                double attackSpeed = RateToDbPerSecond(ar) * 4.0;
                double attackDrop = (Math.Max(op.EnvDb, 6.0) / SilenceDb) * attackSpeed * _samplePeriodSeconds * 3.0;
                op.EnvDb -= Math.Max(attackDrop, attackSpeed * _samplePeriodSeconds * 0.25);
                if (op.EnvDb <= 0.0)
                {
                    op.EnvDb = 0.0;
                    op.Stage = EnvelopeStage.Decay;
                }
                break;

            case EnvelopeStage.Decay:
                if (op.DecayRate > 0)
                {
                    int dr = Math.Min(63, op.DecayRate * 4 + rof);
                    op.EnvDb += RateToDbPerSecond(dr) * _samplePeriodSeconds;
                }
                if (op.EnvDb >= op.SustainLevelDb)
                {
                    op.EnvDb = op.SustainLevelDb;
                    op.Stage = op.Egt ? EnvelopeStage.Sustain : EnvelopeStage.Release;
                }
                break;

            case EnvelopeStage.Sustain:
                if (!op.Egt)
                    op.Stage = EnvelopeStage.Release;
                break;

            case EnvelopeStage.Release:
                if (op.ReleaseRate > 0)
                {
                    int rr = Math.Min(63, op.ReleaseRate * 4 + rof);
                    op.EnvDb += RateToDbPerSecond(rr) * _samplePeriodSeconds;
                }
                if (op.EnvDb >= SilenceDb)
                {
                    op.EnvDb = SilenceDb;
                    op.Stage = EnvelopeStage.Off;
                }
                break;
        }
    }

    private static double RateToDbPerSecond(int effectiveRate)
    {
        if (effectiveRate <= 0)
            return 0.0;

        int shift = effectiveRate >> 2;
        double frac = RateQuarterStep[effectiveRate & 3];
        // Per YM3812 timing: ~1.5 dB/sec at rate 4, doubling every +4 effective rate steps.
        return 0.75 * frac * Math.Pow(2.0, shift - 1);
    }

    private static double EvaluateWaveform(double phase, int waveform)
    {
        return waveform switch
        {
            1 => phase < 0.5 ? Math.Sin(2.0 * Math.PI * phase) : 0.0,
            2 => Math.Abs(Math.Sin(2.0 * Math.PI * phase)),
            3 => (phase < 0.25 || (phase >= 0.5 && phase < 0.75)) ? Math.Abs(Math.Sin(2.0 * Math.PI * phase)) : 0.0,
            _ => Math.Sin(2.0 * Math.PI * phase)
        };
    }

    private int ComputeKeyCode(int block, int fNum)
    {
        int msb = _noteSelect ? ((fNum >> 8) & 1) : ((fNum >> 9) & 1);
        return (block << 1) | msb;
    }

    private static double ComputeKslBaseDb(int block, int fNum)
    {
        double db = KslBaseDb[(fNum >> 6) & 0x0F] - 6.0 * (7 - block);
        return db > 0.0 ? db : 0.0;
    }

    private bool StepNoiseLfsr()
    {
        // Maximal-length 23-bit LFSR (polynomial x^23 + x^18 + 1) for deterministic percussion noise.
        uint bit = ((_noiseLfsr >> 0) ^ (_noiseLfsr >> 5)) & 1u;
        _noiseLfsr = (_noiseLfsr >> 1) | (bit << 22);
        return (_noiseLfsr & 1u) != 0;
    }

    private bool TryGetOperator(int slotOffset, out OperatorState op)
    {
        if (slotOffset >= 0 && slotOffset < SlotToChannel.Length)
        {
            int ch = SlotToChannel[slotOffset];
            if (ch >= 0)
            {
                op = SlotIsCarrier[slotOffset] ? _channels[ch].Carrier : _channels[ch].Modulator;
                return true;
            }
        }
        op = null!;
        return false;
    }

    private enum EnvelopeStage
    {
        Off,
        Attack,
        Decay,
        Sustain,
        Release
    }

    private sealed class OperatorState
    {
        public bool Am;
        public bool Vib;
        public bool Egt;
        public bool Ksr;
        public int Mult;
        public int Ksl;
        public int TotalLevel;
        public int AttackRate;
        public int DecayRate;
        public double SustainLevelDb;
        public int ReleaseRate;
        public int Waveform;

        public bool RhythmKeyOn;
        public double Phase;
        public double EnvDb = SilenceDb;
        public EnvelopeStage Stage = EnvelopeStage.Off;

        public void Reset()
        {
            Am = false;
            Vib = false;
            Egt = false;
            Ksr = false;
            Mult = 0;
            Ksl = 0;
            TotalLevel = 0;
            AttackRate = 0;
            DecayRate = 0;
            SustainLevelDb = 0.0;
            ReleaseRate = 0;
            Waveform = 0;
            RhythmKeyOn = false;
            Phase = 0.0;
            EnvDb = SilenceDb;
            Stage = EnvelopeStage.Off;
        }
    }

    private sealed class ChannelState
    {
        public readonly OperatorState Modulator = new();
        public readonly OperatorState Carrier = new();
        public int FNum;
        public int Block;
        public int Feedback;
        public bool Additive;
        public bool MelodicKeyOn;
        public double PrevMod0;
        public double PrevMod1;

        public void Reset()
        {
            Modulator.Reset();
            Carrier.Reset();
            FNum = 0;
            Block = 0;
            Feedback = 0;
            Additive = false;
            MelodicKeyOn = false;
            PrevMod0 = 0.0;
            PrevMod1 = 0.0;
        }
    }
}
