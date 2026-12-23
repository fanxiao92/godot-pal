using System.Buffers.Binary;
using Pal.Core.Audio;
using Xunit;

namespace Pal.Extract.UnitTests;

public sealed class QoaEncoderTests
{
    [Fact]
    public void EncodeMono16_silence_produces_valid_qoa_container_and_decodes_near_zero()
    {
        const int sampleRate = 22050;
        const int sampleCount = 1024;
        short[] silence = new short[sampleCount];

        byte[] qoa = QoaEncoder.EncodeMono16(silence, sampleRate);
        QoaContainer.ValidateMonoContainer(qoa, sampleRate, sampleCount);
        short[] decoded = QoaReferenceDecoder.DecodeMono16(qoa, sampleRate, sampleCount);
        Assert.Equal(sampleCount, decoded.Length);

        int maxAbs = 0;
        for (int i = 0; i < decoded.Length; i++)
            maxAbs = Math.Max(maxAbs, Math.Abs((int)decoded[i]));
        Assert.True(maxAbs <= 2, $"Expected near-zero decoded silence, got max abs {maxAbs}");
    }

    [Fact]
    public void EncodeMono16_full_scale_waveforms_do_not_overflow_and_preserve_polarity()
    {
        const int sampleRate = 22050;
        const int sampleCount = 2048;
        short[] samples = new short[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            if (i < 64)
                samples[i] = (i & 1) == 0 ? short.MaxValue : short.MinValue;
            else
                samples[i] = (short)Math.Clamp(Math.Round(Math.Sin(2.0 * Math.PI * 440.0 * i / sampleRate) * 32767.0), short.MinValue, short.MaxValue);
        }

        byte[] qoa = QoaEncoder.EncodeMono16(samples, sampleRate);
        QoaContainer.ValidateMonoContainer(qoa, sampleRate, sampleCount);
        short[] decoded = QoaReferenceDecoder.DecodeMono16(qoa, sampleRate, sampleCount);

        Assert.Equal(sampleCount, decoded.Length);
        // Check sine region (after the extreme alternating impulse) has strong SNR
        double snrDb = ComputeSnrDb(samples.AsSpan(128), decoded.AsSpan(128));
        Assert.True(snrDb >= 28.0, $"Expected full-scale sine SNR >= 28 dB, got {snrDb:F2} dB");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(551)]
    [InlineData(1102)]
    [InlineData(5119)]
    [InlineData(5120)]
    [InlineData(5121)]
    [InlineData(10243)]
    public void EncodeMono16_handles_non_frame_aligned_and_multi_frame_lengths(int sampleCount)
    {
        const int sampleRate = 22050;
        short[] pcm = GenerateSine(sampleRate, sampleCount, 660.0, 14000.0);

        byte[] qoa = QoaEncoder.EncodeMono16(pcm, sampleRate);

        QoaContainer.ValidateMonoContainer(qoa, sampleRate, sampleCount);
        short[] decoded = QoaReferenceDecoder.DecodeMono16(qoa, sampleRate, sampleCount);
        Assert.Equal(sampleCount, decoded.Length);
    }

    [Fact]
    public void EncodeMono16_22khz_typical_sfx_meets_snr_lower_bound_and_compression_ratio()
    {
        const int sampleRate = 22050;
        const int sampleCount = 22050; // 1.0 second SFX (44,100 bytes raw PCM)
        short[] pcm = new short[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            double t = i / (double)sampleRate;
            double envelope = Math.Exp(-3.0 * t);
            double wave = 0.6 * Math.Sin(2.0 * Math.PI * 440.0 * t)
                        + 0.3 * Math.Sin(2.0 * Math.PI * 880.0 * t)
                        + 0.1 * Math.Sin(2.0 * Math.PI * 1320.0 * t);
            pcm[i] = (short)Math.Round(wave * envelope * 24000.0);
        }

        byte[] qoa = QoaEncoder.EncodeMono16(pcm, sampleRate);
        short[] decoded = QoaReferenceDecoder.DecodeMono16(qoa, sampleRate, sampleCount);

        double snrDb = ComputeSnrDb(pcm, decoded);
        double compressionRatio = (sampleCount * 2.0) / qoa.Length;

        Assert.True(snrDb >= 30.0, $"Expected 22 kHz SFX round-trip SNR >= 30 dB, got {snrDb:F2} dB");
        Assert.True(compressionRatio >= 4.5, $"Expected compression ratio >= 4.5x, got {compressionRatio:F2}x");
    }

    [Fact]
    public void EncodeMono16_requires_whole_samples_and_a_nonzero_24_bit_rate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => QoaEncoder.EncodeMono16([], 22050));
        Assert.Throws<ArgumentException>(() => QoaEncoder.EncodeMono16Pcm([0], 22050));
        Assert.Throws<ArgumentOutOfRangeException>(() => QoaEncoder.EncodeMono16([0], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => QoaEncoder.EncodeMono16([0], 0x1000000));
        byte[] maxRate = QoaEncoder.EncodeMono16([0], 0xFFFFFF);
        QoaReferenceDecoder.DecodeMono16(maxRate, 0xFFFFFF, 1);
    }

    [Fact]
    public void EncodeMono16_and_EncodeMono16Pcm_are_bit_exact_deterministic()
    {
        const int sampleRate = 22050;
        short[] pcm = GenerateSine(sampleRate, 6000, 523.25, 16000.0);
        byte[] pcmBytes = new byte[pcm.Length * 2];
        for (int i = 0; i < pcm.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(i * 2, 2), pcm[i]);

        byte[] first = QoaEncoder.EncodeMono16(pcm, sampleRate);
        byte[] second = QoaEncoder.EncodeMono16(pcm, sampleRate);
        byte[] fromBytes = QoaEncoder.EncodeMono16Pcm(pcmBytes, sampleRate);

        Assert.Equal(first, second);
        Assert.Equal(first, fromBytes);
    }

    [Fact]
    public void ValidateMonoContainer_rejects_nonzero_padding_in_the_last_slice()
    {
        byte[] qoa = QoaEncoder.EncodeMono16(new short[5121], 22050);
        qoa[^1] |= 1;

        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer(qoa, 22050, 5121));
    }

    [Fact]
    public void ValidateMonoContainer_rejects_short_nonfinal_frames_even_when_totals_match()
    {
        // 5119 + 2 occupies exactly the same bytes as the canonical 5120 + 1.
        byte[] first = QoaEncoder.EncodeMono16(new short[5119], 22050);
        byte[] last = QoaEncoder.EncodeMono16(new short[2], 22050);
        byte[] split = [.. first, .. last.AsSpan(8)];
        BinaryPrimitives.WriteUInt32BigEndian(split.AsSpan(4), 5121);

        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer(split, 22050, 5121));
    }

    [Fact]
    public void ValidateMonoContainer_rejects_malformed_or_mismatched_containers()
    {
        short[] pcm = GenerateSine(22050, 256, 440.0, 10000.0);
        byte[] valid = QoaEncoder.EncodeMono16(pcm, 22050);

        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer([], 22050, 256));
        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer(valid.AsSpan(0, valid.Length - 1), 22050, 256));
        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer(valid, 11025, 256));
        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer(valid, 22050, 255));

        byte[] badMagic = [.. valid];
        badMagic[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer(badMagic, 22050, 256));

        byte[] stereoFlag = [.. valid];
        stereoFlag[8] = 2; // channels = 2 in first frame header
        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer(stereoFlag, 22050, 256));

        byte[] trailing = [.. valid, 0x00];
        Assert.Throws<InvalidDataException>(() => QoaContainer.ValidateMonoContainer(trailing, 22050, 256));
    }

    private static short[] GenerateSine(int sampleRate, int sampleCount, double freqHz, double amplitude)
    {
        short[] pcm = new short[sampleCount];
        for (int i = 0; i < sampleCount; i++)
            pcm[i] = (short)Math.Round(Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * amplitude);
        return pcm;
    }

    private static double ComputeSnrDb(ReadOnlySpan<short> original, ReadOnlySpan<short> decoded)
    {
        double signalPower = 0.0;
        double noisePower = 0.0;
        for (int i = 0; i < original.Length; i++)
        {
            double s = original[i];
            double err = s - decoded[i];
            signalPower += s * s;
            noisePower += err * err;
        }
        if (noisePower == 0.0)
            return double.PositiveInfinity;
        return 10.0 * Math.Log10(signalPower / noisePower);
    }
}
