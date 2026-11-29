using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class ScreenEffectTransitionTests
{
    private static PaletteRgb[] CreateRampPalette(byte rOffset = 0, byte gOffset = 0, byte bOffset = 0)
    {
        var palette = new PaletteRgb[256];
        for (int i = 0; i < 256; i++)
        {
            palette[i] = new PaletteRgb(
                (byte)((i + rOffset) & 0xFF),
                (byte)(((i * 2) + gOffset) & 0xFF),
                (byte)((255 - i + bOffset) & 0xFF));
        }
        return palette;
    }

    [Fact]
    public void FadeOut_steps_60_times_by_delay_times_10ms_and_reaches_black()
    {
        var source = CreateRampPalette();
        var spec = ScreenTransitionSpec.FadeOut(delay: 2, paletteId: 1, nightPalette: false);
        Assert.Equal(ScreenTransitionKind.FadeOut, spec.Kind);
        Assert.Equal(60, spec.StepCount);
        Assert.Equal(20, spec.StepIntervalMs);
        Assert.Equal(1200, spec.TotalDurationMs);
        Assert.False(spec.RequiresSceneUpdatePerStep);
        Assert.False(spec.RequiresBackupBeforeStart);

        var session = ScreenTransitionSession.Start(spec, source);
        Assert.False(session.IsCompleted);
        Assert.Equal(source[128], session.CurrentPalette[128]);

        // Partial sub-step accumulates without advancing step
        var partial = session.Advance(10);
        Assert.Equal(0, partial.StepsAdvanced);
        Assert.Equal(0, session.CurrentStep);

        // Advance to step 30 (600ms total): j = 60 - 30 = 30 -> (c * 30) >> 6
        var mid = session.Advance(590);
        Assert.Equal(30, mid.StepsAdvanced);
        Assert.Equal(30, session.CurrentStep);
        Assert.True(mid.PaletteChanged);
        Assert.False(mid.Completed);
        Assert.Equal((byte)((source[128].R * 30) >> 6), session.CurrentPalette[128].R);
        Assert.Equal((byte)((source[128].G * 30) >> 6), session.CurrentPalette[128].G);
        Assert.Equal((byte)((source[128].B * 30) >> 6), session.CurrentPalette[128].B);

        // Advance remaining 600ms -> completed, all black
        var end = session.Advance(600);
        Assert.Equal(30, end.StepsAdvanced);
        Assert.True(end.Completed);
        Assert.True(session.IsCompleted);
        Assert.Equal(new PaletteRgb(0, 0, 0), session.CurrentPalette[128]);
        Assert.Equal(new PaletteRgb(0, 0, 0), session.CurrentPalette[255]);
    }

    [Fact]
    public void FadeIn_normalizes_non_positive_delay_and_reaches_exact_target_palette()
    {
        var target = CreateRampPalette(rOffset: 10);
        var spec = ScreenTransitionSpec.FadeIn(delay: 0, paletteId: 3, nightPalette: true);
        Assert.Equal(1, spec.Parameter);
        Assert.Equal(60, spec.StepCount);
        Assert.Equal(10, spec.StepIntervalMs);

        var session = ScreenTransitionSession.Start(spec, targetPalette: target);
        Assert.Equal(new PaletteRgb(0, 0, 0), session.CurrentPalette[200]);

        var mid = session.Advance(300); // step 30 -> (target * 30) >> 6
        Assert.Equal(30, mid.StepsAdvanced);
        Assert.Equal((byte)((target[200].R * 30) >> 6), session.CurrentPalette[200].R);

        var end = session.Advance(300);
        Assert.True(end.Completed);
        Assert.Equal(target[200], session.CurrentPalette[200]);
        Assert.Equal(target[0], session.CurrentPalette[0]);
    }

    [Fact]
    public void FadeToRed_runs_32_steps_at_75ms_and_preserves_index_0x4F()
    {
        var source = CreateRampPalette();
        source[0x4F] = new PaletteRgb(12, 234, 56);
        var spec = ScreenTransitionSpec.FadeToRed(paletteId: 0, nightPalette: false);
        Assert.Equal(32, spec.StepCount);
        Assert.Equal(75, spec.StepIntervalMs);
        Assert.Equal(2400, spec.TotalDurationMs);

        var session = ScreenTransitionSession.Start(spec, source);
        var end = session.Advance(2400);
        Assert.True(end.Completed);
        Assert.Equal(new PaletteRgb(12, 234, 56), session.CurrentPalette[0x4F]);

        // For any non-0x4F entry, G and B converge to 0 and R converges to (r+g+b)/4 + 64
        int expectedR = (source[10].R + source[10].G + source[10].B) / 4 + 64;
        Assert.Equal((byte)expectedR, session.CurrentPalette[10].R);
        Assert.Equal(0, session.CurrentPalette[10].G);
        Assert.Equal(0, session.CurrentPalette[10].B);
    }

    [Fact]
    public void ToggleDayNightPalette_interpolates_32_steps_with_scene_update_timing_rule()
    {
        var day = CreateRampPalette(rOffset: 0);
        var night = CreateRampPalette(rOffset: 64, gOffset: 32, bOffset: 16);

        var withScene = ScreenTransitionSpec.ToggleDayNightPalette(paletteOnly: false, paletteId: 2, targetNightPalette: true);
        Assert.Equal(32, withScene.StepCount);
        Assert.Equal(100, withScene.StepIntervalMs);
        Assert.True(withScene.RequiresSceneUpdatePerStep);

        var paletteOnly = ScreenTransitionSpec.ToggleDayNightPalette(paletteOnly: true, paletteId: 2, targetNightPalette: false);
        Assert.Equal(32, paletteOnly.StepCount);
        Assert.Equal(25, paletteOnly.StepIntervalMs);
        Assert.False(paletteOnly.RequiresSceneUpdatePerStep);

        var session = ScreenTransitionSession.Start(withScene, day, night);
        var r1 = session.Advance(300); // 3 steps -> 3 scene updates due
        Assert.Equal(3, r1.StepsAdvanced);
        Assert.Equal(3, r1.SceneUpdatesDue);

        var rEnd = session.Advance(2900); // remaining 29 steps
        Assert.True(rEnd.Completed);
        Assert.Equal(29, rEnd.SceneUpdatesDue);
        Assert.Equal(night[42], session.CurrentPalette[42]);
    }

    [Fact]
    public void ColorFade_steps_64_times_by_plus_minus_4_from_or_to_color()
    {
        var pal = CreateRampPalette();
        const byte colorIdx = 26;
        var anchor = pal[colorIdx];

        var fromSpec = ScreenTransitionSpec.ColorFade(colorIdx, delay: 0, fromColor: true, paletteId: 0, nightPalette: false);
        Assert.Equal(64, fromSpec.StepCount);
        Assert.Equal(10, fromSpec.StepIntervalMs);
        Assert.True(fromSpec.FromColor);

        var fromSession = ScreenTransitionSession.Start(fromSpec, pal, pal);
        Assert.Equal(anchor, fromSession.CurrentPalette[100]);
        var fromDone = fromSession.Advance(640);
        Assert.True(fromDone.Completed);
        Assert.Equal(pal[100], fromSession.CurrentPalette[100]);

        var toSpec = ScreenTransitionSpec.ColorFade(colorIdx, delay: 3, fromColor: false, paletteId: 0, nightPalette: false);
        Assert.Equal(30, toSpec.StepIntervalMs);
        var toSession = ScreenTransitionSession.Start(toSpec, pal, pal);
        Assert.Equal(pal[100], toSession.CurrentPalette[100]);
        var toDone = toSession.Advance(64 * 30);
        Assert.True(toDone.Completed);
        Assert.Equal(anchor, toSession.CurrentPalette[100]);
    }

    [Fact]
    public void SceneFade_supports_positive_fade_in_and_negative_fade_out_with_scene_updates()
    {
        var target = CreateRampPalette();
        var fadeInSpec = ScreenTransitionSpec.SceneFade(step: 2, paletteId: 0, nightPalette: false);
        Assert.Equal(32, fadeInSpec.StepCount);
        Assert.Equal(100, fadeInSpec.StepIntervalMs);
        Assert.True(fadeInSpec.RequiresSceneUpdatePerStep);

        var inSession = ScreenTransitionSession.Start(fadeInSpec, targetPalette: target);
        var r = inSession.Advance(500);
        Assert.Equal(5, r.StepsAdvanced);
        Assert.Equal(5, r.SceneUpdatesDue);
        // After 5 steps (indices 0,2,4,6,8 -> current i=8), scale is 8/64
        Assert.Equal((byte)((target[128].R * 8) >> 6), inSession.CurrentPalette[128].R);

        var fadeOutSpec = ScreenTransitionSpec.SceneFade(step: -2, paletteId: 0, nightPalette: false);
        Assert.Equal(32, fadeOutSpec.StepCount);
        var outSession = ScreenTransitionSession.Start(fadeOutSpec, targetPalette: target);
        var outDone = outSession.Advance(3200);
        Assert.True(outDone.Completed);
        // Final i = 63 - 31*2 = 1 -> (target * 1) >> 6
        Assert.Equal((byte)((target[128].R * 1) >> 6), outSession.CurrentPalette[128].R);
    }

    [Fact]
    public void FadeScene_and_FadeToScene_advance_72_interleaved_phases_with_backup_requirement()
    {
        var spec = ScreenTransitionSpec.FadeScene(speed: 3, paletteId: 0, nightPalette: false);
        Assert.Equal(72, spec.StepCount);
        Assert.Equal(40, spec.StepIntervalMs); // (3 + 1) * 10
        Assert.True(spec.RequiresBackupBeforeStart);

        var toSceneSpec = ScreenTransitionSpec.FadeToScene(paletteId: 0, nightPalette: false);
        Assert.Equal(ScreenTransitionKind.FadeToScene, toSceneSpec.Kind);
        Assert.Equal(2, toSceneSpec.Parameter);
        Assert.Equal(72, toSceneSpec.StepCount);
        Assert.Equal(30, toSceneSpec.StepIntervalMs); // (2 + 1) * 10
        Assert.True(toSceneSpec.RequiresBackupBeforeStart);

        var session = ScreenTransitionSession.Start(toSceneSpec);
        int[] expectedPhases = [0, 3, 1, 5, 2, 4];
        for (int s = 0; s < 6; s++)
        {
            session.Advance(30);
            Assert.Equal(0, session.FadeScenePass);
            Assert.Equal(expectedPhases[s], session.FadeScenePhaseIndex);
        }

        var done = session.Advance(66 * 30);
        Assert.True(done.Completed);
        Assert.Equal(72, session.CurrentStep);
    }

    [Fact]
    public void Advance_rejects_negative_delta()
    {
        var spec = ScreenTransitionSpec.FadeOut(delay: 1, paletteId: 0, nightPalette: false);
        var session = ScreenTransitionSession.Start(spec);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Advance(-1));
    }
}
