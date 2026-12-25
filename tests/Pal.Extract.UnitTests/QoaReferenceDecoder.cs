using System.Buffers.Binary;
using Xunit;

namespace Pal.Extract.UnitTests;

// Decode from the wire specification, without the production framing, LMS or quantization tables.
internal static class QoaReferenceDecoder
{
    public static short[] DecodeMono16(ReadOnlySpan<byte> data, int sampleRate, int sampleCount)
    {
        Assert.True(data[..4].SequenceEqual("qoaf"u8));
        Assert.Equal((uint)sampleCount, BinaryPrimitives.ReadUInt32BigEndian(data[4..]));
        data = data[8..];
        var pcm = new short[sampleCount];
        int[] history = new int[4], weights = new int[4];
        int written = 0;
        while (written < sampleCount)
        {
            Assert.Equal(1, data[0]);
            Assert.Equal(sampleRate, data[1] << 16 | data[2] << 8 | data[3]);
            int count = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
            int size = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
            Assert.Equal(Math.Min(5120, sampleCount - written), count);
            Assert.Equal(24 + 8 * ((count + 19) / 20), size);
            for (int i = 0; i < 4; i++)
            {
                history[i] = BinaryPrimitives.ReadInt16BigEndian(data[(8 + i * 2)..]);
                weights[i] = BinaryPrimitives.ReadInt16BigEndian(data[(16 + i * 2)..]);
            }

            int end = written + count;
            for (int offset = 24; offset < size; offset += 8)
            {
                ulong slice = BinaryPrimitives.ReadUInt64BigEndian(data[offset..]);
                int scale = (int)Math.Round(Math.Pow(1 + (slice >> 60), 2.75));
                slice <<= 4;
                for (int i = 0; i < 20 && written < end; i++, slice <<= 3)
                {
                    int code = (int)(slice >> 61);
                    int quarters = (code / 2) switch { 0 => 3, 1 => 10, 2 => 18, _ => 28 };
                    int magnitude = (scale * quarters + 2) / 4;
                    int residual = (code & 1) == 0 ? magnitude : -magnitude;
                    int dot = 0;
                    for (int tap = 0; tap < 4; tap++)
                    {
                        dot += history[tap] * weights[tap];
                        weights[tap] += history[tap] < 0 ? -(residual >> 4) : residual >> 4;
                    }
                    short sample = (short)Math.Clamp((dot >> 13) + residual, short.MinValue, short.MaxValue);
                    Array.Copy(history, 1, history, 0, 3);
                    history[3] = sample;
                    pcm[written++] = sample;
                }
                Assert.Equal(0UL, slice);
            }
            data = data[size..];
        }
        Assert.True(data.IsEmpty);
        return pcm;
    }
}
