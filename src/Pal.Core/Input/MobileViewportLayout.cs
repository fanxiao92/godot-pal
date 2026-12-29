using System;
using Pal.Core.Settings;

namespace Pal.Core.Input;

/// <summary>Engine-agnostic floating-point rectangle used by the fullscreen mobile layout calculator.</summary>
public readonly record struct LayoutRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public float CenterX => X + Width * 0.5f;
    public float CenterY => Y + Height * 0.5f;
    public bool IsEmpty => Width <= 0f || Height <= 0f;

    public bool Contains(float x, float y) =>
        !IsEmpty && x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>Engine-agnostic 2D point used by bidirectional screen/canvas coordinate mapping.</summary>
public readonly record struct LayoutPoint(float X, float Y);

/// <summary>System display safe area in physical screen pixels (mirrors Godot <c>DisplayServer.GetDisplaySafeArea()</c>).</summary>
public readonly record struct MobileSafeArea(int X, int Y, int Width, int Height);

/// <summary>Computed left safe-area virtual joystick geometry in outer screen pixel coordinates.</summary>
public readonly record struct MobileJoystickRegion(
    LayoutRect Zone,
    LayoutPoint DefaultCenter,
    float OuterRadius,
    float KnobRadius,
    float DeadzoneRadius);

/// <summary>Immutable result of fullscreen mobile viewport layout calculation (#705).</summary>
public readonly record struct MobileViewportLayoutResult(
    int ScreenWidth,
    int ScreenHeight,
    LayoutRect SafeArea,
    MobileScaleMode ScaleMode,
    float Scale,
    LayoutRect GameRect,
    float LeftPillarboxWidth,
    float RightPillarboxWidth,
    bool HasSidePillarbox,
    MobileJoystickRegion LeftJoystick,
    LayoutRect SettingsGearSlot,
    LayoutRect ContextActionSlot,
    LayoutRect InteractActionSlot)
{
    public const int LogicalWidth = MobileViewportLayout.LogicalWidth;
    public const int LogicalHeight = MobileViewportLayout.LogicalHeight;

    /// <summary>True when <paramref name="screenX"/>, <paramref name="screenY"/> falls inside the centered 16:10 game canvas.</summary>
    public bool IsInsideGameRect(float screenX, float screenY) =>
        GameRect.Contains(screenX, screenY);

    /// <summary>
    /// Maps outer screen coordinates to 320x200 logical game canvas coordinates when inside <see cref="GameRect"/>.
    /// Returns <see langword="false"/> for letterbox/pillarbox out-of-bounds points so taps in black bars never penetrate the game canvas.
    /// </summary>
    public bool TryMapScreenToGameCanvas(float screenX, float screenY, out LayoutPoint canvasPoint)
    {
        if (!GameRect.Contains(screenX, screenY))
        {
            canvasPoint = default;
            return false;
        }

        canvasPoint = MapScreenToGameCanvasUnclamped(screenX, screenY);
        return true;
    }

    /// <summary>
    /// Linear affine mapping from outer screen coordinates to 320x200 logical canvas coordinates without bounds rejection.
    /// Useful for fullscreen modal backdrop taps and active finger drags leaving the game rect.
    /// </summary>
    public LayoutPoint MapScreenToGameCanvasUnclamped(float screenX, float screenY)
    {
        if (GameRect.IsEmpty)
            return default;

        float cx = (screenX - GameRect.X) * LogicalWidth / GameRect.Width;
        float cy = (screenY - GameRect.Y) * LogicalHeight / GameRect.Height;
        return new LayoutPoint(cx, cy);
    }

    /// <summary>Maps 320x200 logical game canvas coordinates to outer physical screen coordinates.</summary>
    public LayoutPoint MapGameCanvasToScreen(float canvasX, float canvasY)
    {
        float sx = GameRect.X + canvasX * GameRect.Width / LogicalWidth;
        float sy = GameRect.Y + canvasY * GameRect.Height / LogicalHeight;
        return new LayoutPoint(sx, sy);
    }
}

/// <summary>
/// Pure .NET fullscreen safe-area layout calculator and bidirectional coordinate mapper for Android dual-layer display (#705).
/// Computes the centered 16:10 (320x200) game display rectangle, left safe-area joystick region, and right safe-area HD icon slots
/// across ultrawide cutout phones (e.g. 19.5:9) and non-pillarbox tablets (16:10 / 4:3) in both Fractional and Integer scale modes.
/// </summary>
public static class MobileViewportLayout
{
    public const int LogicalWidth = 320;
    public const int LogicalHeight = 200;

    /// <summary>Android baseline density (mdpi = 160 dpi, where 1 dp = 1 physical pixel).</summary>
    public const float BaselineDpi = 160f;

    /// <summary>Fallback screen DPI used when platform DPI is omitted, non-positive, or non-finite.</summary>
    public const float DefaultDpi = 360f;

    /// <summary>Lower bound for positive screen DPI clamping.</summary>
    public const float MinClampedDpi = 120f;

    /// <summary>Upper bound for positive screen DPI clamping.</summary>
    public const float MaxClampedDpi = 720f;

    private const float TargetButtonDp = 54f;
    private const float TargetJoystickOuterRadiusDp = 72f;
    private const float MaxButtonShortSideRatio = 0.16f;
    private const float MinScaledButtonShortSideRatio = 0.12f;
    private const float MaxScaledButtonShortSideRatio = 0.21f;
    private const float MaxJoystickRadiusShortSideRatio = 0.17f;
    private const float MinScaledJoystickRadiusShortSideRatio = 0.13f;
    private const float MaxScaledJoystickRadiusShortSideRatio = 0.225f;

    private const float MinButtonSizePx = 36f;
    private const float MinFallbackButtonSizePx = 16f;
    private const float MinJoystickOuterRadiusPx = 28f;
    private const float MinFallbackJoystickRadiusPx = 16f;
    private const float MinJoystickPillarboxPaddingPx = 8f;
    private const float MinJoystickRightHudGapPx = 8f;
    private const float KnobRadiusRatio = 0.36f;
    private const float MinKnobRadiusPx = 10f;
    private const float DeadzoneRadiusRatio = 0.27f;
    private const float MinDeadzoneRadiusPx = 8f;

    public static MobileViewportLayoutResult Compute(
        int screenWidth,
        int screenHeight,
        MobileSafeArea? safeArea,
        MobileScaleMode scaleMode,
        float? dpi = null,
        int hudScalePercent = MobileSettings.DefaultTouchHudScalePercent)
    {
        int clampedW = Math.Max(1, screenWidth);
        int clampedH = Math.Max(1, screenHeight);
        LayoutRect safe = NormalizeSafeArea(clampedW, clampedH, safeArea);
        float effectiveDpi = ResolveEffectiveDpi(dpi);
        float dpScale = effectiveDpi / BaselineDpi;
        float hudScale = MobileSettings.NormalizeTouchHudScalePercent(hudScalePercent) / 100f;
        float safeShortSide = MathF.Min(safe.Width, safe.Height);

        float rawScale = MathF.Min(clampedW / (float)LogicalWidth, clampedH / (float)LogicalHeight);
        float scale = scaleMode == MobileScaleMode.Integer && rawScale >= 1f
            ? MathF.Floor(rawScale)
            : rawScale;

        float gameW = LogicalWidth * scale;
        float gameH = LogicalHeight * scale;
        float gameX = scaleMode == MobileScaleMode.Integer
            ? MathF.Floor((clampedW - gameW) * 0.5f)
            : (clampedW - gameW) * 0.5f;
        float gameY = scaleMode == MobileScaleMode.Integer
            ? MathF.Floor((clampedH - gameH) * 0.5f)
            : (clampedH - gameH) * 0.5f;

        var gameRect = new LayoutRect(gameX, gameY, gameW, gameH);
        float leftPillar = MathF.Max(0f, gameRect.X);
        float rightPillar = MathF.Max(0f, clampedW - gameRect.Right);
        bool hasSidePillarbox = leftPillar > 0.5f || rightPillar > 0.5f;

        float edgeMargin = MathF.Max(8f, MathF.Round(safe.Height * 0.025f));

        // Right safe-area icon slots (top: ⚙ gear, below: context icon 📜/↩/⏭, bottom: dynamic interact icon)
        float effectiveMaxButtonShortSideRatio = Math.Clamp(
            MaxButtonShortSideRatio * hudScale,
            MinScaledButtonShortSideRatio,
            MaxScaledButtonShortSideRatio);
        float targetBtnSize = MathF.Round(TargetButtonDp * dpScale * hudScale);
        float maxBtnByShortSide = MathF.Floor(safeShortSide * effectiveMaxButtonShortSideRatio);
        float desiredBtnSize = MathF.Max(MinButtonSizePx, MathF.Min(targetBtnSize, maxBtnByShortSide));
        float slotGap = MathF.Max(8f, MathF.Round(desiredBtnSize * 0.18f));
        float maxBtnByHeight = (safe.Height - edgeMargin * 2f - slotGap * 2f) / 3f;
        float btnSize = MathF.Max(MinFallbackButtonSizePx, MathF.Min(desiredBtnSize, MathF.Floor(maxBtnByHeight)));
        slotGap = MathF.Max(4f, MathF.Min(slotGap, MathF.Floor((safe.Height - edgeMargin * 2f - btnSize * 3f) * 0.5f)));

        // Battle HUD reserves top-right logical region x in [295, 320], y in [0, 24]
        // (strictly right of PartyCard[2] ending at x=294 and above DrawerBounds y=24 / DrawerBackRect y=25).
        const float battleSafeGearMinLogicalX = 295f;
        const float battleSafeGearMaxLogicalBottom = 24f;

        float rightPillarUsable = MathF.Max(0f, safe.Right - gameRect.Right);
        float maxPillarGearSize = MathF.Floor(rightPillarUsable - 4f);
        float btnX;
        LayoutRect settingsGearSlot;
        if (rightPillarUsable >= btnSize + 4f)
        {
            float usableMargin = MathF.Min(edgeMargin, (rightPillarUsable - btnSize) * 0.5f);
            btnX = gameRect.Right + usableMargin + (rightPillarUsable - usableMargin * 2f - btnSize) * 0.5f;
            settingsGearSlot = new LayoutRect(btnX, safe.Y + edgeMargin, btnSize, btnSize);
        }
        else
        {
            btnX = MathF.Max(safe.X, safe.Right - edgeMargin - btnSize);

            float minGearX = MathF.Max(safe.X, gameRect.X + battleSafeGearMinLogicalX * scale);
            float maxGearRight = safe.Right;
            float minGearY = safe.Y;
            float maxGearBottom = MathF.Min(safe.Bottom, gameRect.Y + battleSafeGearMaxLogicalBottom * scale);
            float availW = maxGearRight - minGearX;
            float availH = maxGearBottom - minGearY;
            bool hasBattleCorner = availW >= MinFallbackButtonSizePx && availH >= MinFallbackButtonSizePx;
            float gearPad = hasBattleCorner
                ? MathF.Min(edgeMargin, MathF.Floor(MathF.Min(availW, availH) * 0.08f))
                : 0f;
            float maxCornerGearSize = hasBattleCorner
                ? MathF.Floor(MathF.Min(availW - gearPad, availH - gearPad))
                : 0f;

            if (maxPillarGearSize >= MinFallbackButtonSizePx && maxPillarGearSize >= maxCornerGearSize)
            {
                float gearSize = MathF.Min(btnSize, maxPillarGearSize);
                float usableMargin = MathF.Min(edgeMargin, (rightPillarUsable - gearSize) * 0.5f);
                float gearX = gameRect.Right + usableMargin + (rightPillarUsable - usableMargin * 2f - gearSize) * 0.5f;
                settingsGearSlot = new LayoutRect(gearX, safe.Y + edgeMargin, gearSize, gearSize);
            }
            else if (hasBattleCorner)
            {
                float gearSize = MathF.Max(MinFallbackButtonSizePx, MathF.Min(btnSize, maxCornerGearSize));
                float gearX = MathF.Max(minGearX, maxGearRight - gearPad - gearSize);
                float gearY = MathF.Min(minGearY + gearPad, maxGearBottom - gearSize);
                settingsGearSlot = new LayoutRect(gearX, gearY, gearSize, gearSize);
            }
            else
            {
                settingsGearSlot = new LayoutRect(btnX, safe.Y + edgeMargin, btnSize, btnSize);
            }
        }

        var contextActionSlot = new LayoutRect(btnX, settingsGearSlot.Bottom + slotGap, btnSize, btnSize);
        float interactY = MathF.Max(contextActionSlot.Bottom + slotGap, safe.Bottom - edgeMargin - btnSize);
        var interactActionSlot = new LayoutRect(btnX, interactY, btnSize, btnSize);

        // Left safe-area joystick region
        float effectiveMaxJoystickRadiusShortSideRatio = Math.Clamp(
            MaxJoystickRadiusShortSideRatio * hudScale,
            MinScaledJoystickRadiusShortSideRatio,
            MaxScaledJoystickRadiusShortSideRatio);
        float targetOuterRadius = MathF.Round(TargetJoystickOuterRadiusDp * dpScale * hudScale);
        float maxRadiusByShortSide = MathF.Floor(safeShortSide * effectiveMaxJoystickRadiusShortSideRatio);
        float desiredOuterRadius = MathF.Max(MinJoystickOuterRadiusPx, MathF.Min(targetOuterRadius, maxRadiusByShortSide));
        float maxRadiusByHeight = MathF.Min(
            safe.Height * 0.5f,
            MathF.Max(MinFallbackJoystickRadiusPx, (safe.Height - edgeMargin * 2f) * 0.5f));
        desiredOuterRadius = MathF.Min(desiredOuterRadius, maxRadiusByHeight);

        float rightHudLeft = MathF.Min(
            settingsGearSlot.X,
            MathF.Min(contextActionSlot.X, interactActionSlot.X));
        MobileJoystickRegion joystickRegion = PlaceLeftJoystick(
            safe,
            gameRect,
            edgeMargin,
            desiredOuterRadius,
            rightHudLeft);

        return new MobileViewportLayoutResult(
            ScreenWidth: clampedW,
            ScreenHeight: clampedH,
            SafeArea: safe,
            ScaleMode: scaleMode,
            Scale: scale,
            GameRect: gameRect,
            LeftPillarboxWidth: leftPillar,
            RightPillarboxWidth: rightPillar,
            HasSidePillarbox: hasSidePillarbox,
            LeftJoystick: joystickRegion,
            SettingsGearSlot: settingsGearSlot,
            ContextActionSlot: contextActionSlot,
            InteractActionSlot: interactActionSlot);
    }

    private static float ResolveEffectiveDpi(float? dpi)
    {
        if (dpi is not { } rawDpi || !float.IsFinite(rawDpi) || rawDpi <= 0f)
            return DefaultDpi;

        return Math.Clamp(rawDpi, MinClampedDpi, MaxClampedDpi);
    }

    private static MobileJoystickRegion PlaceLeftJoystick(
        LayoutRect safe,
        LayoutRect gameRect,
        float edgeMargin,
        float desiredOuterRadius,
        float rightHudLeft)
    {
        float leftPillarUsable = MathF.Max(0f, gameRect.X - safe.X);
        float hudClearance = MathF.Min(edgeMargin, MinJoystickRightHudGapPx);
        float maxRightX = MathF.Min(safe.Right, MathF.Max(safe.X, rightHudLeft - hudClearance));
        float availableWidth = MathF.Max(0f, maxRightX - safe.X);

        float outerRadius;
        float defaultCenterX;
        float zoneLeft = safe.X;
        float zoneWidth;

        bool fitsInLeftPillarbox = leftPillarUsable >= desiredOuterRadius * 2f + MinJoystickPillarboxPaddingPx
            && safe.X + leftPillarUsable <= maxRightX;

        if (fitsInLeftPillarbox)
        {
            // Ample left pillarbox: keep full comfortable radius centered inside the pillarbox with zero GameRect overlap.
            outerRadius = desiredOuterRadius;
            defaultCenterX = safe.X + leftPillarUsable * 0.5f;
            zoneWidth = MathF.Min(availableWidth, leftPillarUsable);
        }
        else
        {
            // Narrow pillarbox (18:9, deep cutout) or no pillarbox (16:10 / 4:3 tablet):
            // keep comfortable DPI-driven radius without squishing into the narrow bar and allow clean left-edge overlay.
            float maxRadiusByWidth = MathF.Max(
                MinFallbackJoystickRadiusPx,
                MathF.Min(
                    (safe.Width - edgeMargin * 2f) * 0.25f,
                    (availableWidth - edgeMargin) * 0.5f));
            outerRadius = MathF.Min(desiredOuterRadius, maxRadiusByWidth);
            float leftAnchorMargin = MathF.Min(edgeMargin, MathF.Max(0f, (availableWidth - outerRadius * 2f) * 0.5f));
            defaultCenterX = safe.X + leftAnchorMargin + outerRadius;

            float minZoneWidth = (defaultCenterX + outerRadius) - zoneLeft;
            float desiredZoneWidth = MathF.Min(safe.Width * 0.38f, outerRadius * 3.2f + leftAnchorMargin);
            zoneWidth = MathF.Min(availableWidth, MathF.Max(minZoneWidth, desiredZoneWidth));
        }

        float maxRadiusByBounds = MathF.Min(safe.Width, safe.Height) * 0.5f;
        if (availableWidth >= 2f)
            maxRadiusByBounds = MathF.Min(maxRadiusByBounds, availableWidth * 0.5f);
        outerRadius = MathF.Max(1f, MathF.Min(outerRadius, maxRadiusByBounds));

        float verticalLift = MathF.Round(safe.Height * 0.04f);
        float minCenterY = safe.Y + outerRadius;
        float maxCenterY = MathF.Max(minCenterY, safe.Bottom - outerRadius);
        float defaultCenterY = Math.Clamp(
            safe.Bottom - edgeMargin - outerRadius - verticalLift,
            minCenterY,
            maxCenterY);

        float minCenterX = safe.X + outerRadius;
        float maxCenterX = MathF.Min(safe.Right - outerRadius, maxRightX - outerRadius);
        defaultCenterX = minCenterX <= maxCenterX
            ? Math.Clamp(defaultCenterX, minCenterX, maxCenterX)
            : Math.Clamp(defaultCenterX, minCenterX, MathF.Max(minCenterX, safe.Right - outerRadius));

        float zoneRight = MathF.Min(safe.Right, MathF.Min(maxRightX, zoneLeft + zoneWidth));
        zoneRight = MathF.Min(safe.Right, MathF.Max(zoneRight, defaultCenterX + outerRadius));
        zoneWidth = MathF.Max(0f, zoneRight - zoneLeft);

        float zoneTop = MathF.Max(safe.Y, MathF.Min(safe.Y + safe.Height * 0.42f, defaultCenterY - outerRadius));
        float zoneHeight = MathF.Max(outerRadius * 2f, safe.Bottom - zoneTop);
        if (zoneTop + zoneHeight > safe.Bottom)
            zoneTop = MathF.Max(safe.Y, safe.Bottom - zoneHeight);
        zoneHeight = MathF.Min(zoneHeight, safe.Bottom - zoneTop);

        float knobRadius;
        float deadzoneRadius;
        if (outerRadius >= MinJoystickOuterRadiusPx)
        {
            knobRadius = MathF.Max(MinKnobRadiusPx, MathF.Round(outerRadius * KnobRadiusRatio));
            deadzoneRadius = MathF.Max(MinDeadzoneRadiusPx, MathF.Round(outerRadius * DeadzoneRadiusRatio));
        }
        else
        {
            knobRadius = outerRadius * KnobRadiusRatio;
            deadzoneRadius = outerRadius * DeadzoneRadiusRatio;
        }

        return new MobileJoystickRegion(
            Zone: new LayoutRect(zoneLeft, zoneTop, zoneWidth, zoneHeight),
            DefaultCenter: new LayoutPoint(defaultCenterX, defaultCenterY),
            OuterRadius: outerRadius,
            KnobRadius: knobRadius,
            DeadzoneRadius: deadzoneRadius);
    }

    private static LayoutRect NormalizeSafeArea(int screenWidth, int screenHeight, MobileSafeArea? safeArea)
    {
        if (safeArea is not { Width: > 0, Height: > 0 } sa)
            return new LayoutRect(0f, 0f, screenWidth, screenHeight);

        int left = Math.Clamp(sa.X, 0, screenWidth);
        int top = Math.Clamp(sa.Y, 0, screenHeight);
        int right = Math.Clamp(sa.X + sa.Width, left, screenWidth);
        int bottom = Math.Clamp(sa.Y + sa.Height, top, screenHeight);
        if (right <= left || bottom <= top)
            return new LayoutRect(0f, 0f, screenWidth, screenHeight);

        return new LayoutRect(left, top, right - left, bottom - top);
    }
}
