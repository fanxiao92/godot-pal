using System.Buffers.Binary;

namespace Pal.Core.Audio;

/// <summary>Static mono QOA framing shared by the offline encoder and native stream validation.</summary>
public static class QoaContainer
{
    public const uint Magic = 0x716F6166u; // "qoaf"
    public const int FileHeaderBytes = 8;
    public const int FrameHeaderBytes = 8;
    public const int LmsStateBytesPerChannel = 16;
    public const int SliceLength = 20;
    public const int FrameLength = 256 * SliceLength;
    public const int MaxSampleRate = 0xFFFFFF;

    public static (int SliceCount, int ByteLength) ComputeMonoFrameLayout(int sampleCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleCount, FrameLength);
        int slices = (sampleCount + SliceLength - 1) / SliceLength;
        return (slices, FrameHeaderBytes + LmsStateBytesPerChannel + slices * sizeof(ulong));
    }

    public static int ComputeMonoEncodedByteLength(int sampleCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleCount);
        int precedingFrames = (sampleCount - 1) / FrameLength;
        int lastFrameSamples = sampleCount - precedingFrames * FrameLength;
        return checked(FileHeaderBytes + precedingFrames * ComputeMonoFrameLayout(FrameLength).ByteLength
            + ComputeMonoFrameLayout(lastFrameSamples).ByteLength);
    }

    public static void ValidateMonoContainer(ReadOnlySpan<byte> data, int expectedSampleRate, int expectedSampleCount)
    {
        if (expectedSampleRate is <= 0 or > MaxSampleRate || expectedSampleCount <= 0)
            throw new InvalidDataException($"Invalid QOA metadata: {expectedSampleRate} Hz, {expectedSampleCount} samples.");
        if (data.Length != ComputeMonoEncodedByteLength(expectedSampleCount))
            throw new InvalidDataException($"QOA payload length mismatch for {expectedSampleCount} samples.");
        if (BinaryPrimitives.ReadUInt32BigEndian(data) != Magic)
            throw new InvalidDataException("Invalid QOA magic.");
        if (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != expectedSampleCount)
            throw new InvalidDataException("QOA sample count mismatch.");

        // Godot seeks by fixed-size frames. Only the last frame may be short.
        data = data[FileHeaderBytes..];
        for (int remaining = expectedSampleCount; remaining > 0; remaining -= FrameLength)
        {
            int samples = Math.Min(remaining, FrameLength);
            (int slices, int size) = ComputeMonoFrameLayout(samples);
            if (data[0] != 1)
                throw new InvalidDataException("QOA frame must be mono.");
            if ((BinaryPrimitives.ReadUInt32BigEndian(data) & MaxSampleRate) != expectedSampleRate)
                throw new InvalidDataException("QOA frame sample rate mismatch.");
            if (BinaryPrimitives.ReadUInt16BigEndian(data[4..]) != samples)
                throw new InvalidDataException("QOA frame sample count mismatch.");
            if (BinaryPrimitives.ReadUInt16BigEndian(data[6..]) != size)
                throw new InvalidDataException("QOA frame size mismatch.");

            int paddingBits = (slices * SliceLength - samples) * 3;
            if (paddingBits != 0)
            {
                ulong lastSlice = BinaryPrimitives.ReadUInt64BigEndian(data[(size - 8)..]);
                if ((lastSlice & ((1UL << paddingBits) - 1)) != 0)
                    throw new InvalidDataException("Nonzero QOA slice padding.");
            }
            data = data[size..];
        }
    }
}
