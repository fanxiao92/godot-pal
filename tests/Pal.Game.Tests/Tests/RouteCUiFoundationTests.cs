using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Dialogue;
using Pal.Game.Rendering;
using Pal.Game.Resources;
using Pal.Game.UI;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M14-4 (#415) Headless integration tests for the Route C layered hybrid UI shared foundation:
/// - Unified fullscreen FBP entry on PalOffscreenCompositor (FBP 0/1/2 reuse, wave routing, fail-closed validation)
/// - Shared RG8 UI slice table (PalUiSpriteSheet caching and fail-closed missing frame rejection)
/// - Classic PAL nine-slice (0..8 / 9..17) and single-line (44..46) box drawer with 6px shadow
/// - Batched indexed text buffer backed by PalRg8FrameBuffer (zero per-pixel DrawRect(1x1), 0xF9 sentinel)
/// - Shared 256x1 LUT UI shader (color_shift, mono_color_index, selected_blink_slot without mutating LUT or BackupIndexViewport)
/// - Standalone local 256x1 LUT fallback when no external compositor is attached.</summary>
[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Rendering")]
public class RouteCUiFoundationTests
{
    [TestCase(Timeout = 15000)]
    public async Task Compositor_fullscreen_fbp_entry_routes_fbp_0_1_2_reuses_rg8_texture_and_rejects_invalid_fbp()
    {
        var compositor = new PalOffscreenCompositor();
        var layers = FbpLayers(compositor);
        using var mounted = CanvasDraw.Observe(layers);
        using var runner = ISceneRunner.Load(compositor, autoFree: true);
        AssertThat(compositor.IsNodeReady()).IsTrue();
        await mounted.WaitAsync(); // Initial draws cannot acknowledge a later FBP submission.

        AssertThat(compositor.ActiveFullScreenFbpId).IsNull();
        AssertThat(compositor.FullScreenFbpUploadCount).IsEqual(0);

        var fbp0 = CreateSyntheticFbp(fbpId: 0, fillIndex: 0x12);
        var fbp1 = CreateSyntheticFbp(fbpId: 1, fillIndex: 0x34);
        var fbp2 = CreateSyntheticFbp(fbpId: 2, fillIndex: 0x56);

        compositor.SetFullScreenFbpOverlay(fbp0);
        AssertThat(compositor.ActiveFullScreenFbpId).IsEqual(0);
        AssertThat(compositor.FullScreenFbpUploadCount).IsEqual(1);
        AssertThat(compositor.FullScreenOverlayUsesWave).IsFalse();

        // Switching to FBP 1 and FBP 2 updates the reusable 320x200 RG8 texture in place
        compositor.SetFullScreenFbpOverlay(fbp1);
        AssertThat(compositor.ActiveFullScreenFbpId).IsEqual(1);
        AssertThat(compositor.FullScreenFbpUploadCount).IsEqual(2);

        using var waved = CanvasDraw.Observe(layers);
        compositor.SetFullScreenFbpOverlay(fbp2, colorShift: 2, applyWave: true);
        AssertThat(compositor.ActiveFullScreenFbpId).IsEqual(2);
        AssertThat(compositor.FullScreenFbpUploadCount).IsEqual(3);
        AssertThat(compositor.FullScreenOverlayUsesWave).IsTrue();
        AssertThat(compositor.BackgroundColorShift).IsEqual(2);
        await waved.WaitAsync();

        using var cleared = CanvasDraw.Observe(layers);
        compositor.ClearFullScreenFbpOverlay();
        AssertThat(compositor.ActiveFullScreenFbpId).IsNull();
        AssertThat(compositor.FullScreenOverlayUsesWave).IsFalse();

        // Fail-closed on malformed FBP dimensions/byte length
        var badFbp = new PalFbpImage { FbpId = 99, Width = 160, Height = 100, Indices = new byte[10] };
        AssertThrown(() => compositor.SetFullScreenFbpOverlay(badFbp))
            .IsInstanceOf<InvalidDataException>();

        await cleared.WaitAsync();
    }

    private static CanvasItem[] FbpLayers(PalOffscreenCompositor compositor) =>
    [
        compositor.BgIndexViewport.GetNode<PalIndexedDrawLayer>("BgIndexLayer"),
        compositor.CompositeIndexViewport.GetNode<PalIndexedDrawLayer>("ForegroundIndexLayer"),
    ];

    [TestCase(Timeout = 15000)]
    public async Task Waved_fbp_background_draw_alone_cannot_acknowledge_the_submission()
    {
        var compositor = new PalOffscreenCompositor();
        var layers = FbpLayers(compositor);
        using var mounted = CanvasDraw.Observe(layers);
        using var runner = ISceneRunner.Load(compositor, autoFree: true);
        await mounted.WaitAsync();

        var tree = compositor.GetTree();
        var background = compositor.BgIndexViewport.GetNode<PalIndexedDrawLayer>("BgIndexLayer");
        var foreground = compositor.CompositeIndexViewport.GetNode<PalIndexedDrawLayer>("ForegroundIndexLayer");
        var fbp2 = CreateSyntheticFbp(fbpId: 2, fillIndex: 0x56);
        bool bgDrawn = false, fgDrawn = false;
        (bool Background, bool Foreground) handoff = default;
        void OnBackgroundDraw() => bgDrawn = true;
        void OnForegroundDraw() => fgDrawn = true;
        void BeforeHandoff() => handoff = (bgDrawn, fgDrawn);
        static (int Draw, int Exit) Connections(CanvasItem item) =>
            (item.GetSignalConnectionList(CanvasItem.SignalName.Draw).Count,
             item.GetSignalConnectionList(Node.SignalName.TreeExiting).Count);

        background.Draw += OnBackgroundDraw;
        foreground.Draw += OnForegroundDraw;
        tree.ProcessFrame += BeforeHandoff;
        try
        {
            var bgInitial = Connections(background);
            var fgInitial = Connections(foreground);
            void AssertConnections(CanvasDraw observation, bool armed)
            {
                int extra = armed ? 1 : 0;
                AssertThat(observation.IsFrameConnected).IsEqual(armed);
                AssertThat(Connections(background)).IsEqual((bgInitial.Draw + extra, bgInitial.Exit + extra));
                AssertThat(Connections(foreground)).IsEqual((fgInitial.Draw + extra, fgInitial.Exit + extra));
            }

            foreground.Hide();
            using var hidden = new CanvasDraw(500, layers);
            AssertConnections(hidden, armed: true);
            compositor.SetFullScreenFbpOverlay(fbp2, colorShift: 2, applyWave: true);
            bool expired = false;
            try { await hidden.WaitAsync(); }
            catch (TimeoutException) { expired = true; }
            AssertThat(expired).IsTrue();
            AssertThat(handoff).IsEqual((true, false));
            AssertThat(fgDrawn).IsFalse();
            AssertConnections(hidden, armed: false);

            // Showing the foreground queues its own draw; drain it before testing Clear.
            using var shown = CanvasDraw.Observe(foreground);
            foreground.Show();
            await shown.WaitAsync();
            bgDrawn = fgDrawn = false;
            handoff = default;
            using var fresh = CanvasDraw.Observe(layers);
            AssertConnections(fresh, armed: true);
            compositor.ClearFullScreenFbpOverlay();
            await fresh.WaitAsync();
            AssertThat(handoff).IsEqual((true, true));
            AssertConnections(fresh, armed: false);
        }
        finally
        {
            tree.ProcessFrame -= BeforeHandoff;
            foreground.Draw -= OnForegroundDraw;
            background.Draw -= OnBackgroundDraw;
        }
    }

    [TestCase(Timeout = 15000)]
    public async Task UiSpriteSheet_and_BoxDrawer_cache_rg8_slices_and_build_exact_nineslice_and_singleline_plans_with_6px_shadow()
    {
        var uiSprite = CreateSyntheticUiSprite(frameCount: 71);
        var sheet = new PalUiSpriteSheet(uiSprite);

        AssertThat(sheet.SpriteId).IsEqual(9);
        AssertThat(sheet.FrameCount).IsEqual(71);
        AssertThat(sheet.CachedSliceCount).IsEqual(0);
        AssertThat(sheet.HasFrame(44)).IsTrue();
        AssertThat(sheet.HasFrame(999)).IsFalse();

        // Repeated GetSlice returns cached RG8 ImageTexture instance
        var first = sheet.GetSlice(44);
        var second = sheet.GetSlice(44);
        AssertThat(ReferenceEquals(first.Texture, second.Texture)).IsTrue();
        AssertThat(sheet.CachedSliceCount).IsEqual(1);

        // Fail-closed on missing frame
        AssertThrown(() => sheet.GetSlice(999)).IsInstanceOf<InvalidDataException>();

        // Nine-slice style 0 (frames 0..8): 2 interior rows x 3 interior cols => 4x5 = 20 tiles
        var nineSlice0 = PalUiBoxDrawer.BuildNineSlicePlan(sheet, new Vector2I(16, 20), rows: 2, columns: 3, style: 0);
        AssertThat(nineSlice0.ShadowOffset).IsEqual(PalUiBoxDrawer.DefaultShadowOffset);
        AssertThat(nineSlice0.BodyRect).IsEqual(new Rect2I(16, 20, 8 + 16 * 3 + 8, 8 + 16 * 2 + 8));
        AssertThat(nineSlice0.TotalRect).IsEqual(new Rect2I(16, 20, 64 + 6, 48 + 6));
        AssertThat(nineSlice0.ForegroundCommands.Count).IsEqual(20);
        AssertThat(nineSlice0.ShadowCommands.Count).IsEqual(20);
        AssertThat(nineSlice0.ForegroundCommands[0].FrameIndex).IsEqual(0);
        AssertThat(nineSlice0.ForegroundCommands[0].Position).IsEqual(new Vector2I(16, 20));
        AssertThat(nineSlice0.ShadowCommands[0].Position).IsEqual(new Vector2I(22, 26));
        AssertThat(nineSlice0.ForegroundCommands[^1].FrameIndex).IsEqual(8);

        // Nine-slice style 1 (frames 9..17)
        var nineSlice1 = PalUiBoxDrawer.BuildNineSlicePlan(sheet, new Vector2I(0, 0), rows: 1, columns: 1, style: 1);
        AssertThat(nineSlice1.ForegroundCommands[0].FrameIndex).IsEqual(9);
        AssertThat(nineSlice1.ForegroundCommands[^1].FrameIndex).IsEqual(17);

        // Single-line box (frames 44, 45 * length, 46): length=4 => 6 tiles + 6 shadows
        var singleLine = PalUiBoxDrawer.BuildSingleLinePlan(sheet, new Vector2I(40, 100), length: 4);
        AssertThat(singleLine.ShadowOffset).IsEqual(6);
        AssertThat(singleLine.BodyRect).IsEqual(new Rect2I(40, 100, 8 + 16 * 4 + 8, 16));
        AssertThat(singleLine.TotalRect).IsEqual(new Rect2I(40, 100, 80 + 6, 16 + 6));
        AssertThat(singleLine.ForegroundCommands.Count).IsEqual(6);
        AssertThat(singleLine.ShadowCommands.Count).IsEqual(6);
        AssertThat(singleLine.ForegroundCommands[0].FrameIndex).IsEqual(44);
        AssertThat(singleLine.ForegroundCommands[1].FrameIndex).IsEqual(45);
        AssertThat(singleLine.ForegroundCommands[5].FrameIndex).IsEqual(46);
        AssertThat(singleLine.ShadowCommands[0].Position).IsEqual(new Vector2I(46, 106));

        // Mount PalUiBoxLayer with bound external LUT controller
        using var paletteController = new PalLutPaletteController();
        using var lutContext = new PalUiLutContext(paletteController);
        var boxLayer = new PalUiBoxLayer();
        boxLayer.BindLutContext(lutContext);
        boxLayer.SetPlans([nineSlice0, singleLine]);
        using var drawn = CanvasDraw.Observe(
            boxLayer.GetNode<PalIndexedDrawLayer>("BoxShadowLayer"),
            boxLayer.GetNode<PalIndexedDrawLayer>("BoxForegroundLayer"));
        using var runner = ISceneRunner.Load(boxLayer, autoFree: true);
        await drawn.WaitAsync();

        AssertThat(boxLayer.ShadowCommandCount).IsEqual(26);
        AssertThat(boxLayer.ForegroundCommandCount).IsEqual(26);
    }

    [TestCase(Timeout = 15000)]
    public void IndexedTextBuffer_batches_glyphs_into_single_rg8_texture_writes_0xF9_sentinel_and_fails_closed_on_missing_glyph()
    {
        var font = CreateSyntheticFont();
        using var buffer = new PalIndexedTextBuffer(64, 32);

        AssertThat(buffer.Width).IsEqual(64);
        AssertThat(buffer.Height).IsEqual(32);
        AssertThat(buffer.UploadCount).IsEqual(0);
        AssertThat(buffer.Commit()).IsFalse();

        // Draw normal text with shadow (color 0x4F) and selected text (sentinel 0xF9)
        int advanceA = buffer.DrawText(font, "A", x: 4, y: 4, colorIndex: 0x4F, withShadow: true, shadowColorIndex: 0x00);
        int advanceB = buffer.DrawSelectedText(font, "B", x: 4 + advanceA, y: 4, withShadow: true, shadowColorIndex: 0x00);

        AssertThat(advanceA).IsEqual(8);
        AssertThat(advanceB).IsEqual(8);
        AssertThat(buffer.DrawnGlyphCount).IsEqual(2);

        // Glyph 'A' has top-left pixel (0,0) set -> foreground at (4,4) is 0x4F, drop shadow at (5,4)/(4,5)/(5,5) is 0x00
        AssertThat(buffer.GetPixel(4, 4)).IsEqual(((byte)0x4F, (byte)255));
        AssertThat(buffer.GetPixel(5, 4)).IsEqual(((byte)0x00, (byte)255));
        AssertThat(buffer.GetPixel(4, 5)).IsEqual(((byte)0x00, (byte)255));
        AssertThat(buffer.GetPixel(5, 5)).IsEqual(((byte)0x00, (byte)255));

        // Glyph 'B' drawn via DrawSelectedText writes sentinel 0xF9 at (12,4)
        AssertThat(buffer.GetPixel(12, 4)).IsEqual((SelectedBlinkClock.SentinelPaletteIndex, (byte)255));

        // Single batched RG8 upload; redundant Commit() is a no-op
        AssertThat(buffer.Commit()).IsTrue();
        AssertThat(buffer.UploadCount).IsEqual(1);
        AssertThat(buffer.Commit()).IsFalse();
        AssertThat(buffer.UploadCount).IsEqual(1);

        // Clear resets pixels to transparent
        buffer.Clear();
        AssertThat(buffer.DrawnGlyphCount).IsEqual(0);
        AssertThat(buffer.GetPixel(4, 4)).IsEqual(((byte)0, (byte)0));
        AssertThat(buffer.Commit()).IsTrue();
        AssertThat(buffer.UploadCount).IsEqual(2);

        // Missing glyph fails closed
        AssertThrown(() => buffer.DrawText(font, "Z", 0, 0, 0x4F))
            .IsInstanceOf<InvalidDataException>();
    }

    [TestCase]
    public void IndexedTextBuffer_preserves_menu_text_advance_but_clips_at_the_right_edge_without_wrapping()
    {
        var font = CreateSyntheticFont(); // one ink pixel at the origin of each 8x15 cell
        using var buffer = new PalIndexedTextBuffer();
        AssertThat(buffer.DrawText(font, "", 96, 0, 1)).IsEqual(0);
        AssertThat(buffer.DrawText(font, new string('A', 28), 96, 0, 1)).IsEqual(224);
        AssertThat(buffer.GetPixel(312, 0).Index).IsEqual((byte)1);
        AssertThat(buffer.DrawText(font, new string('A', 32), 319, 0, 2)).IsEqual(256);
        AssertThat(buffer.DrawText(font, new string('A', 33), 320, 0, 3)).IsEqual(264);
        AssertThat(buffer.DrawText(font, "B", 321, 0, 4)).IsEqual(8);
        AssertThat(buffer.GetPixel(319, 0).Index).IsEqual((byte)2);
        AssertThat(buffer.GetPixel(0, 1).Alpha).IsEqual((byte)0);
        AssertThat(buffer.GetPixel(1, 1).Alpha).IsEqual((byte)0);
    }

    [TestCase(Timeout = 15000)]
    public void UiLutContext_requires_external_compositor_palette_and_supports_mono_tint_and_blink_without_mutating_palette_or_backup()
    {
        // 1. Null external palette fails closed (no local fallback LUT)
        AssertThrown(() => new PalUiLutContext(null!)).IsInstanceOf<ArgumentNullException>();

        var palette = Enumerable.Range(0, 256)
            .Select(i => new PaletteRgb((byte)i, (byte)((i * 2) & 255), (byte)(255 - i)))
            .ToArray();

        // 2. Bind to external PalOffscreenCompositor shared LUT
        var compositor = new PalOffscreenCompositor();
        using var runner = ISceneRunner.Load(compositor, autoFree: true);
        AssertThat(compositor.IsNodeReady()).IsTrue();

        compositor.Palette.SetPalette(palette);
        using var lutContext = new PalUiLutContext(compositor.Palette);
        AssertThat(lutContext.ActiveLutTexture.GetWidth()).IsEqual(256);
        AssertThat(lutContext.ActiveLutTexture.GetHeight()).IsEqual(1);
        AssertThat(ReferenceEquals(lutContext.ActiveLutTexture, compositor.Palette.LutTexture)).IsTrue();

        // 3. Shader uniforms: color_shift, mono_color_index (poison/dead tint), and selected_blink_slot
        var monoMaterial = lutContext.CreateMaterial(colorShift: -2, monoColorIndex: 0x10);
        AssertThat(monoMaterial.GetShaderParameter("color_shift").AsInt32()).IsEqual(-2);
        AssertThat(monoMaterial.GetShaderParameter("mono_color_index").AsInt32()).IsEqual(0x10);
        AssertThat(monoMaterial.GetShaderParameter("selected_blink_slot").AsInt32()).IsEqual(-1);

        // Drive selected_blink_slot via Pal.Core SelectedBlinkClock across all 6 slots
        var blinkClock = new SelectedBlinkClock();
        for (int step = 0; step < SelectedBlinkClock.SlotCount; step++)
        {
            lutContext.SetSelectedBlinkSlot(blinkClock.CurrentSlot);
            AssertThat(lutContext.SelectedBlinkSlot).IsEqual(step);
            AssertThat(lutContext.SharedTextMaterial.GetShaderParameter("selected_blink_slot").AsInt32()).IsEqual(step);
            blinkClock.StepSlot();
        }

        // Verify original 0xF9..0xFE palette slots were NEVER mutated and BackupIndexViewport was NEVER touched
        for (int idx = 0xF9; idx <= 0xFE; idx++)
            AssertThat(compositor.Palette.ActivePalette[idx]).IsEqual(palette[idx]);
        AssertThat(compositor.HasBackup).IsFalse();
        AssertThat(compositor.BackupCount).IsEqual(0);

        // 4. Rebinding null external palette fails closed
        AssertThrown(() => lutContext.BindExternalPalette(null!)).IsInstanceOf<ArgumentNullException>();
    }

    private static PalFbpImage CreateSyntheticFbp(int fbpId, byte fillIndex) => new()
    {
        FbpId = fbpId,
        Width = PalFbpImage.ExpectedWidth,
        Height = PalFbpImage.ExpectedHeight,
        Indices = Enumerable.Repeat(fillIndex, PalFbpImage.ExpectedByteLength).ToArray(),
    };

    private static PalSprite CreateSyntheticUiSprite(int frameCount)
    {
        var sprite = new PalSprite { SpriteId = 9, FrameCount = frameCount };
        for (int i = 0; i < frameCount; i++)
        {
            // Corner/edge frames 8x8, interior/mid frames 16x16 (and 44/46 8x16, 45 16x16)
            int w = (i % 9) switch
            {
                0 or 2 or 3 or 5 or 6 or 8 when i < 18 => 8,
                _ when i is 44 or 46 => 8,
                _ => 16,
            };
            int h = (i % 9) switch
            {
                0 or 1 or 2 or 6 or 7 or 8 when i < 18 => 8,
                _ => 16,
            };
            sprite.Frames.Add(new PalFrame
            {
                Index = i,
                Width = w,
                Height = h,
                Indices = Enumerable.Repeat((byte)(0x20 + (i & 0x0F)), w * h).ToArray(),
                Alpha = Enumerable.Repeat((byte)255, w * h).ToArray(),
            });
        }
        return sprite;
    }

    private static PalDialogueFont CreateSyntheticFont()
    {
        var font = new PalDialogueFont { FormatVersion = 1, LineHeight = 16, SourceIdentity = "synthetic" };
        // Single top-left pixel set (0x80 on row 0) for 'A' and 'B'
        byte[] bitmap = new byte[15];
        bitmap[0] = 0x80;
        font.Glyphs.Add(new PalDialogueGlyph { Codepoint = 'A', Width = 8, Height = 15, RowBytes = 1, Bitmap = (byte[])bitmap.Clone() });
        font.Glyphs.Add(new PalDialogueGlyph { Codepoint = 'B', Width = 8, Height = 15, RowBytes = 1, Bitmap = (byte[])bitmap.Clone() });
        return font;
    }

    [TestCase]
    public void Batch_u1_title_overlay_has_zero_legacy_nodes_and_renders_44_46_boxes_and_yellow_digits()
    {
        var externalPalette = new PalLutPaletteController();
        var sharedLut = new PalUiLutContext(externalPalette);
        var uiSheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        var font = CreateSyntheticFont();
        var overlay = new PalTitleMenuOverlay(sharedLut);
        try
        {
            overlay.BindResources(font, uiSheet, newGameLabel: "A", loadGameLabel: "B", slotLabels: ["A", "B", "A", "B", "A"]);

            // Zero legacy ColorRect or Label descendants anywhere in the overlay tree
            AssertThat(HasDescendantOfType<ColorRect>(overlay)).IsFalse();
            AssertThat(HasDescendantOfType<Label>(overlay)).IsFalse();
            AssertThat(ReferenceEquals(overlay.LutContext.ActiveLutTexture, externalPalette.LutTexture)).IsTrue();

            var palette = externalPalette.CopyActivePalette();
            var mainSnap = new TitleMenuSnapshot(
                TitleMenuPhase.MainMenu, TitleMenuOption.NewGame, 1,
                [false, true, false, false, false], null, true, true, true, [], false, 0, [0, 12, 0, 0, 0]);
            overlay.UpdateFromSnapshot(mainSnap, palette, nowMs: 250);
            AssertThat(overlay.IsMainMenuVisible).IsTrue();
            AssertThat(overlay.ActiveBoxPlans.Count).IsEqual(0); // Direct over FBP 2, no box
            AssertThat(overlay.SelectedBlinkSlot).IsEqual(SelectedBlinkClock.ComputeSlot(250));
            AssertThat(overlay.TextBuffer.DrawnGlyphCount).IsGreaterEqual(2);

            var loadSnap = mainSnap with { Phase = TitleMenuPhase.LoadSlotSelect, SelectedLoadSlot = 2 };
            overlay.UpdateFromSnapshot(loadSnap, palette, nowMs: 350);
            AssertThat(overlay.IsLoadSlotMenuVisible).IsTrue();
            AssertThat(overlay.ActiveBoxPlans.Count).IsEqual(5);
            AssertThat(overlay.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.SingleLineLeft);
            AssertThat(overlay.ActiveBoxPlans[0].ShadowOffset).IsEqual(PalUiBoxDrawer.DefaultShadowOffset);
            AssertThat(overlay.DigitSliceCount).IsEqual(2); // "12" -> 2 yellow digit slices (19..28)
            AssertThat(overlay.SelectedBlinkSlot).IsEqual(SelectedBlinkClock.ComputeSlot(350));
        }
        finally
        {
            overlay.Free();
            sharedLut.Dispose();
            externalPalette.Dispose();
        }
    }

    [TestCase]
    public void Batch_u1_confirm_dialog_renders_side_by_side_44_46_boxes_with_blink_and_shared_lut()
    {
        var externalPalette = new PalLutPaletteController();
        var sharedLut = new PalUiLutContext(externalPalette);
        var uiSheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        var font = CreateSyntheticFont();
        var confirm = new PalConfirmDialogView(sharedLut);
        try
        {
            confirm.BindResources(uiSheet);
            confirm.Present(selectionIsYes: true, noLabel: "A", yesLabel: "B", font: font, palette: null, nowMs: 450);

            AssertThat(confirm.IsShown).IsTrue();
            AssertThat(confirm.BoxPlans.Count).IsEqual(2);
            AssertThat(confirm.BoxPlans[0].BodyRect.Position.X).IsLess(confirm.BoxPlans[1].BodyRect.Position.X);
            AssertThat(confirm.BoxPlans[0].BodyRect.Position.Y).IsEqual(confirm.BoxPlans[1].BodyRect.Position.Y);
            AssertThat(confirm.BoxPlans[0].ShadowOffset).IsEqual(PalUiBoxDrawer.DefaultShadowOffset);
            AssertThat(confirm.BoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.SingleLineLeft);
            AssertThat(confirm.SelectedBlinkSlot).IsEqual(SelectedBlinkClock.ComputeSlot(450));
            AssertThat(ReferenceEquals(confirm.LutContext.ActiveLutTexture, externalPalette.LutTexture)).IsTrue();
        }
        finally
        {
            confirm.Free();
            sharedLut.Dispose();
            externalPalette.Dispose();
        }
    }

    [TestCase]
    public void Batch_u1_dialogue_display_supports_center_window_44_46_and_lower_right_portrait_with_shared_lut()
    {
        var externalPalette = new PalLutPaletteController();
        var sharedLut = new PalUiLutContext(externalPalette);
        var uiSheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        var font = CreateWideSyntheticFont("AB:");
        var display = new PalDialogueDisplay(sharedLut);
        try
        {
            display.BindResources(uiSheet);
            var portrait = new PalDialogueIndexedImage
            {
                SourceIdentity = "p1", Width = 48, Height = 48,
                PaletteIndices = Enumerable.Repeat((byte)5, 48 * 48).ToArray(),
                Alpha = Enumerable.Repeat((byte)255, 48 * 48).ToArray(),
            };
            var prompts = Enumerable.Range(0, 3).Select(i => new PalDialogueIndexedImage
            {
                SourceIdentity = $"pr{i}", Width = 8, Height = 8,
                PaletteIndices = Enumerable.Repeat((byte)7, 64).ToArray(),
                Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
            }).ToArray();
            var palette = Enumerable.Repeat(Colors.White, 256).ToArray();
            var content = new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText("A")]);

            // 1. centerWindow -> single-line 44..46 box, no portrait
            var centerReq = new TriggerDialogueRequest(
                Guid.NewGuid(),
                new TriggerDialogueContext("centerWindow", PortraitId: 0, Color: 0x4F, PlayingRng: false, DelayMilliseconds: 0),
                [], content, new DialogueDisplaySession(content, 0x4F, 0, box: "centerWindow"));
            display.Start(centerReq, font, null, prompts, palette);
            AssertThat(display.Current!.VisibleText).IsEqual("A");
            AssertThat(display.GetNode<PalIndexedDrawLayer>("DialoguePromptLayer").CommandCount).IsEqual(0);
            AssertThat(display.ActiveBoxPlans[0].BodyRect.Position).IsEqual(new Vector2I(156, 40));
            AssertThat(display.LastTextOrigin).IsEqual(new Vector2I(168, 50));
            AssertThat(display.ActiveBoxPlans.Count).IsEqual(1);
            AssertThat(display.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.SingleLineLeft);
            AssertThat(ReferenceEquals(display.LutContext.ActiveLutTexture, externalPalette.LutTexture)).IsTrue();

            var centered = new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText("A:")]);
            var center = new DialogueDisplaySession(centered, 0x4F, 0, 0, "center");
            center.Update(0, false, false);
            display.Start(new TriggerDialogueRequest(Guid.NewGuid(), new("center", 0, 0x4F, false, 0),
                [], centered, center), font, null, prompts, palette);
            AssertThat(display.LastTextOrigin).IsEqual(new Vector2I(80, 40));
            AssertThat(display.TextBuffer.GetPixel(88, 40).Index).IsEqual((byte)0x4F);
            AssertThat(display.GetNode<PalIndexedDrawLayer>("DialoguePromptLayer").CommandCount).IsEqual(0);

            // 2. lower -> right-aligned portrait and lowered text origin
            var lower = new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText("B:"), DialogueMessagePart.FromText("A")]);
            var lowerReq = new TriggerDialogueRequest(
                Guid.NewGuid(),
                new TriggerDialogueContext("lower", PortraitId: 1, Color: 0x4F, PlayingRng: false, DelayMilliseconds: 0),
                [], lower, new DialogueDisplaySession(lower, 0x4F, 0, 0, "lower"));
            display.Start(lowerReq, font, portrait, prompts, palette);
            AssertThat(display.PortraitOnRight).IsTrue();
            AssertThat(display.LastPortraitPosition).IsEqual(new Vector2I(246, 120));
            AssertThat(display.LastTextOrigin).IsEqual(new Vector2I(20, 126));
            AssertThat(display.TextBuffer.GetPixel(4, 108).Index).IsEqual((byte)0x8C);
            display.Start(lowerReq with { Context = lowerReq.Context with { PortraitId = 0 } }, font, null, prompts, palette);
            AssertThat(display.LastTextOrigin).IsEqual(new Vector2I(44, 126));
            AssertThat(display.TextBuffer.GetPixel(12, 108).Index).IsEqual((byte)0x8C);
            AssertThat(display.ActiveBoxPlans.Count).IsEqual(0);
        }
        finally
        {
            display.Free();
            sharedLut.Dispose();
            externalPalette.Dispose();
        }
    }

    [TestCase]
    public void Batch_u2_battle_hud_renders_0_8_submenu_44_46_banner_47_levelup_poison_dead_tint_and_rg8_numbers()
    {
        var externalPalette = new PalLutPaletteController();
        var sharedLut = new PalUiLutContext(externalPalette);
        var uiSheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        var font = CreateWideSyntheticFont("AB 升级");
        var hud = new PalBattleHudLayer(sharedLut);
        try
        {
            AssertThat(ReferenceEquals(hud.LutContext.ActiveLutTexture, externalPalette.LutTexture)).IsTrue();
            var numbers = new Dictionary<(StoryNumberColor, int), ImageTexture>();
            foreach (var color in new[] { StoryNumberColor.Yellow, StoryNumberColor.Blue, StoryNumberColor.Cyan })
                for (int d = 0; d < 10; d++)
                    numbers[(color, d)] = PalIndexedTextureFactory.CreateRg8FromIndices(6, 8, Enumerable.Repeat((byte)0x30, 48).ToArray(), Enumerable.Repeat((byte)255, 48).ToArray());

            BattleHudPlayerInput[] players =
            [
                new BattleHudPlayerInput(0, 0, "A", 50, 100, 20, 40, true, false, false, true, 0, []),
                new BattleHudPlayerInput(1, 1, "B", 0, 100, 0, 40, false, false, false, false, 0, []),
            ];

            var arrows = new[] { new BattleTargetArrowDraw(PalUiSpriteSheet.BattleTargetArrowStart, new Vector2(100, 80)) };
            var floats = new[] { new StoryNumberDigit(1, 5, StoryNumberColor.Yellow, new Vector2(120, 90), 0) };

            // 1. MagicMenu -> 0..8 submenu box + poisoned/dead monochrome portraits + overhead 66..69 target arrow + RG8 number
            var submenuLayout = BattleHudLayout.Compute(new BattleHudInput(
                BattleHudMode.MagicMenu, players, 0, BattleHudCommand.Magic, false, "A", null, null));
            hud.Present(submenuLayout, uiSheet, numbers, floats, arrows, font, blinkTickMs: 250);
            AssertThat(hud.ActiveBoxPlans.Count).IsEqual(1);
            AssertThat(hud.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.BoxStyle0Start);
            AssertThat(hud.PoisonFaceCount).IsEqual(1);
            AssertThat(hud.DeadFaceCount).IsEqual(1);
            AssertThat(hud.ActiveTargetArrows.Count).IsEqual(1);
            AssertThat(hud.ActiveTargetArrows[0].FrameIndex).IsEqual(PalUiSpriteSheet.BattleTargetArrowStart);
            AssertThat(hud.RenderedNumberDigitCount).IsEqual(1);

            // 2. Feedback -> 44..46 single-line box
            var feedbackLayout = BattleHudLayout.Compute(new BattleHudInput(
                BattleHudMode.Feedback, players, null, BattleHudCommand.Attack, false, null, "B", null));
            hud.Present(feedbackLayout, uiSheet, numbers, [], [], font, blinkTickMs: 250);
            AssertThat(hud.ActiveBoxPlans.Count).IsEqual(1);
            AssertThat(hud.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.SingleLineLeft);

            // 3. Settlement with level-up -> 44..46 single-line box + 47 level-up arrow
            var settlementLayout = BattleHudLayout.Compute(new BattleHudInput(
                BattleHudMode.Settlement, players, null, BattleHudCommand.Attack, false, null, null, "A 升级"));
            hud.Present(settlementLayout, uiSheet, numbers, [], [], font, blinkTickMs: 250);
            AssertThat(hud.ActiveBoxPlans.Count).IsEqual(1);
            AssertThat(hud.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.SingleLineLeft);
            AssertThat(hud.LevelUpArrowCount).IsEqual(1);
            AssertThat(hud.TextBuffer.DrawnGlyphCount).IsEqual("A 升级".Length);
        }
        finally
        {
            hud.Free();
            sharedLut.Dispose();
            externalPalette.Dispose();
        }
    }

    [TestCase("missing")]
    [TestCase("duplicate")]
    [TestCase("no-font")]
    [TestCase("legacy")]
    public void Battle_settlement_rejects_unrenderable_text_instead_of_silently_dropping_it(string fault)
    {
        using var palette = new PalLutPaletteController();
        using var lut = new PalUiLutContext(palette);
        var sheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        var font = CreateSyntheticFont(); // A and B only
        if (fault == "duplicate") font.Glyphs.Add(Synthetic.SyntheticFont.CreateGlyph('B'));
        var hud = new PalBattleHudLayer(lut);
        try
        {
            var page = fault == "legacy" ? null
                : new StoryBattleSettlementPage.LearnedMagic("A", "A", fault == "missing" ? "AZ" : "B");
            var layout = BattleHudLayout.Compute(new BattleHudInput(
                BattleHudMode.Settlement, [], null, BattleHudCommand.Attack, false, null, null, page?.Title ?? "AZ"));
            AssertThrown(() => hud.Present(layout, sheet, null, [], [], fault == "no-font" ? null : font,
                settlementPage: page)).IsInstanceOf<InvalidDataException>();
            if (fault != "legacy") AssertThat(hud.TextBuffer.DrawnGlyphCount).IsEqual(0);
        }
        finally { hud.Free(); }
    }

    [TestCase]
    public void Battle_hud_rejects_missing_or_duplicate_glyphs_in_settlement_and_feedback()
    {
        using var palette = new PalLutPaletteController();
        using var lut = new PalUiLutContext(palette);
        var sheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        var font = CreateSyntheticFont(); // A and B only
        var hud = new PalBattleHudLayer(lut);
        try
        {
            var learned = new StoryBattleSettlementPage.LearnedMagic("A", "B", "AZ");
            AssertThrown(() => hud.Present(null, sheet, null, [], [], font, settlementPage: learned))
                .IsInstanceOf<InvalidDataException>();
            var feedback = BattleHudLayout.Compute(new BattleHudInput(
                BattleHudMode.Feedback, [], null, BattleHudCommand.Attack, false, null, "AZ", null));
            AssertThrown(() => hud.Present(feedback, sheet, null, [], [], font))
                .IsInstanceOf<InvalidDataException>();
            font.Glyphs.Add(font.Glyphs[0]);
            AssertThrown(() => hud.Present(null, sheet, null, [], [], font,
                settlementPage: new StoryBattleSettlementPage.LearnedMagic("A", "B", "A")))
                .IsInstanceOf<InvalidDataException>();
        }
        finally { hud.Free(); }
    }

    [TestCase]
    public void Batch_u2_battle_hud_fails_closed_when_required_ui_slices_are_missing()
    {
        var incompleteSheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(50)); // missing 50..53 faces & 66..69 target arrows
        bool threw = false;
        try
        {
            PalBattleHudLayer.ValidateRequiredBattleUiSlices(incompleteSheet);
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        AssertThat(threw).IsTrue();

        var fullSheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        PalBattleHudLayer.ValidateRequiredBattleUiSlices(fullSheet);
    }

    [TestCase]
    public void Batch_u3_menu_view_renders_native_boxes_fbp0_fbp1_cursors_digits_desc_and_fails_closed_on_missing_glyph()
    {
        var externalPalette = new PalLutPaletteController();
        var sharedLut = new PalUiLutContext(externalPalette);
        var uiSheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        var font = CreateWideSyntheticFont("0123456789:/ *X%ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
        var fbp0 = new PalFbpImage { FbpId = 0, Width = 320, Height = 200, Indices = Enumerable.Repeat((byte)3, 64000).ToArray() };
        var fbp1 = new PalFbpImage { FbpId = 1, Width = 320, Height = 200, Indices = Enumerable.Repeat((byte)4, 64000).ToArray() };
        var portraits = new Dictionary<int, PalDialogueIndexedImage>
        {
            [0] = new PalDialogueIndexedImage
            {
                SourceIdentity = "rgm0", Width = 48, Height = 48,
                PaletteIndices = Enumerable.Repeat((byte)7, 48 * 48).ToArray(),
                Alpha = Enumerable.Repeat((byte)255, 48 * 48).ToArray(),
            },
        };
        var ballSprite = new PalSprite { SpriteId = 10 };
        ballSprite.Frames.Add(new PalFrame
        {
            Index = 0, Width = 16, Height = 16,
            Indices = Enumerable.Repeat((byte)9, 256).ToArray(),
            Alpha = Enumerable.Repeat((byte)255, 256).ToArray(),
        });
        var itemBitmaps = new Dictionary<int, PalSprite> { [150] = ballSprite, [160] = ballSprite };

        var words = new Dictionary<int, string>
        {
            [60011] = "ST", [60019] = "EQ", [60026] = "IT", [60027] = "MG", [60032] = "SY",
            [60033] = "SV", [60034] = "LD",
            [60004] = "HP", [60006] = "EX", [60012] = "LV", [60013] = "MP",
            [60014] = "AT", [60015] = "MA", [60016] = "DF", [60017] = "DX", [60018] = "FL",
            [60023] = "HD", [60100] = "XY",
            [150] = "HB", [160] = "SW",
        };
        var roleSnap = new BattleRoleSnapshot(
            0, 1, 80, 100, 30, 50,
            new BattleExperienceSnapshot(12345, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>
            {
                ["health"] = new(0, 1, 0), ["magic"] = new(0, 1, 0), ["attack"] = new(0, 1, 0),
                ["magicPower"] = new(0, 1, 0), ["defense"] = new(0, 1, 0), ["dexterity"] = new(0, 1, 0),
                ["flee"] = new(0, 1, 0),
            },
            [0, 0, 0, 160, 0, 0], new int[32], new int[9], 0, 50, 20, 20, 20, 20);
        var roles = new RoleLiveState([roleSnap]);
        var inv = new InventoryLiveState([new InventorySlot(150, 2, 0), new InventorySlot(160, 1, 0)]);
        var equipObjects = new Dictionary<int, BattleEquipmentObject>
        {
            [160] = new BattleEquipmentObject(160, Enumerable.Range(0, 6).Select(_ => new BattleEquipmentEffect(10, 0, 0, 0, new int[9])).ToArray()),
        };
        var equip = BattleEquipmentState.Initialize(
            [[0, 0, 0, 160, 0, 0], new int[6], new int[6], new int[6], new int[6], new int[6]],
            equipObjects);
        var growth = new Dictionary<int, ClassicBattleGrowthData> { [0] = new([0, 54321, 60000], []) };
        var equipMenu = new[] { new BattleEquipMenuBinding(160, 3, 1) };
        var useMenu = new[] { new BattleUseMenuBinding(150, true, false, 10) };
        var menu = new ExplorationMenuSession(
            [
                new ExplorationMenuEntry(ExplorationMenuPage.Status, 60011),
                new ExplorationMenuEntry(ExplorationMenuPage.Equipment, 60019),
                new ExplorationMenuEntry(ExplorationMenuPage.Items, 60026),
                new ExplorationMenuEntry(ExplorationMenuPage.System, 60032),
            ],
            [new ExplorationMenuMember(0, 60100, true, 50, 20, 20, 20, 20)],
            roles,
            equip,
            growth,
            words,
            poisons: new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>()),
            equipMenu: equipMenu,
            equipmentObjects: equipObjects,
            inventory: inv,
            useMenu: useMenu,
            systemSettings: new ExplorationSystemAudioSettings(),
            systemLabels: ExplorationSystemMenuLabels.English);

        var palette = externalPalette.CopyActiveColors();
        var view = new PalMenuView(sharedLut);
        try
        {
            view.BindResources(uiSheet, fbp0, fbp1, portraits);
            AssertThat(ReferenceEquals(view.LutContext.ActiveLutTexture, externalPalette.LutTexture)).IsTrue();

            // 1. MainMenu -> 0..8 nine-slice + cursor 69
            menu.Open();
            view.Present(menu, font, palette, itemBitmaps, nowMs: 250);
            AssertThat(view.ActiveBoxPlans.Count).IsEqual(2);
            AssertThat(view.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.BoxStyle0Start);
            AssertThat(view.ActiveBoxPlans[1].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.SingleLineLeft);
            AssertThat(view.RenderedNumberDigitCount).IsEqual(1); // empty purse shows zero
            AssertThat(view.RenderedCursorFrame).IsEqual(PalUiSpriteSheet.CursorActive);

            // 2. Status -> FBP 0 + RGM portrait + BALL gear + digits
            menu.Press(ExplorationMenuKey.Confirm);
            view.Present(menu, font, palette, itemBitmaps, nowMs: 250, statusPortraitId: 0);
            AssertThat(view.ActiveFullscreenFbpId).IsEqual(0);
            AssertThat(view.RenderedPortraitCount).IsEqual(1);
            AssertThat(view.RenderedBallBitmapCount).IsEqual(1);
            // Level 1, HP 80/100, MP 30/50, EXP 12345/54321 and five two-digit attributes.
            AssertThat(view.RenderedNumberDigitCount).IsEqual(31); // 30 stat digits plus zero cash
            // Only slot 3 is occupied. The compacted list must not move it into slot 0.
            AssertThat(view.TextBuffer.GetPixel(207, 172)).IsEqual(((byte)0xBE, (byte)255));
            AssertThat(view.TextBuffer.GetPixel(195, 38).Alpha).IsEqual((byte)0);
            AssertThat(view.TextBuffer.GetPixel(110, 8)).IsEqual(((byte)0x2C, (byte)255));
            AssertThat(view.TextBuffer.GetPixel(110, 62).Alpha).IsEqual((byte)0);
            foreach (int y in new[] { 6, 32, 54, 76, 98, 118, 138, 158, 178 })
                AssertThat(view.TextBuffer.GetPixel(6, y)).IsEqual((PalMenuView.NormalTextPaletteIndex, (byte)255));
            view.Present(menu, font, palette, itemBitmaps, cash: 654321);
            AssertThat(view.RenderedNumberDigitCount).IsEqual(36);
            AssertThat(view.TextBuffer.GetPixel(244, 8)).IsEqual((PalMenuView.NormalTextPaletteIndex, (byte)255));
            AssertThat(view.TextBuffer.GetPixel(98, 176).Alpha).IsEqual((byte)0);
            AssertThat(view.RenderedPortraitId is null).IsTrue();
            menu.Press(ExplorationMenuKey.Cancel);

            // 3. Items -> 9..17 list + cursor 69 + preview 70 + ScriptDesc description line
            menu.Open();
            menu.Press(ExplorationMenuKey.Down);
            menu.Press(ExplorationMenuKey.Down);
            menu.Press(ExplorationMenuKey.Confirm);
            view.Present(menu, font, palette, itemBitmaps, descriptionLines: ["HEAL HP"], nowMs: 250);
            AssertThat(view.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.BoxStyle1Start);
            AssertThat(view.HasItemPreviewBox70).IsTrue();
            AssertThat(view.RenderedBallBitmapCount).IsEqual(1);
            AssertThat(view.RenderedDescriptionLines.Count).IsEqual(1);
            menu.Press(ExplorationMenuKey.Cancel);

            // 4. EquipRoles -> FBP 1 + 0..8 boxes + cyan digits
            if (menu.Mode == ExplorationMenuMode.Closed) menu.Open();
            while (menu.SelectedEntry != 1) menu.Press(ExplorationMenuKey.Down);
            menu.Press(ExplorationMenuKey.Confirm); // EquipItems
            menu.Press(ExplorationMenuKey.Right); // skip item 150
            menu.Press(ExplorationMenuKey.Confirm); // EquipRoles
            AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.EquipRoles);
            view.Present(menu, font, palette, itemBitmaps, nowMs: 250);
            AssertThat(view.ActiveFullscreenFbpId).IsEqual(1);
            AssertThat(view.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.BoxStyle0Start);
            AssertThat(view.RenderedNumberDigitCount).IsGreater(0);
            menu.Press(ExplorationMenuKey.Cancel);
            menu.Press(ExplorationMenuKey.Cancel);

            // 5. SystemItems -> strict fail-closed when missing glyph (no ThemeDB.FallbackFont fallback)
            if (menu.Mode == ExplorationMenuMode.Closed) menu.Open();
            while (menu.SelectedEntry != 3) menu.Press(ExplorationMenuKey.Down);
            menu.Press(ExplorationMenuKey.Confirm); // SystemItems
            AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemItems);
            var tinyFont = CreateSyntheticFont(); // only A and B -> missing MUSIC/SAVE glyphs
            bool threw = false;
            try
            {
                view.Present(menu, tinyFont, palette, itemBitmaps, nowMs: 250);
            }
            catch (InvalidDataException)
            {
                threw = true;
            }
            AssertThat(threw).IsTrue();

            // Valid font passes & SystemMenu renders 5 x 44..46 single-line slots + yellow digits
            view.Present(menu, font, palette, itemBitmaps, nowMs: 250);
            AssertThat(view.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.BoxStyle0Start);
            menu.Press(ExplorationMenuKey.Confirm); // SystemMenu (5 save slots)
            view.Present(menu, font, palette, itemBitmaps, nowMs: 250, saveSlotTimes: [1, 2, 0, 0, 0]);
            AssertThat(view.ActiveBoxPlans.Count).IsEqual(5);
            AssertThat(view.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.SingleLineLeft);
            AssertThat(view.RenderedNumberDigitCount).IsGreater(0);
        }
        finally
        {
            view.Free();
            sharedLut.Dispose();
            externalPalette.Dispose();
        }
    }

    [TestCase]
    public void Batch_u3_shop_view_renders_9_17_list_69_cursor_44_46_status_70_preview_and_side_by_side_confirm()
    {
        var externalPalette = new PalLutPaletteController();
        var sharedLut = new PalUiLutContext(externalPalette);
        var uiSheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));
        var font = CreateWideSyntheticFont("0123456789:/ *XABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
        var ballSprite = new PalSprite { SpriteId = 10 };
        ballSprite.Frames.Add(new PalFrame
        {
            Index = 0, Width = 16, Height = 16,
            Indices = Enumerable.Repeat((byte)9, 256).ToArray(),
            Alpha = Enumerable.Repeat((byte)255, 256).ToArray(),
        });
        var itemBitmaps = new Dictionary<int, PalSprite> { [150] = ballSprite };
        var words = new Dictionary<int, string>
        {
            [150] = "HB",
            [ExplorationShopSession.CashWord] = "CASH",
            [ExplorationShopSession.ShopOwnedWord] = "OWN",
            [ExplorationShopSession.ShopPriceWord] = "SELL",
            [ExplorationShopSession.ConfirmNoWord] = "NO",
            [ExplorationShopSession.ConfirmYesWord] = "YES",
        };
        var cash = new CashLiveState(654321);
        var inv = new InventoryLiveState([]);
        var roleSnap = new BattleRoleSnapshot(
            0, 1, 80, 100, 30, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>
            {
                ["health"] = new(0, 1, 0), ["magic"] = new(0, 1, 0), ["attack"] = new(0, 1, 0),
                ["magicPower"] = new(0, 1, 0), ["defense"] = new(0, 1, 0), ["dexterity"] = new(0, 1, 0),
                ["flee"] = new(0, 1, 0),
            },
            new int[6], new int[32], new int[9], 0, 50, 20, 20, 20, 20);
        var roles = new RoleLiveState([roleSnap]);
        var shop = new ExplorationShopSession(
            stores: new Dictionary<int, BattleShopStoreBinding> { [0] = new(0, [150]) },
            shopObjects: new Dictionary<int, BattleShopObjectBinding> { [150] = new(150, 100, true, 10) },
            cash: cash,
            inventory: inv,
            roles: roles,
            partyRoleIds: [0],
            words: words);

        var palette = externalPalette.CopyActiveColors();
        var view = new PalShopView(sharedLut);
        try
        {
            view.BindResources(uiSheet);
            AssertThat(ReferenceEquals(view.LutContext.ActiveLutTexture, externalPalette.LutTexture)).IsTrue();

            shop.OpenBuy(0);
            view.Present(shop, font, palette, itemBitmaps, nowMs: 250);
            AssertThat(view.ActiveBoxPlans[0].ForegroundCommands[0].FrameIndex).IsEqual(PalUiSpriteSheet.BoxStyle1Start);
            AssertThat(view.RenderedCursorFrame).IsEqual(PalUiSpriteSheet.CursorActive);
            AssertThat(view.HasItemPreviewBox70).IsTrue();
            AssertThat(view.RenderedNumberDigitCount).IsEqual(7); // six cash digits and zero owned
            AssertThat(view.ConfirmBoxCount).IsEqual(0);

            shop.Press(ExplorationMenuKey.Confirm); // BuyConfirm -> side-by-side 44..46
            view.Present(shop, font, palette, itemBitmaps, nowMs: 350);
            AssertThat(view.ConfirmBoxCount).IsEqual(2);
            AssertThat(view.SelectedBlinkSlot).IsEqual(SelectedBlinkClock.ComputeSlot(350));
        }
        finally
        {
            view.Free();
            sharedLut.Dispose();
            externalPalette.Dispose();
        }
    }

    [TestCase]
    public void Layer_c_asset_consumption_probe_is_disabled_by_default_and_writes_sanitized_json_when_enabled()
    {
        PalAssetConsumptionProbe.Disable();
        PalAssetConsumptionProbe.Reset();
        var sheet = new PalUiSpriteSheet(CreateSyntheticUiSprite(71));

        // Disabled by default -> zero recorded hits
        AssertThat(sheet.TryGetSlice(0, out _)).IsTrue();
        AssertThat(PalAssetConsumptionProbe.Snapshot().UiSpriteSummary.LitCount).IsEqual(0);

        string tmpPath = Path.Combine(Path.GetTempPath(), $"pal-layer-c-{Guid.NewGuid():N}", "consumed-assets.json");
        try
        {
            PalAssetConsumptionProbe.EnableAndReset();
            AssertThat(sheet.TryGetSlice(0, out _)).IsTrue();
            AssertThat(sheet.TryGetSlice(44, out _)).IsTrue();
            AssertThat(sheet.TryGetSlice(69, out _)).IsTrue();
            PalAssetConsumptionProbe.RecordFullscreenFbp(2);
            PalAssetConsumptionProbe.RecordBattleEffect(9);

            var snap = Pal.Game.Tests.E2E.E2EScenarioSuite.WriteSanitizedConsumedAssetsJson(tmpPath, mergeExisting: false);
            AssertThat(snap.UiSpriteSummary.LitCount).IsEqual(3);
            AssertThat(snap.UiSpriteSummary.LitFrames).ContainsExactly(0, 44, 69);
            AssertThat(snap.UiSpriteSummary.UnlitFrames.Length).IsEqual(68);
            AssertThat(snap.Categories["fbp"][2]).IsEqual(1);
            AssertThat(snap.Categories["battleEffect"][9]).IsEqual(1);

            string rawJson = File.ReadAllText(tmpPath);
            AssertThat(rawJson.Contains(":\\", StringComparison.Ordinal)).IsFalse();
            AssertThat(rawJson.Contains("uiSpriteSummary", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            PalAssetConsumptionProbe.Disable();
            PalAssetConsumptionProbe.Reset();
            string? dir = Path.GetDirectoryName(tmpPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private static PalDialogueFont CreateWideSyntheticFont(string chars)
    {
        var font = new PalDialogueFont { FormatVersion = 1, LineHeight = 16, SourceIdentity = "synthetic-wide" };
        byte[] bitmap = new byte[15];
        bitmap[0] = 0x80;
        var seen = new HashSet<int>();
        foreach (Rune rune in chars.EnumerateRunes())
        {
            if (seen.Add(rune.Value))
                font.Glyphs.Add(new PalDialogueGlyph { Codepoint = rune.Value, Width = 8, Height = 15, RowBytes = 1, Bitmap = (byte[])bitmap.Clone() });
        }
        return font;
    }

    private static bool HasDescendantOfType<T>(Node root) where T : Node
    {
        foreach (Node child in root.GetChildren())
        {
            if (child is T || HasDescendantOfType<T>(child))
                return true;
        }
        return false;
    }
}
