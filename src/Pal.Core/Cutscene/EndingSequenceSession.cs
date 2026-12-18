using Pal.Core.State;

namespace Pal.Core.Cutscene;

/// <summary>Data-driven step kinds for WIN95 PAL_EndingScreen (ending.c:396-512).
/// Explicitly excludes SDLPAL's GPLv3 PAL_AdditionalCredits().</summary>
public enum EndingStepKind
{
    PlayAvi,
    PlayCdOrMusic,
    PlayMusic,
    StopMusic,
    PlayRng,
    ShowFbp,
    ScrollFbp,
    PlayEndingAnimation,
    SetEffectSprite,
    SetPalette,
    SetPaletteDeferred,
    ClearNeedToFadeIn,
    ClearScreen,
    BackupScreen,
    FadeOut,
    FadeIn,
    ColorFade,
    WaitForAnyKey,
    Delay
}

/// <summary>One concrete presentation/audio step emitted by EndingSequenceSession.</summary>
public sealed record EndingStep(
    EndingStepKind Kind,
    string? AviName = null,
    int CdTrack = 0,
    int MusicId = 0,
    bool LoopMusic = false,
    int FadeSeconds = 0,
    RngPlaybackSpec? RngSpec = null,
    int FbpId = 0,
    int FadeSpeed = 0,
    bool SkipFinalBlit = false,
    int ScrollSpeed = 0,
    bool ScrollDown = true,
    int MgoSpriteId = 0,
    int PaletteId = 0,
    bool NightPalette = false,
    bool NeedToFadeIn = false,
    int DelayMs = 0,
    ScreenTransitionSpec? Transition = null,
    int UpperFbpId = 0,
    int LowerFbpId = 0,
    int BeastMgoSpriteId = 0,
    int GirlMgoSpriteId = 0,
    int WaveLevel = 0,
    int StepCount = 0,
    int StepIntervalMs = 0);

/// <summary>
/// Stateful data-driven orchestrator for WIN95 PAL_EndingScreen (0x00A0 quitGame).
/// Drives optional AVI probes (4.avi / 5.avi / 6.avi) with complete built-in WIN95 RNG/FBP/scroll/
/// ending-animation/credits fallbacks, and explicitly EXCLUDES SDLPAL PAL_AdditionalCredits().
/// Pure .NET, zero Godot dependency.
/// </summary>
public sealed class EndingSequenceSession
{
    private readonly int currentPlayingRngId;
    private readonly Queue<EndingStep> queue = new();
    private EndingPhase phase = EndingPhase.ProbeAvi4;
    private bool avi5Played;
    private bool winMusicUsed;
    private EndingStep? currentStep;

    private enum EndingPhase
    {
        ProbeAvi4,
        ProbeAvi5,
        BuiltinEndingFallback,
        ProbeAvi6,
        BuiltinCreditsFallback,
        Completed
    }

    /// <summary>Always false: SDLPAL's GPLv3 PAL_AdditionalCredits() is explicitly excluded.</summary>
    public bool IncludesAdditionalCredits => false;

    public bool IsCompleted => phase == EndingPhase.Completed;
    public EndingStep? CurrentStep => currentStep;

    public EndingSequenceSession(int currentPlayingRngId)
    {
        this.currentPlayingRngId = currentPlayingRngId;
        currentStep = new EndingStep(EndingStepKind.PlayAvi, AviName: "4.avi");
    }

    /// <summary>
    /// Acknowledges completion of the current step and advances to the next step.
    /// For PlayAvi and PlayCdOrMusic, pass succeeded=true when the AVI or CD track actually played,
    /// or false to trigger the built-in WIN95 fallback.
    /// </summary>
    public void AcknowledgeStep(bool succeeded = true)
    {
        if (IsCompleted)
            throw new InvalidOperationException("EndingSequenceSession has already completed.");

        switch (phase)
        {
            case EndingPhase.ProbeAvi4:
                phase = EndingPhase.ProbeAvi5;
                currentStep = new EndingStep(EndingStepKind.PlayAvi, AviName: "5.avi");
                return;

            case EndingPhase.ProbeAvi5:
                avi5Played = succeeded;
                if (avi5Played)
                {
                    phase = EndingPhase.ProbeAvi6;
                    currentStep = new EndingStep(EndingStepKind.PlayAvi, AviName: "6.avi");
                }
                else
                {
                    EnqueueBuiltinEndingFallback();
                    phase = EndingPhase.BuiltinEndingFallback;
                    currentStep = queue.Dequeue();
                }
                return;

            case EndingPhase.BuiltinEndingFallback:
                if (currentStep is { Kind: EndingStepKind.PlayCdOrMusic, CdTrack: 12 })
                {
                    winMusicUsed = succeeded;
                }
                AdvanceBuiltinEndingQueue();
                return;

            case EndingPhase.ProbeAvi6:
                if (succeeded)
                {
                    phase = EndingPhase.Completed;
                    currentStep = null;
                }
                else
                {
                    EnqueueBuiltinCreditsFallback();
                    phase = EndingPhase.BuiltinCreditsFallback;
                    currentStep = queue.Dequeue();
                }
                return;

            case EndingPhase.BuiltinCreditsFallback:
                if (queue.Count > 0)
                {
                    currentStep = queue.Dequeue();
                }
                else
                {
                    phase = EndingPhase.Completed;
                    currentStep = null;
                }
                return;
        }
    }

    private void AdvanceBuiltinEndingQueue()
    {
        while (queue.Count > 0)
        {
            EndingStep next = queue.Dequeue();
            // ending.c:430, 443, 446: skip RIX/CD fallback music steps when CD track 12 (win_music) is playing.
            if (winMusicUsed && IsSkippedWhenWinMusicActive(next))
                continue;
            currentStep = next;
            return;
        }

        phase = EndingPhase.ProbeAvi6;
        currentStep = new EndingStep(EndingStepKind.PlayAvi, AviName: "6.avi");
    }

    private static bool IsSkippedWhenWinMusicActive(EndingStep step) =>
        (step.Kind == EndingStepKind.PlayMusic && step.MusicId == 0x19)
        || (step.Kind == EndingStepKind.StopMusic && step.FadeSeconds == 2)
        || (step.Kind == EndingStepKind.PlayCdOrMusic && step.CdTrack == 2 && step.MusicId == 0x11);

    private void EnqueueBuiltinEndingFallback()
    {
        // ending.c:422-483 (WIN95 built-in fallback when 5.avi is absent)
        queue.Enqueue(new EndingStep(EndingStepKind.PlayCdOrMusic, CdTrack: 12, MusicId: 0x1A, LoopMusic: true, FadeSeconds: 0));
        queue.Enqueue(new EndingStep(EndingStepKind.PlayRng,
            RngSpec: new RngPlaybackSpec(currentPlayingRngId, StartFrame: 110, EndFrame: 150, SpeedFps: 7, IsSkippable: false)));
        queue.Enqueue(new EndingStep(EndingStepKind.PlayRng,
            RngSpec: new RngPlaybackSpec(currentPlayingRngId, StartFrame: 151, EndFrame: -1, SpeedFps: 9, IsSkippable: false)));
        queue.Enqueue(new EndingStep(EndingStepKind.FadeOut, FadeSpeed: 2,
            Transition: ScreenTransitionSpec.FadeOut(delay: 2, paletteId: 0, nightPalette: false)));

        queue.Enqueue(new EndingStep(EndingStepKind.PlayMusic, MusicId: 0x19, LoopMusic: true, FadeSeconds: 0));
        queue.Enqueue(new EndingStep(EndingStepKind.ShowFbp, FbpId: 75, FadeSpeed: 0));
        queue.Enqueue(new EndingStep(EndingStepKind.FadeIn, PaletteId: 5, NightPalette: false, FadeSpeed: 1,
            Transition: ScreenTransitionSpec.FadeIn(delay: 1, paletteId: 5, nightPalette: false)));
        queue.Enqueue(new EndingStep(EndingStepKind.ScrollFbp, FbpId: 74, ScrollSpeed: 0x0F, ScrollDown: true));
        queue.Enqueue(new EndingStep(EndingStepKind.FadeOut, FadeSpeed: 1,
            Transition: ScreenTransitionSpec.FadeOut(delay: 1, paletteId: 5, nightPalette: false)));

        queue.Enqueue(new EndingStep(EndingStepKind.ClearScreen));
        queue.Enqueue(new EndingStep(EndingStepKind.SetPaletteDeferred, PaletteId: 4, NightPalette: false, NeedToFadeIn: true,
            Transition: ScreenTransitionSpec.FadeIn(delay: 1, paletteId: 4, nightPalette: false)));
        queue.Enqueue(new EndingStep(EndingStepKind.PlayEndingAnimation,
            UpperFbpId: 69, LowerFbpId: 70, BeastMgoSpriteId: 571, GirlMgoSpriteId: 572,
            WaveLevel: 2, StepCount: 400, StepIntervalMs: 50));

        queue.Enqueue(new EndingStep(EndingStepKind.StopMusic, FadeSeconds: 2));
        queue.Enqueue(new EndingStep(EndingStepKind.ColorFade,
            Transition: ScreenTransitionSpec.ColorFade(colorIndex: 7, delay: 15, fromColor: false, paletteId: 4, nightPalette: false)));

        queue.Enqueue(new EndingStep(EndingStepKind.PlayCdOrMusic, CdTrack: 2, MusicId: 0x11, LoopMusic: true, FadeSeconds: 0));
        queue.Enqueue(new EndingStep(EndingStepKind.ClearScreen));
        queue.Enqueue(new EndingStep(EndingStepKind.SetPalette, PaletteId: 0, NightPalette: false));
        queue.Enqueue(new EndingStep(EndingStepKind.PlayRng,
            RngSpec: new RngPlaybackSpec(0x0B, StartFrame: 0, EndFrame: -1, SpeedFps: 7, IsSkippable: false)));
        queue.Enqueue(new EndingStep(EndingStepKind.FadeOut, FadeSpeed: 2,
            Transition: ScreenTransitionSpec.FadeOut(delay: 2, paletteId: 0, nightPalette: false)));

        queue.Enqueue(new EndingStep(EndingStepKind.ClearScreen));
        queue.Enqueue(new EndingStep(EndingStepKind.SetPaletteDeferred, PaletteId: 8, NightPalette: false, NeedToFadeIn: true,
            Transition: ScreenTransitionSpec.FadeIn(delay: 1, paletteId: 8, nightPalette: false)));
        queue.Enqueue(new EndingStep(EndingStepKind.PlayRng,
            RngSpec: new RngPlaybackSpec(10, StartFrame: 0, EndFrame: -1, SpeedFps: 6, IsSkippable: false)));

        queue.Enqueue(new EndingStep(EndingStepKind.SetEffectSprite, MgoSpriteId: 0));
        queue.Enqueue(new EndingStep(EndingStepKind.ShowFbp, FbpId: 77, FadeSpeed: 10));
        queue.Enqueue(new EndingStep(EndingStepKind.BackupScreen));

        queue.Enqueue(new EndingStep(EndingStepKind.SetEffectSprite, MgoSpriteId: 0x27B));
        queue.Enqueue(new EndingStep(EndingStepKind.ShowFbp, FbpId: 76, FadeSpeed: 7));

        queue.Enqueue(new EndingStep(EndingStepKind.SetPalette, PaletteId: 5, NightPalette: false));
        queue.Enqueue(new EndingStep(EndingStepKind.ShowFbp, FbpId: 73, FadeSpeed: 7));
        queue.Enqueue(new EndingStep(EndingStepKind.ScrollFbp, FbpId: 72, ScrollSpeed: 0x0F, ScrollDown: true));

        queue.Enqueue(new EndingStep(EndingStepKind.ShowFbp, FbpId: 71, FadeSpeed: 7));
        // ending.c:144: WIN95 chunk 68 skips final overwrite blit
        queue.Enqueue(new EndingStep(EndingStepKind.ShowFbp, FbpId: 68, FadeSpeed: 7, SkipFinalBlit: true));

        queue.Enqueue(new EndingStep(EndingStepKind.SetEffectSprite, MgoSpriteId: 0));
        queue.Enqueue(new EndingStep(EndingStepKind.ShowFbp, FbpId: 68, FadeSpeed: 6, SkipFinalBlit: true));

        queue.Enqueue(new EndingStep(EndingStepKind.WaitForAnyKey));
        queue.Enqueue(new EndingStep(EndingStepKind.StopMusic, FadeSeconds: 1));
        queue.Enqueue(new EndingStep(EndingStepKind.Delay, DelayMs: 500));
    }

    private void EnqueueBuiltinCreditsFallback()
    {
        // ending.c:487-511 (WIN95 credits scroll when 6.avi is absent; PAL_AdditionalCredits excluded)
        if (avi5Played)
        {
            queue.Enqueue(new EndingStep(EndingStepKind.ClearNeedToFadeIn));
            queue.Enqueue(new EndingStep(EndingStepKind.SetPalette, PaletteId: 5, NightPalette: false));
            queue.Enqueue(new EndingStep(EndingStepKind.SetEffectSprite, MgoSpriteId: 0));
        }

        queue.Enqueue(new EndingStep(EndingStepKind.PlayCdOrMusic, CdTrack: 13, MusicId: 9, LoopMusic: true, FadeSeconds: 0));
        for (int fbpId = 67; fbpId >= 59; fbpId--)
        {
            queue.Enqueue(new EndingStep(EndingStepKind.ScrollFbp, FbpId: fbpId, ScrollSpeed: 0x0F, ScrollDown: true));
        }

        queue.Enqueue(new EndingStep(EndingStepKind.StopMusic, FadeSeconds: 6));
        queue.Enqueue(new EndingStep(EndingStepKind.FadeOut, FadeSpeed: 3,
            Transition: ScreenTransitionSpec.FadeOut(delay: 3, paletteId: 5, nightPalette: false)));
    }
}
