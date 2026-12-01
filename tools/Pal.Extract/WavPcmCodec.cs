using System.Buffers.Binary;
using System.Text;

namespace Pal.Extract;

public sealed record DecodedWavPcm(int SampleRate, int SourceBitsPerSample, int Channels, short[] Samples);

/// <summary>
/// Pure .NET RIFF/WAVE mono PCM decoder, 8-bit unsigned to 16-bit signed normalizer,
/// and canonical 16-bit mono WAV encoder.
/// </summary>
public static class WavPcmCodec
{
    private const ushort FormatPcm = 1;
    private const int CanonicalHeaderBytes = 44;

    public static DecodedWavPcm DecodeAndNormalizeMono(ReadOnlySpan<byte> wavBytes)
    {
        if (wavBytes.Length < 12)
            throw new InvalidDataException("WAV header is truncated (requires at least 12 bytes).");

        if (!wavBytes[0..4].SequenceEqual("RIFF"u8) || !wavBytes[8..12].SequenceEqual("WAVE"u8))
            throw new InvalidDataException("WAV signature is invalid (expected RIFF/WAVE).");

        uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes[4..8]);
        long riffEnd = Math.Min((long)wavBytes.Length, 8L + riffSize);
        if (riffEnd < 12)
            throw new InvalidDataException("WAV RIFF chunk size is invalid.");

        bool hasFmt = false;
        int sampleRate = 0;
        ushort bitsPerSample = 0;
        ushort channels = 0;
        ReadOnlySpan<byte> dataPayload = default;
        bool hasData = false;

        int offset = 12;
        while (offset + 8 <= riffEnd)
        {
            ReadOnlySpan<byte> chunkId = wavBytes.Slice(offset, 4);
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.Slice(offset + 4, 4));
            offset += 8;

            if (chunkSize > (ulong)(riffEnd - offset))
            {
                // Retail Win95/98 sounds.mkf chunks (e.g., chunk 424) can carry odd-length 8-bit 'data'
                // without a pad byte before a trailing metadata chunk ('LIST'/'INFO'), shifting the
                // trailing header by 1 byte. Once both required 'fmt ' and 'data' chunks are decoded,
                // stop scanning trailing metadata rather than rejecting valid PCM audio.
                if (hasFmt && hasData && !chunkId.SequenceEqual("fmt "u8) && !chunkId.SequenceEqual("data"u8))
                    break;
                throw new InvalidDataException($"WAV chunk '{FormatChunkId(chunkId)}' extends beyond end of RIFF payload.");
            }

            ReadOnlySpan<byte> payload = wavBytes.Slice(offset, (int)chunkSize);

            if (chunkId.SequenceEqual("fmt "u8))
            {
                if (payload.Length < 16)
                    throw new InvalidDataException("WAV 'fmt ' chunk is truncated (requires at least 16 bytes).");

                ushort audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(payload[0..2]);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..4]);
                uint rawSampleRate = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..8]);
                ushort blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(payload[12..14]);
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(payload[14..16]);

                if (audioFormat != FormatPcm)
                    throw new InvalidDataException($"Unsupported WAV audio format {audioFormat} (expected PCM = 1).");
                if (channels != 1)
                    throw new InvalidDataException($"Unsupported WAV channel count {channels} (expected mono = 1).");
                if (rawSampleRate == 0 || rawSampleRate > int.MaxValue / 2)
                    throw new InvalidDataException($"Invalid WAV sample rate {rawSampleRate}.");
                if (bitsPerSample is not (8 or 16))
                    throw new InvalidDataException($"Unsupported WAV bit depth {bitsPerSample} (expected 8 or 16).");

                ushort expectedBlockAlign = (ushort)(bitsPerSample / 8);
                if (blockAlign != expectedBlockAlign)
                    throw new InvalidDataException($"WAV blockAlign {blockAlign} does not match mono {bitsPerSample}-bit PCM ({expectedBlockAlign}).");

                sampleRate = (int)rawSampleRate;
                hasFmt = true;
            }
            else if (chunkId.SequenceEqual("data"u8))
            {
                dataPayload = payload;
                hasData = true;
            }

            // RIFF sub-chunks are padded to even byte boundaries.
            long advance = (long)chunkSize + (chunkSize & 1u);
            if (offset + advance > riffEnd)
                break;
            offset += (int)advance;
        }

        if (!hasFmt)
            throw new InvalidDataException("WAV is missing required 'fmt ' chunk.");
        if (!hasData)
            throw new InvalidDataException("WAV is missing required 'data' chunk.");

        short[] samples;
        if (bitsPerSample == 16)
        {
            if ((dataPayload.Length & 1) != 0)
                throw new InvalidDataException("WAV 16-bit PCM 'data' chunk length must be even.");
            int count = dataPayload.Length / 2;
            samples = new short[count];
            for (int i = 0; i < count; i++)
                samples[i] = BinaryPrimitives.ReadInt16LittleEndian(dataPayload.Slice(i * 2, 2));
        }
        else
        {
            // Lossless upgrade from 8-bit unsigned PCM [0..255] (center 128) to 16-bit signed PCM [-32768..32512].
            samples = new short[dataPayload.Length];
            for (int i = 0; i < dataPayload.Length; i++)
                samples[i] = (short)((dataPayload[i] - 128) << 8);
        }

        return new DecodedWavPcm(sampleRate, bitsPerSample, channels, samples);
    }

    public static byte[] EncodeMono16Bit(ReadOnlySpan<short> samples, int sampleRate)
    {
        if (sampleRate <= 0 || sampleRate > int.MaxValue / 2)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");

        int dataBytes = checked(samples.Length * 2);
        byte[] output = new byte[checked(CanonicalHeaderBytes + dataBytes)];

        "RIFF"u8.CopyTo(output.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4, 4), 36 + dataBytes);
        "WAVE"u8.CopyTo(output.AsSpan(8, 4));
        "fmt "u8.CopyTo(output.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(20, 2), FormatPcm);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(22, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(28, 4), checked(sampleRate * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(34, 2), 16);
        "data"u8.CopyTo(output.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(40, 4), dataBytes);

        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(CanonicalHeaderBytes + i * 2, 2), samples[i]);

        return output;
    }

    private static string FormatChunkId(ReadOnlySpan<byte> id)
    {
        Span<char> chars = stackalloc char[4];
        for (int i = 0; i < 4; i++)
            chars[i] = id[i] is >= 0x20 and <= 0x7E ? (char)id[i] : '?';
        return new string(chars);
    }
}
