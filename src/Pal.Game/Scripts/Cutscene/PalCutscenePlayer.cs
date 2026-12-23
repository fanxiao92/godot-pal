using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Cutscene;
using Pal.Core.State;
using Pal.Game.Profiles;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Cutscene;

/// <summary>Overlay placement for compositing an 8-bit indexed MGO sprite frame onto the 320x200 cutscene buffer.</summary>
public readonly record struct CutsceneSpriteOverlay(PalCutsceneSpriteFrame Frame, int X, int Y);

/// <summary>Route C cutscene player (M9-9 #314):
/// - Consumes M9-7's single 64 KB 8-bit indexed canvas (<see cref="IndexedCanvas64K"/>),
///   <see cref="RngPlaybackSession"/>, and <see cref="EndingSequenceSession"/>;
/// - Routes all RNG/FBP/MGO-overlay frames uniformly through M9-4's <see cref="PalOffscreenCompositor"/>
///   256x1 RGBA8 LUT and wave pipeline;
/// - Handles optional VideoStreamTheora (.ogv) playback with automatic graceful fallback to built-in
///   RNG/FBP/Splash whenever ffmpeg/AVI/OGV is absent or running under --headless.</summary>
public sealed class PalCutscenePlayer : IDisposable
{
    public const int DefaultMaxAviFallbackNames = 64;

    private static readonly int[] InterleavedPhaseOrder = [0, 3, 1, 5, 2, 4];

    private readonly PalOffscreenCompositor compositor;
    private readonly NativeCutsceneManifest? manifest;
    private readonly string? videoDirectory;
    private ImageTexture? canvasTexture;
    private readonly PalRg8FrameBuffer canvasRg8Buffer = new();
    private readonly PalRg8FrameBuffer foregroundRg8Buffer = new();
    private ImageTexture? foregroundTexture;
    private byte[]? foregroundAlpha;
    private readonly byte[] compositeScratch = new byte[IndexedCanvas64K.ByteLength];
    private readonly List<string> aviFallbackNames = new();
    private readonly HashSet<string> aviFallbackSet = new(StringComparer.OrdinalIgnoreCase);
    private int maxAviFallbackNames;

    private VideoStreamPlayer? videoPlayer;
    private bool activeVideoPlaying;
    private bool activeVideoFinished;
    private string? activeVideoName;
    private bool endingAviActive;

    private RngPlaybackSession? activeRngSession;
    private ScreenTransitionSession? rngFade;
    private IndexedCanvas64K? activeRngCanvas;
    private int activeRngMovieId = -1;

    // Ending sequence state
    private EndingSequenceSession? endingSession;
    private IndexedCanvas64K? endingCanvas;
    private AudioStateMachine? endingAudio;
    private Func<int, bool, PaletteRgb[]>? endingPaletteLoader;
    private RngPlaybackSession? endingRngSession;
    private ScreenTransitionSession? endingTransitionSession;
    private byte[]? endingFbpTarget;
    private int endingFbpPass;
    private int endingFbpPhase;
    private int endingFbpAccumMs;
    private int endingScrollLine;
    private int endingScrollAccumMs;
    private int endingAnimStep;
    private long endingAnimElapsedMs;
    private int endingDelayRemainingMs;
    private int endingEffectSpriteId;
    private int endingEffectFrame;
    private ScreenTransitionSpec? pendingEndingFadeIn;
    private bool disposed;

    public NativeCutsceneManifest? Manifest => manifest;
    public bool IsOverlayVisible { get; private set; }
    public bool IsVideoPlaying => activeVideoPlaying;
    public string? ActiveVideoName => activeVideoName;
    public VideoStreamPlayer? VideoPlayer => videoPlayer;

    /// <summary>Pauses or resumes active cutscene video playback during hard pause or lifecycle suspend.</summary>
    public void SetVideoPaused(bool paused)
    {
        if (videoPlayer is not null && GodotObject.IsInstanceValid(videoPlayer) && activeVideoPlaying)
            videoPlayer.Paused = paused;
    }
    public int ActiveRngMovieId => activeRngMovieId;
    public bool IsRngPlaying => rngFade is not null || activeRngSession is { IsCompleted: false };
    public bool IsRngFadingIn => rngFade is not null;
    public bool IsEndingActive => endingSession is { IsCompleted: false };
    public bool IsEndingCompleted => endingSession is { IsCompleted: true };
    public bool WaitingForEndingKey => endingSession?.CurrentStep?.Kind == EndingStepKind.WaitForAnyKey;
    public int EndingStepsExecuted { get; private set; }
    public int RngFramesPresented { get; private set; }
    public int FbpFramesPresented { get; private set; }
    public int MaxAviFallbackNames
    {
        get => maxAviFallbackNames;
        set
        {
            if (value < 1)
                throw new ArgumentOutOfRangeException(nameof(value), "MaxAviFallbackNames must be at least 1.");
            maxAviFallbackNames = value;
            TrimAviFallbackNames();
        }
    }
    public byte[]? CanvasRg8Buffer => canvasRg8Buffer.Buffer;
    public byte[]? ForegroundRg8Buffer => compositor.FullScreenOverlayUsesWave && compositor.ForegroundCommandCount > 0
        ? foregroundRg8Buffer.Buffer : null;
    public Image? CanvasRg8Image => canvasRg8Buffer.Image;
    public IReadOnlyList<string> AviFallbackNames => aviFallbackNames;
    public EndingSequenceSession? EndingSession => endingSession;

    public PalCutscenePlayer(
        PalOffscreenCompositor compositor,
        NativeCutsceneManifest? manifest = null,
        string? videoDirectory = null,
        int maxAviFallbackNames = DefaultMaxAviFallbackNames)
    {
        if (maxAviFallbackNames < 1)
            throw new ArgumentOutOfRangeException(nameof(maxAviFallbackNames), "MaxAviFallbackNames must be at least 1.");
        this.compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        this.manifest = manifest;
        this.videoDirectory = videoDirectory;
        this.maxAviFallbackNames = maxAviFallbackNames;
    }

    private void RecordAviFallback(string aviName)
    {
        if (!aviFallbackSet.Add(aviName))
            return;

        aviFallbackNames.Add(aviName);
        TrimAviFallbackNames();
    }

    private void TrimAviFallbackNames()
    {
        while (aviFallbackNames.Count > maxAviFallbackNames)
        {
            string oldest = aviFallbackNames[0];
            aviFallbackNames.RemoveAt(0);
            aviFallbackSet.Remove(oldest);
        }
    }

    private ImageTexture EnsureCanvasTexture()
    {
        canvasTexture ??= PalIndexedTextureFactory.CreateRg8FromIndices(
            IndexedCanvas64K.Width,
            IndexedCanvas64K.Height,
            compositeScratch);
        return canvasTexture;
    }

    /// <summary>Starts real <see cref="VideoStreamPlayer"/> playback for a prepared WIN95 .ogv ("1.avi".."6.avi").
    /// Returns true only when non-headless, the .ogv exists, and <see cref="VideoStreamPlayer.Play"/> starts playing;
    /// otherwise records the fallback name and returns false so callers seamlessly fall back to built-in RNG/FBP/Splash.</summary>
    public bool TryStartAviPlayback(string aviName, out string? resolvedUri)
    {
        StopVideoPlayback();
        if (!PalCutsceneVideoHelper.TryResolveVideoStream(aviName, videoDirectory, out resolvedUri, out VideoStreamTheora? stream)
            || stream is null)
        {
            RecordAviFallback(aviName);
            return false;
        }

        var playerNode = EnsureVideoPlayer();
        activeVideoFinished = false;
        activeVideoName = aviName;
        playerNode.Stream = stream;
        playerNode.Visible = true;
        playerNode.Play();
        if (!playerNode.IsPlaying())
        {
            StopVideoPlayback();
            RecordAviFallback(aviName);
            return false;
        }

        activeVideoPlaying = true;
        return true;
    }

    /// <summary>Polls active <see cref="VideoStreamPlayer"/> playback and stops it on completion or skip.
    /// Returns true once playback has finished (or if no video is playing).</summary>
    public bool UpdateVideoPlayback(bool skipRequested)
    {
        if (!activeVideoPlaying)
            return true;

        bool finished = skipRequested
            || activeVideoFinished
            || videoPlayer is null
            || !GodotObject.IsInstanceValid(videoPlayer)
            || !videoPlayer.IsPlaying();

        if (!finished)
            return false;

        StopVideoPlayback();
        return true;
    }

    /// <summary>Stops and hides the active <see cref="VideoStreamPlayer"/> without disposing Godot RefCounted streams.</summary>
    public void StopVideoPlayback()
    {
        activeVideoPlaying = false;
        activeVideoFinished = false;
        activeVideoName = null;
        if (videoPlayer is not null && GodotObject.IsInstanceValid(videoPlayer))
        {
            if (videoPlayer.IsPlaying())
                videoPlayer.Stop();
            videoPlayer.Visible = false;
            videoPlayer.Stream = null;
        }
    }

    private VideoStreamPlayer EnsureVideoPlayer()
    {
        if (videoPlayer is not null && GodotObject.IsInstanceValid(videoPlayer))
            return videoPlayer;

        videoPlayer = new VideoStreamPlayer
        {
            Name = "CutsceneVideoPlayer",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            Expand = true,
            Visible = false,
            ZIndex = 10,
        };
        videoPlayer.Finished += OnVideoFinished;
        compositor.AddChild(videoPlayer);
        return videoPlayer;
    }

    private void OnVideoFinished()
    {
        activeVideoFinished = true;
    }

    /// <summary>Uploads raw 64 KB 8-bit indexed pixels directly to the Route C compositor overlay.
    /// When <paramref name="applyWave"/> is true, routes through <c>BgIndexViewport</c> before <c>BgWaveRect</c>.</summary>
    public void PresentIndices(ReadOnlySpan<byte> indices, bool applyWave = false)
    {
        var texture = EnsureCanvasTexture();
        canvasRg8Buffer.UpdateTexture(
            texture,
            IndexedCanvas64K.Width,
            IndexedCanvas64K.Height,
            indices);
        compositor.SetFullScreenIndexedOverlay(texture, colorShift: 0, applyWave: applyWave);
        IsOverlayVisible = true;
    }

    /// <summary>Uploads the authoritative 64 KB cutscene canvas to the Route C compositor overlay.</summary>
    public void PresentCanvas(IndexedCanvas64K canvas, bool applyWave = false)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        PresentIndices(canvas.Pixels, applyWave);
    }

    /// <summary>Composites one or more 8-bit indexed MGO sprite frames (respecting Alpha != 0)
    /// onto a 320x200 base indexed buffer and uploads the result through the Route C LUT overlay.</summary>
    public void PresentWithSprites(ReadOnlySpan<byte> baseIndices, params CutsceneSpriteOverlay[] overlays) =>
        PresentWithSprites(baseIndices, applyWave: false, overlays);

    /// <summary>Wave only the base indices. Draw clipped, alpha-masked overlays after the wave.</summary>
    public void PresentWithSprites(ReadOnlySpan<byte> baseIndices, bool applyWave, params CutsceneSpriteOverlay[] overlays)
    {
        if (baseIndices.Length != IndexedCanvas64K.ByteLength)
            throw new ArgumentException($"Expected {IndexedCanvas64K.ByteLength} base index bytes.", nameof(baseIndices));

        if (applyWave)
        {
            PresentIndices(baseIndices, applyWave: true);
            if (overlays.Length == 0) return;
            foregroundAlpha ??= new byte[IndexedCanvas64K.ByteLength];
            Array.Clear(foregroundAlpha);
        }
        else baseIndices.CopyTo(compositeScratch);

        foreach (var overlay in overlays)
            BlitSpriteToBuffer(compositeScratch, overlay.Frame, overlay.X, overlay.Y, applyWave ? foregroundAlpha : null);

        if (!applyWave)
        {
            PresentIndices(compositeScratch);
            return;
        }
        foregroundTexture ??= PalIndexedTextureFactory.CreateRg8FromIndices(
            IndexedCanvas64K.Width, IndexedCanvas64K.Height, compositeScratch, foregroundAlpha);
        foregroundRg8Buffer.UpdateTexture(foregroundTexture, IndexedCanvas64K.Width, IndexedCanvas64K.Height,
            compositeScratch, foregroundAlpha);
        compositor.SetCutsceneForeground(foregroundTexture);
    }

    /// <summary>Loads an FBP image from the cutscene manifest, blits it onto <paramref name="canvas"/>,
    /// and presents it via Route C. Returns false if the FBP ID is not in the manifest.</summary>
    public bool ShowFbpImmediate(int fbpId, IndexedCanvas64K canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var fbp = manifest?.LoadFbpImage(fbpId);
        if (fbp is null) return false;

        canvas.BlitFbp(fbp.Indices);
        PresentCanvas(canvas);
        PalAssetConsumptionProbe.RecordFullscreenFbp(fbpId);
        FbpFramesPresented++;
        return true;
    }

    /// <summary>Hides the full-screen cutscene overlay, returning visibility to the underlying scene/map.</summary>
    public void ClearOverlay()
    {
        compositor.SetFullScreenIndexedOverlay(null);
        IsOverlayVisible = false;
    }

    /// <summary>Resets all playback sessions, counters, video state, overlay, and recorded AVI fallbacks
    /// back to a pristine baseline (used when returning to Title Menu or starting a fresh New Game).</summary>
    public void Reset()
    {
        StopVideoPlayback();
        if (GodotObject.IsInstanceValid(compositor))
            ClearOverlay();
        else
            IsOverlayVisible = false;

        aviFallbackNames.Clear();
        aviFallbackSet.Clear();
        manifest?.ClearTransientCache();
        activeRngSession = null;
        rngFade = null;
        activeRngCanvas = null;
        activeRngMovieId = -1;

        endingSession = null;
        endingCanvas = null;
        endingAudio = null;
        endingPaletteLoader = null;
        ResetEndingStepState();
        endingEffectSpriteId = 0;
        endingEffectFrame = 0;
        pendingEndingFadeIn = null;

        EndingStepsExecuted = 0;
        RngFramesPresented = 0;
        FbpFramesPresented = 0;
        Array.Clear(compositeScratch);
    }

    /// <summary>Starts 0x0037 playRng playback onto the shared 64 KB canvas.
    /// Returns true if an active playback session is running, or false if the movie is absent/empty.</summary>
    public bool StartRngPlayback(RngPlaybackSpec spec, IndexedCanvas64K canvas, bool needToFadeIn,
        PaletteRgb[]? fadeTarget = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(canvas);

        activeRngSession = null;
        rngFade = null;
        activeRngCanvas = canvas;
        activeRngMovieId = spec.RngId;

        var movie = manifest?.LoadRngMovie(spec.RngId);
        if (movie is null || movie.FrameCount == 0)
        {
            // Missing or empty movie: keep canvas presented and complete immediately.
            PresentCanvas(canvas);
            return false;
        }

        activeRngSession = new RngPlaybackSession(spec, movie.GetFrameBytecodes(), canvas, needToFadeIn);
        PalAssetConsumptionProbe.RecordCutsceneRng(spec.RngId);
        var initial = activeRngSession.Advance(0);
        if (initial.FramesRendered > 0)
            RngFramesPresented += initial.FramesRendered;
        PresentCanvas(canvas);
        if (initial.FadeInRequested)
            rngFade = BeginFadeIn(fadeTarget ?? compositor.Palette.CopyActivePalette());
        return IsRngPlaying;
    }

    private ScreenTransitionSession BeginFadeIn(PaletteRgb[] target, ScreenTransitionSpec? spec = null)
    {
        var fade = ScreenTransitionSession.Start(spec ?? ScreenTransitionSpec.FadeIn(1, 0, false), targetPalette: target);
        compositor.Palette.SetPalette(fade.CurrentPalette);
        return fade;
    }

    // Only time left after PAL_FadeIn belongs to the frame clock.
    private bool AdvanceFadeIn(ref ScreenTransitionSession? fade, ref int deltaMs)
    {
        if (fade is null) return true;
        int elapsed = Math.Min(deltaMs, fade.Spec.TotalDurationMs - fade.ElapsedMs);
        deltaMs -= elapsed;
        if (fade.Advance(elapsed).PaletteChanged) compositor.Palette.SetPalette(fade.CurrentPalette);
        if (!fade.IsCompleted) return false;
        fade = null;
        return true;
    }

    /// <summary>Advances active 0x0037 playRng playback by explicit milliseconds.</summary>
    public RngPlaybackStepResult AdvanceRngPlayback(int deltaMs)
    {
        if (activeRngSession is null || activeRngCanvas is null)
            return new RngPlaybackStepResult(0, -1, false, true);

        deltaMs = Math.Max(0, deltaMs);
        if (!AdvanceFadeIn(ref rngFade, ref deltaMs))
            return new RngPlaybackStepResult(0, activeRngSession.LastRenderedFrame, false, false);
        var step = activeRngSession.Advance(deltaMs);
        if (step.FramesRendered > 0)
        {
            RngFramesPresented += step.FramesRendered;
            PresentCanvas(activeRngCanvas);
        }

        if (step.Completed)
            activeRngSession = null;

        return step;
    }

    /// <summary>Stops active 0x0037 playRng playback immediately (e.g. player skip via confirm/cancel).</summary>
    public void StopRngPlayback()
    {
        if (rngFade is not null)
        {
            rngFade.CompleteImmediately();
            compositor.Palette.SetPalette(rngFade.CurrentPalette);
            rngFade = null;
        }
        activeRngSession = null;
    }

    /// <summary>Starts executing a WIN95 0x00A0 <see cref="EndingSequenceSession"/>.</summary>
    public void StartEnding(
        EndingSequenceSession session,
        IndexedCanvas64K canvas,
        AudioStateMachine audio,
        Func<int, bool, PaletteRgb[]> paletteLoader)
    {
        endingSession = session ?? throw new ArgumentNullException(nameof(session));
        endingCanvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        endingAudio = audio ?? throw new ArgumentNullException(nameof(audio));
        endingPaletteLoader = paletteLoader ?? throw new ArgumentNullException(nameof(paletteLoader));
        ResetEndingStepState();
        endingEffectSpriteId = 0;
        endingEffectFrame = 0;
        pendingEndingFadeIn = null;
        EndingStepsExecuted = 0;
    }

    /// <summary>Advances the active <see cref="EndingSequenceSession"/> by explicit milliseconds.
    /// Returns true once the ending sequence reaches <see cref="EndingSequenceSession.IsCompleted"/>.</summary>
    public bool AdvanceEnding(int deltaMs, bool anyKeyPressed)
    {
        if (endingSession is null || endingCanvas is null || endingAudio is null || endingPaletteLoader is null)
            return false;

        int remainingMs = Math.Max(0, deltaMs);
        int safetyGuard = 0;

        while (!endingSession.IsCompleted && safetyGuard++ < 128)
        {
            EndingStep step = endingSession.CurrentStep!;
            if (!StepEndingCurrent(step, ref remainingMs, ref anyKeyPressed))
                break;
        }

        return endingSession.IsCompleted;
    }

    private bool StepEndingCurrent(EndingStep step, ref int deltaMs, ref bool anyKeyPressed)
    {
        var session = endingSession!;
        var canvas = endingCanvas!;
        var audio = endingAudio!;
        var paletteLoader = endingPaletteLoader!;

        switch (step.Kind)
        {
            case EndingStepKind.PlayAvi:
            {
                if (!endingAviActive)
                {
                    if (TryStartAviPlayback(step.AviName ?? "", out _))
                    {
                        endingAviActive = true;
                        return false;
                    }
                    // Under --headless, missing OGV, or Play() failure -> built-in WIN95 fallback.
                    CompleteEndingStep(succeeded: false);
                    return true;
                }

                if (!UpdateVideoPlayback(skipRequested: anyKeyPressed))
                    return false;

                anyKeyPressed = false;
                endingAviActive = false;
                CompleteEndingStep(succeeded: true);
                return true;
            }

            case EndingStepKind.PlayCdOrMusic:
            {
                audio.ApplyPlayCdMusic(step.CdTrack, step.MusicId);
                CompleteEndingStep(succeeded: audio.CdTrack == step.CdTrack);
                return true;
            }

            case EndingStepKind.PlayMusic:
                audio.PlayMusic(step.MusicId, step.LoopMusic, step.FadeSeconds);
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.StopMusic:
                audio.ApplyStopMusic(step.FadeSeconds);
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.SetEffectSprite:
                endingEffectSpriteId = step.MgoSpriteId;
                endingEffectFrame = 0;
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.SetPalette:
                pendingEndingFadeIn = null;
                compositor.Palette.SetPalette(paletteLoader(step.PaletteId, step.NightPalette));
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.SetPaletteDeferred:
                pendingEndingFadeIn = step.NeedToFadeIn ? step.Transition : null;
                if (!step.NeedToFadeIn)
                    compositor.Palette.SetPalette(paletteLoader(step.PaletteId, step.NightPalette));
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.ClearNeedToFadeIn:
                pendingEndingFadeIn = null;
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.ClearScreen:
                canvas.Clear(0);
                PresentCanvas(canvas);
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.BackupScreen:
                canvas.Backup();
                compositor.BackupScreen();
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.PlayRng:
            {
                if (endingRngSession is null)
                {
                    var spec = step.RngSpec!;
                    var movie = manifest?.LoadRngMovie(spec.RngId);
                    if (movie is null || movie.FrameCount == 0)
                    {
                        CompleteEndingStep(succeeded: true);
                        return true;
                    }
                    endingRngSession = new RngPlaybackSession(spec, movie.GetFrameBytecodes(), canvas, pendingEndingFadeIn is not null);
                    if (pendingEndingFadeIn is { } reveal && endingRngSession.Advance(0).FadeInRequested)
                    {
                        pendingEndingFadeIn = null;
                        RngFramesPresented++;
                        PresentCanvas(canvas);
                        endingTransitionSession = BeginFadeIn(paletteLoader(reveal.PaletteId, reveal.TargetNightPalette), reveal);
                    }
                }

                if (!AdvanceFadeIn(ref endingTransitionSession, ref deltaMs)) return false;
                var result = endingRngSession.Advance(deltaMs);
                deltaMs = 0;
                if (result.FramesRendered > 0)
                {
                    RngFramesPresented += result.FramesRendered;
                    PresentCanvas(canvas);
                }
                if (result.Completed)
                {
                    CompleteEndingStep(succeeded: true);
                    return true;
                }
                return false;
            }

            case EndingStepKind.ShowFbp:
            {
                if (endingFbpTarget is null)
                {
                    var fbp = manifest?.LoadFbpImage(step.FbpId);
                    if (fbp is null)
                    {
                        CompleteEndingStep(succeeded: true);
                        return true;
                    }
                    endingFbpTarget = fbp.Indices;
                    endingFbpPass = 0;
                    endingFbpPhase = 0;
                    endingFbpAccumMs = 0;

                    if (step.FadeSpeed <= 0)
                    {
                        canvas.BlitFbp(endingFbpTarget);
                        PresentEndingWithEffectSprite(canvas);
                        FbpFramesPresented++;
                        CompleteEndingStep(succeeded: true);
                        return true;
                    }
                }

                int stepIntervalMs = Math.Max(1, step.FadeSpeed);
                endingFbpAccumMs += deltaMs;
                deltaMs = 0;

                while (endingFbpPass < 16 && endingFbpAccumMs >= stepIntervalMs)
                {
                    endingFbpAccumMs -= stepIntervalMs;
                    canvas.BlendFbpInterleavedStep(endingFbpTarget, endingFbpPass, InterleavedPhaseOrder[endingFbpPhase]);
                    endingFbpPhase++;
                    if (endingFbpPhase >= 6)
                    {
                        endingFbpPhase = 0;
                        endingFbpPass++;
                        endingEffectFrame++;
                    }
                }

                PresentEndingWithEffectSprite(canvas);
                FbpFramesPresented++;

                if (endingFbpPass >= 16)
                {
                    if (!step.SkipFinalBlit)
                    {
                        canvas.BlitFbp(endingFbpTarget);
                        PresentEndingWithEffectSprite(canvas);
                    }
                    CompleteEndingStep(succeeded: true);
                    return true;
                }
                return false;
            }

            case EndingStepKind.ScrollFbp:
            {
                if (endingFbpTarget is null)
                {
                    var fbp = manifest?.LoadFbpImage(step.FbpId);
                    if (fbp is null)
                    {
                        CompleteEndingStep(succeeded: true);
                        return true;
                    }
                    canvas.Backup();
                    endingFbpTarget = fbp.Indices;
                    endingScrollLine = 0;
                    endingScrollAccumMs = 0;
                }

                int intervalMs = Math.Max(1, 800 / Math.Max(1, step.ScrollSpeed));
                endingScrollAccumMs += deltaMs;
                deltaMs = 0;

                while (endingScrollLine < 220 && endingScrollAccumMs >= intervalMs)
                {
                    endingScrollAccumMs -= intervalMs;
                    endingScrollLine++;
                    int clampedLine = Math.Min(endingScrollLine, IndexedCanvas64K.Height);
                    canvas.ScrollFbpStep(endingFbpTarget, clampedLine, step.ScrollDown);
                    endingEffectFrame++;
                }

                PresentEndingWithEffectSprite(canvas);
                FbpFramesPresented++;

                if (endingScrollLine >= 220)
                {
                    CompleteEndingStep(succeeded: true);
                    return true;
                }
                return false;
            }

            case EndingStepKind.PlayEndingAnimation:
            {
                var upper = manifest?.LoadFbpImage(step.UpperFbpId);
                var lower = manifest?.LoadFbpImage(step.LowerFbpId);
                if (upper is null || lower is null)
                {
                    CompleteEndingStep(succeeded: true);
                    return true;
                }

                if (pendingEndingFadeIn is { } reveal)
                {
                    pendingEndingFadeIn = null;
                    endingTransitionSession = BeginFadeIn(paletteLoader(reveal.PaletteId, reveal.TargetNightPalette), reveal);
                }
                AdvanceFadeIn(ref endingTransitionSession, ref deltaMs);
                int totalSteps = Math.Max(1, step.StepCount);
                int intervalMs = Math.Max(1, step.StepIntervalMs);
                endingAnimElapsedMs += deltaMs;
                deltaMs = 0;
                long elapsedSteps = endingAnimElapsedMs / intervalMs;
                int frame = (int)Math.Min(elapsedSteps, totalSteps - 1);
                if (frame != endingAnimStep)
                {
                    endingAnimStep = frame;
                    canvas.ScrollFbpStep(lower.Indices, upper.Indices, frame / 2, scrollDown: true);
                    compositor.SetWave(step.WaveLevel, frame & 31);
                    PresentEndingLayers(step, canvas, frame);
                }
                if (elapsedSteps < totalSteps) return false;

                // Keep the last composition on screen through ColorFade. There is no frame 400.
                compositor.SetWave(0, 0);
                CompleteEndingStep(succeeded: true);
                return true;
            }

            case EndingStepKind.FadeOut:
            case EndingStepKind.FadeIn:
            case EndingStepKind.ColorFade:
            {
                if (step.Transition is null)
                {
                    CompleteEndingStep(succeeded: true);
                    return true;
                }

                if (endingTransitionSession is null)
                {
                    var src = compositor.Palette.CopyActivePalette();
                    var dst = paletteLoader(step.Transition.PaletteId, step.Transition.TargetNightPalette);
                    endingTransitionSession = ScreenTransitionSession.Start(step.Transition, src, dst);
                    compositor.Palette.SetPalette(endingTransitionSession.CurrentPalette);
                }

                var result = endingTransitionSession.Advance(deltaMs);
                deltaMs = 0;
                if (result.PaletteChanged)
                    compositor.Palette.SetPalette(endingTransitionSession.CurrentPalette);

                if (result.Completed)
                {
                    CompleteEndingStep(succeeded: true);
                    return true;
                }
                return false;
            }

            case EndingStepKind.WaitForAnyKey:
                if (!anyKeyPressed)
                    return false;
                anyKeyPressed = false;
                CompleteEndingStep(succeeded: true);
                return true;

            case EndingStepKind.Delay:
                if (endingDelayRemainingMs <= 0)
                    endingDelayRemainingMs = Math.Max(0, step.DelayMs);
                if (deltaMs >= endingDelayRemainingMs)
                {
                    deltaMs -= endingDelayRemainingMs;
                    endingDelayRemainingMs = 0;
                    CompleteEndingStep(succeeded: true);
                    return true;
                }
                endingDelayRemainingMs -= deltaMs;
                deltaMs = 0;
                return false;

            default:
                CompleteEndingStep(succeeded: true);
                return true;
        }
    }

    private void PresentEndingLayers(EndingStep step, IndexedCanvas64K canvas, int frame)
    {
        var overlays = new List<CutsceneSpriteOverlay>(3);
        // The first two frames are adjacent strips of one scrolling foreground, not a cycle.
        if (manifest?.LoadMgoSprite(step.BeastMgoSpriteId) is { FrameCount: > 0 } strips)
        {
            overlays.Add(new(strips.GetFrame(0), 0, frame - 2 * IndexedCanvas64K.Height));
            if (strips.FrameCount > 1)
                overlays.Add(new(strips.GetFrame(1), 0, frame - IndexedCanvas64K.Height));
        }
        if (manifest?.LoadMgoSprite(step.GirlMgoSpriteId) is { FrameCount: > 0 } rising)
        {
            int y = Math.Max(80, 180 - (frame + 1) / 2);
            overlays.Add(new(rising.GetFrame(frame % Math.Min(4, rising.FrameCount)), 220, y));
        }
        PresentWithSprites(canvas.Pixels, step.WaveLevel > 0, overlays.ToArray());
    }

    private void PresentEndingWithEffectSprite(IndexedCanvas64K canvas)
    {
        if (endingEffectSpriteId > 0 && manifest?.LoadMgoSprite(endingEffectSpriteId) is { FrameCount: > 0 } sprite)
        {
            var frame = sprite.GetFrame(endingEffectFrame % sprite.FrameCount);
            PresentWithSprites(canvas.Pixels, new CutsceneSpriteOverlay(frame, 0, 0));
        }
        else
        {
            PresentCanvas(canvas);
        }
    }

    private void CompleteEndingStep(bool succeeded)
    {
        ResetEndingStepState();
        EndingStepsExecuted++;
        endingSession!.AcknowledgeStep(succeeded);
    }

    private void ResetEndingStepState()
    {
        endingAviActive = false;
        endingRngSession = null;
        endingTransitionSession = null;
        endingFbpTarget = null;
        endingFbpPass = 0;
        endingFbpPhase = 0;
        endingFbpAccumMs = 0;
        endingScrollLine = 0;
        endingScrollAccumMs = 0;
        endingAnimStep = -1;
        endingAnimElapsedMs = 0;
        endingDelayRemainingMs = 0;
    }

    private static void BlitSpriteToBuffer(byte[] destination, PalCutsceneSpriteFrame frame, int originX, int originY, byte[]? alpha)
    {
        ReadOnlySpan<byte> srcIndices = frame.Indices.Span;
        ReadOnlySpan<byte> srcAlpha = frame.Alpha.Span;
        for (int row = 0; row < frame.Height; row++)
        {
            int dstY = originY + row;
            if ((uint)dstY >= IndexedCanvas64K.Height) continue;
            int dstRowStart = dstY * IndexedCanvas64K.Width;
            int srcRowStart = row * frame.Width;
            for (int col = 0; col < frame.Width; col++)
            {
                int dstX = originX + col;
                if ((uint)dstX >= IndexedCanvas64K.Width) continue;
                int srcPos = srcRowStart + col;
                if (srcAlpha[srcPos] == 0) continue;
                destination[dstRowStart + dstX] = srcIndices[srcPos];
                if (alpha is not null) alpha[dstRowStart + dstX] = 255;
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        StopVideoPlayback();
        if (videoPlayer is not null && GodotObject.IsInstanceValid(videoPlayer))
        {
            videoPlayer.Finished -= OnVideoFinished;
            videoPlayer.GetParent()?.RemoveChild(videoPlayer);
            videoPlayer.Free();
        }
        videoPlayer = null;
        if (GodotObject.IsInstanceValid(compositor))
            compositor.SetFullScreenIndexedOverlay(null);
        // Drop C# reference so Godot's RefCounted lifecycle releases the texture safely without racing GC finalizers.
        canvasRg8Buffer.Dispose();
        canvasTexture = null;
        foregroundRg8Buffer.Dispose();
        foregroundTexture = null;
        foregroundAlpha = null;
    }
}
