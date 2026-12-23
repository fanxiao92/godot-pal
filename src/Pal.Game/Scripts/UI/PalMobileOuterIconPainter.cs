using System;
using Godot;

namespace Pal.Game.UI;

/// <summary>
/// Pure zero-copyright procedural vector icon painter for Android outer fullscreen HD HUD controls (#707).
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
        Color glyphColor = !enabled
            ? GlyphDisabledColor
            : pressed ? GlyphPressedColor : GlyphNormalColor;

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

    private static Vector2 Polar(Vector2 center, float radius, float angleRad) =>
        new(center.X + MathF.Cos(angleRad) * radius, center.Y + MathF.Sin(angleRad) * radius);
}
