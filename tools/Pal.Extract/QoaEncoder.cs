using System;
using System.Buffers.Binary;
using static Pal.Core.Audio.QoaContainer;

namespace Pal.Extract;

/// <summary>Deterministic integer encoder for mono 16-bit QOA sound effects.</summary>
#if TOOLS
internal static class QoaEncoder // Editor-only source link; do not export a second public type.
#else
public static class QoaEncoder
#endif
{
    private static readonly int[] QuantTab =
    [
        7, 7, 7, 5, 5, 3, 3, 1, 0, 0, 2, 2, 4, 4, 6, 6, 6,
    ];

    private static readonly int[] ReciprocalTab =
    [
        65536, 9363, 3121, 1457, 781, 475, 311, 216,
        156, 117, 90, 71, 57, 47, 39, 32,
    ];

    private static readonly int[,] DequantTab =
    {
        {    1,    -1,    3,    -3,    5,    -5,     7,     -7 },
        {    5,    -5,   18,   -18,   32,   -32,    49,    -49 },
        {   16,   -16,   53,   -53,   95,   -95,   147,   -147 },
        {   34,   -34,  113,  -113,  203,  -203,   315,   -315 },
        {   63,   -63,  210,  -210,  378,  -378,   588,   -588 },
        {  104,  -104,  345,  -345,  621,  -621,   966,   -966 },
        {  158,  -158,  528,  -528,  950,  -950,  1477,  -1477 },
        {  228,  -228,  760,  -760, 1368, -1368,  2128,  -2128 },
        {  316,  -316, 1053, -1053, 1895, -1895,  2947,  -2947 },
        {  422,  -422, 1405, -1405, 2529, -2529,  3934,  -3934 },
        {  548,  -548, 1828, -1828, 3290, -3290,  5117,  -5117 },
        {  696,  -696, 2320, -2320, 4176, -4176,  6496,  -6496 },
        {  868,  -868, 2893, -2893, 5207, -5207,  8099,  -8099 },
        { 1064, -1064, 3548, -3548, 6386, -6386,  9933,  -9933 },
        { 1286, -1286, 4288, -4288, 7718, -7718, 12005, -12005 },
        { 1536, -1536, 5120, -5120, 9216, -9216, 14336, -14336 },
    };

    /// <summary>Encodes 16-bit little-endian mono PCM bytes into a complete `.qoa` container.</summary>
    public static byte[] EncodeMono16Pcm(ReadOnlySpan<byte> pcmS16Le, int sampleRate)
    {
        if ((pcmS16Le.Length & 1) != 0)
            throw new ArgumentException("16-bit PCM byte length must be even.", nameof(pcmS16Le));

        int sampleCount = pcmS16Le.Length / 2;
        short[] samples = new short[sampleCount];
        for (int i = 0; i < sampleCount; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcmS16Le.Slice(i * 2, 2));

        return EncodeMono16(samples, sampleRate);
    }

    /// <summary>Encodes 16-bit mono PCM samples into a complete, deterministic `.qoa` container.</summary>
    public static byte[] EncodeMono16(ReadOnlySpan<short> samples, int sampleRate)
    {
        if (samples.Length <= 0)
            throw new ArgumentOutOfRangeException(nameof(samples), "QOA requires at least one sample.");
        if (sampleRate <= 0 || sampleRate > MaxSampleRate)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), $"Sample rate must be in [1..{MaxSampleRate}].");

        int totalSamples = samples.Length;
        byte[] output = new byte[ComputeMonoEncodedByteLength(totalSamples)];
        Span<byte> dst = output;

        // 8-byte file header: magic ("qoaf") + total samples per channel
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(0, 4), Magic);
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(4, 4), (uint)totalSamples);
        int pos = FileHeaderBytes;

        // Standard QOA initial LMS weights: { 0, 0, -8192, 16384 }
        LmsState lms = new(0, 0, 0, 0, 0, 0, -(1 << 13), 1 << 14);
        int prevScaleFactor = 0;

        for (int frameStart = 0; frameStart < totalSamples;)
        {
            int frameLen = Math.Min(FrameLength, totalSamples - frameStart);
            int slices = (frameLen + SliceLength - 1) / SliceLength;
            int frameSize = FrameHeaderBytes + LmsStateBytesPerChannel + slices * 8;

            // 8-byte frame header
            ulong frameHeader = ((ulong)1 << 56)
                | ((ulong)(uint)sampleRate << 32)
                | ((ulong)(ushort)frameLen << 16)
                | (ushort)frameSize;
            BinaryPrimitives.WriteUInt64BigEndian(dst.Slice(pos, 8), frameHeader);
            pos += FrameHeaderBytes;

            // Clamp and write 16-byte LMS state so encoder & decoder share exact frame-start state
            lms.ClampToInt16();
            BinaryPrimitives.WriteInt16BigEndian(dst.Slice(pos + 0, 2), (short)lms.H0);
            BinaryPrimitives.WriteInt16BigEndian(dst.Slice(pos + 2, 2), (short)lms.H1);
            BinaryPrimitives.WriteInt16BigEndian(dst.Slice(pos + 4, 2), (short)lms.H2);
            BinaryPrimitives.WriteInt16BigEndian(dst.Slice(pos + 6, 2), (short)lms.H3);
            BinaryPrimitives.WriteInt16BigEndian(dst.Slice(pos + 8, 2), (short)lms.W0);
            BinaryPrimitives.WriteInt16BigEndian(dst.Slice(pos + 10, 2), (short)lms.W1);
            BinaryPrimitives.WriteInt16BigEndian(dst.Slice(pos + 12, 2), (short)lms.W2);
            BinaryPrimitives.WriteInt16BigEndian(dst.Slice(pos + 14, 2), (short)lms.W3);
            pos += LmsStateBytesPerChannel;

            ReadOnlySpan<short> frameSamples = samples.Slice(frameStart, frameLen);
            frameStart += frameLen;
            for (int sliceStart = 0; sliceStart < frameLen; sliceStart += SliceLength)
            {
                int sliceLen = Math.Min(SliceLength, frameLen - sliceStart);
                int sliceEnd = sliceStart + sliceLen;

                ulong bestRank = ulong.MaxValue;
                ulong bestSlice = 0;
                LmsState bestLms = lms;
                int bestScaleFactor = prevScaleFactor;

                for (int sfi = 0; sfi < 16; sfi++)
                {
                    int sf = (sfi + prevScaleFactor) & 15;
                    LmsState candidateLms = lms;
                    ulong slice = (ulong)sf;
                    ulong currentRank = 0;

                    for (int si = sliceStart; si < sliceEnd; si++)
                    {
                        int sample = frameSamples[si];
                        int predicted = candidateLms.Predict();
                        int residual = sample - predicted;
                        int scaled = QoaDiv(residual, sf);
                        int clamped = Math.Clamp(scaled, -8, 8);
                        int quantized = QuantTab[clamped + 8];
                        int dequantized = DequantTab[sf, quantized];
                        int reconstructed = Math.Clamp(predicted + dequantized, short.MinValue, short.MaxValue);

                        long weightsPenalty = (((long)candidateLms.W0 * candidateLms.W0
                            + (long)candidateLms.W1 * candidateLms.W1
                            + (long)candidateLms.W2 * candidateLms.W2
                            + (long)candidateLms.W3 * candidateLms.W3) >> 18) - 0x8FF;
                        if (weightsPenalty < 0)
                            weightsPenalty = 0;

                        long err = sample - reconstructed;
                        ulong errSq = (ulong)(err * err);
                        currentRank += errSq + (ulong)(weightsPenalty * weightsPenalty);
                        if (currentRank > bestRank)
                            break;

                        candidateLms.Update(reconstructed, dequantized);
                        slice = (slice << 3) | (uint)quantized;
                    }

                    if (currentRank < bestRank)
                    {
                        bestRank = currentRank;
                        bestSlice = slice;
                        bestLms = candidateLms;
                        bestScaleFactor = sf;
                    }
                }

                prevScaleFactor = bestScaleFactor;
                lms = bestLms;

                int pad = SliceLength - sliceLen;
                if (pad > 0)
                    bestSlice <<= pad * 3;

                BinaryPrimitives.WriteUInt64BigEndian(dst.Slice(pos, 8), bestSlice);
                pos += 8;
            }
        }

        return output;
    }

    private static int QoaDiv(int v, int scaleFactor)
    {
        long reciprocal = ReciprocalTab[scaleFactor];
        int n = (int)((v * reciprocal + (1L << 15)) >> 16);
        n += (v > 0 ? 1 : 0) - (v < 0 ? 1 : 0) - ((n > 0 ? 1 : 0) - (n < 0 ? 1 : 0));
        return n;
    }

    private struct LmsState(int h0, int h1, int h2, int h3, int w0, int w1, int w2, int w3)
    {
        public int H0 = h0;
        public int H1 = h1;
        public int H2 = h2;
        public int H3 = h3;
        public int W0 = w0;
        public int W1 = w1;
        public int W2 = w2;
        public int W3 = w3;

        public readonly int Predict() => (W0 * H0 + W1 * H1 + W2 * H2 + W3 * H3) >> 13;

        public void Update(int sample, int residual)
        {
            int delta = residual >> 4;
            W0 += H0 < 0 ? -delta : delta;
            W1 += H1 < 0 ? -delta : delta;
            W2 += H2 < 0 ? -delta : delta;
            W3 += H3 < 0 ? -delta : delta;

            H0 = H1;
            H1 = H2;
            H2 = H3;
            H3 = sample;
        }

        public void ClampToInt16()
        {
            H0 = Math.Clamp(H0, short.MinValue, short.MaxValue);
            H1 = Math.Clamp(H1, short.MinValue, short.MaxValue);
            H2 = Math.Clamp(H2, short.MinValue, short.MaxValue);
            H3 = Math.Clamp(H3, short.MinValue, short.MaxValue);
            W0 = Math.Clamp(W0, short.MinValue, short.MaxValue);
            W1 = Math.Clamp(W1, short.MinValue, short.MaxValue);
            W2 = Math.Clamp(W2, short.MinValue, short.MaxValue);
            W3 = Math.Clamp(W3, short.MinValue, short.MaxValue);
        }
    }
}
