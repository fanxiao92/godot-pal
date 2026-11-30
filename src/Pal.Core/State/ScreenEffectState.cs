namespace Pal.Core.State;

/// <summary>Pure .NET 8-bit RGB palette entry (0..255 per channel, zero Godot dependency).</summary>
public readonly record struct PaletteRgb(byte R, byte G, byte B);

/// <summary>Unified screen/palette transition kinds covering all PAL fade &amp; dissolve opcodes.</summary>
public enum ScreenTransitionKind
{
    None = 0,
    FadeToRed = 1,             // 0x004F PAL_FadeToRed
    FadeOut = 2,               // 0x0050 PAL_FadeOut
    FadeIn = 3,                // 0x0051 PAL_FadeIn
    FadeScene = 4,             // 0x0073 VIDEO_FadeScreen(speed)
    ToggleDayNightPalette = 5, // 0x0080 PAL_PaletteFade
    ColorFade = 6,             // 0x008C PAL_ColorFade
    SceneFade = 7,             // 0x0093 PAL_SceneFade
    FadeToScene = 8            // 0x009B VIDEO_FadeScreen(2)
}

/// <summary>Explicit-time specification for one blocking screen or palette transition.</summary>
public sealed record ScreenTransitionSpec(
    ScreenTransitionKind Kind,
    int StepCount,
    int StepIntervalMs,
    int PaletteId,
    bool TargetNightPalette,
    int Parameter = 0,
    byte ColorIndex = 0,
    bool FromColor = false,
    bool RequiresSceneUpdatePerStep = false,
    bool RequiresBackupBeforeStart = false)
{
    public int TotalDurationMs => StepCount * StepIntervalMs;

    /// <summary>0x004F PAL_FadeToRed: 32 steps x 75 ms, skips palette index 0x4F.</summary>
    public static ScreenTransitionSpec FadeToRed(int paletteId, bool nightPalette) =>
        new(ScreenTransitionKind.FadeToRed, StepCount: 32, StepIntervalMs: 75,
            PaletteId: paletteId, TargetNightPalette: nightPalette);

    /// <summary>0x0050 PAL_FadeOut: 60 steps x max(1, delay) * 10 ms.</summary>
    public static ScreenTransitionSpec FadeOut(int delay, int paletteId, bool nightPalette)
    {
        int normalized = delay == 0 ? 1 : delay;
        return new(ScreenTransitionKind.FadeOut, StepCount: 60, StepIntervalMs: normalized * 10,
            PaletteId: paletteId, TargetNightPalette: nightPalette, Parameter: normalized);
    }

    /// <summary>0x0051 PAL_FadeIn: 60 steps x ((short)delay &gt; 0 ? delay : 1) * 10 ms.</summary>
    public static ScreenTransitionSpec FadeIn(int delay, int paletteId, bool nightPalette)
    {
        int normalized = (short)delay > 0 ? delay : 1;
        return new(ScreenTransitionKind.FadeIn, StepCount: 60, StepIntervalMs: normalized * 10,
            PaletteId: paletteId, TargetNightPalette: nightPalette, Parameter: normalized);
    }

    /// <summary>0x0073 VIDEO_FadeScreen(speed): 12 passes x 6 interleaved phases = 72 substeps x (speed + 1) * 10 ms.</summary>
    public static ScreenTransitionSpec FadeScene(int speed, int paletteId, bool nightPalette)
    {
        int normalized = Math.Max(0, speed);
        return new(ScreenTransitionKind.FadeScene, StepCount: 72, StepIntervalMs: (normalized + 1) * 10,
            PaletteId: paletteId, TargetNightPalette: nightPalette, Parameter: normalized,
            RequiresBackupBeforeStart: true);
    }

    /// <summary>0x009B fadeToScene: VIDEO_FadeScreen at fixed speed 2 (72 substeps x 30 ms).</summary>
    public static ScreenTransitionSpec FadeToScene(int paletteId, bool nightPalette) =>
        new(ScreenTransitionKind.FadeToScene, StepCount: 72, StepIntervalMs: 30,
            PaletteId: paletteId, TargetNightPalette: nightPalette, Parameter: 2,
            RequiresBackupBeforeStart: true);

    /// <summary>0x0080 PAL_PaletteFade: 32 steps; paletteOnly==false -&gt; 100 ms + scene update, true -&gt; 25 ms palette only.</summary>
    public static ScreenTransitionSpec ToggleDayNightPalette(bool paletteOnly, int paletteId, bool targetNightPalette)
    {
        bool updateScene = !paletteOnly;
        return new(ScreenTransitionKind.ToggleDayNightPalette, StepCount: 32, StepIntervalMs: updateScene ? 100 : 25,
            PaletteId: paletteId, TargetNightPalette: targetNightPalette, Parameter: paletteOnly ? 1 : 0,
            RequiresSceneUpdatePerStep: updateScene);
    }

    /// <summary>0x008C PAL_ColorFade: 64 steps x max(1, delay) * 10 ms, +-4 per channel from/to palette[colorIndex].</summary>
    public static ScreenTransitionSpec ColorFade(byte colorIndex, int delay, bool fromColor, int paletteId, bool nightPalette)
    {
        int normalized = delay == 0 ? 1 : delay;
        return new(ScreenTransitionKind.ColorFade, StepCount: 64, StepIntervalMs: normalized * 10,
            PaletteId: paletteId, TargetNightPalette: nightPalette, Parameter: normalized,
            ColorIndex: colorIndex, FromColor: fromColor);
    }

    /// <summary>0x0093 PAL_SceneFade: signed step (0 -&gt; 1), 100 ms/step with scene update; positive fades in (0..63), negative fades out (63..0).</summary>
    public static ScreenTransitionSpec SceneFade(int step, int paletteId, bool nightPalette)
    {
        int normalized = step == 0 ? 1 : step;
        int absStep = Math.Abs(normalized);
        int count = (64 + absStep - 1) / absStep;
        return new(ScreenTransitionKind.SceneFade, StepCount: count, StepIntervalMs: 100,
            PaletteId: paletteId, TargetNightPalette: nightPalette, Parameter: normalized,
            RequiresSceneUpdatePerStep: true);
    }
}

/// <summary>Outcome of advancing a ScreenTransitionSession by explicit milliseconds.</summary>
public readonly record struct ScreenTransitionStepResult(
    int StepsAdvanced,
    int SceneUpdatesDue,
    bool PaletteChanged,
    bool Completed);

/// <summary>Deterministic explicit-time state machine for all 8 PAL screen/palette transitions.
/// Pure .NET, zero wall-clock access, zero Godot dependency.</summary>
public sealed class ScreenTransitionSession
{
    public const int PaletteSize = 256;
    private static readonly int[] InterleavePhases = [0, 3, 1, 5, 2, 4];

    private readonly PaletteRgb[] sourcePalette = new PaletteRgb[PaletteSize];
    private readonly PaletteRgb[] targetPalette = new PaletteRgb[PaletteSize];
    private readonly PaletteRgb[] currentPalette = new PaletteRgb[PaletteSize];
    private int accumulatedMs;

    public ScreenTransitionSpec Spec { get; }
    public int ElapsedMs { get; private set; }
    public int CurrentStep { get; private set; }
    public bool IsCompleted => CurrentStep >= Spec.StepCount;

    /// <summary>For FadeScene/FadeToScene: current pass index (0..11) of the last stepped substep.</summary>
    public int FadeScenePass => CurrentStep <= 0 ? 0 : Math.Min(11, (CurrentStep - 1) / 6);

    /// <summary>For FadeScene/FadeToScene: interleaved phase index in {0, 3, 1, 5, 2, 4} of the last stepped substep.</summary>
    public int FadeScenePhaseIndex => CurrentStep <= 0 ? InterleavePhases[0] : InterleavePhases[(CurrentStep - 1) % 6];

    /// <summary>Current 256-entry RGB LUT state computed by the transition.</summary>
    public ReadOnlySpan<PaletteRgb> CurrentPalette => currentPalette;

    private ScreenTransitionSession(
        ScreenTransitionSpec spec,
        ReadOnlySpan<PaletteRgb> source,
        ReadOnlySpan<PaletteRgb> target)
    {
        Spec = spec;
        if (!source.IsEmpty)
        {
            if (source.Length != PaletteSize)
                throw new ArgumentException($"Source palette must have {PaletteSize} entries.", nameof(source));
            source.CopyTo(sourcePalette);
        }
        if (!target.IsEmpty)
        {
            if (target.Length != PaletteSize)
                throw new ArgumentException($"Target palette must have {PaletteSize} entries.", nameof(target));
            target.CopyTo(targetPalette);
        }
        else if (!source.IsEmpty)
        {
            source.CopyTo(targetPalette);
        }

        InitializeStartingPalette();
    }

    public static ScreenTransitionSession Start(
        ScreenTransitionSpec spec,
        ReadOnlySpan<PaletteRgb> sourcePalette = default,
        ReadOnlySpan<PaletteRgb> targetPalette = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new ScreenTransitionSession(spec, sourcePalette, targetPalette);
    }

    private void InitializeStartingPalette()
    {
        switch (Spec.Kind)
        {
            case ScreenTransitionKind.FadeIn:
                Array.Clear(currentPalette);
                break;
            case ScreenTransitionKind.ColorFade when Spec.FromColor:
                Array.Fill(currentPalette, targetPalette[Spec.ColorIndex]);
                break;
            case ScreenTransitionKind.ColorFade:
                Array.Copy(targetPalette, currentPalette, PaletteSize);
                break;
            case ScreenTransitionKind.SceneFade:
                if (Spec.Parameter > 0)
                    Array.Clear(currentPalette);
                else
                    ApplyScaledPalette(targetPalette, 63);
                break;
            default:
                Array.Copy(sourcePalette, currentPalette, PaletteSize);
                break;
        }
    }

    /// <summary>Advances the transition by explicit elapsed milliseconds (must be &gt;= 0).</summary>
    public ScreenTransitionStepResult Advance(int deltaMs)
    {
        if (deltaMs < 0)
            throw new ArgumentOutOfRangeException(nameof(deltaMs), "deltaMs must be non-negative.");
        if (IsCompleted || deltaMs == 0)
            return new ScreenTransitionStepResult(0, 0, false, IsCompleted);

        ElapsedMs += deltaMs;
        accumulatedMs += deltaMs;

        int interval = Math.Max(1, Spec.StepIntervalMs);
        int dueSteps = accumulatedMs / interval;
        if (dueSteps <= 0)
            return new ScreenTransitionStepResult(0, 0, false, false);

        int remaining = Spec.StepCount - CurrentStep;
        int stepsToRun = Math.Min(dueSteps, remaining);
        accumulatedMs -= stepsToRun * interval;

        bool paletteChanged = false;
        for (int s = 0; s < stepsToRun; s++)
        {
            CurrentStep++;
            if (ApplyStep(CurrentStep))
                paletteChanged = true;
        }

        int sceneUpdates = Spec.RequiresSceneUpdatePerStep ? stepsToRun : 0;
        return new ScreenTransitionStepResult(stepsToRun, sceneUpdates, paletteChanged, IsCompleted);
    }

    /// <summary>Fast-forwards the transition to completion.</summary>
    public ScreenTransitionStepResult CompleteImmediately()
    {
        if (IsCompleted)
            return new ScreenTransitionStepResult(0, 0, false, true);
        int remainingMs = (Spec.StepCount - CurrentStep) * Math.Max(1, Spec.StepIntervalMs);
        return Advance(remainingMs);
    }

    private bool ApplyStep(int step)
    {
        switch (Spec.Kind)
        {
            case ScreenTransitionKind.FadeOut:
                if (step >= Spec.StepCount)
                    Array.Clear(currentPalette);
                else
                    ApplyScaledPalette(sourcePalette, 60 - step);
                return true;

            case ScreenTransitionKind.FadeIn:
                if (step >= Spec.StepCount)
                    Array.Copy(targetPalette, currentPalette, PaletteSize);
                else
                    ApplyScaledPalette(targetPalette, step);
                return true;

            case ScreenTransitionKind.FadeToRed:
                ApplyFadeToRedStep();
                return true;

            case ScreenTransitionKind.ToggleDayNightPalette:
            {
                int i = Math.Min(31, step - 1);
                if (step >= Spec.StepCount)
                {
                    Array.Copy(targetPalette, currentPalette, PaletteSize);
                }
                else
                {
                    for (int j = 0; j < PaletteSize; j++)
                    {
                        currentPalette[j] = new PaletteRgb(
                            (byte)((sourcePalette[j].R * (31 - i) + targetPalette[j].R * i) / 31),
                            (byte)((sourcePalette[j].G * (31 - i) + targetPalette[j].G * i) / 31),
                            (byte)((sourcePalette[j].B * (31 - i) + targetPalette[j].B * i) / 31));
                    }
                }
                return true;
            }

            case ScreenTransitionKind.ColorFade:
                if (step >= Spec.StepCount)
                {
                    if (Spec.FromColor)
                        Array.Copy(targetPalette, currentPalette, PaletteSize);
                    else
                        Array.Fill(currentPalette, targetPalette[Spec.ColorIndex]);
                }
                else
                {
                    ApplyColorFadeStep();
                }
                return true;

            case ScreenTransitionKind.SceneFade:
            {
                int scale = Spec.Parameter > 0
                    ? (step - 1) * Spec.Parameter
                    : 63 + (step - 1) * Spec.Parameter;
                scale = Math.Clamp(scale, 0, 63);
                ApplyScaledPalette(targetPalette, scale);
                return true;
            }

            case ScreenTransitionKind.FadeScene:
            case ScreenTransitionKind.FadeToScene:
                return false;

            default:
                return false;
        }
    }

    private void ApplyScaledPalette(PaletteRgb[] basis, int scale)
    {
        for (int i = 0; i < PaletteSize; i++)
        {
            currentPalette[i] = new PaletteRgb(
                (byte)((basis[i].R * scale) >> 6),
                (byte)((basis[i].G * scale) >> 6),
                (byte)((basis[i].B * scale) >> 6));
        }
    }

    private void ApplyFadeToRedStep()
    {
        for (int j = 0; j < PaletteSize; j++)
        {
            if (j == 0x4F) continue;
            int targetR = (sourcePalette[j].R + sourcePalette[j].G + sourcePalette[j].B) / 4 + 64;
            byte r = StepChannel(currentPalette[j].R, (byte)Math.Clamp(targetR, 0, 255), 8);
            byte g = StepChannel(currentPalette[j].G, 0, 8);
            byte b = StepChannel(currentPalette[j].B, 0, 8);
            currentPalette[j] = new PaletteRgb(r, g, b);
        }
    }

    private void ApplyColorFadeStep()
    {
        PaletteRgb anchor = targetPalette[Spec.ColorIndex];
        for (int j = 0; j < PaletteSize; j++)
        {
            PaletteRgb dst = Spec.FromColor ? targetPalette[j] : anchor;
            currentPalette[j] = new PaletteRgb(
                StepChannel(currentPalette[j].R, dst.R, 4),
                StepChannel(currentPalette[j].G, dst.G, 4),
                StepChannel(currentPalette[j].B, dst.B, 4));
        }
    }

    private static byte StepChannel(byte current, byte target, int maxDelta)
    {
        if (current > target)
            return (byte)(current - Math.Min(maxDelta, current - target));
        if (current < target)
            return (byte)(current + Math.Min(maxDelta, target - current));
        return current;
    }
}

/// <summary>Immediate palette apply intent emitted by 0x008B setPalette when !NeedToFadeIn (always day half).</summary>
public sealed record ScreenPaletteApplyRequest(int Revision, int PaletteId, bool NightPalette);

/// <summary>One stepped screen-shake frame from 0x0035 shakeScreen (video.c parity).</summary>
public readonly record struct ScreenShakeStep(int OffsetY, int RemainingTime, bool Active);

/// <summary>One stepped screen-wave frame from 0x0071 waveScreen (scene.c PAL_ApplyWave).</summary>
public readonly record struct ScreenWaveFrame(int Level, int Phase, bool Active);

/// <summary>Screen-buffer operations corresponding to 0x00A6 backupScreen and 0x008E restoreScreen.</summary>
public enum ScreenBufferOperationKind
{
    Backup = 1,
    Restore = 2
}

/// <summary>Ordered screen-buffer command queued for the rendering host (gpScreenBak backup/restore).</summary>
public readonly record struct ScreenBufferOperation(int Revision, ScreenBufferOperationKind Kind);
