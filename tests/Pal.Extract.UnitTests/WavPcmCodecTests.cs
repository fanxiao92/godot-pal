using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace Pal.Extract.Tests;

public class WavPcmCodecTests
{
    [Fact]
    public void DecodeAndNormalizeMono_preserves_16_bit_signed_mono_pcm()
    {
        short[] expected = [-32768, -1234, 0, 4567, 32767];
        byte[] wav = BuildWav16(22050, expected);

        DecodedWavPcm decoded = WavPcmCodec.DecodeAndNormalizeMono(wav);

        Assert.Equal(22050, decoded.SampleRate);
        Assert.Equal(16, decoded.SourceBitsPerSample);
        Assert.Equal(1, decoded.Channels);
        Assert.Equal(expected, decoded.Samples);
    }

    [Fact]
    public void DecodeAndNormalizeMono_losslessly_upgrades_8_bit_unsigned_to_16_bit_signed()
    {
        byte[] unsigned8 = [0, 64, 128, 192, 255];
        short[] expected16 = [-32768, -16384, 0, 16384, 32512];
        byte[] wav = BuildWav8(11025, unsigned8);

        DecodedWavPcm decoded = WavPcmCodec.DecodeAndNormalizeMono(wav);

        Assert.Equal(11025, decoded.SampleRate);
        Assert.Equal(8, decoded.SourceBitsPerSample);
        Assert.Equal(1, decoded.Channels);
        Assert.Equal(expected16, decoded.Samples);
    }

    [Fact]
    public void DecodeAndNormalizeMono_skips_unknown_chunks_including_odd_sized_padding()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        byte[] junk = [1, 2, 3]; // Odd length: RIFF requires 1 pad byte.
        byte[] pcm = [128, 255];
        int riffBodySize = 4 + (8 + 16) + (8 + junk.Length + 1) + (8 + pcm.Length);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(riffBodySize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));

        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((ushort)1); // PCM
        writer.Write((ushort)1); // Mono
        writer.Write(22222);     // Sample rate
        writer.Write(22222);     // Byte rate
        writer.Write((ushort)1); // Block align
        writer.Write((ushort)8); // Bits per sample

        writer.Write(Encoding.ASCII.GetBytes("JUNK"));
        writer.Write(junk.Length);
        writer.Write(junk);
        writer.Write((byte)0); // Word-alignment pad byte.

        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(pcm.Length);
        writer.Write(pcm);
        writer.Flush();

        DecodedWavPcm decoded = WavPcmCodec.DecodeAndNormalizeMono(stream.ToArray());

        Assert.Equal(22222, decoded.SampleRate);
        Assert.Equal(8, decoded.SourceBitsPerSample);
        Assert.Equal(new short[] { 0, 32512 }, decoded.Samples);
    }

    [Fact]
    public void DecodeAndNormalizeMono_rejects_invalid_headers_and_unsupported_formats()
    {
        Assert.Throws<InvalidDataException>(() => WavPcmCodec.DecodeAndNormalizeMono([]));
        Assert.Throws<InvalidDataException>(() => WavPcmCodec.DecodeAndNormalizeMono(Encoding.ASCII.GetBytes("NOT_A_RIFF_FILE")));

        // Stereo (2 channels) must be rejected.
        byte[] stereo = BuildRawWav(audioFormat: 1, channels: 2, sampleRate: 22050, bitsPerSample: 16, data: new byte[4]);
        Assert.Throws<InvalidDataException>(() => WavPcmCodec.DecodeAndNormalizeMono(stereo));

        // Non-PCM format tag (3 = IEEE float) must be rejected.
        byte[] floatWav = BuildRawWav(audioFormat: 3, channels: 1, sampleRate: 22050, bitsPerSample: 16, data: new byte[4]);
        Assert.Throws<InvalidDataException>(() => WavPcmCodec.DecodeAndNormalizeMono(floatWav));

        // Unsupported bit depth (24-bit) must be rejected.
        byte[] bits24 = BuildRawWav(audioFormat: 1, channels: 1, sampleRate: 22050, bitsPerSample: 24, data: new byte[6]);
        Assert.Throws<InvalidDataException>(() => WavPcmCodec.DecodeAndNormalizeMono(bits24));

        // Unaligned 16-bit data chunk length (3 bytes) must be rejected.
        byte[] unaligned = BuildRawWav(audioFormat: 1, channels: 1, sampleRate: 22050, bitsPerSample: 16, data: new byte[3]);
        Assert.Throws<InvalidDataException>(() => WavPcmCodec.DecodeAndNormalizeMono(unaligned));
    }

    [Fact]
    public void EncodeMono16Bit_produces_canonical_wav_that_round_trips()
    {
        short[] samples = [-32768, -500, 0, 500, 32767];

        byte[] encoded = WavPcmCodec.EncodeMono16Bit(samples, 22050);

        Assert.Equal(44 + samples.Length * 2, encoded.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(encoded, 0, 4));
        Assert.Equal(36 + samples.Length * 2, BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(encoded, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(encoded, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(16, 4)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(20, 2)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(22, 2)));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(24, 4)));
        Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(28, 4)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(32, 2)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(34, 2)));
        Assert.Equal("data", Encoding.ASCII.GetString(encoded, 36, 4));
        Assert.Equal(samples.Length * 2, BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(40, 4)));

        DecodedWavPcm roundTripped = WavPcmCodec.DecodeAndNormalizeMono(encoded);
        Assert.Equal(22050, roundTripped.SampleRate);
        Assert.Equal(16, roundTripped.SourceBitsPerSample);
        Assert.Equal(samples, roundTripped.Samples);
    }

    private static byte[] BuildWav16(int sampleRate, short[] samples)
    {
        byte[] data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2, 2), samples[i]);
        return BuildRawWav(1, 1, sampleRate, 16, data);
    }

    private static byte[] BuildWav8(int sampleRate, byte[] samples) =>
        BuildRawWav(1, 1, sampleRate, 8, samples);

    private static byte[] BuildRawWav(ushort audioFormat, ushort channels, int sampleRate, ushort bitsPerSample, byte[] data)
    {
        ushort blockAlign = (ushort)(channels * (bitsPerSample / 8));
        int byteRate = sampleRate * blockAlign;
        byte[] wav = new byte[44 + data.Length];
        Encoding.ASCII.GetBytes("RIFF", wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + data.Length);
        Encoding.ASCII.GetBytes("WAVE", wav.AsSpan(8, 4));
        Encoding.ASCII.GetBytes("fmt ", wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20, 2), audioFormat);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22, 2), channels);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32, 2), blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34, 2), bitsPerSample);
        Encoding.ASCII.GetBytes("data", wav.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), data.Length);
        data.CopyTo(wav.AsSpan(44));
        return wav;
    }
}
