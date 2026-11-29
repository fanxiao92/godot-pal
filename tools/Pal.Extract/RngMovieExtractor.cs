using System.Buffers.Binary;

namespace Pal.Extract;

/// <summary>One unpacked RNG movie containing raw YJ2-decompressed differential frame bytecodes
/// (never expanded into RGBA frames).</summary>
public sealed record ExtractedRngMovie(IReadOnlyList<byte[]> Frames)
{
    public long TotalBytecodeBytes => Frames.Sum(frame => (long)frame.Length);
}

/// <summary>
/// Unpacks one RNG.MKF outer chunk (nested inner MKF -> Windows YJ2 decompress -> raw differential
/// frame bytecodes) and serializes/deserializes the compact PRNG v1 binary format for downstream
/// Godot native resource packing (#314).
/// </summary>
public static class RngMovieExtractor
{
    public const int MaximumFrameBytes = 65536;
    public const int MaximumFrameCount = 8192;
    private const ushort FormatVersion = 1;
    private static readonly byte[] Magic = [(byte)'P', (byte)'R', (byte)'N', (byte)'G'];

    /// <exception cref="InvalidDataException">Outer chunk is not a valid nested MKF of Windows YJ2 frames.</exception>
    public static ExtractedRngMovie UnpackMovie(ReadOnlySpan<byte> outerChunk)
    {
        if (outerChunk.Length < 4)
            throw new InvalidDataException("RNG inner MKF header is truncated (requires 4 bytes).");

        uint firstOffset = BinaryPrimitives.ReadUInt32LittleEndian(outerChunk[..4]);
        if (firstOffset < 4)
            throw new InvalidDataException("RNG inner MKF offset table must contain at least one DWORD.");
        if (firstOffset % 4 != 0)
            throw new InvalidDataException("RNG inner MKF offset table is not DWORD-aligned.");
        if (firstOffset > outerChunk.Length)
            throw new InvalidDataException("RNG inner MKF offset table extends beyond outer chunk length.");

        int frameCount = (int)(firstOffset / 4 - 1);
        if (frameCount > MaximumFrameCount)
            throw new InvalidDataException($"RNG inner MKF frame count {frameCount} exceeds maximum {MaximumFrameCount}.");

        var frames = new byte[frameCount][];
        uint previous = firstOffset;
        for (int index = 0; index < frameCount; index++)
        {
            uint next = BinaryPrimitives.ReadUInt32LittleEndian(outerChunk.Slice((index + 1) * 4, 4));
            if (next < previous)
                throw new InvalidDataException($"RNG inner MKF frame {index}: offsets are not ordered.");
            if (next > outerChunk.Length)
                throw new InvalidDataException($"RNG inner MKF frame {index}: offset extends beyond outer chunk length.");

            uint subLength = next - previous;
            if (subLength == 0)
            {
                frames[index] = [];
            }
            else
            {
                if (subLength > MaximumFrameBytes)
                    throw new InvalidDataException($"RNG inner MKF frame {index}: compressed size {subLength} exceeds limit.");
                byte[] compressed = outerChunk.Slice((int)previous, (int)subLength).ToArray();
                frames[index] = Yj2Decoder.Decode(compressed, MaximumFrameBytes);
            }

            previous = next;
        }

        return new ExtractedRngMovie(frames);
    }

    /// <summary>Serializes an unpacked RNG movie to compact PRNG v1 binary (raw differential frame bytecodes).</summary>
    public static byte[] SerializeMovie(ExtractedRngMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);
        int frameCount = movie.Frames.Count;
        long totalPayload = movie.TotalBytecodeBytes;
        int totalBytes = checked(12 + frameCount * 4 + (int)totalPayload);
        byte[] output = new byte[totalBytes];

        Magic.CopyTo(output, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4, 2), FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), (uint)frameCount);

        int tablePos = 12;
        int dataPos = 12 + frameCount * 4;
        for (int i = 0; i < frameCount; i++)
        {
            byte[] frame = movie.Frames[i];
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(tablePos, 4), (uint)frame.Length);
            tablePos += 4;
            if (frame.Length > 0)
            {
                frame.CopyTo(output, dataPos);
                dataPos += frame.Length;
            }
        }

        return output;
    }

    /// <summary>Deserializes a PRNG v1 binary back into raw differential frame bytecodes.</summary>
    public static ExtractedRngMovie DeserializeMovie(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
            throw new InvalidDataException("PRNG binary is truncated (requires 12-byte header).");
        if (!data[..4].SequenceEqual(Magic))
            throw new InvalidDataException("PRNG binary magic mismatch.");
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2));
        if (version != FormatVersion)
            throw new InvalidDataException($"Unsupported PRNG binary version {version}.");

        uint frameCountU32 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8, 4));
        if (frameCountU32 > MaximumFrameCount)
            throw new InvalidDataException($"PRNG frame count {frameCountU32} exceeds limit.");
        int frameCount = (int)frameCountU32;

        int headerAndTableBytes = checked(12 + frameCount * 4);
        if (data.Length < headerAndTableBytes)
            throw new InvalidDataException("PRNG frame length table is truncated.");

        var frames = new byte[frameCount][];
        int dataPos = headerAndTableBytes;
        for (int i = 0; i < frameCount; i++)
        {
            uint lenU32 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12 + i * 4, 4));
            if (lenU32 > MaximumFrameBytes || dataPos + (long)lenU32 > data.Length)
                throw new InvalidDataException($"PRNG frame {i} length {lenU32} exceeds binary bounds.");
            int len = (int)lenU32;
            frames[i] = len == 0 ? [] : data.Slice(dataPos, len).ToArray();
            dataPos += len;
        }

        if (dataPos != data.Length)
            throw new InvalidDataException("PRNG binary contains unexpected trailing bytes.");

        return new ExtractedRngMovie(frames);
    }
}
