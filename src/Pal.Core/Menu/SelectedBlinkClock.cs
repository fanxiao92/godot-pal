using System;

namespace Pal.Core.Menu;

/// <summary>Deterministic explicit-time clock for the classic PAL 6-color selected menu item blink
/// (<c>0xF9..0xFE</c>, matching <c>reference/sdlpal/ui.h</c> <c>MENUITEM_COLOR_SELECTED</c>:
/// <c>0xF9 + (ticks / (600 / 6)) % 6</c>, i.e. 100 ms per slot, 600 ms full cycle).
/// Pure .NET, zero wall-clock access, zero Godot dependency.</summary>
public sealed class SelectedBlinkClock
{
    public const byte SentinelPaletteIndex = 0xF9;
    public const byte FirstPaletteIndex = 0xF9;
    public const int SlotCount = 6;
    public const int CycleDurationMs = 600;
    public const int SlotDurationMs = CycleDurationMs / SlotCount;

    private double remainderMs;

    /// <summary>Total whole milliseconds elapsed on this explicit clock.</summary>
    public long ElapsedMs { get; private set; }

    /// <summary>Current 6-color blink slot in <c>0..5</c>.</summary>
    public int CurrentSlot => ComputeSlot(ElapsedMs);

    /// <summary>Current resolved palette index in <c>0xF9..0xFE</c>.</summary>
    public byte CurrentPaletteIndex => ComputePaletteIndex(ElapsedMs);

    /// <summary>Computes the 6-color blink slot (<c>0..5</c>) for an explicit elapsed millisecond count.</summary>
    public static int ComputeSlot(long elapsedMs)
    {
        if (elapsedMs < 0)
            throw new ArgumentOutOfRangeException(nameof(elapsedMs), "elapsedMs must be non-negative.");
        return (int)((elapsedMs / SlotDurationMs) % SlotCount);
    }

    /// <summary>Computes the resolved palette index (<c>0xF9..0xFE</c>) for an explicit elapsed millisecond count.</summary>
    public static byte ComputePaletteIndex(long elapsedMs) =>
        (byte)(FirstPaletteIndex + ComputeSlot(elapsedMs));

    /// <summary>Advances the clock by explicit whole milliseconds and returns the resulting slot (<c>0..5</c>).</summary>
    public int Advance(int deltaMs)
    {
        if (deltaMs < 0)
            throw new ArgumentOutOfRangeException(nameof(deltaMs), "deltaMs must be non-negative.");
        ElapsedMs += deltaMs;
        return CurrentSlot;
    }

    /// <summary>Advances the clock by explicit fractional seconds while preserving sub-millisecond remainder
    /// (preventing truncation drift at 60 Hz / 120 Hz frame steps) and returns the resulting slot (<c>0..5</c>).</summary>
    public int AdvanceSeconds(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0.0)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "deltaSeconds must be finite and non-negative.");
        if (deltaSeconds == 0.0)
            return CurrentSlot;

        double totalMs = remainderMs + deltaSeconds * 1000.0;
        long wholeMs = (long)Math.Floor(totalMs + 1e-9);
        if (wholeMs > 0)
        {
            ElapsedMs += wholeMs;
            remainderMs = Math.Max(0.0, totalMs - wholeMs);
        }
        else
        {
            remainderMs = totalMs;
        }
        return CurrentSlot;
    }

    /// <summary>Deterministically advances the clock by <paramref name="slots"/> blink slots
    /// (<c>slots * 100 ms</c>) and returns the resulting slot (<c>0..5</c>).</summary>
    public int StepSlot(int slots = 1)
    {
        if (slots < 0)
            throw new ArgumentOutOfRangeException(nameof(slots), "slots must be non-negative.");
        ElapsedMs += (long)slots * SlotDurationMs;
        return CurrentSlot;
    }

    /// <summary>Resets elapsed time and sub-millisecond remainder back to zero (slot 0 / <c>0xF9</c>).</summary>
    public void Reset()
    {
        ElapsedMs = 0;
        remainderMs = 0.0;
    }
}
