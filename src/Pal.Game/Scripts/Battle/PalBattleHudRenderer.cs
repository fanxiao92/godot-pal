using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Resources;

namespace Pal.Game.Battle;

/// <summary>Renders the classic 320x200 battle bottom HUD from a pure <see cref="BattleHudLayoutSnapshot"/>:
/// left 4-quadrant command diamond, right 1-3 independent party status boxes (avatar/initial + HP/MP
/// digits &amp; bars + status badges), and clipped submenu/feedback/settlement banners.</summary>
internal static class PalBattleHudRenderer
{
    private static readonly Color PanelBg = new(0.06f, 0.07f, 0.12f, 0.90f);
    private static readonly Color ActivePanelBg = new(0.20f, 0.15f, 0.05f, 0.95f);
    private static readonly Color DisabledPanelBg = new(0.08f, 0.08f, 0.10f, 0.78f);
    private static readonly Color BorderDefault = new(0.68f, 0.62f, 0.46f, 1.0f);
    private static readonly Color BorderHighlight = new(1.0f, 0.88f, 0.30f, 1.0f);
    private static readonly Color BorderDead = new(0.38f, 0.38f, 0.42f, 1.0f);
    private static readonly Color BorderDisabled = new(0.36f, 0.38f, 0.44f, 0.90f);
    private static readonly Color ShadowColor = new(0.02f, 0.02f, 0.04f, 0.95f);
    private static readonly Color TextPrimary = new(0.96f, 0.95f, 0.90f, 1.0f);
    private static readonly Color TextHighlight = new(1.0f, 0.92f, 0.38f, 1.0f);
    private static readonly Color TextDisabled = new(0.46f, 0.48f, 0.54f, 1.0f);
    private static readonly Color HpNormalColor = new(1.0f, 0.88f, 0.28f, 1.0f);
    private static readonly Color HpCriticalColor = new(0.96f, 0.34f, 0.24f, 1.0f);
    private static readonly Color MpColor = new(0.36f, 0.88f, 1.0f, 1.0f);
    private static readonly Color BarTrackColor = new(0.14f, 0.16f, 0.22f, 1.0f);
    private static readonly Color PoisonBg = new(0.16f, 0.24f, 0.12f, 0.95f);
    private static readonly Color DeadBg = new(0.14f, 0.14f, 0.16f, 0.95f);

    private static readonly Color[] RolePortraitAccents =
    [
        new(0.16f, 0.24f, 0.40f, 0.95f), // Role 0 (Li Xiaoyao)
        new(0.18f, 0.34f, 0.28f, 0.95f), // Role 1 (Zhao Ling'er)
        new(0.38f, 0.18f, 0.26f, 0.95f), // Role 2 (Lin Yueru)
        new(0.32f, 0.26f, 0.16f, 0.95f), // Role 3 (Wu Hou)
        new(0.28f, 0.18f, 0.36f, 0.95f), // Role 4 (Anu)
        new(0.22f, 0.28f, 0.34f, 0.95f), // Role 5 (Gai Luojiao)
    ];

    // Crisp 4x6 pixel glyphs (4 bits per row, MSB = left pixel). '/' is 3px wide, ':' is 2px wide.
    private static readonly Dictionary<char, (int Width, byte[] Rows)> CompactGlyphs = new()
    {
        ['0'] = (4, [0b0110, 0b1001, 0b1001, 0b1001, 0b1001, 0b0110]),
        ['1'] = (4, [0b0010, 0b0110, 0b0010, 0b0010, 0b0010, 0b0111]),
        ['2'] = (4, [0b0110, 0b1001, 0b0010, 0b0100, 0b1000, 0b1111]),
        ['3'] = (4, [0b1110, 0b0001, 0b0110, 0b0001, 0b0001, 0b1110]),
        ['4'] = (4, [0b1001, 0b1001, 0b1111, 0b0001, 0b0001, 0b0001]),
        ['5'] = (4, [0b1111, 0b1000, 0b1110, 0b0001, 0b0001, 0b1110]),
        ['6'] = (4, [0b0111, 0b1000, 0b1110, 0b1001, 0b1001, 0b0110]),
        ['7'] = (4, [0b1111, 0b0001, 0b0010, 0b0100, 0b0100, 0b0100]),
        ['8'] = (4, [0b0110, 0b1001, 0b0110, 0b1001, 0b1001, 0b0110]),
        ['9'] = (4, [0b0110, 0b1001, 0b0111, 0b0001, 0b0001, 0b1110]),
        ['/'] = (3, [0b001, 0b001, 0b010, 0b010, 0b100, 0b100]),
        [':'] = (2, [0b00, 0b10, 0b00, 0b00, 0b10, 0b00]),
        ['+'] = (4, [0b0000, 0b0100, 0b1110, 0b0100, 0b0000, 0b0000]),
        ['-'] = (4, [0b0000, 0b0000, 0b1110, 0b0000, 0b0000, 0b0000]),
        ['A'] = (4, [0b0110, 0b1001, 0b1111, 0b1001, 0b1001, 0b1001]),
        ['B'] = (4, [0b1110, 0b1001, 0b1110, 0b1001, 0b1001, 0b1110]),
        ['C'] = (4, [0b0111, 0b1000, 0b1000, 0b1000, 0b1000, 0b0111]),
        ['D'] = (4, [0b1110, 0b1001, 0b1001, 0b1001, 0b1001, 0b1110]),
        ['E'] = (4, [0b1111, 0b1000, 0b1110, 0b1000, 0b1000, 0b1111]),
        ['F'] = (4, [0b1111, 0b1000, 0b1110, 0b1000, 0b1000, 0b1000]),
        ['G'] = (4, [0b0111, 0b1000, 0b1011, 0b1001, 0b1001, 0b0110]),
        ['H'] = (4, [0b1001, 0b1001, 0b1111, 0b1001, 0b1001, 0b1001]),
        ['I'] = (4, [0b1110, 0b0100, 0b0100, 0b0100, 0b0100, 0b1110]),
        ['J'] = (4, [0b0111, 0b0010, 0b0010, 0b0010, 0b1010, 0b0100]),
        ['K'] = (4, [0b1001, 0b1010, 0b1100, 0b1010, 0b1001, 0b1001]),
        ['L'] = (4, [0b1000, 0b1000, 0b1000, 0b1000, 0b1000, 0b1111]),
        ['M'] = (4, [0b1001, 0b1111, 0b1111, 0b1001, 0b1001, 0b1001]),
        ['N'] = (4, [0b1001, 0b1101, 0b1111, 0b1011, 0b1001, 0b1001]),
        ['O'] = (4, [0b0110, 0b1001, 0b1001, 0b1001, 0b1001, 0b0110]),
        ['P'] = (4, [0b1110, 0b1001, 0b1110, 0b1000, 0b1000, 0b1000]),
        ['Q'] = (4, [0b0110, 0b1001, 0b1001, 0b1011, 0b0110, 0b0001]),
        ['R'] = (4, [0b1110, 0b1001, 0b1110, 0b1010, 0b1001, 0b1001]),
        ['S'] = (4, [0b0111, 0b1000, 0b0110, 0b0001, 0b0001, 0b1110]),
        ['T'] = (4, [0b1111, 0b0100, 0b0100, 0b0100, 0b0100, 0b0100]),
        ['U'] = (4, [0b1001, 0b1001, 0b1001, 0b1001, 0b1001, 0b0110]),
        ['V'] = (4, [0b1001, 0b1001, 0b1001, 0b1001, 0b0110, 0b0110]),
        ['W'] = (4, [0b1001, 0b1001, 0b1001, 0b1111, 0b1111, 0b1001]),
        ['X'] = (4, [0b1001, 0b1001, 0b0110, 0b0110, 0b1001, 0b1001]),
        ['Y'] = (4, [0b1001, 0b1001, 0b0110, 0b0010, 0b0010, 0b0010]),
        ['Z'] = (4, [0b1111, 0b0001, 0b0010, 0b0100, 0b1000, 0b1111]),
        ['?'] = (4, [0b0110, 0b1001, 0b0010, 0b0100, 0b0000, 0b0100]),
    };

    private readonly record struct HudGlyphSource(
        PalDialogueFont? Font,
        IReadOnlyDictionary<int, PalDialogueGlyph>? GlyphCache)
    {
        public bool HasAny => Font is not null || GlyphCache is not null;

        public bool TryGet(int codepoint, out PalDialogueGlyph glyph)
        {
            if (GlyphCache is not null && GlyphCache.TryGetValue(codepoint, out var cached))
            {
                glyph = cached;
                return true;
            }
            if (Font is not null)
            {
                try
                {
                    glyph = Font.GetGlyph(codepoint);
                    return true;
                }
                catch (InvalidDataException)
                {
                    // Optional HUD glyph not present in synthetic/subset font; caller falls back cleanly.
                }
            }
            glyph = null!;
            return false;
        }

        public bool TryGetSingle(string text, out PalDialogueGlyph glyph)
        {
            glyph = null!;
            if (string.IsNullOrEmpty(text)) return false;
            foreach (Rune rune in text.EnumerateRunes())
                return TryGet(rune.Value, out glyph);
            return false;
        }
    }

    public const int SpritePlayerInfoBox = 18;
    public const int SpriteSlash = 39;
    public const int SpriteBattleIconAttack = 40;
    public const int SpriteBattleIconMagic = 41;
    public const int SpriteBattleIconCoopMagic = 42;
    public const int SpriteBattleIconMiscMenu = 43;
    public const int SpritePlayerFaceFirst = 48;

    private static readonly Color NativeIconInactiveModulate = new(0.62f, 0.62f, 0.68f, 0.95f);
    private static readonly Color NativeIconDisabledModulate = new(0.35f, 0.35f, 0.42f, 0.85f);
    private static readonly Color NativeFaceDeadModulate = new(0.50f, 0.50f, 0.52f, 1.0f);
    private static readonly Color NativeFacePoisonModulate = new(0.58f, 1.0f, 0.58f, 1.0f);

    public static void Draw(
        CanvasItem canvas,
        BattleHudLayoutSnapshot layout,
        PalDialogueFont? font,
        IReadOnlyDictionary<int, PalDialogueGlyph>? glyphCache,
        IReadOnlyDictionary<int, ImageTexture>? uiTextures = null,
        IReadOnlyDictionary<(StoryNumberColor Color, int Digit), ImageTexture>? numberTextures = null)
    {
        var glyphs = new HudGlyphSource(font, glyphCache);
        if (layout.CommandMenuVisible)
            DrawCommandMenu(canvas, layout, glyphs, uiTextures);

        foreach (var box in layout.StatusBoxes)
            DrawStatusBox(canvas, box, glyphs, uiTextures, numberTextures);

        if (layout.SubmenuBanner is { } submenu)
            DrawBanner(canvas, submenu, BorderHighlight, TextHighlight, glyphs);

        if (layout.FeedbackBanner is { } feedback)
            DrawBanner(canvas, feedback, BorderHighlight, TextHighlight, glyphs);

        if (layout.SettlementBanner is { } settlement)
            DrawBanner(canvas, settlement, BorderDefault, TextPrimary, glyphs);
    }

    private static void DrawCommandMenu(
        CanvasItem canvas,
        BattleHudLayoutSnapshot layout,
        HudGlyphSource glyphs,
        IReadOnlyDictionary<int, ImageTexture>? uiTextures)
    {
        bool hasNativeIcons = uiTextures is not null
            && uiTextures.ContainsKey(SpriteBattleIconAttack)
            && uiTextures.ContainsKey(SpriteBattleIconMagic)
            && uiTextures.ContainsKey(SpriteBattleIconCoopMagic)
            && uiTextures.ContainsKey(SpriteBattleIconMiscMenu);

        if (hasNativeIcons)
        {
            // Faithful uibattle.c:813-817, 1063-1080 native DATA.MKF chunk 9 four-quadrant battle icons.
            foreach (var quad in layout.Quadrants)
            {
                (int spriteId, Vector2 pos) = quad.Command switch
                {
                    BattleHudCommand.Attack => (SpriteBattleIconAttack, new Vector2(27, 140)),
                    BattleHudCommand.Magic => (SpriteBattleIconMagic, new Vector2(0, 155)),
                    BattleHudCommand.Item => (SpriteBattleIconCoopMagic, new Vector2(54, 155)),
                    _ => (SpriteBattleIconMiscMenu, new Vector2(27, 170)),
                };
                Color modulate = !quad.IsEnabled
                    ? NativeIconDisabledModulate
                    : quad.IsHighlighted ? Colors.White : NativeIconInactiveModulate;
                canvas.DrawTexture(uiTextures![spriteId], pos, modulate);
            }
            return;
        }

        // Fallback when DATA.MKF chunk 9 UI sprites are absent (e.g. synthetic tests).
        canvas.DrawRect(new Rect2(37, 163, 10, 8), new Color(0.10f, 0.11f, 0.18f, 0.72f), filled: true);

        foreach (var quad in layout.Quadrants)
        {
            Color bg = !quad.IsEnabled
                ? DisabledPanelBg
                : quad.IsHighlighted ? ActivePanelBg : PanelBg;
            Color border = !quad.IsEnabled
                ? BorderDisabled
                : quad.IsHighlighted ? BorderHighlight : BorderDefault;
            Color fg = !quad.IsEnabled
                ? TextDisabled
                : quad.IsHighlighted ? TextHighlight : TextPrimary;

            DrawPanel(canvas, quad.Bounds, bg, border);
            DrawCenteredGlyphOrAscii(canvas, quad.Bounds, quad.ShortLabel, quad.FallbackAscii, fg, glyphs, inset: 0);
        }
    }

    private static void DrawStatusBox(
        CanvasItem canvas,
        BattleHudStatusBoxLayout box,
        HudGlyphSource glyphs,
        IReadOnlyDictionary<int, ImageTexture>? uiTextures,
        IReadOnlyDictionary<(StoryNumberColor Color, int Digit), ImageTexture>? numberTextures)
    {
        if (uiTextures is not null && uiTextures.TryGetValue(SpritePlayerInfoBox, out var infoBoxTex))
        {
            // Faithful uibattle.c:108-224 PAL_PlayerInfoBox at (91 + 77 * i, 165).
            int posX = BattleHudLayout.StatusBoxStartX + BattleHudLayout.StatusBoxStepX * box.PartyIndex;
            const int posY = 165;
            canvas.DrawTexture(infoBoxTex, new Vector2(posX, posY));

            if (uiTextures.TryGetValue(SpritePlayerFaceFirst + box.RoleId, out var faceTex))
            {
                Color faceMod = box.IsDead
                    ? NativeFaceDeadModulate
                    : box.IsPoisoned ? NativeFacePoisonModulate : Colors.White;
                canvas.DrawTexture(faceTex, new Vector2(posX - 2, posY - 4), faceMod);
            }

            if (box.IsSelecting)
            {
                canvas.DrawRect(new Rect2(posX - 0.5f, posY - 0.5f, 75f, 35f), BorderHighlight, filled: false, width: 1f);
            }

            bool hasNativeNumbers = numberTextures is not null
                && numberTextures.ContainsKey((StoryNumberColor.Yellow, 0))
                && numberTextures.ContainsKey((StoryNumberColor.Cyan, 0))
                && uiTextures.TryGetValue(SpriteSlash, out _);

            if (hasNativeNumbers)
            {
                var slashTex = uiTextures[SpriteSlash];
                ParseFraction(box.HpText, out int hp, out int maxHp);
                ParseFraction(box.MpText, out int mp, out int maxMp);

                // PAL_CLASSIC layout (uibattle.c:211-223): HP row + slash, MP row + slash.
                canvas.DrawTexture(slashTex, new Vector2(posX + 49, posY + 6));
                DrawNativeNumberRightAligned(canvas, maxHp, 4, posX + 47, posY + 8, StoryNumberColor.Yellow, numberTextures!);
                DrawNativeNumberRightAligned(canvas, hp, 4, posX + 26, posY + 5, StoryNumberColor.Yellow, numberTextures!);

                canvas.DrawTexture(slashTex, new Vector2(posX + 49, posY + 22));
                DrawNativeNumberRightAligned(canvas, maxMp, 4, posX + 47, posY + 24, StoryNumberColor.Cyan, numberTextures!);
                DrawNativeNumberRightAligned(canvas, mp, 4, posX + 26, posY + 21, StoryNumberColor.Cyan, numberTextures!);
            }
            else
            {
                Color hpColor = box.IsDead ? TextDisabled : box.HpRatio <= 0.25f ? HpCriticalColor : HpNormalColor;
                Color mpColor = box.IsDead ? TextDisabled : MpColor;
                DrawCompactTextRightAligned(canvas, box.HpText, new HudRect(posX + 26, posY + 6, 46, BattleHudLayout.CompactGlyphHeight), hpColor);
                DrawCompactTextRightAligned(canvas, box.MpText, new HudRect(posX + 26, posY + 22, 46, BattleHudLayout.CompactGlyphHeight), mpColor);
            }

            if (!string.IsNullOrEmpty(box.StatusTag))
            {
                Color tagColor = StatusToneColor(box.StatusTone);
                DrawCompactText(canvas, box.StatusTag, posX + 26, posY + 29, tagColor, posX + 71);
            }
            return;
        }

        Color bg = box.IsDead ? DeadBg : box.IsSelecting ? ActivePanelBg : PanelBg;
        Color border = box.IsDead ? BorderDead : box.IsSelecting ? BorderHighlight : BorderDefault;
        DrawPanel(canvas, box.BoxBounds, bg, border);

        // 1. Portrait / role initial badge on the left
        Color portraitBg = box.IsDead
            ? new Color(0.20f, 0.20f, 0.22f, 0.95f)
            : box.IsPoisoned
                ? PoisonBg
                : RolePortraitAccents[Math.Abs(box.RoleId) % RolePortraitAccents.Length];
        Color portraitBorder = box.IsSelecting ? BorderHighlight : BorderDefault;
        DrawPanel(canvas, box.PortraitBounds, portraitBg, portraitBorder);

        Color initialColor = box.IsDead ? TextDisabled : box.IsSelecting ? TextHighlight : TextPrimary;
        DrawCenteredGlyphOrAscii(canvas, box.PortraitBounds, box.PortraitInitial, $"P{box.PartyIndex + 1}", initialColor, glyphs, inset: 1);

        // 2. HP compact digits (right-aligned) + HP fill bar
        Color hpFallbackColor = box.IsDead
            ? TextDisabled
            : box.HpRatio <= 0.25f ? HpCriticalColor : HpNormalColor;
        DrawCompactTextRightAligned(canvas, box.HpText, box.HpTextBounds, hpFallbackColor);
        DrawMeterBar(canvas, box.HpBarBounds, box.HpRatio, hpFallbackColor);

        // 3. MP compact digits (right-aligned) + MP fill bar
        Color mpFallbackColor = box.IsDead ? TextDisabled : MpColor;
        DrawCompactTextRightAligned(canvas, box.MpText, box.MpTextBounds, mpFallbackColor);
        DrawMeterBar(canvas, box.MpBarBounds, box.MpRatio, mpFallbackColor);

        // 4. Optional status/defend/boost micro-tag
        if (!string.IsNullOrEmpty(box.StatusTag))
        {
            DrawCompactText(canvas, box.StatusTag, box.StatusBadgeBounds.X, box.StatusBadgeBounds.Y, StatusToneColor(box.StatusTone), box.StatusBadgeBounds.Right);
        }
    }

    private static Color StatusToneColor(BattleHudStatusTone tone) => tone switch
    {
        BattleHudStatusTone.Dead => HpCriticalColor,
        BattleHudStatusTone.Defend => new Color(0.55f, 0.82f, 1.0f, 1.0f),
        BattleHudStatusTone.Poison => new Color(0.45f, 0.92f, 0.38f, 1.0f),
        BattleHudStatusTone.Boost => TextHighlight,
        _ => new Color(0.96f, 0.62f, 0.28f, 1.0f),
    };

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

    private static void DrawNativeNumberRightAligned(
        CanvasItem canvas,
        int value,
        int maxDigits,
        int originX,
        int originY,
        StoryNumberColor color,
        IReadOnlyDictionary<(StoryNumberColor Color, int Digit), ImageTexture> numberTextures)
    {
        // PAL_DrawNumber (ui.c:695-720): 6px advance per digit, right-aligned inside maxDigits slots.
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
                canvas.DrawTexture(tex, new Vector2(originX + (startSlot + i) * 6, originY));
        }
    }

    private static void DrawCenteredGlyphOrAscii(
        CanvasItem canvas,
        HudRect bounds,
        string glyphText,
        string fallbackAscii,
        Color color,
        HudGlyphSource glyphs,
        int inset)
    {
        if (glyphs.TryGetSingle(glyphText, out var glyph)
            && glyph.Width <= bounds.Width - inset * 2
            && glyph.Height <= bounds.Height - inset * 2)
        {
            int gx = bounds.X + Math.Max(0, (bounds.Width - glyph.Width) / 2);
            int gy = bounds.Y + Math.Max(0, (bounds.Height - glyph.Height) / 2);
            DrawGlyphWithShadow(canvas, glyph, gx, gy, color, bounds.Right - inset, bounds.Bottom - inset);
            return;
        }

        int asciiWidth = BattleHudLayout.MeasureCompactPixelWidth(fallbackAscii);
        int ax = bounds.X + Math.Max(1, (bounds.Width - asciiWidth) / 2);
        int ay = bounds.Y + Math.Max(1, (bounds.Height - BattleHudLayout.CompactGlyphHeight) / 2);
        DrawCompactText(canvas, fallbackAscii, ax, ay, color, bounds.Right - 1);
    }

    private static void DrawBanner(
        CanvasItem canvas,
        BattleHudBannerLayout banner,
        Color border,
        Color textColor,
        HudGlyphSource glyphs)
    {
        DrawPanel(canvas, banner.Bounds, PanelBg, border);
        DrawClippedBitmapText(canvas, banner.Text, banner.TextBounds, textColor, glyphs);
    }

    private static void DrawPanel(CanvasItem canvas, HudRect rect, Color bg, Color border)
    {
        canvas.DrawRect(new Rect2(rect.X, rect.Y, rect.Width, rect.Height), bg, filled: true);
        canvas.DrawRect(new Rect2(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f), border, filled: false, width: 1f);
    }

    private static void DrawMeterBar(CanvasItem canvas, HudRect bar, float ratio, Color fillColor)
    {
        canvas.DrawRect(new Rect2(bar.X, bar.Y, bar.Width, bar.Height), BarTrackColor, filled: true);
        int fillWidth = (int)MathF.Round(bar.Width * Math.Clamp(ratio, 0f, 1f));
        if (fillWidth > 0)
            canvas.DrawRect(new Rect2(bar.X, bar.Y, fillWidth, bar.Height), fillColor, filled: true);
    }

    private static void DrawCompactTextRightAligned(CanvasItem canvas, string text, HudRect bounds, Color color)
    {
        int width = BattleHudLayout.MeasureCompactPixelWidth(text);
        int startX = bounds.Right - Math.Min(width, bounds.Width);
        DrawCompactText(canvas, text, startX, bounds.Y, color, bounds.Right);
    }

    private static void DrawCompactText(CanvasItem canvas, string text, int startX, int startY, Color color, int maxRightX)
    {
        int x = startX;
        for (int i = 0; i < text.Length; i++)
        {
            char c = char.ToUpperInvariant(text[i]);
            if (c == ' ')
            {
                x += 4;
                continue;
            }
            if (!CompactGlyphs.TryGetValue(c, out var glyph))
            {
                x += 5;
                continue;
            }
            if (x + glyph.Width > maxRightX) break;

            for (int row = 0; row < glyph.Rows.Length; row++)
            {
                byte bits = glyph.Rows[row];
                for (int col = 0; col < glyph.Width; col++)
                {
                    if ((bits & (1 << (glyph.Width - 1 - col))) == 0) continue;
                    canvas.DrawRect(new Rect2(x + col + 1, startY + row + 1, 1, 1), ShadowColor, filled: true);
                    canvas.DrawRect(new Rect2(x + col, startY + row, 1, 1), color, filled: true);
                }
            }
            x += glyph.Width + 1;
        }
    }

    private static void DrawClippedBitmapText(
        CanvasItem canvas,
        string text,
        HudRect bounds,
        Color color,
        HudGlyphSource glyphs)
    {
        if (!glyphs.HasAny)
        {
            DrawCompactText(canvas, text, bounds.X, bounds.Y + Math.Max(0, (bounds.Height - BattleHudLayout.CompactGlyphHeight) / 2), color, bounds.Right);
            return;
        }

        int x = bounds.X;
        int y = bounds.Y;
        int compactY = y + Math.Max(0, (bounds.Height - BattleHudLayout.CompactGlyphHeight) / 2);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value == ' ')
            {
                if (x + 6 > bounds.Right) break;
                x += 6;
                continue;
            }

            if (glyphs.TryGet(rune.Value, out var glyph))
            {
                if (x + glyph.Width > bounds.Right) break;
                DrawGlyphWithShadow(canvas, glyph, x, y, color, bounds.Right, bounds.Bottom);
                x += glyph.Width;
            }
            else
            {
                string ch = rune.Value < 128 ? ((char)rune.Value).ToString() : "?";
                int w = BattleHudLayout.MeasureCompactPixelWidth(ch);
                if (x + w > bounds.Right) break;
                DrawCompactText(canvas, ch, x, compactY, color, bounds.Right);
                x += w + 1;
            }
        }
    }

    private static void DrawGlyphWithShadow(
        CanvasItem canvas,
        PalDialogueGlyph glyph,
        int originX,
        int originY,
        Color color,
        int maxRight,
        int maxBottom)
    {
        for (int gy = 0; gy < glyph.Height; gy++)
        {
            int py = originY + gy;
            if (py >= maxBottom) break;
            for (int gx = 0; gx < glyph.Width; gx++)
            {
                if (!glyph.IsSet(gx, gy)) continue;
                int px = originX + gx;
                if (px >= maxRight) break;
                if (px + 1 < maxRight && py + 1 < maxBottom)
                    canvas.DrawRect(new Rect2(px + 1, py + 1, 1, 1), ShadowColor, filled: true);
                canvas.DrawRect(new Rect2(px, py, 1, 1), color, filled: true);
            }
        }
    }
}
