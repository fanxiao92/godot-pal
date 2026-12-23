using System;
using Godot;
using Pal.Core.Events;

namespace Pal.Game.UI;

/// <summary>
/// Pure zero-copyright procedural vector icon painter for Android outer fullscreen HD HUD controls (#707, #709).
/// Uses only Godot <see cref="CanvasItem"/> geometric primitives (zero system fonts, ADR-0015 / BannedSymbols compliant).
/// </summary>
public static class PalMobileOuterIconPainter
{
    private const int CircleSegments = 36;
    private const int GearToothCount = 8;

    private static readonly Color BackdropNormalFill = new(0.05f, 0.07f, 0.13f, 0.64f);
    private static readonly Color BackdropPressedFill = new(0.22f, 0.17f, 0.05f, 0.84f);
    private static readonly Color BackdropDisabledFill = new(0.05f, 0.07f, 0.13f, 0.28f);

    private static readonly Color BorderNormalColor = new(0.84f, 0.89f, 0.96f, 0.78f);
    private static readonly Color BorderPressedColor = new(1.0f, 0.85f, 0.28f, 0.98f);
    private static readonly Color BorderDisabledColor = new(0.54f, 0.58f, 0.65f, 0.40f);

    private static readonly Color GlyphNormalColor = new(0.94f, 0.96f, 1.0f, 0.95f);
    private static readonly Color GlyphPressedColor = new(1.0f, 0.90f, 0.45f, 1.0f);
    private static readonly Color GlyphDisabledColor = new(0.56f, 0.60f, 0.66f, 0.45f);
    private static readonly Color GlyphAccentNormalColor = new(0.08f, 0.11f, 0.19f, 0.88f);
    private static readonly Color GlyphAccentPressedColor = new(0.28f, 0.21f, 0.06f, 0.92f);

    /// <summary>Draws a clean circular translucent HD button badge inside <paramref name="slot"/>.</summary>
    public static void DrawCircularButtonBackdrop(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return;

        Vector2 center = slot.GetCenter();
        float radius = MathF.Min(slot.Size.X, slot.Size.Y) * 0.46f;
        float strokeWidth = MathF.Max(1.5f, radius * 0.065f);

        Color fill = !enabled
            ? BackdropDisabledFill
            : pressed ? BackdropPressedFill : BackdropNormalFill;
        Color border = !enabled
            ? BorderDisabledColor
            : pressed ? BorderPressedColor : BorderNormalColor;

        canvas.DrawCircle(center, radius, fill);
        canvas.DrawArc(center, radius, 0f, MathF.Tau, CircleSegments, border, strokeWidth, antialiased: true);
    }

    /// <summary>Draws a procedural 8-tooth HD gear (⚙) icon centered inside <paramref name="slot"/>.</summary>
    public static void DrawGearIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return;

        Vector2 center = slot.GetCenter();
        float iconScale = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyphColor = ResolveGlyphColor(pressed, enabled);

        float bodyRadius = iconScale * 0.40f;
        float bodyStroke = MathF.Max(2f, iconScale * 0.14f);
        float innerToothRadius = bodyRadius + bodyStroke * 0.25f;
        float outerToothRadius = iconScale * 0.64f;
        float halfBaseAngle = 0.20f;
        float halfTipAngle = 0.13f;

        // 8 radial trapezoidal gear teeth
        for (int i = 0; i < GearToothCount; i++)
        {
            float angle = i * (MathF.Tau / GearToothCount);
            Vector2[] tooth =
            [
                Polar(center, innerToothRadius, angle - halfBaseAngle),
                Polar(center, outerToothRadius, angle - halfTipAngle),
                Polar(center, outerToothRadius, angle + halfTipAngle),
                Polar(center, innerToothRadius, angle + halfBaseAngle),
            ];
            canvas.DrawColoredPolygon(tooth, glyphColor);
        }

        // Main gear ring
        canvas.DrawArc(center, bodyRadius, 0f, MathF.Tau, CircleSegments, glyphColor, bodyStroke, antialiased: true);

        // Subtle inner axle ring accent
        float hubRadius = iconScale * 0.17f;
        float hubStroke = MathF.Max(1.25f, iconScale * 0.055f);
        canvas.DrawArc(center, hubRadius, 0f, MathF.Tau, 24, glyphColor, hubStroke, antialiased: true);
    }

    /// <summary>Draws a procedural classical scroll/bag (📜) HD icon for the exploration system menu.</summary>
    public static void DrawScrollBagIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return;

        Vector2 c = slot.GetCenter();
        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyph = ResolveGlyphColor(pressed, enabled);
        float stroke = MathF.Max(1.8f, s * 0.105f);

        // Parchment scroll body
        float bodyHalfW = s * 0.38f;
        float bodyHalfH = s * 0.44f;
        var bodyRect = new Rect2(c.X - bodyHalfW, c.Y - bodyHalfH, bodyHalfW * 2f, bodyHalfH * 2f);
        canvas.DrawRect(bodyRect, glyph, filled: false, width: stroke);

        // Top and bottom rolled scroll rods extending slightly past the parchment
        float rodHalfW = s * 0.52f;
        float rodH = MathF.Max(3f, s * 0.17f);
        var topRod = new Rect2(c.X - rodHalfW, c.Y - bodyHalfH - rodH * 0.5f, rodHalfW * 2f, rodH);
        var bottomRod = new Rect2(c.X - rodHalfW, c.Y + bodyHalfH - rodH * 0.5f, rodHalfW * 2f, rodH);
        canvas.DrawRect(topRod, glyph, filled: true);
        canvas.DrawRect(bottomRod, glyph, filled: true);

        // Three crisp horizontal menu/text bars inside the scroll
        float lineLeft = c.X - bodyHalfW * 0.58f;
        float lineRight = c.X + bodyHalfW * 0.58f;
        float lineStroke = MathF.Max(1.5f, s * 0.085f);
        canvas.DrawLine(new Vector2(lineLeft, c.Y - s * 0.17f), new Vector2(lineRight, c.Y - s * 0.17f), glyph, lineStroke, antialiased: true);
        canvas.DrawLine(new Vector2(lineLeft, c.Y), new Vector2(lineRight, c.Y), glyph, lineStroke, antialiased: true);
        canvas.DrawLine(new Vector2(lineLeft, c.Y + s * 0.17f), new Vector2(c.X + bodyHalfW * 0.25f, c.Y + s * 0.17f), glyph, lineStroke, antialiased: true);
    }

    /// <summary>Draws a procedural return/back arrow (↩) HD icon for menus, shops, and confirm dialogs.</summary>
    public static void DrawBackArrowIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return;

        Vector2 c = slot.GetCenter();
        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyph = ResolveGlyphColor(pressed, enabled);
        float stroke = MathF.Max(2.2f, s * 0.135f);

        // U-turn curved right bend + upper return shaft pointing left
        float arcRadius = s * 0.25f;
        var arcCenter = new Vector2(c.X + s * 0.18f, c.Y + s * 0.10f);
        float topY = arcCenter.Y - arcRadius;
        float bottomY = arcCenter.Y + arcRadius;
        float shaftLeftX = c.X - s * 0.22f;

        // Bottom horizontal entry stem
        canvas.DrawLine(
            new Vector2(c.X - s * 0.30f, bottomY),
            new Vector2(arcCenter.X, bottomY),
            glyph, stroke, antialiased: true);

        // Right semicircle curve (from +90 deg down to -90 deg up)
        canvas.DrawArc(arcCenter, arcRadius, -MathF.PI * 0.5f, MathF.PI * 0.5f, 20, glyph, stroke, antialiased: true);

        // Top horizontal shaft pointing left
        canvas.DrawLine(
            new Vector2(arcCenter.X, topY),
            new Vector2(shaftLeftX, topY),
            glyph, stroke, antialiased: true);

        // Left-pointing triangular arrowhead
        float tipX = c.X - s * 0.50f;
        float headBaseX = shaftLeftX + s * 0.04f;
        float headHalfH = s * 0.23f;
        Vector2[] arrowHead =
        [
            new(tipX, topY),
            new(headBaseX, topY - headHalfH),
            new(headBaseX, topY + headHalfH),
        ];
        canvas.DrawColoredPolygon(arrowHead, glyph);
    }

    /// <summary>Draws a procedural fast-forward/skip (⏭) HD icon for skippable cutscenes, intros, and endings.</summary>
    public static void DrawSkipIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return;

        Vector2 c = slot.GetCenter();
        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyph = ResolveGlyphColor(pressed, enabled);

        float triHalfH = s * 0.36f;
        float triW = s * 0.38f;
        float firstLeft = c.X - s * 0.50f;
        float secondLeft = c.X - s * 0.10f;

        Vector2[] leftTri =
        [
            new(firstLeft, c.Y - triHalfH),
            new(firstLeft + triW, c.Y),
            new(firstLeft, c.Y + triHalfH),
        ];
        canvas.DrawColoredPolygon(leftTri, glyph);

        Vector2[] rightTri =
        [
            new(secondLeft, c.Y - triHalfH),
            new(secondLeft + triW, c.Y),
            new(secondLeft, c.Y + triHalfH),
        ];
        canvas.DrawColoredPolygon(rightTri, glyph);

        // Vertical stop bar on the right
        float barW = MathF.Max(2.5f, s * 0.14f);
        float barX = c.X + s * 0.34f;
        canvas.DrawRect(new Rect2(barX, c.Y - triHalfH, barW, triHalfH * 2f), glyph, filled: true);
    }

    /// <summary>Draws a procedural dynamic exploration interact HD icon (💬 Talk / 📦 Open / 🔍 Investigate).</summary>
    public static void DrawInteractIcon(
        CanvasItem canvas,
        Rect2 slot,
        ExplorationInteractKind kind,
        bool pressed,
        bool enabled)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return;

        switch (kind)
        {
            case ExplorationInteractKind.Talk:
                DrawSpeechBubbleIcon(canvas, slot, pressed, enabled);
                break;
            case ExplorationInteractKind.Open:
                DrawOpenChestIcon(canvas, slot, pressed, enabled);
                break;
            default:
                DrawInvestigateGlassIcon(canvas, slot, pressed, enabled);
                break;
        }
    }

    private static void DrawSpeechBubbleIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        Vector2 c = slot.GetCenter();
        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyph = ResolveGlyphColor(pressed, enabled);
        Color dotColor = pressed ? GlyphAccentPressedColor : GlyphAccentNormalColor;

        // Main speech bubble body (rounded pill built from center rect + left/right caps)
        float bubbleY = c.Y - s * 0.08f;
        float capR = s * 0.30f;
        float halfSpan = s * 0.20f;
        canvas.DrawCircle(new Vector2(c.X - halfSpan, bubbleY), capR, glyph);
        canvas.DrawCircle(new Vector2(c.X + halfSpan, bubbleY), capR, glyph);
        canvas.DrawRect(new Rect2(c.X - halfSpan, bubbleY - capR, halfSpan * 2f, capR * 2f), glyph, filled: true);

        // Speech tail pointing down-left
        Vector2[] tail =
        [
            new(c.X - s * 0.24f, bubbleY + capR * 0.72f),
            new(c.X - s * 0.36f, c.Y + s * 0.46f),
            new(c.X - s * 0.02f, bubbleY + capR * 0.82f),
        ];
        canvas.DrawColoredPolygon(tail, glyph);

        // 3 ellipsis dots inside the speech bubble
        float dotR = MathF.Max(1.6f, s * 0.075f);
        float dotSpacing = s * 0.21f;
        canvas.DrawCircle(new Vector2(c.X - dotSpacing, bubbleY), dotR, dotColor);
        canvas.DrawCircle(new Vector2(c.X, bubbleY), dotR, dotColor);
        canvas.DrawCircle(new Vector2(c.X + dotSpacing, bubbleY), dotR, dotColor);
    }

    private static void DrawOpenChestIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        Vector2 c = slot.GetCenter();
        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyph = ResolveGlyphColor(pressed, enabled);
        Color accent = pressed ? GlyphAccentPressedColor : GlyphAccentNormalColor;
        float stroke = MathF.Max(1.8f, s * 0.105f);

        // Chest base & lid outline
        float halfW = s * 0.46f;
        float topY = c.Y - s * 0.34f;
        float seamY = c.Y - s * 0.04f;
        float bottomY = c.Y + s * 0.38f;

        // Upper lid (filled trapezoid)
        Vector2[] lid =
        [
            new(c.X - halfW * 0.86f, topY),
            new(c.X + halfW * 0.86f, topY),
            new(c.X + halfW, seamY - stroke * 0.35f),
            new(c.X - halfW, seamY - stroke * 0.35f),
        ];
        canvas.DrawColoredPolygon(lid, glyph);

        // Lower box
        canvas.DrawRect(new Rect2(c.X - halfW, seamY + stroke * 0.35f, halfW * 2f, bottomY - seamY - stroke * 0.35f), glyph, filled: false, width: stroke);

        // Center lock clasp spanning the lid seam
        float claspW = s * 0.22f;
        float claspH = s * 0.24f;
        canvas.DrawRect(new Rect2(c.X - claspW * 0.5f, seamY - claspH * 0.45f, claspW, claspH), glyph, filled: true);
        float keyholeR = MathF.Max(1.3f, s * 0.055f);
        canvas.DrawCircle(new Vector2(c.X, seamY + claspH * 0.08f), keyholeR, accent);
    }

    private static void DrawInvestigateGlassIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        Vector2 c = slot.GetCenter();
        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyph = ResolveGlyphColor(pressed, enabled);
        float stroke = MathF.Max(2.2f, s * 0.13f);

        // Magnifying glass lens centered slightly upper-left
        var lensCenter = new Vector2(c.X - s * 0.12f, c.Y - s * 0.12f);
        float lensR = s * 0.34f;
        canvas.DrawArc(lensCenter, lensR, 0f, MathF.Tau, CircleSegments, glyph, stroke, antialiased: true);

        // Diagonal handle extending down-right
        Vector2 handleStart = lensCenter + new Vector2(lensR * 0.72f, lensR * 0.72f);
        Vector2 handleEnd = c + new Vector2(s * 0.48f, s * 0.48f);
        canvas.DrawLine(handleStart, handleEnd, glyph, stroke * 1.25f, antialiased: true);
        canvas.DrawCircle(handleEnd, stroke * 0.62f, glyph);
    }

    private static Color ResolveGlyphColor(bool pressed, bool enabled) =>
        !enabled
            ? GlyphDisabledColor
            : pressed ? GlyphPressedColor : GlyphNormalColor;

    private static Vector2 Polar(Vector2 center, float radius, float angleRad) =>
        new(center.X + MathF.Cos(angleRad) * radius, center.Y + MathF.Sin(angleRad) * radius);
}
