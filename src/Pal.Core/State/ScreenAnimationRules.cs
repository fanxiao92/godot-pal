namespace Pal.Core.State;

/// <summary>Script-set shake/wave words. Playback stepping is explicit and has no clock.</summary>
public readonly record struct ScreenAnimationState(int ShakeTime, int ShakeLevel, int Wave, int WaveProgression, int WavePhase);

/// <summary>Presentation only. Hold the first offset immediately; consume whole refreshes,
/// retaining the fractional interval across late renders and unsigned tick wrap.</summary>
public sealed class ScreenShakeClock
{
    private uint? lastRefresh;

    public void Reset() => lastRefresh = null;

    public int TakeSteps(uint now, int remaining)
    {
        lastRefresh ??= now;
        int count = Math.Min(remaining, Math.Max(0, unchecked((int)(now - lastRefresh.Value))) / 100);
        lastRefresh = unchecked(lastRefresh.Value + (uint)count * 100);
        return count;
    }
}

public static class ScreenAnimationRules
{
    public static ScreenAnimationState Shake(ScreenAnimationState state, int times, int level) =>
        state with { ShakeTime = Math.Max(0, times), ShakeLevel = level == 0 ? 4 : level };

    public static ScreenAnimationState Wave(ScreenAnimationState state, int level, int progression) =>
        state with { Wave = level & 65535, WaveProgression = (short)progression };

    public static int ShakeOffset(int remaining, int level) =>
        remaining <= 0 ? 0 : (remaining & 1) != 0 ? -level : level;

    public static (ScreenAnimationState State, ScreenShakeStep Step) StepShake(ScreenAnimationState state)
    {
        if (state.ShakeTime <= 0) return (state, new(0, 0, false));
        int offset = ShakeOffset(state.ShakeTime, state.ShakeLevel);
        var next = state with { ShakeTime = state.ShakeTime - 1 };
        return (next, new(offset, next.ShakeTime, true));
    }

    public static (ScreenAnimationState State, ScreenWaveFrame Step) StepWave(ScreenAnimationState state)
    {
        int level = (state.Wave + state.WaveProgression) & 65535;
        if (level == 0 || level >= 256)
            return (state with { Wave = 0, WaveProgression = 0 }, new(0, state.WavePhase, false));
        return (state with { Wave = level, WavePhase = (state.WavePhase + 1) & 31 }, new(level, state.WavePhase, true));
    }
}

/// <summary>Deterministic script facts and ordered buffer requests; pixels and playback clocks
/// belong to the host's private presentation, not to a battle's numerical inputs.</summary>
public sealed record ScreenScriptFacts
{
    public ScreenAnimationState Animation { get; init; }
    public int AnimationRevision { get; init; }
    public bool HasBackup { get; init; }
    public int BackupRevision { get; init; }
    public int RestoreRevision { get; init; }
    public int RefreshRevision { get; init; }
    public int ClearRevision { get; init; }
    public int BufferRevision { get; init; }
    public IReadOnlyList<ScreenBufferOperation> BufferOperations { get; init; } = [];
    public ScreenTransitionSpec? LastFadeToRed { get; init; }

    internal ScreenScriptFacts Backup() => this with { HasBackup = true, BackupRevision = BackupRevision + 1,
        BufferRevision = BufferRevision + 1, BufferOperations = Array.AsReadOnly(BufferOperations
            .Append(new ScreenBufferOperation(BufferRevision + 1, ScreenBufferOperationKind.Backup)).ToArray()) };

    internal ScreenScriptFacts Restore() => this with { RestoreRevision = RestoreRevision + 1,
        RefreshRevision = RefreshRevision + 1, BufferRevision = BufferRevision + 1,
        BufferOperations = Array.AsReadOnly(BufferOperations
            .Append(new ScreenBufferOperation(BufferRevision + 1, ScreenBufferOperationKind.Restore)).ToArray()) };
}
