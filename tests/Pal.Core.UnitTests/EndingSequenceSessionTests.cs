using Pal.Core.Cutscene;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class EndingSequenceSessionTests
{
    [Fact]
    public void Deferred_ending_palettes_request_a_full_fade_on_the_next_visible_frame()
    {
        var session = new EndingSequenceSession(0);
        var targets = new List<(int Palette, EndingStepKind Kind, int? Movie)>();
        while (session.CurrentStep is { } step)
        {
            session.AcknowledgeStep(succeeded: false);
            if (step.Kind != EndingStepKind.SetPaletteDeferred) continue;
            var fade = Assert.IsType<ScreenTransitionSpec>(step.Transition);
            Assert.Equal(ScreenTransitionKind.FadeIn, fade.Kind);
            Assert.Equal(600, fade.TotalDurationMs);
            Assert.False(fade.TargetNightPalette);
            var next = session.CurrentStep!;
            targets.Add((fade.PaletteId, next.Kind, next.RngSpec?.RngId));
        }
        Assert.Equal([(4, EndingStepKind.PlayEndingAnimation, (int?)null), (8, EndingStepKind.PlayRng, 10)], targets);
    }

    [Fact]
    public void Full_fallback_path_runs_complete_win95_ending_without_additional_credits()
    {
        var session = new EndingSequenceSession(currentPlayingRngId: 9);
        Assert.False(session.IncludesAdditionalCredits);
        Assert.False(session.IsCompleted);

        var executed = new List<EndingStep>();
        while (!session.IsCompleted)
        {
            EndingStep step = session.CurrentStep!;
            executed.Add(step);
            // All AVIs missing, all CD tracks unavailable -> full built-in WIN95 fallback
            bool succeeded = step.Kind is not (EndingStepKind.PlayAvi or EndingStepKind.PlayCdOrMusic);
            session.AcknowledgeStep(succeeded);
        }

        Assert.True(session.IsCompleted);
        Assert.Null(session.CurrentStep);
        Assert.False(session.IncludesAdditionalCredits);

        // Verify AVI probes
        string[] aviProbes = executed.Where(s => s.Kind == EndingStepKind.PlayAvi).Select(s => s.AviName!).ToArray();
        Assert.Equal(["4.avi", "5.avi", "6.avi"], aviProbes);

        // Verify RNG segments (currentPlayingRng 110..150@7, 151..-1@9, 0x0B 0..-1@7, 10 0..-1@6)
        RngPlaybackSpec[] rngSpecs = executed.Where(s => s.Kind == EndingStepKind.PlayRng).Select(s => s.RngSpec!).ToArray();
        Assert.Equal(4, rngSpecs.Length);
        Assert.Equal((9, 110, 150, 7), (rngSpecs[0].RngId, rngSpecs[0].StartFrame, rngSpecs[0].EndFrame, rngSpecs[0].SpeedFps));
        Assert.Equal((9, 151, -1, 9), (rngSpecs[1].RngId, rngSpecs[1].StartFrame, rngSpecs[1].EndFrame, rngSpecs[1].SpeedFps));
        Assert.Equal((0x0B, 0, -1, 7), (rngSpecs[2].RngId, rngSpecs[2].StartFrame, rngSpecs[2].EndFrame, rngSpecs[2].SpeedFps));
        Assert.Equal((10, 0, -1, 6), (rngSpecs[3].RngId, rngSpecs[3].StartFrame, rngSpecs[3].EndFrame, rngSpecs[3].SpeedFps));

        // Verify built-in PAL_EndingAnimation (FBP 69/70, MGO 571/572, wave=2, 400 steps x 50ms)
        EndingStep anim = Assert.Single(executed, s => s.Kind == EndingStepKind.PlayEndingAnimation);
        Assert.Equal(69, anim.UpperFbpId);
        Assert.Equal(70, anim.LowerFbpId);
        Assert.Equal(571, anim.BeastMgoSpriteId);
        Assert.Equal(572, anim.GirlMgoSpriteId);
        Assert.Equal(2, anim.WaveLevel);
        Assert.Equal(400, anim.StepCount);
        Assert.Equal(50, anim.StepIntervalMs);

        // Verify WIN95 chunk 68 skipFinalBlit hack
        EndingStep[] fbp68Steps = executed.Where(s => s.Kind == EndingStepKind.ShowFbp && s.FbpId == 68).ToArray();
        Assert.Equal(2, fbp68Steps.Length);
        Assert.All(fbp68Steps, s => Assert.True(s.SkipFinalBlit));

        // Verify effect sprite 0x27B (635) used
        Assert.Contains(executed, s => s.Kind == EndingStepKind.SetEffectSprite && s.MgoSpriteId == 0x27B);

        // Verify single PAL_WaitForKey(0)
        Assert.Single(executed, s => s.Kind == EndingStepKind.WaitForAnyKey);

        // Verify 9-slide credits scroll 67..59 after 6.avi fallback
        int avi6Index = executed.FindIndex(s => s.Kind == EndingStepKind.PlayAvi && s.AviName == "6.avi");
        int[] creditFbps = executed.Skip(avi6Index)
            .Where(s => s.Kind == EndingStepKind.ScrollFbp)
            .Select(s => s.FbpId)
            .ToArray();
        Assert.Equal([67, 66, 65, 64, 63, 62, 61, 60, 59], creditFbps);
    }

    [Fact]
    public void Playing_5_avi_skips_builtin_ending_and_resets_palette_before_credits_fallback()
    {
        var session = new EndingSequenceSession(currentPlayingRngId: 9);
        var executed = new List<EndingStep>();
        while (!session.IsCompleted)
        {
            EndingStep step = session.CurrentStep!;
            executed.Add(step);
            bool succeeded = step.Kind == EndingStepKind.PlayAvi && step.AviName is "4.avi" or "5.avi";
            session.AcknowledgeStep(succeeded);
        }

        Assert.DoesNotContain(executed, s => s.Kind == EndingStepKind.PlayRng);
        Assert.DoesNotContain(executed, s => s.Kind == EndingStepKind.PlayEndingAnimation);
        Assert.DoesNotContain(executed, s => s.Kind == EndingStepKind.WaitForAnyKey);

        // Reset palette 5 & clear effect sprite before 6.avi fallback credits
        Assert.Contains(executed, s => s.Kind == EndingStepKind.ClearNeedToFadeIn);
        Assert.Contains(executed, s => s.Kind == EndingStepKind.SetPalette && s.PaletteId == 5);
        int[] creditFbps = executed.Where(s => s.Kind == EndingStepKind.ScrollFbp).Select(s => s.FbpId).ToArray();
        Assert.Equal([67, 66, 65, 64, 63, 62, 61, 60, 59], creditFbps);
    }

    [Fact]
    public void Playing_6_avi_completes_immediately_without_credits_scroll()
    {
        var session = new EndingSequenceSession(currentPlayingRngId: 9);
        var executed = new List<EndingStep>();
        while (!session.IsCompleted)
        {
            EndingStep step = session.CurrentStep!;
            executed.Add(step);
            bool succeeded = step.Kind == EndingStepKind.PlayAvi;
            session.AcknowledgeStep(succeeded);
        }

        Assert.Equal(3, executed.Count);
        Assert.Equal(["4.avi", "5.avi", "6.avi"], executed.Select(s => s.AviName!).ToArray());
    }

    [Fact]
    public void Successful_cd_track_12_skips_fallback_rix_music_steps()
    {
        var session = new EndingSequenceSession(currentPlayingRngId: 9);
        var executed = new List<EndingStep>();
        while (!session.IsCompleted)
        {
            EndingStep step = session.CurrentStep!;
            executed.Add(step);
            bool succeeded = step.Kind == EndingStepKind.PlayCdOrMusic && step.CdTrack == 12;
            session.AcknowledgeStep(succeeded);
        }

        // Music 0x19 and CD/RIX 2/0x11 must be skipped when CD track 12 played
        Assert.DoesNotContain(executed, s => s.Kind == EndingStepKind.PlayMusic && s.MusicId == 0x19);
        Assert.DoesNotContain(executed, s => s.Kind == EndingStepKind.PlayCdOrMusic && s.CdTrack == 2);
    }
}
