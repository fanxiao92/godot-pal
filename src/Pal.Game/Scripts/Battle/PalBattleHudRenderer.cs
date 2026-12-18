using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Menu;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Battle;

/// <summary>One overhead battle target indicator arrow (<c>gpSpriteUI 66..69</c>) rendered in Route C.</summary>
public readonly record struct BattleTargetArrowDraw(int FrameIndex, Vector2 Position);

/// <summary>Route C native battle HUD &amp; battlefield indicator layer (#417 / M14-6 Batch U2).
/// Renders all battle UI slices, overhead <c>66..69</c> target arrows, <c>0..8</c> submenu boxes,
/// <c>44..46</c> feedback/settlement boxes, <c>47</c> level-up arrows, <c>mono_color_index</c>
/// poisoned/dead portrait tints, and floating battle numbers through RG8 + shared 256x1 LUT.
/// Zero 4x6 fallback glyphs, zero colored portrait rectangles, zero synthetic HP/MP bars, and
/// zero 1px selection rectangles or black banners.</summary>
public partial class PalBattleHudLayer : Node2D
{
    public const int SpritePlayerInfoBox = 18;
    public const int SpriteSlash = 39;
    public const int SpriteBattleIconAttack = 40;
    public const int SpriteBattleIconMagic = 41;
    public const int SpriteBattleIconCoopMagic = 42;
    public const int SpriteBattleIconMiscMenu = 43;
    public const int SpriteLevelUpArrow = PalUiSpriteSheet.LevelUpArrow; // 47
    public const int SpritePlayerFaceFirst = 48;

    public const int PoisonMonoColorIndex = 0x3E;
    public const int DeadMonoColorIndex = 0x16;
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte HighlightTextPaletteIndex = 0x2F;

    private readonly PalUiLutContext lutContext;
    private readonly PalUiBoxLayer boxLayer;
    private readonly PalIndexedDrawLayer defaultSliceLayer;
    private readonly PalIndexedDrawLayer dimmedSliceLayer;
    private readonly PalIndexedDrawLayer[] poisonFaceLayers = new PalIndexedDrawLayer[3];
    private readonly PalIndexedDrawLayer deadFaceLayer;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;
    private readonly List<PalUiBoxDrawPlan> activeBoxPlans = new();
    private readonly List<BattleTargetArrowDraw> activeTargetArrows = new();

    public IReadOnlyList<PalUiBoxDrawPlan> ActiveBoxPlans => activeBoxPlans;
    public IReadOnlyList<BattleTargetArrowDraw> ActiveTargetArrows => activeTargetArrows;
    public int PoisonFaceCount { get; private set; }
    public int DeadFaceCount { get; private set; }
    public int LevelUpArrowCount { get; private set; }
    public int RenderedNumberDigitCount { get; private set; }
    public PalUiLutContext LutContext => lutContext;
    public PalIndexedTextBuffer TextBuffer => textBuffer;

    public PalBattleHudLayer(PalUiLutContext sharedLutContext)
    {
        ArgumentNullException.ThrowIfNull(sharedLutContext);
        Name = "PalBattleHudLayer";
        ZIndex = 10;
        TextureFilter = TextureFilterEnum.Nearest;

        lutContext = sharedLutContext;

        boxLayer = new PalUiBoxLayer { Name = "BattleHudBoxLayer" };
        boxLayer.BindLutContext(lutContext);
        AddChild(boxLayer);

        defaultSliceLayer = new PalIndexedDrawLayer
        {
            Name = "BattleHudDefaultSlices",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = lutContext.SharedDefaultMaterial,
        };
        AddChild(defaultSliceLayer);

        dimmedSliceLayer = new PalIndexedDrawLayer
        {
            Name = "BattleHudDimmedSlices",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = lutContext.CreateMaterial(colorShift: -2),
        };
        AddChild(dimmedSliceLayer);

        for (int i = 0; i < poisonFaceLayers.Length; i++)
        {
            poisonFaceLayers[i] = new PalIndexedDrawLayer
            {
                Name = $"BattleHudPoisonFace{i}",
                TextureFilter = TextureFilterEnum.Nearest,
                Material = lutContext.CreateMaterial(monoColorIndex: PoisonMonoColorIndex),
            };
            AddChild(poisonFaceLayers[i]);
        }

        deadFaceLayer = new PalIndexedDrawLayer
        {
            Name = "BattleHudDeadFaces",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = lutContext.CreateMaterial(monoColorIndex: DeadMonoColorIndex),
        };
        AddChild(deadFaceLayer);

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "BattleHudIndexedText",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Texture = textBuffer.Texture,
            Material = lutContext.SharedTextMaterial,
        };
        AddChild(textRect);
    }

    public void BindExternalPalette(PalLutPaletteController palette)
    {
        lutContext.BindExternalPalette(palette);
    }

    /// <summary>Validates that <paramref name="sheet"/> contains all required authentic battle UI slices
    /// (0..8 submenu nine-slice, 18 player box, 19..39 digits/slash, 40..43 command icons, 44..46 single-line box,
    /// 47 level-up arrow, 48..53 player faces, 66..69 target arrows). Fails closed on any missing frame
    /// without polluting runtime asset consumption probes.</summary>
    public static void ValidateRequiredBattleUiSlices(PalUiSpriteSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        static void RequireFrame(PalUiSpriteSheet target, int frameIndex)
        {
            if (!target.HasFrame(frameIndex))
                throw new InvalidDataException(
                    $"UI sprite {target.SpriteId} is missing required frame {frameIndex} (available frames: {target.FrameCount}).");
        }
        for (int i = 0; i <= 8; i++) RequireFrame(sheet, i);
        RequireFrame(sheet, SpritePlayerInfoBox);
        for (int i = 19; i <= 39; i++) RequireFrame(sheet, i);
        for (int i = 40; i <= 47; i++) RequireFrame(sheet, i);
        for (int i = SpritePlayerFaceFirst; i < SpritePlayerFaceFirst + 6; i++) RequireFrame(sheet, i);
        for (int i = PalUiSpriteSheet.BattleTargetArrowStart; i < PalUiSpriteSheet.BattleTargetArrowStart + 4; i++)
            RequireFrame(sheet, i);
    }

    public void Clear()
    {
        activeBoxPlans.Clear();
        activeTargetArrows.Clear();
        PoisonFaceCount = 0;
        DeadFaceCount = 0;
        LevelUpArrowCount = 0;
        RenderedNumberDigitCount = 0;
        boxLayer.Clear();
        defaultSliceLayer.Clear();
        dimmedSliceLayer.Clear();
        foreach (var layer in poisonFaceLayers) layer.Clear();
        deadFaceLayer.Clear();
        textBuffer.Clear();
        textBuffer.Commit();
    }

    public void Present(
        BattleHudLayoutSnapshot? layout,
        PalUiSpriteSheet? uiSheet,
        IReadOnlyDictionary<(StoryNumberColor Color, int Digit), ImageTexture>? indexedNumbers,
        IReadOnlyList<StoryNumberDigit> floatingNumbers,
        IReadOnlyList<BattleTargetArrowDraw> targetArrows,
        PalDialogueFont? font,
        uint blinkTickMs = 0,
        IReadOnlyDictionary<int, string>? words = null)
    {
        lutContext.SetSelectedBlinkSlot(SelectedBlinkClock.ComputeSlot(blinkTickMs));

        activeBoxPlans.Clear();
        activeTargetArrows.Clear();
        PoisonFaceCount = 0;
        DeadFaceCount = 0;
        LevelUpArrowCount = 0;
        RenderedNumberDigitCount = 0;

        var defaultSlices = new List<(Texture2D Texture, Vector2 Position)>();
        var dimmedSlices = new List<(Texture2D Texture, Vector2 Position)>();
        foreach (var layer in poisonFaceLayers) layer.Clear();
        var deadFaces = new List<(Texture2D Texture, Vector2 Position)>();
        textBuffer.Clear();

        // 1. Overhead battle target indicator arrows (gpSpriteUI 66..69)
        if (uiSheet is not null && targetArrows.Count > 0)
        {
            for (int i = 0; i < targetArrows.Count; i++)
            {
                var arrow = targetArrows[i];
                var slice = uiSheet.GetSlice(arrow.FrameIndex);
                activeTargetArrows.Add(arrow);
                // uibattle.c anchors the current player indicator at a fixed top-left, target tips at bottom-center.
                defaultSlices.Add((slice.Texture, arrow.FrameIndex is 68 or 69
                    ? arrow.Position : arrow.Position - new Vector2(slice.Width / 2f, slice.Height)));
            }
        }

        // 2. Native battle HUD (command icons, player info boxes, faces, HP/MP numbers, submenu/feedback/settlement boxes)
        if (layout is not null && uiSheet is not null)
        {
            if (layout.CommandMenuVisible)
                EmitCommandIcons(layout, uiSheet, defaultSlices, dimmedSlices);

            foreach (var box in layout.StatusBoxes)
            {
                EmitStatusBox(box, uiSheet, indexedNumbers, defaultSlices, deadFaces);
                if (!box.IsDead && font is not null && words is not null)
                    DrawStatusWords(box, font, words);
            }

            if (layout.SubmenuBanner is { } submenu)
                EmitNineSliceBanner(submenu, uiSheet, font, HighlightTextPaletteIndex);

            if (layout.FeedbackBanner is { } feedback)
                EmitSingleLineBanner(feedback, uiSheet, font, HighlightTextPaletteIndex);

            if (layout.SettlementBanner is { } settlement)
            {
                EmitSingleLineBanner(settlement, uiSheet, font, NormalTextPaletteIndex);
                if (settlement.Text.Contains("LVUP", StringComparison.Ordinal) || settlement.Text.Contains("升级", StringComparison.Ordinal))
                {
                    var arrowSlice = uiSheet.GetSlice(SpriteLevelUpArrow);
                    defaultSlices.Add((arrowSlice.Texture, new Vector2(settlement.Bounds.X + 4, settlement.Bounds.Y + 4)));
                    LevelUpArrowCount++;
                }
            }
        }

        // 3. Floating battle numbers (RG8 indexed + shared LUT)
        if (indexedNumbers is not null && floatingNumbers.Count > 0)
        {
            for (int i = 0; i < floatingNumbers.Count; i++)
            {
                var digit = floatingNumbers[i];
                if (indexedNumbers.TryGetValue((digit.Color, digit.Digit), out var tex))
                {
                    defaultSlices.Add((tex, digit.Position));
                    RenderedNumberDigitCount++;
                }
            }
        }

        DeadFaceCount = deadFaces.Count;

        boxLayer.SetPlans(activeBoxPlans);
        defaultSliceLayer.SetCommands(defaultSlices.ToArray());
        dimmedSliceLayer.SetCommands(dimmedSlices.ToArray());
        deadFaceLayer.SetCommands(deadFaces.ToArray());
        textBuffer.Commit();
    }

    private static void EmitCommandIcons(
        BattleHudLayoutSnapshot layout,
        PalUiSpriteSheet uiSheet,
        List<(Texture2D, Vector2)> defaultSlices,
        List<(Texture2D, Vector2)> dimmedSlices)
    {
        foreach (var quad in layout.Quadrants)
        {
            (int spriteId, Vector2 pos) = quad.Command switch
            {
                BattleHudCommand.Attack => (SpriteBattleIconAttack, new Vector2(27, 140)),
                BattleHudCommand.Magic => (SpriteBattleIconMagic, new Vector2(0, 155)),
                BattleHudCommand.CooperativeMagic => (SpriteBattleIconCoopMagic, new Vector2(54, 155)),
                BattleHudCommand.Misc => (SpriteBattleIconMiscMenu, new Vector2(27, 170)),
                _ => throw new InvalidDataException($"Unexpected battle quadrant: {quad.Command}"),
            };
            var slice = uiSheet.GetSlice(spriteId);
            if (quad.IsEnabled && quad.IsHighlighted)
                defaultSlices.Add((slice.Texture, pos));
            else
                dimmedSlices.Add((slice.Texture, pos));
        }
    }

    // PAL_PlayerInfoBox draws every active negative status, even when the portrait is also tinted.
    private void DrawStatusWords(BattleHudStatusBoxLayout box, PalDialogueFont font, IReadOnlyDictionary<int, string> words)
    {
        foreach (var status in box.ActiveStatuses)
        {
            var (word, x, y, color) = status switch
            {
                BattleStatus.Confused => (29, 35, 19, 0x5F),
                BattleStatus.Paralyzed => (27, 44, 12, 0xBF),
                BattleStatus.Sleep => (28, 54, 1, 0x0E),
                BattleStatus.Silence => (26, 55, 20, 0x3C),
                _ => default,
            };
            if (word != 0 && words.TryGetValue(word, out var label))
                textBuffer.DrawText(font, label, box.BoxBounds.X + x, 165 + y, (byte)color);
        }
    }

    private void EmitStatusBox(
        BattleHudStatusBoxLayout box,
        PalUiSpriteSheet uiSheet,
        IReadOnlyDictionary<(StoryNumberColor Color, int Digit), ImageTexture>? indexedNumbers,
        List<(Texture2D, Vector2)> defaultSlices,
        List<(Texture2D, Vector2)> deadFaces)
    {
        var infoBoxSlice = uiSheet.GetSlice(SpritePlayerInfoBox);

        int posX = BattleHudLayout.StatusBoxStartX + BattleHudLayout.StatusBoxStepX * box.PartyIndex;
        const int posY = 165;
        defaultSlices.Add((infoBoxSlice.Texture, new Vector2(posX, posY)));

        var faceSlice = uiSheet.GetSlice(SpritePlayerFaceFirst + box.RoleId);
        var facePos = new Vector2(posX - 2, posY - 4);
        if (box.IsDead)
            deadFaces.Add((faceSlice.Texture, facePos));
        else if (box.IsPoisoned)
        {
            var layer = poisonFaceLayers[box.PartyIndex];
            ((ShaderMaterial)layer.Material).SetShaderParameter("mono_color_index", (int)(box.PoisonColor ?? PoisonMonoColorIndex));
            layer.SetCommands([(faceSlice.Texture, facePos)]);
            PoisonFaceCount++;
        }
        else
            defaultSlices.Add((faceSlice.Texture, facePos));

        if (box.StatusTone == BattleHudStatusTone.Boost)
        {
            var boostArrow = uiSheet.GetSlice(SpriteLevelUpArrow);
            defaultSlices.Add((boostArrow.Texture, new Vector2(posX + 64, posY + 2)));
            LevelUpArrowCount++;
        }

        if (indexedNumbers is not null)
        {
            var slashSlice = uiSheet.GetSlice(SpriteSlash);
            ParseFraction(box.HpText, out int hp, out int maxHp);
            ParseFraction(box.MpText, out int mp, out int maxMp);

            defaultSlices.Add((slashSlice.Texture, new Vector2(posX + 49, posY + 6)));
            EmitRightAlignedNumber(maxHp, 4, posX + 47, posY + 8, StoryNumberColor.Yellow, indexedNumbers, defaultSlices);
            EmitRightAlignedNumber(hp, 4, posX + 26, posY + 5, StoryNumberColor.Yellow, indexedNumbers, defaultSlices);

            defaultSlices.Add((slashSlice.Texture, new Vector2(posX + 49, posY + 22)));
            EmitRightAlignedNumber(maxMp, 4, posX + 47, posY + 24, StoryNumberColor.Cyan, indexedNumbers, defaultSlices);
            EmitRightAlignedNumber(mp, 4, posX + 26, posY + 21, StoryNumberColor.Cyan, indexedNumbers, defaultSlices);
        }
    }

    private void EmitNineSliceBanner(
        BattleHudBannerLayout banner,
        PalUiSpriteSheet uiSheet,
        PalDialogueFont? font,
        byte colorIndex)
    {
        if (!uiSheet.HasFrame(PalUiSpriteSheet.BoxStyle0Start))
            return;

        int midW = Math.Max(1, uiSheet.GetSlice(PalUiSpriteSheet.BoxStyle0Start + 1).Width);
        int cols = Math.Max(2, (banner.Bounds.Width - 16 + midW - 1) / midW);
        var plan = PalUiBoxDrawer.BuildNineSlicePlan(
            uiSheet,
            new Vector2I(banner.Bounds.X, banner.Bounds.Y),
            rows: 1,
            columns: cols,
            style: 0,
            shadowOffset: PalUiBoxDrawer.DefaultShadowOffset);
        activeBoxPlans.Add(plan);
        TryDrawBannerText(font, banner.Text, plan.BodyRect.Position.X + 8, plan.BodyRect.Position.Y + 6, colorIndex);
    }

    private void EmitSingleLineBanner(
        BattleHudBannerLayout banner,
        PalUiSpriteSheet uiSheet,
        PalDialogueFont? font,
        byte colorIndex)
    {
        if (!uiSheet.HasFrame(PalUiSpriteSheet.SingleLineLeft))
            return;

        int midW = Math.Max(1, uiSheet.GetSlice(PalUiSpriteSheet.SingleLineMid).Width);
        int midTiles = Math.Max(2, (banner.Bounds.Width - 16 + midW - 1) / midW);
        var plan = PalUiBoxDrawer.BuildSingleLinePlan(
            uiSheet,
            new Vector2I(banner.Bounds.X, banner.Bounds.Y),
            midTiles,
            PalUiBoxDrawer.DefaultShadowOffset);
        activeBoxPlans.Add(plan);
        TryDrawBannerText(font, banner.Text, plan.BodyRect.Position.X + 8, plan.BodyRect.Position.Y + 8, colorIndex);
    }

    private void TryDrawBannerText(PalDialogueFont? font, string text, int x, int y, byte colorIndex)
    {
        if (font is null || string.IsNullOrEmpty(text))
            return;
        foreach (var rune in text.EnumerateRunes())
            if (!font.HasGlyph(rune.Value))
                return;
        textBuffer.DrawText(font, text, x, y, colorIndex);
    }

    private static void ParseFraction(string text, out int left, out int right)
    {
        int slash = text.IndexOf('/');
        if (slash > 0
            && int.TryParse(text.AsSpan(0, slash), out left)
            && int.TryParse(text.AsSpan(slash + 1), out right))
            return;
        left = 0;
        right = 0;
    }

    private static void EmitRightAlignedNumber(
        int value,
        int maxDigits,
        int originX,
        int originY,
        StoryNumberColor color,
        IReadOnlyDictionary<(StoryNumberColor Color, int Digit), ImageTexture> numberTextures,
        List<(Texture2D, Vector2)> target)
    {
        int clamped = Math.Clamp(value, 0, 9999);
        Span<int> digits = stackalloc int[4];
        int count = 0;
        do
        {
            digits[count++] = clamped % 10;
            clamped /= 10;
        } while (clamped > 0 && count < maxDigits);

        int startSlot = Math.Max(0, maxDigits - count);
        for (int i = 0; i < count; i++)
        {
            int digit = digits[count - 1 - i];
            if (numberTextures.TryGetValue((color, digit), out var tex))
                target.Add((tex, new Vector2(originX + (startSlot + i) * 6, originY)));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            textBuffer.Dispose();
        }
        base.Dispose(disposing);
    }
}
