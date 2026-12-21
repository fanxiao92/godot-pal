using System;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Pal.Core.Audio;

/// <summary>
/// Stateful real-time streaming RIX/OPL2 synthesizer for runtime BGM playback (ADR-0011).
/// Synthesizes arbitrary-sized mono 16-bit PCM chunks on demand directly from validated RIX bytes,
/// seamlessly wrapping across the 0x8000 loop boundary without truncating long tracks or allocating per call.
/// </summary>
public sealed class RixStreamPlayer
{
    private readonly ILogger<RixStreamPlayer> _logger;
    private readonly byte[] patternBytes;
    private readonly RixSequencer.RixInstrument[] instruments;
    private readonly bool rhythmMode;
    private readonly int sampleRate;
    private readonly int samplesPerTick;
    private readonly Opl2Synth synth;
    private readonly RixSequencer.ChannelSeqState[] channels;

    private byte rhythmReg;
    private int pos;
    private long pendingSamples;
    private int delayRemainder;
    private bool loop;
    private bool isFinished;
    private long totalSamplesRendered;
    private int loopWrapCount;
    private bool passProducedSamples;

    public RixStreamPlayer(
        ReadOnlySpan<byte> rixBytes,
        int sampleRate = RixSequencer.OutputSampleRate,
        bool loop = true,
        ILoggerFactory? loggerFactory = null)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");

        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<RixStreamPlayer>();

        RixSequencer.RixHeader header = RixSequencer.ParseHeader(rixBytes);
        instruments = RixSequencer.ParseInstruments(rixBytes, header.InstrumentOffset, header.PatternOffset);
        patternBytes = rixBytes[header.PatternOffset..].ToArray();
        rhythmMode = header.RhythmMode;
        this.sampleRate = sampleRate;
        samplesPerTick = sampleRate / RixSequencer.TickRateHz;
        this.loop = loop;

        synth = new Opl2Synth(sampleRate);
        channels = new RixSequencer.ChannelSeqState[16];
        for (int i = 0; i < channels.Length; i++)
            channels[i] = new RixSequencer.ChannelSeqState();

        Reset();
        AudioLog.RixStreamInitialized(_logger, sampleRate, instruments.Length, patternBytes.Length, rhythmMode, loop);
    }

    public int SampleRate => sampleRate;
    public bool RhythmMode => rhythmMode;
    public int InstrumentCount => instruments.Length;
    public bool Loop
    {
        get => loop;
        set
        {
            loop = value;
            // The host may still be draining a completed one-shot. Continue at its
            // natural wrap without resetting the synth or reviving a zero-frame pass.
            if (loop && isFinished && passProducedSamples)
                isFinished = !HandleEndOfPass();
        }
    }

    public bool IsFinished => isFinished;
    public long TotalSamplesRendered => totalSamplesRendered;
    public int LoopWrapCount => loopWrapCount;

    public void Reset()
    {
        synth.Reset();
        synth.WriteRegister(0x01, 0x20); // Enable YM3812 waveform select
        synth.WriteRegister(0x08, 0x00);
        rhythmReg = rhythmMode ? (byte)0x20 : (byte)0x00;
        synth.WriteRegister(0xBD, rhythmReg);

        for (int i = 0; i < channels.Length; i++)
        {
            channels[i].InstrumentIndex = -1;
            channels[i].Volume = 0x7F;
            channels[i].PitchBend = 0x80;
            channels[i].ActiveNote = 0;
            channels[i].LastB0 = 0;
        }

        pos = 0;
        pendingSamples = 0;
        delayRemainder = 0;
        isFinished = false;
        totalSamplesRendered = 0;
        loopWrapCount = 0;
        passProducedSamples = false;
    }

    /// <summary>Renders up to <paramref name="destination"/>.Length mono 16-bit PCM samples.
    /// When non-looping and the track finishes mid-buffer, fills the remaining tail with silence (0)
    /// and returns the number of active samples written.</summary>
    public int RenderSamples(Span<short> destination)
    {
        int written = 0;

        while (written < destination.Length)
        {
            if (pendingSamples > 0)
            {
                int chunk = (int)Math.Min(pendingSamples, destination.Length - written);
                synth.RenderSamples(destination.Slice(written, chunk));
                written += chunk;
                pendingSamples -= chunk;
                totalSamplesRendered += chunk;
                continue;
            }

            if (isFinished)
            {
                destination[written..].Clear();
                break;
            }

            if (!AdvanceUntilNextDelay())
            {
                isFinished = true;
                AudioLog.RixStreamFinished(_logger, totalSamplesRendered, loopWrapCount);
                destination[written..].Clear();
                break;
            }
        }

        return written;
    }

    private bool AdvanceUntilNextDelay()
    {
        while (true)
        {
            if (pos + 2 > patternBytes.Length)
            {
                if (!HandleEndOfPass())
                    return false;
                continue;
            }

            byte param = patternBytes[pos];
            byte command = patternBytes[pos + 1];
            pos += 2;

            if (command < 0x80)
            {
                int ticks = RixSequencer.ConsumeDelay(param | (command << 8), ref delayRemainder);
                pendingSamples = (long)ticks * samplesPerTick;
                if (pendingSamples == 0)
                    continue;

                passProducedSamples = true;
                return true;
            }

            int opcode = command & 0xF0;
            int ch = command & 0x0F;

            if (opcode == 0x80)
            {
                if (!HandleEndOfPass())
                    return false;
                continue;
            }

            switch (opcode)
            {
                case 0x90: // Instrument select
                    channels[ch].InstrumentIndex = param;
                    if (param < instruments.Length)
                        RixSequencer.ApplyInstrument(synth, ch, rhythmMode, instruments[param], channels[ch]);
                    break;

                case 0xA0: // Pitch bend
                    channels[ch].PitchBend = param;
                    if (channels[ch].ActiveNote > 0)
                        RixSequencer.UpdateChannelFrequency(synth, ch, rhythmMode, channels[ch], keyOn: true);
                    break;

                case 0xB0: // Volume
                    channels[ch].Volume = Math.Min(param, (byte)0x7F);
                    if (channels[ch].InstrumentIndex >= 0 && channels[ch].InstrumentIndex < instruments.Length)
                        RixSequencer.ApplyVolume(synth, ch, rhythmMode, instruments[channels[ch].InstrumentIndex], channels[ch].Volume);
                    break;

                case 0xC0: // Note on / off
                    RixSequencer.HandleNoteEvent(synth, ch, rhythmMode, param, channels[ch], ref rhythmReg);
                    break;
            }
        }
    }

    private bool HandleEndOfPass()
    {
        if (!loop)
            return false;

        // A short pass may be absorbed by signed delay carry. Stop if a whole pass
        // produced nothing, including at rates below one frame per 70 Hz update.
        if (!passProducedSamples)
        {
            AudioLog.RixDegenerateZeroTickLoop(_logger, loopWrapCount);
            return false;
        }

        pos = 0;
        passProducedSamples = false;
        loopWrapCount++;
        return true;
    }
}
