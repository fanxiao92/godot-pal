using System;
using Pal.Core.Menu;
using Xunit;

namespace Pal.Core.UnitTests;

public class SelectedBlinkClockTests
{
    [Fact]
    public void Initial_state_starts_at_slot_zero_and_palette_index_0xF9()
    {
        var clock = new SelectedBlinkClock();

        Assert.Equal(0, clock.ElapsedMs);
        Assert.Equal(0, clock.CurrentSlot);
        Assert.Equal((byte)0xF9, clock.CurrentPaletteIndex);
        Assert.Equal((byte)0xF9, SelectedBlinkClock.SentinelPaletteIndex);
        Assert.Equal(6, SelectedBlinkClock.SlotCount);
        Assert.Equal(600, SelectedBlinkClock.CycleDurationMs);
        Assert.Equal(100, SelectedBlinkClock.SlotDurationMs);
    }

    [Theory]
    [InlineData(0L, 0, (byte)0xF9)]
    [InlineData(99L, 0, (byte)0xF9)]
    [InlineData(100L, 1, (byte)0xFA)]
    [InlineData(199L, 1, (byte)0xFA)]
    [InlineData(200L, 2, (byte)0xFB)]
    [InlineData(300L, 3, (byte)0xFC)]
    [InlineData(400L, 4, (byte)0xFD)]
    [InlineData(500L, 5, (byte)0xFE)]
    [InlineData(599L, 5, (byte)0xFE)]
    [InlineData(600L, 0, (byte)0xF9)]
    [InlineData(700L, 1, (byte)0xFA)]
    [InlineData(600000000500L, 5, (byte)0xFE)]
    public void ComputeSlot_and_ComputePaletteIndex_follow_exact_600ms_six_color_cycle(
        long elapsedMs, int expectedSlot, byte expectedIndex)
    {
        Assert.Equal(expectedSlot, SelectedBlinkClock.ComputeSlot(elapsedMs));
        Assert.Equal(expectedIndex, SelectedBlinkClock.ComputePaletteIndex(elapsedMs));
    }

    [Fact]
    public void Advance_milliseconds_cycles_deterministically_through_0xF9_to_0xFE_and_wraps()
    {
        var clock = new SelectedBlinkClock();

        Assert.Equal(0, clock.Advance(99));
        Assert.Equal((byte)0xF9, clock.CurrentPaletteIndex);

        Assert.Equal(1, clock.Advance(1));
        Assert.Equal((byte)0xFA, clock.CurrentPaletteIndex);

        Assert.Equal(2, clock.Advance(100));
        Assert.Equal((byte)0xFB, clock.CurrentPaletteIndex);

        Assert.Equal(3, clock.Advance(100));
        Assert.Equal((byte)0xFC, clock.CurrentPaletteIndex);

        Assert.Equal(4, clock.Advance(100));
        Assert.Equal((byte)0xFD, clock.CurrentPaletteIndex);

        Assert.Equal(5, clock.Advance(100));
        Assert.Equal((byte)0xFE, clock.CurrentPaletteIndex);

        Assert.Equal(0, clock.Advance(100));
        Assert.Equal((byte)0xF9, clock.CurrentPaletteIndex);
        Assert.Equal(600, clock.ElapsedMs);
    }

    [Fact]
    public void AdvanceSeconds_preserves_submillisecond_remainder_across_60hz_frames()
    {
        var clock = new SelectedBlinkClock();
        const double frameDelta = 1.0 / 60.0;

        // 5 frames = 83.333ms -> still slot 0
        for (int i = 0; i < 5; i++)
            clock.AdvanceSeconds(frameDelta);
        Assert.Equal(0, clock.CurrentSlot);

        // 6th frame = 100.0ms exact -> slot 1
        Assert.Equal(1, clock.AdvanceSeconds(frameDelta));
        Assert.Equal((byte)0xFA, clock.CurrentPaletteIndex);

        // 30 more frames (total 36 frames = 600.0ms) -> wraps back to slot 0
        for (int i = 0; i < 30; i++)
            clock.AdvanceSeconds(frameDelta);
        Assert.Equal(0, clock.CurrentSlot);
        Assert.Equal(600, clock.ElapsedMs);
    }

    [Fact]
    public void StepSlot_and_Reset_advance_and_restore_deterministically()
    {
        var clock = new SelectedBlinkClock();

        Assert.Equal(1, clock.StepSlot());
        Assert.Equal((byte)0xFA, clock.CurrentPaletteIndex);

        Assert.Equal(5, clock.StepSlot(4));
        Assert.Equal((byte)0xFE, clock.CurrentPaletteIndex);

        Assert.Equal(0, clock.StepSlot());
        Assert.Equal((byte)0xF9, clock.CurrentPaletteIndex);

        clock.Reset();
        Assert.Equal(0, clock.ElapsedMs);
        Assert.Equal(0, clock.CurrentSlot);
        Assert.Equal((byte)0xF9, clock.CurrentPaletteIndex);
    }

    [Fact]
    public void Negative_or_non_finite_inputs_throw_ArgumentOutOfRangeException()
    {
        var clock = new SelectedBlinkClock();

        Assert.Throws<ArgumentOutOfRangeException>(() => SelectedBlinkClock.ComputeSlot(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SelectedBlinkClock.ComputePaletteIndex(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceSeconds(-0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceSeconds(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceSeconds(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.StepSlot(-1));
    }
}
