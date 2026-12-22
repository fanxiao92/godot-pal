using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Cutscene;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Profiles;
using Pal.Game.Rendering;

namespace Pal.Game.Cutscene;

/// <summary>Phases of the WIN95 (98 柔情版) startup intro and Title Main Menu sequence (main.c:178-456, uigame.c:83-238).</summary>
public enum TitleMenuPhase
{
    Inactive,
    IntroLogo,
    IntroTitleSplash,
    MainMenu,
    LoadSlotSelect,
    NewGameIntro,
    Playing
}

/// <summary>WIN95 Title Main Menu option indices ("新的故事" / "旧的回忆").</summary>
public enum TitleMenuOption
{
    NewGame = 0,
    LoadGame = 1
}

/// <summary>Read-only observable snapshot of the Title Main Menu for deterministic T1/T3 assertions.</summary>
public sealed record TitleMenuSnapshot(
    TitleMenuPhase Phase,
    TitleMenuOption SelectedOption,
    int SelectedLoadSlot,
    bool[] SlotOccupied,
    string? LastLoadError,
    bool HasFbpLogoOrRng6,
    bool HasTitleSplashAssets,
    bool HasMainMenuFbp,
    IReadOnlyList<string> AviFallbacks,
    bool IsPlayingVideo = false,
    int ActivePaletteId = 0,
    int[]? SlotSavedTimes = null);

/// <summary>WIN95 (98 柔情版) intro sequence and Title Main Menu controller (M9-9 #314):
///   1.avi (fallback: RNG 6 trademark splash)
///   -> 2.avi (fallback: FBP 3/4 + white crane MGO 0x49 + title text MGO 0x47)
///   -> Main Menu (FBP 2: "新的故事" -> 3.avi fallback -> New Game; "旧的回忆" -> 5-slot load menu).
/// All visual frames route uniformly through <see cref="PalCutscenePlayer"/> and <see cref="PalOffscreenCompositor"/>.</summary>
public sealed class PalTitleMenuController
{
    public const int TrademarkRngId = 6;
    public const int TrademarkPaletteId = 3; // main.c:199 PAL_SetPalette(3, FALSE)
    public const int TitleSplashPaletteId = 1; // main.c:224 PAL_GetPalette(1, FALSE)
    public const int MainMenuPaletteId = 0; // uigame.c:120 PAL_FadeIn(0, FALSE, 1)
    public const int MainMenuFbpId = 2;
    public const int TitleSplashFbpPrimaryId = 3;
    public const int TitleSplashFbpSecondaryId = 4;
    public const int TitleTextMgoId = 0x47; // 71
    public const int WhiteCraneMgoId = 0x49; // 73
    public const int TitleSplashBgmMusicId = AudioStateMachine.TitleSplashMusicId; // 5 (main.c:46 NUM_RIX_TITLE)
    public const int TitleSplashCdTrack = AudioStateMachine.TitleSplashCdTrack; // 7 (main.c:290)
    public const int MainMenuBgmMusicId = AudioStateMachine.OpeningMenuMusicId; // 4 (ui.h:47 RIX_NUM_OPENINGMENU)
    public const int TitleBgmMusicId = MainMenuBgmMusicId; // 4 (uigame.c:114 PAL_OpeningMenu)
    public const int SlotCount = 5;

    private enum TitleVideoStage { None, Intro1, Intro2, NewGame3 }

    private readonly PalCutscenePlayer player;
    private readonly PalOffscreenCompositor compositor;
    private readonly AudioStateMachine audio;
    private readonly IndexedCanvas64K canvas = new();
    private readonly Func<int, bool> isSlotOccupied;
    private readonly Func<int, int>? getSlotSavedTimes;
    private readonly Func<string, bool> tryStartVideo;
    private readonly Func<bool, bool> updateVideo;
    private readonly Func<int, bool, PaletteRgb[]?>? paletteLoader;
    private readonly List<string> aviFallbacks = new();

    private const int SplashFrameMs = 85;
    private const int SplashFadeMs = 15000;
    private int splashElapsedMs;
    private int splashFrame;
    private readonly (int X, int Y, int Phase)[] splashFlights = new (int, int, int)[9];
    private byte[]? splashUpper;
    private PaletteRgb[]? splashPalette;
    private readonly PaletteRgb[] splashColors = new PaletteRgb[256];
    private bool logoRngStarted;
    private TitleVideoStage activeVideoStage = TitleVideoStage.None;
    private bool[] slotOccupied = new bool[SlotCount];
    private int[] slotSavedTimes = new int[SlotCount];

    public TitleMenuPhase Phase { get; private set; } = TitleMenuPhase.Inactive;
    public TitleMenuOption SelectedOption { get; private set; } = TitleMenuOption.NewGame;
    public int SelectedLoadSlot { get; private set; } = 1;
    public int ActivePaletteId { get; private set; }
    public string? LastLoadError { get; private set; }
    public bool NewGameRequested { get; private set; }
    public int? LoadSlotRequested { get; private set; }
    public bool IsPlayingVideo => activeVideoStage != TitleVideoStage.None;
    public IReadOnlyList<string> AviFallbacks => aviFallbacks;

    public PalTitleMenuController(
        PalCutscenePlayer player,
        PalOffscreenCompositor compositor,
        AudioStateMachine audio,
        Func<int, bool> isSlotOccupied,
        Func<string, bool>? tryStartVideo = null,
        Func<bool, bool>? updateVideo = null,
        Func<int, bool, PaletteRgb[]?>? paletteLoader = null,
        Func<int, int>? getSlotSavedTimes = null)
    {
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        this.audio = audio ?? throw new ArgumentNullException(nameof(audio));
        this.isSlotOccupied = isSlotOccupied ?? throw new ArgumentNullException(nameof(isSlotOccupied));
        this.getSlotSavedTimes = getSlotSavedTimes;
        this.tryStartVideo = tryStartVideo ?? (avi => this.player.TryStartAviPlayback(avi, out _));
        this.updateVideo = updateVideo ?? this.player.UpdateVideoPlayback;
        this.paletteLoader = paletteLoader;
    }

    /// <summary>Starts the full WIN95 intro sequence: 1.avi/RNG 6 -> 2.avi/FBP 3+4+0x49+0x47 -> Main Menu FBP 2.</summary>
    public void StartIntroSequence() => StartIntroSequence(0);

    public void StartIntroSequence(uint randomState)
    {
        // Sample once from an isolated stream. Redrawing or skipping cannot consume gameplay rolls.
        var random = new System.Random(unchecked((int)randomState));
        for (int i = 0; i < splashFlights.Length; i++)
            splashFlights[i] = (random.Next(300, 601), random.Next(81), random.Next(9));
        NewGameRequested = false;
        LoadSlotRequested = null;
        LastLoadError = null;
        SelectedOption = TitleMenuOption.NewGame;
        SelectedLoadSlot = 1;
        splashElapsedMs = 0;
        splashFrame = 0;
        logoRngStarted = false;
        activeVideoStage = TitleVideoStage.None;

        // Step 1: 1.avi -> real VideoStreamPlayer playback if available, else fallback to RNG 6 trademark splash
        if (tryStartVideo("1.avi"))
        {
            Phase = TitleMenuPhase.IntroLogo;
            activeVideoStage = TitleVideoStage.Intro1;
            return;
        }
        aviFallbacks.Add("1.avi");

        if (player.Manifest?.HasRngMovie(TrademarkRngId) == true)
        {
            Phase = TitleMenuPhase.IntroLogo;
            ApplyPalette(TrademarkPaletteId);
            canvas.Clear(0);
            logoRngStarted = player.StartRngPlayback(
                new RngPlaybackSpec(TrademarkRngId, StartFrame: 0, EndFrame: -1, SpeedFps: 16, IsSkippable: true),
                canvas,
                needToFadeIn: false);
            if (!logoRngStarted)
                EnterTitleSplash();
        }
        else
        {
            EnterTitleSplash();
        }
    }

    /// <summary>Enters the Title Main Menu directly (e.g. when returning after 0x00A0 ending completion).</summary>
    public void EnterMainMenu()
    {
        NewGameRequested = false;
        LoadSlotRequested = null;
        LastLoadError = null;
        SelectedOption = TitleMenuOption.NewGame;
        SelectedLoadSlot = 1;
        activeVideoStage = TitleVideoStage.None;
        player.StopVideoPlayback();
        RefreshSlotOccupancy();
        Phase = TitleMenuPhase.MainMenu;
        splashUpper = null;
        splashPalette = null;
        ApplyPalette(MainMenuPaletteId);
        audio.PlayMusic(0, loop: false, fadeSeconds: 0.0);
        audio.EnterTitleMenu();
        RenderMainMenuBackground();
    }

    /// <summary>Marks gameplay active and hides the title menu overlay.</summary>
    public void EnterPlaying()
    {
        Phase = TitleMenuPhase.Playing;
        NewGameRequested = false;
        LoadSlotRequested = null;
        LastLoadError = null;
        activeVideoStage = TitleVideoStage.None;
        player.StopVideoPlayback();
        player.ClearOverlay();
    }

    public void ReportLoadError(string reason)
    {
        LoadSlotRequested = null;
        LastLoadError = reason;
        RefreshSlotOccupancy();
    }

    public void Advance(int deltaMs)
    {
        if (activeVideoStage != TitleVideoStage.None)
        {
            if (updateVideo(false))
                CompleteActiveVideoStage();
            return;
        }

        if (Phase == TitleMenuPhase.IntroLogo)
        {
            if (!logoRngStarted)
            {
                EnterTitleSplash();
                return;
            }
            var step = player.AdvanceRngPlayback(Math.Max(0, deltaMs));
            if (step.Completed)
                EnterTitleSplash();
            return;
        }

        if (Phase == TitleMenuPhase.IntroTitleSplash)
        {
            int previous = splashElapsedMs;
            splashElapsedMs = (int)Math.Min(int.MaxValue, (long)previous + Math.Max(0, deltaMs));
            if (previous < SplashFadeMs && splashElapsedMs != previous) ApplySplashBrightness();
            int nextFrame = splashElapsedMs / SplashFrameMs;
            if (nextFrame == splashFrame) return;
            splashFrame = nextFrame;
            RenderTitleSplash();
        }
    }

    public void PressUp()
    {
        if (Phase == TitleMenuPhase.MainMenu)
        {
            SelectedOption = SelectedOption == TitleMenuOption.NewGame
                ? TitleMenuOption.LoadGame
                : TitleMenuOption.NewGame;
        }
        else if (Phase == TitleMenuPhase.LoadSlotSelect)
        {
            SelectedLoadSlot = SelectedLoadSlot <= 1 ? SlotCount : SelectedLoadSlot - 1;
            LastLoadError = null;
        }
    }

    public void PressDown()
    {
        if (Phase == TitleMenuPhase.MainMenu)
        {
            SelectedOption = SelectedOption == TitleMenuOption.NewGame
                ? TitleMenuOption.LoadGame
                : TitleMenuOption.NewGame;
        }
        else if (Phase == TitleMenuPhase.LoadSlotSelect)
        {
            SelectedLoadSlot = SelectedLoadSlot >= SlotCount ? 1 : SelectedLoadSlot + 1;
            LastLoadError = null;
        }
    }

    public void PressConfirm()
    {
        if (activeVideoStage != TitleVideoStage.None)
        {
            updateVideo(true);
            CompleteActiveVideoStage();
            return;
        }

        switch (Phase)
        {
            case TitleMenuPhase.IntroLogo:
                EnterTitleSplash();
                break;

            case TitleMenuPhase.IntroTitleSplash:
                EnterMainMenu();
                break;

            case TitleMenuPhase.MainMenu:
                if (SelectedOption == TitleMenuOption.NewGame)
                {
                    audio.ApplyStopMusic(0);
                    audio.PlayMusic(0, loop: false, fadeSeconds: 0.0);
                    player.ClearOverlay();
                    // WIN95 New Game plays 3.avi if available before starting Scene 1
                    if (tryStartVideo("3.avi"))
                    {
                        Phase = TitleMenuPhase.NewGameIntro;
                        activeVideoStage = TitleVideoStage.NewGame3;
                        return;
                    }
                    aviFallbacks.Add("3.avi");
                    NewGameRequested = true;
                }
                else
                {
                    RefreshSlotOccupancy();
                    LastLoadError = null;
                    Phase = TitleMenuPhase.LoadSlotSelect;
                }
                break;

            case TitleMenuPhase.LoadSlotSelect:
                LoadSlotRequested = SelectedLoadSlot;
                break;
        }
    }

    public void PressCancel()
    {
        if (activeVideoStage != TitleVideoStage.None)
        {
            updateVideo(true);
            CompleteActiveVideoStage();
            return;
        }

        switch (Phase)
        {
            case TitleMenuPhase.IntroLogo:
                EnterTitleSplash();
                break;

            case TitleMenuPhase.IntroTitleSplash:
                EnterMainMenu();
                break;

            case TitleMenuPhase.LoadSlotSelect:
                LastLoadError = null;
                Phase = TitleMenuPhase.MainMenu;
                break;
        }
    }

    /// <summary>Direct-selection helper for touch UI: selects and confirms a MainMenu option.</summary>
    public bool SelectAndConfirmMainOption(TitleMenuOption option)
    {
        if (Phase != TitleMenuPhase.MainMenu || activeVideoStage != TitleVideoStage.None)
            return false;
        SelectedOption = option;
        PressConfirm();
        return true;
    }

    /// <summary>Direct-selection helper for touch UI: selects and confirms a 1-based LoadSlotSelect slot.</summary>
    public bool SelectAndConfirmLoadSlot(int slot)
    {
        if (Phase != TitleMenuPhase.LoadSlotSelect || activeVideoStage != TitleVideoStage.None
            || slot < 1 || slot > SlotCount)
            return false;
        SelectedLoadSlot = slot;
        LastLoadError = null;
        PressConfirm();
        return true;
    }

    public TitleMenuSnapshot GetSnapshot() => new(
        Phase: Phase,
        SelectedOption: SelectedOption,
        SelectedLoadSlot: SelectedLoadSlot,
        SlotOccupied: (bool[])slotOccupied.Clone(),
        LastLoadError: LastLoadError,
        HasFbpLogoOrRng6: player.Manifest?.HasRngMovie(TrademarkRngId) == true,
        HasTitleSplashAssets: player.Manifest is { } m
            && (m.HasFbpImage(TitleSplashFbpPrimaryId) || m.HasFbpImage(TitleSplashFbpSecondaryId)
                || m.HasMgoSprite(TitleTextMgoId) || m.HasMgoSprite(WhiteCraneMgoId)),
        HasMainMenuFbp: player.Manifest?.HasFbpImage(MainMenuFbpId) == true,
        AviFallbacks: aviFallbacks.ToArray(),
        IsPlayingVideo: IsPlayingVideo,
        ActivePaletteId: ActivePaletteId,
        SlotSavedTimes: (int[])slotSavedTimes.Clone());

    private void CompleteActiveVideoStage()
    {
        var finished = activeVideoStage;
        activeVideoStage = TitleVideoStage.None;
        switch (finished)
        {
            case TitleVideoStage.Intro1:
                EnterTitleSplash();
                break;
            case TitleVideoStage.Intro2:
                EnterMainMenu();
                break;
            case TitleVideoStage.NewGame3:
                NewGameRequested = true;
                break;
        }
    }

    private void EnterTitleSplash()
    {
        logoRngStarted = false;
        splashElapsedMs = 0;
        splashFrame = 0;
        player.StopRngPlayback();
        activeVideoStage = TitleVideoStage.None;

        // Step 2: 2.avi -> real VideoStreamPlayer playback if available, else fallback to FBP 3/4 + white crane 0x49 + title text 0x47
        if (tryStartVideo("2.avi"))
        {
            Phase = TitleMenuPhase.IntroTitleSplash;
            activeVideoStage = TitleVideoStage.Intro2;
            return;
        }
        aviFallbacks.Add("2.avi");

        splashPalette = paletteLoader?.Invoke(TitleSplashPaletteId, false);
        // PAL_SplashScreen returns before starting music or waiting for input if PAT 1 is absent.
        if (paletteLoader is not null && splashPalette is null)
        {
            EnterMainMenu();
            return;
        }
        Phase = TitleMenuPhase.IntroTitleSplash;
        ActivePaletteId = TitleSplashPaletteId;
        ApplySplashBrightness();
        var upper = player.Manifest?.LoadFbpImage(TitleSplashFbpPrimaryId);
        var lower = player.Manifest?.LoadFbpImage(TitleSplashFbpSecondaryId);
        splashUpper = upper?.Indices;
        if ((lower ?? upper) is { } first) canvas.BlitFbp(first.Indices);
        else canvas.Clear();
        canvas.Backup();
        audio.EnterTitleSplash();
        RenderTitleSplash();
    }

    private void ApplyPalette(int paletteId)
    {
        ActivePaletteId = paletteId;
        if (paletteLoader is not null)
            compositor.Palette.SetPalette(paletteLoader(paletteId, false)
                ?? throw new InvalidOperationException($"Required title palette {paletteId} is absent."));
    }

    private void ApplySplashBrightness()
    {
        if (splashPalette is null) return;
        int elapsed = Math.Min(splashElapsedMs, SplashFadeMs);
        byte Scale(byte channel) => (byte)(channel * elapsed / SplashFadeMs);
        for (int i = 0; i < splashColors.Length; i++)
        {
            var color = splashPalette[i];
            splashColors[i] = new(Scale(color.R), Scale(color.G), Scale(color.B));
        }
        compositor.Palette.SetPalette(splashColors);
    }

    private void RenderTitleSplash()
    {
        // The first draw has already scrolled one row; the last lower row stays visible.
        int rows = Math.Min(splashFrame + 1, IndexedCanvas64K.Height - 1);
        if (splashUpper is not null) canvas.ScrollFbpStep(splashUpper, rows, scrollDown: true);

        var overlays = new List<CutsceneSpriteOverlay>(splashFlights.Length + 1);
        if (player.Manifest?.LoadMgoSprite(WhiteCraneMgoId) is { FrameCount: > 0 } crane)
        {
            int drift = Math.Min(99, (rows + 1) / 2);
            foreach (var flight in splashFlights)
            {
                int phase = (flight.Phase + (splashFrame + 1) / 2) % 8;
                overlays.Add(new(crane.GetFrame(phase % crane.FrameCount), flight.X - splashFrame, flight.Y + drift));
            }
        }

        if (player.Manifest?.LoadMgoSprite(TitleTextMgoId) is { FrameCount: > 0 } titleText)
        {
            var title = titleText.GetFrame(0);
            overlays.Add(new(title with { Height = Math.Min(title.Height, splashFrame + 1) }, 255, 10));
        }

        if (overlays.Count > 0)
            player.PresentWithSprites(canvas.Pixels, overlays.ToArray());
        else
            player.PresentCanvas(canvas);
    }

    private void RenderMainMenuBackground()
    {
        canvas.Clear(0);
        if (!player.ShowFbpImmediate(MainMenuFbpId, canvas))
            player.PresentCanvas(canvas);
    }

    private void RefreshSlotOccupancy()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            slotOccupied[i] = isSlotOccupied(i + 1);
            slotSavedTimes[i] = slotOccupied[i] ? Math.Max(0, getSlotSavedTimes?.Invoke(i + 1) ?? 0) : 0;
        }
    }
}
