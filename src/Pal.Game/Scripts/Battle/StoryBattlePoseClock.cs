using System;
using Pal.Core.Battle;

namespace Pal.Game.Battle;

/// <summary>Battle pose clock supporting default 25FPS (40ms) poses, WIN95 magic variable frame-rate
/// <c>(wSpeed + 5) * 10</c> ms, and <c>PAL_BattleFadeScene</c> 16ms fade-in steps.
/// Late delivery advances one pose and starts a fresh duration.
/// Like Core tick comparisons, elapsed intervals must remain below 2^31 milliseconds.</summary>
public readonly record struct StoryBattlePoseClock(uint PoseStartedAt, int Pose)
{
    public const int DefaultFrameDurationMs = 40;
    public const int BattleFadeStepMs = BattleSpellFrameClock.BattleFadeStepMs;

    private readonly int customFrameDurationMs = DefaultFrameDurationMs;
    private readonly bool hasExplicitDuration = false;

    /// <summary>Effective per-frame duration in milliseconds (defaults to 40ms when unspecified).</summary>
    public int FrameDurationMs => hasExplicitDuration ? customFrameDurationMs : DefaultFrameDurationMs;

    private StoryBattlePoseClock(uint poseStartedAt, int pose, int frameDurationMs)
        : this(poseStartedAt, pose)
    {
        if (frameDurationMs < 0)
            throw new ArgumentOutOfRangeException(nameof(frameDurationMs), "Frame duration must be nonnegative.");
        customFrameDurationMs = frameDurationMs;
        hasExplicitDuration = true;
    }

    public static StoryBattlePoseClock Start(uint now) => new(now, 0);

    public static StoryBattlePoseClock Start(uint now, int frameDurationMs) =>
        new(now, 0, frameDurationMs);

    /// <summary>WIN95/SDLPAL magic variable frame-rate: (wSpeed + 5) * 10 ms (clamped >= 0).</summary>
    public static StoryBattlePoseClock StartForMagicSpeed(uint now, short speed) =>
        new(now, 0, Math.Max(0, (speed + 5) * 10));

    /// <summary>battle.c:634-639 PAL_BattleFadeScene: 16ms per interleave fade step.</summary>
    public static StoryBattlePoseClock StartForBattleFade(uint now) =>
        new(now, 0, BattleFadeStepMs);

    public StoryBattlePoseClock ShiftBy(uint deltaMs) =>
        hasExplicitDuration
            ? new StoryBattlePoseClock(unchecked(PoseStartedAt + deltaMs), Pose, customFrameDurationMs)
            : new StoryBattlePoseClock(unchecked(PoseStartedAt + deltaMs), Pose);

    public StoryBattlePoseClock Advance(uint now)
    {
        int duration = FrameDurationMs;
        if (duration == 0)
            return new StoryBattlePoseClock(now, Pose + 1, 0);
        return unchecked((int)(now - PoseStartedAt)) < duration
            ? this
            : hasExplicitDuration
                ? new StoryBattlePoseClock(now, Pose + 1, duration)
                : new StoryBattlePoseClock(now, Pose + 1);
    }
}

/// <summary>Facts from the actual Main presentation callback, on its production monotonic clock.</summary>
public readonly record struct StoryBattlePoseSnapshot(uint Now, uint PoseStartedAt, int Pose);
