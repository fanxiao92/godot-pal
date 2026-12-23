using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Cutscene;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Cutscene;
using Pal.Game.Editor;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using Pal.Tests.Fixtures;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

/// <summary>M9-9 (#314) Headless integration tests using 100% synthetic RNG/FBP/MGO/World fixtures:
/// - PrepareCutscenes + NativeCutsceneManifest checked roundtrip & fail-closed validation
/// - Optional AVI->OGV graceful fallback (headless, missing ffmpeg, missing AVI)
/// - WIN95 intro sequence (1.avi/RNG 6 -> 2.avi/FBP 3+4+0x49+0x47 -> Main Menu FBP 2)
///   and Title Main Menu ("新的故事" New Game + "旧的回忆" 5-slot Load Save)
/// - Zero-breaking direct world automation entry compatibility
/// - 0x0036/0x0037 RNG playback, 0x0076 clear screen, and 0x003C/0x003D RNG portraits / 0x0005 restoration
/// - 0x00A0 ending completion: automation host emits EndingCompleted and stops without GetTree().Quit();
///   title-menu host emits EndingCompleted and returns to Title Main Menu.</summary>
[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Cutscene")]
public class CutsceneTitleAndEndingTests
{
    [TestCase(Timeout = 20000)]
    public void PrepareCutscenes_and_NativeCutsceneManifest_roundtrip_verifies_rng_fbp_mgo_and_rejects_missing()
    {
        using var cutscenes = new SyntheticCutsceneFixture();

        var manifest = NativeCutsceneManifest.Load(cutscenes.ManifestUri);
        AssertThat(manifest.Manifest.FormatVersion).IsEqual(1);
        AssertThat(manifest.Manifest.BundleSha256).IsEqual(cutscenes.PrepareResult.BundleSha256);
        AssertThat(manifest.HasRngMovie(6)).IsTrue();
        AssertThat(manifest.HasRngMovie(1)).IsTrue();
        AssertThat(manifest.HasRngMovie(999)).IsFalse();
        AssertThat(manifest.HasFbpImage(2)).IsTrue();
        AssertThat(manifest.HasFbpImage(3)).IsTrue();
        AssertThat(manifest.HasMgoSprite(71)).IsTrue();
        AssertThat(manifest.HasMgoSprite(73)).IsTrue();

        PalRngMovie rng6 = manifest.LoadRngMovie(6)!;
        AssertThat(rng6.FrameCount).IsEqual(2);
        var frames = rng6.GetFrameBytecodes();
        AssertThat(frames.Count).IsEqual(2);
        AssertThat(frames[0].ToArray().SequenceEqual(cutscenes.Rng6Frame0)).IsTrue();
        AssertThat(frames[1].ToArray().SequenceEqual(cutscenes.Rng6Frame1)).IsTrue();

        PalFbpImage fbp2 = manifest.LoadFbpImage(2)!;
        AssertThat(fbp2.Indices.Length).IsEqual(64000);
        AssertThat(fbp2.Indices[0]).IsEqual((byte)22);

        PalCutsceneSprite mgo73 = manifest.LoadMgoSprite(73)!;
        AssertThat(mgo73.FrameCount).IsEqual(2);
        var craneFrame0 = mgo73.GetFrame(0);
        AssertThat(craneFrame0.Width).IsEqual(4);
        AssertThat(craneFrame0.Height).IsEqual(4);
        AssertThat(craneFrame0.Indices.Span[0]).IsEqual((byte)73);
        AssertThat(craneFrame0.Alpha.Span[0]).IsEqual((byte)255);

        AssertThrown(() => NativeCutsceneManifest.Load(cutscenes.OutputUri + "/MissingCutsceneManifest.tres"))
            .IsInstanceOf<InvalidDataException>();
    }

    [TestCase(Timeout = 15000)]
    public void Avi_video_helper_returns_false_when_headless_or_missing_ogv()
    {
        // Pal.Game.Tests runs under --headless, so IsHeadless() naturally returns true without any test-only toggle.
        AssertThat(PalCutsceneVideoHelper.IsHeadless()).IsTrue();
        AssertThat(PalCutsceneVideoHelper.MapAviNameToOgvFileName("1.avi")).IsEqual("1.ogv");
        AssertThat(PalCutsceneVideoHelper.MapAviNameToOgvFileName("6.AVI")).IsEqual("6.ogv");
        AssertThat(PalCutsceneVideoHelper.MapAviNameToOgvFileName("99.avi")).IsNull();

        bool resolved = PalCutsceneVideoHelper.TryResolveVideoStream(
            "1.avi", "res://Assets/NonexistentVideos", out string? uri, out VideoStreamTheora? stream);
        AssertThat(resolved).IsFalse();
        AssertThat(uri).IsNull();
        AssertThat(stream).IsNull();

        // PalCutscenePlayer.TryStartAviPlayback records fallback and never enters playing state when headless / OGV missing.
        var compositor = new Pal.Game.Rendering.PalOffscreenCompositor();
        using var player = new PalCutscenePlayer(compositor, manifest: null, videoDirectory: "res://Assets/NonexistentVideos");
        try
        {
            AssertThat(player.TryStartAviPlayback("1.avi", out string? resolvedUri)).IsFalse();
            AssertThat(resolvedUri).IsNull();
            AssertThat(player.IsVideoPlaying).IsFalse();
            AssertThat(player.AviFallbackNames).ContainsExactly("1.avi");
            AssertThat(player.UpdateVideoPlayback(skipRequested: false)).IsTrue();
        }
        finally
        {
            compositor.Free();
        }
    }

    [TestCase(Timeout = 15000)]
    public void Ending_audio_keeps_selected_cd_track_across_the_first_transition()
    {
        var compositor = new Pal.Game.Rendering.PalOffscreenCompositor();
        using var player = new PalCutscenePlayer(compositor, manifest: null, videoDirectory: "res://Assets/NonexistentVideos");
        try
        {
            var audio = new Pal.Core.Audio.AudioStateMachine();
            audio.SetAvailableCdTracks([12]);
            var session = new EndingSequenceSession(0);
            player.StartEnding(session, new IndexedCanvas64K(), audio, (_, _) => new Pal.Core.State.PaletteRgb[256]);
            player.AdvanceEnding(deltaMs: 0, anyKeyPressed: false);
            AssertThat(audio.CdTrack).IsEqual(12);
            AssertThat(session.CurrentStep!.Kind).IsEqual(EndingStepKind.FadeOut);

            player.AdvanceEnding(deltaMs: 10000, anyKeyPressed: false);
            AssertThat(session.CurrentStep!.Kind).IsEqual(EndingStepKind.FadeIn);
            AssertThat(audio.CdTrack).IsEqual(12);
            AssertThat(audio.MusicId).IsEqual(0);
        }
        finally
        {
            compositor.Free();
        }
    }

    [TestCase(Timeout = 20000)]
    public void Ending_rng_holds_the_first_differential_frame_until_palette_eight_is_visible()
    {
        using var fixture = new SyntheticCutsceneFixture();
        var screen = new Pal.Game.Rendering.PalOffscreenCompositor();
        try
        {
            using var player = new PalCutscenePlayer(screen, NativeCutsceneManifest.Load(fixture.ManifestUri));
            var canvas = new IndexedCanvas64K();
            var session = new EndingSequenceSession(0);
            player.StartEnding(session, canvas, new Pal.Core.Audio.AudioStateMachine(), (id, _) =>
                Enumerable.Repeat(new Pal.Core.State.PaletteRgb((byte)(id * 16), 0, 0), 256).ToArray());
            for (int i = 0; i < 300 && session.CurrentStep?.RngSpec?.RngId != 10; i++)
                player.AdvanceEnding(50, false);
            AssertThat(session.CurrentStep!.RngSpec!.RngId).IsEqual(10);
            AssertThat(canvas.Pixels[0]).IsEqual((byte)42);
            player.AdvanceEnding(300, false);
            AssertThat(screen.Palette.ActivePalette[42].R).IsEqual((byte)60);
            AssertThat(canvas.Pixels[2]).IsEqual((byte)0);
            player.AdvanceEnding(466, false);
            AssertThat(screen.Palette.ActivePalette[42].R).IsEqual((byte)128);
            AssertThat(player.RngFramesPresented).IsEqual(1);
            player.AdvanceEnding(1, false);
            AssertThat(player.RngFramesPresented).IsEqual(2);
            AssertThat(canvas.Pixels[2]).IsEqual((byte)44);
        }
        finally { screen.Free(); }
    }

    [TestCase(Timeout = 20000)]
    public void Wavy_overlay_keeps_clipped_and_transparent_markers_out_of_the_background()
    {
        var screen = new Pal.Game.Rendering.PalOffscreenCompositor();
        try
        {
            using var player = new PalCutscenePlayer(screen);
            var canvas = new IndexedCanvas64K();
            canvas.Clear(17);
            var marker = new PalCutsceneSpriteFrame(2, 2, new byte[] { 7, 8, 9, 10 }, new byte[] { 255, 0, 255, 255 });
            screen.SetWave(2, 3);
            player.PresentWithSprites(canvas.Pixels, true, new CutsceneSpriteOverlay(marker, -1, 0));
            AssertThat(player.CanvasRg8Buffer![640]).IsEqual((byte)17);
            AssertThat(player.ForegroundRg8Buffer![1]).IsEqual((byte)0);
            AssertThat(player.ForegroundRg8Buffer[640]).IsEqual((byte)10);
            AssertThat(player.ForegroundRg8Buffer[641]).IsEqual((byte)255);
            AssertThat(screen.ForegroundCommandCount).IsEqual(1);
            AssertThat(screen.FullScreenOverlayUsesWave).IsTrue();
            player.PresentCanvas(canvas, applyWave: true);
            AssertThat(screen.ForegroundCommandCount).IsEqual(0);
            player.PresentWithSprites(canvas.Pixels, true, new CutsceneSpriteOverlay(marker, 1, 1));
            AssertThat(player.ForegroundRg8Buffer![641]).IsEqual((byte)0);
            player.ClearOverlay();
            AssertThat(screen.ForegroundCommandCount).IsEqual(0);
            AssertThat(screen.FullScreenOverlayUsesWave).IsFalse();
        }
        finally { screen.Free(); }
    }

    [TestCase(Timeout = 20000)]
    public void Ending_layers_advance_at_50ms_and_hold_the_last_composition_for_color_fade()
    {
        using var fixture = new SyntheticCutsceneFixture(includeEndingWaveFbp: true);
        var screen = new Pal.Game.Rendering.PalOffscreenCompositor();
        try
        {
            using var player = new PalCutscenePlayer(screen, NativeCutsceneManifest.Load(fixture.ManifestUri));
            var canvas = new IndexedCanvas64K();
            var session = new EndingSequenceSession(0);
            player.StartEnding(session, canvas, new Pal.Core.Audio.AudioStateMachine(), (_, _) => new Pal.Core.State.PaletteRgb[256]);
            for (int i = 0; i < 100 && session.CurrentStep?.Kind != EndingStepKind.PlayEndingAnimation; i++)
                player.AdvanceEnding(50, false);
            AssertThat(session.CurrentStep!.Kind).IsEqual(EndingStepKind.PlayEndingAnimation);
            byte Foreground(int x, int y)
            {
                int offset = (y * 320 + x) * 2;
                var rg = player.ForegroundRg8Buffer!;
                return rg[offset + 1] == 0 ? (byte)0 : rg[offset];
            }
            AssertThat(Foreground(220, 180)).IsEqual((byte)91);
            AssertThat(Foreground(0, 0)).IsEqual((byte)0);
            player.AdvanceEnding(650, false); // 600ms reveal, then frame 1
            AssertThat(Foreground(220, 179)).IsEqual((byte)92);
            AssertThat(Foreground(0, 0)).IsEqual((byte)82);
            AssertThat(Foreground(0, 1)).IsEqual((byte)0);
            player.AdvanceEnding(200 * 50, false); // Frame 201: both strips meet; rising marker is clamped.
            AssertThat(Foreground(0, 0)).IsEqual((byte)81);
            AssertThat(Foreground(0, 1)).IsEqual((byte)82);
            AssertThat(Foreground(220, 80)).IsEqual((byte)92);
            AssertThat(player.CanvasRg8Buffer![0]).IsEqual((byte)69);
            AssertThat(canvas.Pixels[320 * 100]).IsEqual((byte)70);
            AssertThat(canvas.HasBackup).IsFalse();
            player.AdvanceEnding(198 * 50 + 49, false);
            AssertThat(session.CurrentStep!.Kind).IsEqual(EndingStepKind.PlayEndingAnimation);
            AssertThat(Foreground(220, 80)).IsEqual((byte)94);
            AssertThat(Foreground(0, 199)).IsEqual((byte)82);
            player.AdvanceEnding(1, false);
            AssertThat(session.CurrentStep!.Kind).IsEqual(EndingStepKind.ColorFade);
            AssertThat(screen.WaveLevel).IsEqual(0);
            AssertThat(canvas.Pixels[^1]).IsEqual((byte)70);
            AssertThat(Foreground(220, 80)).IsEqual((byte)94);
            player.AdvanceEnding(9599, false);
            AssertThat(Foreground(220, 80)).IsEqual((byte)94);
            player.AdvanceEnding(1, false);
            AssertThat(screen.ForegroundCommandCount).IsEqual(0);
        }
        finally { screen.Free(); }
    }

    [TestCase(Timeout = 20000)]
    public void Wavy_cutscene_frame_routes_through_BgIndexViewport_before_BgWaveRect()
    {
        using var cutscenes = new SyntheticCutsceneFixture(includeEndingWaveFbp: true);
        var manifest = NativeCutsceneManifest.Load(cutscenes.ManifestUri);
        var compositor = new Pal.Game.Rendering.PalOffscreenCompositor();
        using var player = new PalCutscenePlayer(compositor, manifest);
        try
        {
            var canvas = new IndexedCanvas64K();
            var audio = new Pal.Core.Audio.AudioStateMachine();
            var session = new EndingSequenceSession(0);
            Pal.Core.State.PaletteRgb[] PaletteLoader(int id, bool night) =>
                Enumerable.Range(0, 256).Select(i => new Pal.Core.State.PaletteRgb((byte)(id * 16), (byte)i, (byte)i)).ToArray();

            player.StartEnding(session, canvas, audio, PaletteLoader);

            // Advance deterministically until EndingSequenceSession reaches PlayEndingAnimation (wave = 2, FBP 69/70)
            bool observedWaveRouting = false;
            for (int tick = 0; tick < 600 && !session.IsCompleted; tick++)
            {
                bool anyKey = player.WaitingForEndingKey;
                player.AdvanceEnding(deltaMs: 50, anyKeyPressed: anyKey);
                if (session.CurrentStep?.Kind == EndingStepKind.PlayEndingAnimation)
                {
                    AssertThat(compositor.WaveLevel).IsEqual(2);
                    AssertThat(compositor.FullScreenOverlayUsesWave).IsTrue();
                    AssertThat(compositor.BackgroundCommandCount).IsEqual(1);
                    observedWaveRouting = true;
                    break;
                }
            }

            AssertThat(observedWaveRouting)
                .OverrideFailureMessage("PlayEndingAnimation (wave=2) must route full-screen indexed frame through BgIndexViewport before BgWaveRect.")
                .IsTrue();

            AssertThat(compositor.Palette.ActivePalette[70].R).IsEqual((byte)0);
            player.AdvanceEnding(300, false);
            AssertThat(compositor.Palette.ActivePalette[70].R).IsEqual((byte)30);
            AssertThat(compositor.WavePhase).IsEqual(0);
            AssertThat(canvas.Pixels[0]).IsEqual((byte)70);
            player.AdvanceEnding(349, false);
            AssertThat(compositor.Palette.ActivePalette[70].R).IsEqual((byte)64);
            AssertThat(compositor.WavePhase).IsEqual(0);
            player.AdvanceEnding(1, false);
            AssertThat(compositor.WavePhase).IsEqual(1);
            player.AdvanceEnding(50, false);
            AssertThat(canvas.Pixels[0]).IsEqual((byte)69);
            AssertThat(canvas.Pixels[320]).IsEqual((byte)70);

            // Non-wavy overlay clears wave routing flag
            player.PresentCanvas(canvas, applyWave: false);
            AssertThat(compositor.FullScreenOverlayUsesWave).IsFalse();
        }
        finally
        {
            compositor.Free();
        }
    }

    [TestCase(Timeout = 20000)]
    public void NewGame_3_avi_playback_hides_title_menu_overlay_stops_bgm_and_clears_fbp2()
    {
        using var cutscenes = new SyntheticCutsceneFixture();
        var manifest = NativeCutsceneManifest.Load(cutscenes.ManifestUri);
        var compositor = new Pal.Game.Rendering.PalOffscreenCompositor();
        using var uiLut = new Pal.Game.Rendering.PalUiLutContext(compositor.Palette);
        var overlay = new PalTitleMenuOverlay(uiLut);
        using var player = new PalCutscenePlayer(compositor, manifest);
        try
        {
            var audio = new Pal.Core.Audio.AudioStateMachine();
            bool videoActive = false;
            var controller = new PalTitleMenuController(
                player,
                compositor,
                audio,
                _ => false,
                tryStartVideo: avi =>
                {
                    if (!string.Equals(avi, "3.avi", StringComparison.OrdinalIgnoreCase))
                        return false;
                    videoActive = true;
                    return true;
                },
                updateVideo: skip =>
                {
                    if (skip) videoActive = false;
                    return !videoActive;
                });

            controller.EnterMainMenu();
            var palette = compositor.Palette.CopyActivePalette();
            overlay.UpdateFromSnapshot(controller.GetSnapshot(), palette);

            AssertThat(controller.Phase).IsEqual(TitleMenuPhase.MainMenu);
            AssertThat(controller.IsPlayingVideo).IsFalse();
            AssertThat(audio.IsPlaying).IsTrue();
            AssertThat(audio.MusicId).IsEqual(PalTitleMenuController.TitleBgmMusicId);
            AssertThat(player.IsOverlayVisible).IsTrue();
            AssertThat(overlay.Visible).IsTrue();
            AssertThat(overlay.IsMainMenuVisible).IsTrue();
            AssertThat(overlay.IsLoadSlotMenuVisible).IsFalse();

            // Select "新的故事" -> enters NewGameIntro (3.avi playing), hides menu overlay, stops title BGM, clears FBP 2
            controller.PressConfirm();
            var snap = controller.GetSnapshot();
            overlay.UpdateFromSnapshot(snap, palette);

            AssertThat(controller.Phase).IsEqual(TitleMenuPhase.NewGameIntro);
            AssertThat(controller.IsPlayingVideo).IsTrue();
            AssertThat(snap.IsPlayingVideo).IsTrue();
            AssertThat(controller.NewGameRequested).IsFalse();
            AssertThat(audio.IsPlaying).IsFalse();
            AssertThat(player.IsOverlayVisible).IsFalse();
            AssertThat(overlay.Visible).IsFalse();
            AssertThat(overlay.IsMainMenuVisible).IsFalse();

            // Defensive check: even if a snapshot reports Phase == MainMenu while IsPlayingVideo == true, overlay stays hidden
            overlay.UpdateFromSnapshot(snap with { Phase = TitleMenuPhase.MainMenu, IsPlayingVideo = true }, palette);
            AssertThat(overlay.Visible).IsFalse();

            // Skipping active 3.avi finishes NewGame3 and requests NewGame
            controller.PressConfirm();
            AssertThat(controller.IsPlayingVideo).IsFalse();
            AssertThat(controller.NewGameRequested).IsTrue();
        }
        finally
        {
            overlay.Free();
            compositor.Free();
        }
    }

    [TestCase(Timeout = 20000)]
    public void Title_splash_unrolls_one_row_per_tick_and_moves_multiple_independently_phased_markers()
    {
        using var fixture = new SyntheticCutsceneFixture();
        var screen = new Pal.Game.Rendering.PalOffscreenCompositor();
        try
        {
            using var player = new PalCutscenePlayer(screen, NativeCutsceneManifest.Load(fixture.ManifestUri));
            var controller = new PalTitleMenuController(player, screen, new Pal.Core.Audio.AudioStateMachine(), _ => false);
            controller.StartIntroSequence();
            controller.PressConfirm();
            byte Index(int x, int y) => player.CanvasRg8Buffer![(y * 320 + x) * 2];
            AssertThat(Index(255, 10)).IsEqual((byte)71);
            AssertThat(Index(255, 11)).IsEqual((byte)44);
            controller.Advance(85);
            AssertThat(Index(255, 11)).IsEqual((byte)71);
            AssertThat(Index(255, 12)).IsEqual((byte)44);
            controller.Advance(299 * 85);
            AssertThat(Index(255, 13)).IsEqual((byte)71);
            // After 300 ticks all nine 4x4 markers are inside the screen, below the title.
            var markers = new List<(int X, int Y, byte Color)>();
            for (int y = 99; y < 183; y++)
            for (int x = 0; x < 304; x++)
                if (Index(x, y) is 73 or 74) markers.Add((x, y, Index(x, y)));
            AssertThat(markers.Count).IsGreater(16);
            controller.Advance(85);
            foreach (var point in markers.Where(p => p.X > 0))
                AssertThat(Index(point.X - 1, point.Y)).IsEqual((byte)(point.Color == 73 ? 74 : 73));
            controller.PressCancel();
            AssertThat(controller.Phase).IsEqual(TitleMenuPhase.MainMenu);
            AssertThat(Index(255, 10)).IsEqual((byte)22);
        }
        finally { screen.Free(); }
    }

    [TestCase(Timeout = 20000)]
    public void Title_intro_and_main_menu_apply_win95_bgm_and_pat_1_3_palettes()
    {
        using var cutscenes = new SyntheticCutsceneFixture();
        var manifest = NativeCutsceneManifest.Load(cutscenes.ManifestUri);
        var compositor = new Pal.Game.Rendering.PalOffscreenCompositor();
        using var player = new PalCutscenePlayer(compositor, manifest);
        try
        {
            var audio = new Pal.Core.Audio.AudioStateMachine();
            var loadedPalettes = new List<(int PaletteId, bool Night)>();
            Pal.Core.State.PaletteRgb[] LoadSyntheticPalette(int paletteId, bool night)
            {
                loadedPalettes.Add((paletteId, night));
                byte marker = (byte)(paletteId * 30 + 10);
                return Enumerable.Range(0, 256)
                    .Select(i => new Pal.Core.State.PaletteRgb(marker, (byte)i, (byte)(night ? 1 : 0)))
                    .ToArray();
            }

            var controller = new PalTitleMenuController(
                player,
                compositor,
                audio,
                _ => false,
                paletteLoader: LoadSyntheticPalette);

            // Step 1: IntroLogo (RNG 6) -> PAT 3 (main.c:199 PAL_SetPalette(3, FALSE))
            controller.StartIntroSequence();
            AssertThat(controller.Phase).IsEqual(TitleMenuPhase.IntroLogo);
            AssertThat(controller.ActivePaletteId).IsEqual(PalTitleMenuController.TrademarkPaletteId);
            AssertThat(controller.GetSnapshot().ActivePaletteId).IsEqual(3);
            AssertThat(compositor.Palette.CopyActivePalette()[0].R).IsEqual((byte)100); // 3 * 30 + 10
            AssertThat(audio.MusicId).IsEqual(0);

            // Step 2: IntroTitleSplash (FBP 3/4 + MGO 73/71) -> PAT 1 (main.c:224) + BGM 5 (NUM_RIX_TITLE)
            controller.PressConfirm();
            AssertThat(controller.Phase).IsEqual(TitleMenuPhase.IntroTitleSplash);
            AssertThat(controller.ActivePaletteId).IsEqual(PalTitleMenuController.TitleSplashPaletteId);
            AssertThat(controller.GetSnapshot().ActivePaletteId).IsEqual(1);
            AssertThat(compositor.Palette.ActivePalette[0].R).IsEqual((byte)0);
            byte Background(int y) => player.CanvasRg8Buffer![y * 320 * 2];
            AssertThat(Background(0)).IsEqual((byte)33);
            AssertThat(Background(1)).IsEqual((byte)44);
            controller.Advance(84);
            AssertThat(Background(1)).IsEqual((byte)44);
            controller.Advance(1);
            AssertThat(Background(1)).IsEqual((byte)33);
            controller.Advance(7415);
            AssertThat(compositor.Palette.ActivePalette[0].R).IsEqual((byte)20);
            AssertThat(Background(88)).IsEqual((byte)33);
            AssertThat(Background(89)).IsEqual((byte)44);
            controller.Advance(7500);
            AssertThat(compositor.Palette.CopyActivePalette()[0].R).IsEqual((byte)40); // 1 * 30 + 10
            controller.Advance(2000);
            AssertThat(Background(198)).IsEqual((byte)33);
            AssertThat(Background(199)).IsEqual((byte)44);
            AssertThat(audio.MusicId).IsEqual(PalTitleMenuController.TitleSplashBgmMusicId);
            AssertThat(audio.MusicId).IsEqual(5);

            // Step 3: MainMenu (FBP 2) -> PAT 0 (uigame.c:120) + BGM 4 (RIX_NUM_OPENINGMENU)
            controller.PressConfirm();
            AssertThat(controller.Phase).IsEqual(TitleMenuPhase.MainMenu);
            AssertThat(controller.ActivePaletteId).IsEqual(PalTitleMenuController.MainMenuPaletteId);
            AssertThat(controller.GetSnapshot().ActivePaletteId).IsEqual(0);
            AssertThat(compositor.Palette.CopyActivePalette()[0].R).IsEqual((byte)10); // 0 * 30 + 10
            AssertThat(audio.MusicId).IsEqual(PalTitleMenuController.MainMenuBgmMusicId);
            AssertThat(audio.MusicId).IsEqual(4);
            AssertThat(loadedPalettes.Select(p => p.PaletteId).ToArray()).ContainsExactly(3, 1, 0);
        }
        finally
        {
            compositor.Free();
        }
    }

    [TestCase(Timeout = 30000)]
    public async Task World_manifest_direct_automation_entry_remains_zero_breaking_without_title_menu()
    {
        // Scene 1 onEnter (L0001): end keep
        using var world = new SyntheticCutsceneWorldFixture(
            scene1OnEnter: 1,
            obj1Trigger: 0,
            commandsJson: BuildCommandsJson(
                (0x0000, """{"op":"end","mode":"keep"}"""),
                (0x0000, """{"op":"end","mode":"keep"}""")));

        var config = GameSceneConfiguration.Create(assetRootUri: world.AssetRootUri, titleMenu: false,
            saveDirectory: world.SaveDirectory, battleSeed: 1);
        AssertThat(config.TitleMenu).IsFalse();
        AssertThat(config.CutsceneManifest).IsEqual(world.AssetRootUri + "/Cutscenes/PalCutsceneManifest.tres");

        using var host = new CutsceneWorldHost(config);
        host.AssertHealthy();
        await host.Wait(() => host.Main.Dynamic is not null && host.Main.ActiveScene is not null);
        AssertThat(host.Main.WorldTitleMenu).IsNull();
        AssertThat(host.Main.TitleMenuSnapshot).IsNull();
        AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(1);
    }

    [TestCase(false, Timeout = 15000)]
    [TestCase(true, Timeout = 15000)]
    public void Accepted_title_video_reaches_the_menu_once_without_reading_the_splash_palette(bool skip)
    {
        var screen = new Pal.Game.Rendering.PalOffscreenCompositor();
        try
        {
            using var player = new PalCutscenePlayer(screen);
            bool finished = false;
            var loaded = new List<int>();
            var title = new PalTitleMenuController(player, screen, new Pal.Core.Audio.AudioStateMachine(), _ => false,
                tryStartVideo: name => name == "2.avi", updateVideo: stop => finished || stop,
                paletteLoader: (id, _) => { loaded.Add(id); return new PaletteRgb[256]; });
            title.StartIntroSequence();
            title.Advance(40);
            AssertThat(title.IsPlayingVideo).IsTrue();
            AssertThat(loaded.Count).IsEqual(0);
            if (skip) title.PressConfirm();
            AssertThat(title.IsPlayingVideo).IsEqual(!skip);
            finished = true;
            title.Advance(40);
            title.Advance(40);
            AssertThat(title.IsPlayingVideo).IsFalse();
            AssertThat(title.Phase).IsEqual(TitleMenuPhase.MainMenu);
            AssertThat(title.NewGameRequested).IsFalse();
            AssertThat(loaded.ToArray()).ContainsExactly(0);
        }
        finally { screen.Free(); }
    }

    [TestCase(767, Timeout = 15000)]
    [TestCase(768, Timeout = 15000)]
    public void Registered_day_palette_must_be_complete_even_when_night_is_absent(int length)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var manifest = ResourceLoader.Load<PalWorldManifest>(fixture.WorldManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        manifest.NightPaletteUris.Remove(1);
        AssertThat(ResourceSaver.Save(manifest, fixture.WorldManifestUri)).IsEqual(Error.Ok);
        string uri = manifest.PaletteUris[1];
        var day = ResourceLoader.Load<PalPalette>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        day.Rgb = day.Rgb[..length];
        AssertThat(ResourceSaver.Save(day, uri)).IsEqual(Error.Ok);
        var world = NativeWorldManifest.Load(fixture.WorldManifestUri);
        if (length == 767)
        {
            AssertThrown(() => world.LoadPaletteRgb(1, night: false)).IsInstanceOf<InvalidDataException>();
            AssertThat(world.PaletteLoadDiskCount).IsEqual(0);
            return;
        }
        AssertThat(world.LoadPaletteRgb(1, night: true)[1]).IsEqual(new PaletteRgb(70, 74, 162));
    }

    [TestCase(true, Timeout = 20000)]
    [TestCase(false, Timeout = 20000)]
    public async Task Title_without_video_skips_only_the_splash_whose_day_palette_is_absent(bool hasPalette)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        if (!hasPalette)
        {
            var manifest = ResourceLoader.Load<PalWorldManifest>(fixture.WorldManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            manifest.PaletteUris.Remove(1);
            manifest.NightPaletteUris.Remove(1);
            AssertThat(ResourceSaver.Save(manifest, fixture.WorldManifestUri)).IsEqual(Error.Ok);
        }

        string root = $"user://splash-palette-{fixture.Guid}";
        try
        {
            using var logs = new FakeLoggerFactory();
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", root, titleMenu: true, settingsPath: root + "/settings.json"), logs);
            var main = host.Main;
            AssertThat(main.TitleMenuSnapshot!.AviFallbacks).Contains("2.avi");
            AssertThat(main.TitleMenuSnapshot.Phase).IsEqual(hasPalette ? TitleMenuPhase.IntroTitleSplash : TitleMenuPhase.MainMenu);
            if (hasPalette)
            {
                host.Tap(Key.Enter);
                await host.AwaitUpdates(1);
            }
            AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
            AssertThat(main.WorldTitleMenuOverlay!.IsMainMenuVisible).IsTrue();
            AssertThat(main.Dynamic!.World.Audio.MusicId).IsEqual(PalTitleMenuController.MainMenuBgmMusicId);
            AssertThat(logs.Events.Count(e => e.EventId.Name == "TitleSplashPaletteMissing")).IsEqual(hasPalette ? 0 : 1);
            host.Tap(Key.Enter);
            await host.AwaitUpdates(2);
            AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.Playing);
            host.AssertHealthy();
        }
        finally { CleanupSaveNamespace(root); }
    }

    [TestCase(Timeout = 45000)]
    public async Task Title_menu_intro_sequence_new_game_and_5_slot_load_save_roundtrip()
    {
        // Scene 1 onEnter (L0001): end keep
        // Object 1 Search trigger (L0002): changeScene 2 -> end keep
        using var world = new SyntheticCutsceneWorldFixture(
            scene1OnEnter: 1,
            obj1Trigger: 2,
            commandsJson: BuildCommandsJson(
                (0x0000, """{"op":"end","mode":"keep"}"""),
                (0x0000, """{"op":"end","mode":"keep"}"""),
                (0x0059, """{"op":"changeScene","sceneId":2}"""),
                (0x0000, """{"op":"end","mode":"keep"}""")),
            includeScene2: true);
        using var cutscenes = new SyntheticCutsceneFixture(outputUri: world.AssetRootUri + "/Cutscenes");

        string saveNamespace = "user://m9-title-saveload-" + Guid.NewGuid().ToString("N");
        try
        {
            var config = GameSceneConfiguration.Create(
                assetRootUri: world.AssetRootUri,
                titleMenu: true,
                saveDirectory: saveNamespace, battleSeed: 1);
            AssertThat(config.TitleMenu).IsTrue();

            // 1. Launch into WIN95 intro sequence: 1.avi fallback -> RNG 6 -> 2.avi fallback -> FBP 3 + 0x49 + 0x47 -> Main Menu FBP 2
            using (var host = new CutsceneWorldHost(config))
            {
                host.AssertHealthy();
                AssertThat(host.Main.WorldTitleMenu).IsNotNull();
                // Intro starts at IntroLogo (RNG 6) after 1.avi fallback; menu overlay stays hidden
                AssertThat(host.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.IntroLogo);
                AssertThat(host.Main.TitleMenuSnapshot.AviFallbacks).Contains("1.avi");
                AssertThat(host.Main.WorldCutscenePlayer!.IsOverlayVisible).IsTrue();
                AssertThat(host.Main.WorldTitleMenuOverlay).IsNotNull();
                AssertThat(host.Main.WorldTitleMenuOverlay!.Visible).IsFalse();

                // Press Enter to advance IntroLogo -> IntroTitleSplash (2.avi fallback -> FBP 3 + white crane 0x49 + title text 0x47)
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash);
                AssertThat(host.Main.TitleMenuSnapshot!.AviFallbacks).Contains("2.avi");
                AssertThat(host.Main.TitleMenuSnapshot.HasTitleSplashAssets).IsTrue();
                AssertThat(host.Main.WorldTitleMenuOverlay!.Visible).IsFalse();

                // Press Enter to advance IntroTitleSplash -> MainMenu (FBP 2 + visible menu UI)
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu);
                AssertThat(host.Main.TitleMenuSnapshot!.SelectedOption).IsEqual(TitleMenuOption.NewGame);
                AssertThat(host.Main.TitleMenuSnapshot.HasMainMenuFbp).IsTrue();
                AssertThat(host.Main.WorldTitleMenuOverlay!.Visible).IsTrue();
                var mainMenuProbe = E2E.ProbeSnapshot.Capture(host.Main, updates: 1);
                AssertThat(mainMenuProbe.GetField("title.overlayVisible")).IsEqual(true);
                AssertThat(mainMenuProbe.GetField("title.videoPlaying")).IsEqual(false);
                AssertThat(mainMenuProbe.GetField("cutscene.videoPlaying")).IsEqual(false);
                AssertThat(host.Main.WorldTitleMenuOverlay.IsMainMenuVisible).IsTrue();
                AssertThat(host.Main.WorldTitleMenuOverlay.IsLoadSlotMenuVisible).IsFalse();
                AssertThat(host.Main.WorldTitleMenuOverlay.SelectedMainOption).IsEqual(TitleMenuOption.NewGame);
                AssertThat(host.Main.WorldTitleMenuOverlay.MainMenuItemTexts.Count).IsEqual(2);
                AssertThat(host.Main.WorldTitleMenuOverlay.MainMenuItemTexts[0]).Contains("新的故事");
                AssertThat(host.Main.WorldTitleMenuOverlay.MainMenuItemTexts[1]).Contains("旧的回忆");

                // Confirm "新的故事" (New Game) -> 3.avi fallback -> enters Scene 1 & hides menu overlay
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing);
                AssertThat(host.Main.TitleMenuSnapshot!.AviFallbacks).Contains("3.avi");
                AssertThat(host.Main.WorldCutscenePlayer!.IsOverlayVisible).IsFalse();
                AssertThat(host.Main.WorldTitleMenuOverlay!.Visible).IsFalse();
                var playingProbe = E2E.ProbeSnapshot.Capture(host.Main, updates: 2);
                AssertThat(playingProbe.GetField("title.overlayVisible")).IsEqual(false);
                AssertThat(playingProbe.GetField("title.videoPlaying")).IsEqual(false);
                AssertThat(playingProbe.GetField("cutscene.videoPlaying")).IsEqual(false);
                AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(1);

                // Wait for Scene 1 onEnter to settle, then trigger Object 1 -> switches to Scene 2
                await host.Wait(() => !host.Main.Dynamic!.World.EnteringScene);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.Dynamic!.World.SceneId == 2 && !host.Main.Dynamic.World.EnteringScene);

                // Save in Slot 2 via exploration menu
                await SaveSlotViaMenu(host, slot: 2);
            }

            // 2. Relaunch into Title Main Menu -> "旧的回忆" -> verify 5 slots, empty slot 1 fails cleanly, slot 2 loads Scene 2!
            using (var host2 = new CutsceneWorldHost(config))
            {
                host2.AssertHealthy();
                // Skip IntroLogo -> IntroTitleSplash -> MainMenu
                host2.Tap(Key.Enter);
                await host2.Wait(() => host2.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash);
                host2.Tap(Key.Enter);
                await host2.Wait(() => host2.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu);

                AssertThat(host2.Main.TitleMenuSnapshot!.SlotOccupied.Length).IsEqual(5);
                AssertThat(host2.Main.TitleMenuSnapshot.SlotOccupied[0]).IsFalse(); // Slot 1 empty
                AssertThat(host2.Main.TitleMenuSnapshot.SlotOccupied[1]).IsTrue();  // Slot 2 occupied

                // Move down to "旧的回忆" (LoadGame) and verify visible cursor moved, then open 5-slot selector
                host2.Tap(Key.Down);
                await host2.Wait(() => host2.Main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.LoadGame);
                AssertThat(host2.Main.WorldTitleMenuOverlay!.SelectedMainOption).IsEqual(TitleMenuOption.LoadGame);
                host2.Tap(Key.Enter);
                await host2.Wait(() => host2.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect);
                AssertThat(host2.Main.WorldTitleMenuOverlay.IsMainMenuVisible).IsFalse();
                AssertThat(host2.Main.WorldTitleMenuOverlay.IsLoadSlotMenuVisible).IsTrue();
                AssertThat(host2.Main.WorldTitleMenuOverlay.LoadSlotItemTexts.Count).IsEqual(5);
                AssertThat(host2.Main.WorldTitleMenuOverlay.SelectedLoadSlot).IsEqual(1);
                AssertThat(host2.Main.WorldTitleMenuOverlay.LoadSlotOccupied[0]).IsFalse();
                AssertThat(host2.Main.WorldTitleMenuOverlay.LoadSlotOccupied[1]).IsTrue();
                AssertThat(host2.Main.WorldTitleMenuOverlay.LoadSlotSavedTimes[1]).IsGreaterEqual(1);

                // Confirm empty Slot 1 -> reports slot-missing without crashing
                host2.Tap(Key.Enter);
                await host2.Wait(() => host2.Main.TitleMenuSnapshot!.LastLoadError == "slot-missing");
                AssertThat(host2.Main.WorldTitleMenuOverlay.HasLoadError).IsTrue();
                host2.AssertHealthy();

                // Move down to occupied Slot 2 -> verify cursor updated -> Confirm -> loads directly into Scene 2 and hides overlay!
                host2.Tap(Key.Down);
                await host2.Wait(() => host2.Main.TitleMenuSnapshot!.SelectedLoadSlot == 2);
                AssertThat(host2.Main.WorldTitleMenuOverlay.SelectedLoadSlot).IsEqual(2);
                AssertThat(host2.Main.WorldTitleMenuOverlay.LoadSlotOccupied[1]).IsTrue();
                host2.Tap(Key.Enter);
                await host2.Wait(() => host2.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing
                    && host2.Main.Dynamic!.World.SceneId == 2);
                AssertThat(host2.Main.WorldTitleMenuOverlay.Visible).IsFalse();
                host2.AssertHealthy();
                AssertThat(host2.Main.Dynamic!.World.SceneId).IsEqual(2);
            }
        }
        finally
        {
            CleanupSaveNamespace(saveNamespace);
        }
    }

    [TestCase(Timeout = 20000)]
    public void Single_frame_movies_finish_without_stop_across_eviction_and_reset()
    {
        using var fixture = new SyntheticCutsceneFixture();
        var manifest = NativeCutsceneManifest.Load(fixture.ManifestUri, maxCachedRngMovies: 2);
        var screen = new Pal.Game.Rendering.PalOffscreenCompositor();
        try
        {
            using var player = new PalCutscenePlayer(screen, manifest);
            var canvas = new IndexedCanvas64K();
            foreach (int id in new[] { 1, 6, 10, 1 })
            {
                var single = new RngPlaybackSpec(id, 1, 1, 16, false);
                AssertThat(player.StartRngPlayback(single, canvas, false)).IsFalse();
                AssertThat(player.IsRngPlaying).IsFalse();
                AssertThat(player.CanvasRg8Buffer![4]).IsEqual(id == 6 ? (byte)33 : (byte)44);
            }
            AssertThat((player.RngFramesPresented, manifest.CachedRngCount, manifest.RngEvictionCount)).IsEqual((4, 2, 2));
            player.Reset();
            AssertThat(manifest.CachedRngCount).IsEqual(0);
            AssertThat(player.IsOverlayVisible).IsFalse();
            AssertThat(player.StartRngPlayback(new RngPlaybackSpec(6, 0, 1, 16, false), canvas, false)).IsTrue();
            AssertThat(player.AdvanceRngPlayback(63).Completed).IsTrue();
            AssertThat(player.IsRngPlaying).IsFalse();
            AssertThat(player.RngFramesPresented).IsEqual(2);
            AssertThat(player.CanvasRg8Buffer![4]).IsEqual((byte)33);
        }
        finally { screen.Free(); }
    }

    [TestCase(Timeout = 20000)]
    public void Single_frame_rng_owns_the_full_fade_and_skip_restores_the_target_palette()
    {
        using var fixture = new SyntheticCutsceneFixture();
        var screen = new Pal.Game.Rendering.PalOffscreenCompositor();
        try
        {
            using var player = new PalCutscenePlayer(screen, NativeCutsceneManifest.Load(fixture.ManifestUri));
            var canvas = new IndexedCanvas64K();
            var target = Enumerable.Repeat(new Pal.Core.State.PaletteRgb(128, 64, 32), 256).ToArray();
            var spec = new RngPlaybackSpec(1, 1, 1, 16, false);
            AssertThat(player.StartRngPlayback(spec, canvas, true, target)).IsTrue();
            AssertThat(player.AdvanceRngPlayback(300).Completed).IsFalse();
            AssertThat(screen.Palette.ActivePalette[44].R).IsEqual((byte)60);
            AssertThat(player.AdvanceRngPlayback(299).Completed).IsFalse();
            AssertThat(player.AdvanceRngPlayback(1).Completed).IsTrue();
            AssertThat(screen.Palette.ActivePalette[44]).IsEqual(target[44]);
            AssertThat(player.RngFramesPresented).IsEqual(1);
            AssertThat(player.StartRngPlayback(spec, canvas, true, target)).IsTrue();
            player.StopRngPlayback();
            AssertThat(player.IsRngPlaying).IsFalse();
            AssertThat(screen.Palette.ActivePalette[44]).IsEqual(target[44]);
        }
        finally { screen.Free(); }
    }

    [TestCase(Timeout = 30000)]
    public async Task Deferred_rng_reveals_the_first_frame_before_decoding_the_second()
    {
        using var world = new SyntheticCutsceneWorldFixture(0, 1, BuildCommandsJson(
            (0, """{"op":"end","mode":"keep"}"""),
            (0x0050, """{"op":"fadeOut","delay":1}"""),
            (0x0036, """{"op":"setPlayingRng","rngId":1}"""),
            (0x0037, """{"op":"playRng","startFrame":0,"endFrame":0,"speed":16}"""),
            (0, """{"op":"end","mode":"keep"}""")));
        using var cutscenes = new SyntheticCutsceneFixture(outputUri: world.AssetRootUri + "/Cutscenes");
        using var host = new CutsceneWorldHost(GameSceneConfiguration.Create(assetRootUri: world.AssetRootUri, titleMenu: false,
            saveDirectory: world.SaveDirectory, battleSeed: 1));
        await host.Wait(() => !host.Main.Dynamic!.World.EnteringScene);
        var player = host.Main.WorldCutscenePlayer!;
        var palette = host.Main.WorldCompositor!.Palette;
        bool sawIntermediate = false;
        void Sample()
        {
            if (player.RngFramesPresented == 1 && palette.ActivePalette[42].R is > 0 and < 126)
                sawIntermediate = true;
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            host.Tap(Key.Enter);
            await host.Wait(() => player.RngFramesPresented == 2);
        }
        finally { host.Main.UpdateCompleted -= Sample; }
        AssertThat(sawIntermediate).IsTrue();
        AssertThat(palette.ActivePalette[42].R).IsEqual((byte)126);
        AssertThat(host.Main.Dynamic!.World.NeedToFadeIn).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task Rng_playback_dialog_backup_0x0005_restore_and_0x0076_clear_route_through_Route_C_compositor()
    {
        // Object 1 trigger (L0001):
        //   L0001: 0x0036 setPlayingRng(1)
        //   L0002: 0x0037 playRng(start=0, end=0, speed=16)  -> paints frame 0 & frame 1 onto 64KB CutsceneCanvas
        //   L0003: RNG portrait backs up the still frame.
        //   L0004: restoring it must ignore the normal redraw delay.
        //   L0005: 0x0076 showFbp(fbpId=0xFFFF)              -> WIN95 clears CutsceneCanvas to 0 (ScreenClearRevision++)
        //   L0006: end keep
        using var world = new SyntheticCutsceneWorldFixture(
            scene1OnEnter: 0,
            obj1Trigger: 1,
            commandsJson: BuildCommandsJson(
                (0x0000, """{"op":"end","mode":"keep"}"""),
                (0x0036, """{"op":"setPlayingRng","rngId":1}"""),
                (0x0037, """{"op":"playRng","startFrame":0,"endFrame":0,"speed":16}"""),
                (0x003C, """{"op":"setDialog","box":"upper","portraitId":1,"color":0,"rngWord":1}"""),
                (0x0005, """{"op":"redraw","delayUnits":100,"updateGestures":1}"""),
                (0x0076, """{"op":"showFbp","fbpId":65535,"fade":0}"""),
                (0x0000, """{"op":"end","mode":"keep"}""")));
        using var cutscenes = new SyntheticCutsceneFixture(outputUri: world.AssetRootUri + "/Cutscenes");

        var config = GameSceneConfiguration.Create(assetRootUri: world.AssetRootUri, titleMenu: false,
            saveDirectory: world.SaveDirectory, battleSeed: 1);

        using var host = new CutsceneWorldHost(config);
        host.AssertHealthy();
        await host.Wait(() => host.Main.Dynamic is not null && !host.Main.Dynamic.World.EnteringScene);

        // Trigger Object 1 to run the full RNG -> dialog backup -> 0x0005 restore -> 0x0076 clear chain
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Dynamic!.World.ScreenRestoreRevision == 1);
        int restoredAt = host.Updates;
        await host.Wait(() => host.Updates > restoredAt);
        AssertThat(host.Main.Dynamic!.World.ScreenClearRevision).IsEqual(1);
        await host.Wait(() => host.Main.Dynamic.Trigger is null);

        host.AssertHealthy();
        AssertThat(host.Main.Dynamic!.World.CurrentPlayingRng).IsEqual(1);
        AssertThat(host.Main.WorldCutscenePlayer!.RngFramesPresented).IsGreaterEqual(2);
        AssertThat(host.Main.Dynamic.World.CutsceneCanvas.HasBackup).IsTrue();
        // Backup still holds the RNG painted pixel (index 42) from before 0x0076 clear!
        AssertThat(host.Main.Dynamic.World.CutsceneCanvas.BackupPixels[0]).IsEqual((byte)42);
        // Live canvas was cleared to 0 by WIN95 0x0076!
        AssertThat(host.Main.Dynamic.World.CutsceneCanvas.Pixels[0]).IsEqual((byte)0);
        // After trigger finishes, overlay clears back to normal exploration
        AssertThat(host.Main.WorldCutscenePlayer.IsOverlayVisible).IsFalse();
    }

    [TestCase(Timeout = 25000)]
    public async Task Ending_fallback_reveals_both_indexed_movies_before_returning_control_once()
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObject1Trigger(1)
            .WithCommandsJson(BuildCommandsJson(
                (0, """{"op":"end","mode":"keep"}"""),
                (0x00A0, """{"op":"quitGame"}"""),
                (0, """{"op":"end","mode":"keep"}""")))
            .WithPalettes(4, 5, 8).WithFbpIds(69, 70, 76, 77).WithMgoSprites(571, 572)
            .WithRngMovies(10, 11).WithBgmTracks(9, 17, 25, 26).Build();
        var manifest = ResourceLoader.Load<PalCutsceneManifest>(fixture.CutsceneManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        string uri = manifest.RngMovieUris[10];
        var movie = ResourceLoader.Load<PalRngMovie>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        movie.FrameCount = manifest.RngFrameCounts[10] = 2;
        movie.FrameOffsets = [0, 4, 9];
        movie.FrameBytecodeBlob = [0x06, 42, 43, 0, 0x02, 0x06, 44, 45, 0];
        AssertThat(ResourceSaver.Save(movie, uri)).IsEqual(Error.Ok);
        AssertThat(ResourceSaver.Save(manifest, fixture.CutsceneManifestUri)).IsEqual(Error.Ok);

        string root = $"user://ending-palettes-{fixture.Guid}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", root, titleMenu: true, settingsPath: root + "/settings.json"));
            var main = host.Main;
            host.Tap(Key.Enter);
            await host.AwaitUpdates(1);
            AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing && !main.Dynamic!.World.EnteringScene, "new game");
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldEndingActive, "0x00A0");
            var player = main.WorldCutscenePlayer!;
            var screen = main.WorldCompositor!;
            var session = player.EndingSession!;
            void AdvanceTo(EndingStepKind kind)
            {
                for (int i = 0; i < 64 && session.CurrentStep?.Kind != kind; i++) main.StepWorldEndingForHost(1000);
                AssertThat(session.CurrentStep!.Kind).IsEqual(kind);
            }
            PaletteRgb Marker(int pixel, byte index)
            {
                AssertThat(player.IsOverlayVisible).IsTrue();
                AssertThat(player.CanvasRg8Buffer![pixel * 2]).IsEqual(index);
                return screen.Palette.ActivePalette[index];
            }

            AdvanceTo(EndingStepKind.PlayEndingAnimation);
            AssertThat(player.AviFallbackNames).Contains("5.avi");
            AssertThat(Marker(0, 191)).IsEqual(default(PaletteRgb));
            main.StepWorldEndingForHost(300, anyKeyPressed: true);
            AssertThat(Marker(0, 191).R is > 0 and < 191).IsTrue();
            main.StepWorldEndingForHost(300);
            AssertThat(Marker(0, 191)).IsEqual(new PaletteRgb(191, 249, 229)); // PAT 4, FBP 70
            main.StepWorldEndingForHost(399 * 50);
            AssertThat(screen.WavePhase).IsEqual(15);
            AssertThat(Marker(0, 244)).IsEqual(new PaletteRgb(200, 152, 88)); // FBP 69, row 1
            main.StepWorldEndingForHost(50);
            AssertThat(session.CurrentStep!.Kind).IsEqual(EndingStepKind.ColorFade);
            AssertThat(screen.WaveLevel).IsEqual(0);

            AdvanceTo(EndingStepKind.FadeOut); // After RNG 11
            AdvanceTo(EndingStepKind.PlayRng);
            AssertThat(session.CurrentStep!.RngSpec!.RngId).IsEqual(10);
            AssertThat(Marker(0, 42)).IsEqual(default(PaletteRgb));
            main.StepWorldEndingForHost(300);
            AssertThat(Marker(0, 42).R is > 0 and < 218).IsTrue();
            main.StepWorldEndingForHost(466);
            AssertThat(Marker(0, 42)).IsEqual(new PaletteRgb(218, 214, 62)); // PAT 8
            AssertThat(player.CanvasRg8Buffer![4]).IsEqual((byte)0);
            main.StepWorldEndingForHost(1);
            AssertThat(Marker(2, 44)).IsEqual(new PaletteRgb(228, 220, 76));
            AssertThat(session.CurrentStep!.FbpId).IsEqual(77);
            AdvanceTo(EndingStepKind.WaitForAnyKey);
            AssertThat(Marker(0, 43)).IsEqual(new PaletteRgb(28, 100, 52)); // PAT 5, FBP 76
            AssertThat(main.WorldEndingCompletedCount).IsEqual(0);
            host.Tap(Key.Enter);
            await host.AwaitUpdates(1);
            for (int i = 0; i < 8 && main.WorldEndingActive; i++) main.StepWorldEndingForHost(1000);
            AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
            AssertThat(main.StepWorldEndingForHost(1000, true)).IsFalse();
            AssertThat(main.WorldEndingCompletedCount).IsEqual(1);
            host.Tap(Key.Enter);
            await host.AwaitUpdates(2);
            AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.Playing);
            AssertThat(player.IsOverlayVisible).IsFalse();
            AssertThat(main.WorldEndingCompletedCount).IsEqual(1);
            host.AssertHealthy();
        }
        finally { CleanupSaveNamespace(root); }
    }

    [TestCase(Timeout = 45000)]
    public async Task Ending_0x00A0_emits_EndingCompleted_and_stops_without_quit_in_automation_and_returns_to_title_in_title_menu_mode()
    {
        // Object 1 Search trigger (L0001): 0x00A0 quitGame (WIN95 PAL_EndingScreen)
        using var world = new SyntheticCutsceneWorldFixture(
            scene1OnEnter: 0,
            obj1Trigger: 1,
            commandsJson: BuildCommandsJson(
                (0x0000, """{"op":"end","mode":"keep"}"""),
                (0x00A0, """{"op":"quitGame"}"""),
                (0x0000, """{"op":"end","mode":"keep"}""")));
        using var cutscenes = new SyntheticCutsceneFixture(outputUri: world.AssetRootUri + "/Cutscenes");

        // 1. Direct automation mode: emits EndingCompleted and stops cleanly (NEVER calls GetTree().Quit())
        var autoConfig = GameSceneConfiguration.Create(assetRootUri: world.AssetRootUri, titleMenu: false,
            saveDirectory: world.SaveDirectory, battleSeed: 1);
        using (var autoHost = new CutsceneWorldHost(autoConfig))
        {
            int signalCount = 0;
            void OnEnding() => signalCount++;
            autoHost.Main.EndingCompleted += OnEnding;
            try
            {
                autoHost.AssertHealthy();
                await autoHost.Wait(() => !autoHost.Main.Dynamic!.World.EnteringScene);
                autoHost.Tap(Key.Enter);
                await autoHost.Wait(() => autoHost.Main.WorldEndingActive);
                AssertThat(autoHost.Main.WorldCutscenePlayer!.EndingSession!.IncludesAdditionalCredits).IsFalse();

                // Wait until EndingSequenceSession reaches the unique WaitForAnyKey step, then press Enter
                await autoHost.Wait(() => autoHost.Main.WorldCutscenePlayer!.WaitingForEndingKey, timeoutMs: 25000);
                autoHost.Tap(Key.Enter);

                await autoHost.Wait(() => autoHost.Main.WorldEndingCompleted, timeoutMs: 25000);
                AssertThat(signalCount).IsEqual(1);
                AssertThat(autoHost.Main.WorldEndingCompletedCount).IsEqual(1);
                AssertThat(autoHost.Main.WorldEndingStopped).IsTrue();
                AssertThat(GodotObject.IsInstanceValid(autoHost.Main)).IsTrue();
                AssertThat(autoHost.Main.WorldCutscenePlayer!.AviFallbackNames).Contains("4.avi", "5.avi", "6.avi");
                autoHost.AssertHealthy();
            }
            finally
            {
                autoHost.Main.EndingCompleted -= OnEnding;
            }
        }

        // 2. Title menu mode: emits EndingCompleted AND returns to Title Main Menu!
        var titleConfig = GameSceneConfiguration.Create(assetRootUri: world.AssetRootUri, titleMenu: true,
            saveDirectory: world.SaveDirectory, battleSeed: 1);
        using (var titleHost = new CutsceneWorldHost(titleConfig))
        {
            int signalCount = 0;
            void OnEnding() => signalCount++;
            titleHost.Main.EndingCompleted += OnEnding;
            try
            {
                titleHost.AssertHealthy();
                // Advance IntroLogo -> IntroTitleSplash -> MainMenu -> New Game (Playing)
                titleHost.Tap(Key.Enter);
                await titleHost.Wait(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash);
                titleHost.Tap(Key.Enter);
                await titleHost.Wait(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu);
                titleHost.Tap(Key.Enter);
                await titleHost.Wait(() => titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing);
                await titleHost.Wait(() => !titleHost.Main.Dynamic!.World.EnteringScene);

                // Trigger 0x00A0 ending
                titleHost.Tap(Key.Enter);
                await titleHost.Wait(() => titleHost.Main.WorldCutscenePlayer!.WaitingForEndingKey, timeoutMs: 25000);
                titleHost.Tap(Key.Enter);

                await titleHost.Wait(() => titleHost.Main.WorldEndingCompleted
                    && titleHost.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu, timeoutMs: 25000);
                AssertThat(signalCount).IsEqual(1);
                AssertThat(titleHost.Main.WorldEndingStopped).IsFalse();
                AssertThat(titleHost.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
                titleHost.AssertHealthy();
            }
            finally
            {
                titleHost.Main.EndingCompleted -= OnEnding;
            }
        }
    }

    private static string BuildCommandsJson(params (int Opcode, string Body)[] commands)
    {
        var array = new JsonArray();
        for (int i = 0; i < commands.Length; i++)
        {
            var node = JsonNode.Parse(commands[i].Body)!.AsObject();
            node["label"] = $"L{i:D4}";
            node["next"] = i == commands.Length - 1 ? null : $"L{i + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{i}},"opcode":{{commands[i].Opcode}},"operands":[0,0,0]}""")!;
            array.Add(node);
        }
        return array.ToJsonString();
    }

    private static async Task SaveSlotViaMenu(CutsceneWorldHost host, int slot)
    {
        var menu = host.Main.Menu!;
        host.Tap(Key.Escape);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.MainMenu);
        if (menu.SelectedEntry != 1)
        {
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedEntry == 1);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemItems);
        if (menu.SelectedSystemItem != 0)
        {
            host.Tap(Key.Up);
            await host.Wait(() => menu.SelectedSystemItem == 0);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemMenu && menu.SystemIntent == ExplorationSystemIntent.Save);
        while (menu.SelectedSaveSlot < slot)
        {
            int cur = menu.SelectedSaveSlot;
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedSaveSlot > cur);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.CurrentRecoverySlot == slot && menu.PendingSave is null);
        while (menu.Mode != ExplorationMenuMode.Closed)
        {
            var prev = menu.Mode;
            host.Tap(Key.Escape);
            await host.Wait(() => menu.Mode != prev);
        }
    }

    private static void CleanupSaveNamespace(string saveNamespace)
    {
        string path = ProjectSettings.GlobalizePath(saveNamespace);
        if (Directory.Exists(path))
            Directory.Delete(path, true);
    }

    /// <summary>100% synthetic cutscene package prepared through production PrepareCutscenes.Prepare.</summary>
    internal sealed class SyntheticCutsceneFixture : IDisposable
    {
        private readonly string inputDir;
        private readonly string outputDir;
        public string OutputUri { get; }
        public string ManifestUri => PrepareResult.ManifestUri;
        public PrepareCutscenesResult PrepareResult { get; }
        public byte[] Rng6Frame0 { get; } = [0x06, 11, 22, 0x00];
        public byte[] Rng6Frame1 { get; } = [0x02, 0x06, 33, 44, 0x13];
        public byte[] Rng1Frame0 { get; } = [0x06, 42, 43, 0x00];
        public byte[] Rng1Frame1 { get; } = [0x02, 0x06, 44, 45, 0x13];

        public SyntheticCutsceneFixture(bool includeEndingWaveFbp = false, bool includeBattlefield0Fbp = false, string? outputUri = null)
        {
            string id = Guid.NewGuid().ToString("N");
            // PrepareCutscenes requires input outside the Godot project (tests/Pal.Game.Tests).
            inputDir = Path.Combine(GameProjectMount.RepositoryRoot, "tests", "pal-cutscene-test-in-" + id);
            OutputUri = outputUri ?? ("res://Assets/RuntimeTests/cutscene-test-out-" + id);
            outputDir = ProjectSettings.GlobalizePath(OutputUri);
            if (outputUri is not null && Directory.Exists(outputDir)) Directory.Delete(outputDir, true);
            try
            {
                PrepareResult = PrepareFixture(includeEndingWaveFbp, includeBattlefield0Fbp);
            }
            catch (Exception failure)
            {
                // A failed constructor never reaches the caller's using statement.
                try { Dispose(); }
                catch (AggregateException cleanup) { throw new AggregateException(failure, cleanup); }
                throw;
            }
        }

        private PrepareCutscenesResult PrepareFixture(bool includeEndingWaveFbp, bool includeBattlefield0Fbp)
        {
            Directory.CreateDirectory(Path.Combine(inputDir, "rng"));
            Directory.CreateDirectory(Path.Combine(inputDir, "fbp"));
            Directory.CreateDirectory(Path.Combine(inputDir, "sprites"));

            byte[] prng1 = SerializePrngV1(Rng1Frame0, Rng1Frame1);
            byte[] prng6 = SerializePrngV1(Rng6Frame0, Rng6Frame1);
            File.WriteAllBytes(Path.Combine(inputDir, "rng", "rng_0001.bin"), prng1);
            File.WriteAllBytes(Path.Combine(inputDir, "rng", "rng_0006.bin"), prng6);
            File.WriteAllBytes(Path.Combine(inputDir, "rng", "rng_0010.bin"), prng1);

            byte[] fbp2 = new byte[64000]; Array.Fill(fbp2, (byte)22);
            byte[] fbp3 = new byte[64000]; Array.Fill(fbp3, (byte)33);
            File.WriteAllBytes(Path.Combine(inputDir, "fbp", "fbp_0002.bin"), fbp2);
            File.WriteAllBytes(Path.Combine(inputDir, "fbp", "fbp_0003.bin"), fbp3);
            byte[] fbp4 = new byte[64000]; Array.Fill(fbp4, (byte)44);
            File.WriteAllBytes(Path.Combine(inputDir, "fbp", "fbp_0004.bin"), fbp4);

            var fbpEntries = new List<object>
            {
                new
                {
                    id = 2, indicesPath = "fbp/fbp_0002.bin", format = "indexed-8bit-raw", width = 320, height = 200, byteLength = 64000,
                    sourceArchive = "fbp.mkf", sourceChunkBytes = 1000, sourceSha256 = new string('3', 64), indicesSha256 = Sha256Hex(fbp2)
                },
                new
                {
                    id = 3, indicesPath = "fbp/fbp_0003.bin", format = "indexed-8bit-raw", width = 320, height = 200, byteLength = 64000,
                    sourceArchive = "fbp.mkf", sourceChunkBytes = 1000, sourceSha256 = new string('4', 64), indicesSha256 = Sha256Hex(fbp3)
                },
                new
                {
                    id = 4, indicesPath = "fbp/fbp_0004.bin", format = "indexed-8bit-raw", width = 320, height = 200, byteLength = 64000,
                    sourceArchive = "fbp.mkf", sourceChunkBytes = 1000, sourceSha256 = new string('5', 64), indicesSha256 = Sha256Hex(fbp4)
                }
            };

            if (includeBattlefield0Fbp)
            {
                byte[] fbp0 = new byte[64000]; Array.Fill(fbp0, (byte)11);
                File.WriteAllBytes(Path.Combine(inputDir, "fbp", "fbp_0000.bin"), fbp0);
                fbpEntries.Add(new
                {
                    id = 0, indicesPath = "fbp/fbp_0000.bin", format = "indexed-8bit-raw", width = 320, height = 200, byteLength = 64000,
                    sourceArchive = "fbp.mkf", sourceChunkBytes = 1000, sourceSha256 = new string('0', 64), indicesSha256 = Sha256Hex(fbp0)
                });
            }

            if (includeEndingWaveFbp)
            {
                byte[] fbp69 = new byte[64000]; Array.Fill(fbp69, (byte)69);
                byte[] fbp70 = new byte[64000]; Array.Fill(fbp70, (byte)70);
                File.WriteAllBytes(Path.Combine(inputDir, "fbp", "fbp_0069.bin"), fbp69);
                File.WriteAllBytes(Path.Combine(inputDir, "fbp", "fbp_0070.bin"), fbp70);
                fbpEntries.Add(new
                {
                    id = 69, indicesPath = "fbp/fbp_0069.bin", format = "indexed-8bit-raw", width = 320, height = 200, byteLength = 64000,
                    sourceArchive = "fbp.mkf", sourceChunkBytes = 1000, sourceSha256 = new string('7', 64), indicesSha256 = Sha256Hex(fbp69)
                });
                fbpEntries.Add(new
                {
                    id = 70, indicesPath = "fbp/fbp_0070.bin", format = "indexed-8bit-raw", width = 320, height = 200, byteLength = 64000,
                    sourceArchive = "fbp.mkf", sourceChunkBytes = 1000, sourceSha256 = new string('8', 64), indicesSha256 = Sha256Hex(fbp70)
                });
            }

            var sprites = new List<object>();
            void AddMarker(int id, int height, byte color, int frameCount)
            {
                string spritePath = $"sprites/mgo_{id:D4}.json";
                var bytes = WriteMgoSprite(Path.Combine(inputDir, spritePath), id, 4, height, color, frameCount);
                sprites.Add(new
                {
                    id, spritePath, frameCount, sourceArchive = "mgo.mkf", sourceChunkBytes = 64,
                    sourceSha256 = new string('5', 64), spriteSha256 = Sha256Hex(bytes)
                });
            }
            AddMarker(71, 4, 71, 1);
            AddMarker(73, 4, 73, 2);
            if (includeEndingWaveFbp)
            {
                AddMarker(571, 200, 81, 2);
                AddMarker(572, 4, 91, 4);
            }

            File.WriteAllText(Path.Combine(inputDir, "cutscene-manifest.json"), JsonSerializer.Serialize(new
            {
                formatVersion = 1,
                command = "export-cutscenes",
                sources = new
                {
                    rngMkf = new { archive = "rng.mkf", byteLength = 512, sha256 = new string('a', 64), chunkCount = 12 },
                    fbpMkf = new { archive = "fbp.mkf", byteLength = 1024, sha256 = new string('b', 64), chunkCount = 80 },
                    mgoMkf = new { archive = "mgo.mkf", byteLength = 2048, sha256 = new string('c', 64), chunkCount = 640 }
                },
                rngMovies = new object[]
                {
                    new
                    {
                        id = 1, binaryPath = "rng/rng_0001.bin", format = "prng-v1", width = 320, height = 200,
                        frameCount = 2, totalBytecodeBytes = Rng1Frame0.Length + Rng1Frame1.Length, binaryByteLength = prng1.Length,
                        sourceArchive = "rng.mkf", sourceChunkBytes = 64, sourceSha256 = new string('1', 64), binarySha256 = Sha256Hex(prng1)
                    },
                    new
                    {
                        id = 6, binaryPath = "rng/rng_0006.bin", format = "prng-v1", width = 320, height = 200,
                        frameCount = 2, totalBytecodeBytes = Rng6Frame0.Length + Rng6Frame1.Length, binaryByteLength = prng6.Length,
                        sourceArchive = "rng.mkf", sourceChunkBytes = 64, sourceSha256 = new string('2', 64), binarySha256 = Sha256Hex(prng6)
                    },
                    new
                    {
                        id = 10, binaryPath = "rng/rng_0010.bin", format = "prng-v1", width = 320, height = 200,
                        frameCount = 2, totalBytecodeBytes = Rng1Frame0.Length + Rng1Frame1.Length, binaryByteLength = prng1.Length,
                        sourceArchive = "rng.mkf", sourceChunkBytes = 64, sourceSha256 = new string('1', 64), binarySha256 = Sha256Hex(prng1)
                    }
                },
                emptyRngIds = Array.Empty<int>(),
                fbpImages = fbpEntries.ToArray(),
                emptyFbpIds = Array.Empty<int>(),
                mgoSprites = sprites,
                emptyMgoIds = Array.Empty<int>()
            }));

            return PrepareCutscenes.Prepare(inputDir, outputDir);
        }

        private static byte[] SerializePrngV1(params byte[][] frames)
        {
            int totalPayload = frames.Sum(f => f.Length);
            byte[] output = new byte[12 + frames.Length * 4 + totalPayload];
            Encoding.ASCII.GetBytes("PRNG").CopyTo(output, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(6, 2), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), (uint)frames.Length);
            int dataPos = 12 + frames.Length * 4;
            for (int i = 0; i < frames.Length; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12 + i * 4, 4), (uint)frames[i].Length);
                frames[i].CopyTo(output, dataPos);
                dataPos += frames[i].Length;
            }
            return output;
        }

        private static byte[] WriteMgoSprite(string path, int id, int width, int height, byte color, int frameCount)
        {
            var frames = new object[frameCount];
            for (int f = 0; f < frameCount; f++)
            {
                byte[] idx = new byte[width * height]; Array.Fill(idx, (byte)(color + f));
                byte[] alpha = new byte[width * height]; Array.Fill(alpha, (byte)255);
                frames[f] = new
                {
                    frameIndex = f,
                    width,
                    height,
                    indicesBase64 = Convert.ToBase64String(idx),
                    alphaBase64 = Convert.ToBase64String(alpha)
                };
            }
            string json = JsonSerializer.Serialize(new
            {
                formatVersion = 1,
                id,
                sourceArchive = "mgo.mkf",
                encoding = "Windows YJ2",
                frameCount,
                frames
            });
            File.WriteAllText(path, json);
            return File.ReadAllBytes(path);
        }

        private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

        public void Dispose()
        {
            var errors = new List<Exception>();
            foreach (string dir in new[] { inputDir, outputDir })
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 0) throw new AggregateException(errors);
        }
    }

    /// <summary>Minimal synthetic 1- or 2-scene PalWorldManifest fixture for cutscene/title/ending tests.</summary>
    private sealed class SyntheticCutsceneWorldFixture : IDisposable
    {
        private const string FakeSha = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
        public string AssetRootUri { get; }
        public string RootUri => AssetRootUri + "/World";
        public string ManifestUri => RootUri + "/WorldManifest.tres";
        public string SaveDirectory { get; } = $"user://cutscene-world-{Guid.NewGuid():N}";

        public SyntheticCutsceneWorldFixture(int scene1OnEnter, int obj1Trigger, string commandsJson, bool includeScene2 = false)
        {
            AssetRootUri = "res://Assets/RuntimeTests/cutscene-world-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));
            WriteMinimalTitleDomains(AssetRootUri, FakeSha);

            var pal0Day = new PalPalette
            {
                PaletteId = 0, Lighting = "day", SelectedLighting = "day",
                Rgb = Enumerable.Range(0, 768).Select(i => (byte)(i & 255)).ToArray(),
            };
            Save(pal0Day, "Palettes/Palette-0.tres");
            Save(SyntheticPalette.CreateResource(1), "Palettes/Palette-1.tres");

            var map1 = SaveMap(1);
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in new[] { 1, 2, 3, 4, 5, 6, 10 })
            {
                string rel = $"Sprites/Sprite-{sid}.tres";
                sprites[sid] = SaveSprite(sid, rel);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            var globalObjs = new[]
            {
                new PalGlobalEventObject
                {
                    OwnerId = 1, X = 144, Y = 120, State = 1, VanishTime = 0, Layer = 0,
                    TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1, Direction = 0, CurrentFrame = 0,
                }
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.tres");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive
            {
                FormatVersion = 1, SourceIdentity = FakeSha, InstructionCount = instructionCount, IndexText = indexText,
            };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.tres");

            var scene1 = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 1, BundleSha256 = FakeSha,
                SpriteIds = [10], Map = map1, Palette = pal0Day,
            };
            scene1.Sprites.Add(sprites[10]);
            Save(scene1, "Scenes/Scene-1.tres");

            if (includeScene2)
            {
                var scene2 = new PalSceneData
                {
                    SceneId = 2, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0,
                    WEventObjectIndex = 1, NextEventObjectIndex = 1, BundleSha256 = FakeSha,
                    SpriteIds = [], Map = map1, Palette = pal0Day,
                };
                Save(scene2, "Scenes/Scene-2.tres");
            }

            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1, SceneId = 1, EnteringScene = true,
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = [0],
            };
            for (int r = 0; r < 6; r++)
            {
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, SpriteNum = r + 1, Level = r + 1, MaxHp = 100, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], AttackStrength = 20, MagicStrength = 15, Defense = 10,
                    Dexterity = 12, FleeRate = 10, WalkFrames = 3, Magic = [],
                });
            }

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1,
                BundleSha256 = FakeSha,
                ScenesSelection = includeScene2 ? "1,2" : "1",
                TotalSceneCount = includeScene2 ? 2 : 1,
                SelectedSceneIds = includeScene2 ? [1, 2] : [1],
                DefaultPaletteId = 0,
                DefaultLighting = "day",
                SpriteUris = spriteUris,
                PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3],
                PartyRoleNameWords = [0, 0, 0, 0, 0, 0],
                FollowerSpriteIds = [],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.tres",
                EventArchiveUri = RootUri + "/EventArchive.tres",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.tres";
            manifest.PaletteUris[1] = RootUri + "/Palettes/Palette-1.tres";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.tres", TilesResourceUri = RootUri + "/Tiles/Tiles-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 1, Selected = true, SpriteIds = [10], SceneResourceUri = RootUri + "/Scenes/Scene-1.tres" });
            if (includeScene2)
            {
                manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 2, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0, WEventObjectIndex = 1, NextEventObjectIndex = 1, Selected = true, SpriteIds = [], SceneResourceUri = RootUri + "/Scenes/Scene-2.tres" });
            }
            Save(manifest, "WorldManifest.tres");
            Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.EnsureMissingDomains(AssetRootUri);
        }

        private PalMap SaveMap(int mapId)
        {
            var tiles = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
            {
                var img = Image.CreateEmpty(32, 15, false, Image.Format.Rgba8);
                img.Fill(new Color(0.2f, 0.3f, 0.4f, 1f));
                tiles.Frames.Add(new PalFrame
                {
                    Index = f, Width = 32, Height = 15,
                    Indices = new byte[32 * 15], Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            Save(tiles, $"Tiles/Tiles-{mapId}.tres");
            const int cells = 16384;
            var topFrames = new int[cells];
            Array.Fill(topFrames, -1);
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2,
                DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                RawCells = new long[cells], BottomFrames = new int[cells],
                TopFrames = topFrames, BottomHeights = new int[cells],
                TopHeights = new int[cells], Blocked = new byte[cells],
                Tiles = tiles,
            };
            Save(map, $"Maps/Map-{mapId}.tres");
            return map;
        }

        private PalSprite SaveSprite(int spriteId, string relativePath)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color(0.7f, 0.5f, 0.3f, 1f));
                sprite.Frames.Add(new PalFrame
                {
                    Index = f, Width = 16, Height = 24,
                    Indices = new byte[16 * 24], Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            Save(sprite, relativePath);
            return sprite;
        }

        private void Save(Resource res, string relativePath)
        {
            string full = ProjectSettings.GlobalizePath(RootUri + "/" + relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (ResourceSaver.Save(res, RootUri + "/" + relativePath) != Error.Ok)
                throw new IOException("Could not save synthetic fixture resource: " + relativePath);
        }

        public void Dispose()
        {
            string disk = ProjectSettings.GlobalizePath(AssetRootUri);
            if (Directory.Exists(disk)) Directory.Delete(disk, true);
            CleanupSaveNamespace(SaveDirectory);
        }

        private static void WriteMinimalTitleDomains(string assetRootUri, string sha)
        {
            static void SaveAt(string uri, Resource res)
            {
                string full = ProjectSettings.GlobalizePath(uri);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                if (ResourceSaver.Save(res, uri) != Error.Ok)
                    throw new IOException("Could not save synthetic resource: " + uri);
            }

            const string menuGlyphs =
                "0123456789:/ *X-()%" +
                "状态装备物品仙术系统进度读取存储保存音乐音效主返回标题退出结束游戏新的开始旧的回忆确认取消金钱" +
                "等级体力真气经验武术灵力防御身法吉运头戴身穿披挂手持脚穿佩戴是否持有价格使用一二三四五空档" +
                "移动模式经典平滑开关窗口全屏音量中文简体繁体英文李逍遥赵灵儿林月如阿奴" +
                "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
            var font = new PalDialogueFont { FormatVersion = 1, SourceIdentity = sha };
            var seenGlyphs = new HashSet<int>();
            foreach (System.Text.Rune rune in menuGlyphs.EnumerateRunes())
            {
                if (!seenGlyphs.Add(rune.Value)) continue;
                font.Glyphs.Add(new PalDialogueGlyph { Codepoint = rune.Value, Width = 8, Height = 15, RowBytes = 1, Bitmap = new byte[15] });
            }
            SaveAt(assetRootUri + "/Dialogue/Dialogue/Font.tres", font);
            SaveAt(assetRootUri + "/Dialogue/Dialogue/Portrait-001.tres",
                Synthetic.SyntheticIndexedFrame.CreateDialogueImage(48, 48, 21, sha));
            SaveAt(assetRootUri + "/Dialogue/Dialogue/Language.zh-Hans.tres", new PalDialogueLanguage { FormatVersion = 1, Language = "zh-Hans", SourceIdentity = sha });
            for (int i = 0; i < 3; i++)
            {
                SaveAt(assetRootUri + $"/Dialogue/Dialogue/Prompt-{i:D2}.tres", new PalDialogueIndexedImage
                {
                    Width = 8, Height = 8,
                    PaletteIndices = new byte[64],
                    Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
                });
            }

            string bgmUri = assetRootUri + "/Audio/Bgm/bgm_0001.res";
            SaveAt(bgmUri, new PalRixTrack { TrackId = 1, SampleRate = 44100, RixBytes = [0x55, 0xAA, 0x00, 0x01], SourceArchive = "mus.mkf", SourceSha256 = sha });
            var audio = new PalAudioManifest { FormatVersion = 2, BundleSha256 = sha };
            audio.BgmTracks.Add(new PalAudioTrackRecord { TrackId = 1, StreamUri = bgmUri, SampleRate = 44100, LoopEnabled = true, SourceArchive = "mus.mkf", SourceSha256 = sha, WavSha256 = sha, Format = "rix" });
            audio.BgmStreamUris[1] = bgmUri;
            SaveAt(assetRootUri + "/Audio/PalAudioManifest.tres", audio);

            var campaign = new PalCampaignData
            {
                FormatVersion = 1, Profile = "faithful", ObjectVariant = "win95", SourceSha256 = sha,
                LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
                EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
            };
            campaign.Roles.Add(new PalCampaignRole { RoleId = 0, Level = 1, Hp = 100, MaxHp = 100, Mp = 50, MaxMp = 50, AttackStrength = 10, MagicStrength = 10, Defense = 10, Dexterity = 10, FleeRate = 10, WalkFrames = 3 });
            SaveAt(assetRootUri + "/CampaignData/PalCampaignData.tres", campaign);
        }
    }

    private sealed class CutsceneWorldHost : IDisposable
    {
        private readonly ISceneRunner runner;
        public Main Main { get; }
        public List<string> Failures { get; } = [];
        public int Updates { get; private set; }

        public CutsceneWorldHost(GameSceneConfiguration selection)
        {
            Main = new Main();
            Main.Configure(selection);
            Main.Failed += OnFailed;
            Main.UpdateCompleted += OnUpdated;
            try { runner = ISceneRunner.Load(Main, autoFree: true); }
            catch
            {
                Main.Failed -= OnFailed;
                Main.UpdateCompleted -= OnUpdated;
                if (GodotObject.IsInstanceValid(Main)) Main.Free();
                throw;
            }
        }

        private void OnFailed(string msg) => Failures.Add(msg);
        private void OnUpdated() => Updates++;

        public void AssertHealthy()
        {
            AssertThat(Main.Failure).IsNull();
            AssertThat(Failures.Count).IsEqual(0);
        }

        public void Tap(Key key)
        {
            runner.SimulateKeyPress(key);
            runner.SimulateKeyRelease(key);
        }

        public async Task Wait(Func<bool> predicate, int timeoutMs = 8000)
        {
            ulong start = Time.GetTicksMsec();
            while (!predicate())
            {
                AssertHealthy();
                if (Time.GetTicksMsec() - start > (ulong)timeoutMs)
                    throw new TimeoutException($"Timed out after {timeoutMs}ms waiting for cutscene/title/ending boundary; updates={Updates}; failure={Main.Failure}");
                await runner.AwaitIdleFrame();
            }
            AssertHealthy();
        }

        public void Dispose()
        {
            Main.Failed -= OnFailed;
            Main.UpdateCompleted -= OnUpdated;
            runner.Dispose();
        }
    }
}
