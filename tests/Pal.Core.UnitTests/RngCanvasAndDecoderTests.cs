using Pal.Core.Cutscene;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class RngCanvasAndDecoderTests
{
    [Fact]
    public void Isolated_presentation_returns_pixels_backup_and_revision_to_the_existing_canvas_without_aliasing()
    {
        var owner = new IndexedCanvas64K();
        var isolated = owner.Clone();
        isolated.ApplyRngFrame([0x06, 42, 43, 0]);
        isolated.Backup();
        isolated.ApplyRngFrame([0x02, 0x06, 44, 45, 0x13]);
        Assert.Equal(0, owner.Revision);
        Assert.False(owner.HasBackup);
        owner.CopyFrom(isolated);
        Assert.Equal(2, owner.Revision);
        Assert.True(owner.HasBackup);
        Assert.Equal(new byte[] { 42, 43, 44, 45 }, owner.Pixels[..4].ToArray());
        Assert.Equal(new byte[] { 42, 43, 0, 0 }, owner.BackupPixels[..4].ToArray());
        isolated.Clear(9);
        isolated.Backup();
        Assert.True(owner.Restore());
        Assert.Equal(3, owner.Revision);
        Assert.Equal(new byte[] { 42, 43, 0, 0 }, owner.Pixels[..4].ToArray());
        var empty = new IndexedCanvas64K();
        owner.CopyFrom(empty);
        Assert.False(owner.HasBackup);
        Assert.Equal(0, owner.Revision);
        Assert.False(owner.Restore());
    }

    [Fact]
    public void Decoder_handles_all_skip_literal_rle_and_end_bytecodes()
    {
        var canvas = new IndexedCanvas64K();
        // Frame 0:
        // - 0x06: literal 1 pair (10, 11) at [0..1]
        // - 0x02: skip 1 pair -> [2..3] stay 0
        // - 0x07: literal 2 pairs (12, 13, 14, 15) at [4..7]
        // - 0x03, 0x01: skip (1+1)*2 = 4 pixels -> [8..11] stay 0
        // - 0x0A: literal 5 pairs (20..29) at [12..21]
        // - 0x0D: repeat (30, 31) x 2 at [22..25]
        // - 0x10: repeat (40, 41) x 5 at [26..35]
        // - 0x11, 0x02, 50, 51: repeat (50, 51) x 3 at [36..41]
        // - 0x0B, 0x01, 60, 61, 62, 63: literal 2 pairs at [42..45]
        // - 0x04, 0x02, 0x00: skip (2+1)*2 = 6 pixels -> [46..51] stay 0
        // - 0x0C, 0x00, 0x00, 70, 71: literal 1 pair at [52..53]
        // - 0x12, 0x01, 0x00, 80, 81: repeat (80, 81) x 2 at [54..57]
        // - 0x13: end (trailing 0x06 99 99 must be ignored)
        byte[] frame0 =
        [
            0x06, 10, 11,
            0x02,
            0x07, 12, 13, 14, 15,
            0x03, 0x01,
            0x0A, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29,
            0x0D, 30, 31,
            0x10, 40, 41,
            0x11, 0x02, 50, 51,
            0x0B, 0x01, 60, 61, 62, 63,
            0x04, 0x02, 0x00,
            0x0C, 0x00, 0x00, 70, 71,
            0x12, 0x01, 0x00, 80, 81,
            0x13,
            0x06, 99, 99
        ];

        canvas.ApplyRngFrame(frame0);

        ReadOnlySpan<byte> px = canvas.Pixels;
        Assert.Equal(64000, px.Length);
        Assert.Equal(new byte[] { 10, 11, 0, 0, 12, 13, 14, 15, 0, 0, 0, 0 }, px[..12].ToArray());
        Assert.Equal(new byte[] { 20, 21, 22, 23, 24, 25, 26, 27, 28, 29 }, px.Slice(12, 10).ToArray());
        Assert.Equal(new byte[] { 30, 31, 30, 31 }, px.Slice(22, 4).ToArray());
        Assert.Equal(new byte[] { 40, 41, 40, 41, 40, 41, 40, 41, 40, 41 }, px.Slice(26, 10).ToArray());
        Assert.Equal(new byte[] { 50, 51, 50, 51, 50, 51 }, px.Slice(36, 6).ToArray());
        Assert.Equal(new byte[] { 60, 61, 62, 63, 0, 0, 0, 0, 0, 0, 70, 71, 80, 81, 80, 81, 0, 0 }, px.Slice(42, 18).ToArray());
    }

    [Fact]
    public void Canvas_accumulates_differential_frames_and_supports_backup_restore()
    {
        var canvas = new IndexedCanvas64K();
        canvas.ApplyRngFrame([0x07, 1, 2, 3, 4, 0x00]); // [0..3] = 1,2,3,4
        Assert.Equal(1, canvas.Revision);

        canvas.Backup();
        Assert.True(canvas.HasBackup);

        // Overwrite [0..1] while skipping [2..3]
        canvas.ApplyRngFrame([0x06, 9, 8, 0x00]);
        Assert.Equal(new byte[] { 9, 8, 3, 4 }, canvas.Pixels[..4].ToArray());

        // Restore brings back [1, 2, 3, 4]
        Assert.True(canvas.Restore());
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, canvas.Pixels[..4].ToArray());

        // Subsequent differential overlay skips [0..1] and updates [2..3]
        canvas.ApplyRngFrame([0x02, 0x06, 7, 6, 0x00]);
        Assert.Equal(new byte[] { 1, 2, 7, 6 }, canvas.Pixels[..4].ToArray());
    }

    [Fact]
    public void Canvas_supports_fbp_blit_interleaved_blend_and_scroll()
    {
        var canvas = new IndexedCanvas64K();
        byte[] targetFbp = new byte[IndexedCanvas64K.ByteLength];
        Array.Fill(targetFbp, (byte)0x25); // high nibble 0x20, low nibble 5

        canvas.Backup();
        // Run all 16 passes x 6 phases of PAL_ShowFBP interleaved low-nibble blend
        int[] phases = [0, 3, 1, 5, 2, 4];
        for (int pass = 0; pass < 16; pass++)
        {
            foreach (int phase in phases)
                canvas.BlendFbpInterleavedStep(targetFbp, pass, phase);
        }
        Assert.Equal((byte)0x25, canvas.Pixels[0]);
        Assert.Equal((byte)0x25, canvas.Pixels[^1]);

        // Scroll FBP halfway down (lineOffset = 100): top 100 rows from targetFbp[100..200], bottom 100 rows from backup[0..100]
        byte[] fbpA = new byte[IndexedCanvas64K.ByteLength];
        byte[] fbpB = new byte[IndexedCanvas64K.ByteLength];
        Array.Fill(fbpA, (byte)0x11);
        Array.Fill(fbpB, (byte)0x22);
        canvas.BlitFbp(fbpA);
        canvas.Backup();
        canvas.ScrollFbpStep(fbpB, lineOffset: 100, scrollDown: true);
        Assert.Equal((byte)0x22, canvas.Pixels[0]);
        Assert.Equal((byte)0x22, canvas.Pixels[99 * 320]);
        Assert.Equal((byte)0x11, canvas.Pixels[100 * 320]);
        Assert.Equal((byte)0x11, canvas.Pixels[^1]);
    }

    [Fact]
    public void RngPlaybackSpec_normalizes_zero_end_and_zero_speed_and_is_non_skippable()
    {
        var spec = RngPlaybackSpec.FromScriptOperands(rngId: 3, startFrame: 0, endFrameOperand: 0, speedOperand: 0);
        Assert.Equal(3, spec.RngId);
        Assert.Equal(0, spec.StartFrame);
        Assert.Equal(-1, spec.EndFrame);
        Assert.Equal(16, spec.SpeedFps);
        Assert.False(spec.IsSkippable);

        var bounded = RngPlaybackSpec.FromScriptOperands(rngId: 2, startFrame: 10, endFrameOperand: 20, speedOperand: 8);
        Assert.Equal(20, bounded.EndFrame);
        Assert.Equal(8, bounded.SpeedFps);
        Assert.False(bounded.IsSkippable);
    }

    [Fact]
    public void RngPlaybackSession_steps_frames_deterministically_with_explicit_time()
    {
        var canvas = new IndexedCanvas64K();
        ReadOnlyMemory<byte>[] frames =
        [
            new byte[] { 0x06, 1, 2, 0x00 },
            new byte[] { 0x02, 0x06, 3, 4, 0x00 },
            new byte[] { 0x03, 0x01, 0x06, 5, 6, 0x00 }
        ];
        // 10 FPS -> 100 ms per frame; end=0 -> play all 3 frames
        var spec = RngPlaybackSpec.FromScriptOperands(rngId: 0, startFrame: 0, endFrameOperand: 0, speedOperand: 10);
        var session = new RngPlaybackSession(spec, frames, canvas, needToFadeIn: true);

        // Initial frame 0 renders on first Advance(0) or Advance(delta)
        var step0 = session.Advance(0);
        Assert.Equal(1, step0.FramesRendered);
        Assert.True(step0.FadeInRequested);
        Assert.False(step0.Completed);
        Assert.Equal(new byte[] { 1, 2, 0, 0, 0, 0 }, canvas.Pixels[..6].ToArray());

        // 50 ms not enough for frame 1
        var stepHalf = session.Advance(50);
        Assert.Equal(0, stepHalf.FramesRendered);
        Assert.False(stepHalf.Completed);

        // +50 ms -> frame 1 renders
        var step1 = session.Advance(50);
        Assert.Equal(1, step1.FramesRendered);
        Assert.False(step1.FadeInRequested);
        Assert.False(step1.Completed);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 0, 0 }, canvas.Pixels[..6].ToArray());

        // +100 ms -> frame 2 renders and completes
        var step2 = session.Advance(100);
        Assert.Equal(1, step2.FramesRendered);
        Assert.True(step2.Completed);
        Assert.True(session.IsCompleted);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, canvas.Pixels[..6].ToArray());
    }
}
