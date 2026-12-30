using System;
using Godot;
using Pal.Core.Events;

namespace Pal.Game.UI;

/// <summary>Procedural pure-graphic outer HUD icon kinds rendered by <see cref="PalMobileOuterIconPainter"/>.</summary>
public enum MobileOuterGlyphKind
{
    Gear,
    ScrollBag,
    BackArrow,
    Skip,
    SpeechBubble,
    OpenChest,
    InvestigateGlass,
}

/// <summary>Computed circular backdrop geometry and border stroke metrics for a physical slot.</summary>
public readonly record struct MobileOuterButtonBackdropMetrics(
    float Radius,
    float StrokeWidth,
    float InnerRimRadius);

/// <summary>
/// Computed radial extent, visual bounds, and primary feature thickness
/// (primary stroke width for stroked icons, or primary structural feature thickness for filled icons)
/// for an outer procedural glyph.
/// </summary>
public readonly record struct MobileOuterGlyphMetrics(
    float MaxRadialExtent,
    float BoundsWidth,
    float BoundsHeight,
    float PrimaryFeatureThickness);

/// <summary>
/// Pure zero-copyright procedural vector icon painter for Android outer fullscreen HD HUD controls (#707, #709, #721).
/// Uses only Godot <see cref="CanvasItem"/> geometric primitives (zero system fonts, ADR-0015 / BannedSymbols compliant).
/// </summary>
public static class PalMobileOuterIconPainter
{
    private const int CircleSegments = 48;
    private const int HubCircleSegments = 32;
    private const int BackArrowArcSegments = 24;
    private const int GearToothCount = 8;
    private const float OpenChestLidTopWidthFactor = 0.86f;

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

    /// <summary>Computes the circular backdrop radius, adaptive border stroke width, and usable inner rim radius.</summary>
    public static MobileOuterButtonBackdropMetrics ComputeBackdropMetrics(Rect2 slot)
    {
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return default;

        float radius = MathF.Min(slot.Size.X, slot.Size.Y) * 0.46f;
        float strokeWidth = MathF.Max(1.5f, radius * 0.072f);
        float innerRimRadius = MathF.Max(0f, radius - strokeWidth * 0.5f);
        return new MobileOuterButtonBackdropMetrics(radius, strokeWidth, innerRimRadius);
    }

    /// <summary>Computes the exact drawn radial extent, bounding span, and primary feature thickness for a glyph in <paramref name="slot"/>.</summary>
    public static MobileOuterGlyphMetrics ComputeGlyphMetrics(MobileOuterGlyphKind kind, Rect2 slot)
    {
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return default;

        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        return kind switch
        {
            MobileOuterGlyphKind.Gear => ComputeGearGeometry(s).ToMetrics(),
            MobileOuterGlyphKind.ScrollBag => ComputeScrollBagGeometry(s).ToMetrics(),
            MobileOuterGlyphKind.BackArrow => ComputeBackArrowGeometry(s).ToMetrics(),
            MobileOuterGlyphKind.Skip => ComputeSkipGeometry(s).ToMetrics(),
            MobileOuterGlyphKind.SpeechBubble => ComputeSpeechBubbleGeometry(s).ToMetrics(),
            MobileOuterGlyphKind.OpenChest => ComputeOpenChestGeometry(s).ToMetrics(),
            MobileOuterGlyphKind.InvestigateGlass => ComputeInvestigateGlassGeometry(s).ToMetrics(),
            _ => default,
        };
    }

    /// <summary>Draws a clean circular translucent HD button badge inside <paramref name="slot"/>.</summary>
    public static void DrawCircularButtonBackdrop(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (slot.Size.X <= 0f || slot.Size.Y <= 0f)
            return;

        Vector2 center = slot.GetCenter();
        MobileOuterButtonBackdropMetrics metrics = ComputeBackdropMetrics(slot);

        Color fill = !enabled
            ? BackdropDisabledFill
            : pressed ? BackdropPressedFill : BackdropNormalFill;
        Color border = !enabled
            ? BorderDisabledColor
            : pressed ? BorderPressedColor : BorderNormalColor;

        canvas.DrawCircle(center, metrics.Radius, fill);
        canvas.DrawArc(center, metrics.Radius, 0f, MathF.Tau, CircleSegments, border, metrics.StrokeWidth, antialiased: true);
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
        GearGeometry g = ComputeGearGeometry(iconScale);

        const float halfBaseAngle = 0.20f;
        const float halfTipAngle = 0.13f;

        // 8 radial trapezoidal gear teeth
        for (int i = 0; i < GearToothCount; i++)
        {
            float angle = i * (MathF.Tau / GearToothCount);
            Vector2[] tooth =
            [
                Polar(center, g.InnerToothRadius, angle - halfBaseAngle),
                Polar(center, g.OuterToothRadius, angle - halfTipAngle),
                Polar(center, g.OuterToothRadius, angle + halfTipAngle),
                Polar(center, g.InnerToothRadius, angle + halfBaseAngle),
            ];
            canvas.DrawColoredPolygon(tooth, glyphColor);
        }

        // Main gear ring
        canvas.DrawArc(center, g.BodyRadius, 0f, MathF.Tau, CircleSegments, glyphColor, g.BodyStroke, antialiased: true);

        // Subtle inner axle ring accent
        canvas.DrawArc(center, g.HubRadius, 0f, MathF.Tau, HubCircleSegments, glyphColor, g.HubStroke, antialiased: true);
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
        ScrollBagGeometry g = ComputeScrollBagGeometry(s);

        // Parchment scroll body
        var bodyRect = new Rect2(c.X - g.BodyHalfW, c.Y - g.BodyHalfH, g.BodyHalfW * 2f, g.BodyHalfH * 2f);
        canvas.DrawRect(bodyRect, glyph, filled: false, width: g.Stroke);

        // Top and bottom rolled scroll rods extending slightly past the parchment
        var topRod = new Rect2(c.X - g.RodHalfW, c.Y - g.BodyHalfH - g.RodH * 0.5f, g.RodHalfW * 2f, g.RodH);
        var bottomRod = new Rect2(c.X - g.RodHalfW, c.Y + g.BodyHalfH - g.RodH * 0.5f, g.RodHalfW * 2f, g.RodH);
        canvas.DrawRect(topRod, glyph, filled: true);
        canvas.DrawRect(bottomRod, glyph, filled: true);

        // Three crisp horizontal menu/text bars inside the scroll
        float lineLeft = c.X - g.BodyHalfW * 0.58f;
        float lineRight = c.X + g.BodyHalfW * 0.58f;
        canvas.DrawLine(new Vector2(lineLeft, c.Y - g.LineOffsetY), new Vector2(lineRight, c.Y - g.LineOffsetY), glyph, g.LineStroke, antialiased: true);
        canvas.DrawLine(new Vector2(lineLeft, c.Y), new Vector2(lineRight, c.Y), glyph, g.LineStroke, antialiased: true);
        canvas.DrawLine(new Vector2(lineLeft, c.Y + g.LineOffsetY), new Vector2(c.X + g.BodyHalfW * 0.25f, c.Y + g.LineOffsetY), glyph, g.LineStroke, antialiased: true);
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
        BackArrowGeometry g = ComputeBackArrowGeometry(s);

        var arcCenter = new Vector2(c.X + g.ArcOffsetX, c.Y + g.ArcOffsetY);
        float topY = c.Y + g.TopOffsetY;
        float bottomY = c.Y + g.BottomOffsetY;
        float shaftLeftX = c.X + g.ShaftLeftOffsetX;

        // Bottom horizontal entry stem
        canvas.DrawLine(
            new Vector2(c.X + g.StemLeftOffsetX, bottomY),
            new Vector2(arcCenter.X, bottomY),
            glyph, g.Stroke, antialiased: true);

        // Right semicircle curve (from +90 deg down to -90 deg up)
        canvas.DrawArc(arcCenter, g.ArcRadius, -MathF.PI * 0.5f, MathF.PI * 0.5f, BackArrowArcSegments, glyph, g.Stroke, antialiased: true);

        // Top horizontal shaft pointing left
        canvas.DrawLine(
            new Vector2(arcCenter.X, topY),
            new Vector2(shaftLeftX, topY),
            glyph, g.Stroke, antialiased: true);

        // Left-pointing triangular arrowhead
        float tipX = c.X + g.TipOffsetX;
        float headBaseX = c.X + g.HeadBaseOffsetX;
        Vector2[] arrowHead =
        [
            new(tipX, topY),
            new(headBaseX, topY - g.HeadHalfH),
            new(headBaseX, topY + g.HeadHalfH),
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
        SkipGeometry g = ComputeSkipGeometry(s);

        float firstLeft = c.X + g.FirstLeftOffsetX;
        float secondLeft = c.X + g.SecondLeftOffsetX;

        Vector2[] leftTri =
        [
            new(firstLeft, c.Y - g.TriHalfH),
            new(firstLeft + g.TriW, c.Y),
            new(firstLeft, c.Y + g.TriHalfH),
        ];
        canvas.DrawColoredPolygon(leftTri, glyph);

        Vector2[] rightTri =
        [
            new(secondLeft, c.Y - g.TriHalfH),
            new(secondLeft + g.TriW, c.Y),
            new(secondLeft, c.Y + g.TriHalfH),
        ];
        canvas.DrawColoredPolygon(rightTri, glyph);

        // Vertical stop bar on the right
        canvas.DrawRect(new Rect2(c.X + g.BarOffsetX, c.Y - g.TriHalfH, g.BarW, g.TriHalfH * 2f), glyph, filled: true);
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
        SpeechBubbleGeometry g = ComputeSpeechBubbleGeometry(s);

        // Main speech bubble body (rounded pill built from center rect + left/right caps)
        float bubbleY = c.Y + g.BubbleOffsetY;
        canvas.DrawCircle(new Vector2(c.X - g.HalfSpan, bubbleY), g.CapR, glyph);
        canvas.DrawCircle(new Vector2(c.X + g.HalfSpan, bubbleY), g.CapR, glyph);
        canvas.DrawRect(new Rect2(c.X - g.HalfSpan, bubbleY - g.CapR, g.HalfSpan * 2f, g.CapR * 2f), glyph, filled: true);

        // Speech tail pointing down-left
        Vector2[] tail =
        [
            new(c.X + g.TailLeftOffsetX, bubbleY + g.CapR * 0.72f),
            new(c.X + g.TailTipOffsetX, c.Y + g.TailTipOffsetY),
            new(c.X + g.TailRightOffsetX, bubbleY + g.CapR * 0.82f),
        ];
        canvas.DrawColoredPolygon(tail, glyph);

        // 3 ellipsis dots inside the speech bubble
        canvas.DrawCircle(new Vector2(c.X - g.DotSpacing, bubbleY), g.DotR, dotColor);
        canvas.DrawCircle(new Vector2(c.X, bubbleY), g.DotR, dotColor);
        canvas.DrawCircle(new Vector2(c.X + g.DotSpacing, bubbleY), g.DotR, dotColor);
    }

    private static void DrawOpenChestIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        Vector2 c = slot.GetCenter();
        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyph = ResolveGlyphColor(pressed, enabled);
        Color accent = pressed ? GlyphAccentPressedColor : GlyphAccentNormalColor;
        OpenChestGeometry g = ComputeOpenChestGeometry(s);

        float topY = c.Y + g.TopOffsetY;
        float seamY = c.Y + g.SeamOffsetY;
        float bottomY = c.Y + g.BottomOffsetY;

        // Upper lid (filled trapezoid)
        Vector2[] lid =
        [
            new(c.X - g.HalfW * OpenChestLidTopWidthFactor, topY),
            new(c.X + g.HalfW * OpenChestLidTopWidthFactor, topY),
            new(c.X + g.HalfW, seamY - g.Stroke * 0.35f),
            new(c.X - g.HalfW, seamY - g.Stroke * 0.35f),
        ];
        canvas.DrawColoredPolygon(lid, glyph);

        // Lower box
        canvas.DrawRect(new Rect2(c.X - g.HalfW, seamY + g.Stroke * 0.35f, g.HalfW * 2f, bottomY - seamY - g.Stroke * 0.35f), glyph, filled: false, width: g.Stroke);

        // Center lock clasp spanning the lid seam
        canvas.DrawRect(new Rect2(c.X - g.ClaspW * 0.5f, seamY - g.ClaspH * 0.45f, g.ClaspW, g.ClaspH), glyph, filled: true);
        canvas.DrawCircle(new Vector2(c.X, seamY + g.ClaspH * 0.08f), g.KeyholeR, accent);
    }

    private static void DrawInvestigateGlassIcon(CanvasItem canvas, Rect2 slot, bool pressed, bool enabled)
    {
        Vector2 c = slot.GetCenter();
        float s = MathF.Min(slot.Size.X, slot.Size.Y) * 0.5f;
        Color glyph = ResolveGlyphColor(pressed, enabled);
        InvestigateGlassGeometry g = ComputeInvestigateGlassGeometry(s);

        // Magnifying glass lens centered slightly upper-left
        var lensCenter = new Vector2(c.X + g.LensOffset, c.Y + g.LensOffset);
        canvas.DrawArc(lensCenter, g.LensR, 0f, MathF.Tau, CircleSegments, glyph, g.Stroke, antialiased: true);

        // Diagonal handle extending down-right
        Vector2 handleStart = lensCenter + new Vector2(g.LensR * 0.72f, g.LensR * 0.72f);
        Vector2 handleEnd = c + new Vector2(g.HandleEndOffset, g.HandleEndOffset);
        canvas.DrawLine(handleStart, handleEnd, glyph, g.HandleStroke, antialiased: true);
        canvas.DrawCircle(handleEnd, g.HandleCapR, glyph);
    }

    private static GearGeometry ComputeGearGeometry(float s)
    {
        float bodyRadius = s * 0.48f;
        float bodyStroke = MathF.Max(2.0f, s * 0.165f);
        float innerToothRadius = bodyRadius + bodyStroke * 0.25f;
        float outerToothRadius = s * 0.75f;
        float hubRadius = s * 0.20f;
        float hubStroke = MathF.Max(1.4f, s * 0.068f);
        return new GearGeometry(bodyRadius, bodyStroke, innerToothRadius, outerToothRadius, hubRadius, hubStroke);
    }

    private static ScrollBagGeometry ComputeScrollBagGeometry(float s)
    {
        float stroke = MathF.Max(1.8f, s * 0.125f);
        float bodyHalfW = s * 0.44f;
        float bodyHalfH = s * 0.44f;
        float rodHalfW = s * 0.56f;
        float rodH = MathF.Max(2.8f, s * 0.18f);
        float lineStroke = MathF.Max(1.6f, s * 0.098f);
        float lineOffsetY = s * 0.18f;
        return new ScrollBagGeometry(stroke, bodyHalfW, bodyHalfH, rodHalfW, rodH, lineStroke, lineOffsetY);
    }

    private static BackArrowGeometry ComputeBackArrowGeometry(float s)
    {
        float stroke = MathF.Max(2.2f, s * 0.165f);
        float arcRadius = s * 0.32f;
        float arcOffsetX = s * 0.26f;
        float arcOffsetY = s * 0.13f;
        float topOffsetY = arcOffsetY - arcRadius;
        float bottomOffsetY = arcOffsetY + arcRadius;
        float stemLeftOffsetX = -s * 0.40f;
        float shaftLeftOffsetX = -s * 0.30f;
        float tipOffsetX = -s * 0.69f;
        float headBaseOffsetX = shaftLeftOffsetX + s * 0.06f;
        float headHalfH = s * 0.30f;
        return new BackArrowGeometry(
            stroke,
            arcRadius,
            arcOffsetX,
            arcOffsetY,
            topOffsetY,
            bottomOffsetY,
            stemLeftOffsetX,
            shaftLeftOffsetX,
            tipOffsetX,
            headBaseOffsetX,
            headHalfH);
    }

    private static SkipGeometry ComputeSkipGeometry(float s)
    {
        float triHalfH = s * 0.44f;
        float triW = s * 0.46f;
        float firstLeftOffsetX = -s * 0.59f;
        float secondLeftOffsetX = -s * 0.12f;
        float barW = MathF.Max(2.5f, s * 0.165f);
        float barOffsetX = s * 0.42f;
        return new SkipGeometry(triHalfH, triW, firstLeftOffsetX, secondLeftOffsetX, barW, barOffsetX);
    }

    private static SpeechBubbleGeometry ComputeSpeechBubbleGeometry(float s)
    {
        float bubbleOffsetY = -s * 0.09f;
        float capR = s * 0.37f;
        float halfSpan = s * 0.27f;
        float tailLeftOffsetX = -s * 0.31f;
        float tailTipOffsetX = -s * 0.46f;
        float tailTipOffsetY = s * 0.56f;
        float tailRightOffsetX = -s * 0.03f;
        float dotR = MathF.Max(1.6f, s * 0.095f);
        float dotSpacing = s * 0.27f;
        return new SpeechBubbleGeometry(
            bubbleOffsetY,
            capR,
            halfSpan,
            tailLeftOffsetX,
            tailTipOffsetX,
            tailTipOffsetY,
            tailRightOffsetX,
            dotR,
            dotSpacing);
    }

    private static OpenChestGeometry ComputeOpenChestGeometry(float s)
    {
        float stroke = MathF.Max(1.8f, s * 0.125f);
        float halfW = s * 0.51f;
        float topOffsetY = -s * 0.40f;
        float seamOffsetY = -s * 0.05f;
        float bottomOffsetY = s * 0.43f;
        float claspW = s * 0.26f;
        float claspH = s * 0.28f;
        float keyholeR = MathF.Max(1.4f, s * 0.068f);
        return new OpenChestGeometry(stroke, halfW, topOffsetY, seamOffsetY, bottomOffsetY, claspW, claspH, keyholeR);
    }

    private static InvestigateGlassGeometry ComputeInvestigateGlassGeometry(float s)
    {
        float stroke = MathF.Max(2.2f, s * 0.155f);
        float lensOffset = -s * 0.15f;
        float lensR = s * 0.43f;
        float handleEndOffset = s * 0.46f;
        float handleStroke = stroke * 1.25f;
        float handleCapR = stroke * 0.625f;
        return new InvestigateGlassGeometry(stroke, lensOffset, lensR, handleEndOffset, handleStroke, handleCapR);
    }

    private readonly record struct GearGeometry(
        float BodyRadius,
        float BodyStroke,
        float InnerToothRadius,
        float OuterToothRadius,
        float HubRadius,
        float HubStroke)
    {
        public MobileOuterGlyphMetrics ToMetrics() =>
            new(OuterToothRadius, OuterToothRadius * 2f, OuterToothRadius * 2f, BodyStroke);
    }

    private readonly record struct ScrollBagGeometry(
        float Stroke,
        float BodyHalfW,
        float BodyHalfH,
        float RodHalfW,
        float RodH,
        float LineStroke,
        float LineOffsetY)
    {
        public MobileOuterGlyphMetrics ToMetrics()
        {
            float outerHalfX = MathF.Max(RodHalfW, BodyHalfW + Stroke * 0.5f);
            float outerHalfY = BodyHalfH + RodH * 0.5f;
            float maxRadial = Hypot(outerHalfX, outerHalfY);
            return new MobileOuterGlyphMetrics(maxRadial, outerHalfX * 2f, outerHalfY * 2f, Stroke);
        }
    }

    private readonly record struct BackArrowGeometry(
        float Stroke,
        float ArcRadius,
        float ArcOffsetX,
        float ArcOffsetY,
        float TopOffsetY,
        float BottomOffsetY,
        float StemLeftOffsetX,
        float ShaftLeftOffsetX,
        float TipOffsetX,
        float HeadBaseOffsetX,
        float HeadHalfH)
    {
        public MobileOuterGlyphMetrics ToMetrics()
        {
            float halfStroke = Stroke * 0.5f;
            float arcMaxRadial = Hypot(ArcOffsetX, ArcOffsetY) + ArcRadius + halfStroke;
            float stemRadial = Hypot(StemLeftOffsetX, BottomOffsetY + halfStroke);
            float tipRadial = Hypot(TipOffsetX, TopOffsetY);
            float headTopRadial = Hypot(HeadBaseOffsetX, TopOffsetY - HeadHalfH);
            float headBottomRadial = Hypot(HeadBaseOffsetX, TopOffsetY + HeadHalfH);
            float maxRadial = MathF.Max(
                MathF.Max(arcMaxRadial, stemRadial),
                MathF.Max(tipRadial, MathF.Max(headTopRadial, headBottomRadial)));
            float width = (ArcOffsetX + ArcRadius + halfStroke) - TipOffsetX;
            float height = (BottomOffsetY + halfStroke) - (TopOffsetY - HeadHalfH);
            return new MobileOuterGlyphMetrics(maxRadial, width, height, Stroke);
        }
    }

    private readonly record struct SkipGeometry(
        float TriHalfH,
        float TriW,
        float FirstLeftOffsetX,
        float SecondLeftOffsetX,
        float BarW,
        float BarOffsetX)
    {
        public MobileOuterGlyphMetrics ToMetrics()
        {
            float barRight = BarOffsetX + BarW;
            float leftCorner = Hypot(FirstLeftOffsetX, TriHalfH);
            float rightCorner = Hypot(barRight, TriHalfH);
            return new MobileOuterGlyphMetrics(
                MathF.Max(leftCorner, rightCorner),
                barRight - FirstLeftOffsetX,
                TriHalfH * 2f,
                BarW);
        }
    }

    private readonly record struct SpeechBubbleGeometry(
        float BubbleOffsetY,
        float CapR,
        float HalfSpan,
        float TailLeftOffsetX,
        float TailTipOffsetX,
        float TailTipOffsetY,
        float TailRightOffsetX,
        float DotR,
        float DotSpacing)
    {
        public MobileOuterGlyphMetrics ToMetrics()
        {
            float pillOuter = Hypot(HalfSpan, BubbleOffsetY) + CapR;
            float tailTip = Hypot(TailTipOffsetX, TailTipOffsetY);
            return new MobileOuterGlyphMetrics(
                MathF.Max(pillOuter, tailTip),
                (HalfSpan + CapR) * 2f,
                TailTipOffsetY - (BubbleOffsetY - CapR),
                DotR * 2f);
        }
    }

    private readonly record struct OpenChestGeometry(
        float Stroke,
        float HalfW,
        float TopOffsetY,
        float SeamOffsetY,
        float BottomOffsetY,
        float ClaspW,
        float ClaspH,
        float KeyholeR)
    {
        public MobileOuterGlyphMetrics ToMetrics()
        {
            float halfStroke = Stroke * 0.5f;
            float lidCorner = Hypot(HalfW * OpenChestLidTopWidthFactor, TopOffsetY);
            float boxOuterHalfW = HalfW + halfStroke;
            float boxOuterBottom = BottomOffsetY + halfStroke;
            float boxCorner = Hypot(boxOuterHalfW, boxOuterBottom);
            return new MobileOuterGlyphMetrics(
                MathF.Max(lidCorner, boxCorner),
                boxOuterHalfW * 2f,
                boxOuterBottom - TopOffsetY,
                Stroke);
        }
    }

    private readonly record struct InvestigateGlassGeometry(
        float Stroke,
        float LensOffset,
        float LensR,
        float HandleEndOffset,
        float HandleStroke,
        float HandleCapR)
    {
        public MobileOuterGlyphMetrics ToMetrics()
        {
            float halfStroke = Stroke * 0.5f;
            float lensOuter = Hypot(LensOffset, LensOffset) + LensR + halfStroke;
            float handleOuter = Hypot(HandleEndOffset, HandleEndOffset) + HandleCapR;
            float minCoord = LensOffset - LensR - halfStroke;
            float maxCoord = HandleEndOffset + HandleCapR;
            float span = maxCoord - minCoord;
            return new MobileOuterGlyphMetrics(MathF.Max(lensOuter, handleOuter), span, span, Stroke);
        }
    }

    private static float Hypot(float x, float y) =>
        MathF.Sqrt(x * x + y * y);

    private static Color ResolveGlyphColor(bool pressed, bool enabled) =>
        !enabled
            ? GlyphDisabledColor
            : pressed ? GlyphPressedColor : GlyphNormalColor;

    private static Vector2 Polar(Vector2 center, float radius, float angleRad) =>
        new(center.X + MathF.Cos(angleRad) * radius, center.Y + MathF.Sin(angleRad) * radius);
}
