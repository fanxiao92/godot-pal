namespace Pal.Core.Cutscene;

/// <summary>
/// Pure .NET decoder for PAL RNG differential frame bytecodes (reference/sdlpal/rngplay.c PAL_RNGBlitToSurface).
/// Operates in 2-pixel pairs on a 320x200 (64,000-byte) 8-bit indexed canvas.
/// </summary>
public static class RngBytecodeDecoder
{
    public static void ApplyFrame(ReadOnlySpan<byte> bytecode, Span<byte> canvas)
    {
        if (canvas.Length != IndexedCanvas64K.ByteLength)
            throw new ArgumentException($"Canvas must be exactly {IndexedCanvas64K.ByteLength} bytes.", nameof(canvas));

        int ptr = 0;
        int dstPtr = 0;
        int length = bytecode.Length;

        while (ptr < length)
        {
            byte op = bytecode[ptr++];
            switch (op)
            {
                case 0x00:
                case 0x13:
                    return;

                case 0x02:
                    dstPtr += 2;
                    break;

                case 0x03:
                {
                    if (ptr >= length) throw new InvalidDataException("Truncated RNG 0x03 skip count.");
                    dstPtr += (bytecode[ptr++] + 1) * 2;
                    break;
                }

                case 0x04:
                {
                    if (ptr + 1 >= length) throw new InvalidDataException("Truncated RNG 0x04 skip count.");
                    ushort count = (ushort)(bytecode[ptr] | (bytecode[ptr + 1] << 8));
                    ptr += 2;
                    dstPtr += (count + 1) * 2;
                    break;
                }

                case 0x06:
                case 0x07:
                case 0x08:
                case 0x09:
                case 0x0A:
                {
                    int pairs = op - 0x05;
                    CopyLiteralPairs(bytecode, ref ptr, canvas, ref dstPtr, pairs);
                    break;
                }

                case 0x0B:
                {
                    if (ptr >= length) throw new InvalidDataException("Truncated RNG 0x0B literal count.");
                    int pairs = bytecode[ptr++] + 1;
                    CopyLiteralPairs(bytecode, ref ptr, canvas, ref dstPtr, pairs);
                    break;
                }

                case 0x0C:
                {
                    if (ptr + 1 >= length) throw new InvalidDataException("Truncated RNG 0x0C literal count.");
                    int pairs = (bytecode[ptr] | (bytecode[ptr + 1] << 8)) + 1;
                    ptr += 2;
                    CopyLiteralPairs(bytecode, ref ptr, canvas, ref dstPtr, pairs);
                    break;
                }

                case 0x0D:
                case 0x0E:
                case 0x0F:
                case 0x10:
                {
                    int repeats = op - 0x0B;
                    RepeatPair(bytecode, ref ptr, canvas, ref dstPtr, repeats);
                    break;
                }

                case 0x11:
                {
                    if (ptr >= length) throw new InvalidDataException("Truncated RNG 0x11 RLE count.");
                    int repeats = bytecode[ptr++] + 1;
                    RepeatPair(bytecode, ref ptr, canvas, ref dstPtr, repeats);
                    break;
                }

                case 0x12:
                {
                    if (ptr + 1 >= length) throw new InvalidDataException("Truncated RNG 0x12 RLE count.");
                    int repeats = (bytecode[ptr] | (bytecode[ptr + 1] << 8)) + 1;
                    ptr += 2;
                    RepeatPair(bytecode, ref ptr, canvas, ref dstPtr, repeats);
                    break;
                }
            }
        }
    }

    private static void CopyLiteralPairs(ReadOnlySpan<byte> bytecode, ref int ptr, Span<byte> canvas, ref int dstPtr, int pairs)
    {
        int bytes = pairs * 2;
        if (ptr + bytes > bytecode.Length)
            throw new InvalidDataException("Truncated RNG literal pixel payload.");
        if (dstPtr < 0 || dstPtr + bytes > canvas.Length)
            throw new InvalidDataException("RNG literal write exceeds 320x200 canvas bounds.");

        bytecode.Slice(ptr, bytes).CopyTo(canvas.Slice(dstPtr, bytes));
        ptr += bytes;
        dstPtr += bytes;
    }

    private static void RepeatPair(ReadOnlySpan<byte> bytecode, ref int ptr, Span<byte> canvas, ref int dstPtr, int repeats)
    {
        if (ptr + 2 > bytecode.Length)
            throw new InvalidDataException("Truncated RNG RLE pixel pair.");
        int bytes = repeats * 2;
        if (dstPtr < 0 || dstPtr + bytes > canvas.Length)
            throw new InvalidDataException("RNG RLE write exceeds 320x200 canvas bounds.");

        byte p0 = bytecode[ptr++];
        byte p1 = bytecode[ptr++];
        for (int i = 0; i < repeats; i++)
        {
            canvas[dstPtr++] = p0;
            canvas[dstPtr++] = p1;
        }
    }
}

/// <summary>Normalized 0x0037 playRng specification (script.c:1544-1552, rngplay.c:399-407).</summary>
public sealed record RngPlaybackSpec(
    int RngId,
    int StartFrame,
    int EndFrame,
    int SpeedFps,
    bool IsSkippable = false)
{
    public const int DefaultSpeedFps = 16;

    /// <summary>Normalizes raw script operands: end==0 -> -1 (play to end), speed==0 -> 16 FPS, non-skippable.</summary>
    public static RngPlaybackSpec FromScriptOperands(int rngId, int startFrame, int endFrameOperand, int speedOperand) =>
        new(
            RngId: rngId,
            StartFrame: Math.Max(0, startFrame),
            EndFrame: endFrameOperand > 0 ? endFrameOperand : -1,
            SpeedFps: speedOperand > 0 ? speedOperand : DefaultSpeedFps,
            IsSkippable: false);
}

/// <summary>Outcome of advancing an RngPlaybackSession by explicit milliseconds.</summary>
public readonly record struct RngPlaybackStepResult(
    int FramesRendered,
    int LastRenderedFrame,
    bool FadeInRequested,
    bool Completed);

/// <summary>
/// Deterministic explicit-time playback clock for 0x0037 / PAL_RNGPlay.
/// Renders raw differential frame bytecodes onto the shared 64 KB indexed canvas without wall-clock access.
/// </summary>
public sealed class RngPlaybackSession
{
    private readonly IReadOnlyList<ReadOnlyMemory<byte>> frames;
    private readonly IndexedCanvas64K canvas;
    private readonly int exclusiveEndFrame;
    private readonly double frameIntervalMs;
    private double accumulatedMs;
    private int nextFrameIndex;
    private bool hasRenderedAnyFrame;
    private bool pendingFadeIn;

    public RngPlaybackSpec Spec { get; }
    public int ElapsedMs { get; private set; }
    public int LastRenderedFrame { get; private set; } = -1;
    public bool IsCompleted => nextFrameIndex >= exclusiveEndFrame;

    public RngPlaybackSession(
        RngPlaybackSpec spec,
        IReadOnlyList<ReadOnlyMemory<byte>> frames,
        IndexedCanvas64K canvas,
        bool needToFadeIn = false)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(canvas);

        Spec = spec;
        this.frames = frames;
        this.canvas = canvas;
        pendingFadeIn = needToFadeIn;
        nextFrameIndex = Math.Max(0, spec.StartFrame);
        exclusiveEndFrame = spec.EndFrame > 0
            ? Math.Min(frames.Count, spec.EndFrame + 1)
            : frames.Count;
        frameIntervalMs = 1000.0 / Math.Max(1, spec.SpeedFps);
    }

    /// <summary>Advances RNG playback by explicit milliseconds (&gt;= 0). Non-skippable.</summary>
    public RngPlaybackStepResult Advance(int deltaMs)
    {
        if (deltaMs < 0)
            throw new ArgumentOutOfRangeException(nameof(deltaMs), "deltaMs must be non-negative.");
        if (IsCompleted)
            return new RngPlaybackStepResult(0, LastRenderedFrame, false, true);

        ElapsedMs += deltaMs;
        int rendered = 0;
        bool fadeInTriggered = false;

        if (!hasRenderedAnyFrame)
        {
            RenderNextFrame(ref rendered, ref fadeInTriggered);
            if (IsCompleted)
                return new RngPlaybackStepResult(rendered, LastRenderedFrame, fadeInTriggered, true);
        }

        if (deltaMs > 0)
        {
            accumulatedMs += deltaMs;
            while (!IsCompleted && accumulatedMs + 1e-9 >= frameIntervalMs)
            {
                accumulatedMs -= frameIntervalMs;
                RenderNextFrame(ref rendered, ref fadeInTriggered);
            }
        }

        return new RngPlaybackStepResult(rendered, LastRenderedFrame, fadeInTriggered, IsCompleted);
    }

    private void RenderNextFrame(ref int rendered, ref bool fadeInTriggered)
    {
        ReadOnlySpan<byte> bytecode = frames[nextFrameIndex].Span;
        if (!bytecode.IsEmpty)
            canvas.ApplyRngFrame(bytecode);
        LastRenderedFrame = nextFrameIndex;
        nextFrameIndex++;
        hasRenderedAnyFrame = true;
        rendered++;

        if (pendingFadeIn)
        {
            pendingFadeIn = false;
            fadeInTriggered = true;
        }
    }
}
