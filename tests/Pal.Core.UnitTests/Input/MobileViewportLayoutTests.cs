using Pal.Core.Input;
using Pal.Core.Settings;
using Xunit;

namespace Pal.Core.UnitTests.Input;

public sealed class MobileViewportLayoutTests
{
    [Fact]
    public void Phone_19_5_by_9_with_left_cutout_centers_16_10_game_rect_and_overlays_joystick_when_pillarbox_narrow()
    {
        // Samsung S24-class 2340x1080 landscape with 110px left camera cutout and 40px bottom gesture bar.
        // Left safe-area pillarbox is only 196px (306 - 110), narrower than comfortable joystick diameter.
        var safeArea = new MobileSafeArea(110, 0, 2230, 1040);

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            screenWidth: 2340,
            screenHeight: 1080,
            safeArea: safeArea,
            scaleMode: MobileScaleMode.Fractional);

        // 16:10 centered GameRect at 5.4x -> 1728x1080 at x=306, y=0
        Assert.Equal(5.4f, layout.Scale, precision: 3);
        Assert.Equal(306f, layout.GameRect.X, precision: 2);
        Assert.Equal(0f, layout.GameRect.Y, precision: 2);
        Assert.Equal(1728f, layout.GameRect.Width, precision: 2);
        Assert.Equal(1080f, layout.GameRect.Height, precision: 2);
        Assert.True(layout.HasSidePillarbox);

        // Left joystick is NOT squished into the 196px cutout pillarbox: it retains comfortable radius
        // and overlaps the left edge of GameRect while staying strictly inside SafeArea.
        MobileJoystickRegion joy = layout.LeftJoystick;
        float dpScale = MobileViewportLayout.DefaultDpi / MobileViewportLayout.BaselineDpi;
        Assert.InRange(joy.OuterRadius / dpScale, 58f, 92f);
        Assert.True(joy.DefaultCenter.X - joy.OuterRadius >= safeArea.X);
        Assert.True(joy.DefaultCenter.X + joy.OuterRadius > layout.GameRect.X);
        AssertControlsInsideSafeArea(layout);

        // Right-side icon slots sit strictly inside right safe-area pillarbox, non-overlapping, and avoid bottom bar
        Assert.True(layout.SettingsGearSlot.X >= layout.GameRect.Right);
        Assert.True(layout.ContextActionSlot.X >= layout.GameRect.Right);
        Assert.True(layout.InteractActionSlot.X >= layout.GameRect.Right);
    }

    [Fact]
    public void Phone_19_5_by_9_integer_scale_mode_uses_integer_multiple_and_centers_with_margins()
    {
        var safeArea = new MobileSafeArea(110, 0, 2230, 1040);

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            screenWidth: 2340,
            screenHeight: 1080,
            safeArea: safeArea,
            scaleMode: MobileScaleMode.Integer);

        // floor(min(2340/320, 1080/200)) = floor(5.4) = 5 -> 1600x1000 centered at (370, 40)
        Assert.Equal(5f, layout.Scale, precision: 3);
        Assert.Equal(370f, layout.GameRect.X, precision: 2);
        Assert.Equal(40f, layout.GameRect.Y, precision: 2);
        Assert.Equal(1600f, layout.GameRect.Width, precision: 2);
        Assert.Equal(1000f, layout.GameRect.Height, precision: 2);
        Assert.True(layout.HasSidePillarbox);

        AssertRectInside(layout.SettingsGearSlot, layout.SafeArea);
        AssertRectInside(layout.ContextActionSlot, layout.SafeArea);
        AssertRectInside(layout.InteractActionSlot, layout.SafeArea);
    }

    [Fact]
    public void Tablet_16_10_and_4_3_without_side_pillarbox_dock_controls_inside_safe_area_without_clipping()
    {
        // 16:10 tablet (1120x700 -> exact 3.5x fractional fill)
        MobileViewportLayoutResult tablet1610 = MobileViewportLayout.Compute(
            screenWidth: 1120,
            screenHeight: 700,
            safeArea: null,
            scaleMode: MobileScaleMode.Fractional);

        Assert.Equal(3.5f, tablet1610.Scale, precision: 3);
        Assert.Equal(0f, tablet1610.GameRect.X, precision: 2);
        Assert.Equal(0f, tablet1610.GameRect.Y, precision: 2);
        Assert.Equal(1120f, tablet1610.GameRect.Width, precision: 2);
        Assert.Equal(700f, tablet1610.GameRect.Height, precision: 2);
        Assert.False(tablet1610.HasSidePillarbox);
        AssertControlsInsideSafeArea(tablet1610);

        // 4:3 tablet (1024x768 -> 3.2x fractional -> 1024x640 centered at y=64)
        MobileViewportLayoutResult tablet43 = MobileViewportLayout.Compute(
            screenWidth: 1024,
            screenHeight: 768,
            safeArea: new MobileSafeArea(0, 24, 1024, 720),
            scaleMode: MobileScaleMode.Fractional);

        Assert.Equal(3.2f, tablet43.Scale, precision: 3);
        Assert.Equal(0f, tablet43.GameRect.X, precision: 2);
        Assert.Equal(64f, tablet43.GameRect.Y, precision: 2);
        Assert.Equal(1024f, tablet43.GameRect.Width, precision: 2);
        Assert.Equal(640f, tablet43.GameRect.Height, precision: 2);
        Assert.False(tablet43.HasSidePillarbox);
        AssertControlsInsideSafeArea(tablet43);
    }

    [Fact]
    public void Bidirectional_coordinate_mapping_is_exact_inside_game_rect_and_blocks_letterbox_out_of_bounds()
    {
        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            screenWidth: 2340,
            screenHeight: 1080,
            safeArea: new MobileSafeArea(110, 0, 2230, 1040),
            scaleMode: MobileScaleMode.Fractional);

        // Center of 320x200 -> center of 1728x1080 at (306 + 864, 540) = (1170, 540)
        LayoutPoint screenCenter = layout.MapGameCanvasToScreen(160f, 100f);
        Assert.Equal(1170f, screenCenter.X, precision: 2);
        Assert.Equal(540f, screenCenter.Y, precision: 2);

        Assert.True(layout.TryMapScreenToGameCanvas(screenCenter.X, screenCenter.Y, out LayoutPoint roundTrip));
        Assert.Equal(160f, roundTrip.X, precision: 2);
        Assert.Equal(100f, roundTrip.Y, precision: 2);

        // Arbitrary UI target (e.g. confirm Yes button at (96, 130))
        LayoutPoint screenUi = layout.MapGameCanvasToScreen(96f, 130f);
        Assert.True(layout.TryMapScreenToGameCanvas(screenUi.X, screenUi.Y, out LayoutPoint uiRoundTrip));
        Assert.Equal(96f, uiRoundTrip.X, precision: 2);
        Assert.Equal(130f, uiRoundTrip.Y, precision: 2);

        // Left pillarbox empty area -> blocked (returns false)
        Assert.False(layout.TryMapScreenToGameCanvas(150f, 540f, out _));
        Assert.False(layout.TryMapScreenToGameCanvas(305.9f, 540f, out _));

        // Right pillarbox empty area -> blocked (returns false)
        Assert.False(layout.TryMapScreenToGameCanvas(2034f, 540f, out _));
        Assert.False(layout.TryMapScreenToGameCanvas(2200f, 540f, out _));

        // Unclamped mapping still produces negative / >320 affine coordinates for modal backdrop / active drags
        LayoutPoint unclampedLeft = layout.MapScreenToGameCanvasUnclamped(306f - 54f, 540f);
        Assert.Equal(-10f, unclampedLeft.X, precision: 2);
        Assert.Equal(100f, unclampedLeft.Y, precision: 2);
    }

    [Fact]
    public void Top_and_bottom_letterbox_areas_are_blocked_in_4_3_and_integer_modes()
    {
        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            screenWidth: 1024,
            screenHeight: 768,
            safeArea: null,
            scaleMode: MobileScaleMode.Fractional);

        // GameRect is (0, 64, 1024, 640)
        Assert.False(layout.TryMapScreenToGameCanvas(512f, 20f, out _));
        Assert.False(layout.TryMapScreenToGameCanvas(512f, 720f, out _));
        Assert.True(layout.TryMapScreenToGameCanvas(512f, 64f, out LayoutPoint topEdge));
        Assert.Equal(160f, topEdge.X, precision: 2);
        Assert.Equal(0f, topEdge.Y, precision: 2);
    }

    [Fact]
    public void Settings_gear_slot_avoids_battle_hud_party_card_and_drawer_back_across_phone_and_tablet_layouts()
    {
        (int W, int H, MobileSafeArea? Safe, MobileScaleMode Mode)[] cases =
        [
            (2340, 1080, new MobileSafeArea(110, 0, 2230, 1040), MobileScaleMode.Fractional),
            (2340, 1080, new MobileSafeArea(110, 0, 2230, 1040), MobileScaleMode.Integer),
            (1120, 700, null, MobileScaleMode.Fractional),
            (1120, 700, null, MobileScaleMode.Integer),
            (1280, 800, null, MobileScaleMode.Fractional),
            (1024, 768, null, MobileScaleMode.Fractional),
            (1024, 768, new MobileSafeArea(0, 24, 1024, 720), MobileScaleMode.Fractional),
            (1024, 768, null, MobileScaleMode.Integer),
        ];

        foreach (var (w, h, safe, mode) in cases)
        {
            MobileViewportLayoutResult layout = MobileViewportLayout.Compute(w, h, safe, mode);
            AssertRectInside(layout.SettingsGearSlot, layout.SafeArea);
            Assert.True(layout.SettingsGearSlot.Width >= 36f, $"{w}x{h} {mode}: gear width {layout.SettingsGearSlot.Width} < 36");
            Assert.True(layout.SettingsGearSlot.Height >= 36f, $"{w}x{h} {mode}: gear height {layout.SettingsGearSlot.Height} < 36");
            AssertGearAvoidsBattleHud(layout);
        }
    }

    [Fact]
    public void High_dpi_2k_phone_scales_controls_by_dpi_into_comfortable_dp_range_without_low_pixel_cap()
    {
        const float dpi = 520f;
        const float dpScale = dpi / 160f;
        var safeArea = new MobileSafeArea(0, 0, 3200, 1400);

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            screenWidth: 3200,
            screenHeight: 1440,
            safeArea: safeArea,
            scaleMode: MobileScaleMode.Fractional,
            dpi: dpi);

        // 16:10 GameRect invariant preserved (7.2x -> 2304x1440 at x=448)
        Assert.Equal(7.2f, layout.Scale, precision: 3);
        Assert.Equal(448f, layout.GameRect.X, precision: 2);
        Assert.Equal(2304f, layout.GameRect.Width, precision: 2);
        Assert.Equal(1440f, layout.GameRect.Height, precision: 2);

        // Buttons must exceed the old 136px cap and sit in the comfortable [48, 68] dp touch-target range
        float btnPx = layout.SettingsGearSlot.Width;
        float btnDp = btnPx / dpScale;
        Assert.True(btnPx > 136f, $"2K button {btnPx}px must not hit legacy 136px cap");
        Assert.InRange(btnDp, 48f, 68f);
        Assert.Equal(btnPx, layout.ContextActionSlot.Width, precision: 2);
        Assert.Equal(btnPx, layout.InteractActionSlot.Width, precision: 2);

        // Joystick radius must exceed the old 108px cap and sit in the comfortable [58, 92] dp range
        float joyRadiusPx = layout.LeftJoystick.OuterRadius;
        float joyRadiusDp = joyRadiusPx / dpScale;
        Assert.True(joyRadiusPx > 108f, $"2K joystick radius {joyRadiusPx}px must not hit legacy 108px cap");
        Assert.InRange(joyRadiusDp, 58f, 92f);

        AssertControlsInsideSafeArea(layout);
    }

    [Theory]
    [InlineData(1600, 720, 0, 0, 1600, 690, 300f)]    // 720p compact phone
    [InlineData(2400, 1080, 0, 0, 2400, 1040, 400f)]  // 1080p 20:9 phone
    [InlineData(2340, 1080, 0, 0, 2340, 1040, 420f)]  // 1080p 19.5:9 phone
    [InlineData(3200, 1440, 0, 0, 3200, 1400, 520f)]  // 2K 20:9 phone
    [InlineData(2560, 1600, 0, 0, 2560, 1600, 280f)]  // 16:10 standard tablet
    [InlineData(2048, 1536, 0, 32, 2048, 1472, 264f)] // 4:3 tablet with bars
    [InlineData(3000, 2000, 0, 0, 3000, 2000, 340f)]  // 3:2 high-DPI tablet
    public void Multi_device_resolution_and_dpi_matrix_keeps_controls_in_comfortable_dp_range_and_safe_area(
        int width,
        int height,
        int safeX,
        int safeY,
        int safeW,
        int safeH,
        float dpi)
    {
        float dpScale = dpi / 160f;
        var safeArea = new MobileSafeArea(safeX, safeY, safeW, safeH);

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            width,
            height,
            safeArea,
            MobileScaleMode.Fractional,
            dpi: dpi);

        AssertControlsInsideSafeArea(layout);

        // Right-side action buttons stay in comfortable [48, 68] dp touch-target range
        float btnDp = layout.ContextActionSlot.Width / dpScale;
        Assert.InRange(btnDp, 48f, 68f);
        Assert.Equal(layout.ContextActionSlot.Width, layout.InteractActionSlot.Width, precision: 2);

        // Short-side ratio safety ceilings hold
        float safeShortSide = MathF.Min(safeW, safeH);
        Assert.True(layout.ContextActionSlot.Width <= safeShortSide * 0.16f + 0.5f);
        Assert.True(layout.LeftJoystick.OuterRadius * 2f <= safeShortSide * 0.34f + 1f);

        // Across all devices (including narrow-pillarbox phones), joystick stays in comfortable [58, 92] dp range
        float joyRadiusDp = layout.LeftJoystick.OuterRadius / dpScale;
        Assert.InRange(joyRadiusDp, 58f, 92f);
    }

    [Fact]
    public void Short_split_screen_windows_clamp_buttons_and_joystick_without_overlap_or_overflow()
    {
        (int W, int H, float Dpi)[] tightCases =
        [
            (1280, 360, 420f),
            (800, 220, 520f),
            (360, 800, 420f),
            (640, 160, 480f),
        ];

        foreach (var (w, h, dpi) in tightCases)
        {
            MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
                w,
                h,
                safeArea: null,
                scaleMode: MobileScaleMode.Fractional,
                dpi: dpi);

            AssertControlsInsideSafeArea(layout);
            Assert.True(layout.SettingsGearSlot.Bottom < layout.ContextActionSlot.Y);
            Assert.True(layout.ContextActionSlot.Bottom < layout.InteractActionSlot.Y);
            Assert.True(layout.LeftJoystick.DeadzoneRadius < layout.LeftJoystick.KnobRadius);
            Assert.True(layout.LeftJoystick.KnobRadius < layout.LeftJoystick.OuterRadius);
        }
    }

    [Fact]
    public void Joystick_knob_and_deadzone_scale_proportionally_with_outer_radius_and_respect_safe_minimums()
    {
        MobileViewportLayoutResult lowDpi = MobileViewportLayout.Compute(
            2560, 1600, safeArea: null, MobileScaleMode.Fractional, dpi: 240f);
        MobileViewportLayoutResult midDpi = MobileViewportLayout.Compute(
            2560, 1600, safeArea: null, MobileScaleMode.Fractional, dpi: 320f);
        MobileViewportLayoutResult highDpi = MobileViewportLayout.Compute(
            2560, 1600, safeArea: null, MobileScaleMode.Fractional, dpi: 440f);

        // Monotonic physical pixel growth as DPI rises on an unconstrained 2560x1600 canvas
        Assert.True(lowDpi.LeftJoystick.OuterRadius < midDpi.LeftJoystick.OuterRadius);
        Assert.True(midDpi.LeftJoystick.OuterRadius < highDpi.LeftJoystick.OuterRadius);
        Assert.True(lowDpi.LeftJoystick.KnobRadius < midDpi.LeftJoystick.KnobRadius);
        Assert.True(midDpi.LeftJoystick.KnobRadius < highDpi.LeftJoystick.KnobRadius);
        Assert.True(lowDpi.LeftJoystick.DeadzoneRadius < midDpi.LeftJoystick.DeadzoneRadius);
        Assert.True(midDpi.LeftJoystick.DeadzoneRadius < highDpi.LeftJoystick.DeadzoneRadius);

        foreach (MobileViewportLayoutResult layout in new[] { lowDpi, midDpi, highDpi })
        {
            MobileJoystickRegion joy = layout.LeftJoystick;
            Assert.True(joy.KnobRadius >= 10f);
            Assert.True(joy.DeadzoneRadius >= 8f);
            Assert.InRange(joy.KnobRadius / joy.OuterRadius, 0.34f, 0.38f);
            Assert.InRange(joy.DeadzoneRadius / joy.OuterRadius, 0.25f, 0.29f);
        }

        // Tiny window verifies lower pixel floor without violating Deadzone < Knob < OuterRadius
        MobileViewportLayoutResult tiny = MobileViewportLayout.Compute(
            320, 200, safeArea: null, MobileScaleMode.Fractional, dpi: 120f);
        Assert.True(tiny.LeftJoystick.KnobRadius >= 10f);
        Assert.True(tiny.LeftJoystick.DeadzoneRadius >= 8f);
        Assert.True(tiny.LeftJoystick.DeadzoneRadius < tiny.LeftJoystick.KnobRadius);
        Assert.True(tiny.LeftJoystick.KnobRadius < tiny.LeftJoystick.OuterRadius);
    }

    [Fact]
    public void Missing_non_positive_non_finite_and_extreme_dpi_values_fallback_and_clamp_safely()
    {
        var safeArea = new MobileSafeArea(110, 0, 2230, 1040);
        MobileViewportLayoutResult baseline = MobileViewportLayout.Compute(
            2340, 1080, safeArea, MobileScaleMode.Fractional, dpi: null);

        foreach (float? invalidDpi in new float?[] { 0f, -1f, -480f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            MobileViewportLayoutResult actual = MobileViewportLayout.Compute(
                2340, 1080, safeArea, MobileScaleMode.Fractional, dpi: invalidDpi);

            Assert.Equal(baseline, actual);
            AssertControlsInsideSafeArea(actual);
        }

        // Degenerate low positive DPI clamps to lower bound
        MobileViewportLayoutResult minBound = MobileViewportLayout.Compute(
            2560, 1600, safeArea: null, MobileScaleMode.Fractional, dpi: MobileViewportLayout.MinClampedDpi);
        foreach (float lowDpi in new[] { 1f, 10f, 72f })
        {
            MobileViewportLayoutResult actual = MobileViewportLayout.Compute(
                2560, 1600, safeArea: null, MobileScaleMode.Fractional, dpi: lowDpi);
            Assert.Equal(minBound, actual);
            AssertControlsInsideSafeArea(actual);
            Assert.True(actual.SettingsGearSlot.Width >= 36f);
        }

        // Extreme huge DPI clamps to upper bound and remains strictly within safe area
        MobileViewportLayoutResult maxBound = MobileViewportLayout.Compute(
            2560, 1600, safeArea: null, MobileScaleMode.Fractional, dpi: MobileViewportLayout.MaxClampedDpi);
        foreach (float hugeDpi in new[] { 2000f, 100000f })
        {
            MobileViewportLayoutResult actual = MobileViewportLayout.Compute(
                2560, 1600, safeArea: null, MobileScaleMode.Fractional, dpi: hugeDpi);
            Assert.Equal(maxBound, actual);
            AssertControlsInsideSafeArea(actual);
            Assert.True(actual.ContextActionSlot.Width <= 1600f * 0.16f + 0.5f);
        }
    }

    [Fact]
    public void Non_pillarbox_tablets_preserve_battle_hud_corner_avoidance_across_dpi_tiers()
    {
        (int W, int H, MobileSafeArea? Safe, float Dpi)[] tabletCases =
        [
            (2560, 1600, null, 280f),
            (2048, 1536, new MobileSafeArea(0, 32, 2048, 1472), 264f),
            (3000, 2000, null, 340f),
            (1024, 768, null, 160f),
            (1024, 768, new MobileSafeArea(0, 24, 1024, 720), 400f),
            (1120, 700, null, 360f),
        ];

        foreach (var (w, h, safe, dpi) in tabletCases)
        {
            MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
                w, h, safe, MobileScaleMode.Fractional, dpi: dpi);

            Assert.False(layout.HasSidePillarbox);
            AssertControlsInsideSafeArea(layout);
            Assert.True(layout.SettingsGearSlot.Width >= 36f);
            AssertGearAvoidsBattleHud(layout);
        }
    }

    [Theory]
    [InlineData(2520, 1080, 0, 0, 2520, 1040, 420f)]   // 21:9 1080p ultrawide (396px left pillarbox)
    [InlineData(3360, 1440, 0, 0, 3360, 1400, 520f)]   // 21:9 2K ultrawide (528px left pillarbox)
    [InlineData(1680, 720, 0, 0, 1680, 690, 300f)]     // 21:9 720p ultrawide (264px left pillarbox)
    public void Ultrawide_with_ample_left_pillarbox_centers_joystick_inside_pillarbox_with_zero_game_rect_overlap(
        int width,
        int height,
        int safeX,
        int safeY,
        int safeW,
        int safeH,
        float dpi)
    {
        var safeArea = new MobileSafeArea(safeX, safeY, safeW, safeH);
        float dpScale = dpi / MobileViewportLayout.BaselineDpi;

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            width,
            height,
            safeArea,
            MobileScaleMode.Fractional,
            dpi: dpi);

        Assert.True(layout.HasSidePillarbox);
        AssertControlsInsideSafeArea(layout);

        MobileJoystickRegion joy = layout.LeftJoystick;
        float leftPillarUsable = layout.GameRect.X - layout.SafeArea.X;
        Assert.Equal(layout.SafeArea.X + leftPillarUsable * 0.5f, joy.DefaultCenter.X, precision: 2);
        Assert.True(joy.DefaultCenter.X + joy.OuterRadius <= layout.GameRect.X,
            $"Ample pillarbox ({leftPillarUsable}px): joystick right edge {joy.DefaultCenter.X + joy.OuterRadius} must not overlap GameRect.X={layout.GameRect.X}");
        Assert.True(joy.Zone.Right <= layout.GameRect.X + 0.01f,
            $"Ample pillarbox: joystick zone right {joy.Zone.Right} must stay inside left pillarbox <= {layout.GameRect.X}");
        Assert.InRange(joy.OuterRadius / dpScale, 58f, 92f);
    }

    [Theory]
    [InlineData(2340, 1080, 110, 0, 2230, 1040, 420f)] // 19.5:9 1080p deep cutout (196px usable pillarbox)
    [InlineData(2400, 1080, 140, 0, 2260, 1040, 400f)] // 20:9 1080p deep cutout (196px usable pillarbox)
    [InlineData(3200, 1440, 180, 0, 3020, 1400, 520f)] // 20:9 2K deep cutout (268px usable pillarbox)
    [InlineData(2160, 1080, 0, 0, 2160, 1040, 420f)]   // 18:9 1080p narrow pillarbox (216px usable pillarbox)
    [InlineData(2160, 1080, 96, 0, 2064, 1040, 420f)]  // 18:9 1080p with left cutout (120px usable pillarbox)
    [InlineData(1440, 720, 0, 0, 1440, 690, 300f)]     // 18:9 720p narrow pillarbox (144px usable pillarbox)
    public void Deep_cutout_and_narrow_pillarbox_phones_preserve_comfortable_joystick_radius_and_overlap_game_left_edge_safely(
        int width,
        int height,
        int safeX,
        int safeY,
        int safeW,
        int safeH,
        float dpi)
    {
        var safeArea = new MobileSafeArea(safeX, safeY, safeW, safeH);
        float dpScale = dpi / MobileViewportLayout.BaselineDpi;

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            width,
            height,
            safeArea,
            MobileScaleMode.Fractional,
            dpi: dpi);

        Assert.True(layout.HasSidePillarbox);
        AssertControlsInsideSafeArea(layout);

        MobileJoystickRegion joy = layout.LeftJoystick;
        float leftPillarUsable = layout.GameRect.X - layout.SafeArea.X;

        // Joystick must NOT be squished to fit inside the narrow left pillarbox
        Assert.InRange(joy.OuterRadius / dpScale, 58f, 92f);
        Assert.True(joy.OuterRadius * 2f > leftPillarUsable,
            $"{width}x{height}@{dpi}dpi: expected semi-overlay where diameter {joy.OuterRadius * 2f} > leftPillarUsable {leftPillarUsable}");
        Assert.True(joy.DefaultCenter.X + joy.OuterRadius > layout.GameRect.X,
            $"{width}x{height}@{dpi}dpi: joystick ring should overlap GameRect left edge instead of being squished");

        // GameRect screen <-> 320x200 coordinate mapping remains invariant
        LayoutPoint centerScreen = layout.MapGameCanvasToScreen(160f, 100f);
        Assert.True(layout.TryMapScreenToGameCanvas(centerScreen.X, centerScreen.Y, out LayoutPoint centerCanvas));
        Assert.Equal(160f, centerCanvas.X, precision: 2);
        Assert.Equal(100f, centerCanvas.Y, precision: 2);
        Assert.False(layout.TryMapScreenToGameCanvas(layout.GameRect.X - 1f, centerScreen.Y, out _));
    }

    [Theory]
    [InlineData(2560, 1600, 0, 0, 2560, 1600, 280f)]   // 16:10 standard tablet
    [InlineData(2048, 1536, 0, 32, 2048, 1472, 264f)]  // 4:3 tablet with top/bottom system bars
    public void No_pillarbox_tablets_keep_comfortable_joystick_inside_safe_area_and_preserve_canvas_mapping(
        int width,
        int height,
        int safeX,
        int safeY,
        int safeW,
        int safeH,
        float dpi)
    {
        var safeArea = new MobileSafeArea(safeX, safeY, safeW, safeH);
        float dpScale = dpi / MobileViewportLayout.BaselineDpi;

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            width,
            height,
            safeArea,
            MobileScaleMode.Fractional,
            dpi: dpi);

        Assert.False(layout.HasSidePillarbox);
        AssertControlsInsideSafeArea(layout);

        MobileJoystickRegion joy = layout.LeftJoystick;
        Assert.InRange(joy.OuterRadius / dpScale, 58f, 92f);

        // Screen <-> 320x200 logical canvas mapping remains exact across the playfield
        LayoutPoint topLeftScreen = layout.MapGameCanvasToScreen(0f, 0f);
        Assert.True(layout.TryMapScreenToGameCanvas(topLeftScreen.X + 0.1f, topLeftScreen.Y + 0.1f, out LayoutPoint mappedTl));
        Assert.InRange(mappedTl.X, 0f, 1f);
        Assert.InRange(mappedTl.Y, 0f, 1f);

        LayoutPoint midScreen = layout.MapGameCanvasToScreen(160f, 100f);
        Assert.True(layout.TryMapScreenToGameCanvas(midScreen.X, midScreen.Y, out LayoutPoint mappedMid));
        Assert.Equal(160f, mappedMid.X, precision: 2);
        Assert.Equal(100f, mappedMid.Y, precision: 2);
    }

    [Fact]
    public void Left_pillarbox_threshold_transition_preserves_radius_without_squishing_and_avoids_right_hud_on_narrow_windows()
    {
        // 2340x1080 @ 320 dpi -> GameRect.X = 306, desiredOuterRadius = 144 (diameter 288)
        // Without cutout: leftPillarUsable = 306 >= 288 + 8 -> centered in pillarbox, zero GameRect overlap.
        MobileViewportLayoutResult ample = MobileViewportLayout.Compute(
            screenWidth: 2340,
            screenHeight: 1080,
            safeArea: new MobileSafeArea(0, 0, 2340, 1040),
            scaleMode: MobileScaleMode.Fractional,
            dpi: 320f);

        // With 20px left cutout: leftPillarUsable = 286 < 296 -> keeps exact same radius, semi-overlays GameRect left edge.
        MobileViewportLayoutResult tight = MobileViewportLayout.Compute(
            screenWidth: 2340,
            screenHeight: 1080,
            safeArea: new MobileSafeArea(20, 0, 2320, 1040),
            scaleMode: MobileScaleMode.Fractional,
            dpi: 320f);

        AssertControlsInsideSafeArea(ample);
        AssertControlsInsideSafeArea(tight);
        Assert.Equal(ample.LeftJoystick.OuterRadius, tight.LeftJoystick.OuterRadius, precision: 2);
        Assert.Equal(153f, ample.LeftJoystick.DefaultCenter.X, precision: 2);
        Assert.True(ample.LeftJoystick.DefaultCenter.X + ample.LeftJoystick.OuterRadius <= ample.GameRect.X);
        Assert.True(tight.LeftJoystick.DefaultCenter.X + tight.LeftJoystick.OuterRadius > tight.GameRect.X);
        Assert.True(tight.LeftJoystick.DefaultCenter.X - tight.LeftJoystick.OuterRadius >= 20f);

        // Very narrow portrait/split window still avoids right-side HUD collision
        MobileViewportLayoutResult narrowPortrait = MobileViewportLayout.Compute(
            screenWidth: 200,
            screenHeight: 600,
            safeArea: null,
            scaleMode: MobileScaleMode.Fractional,
            dpi: 420f);
        AssertControlsInsideSafeArea(narrowPortrait);
    }

    [Fact]
    public void Hud_scale_percent_monotonically_scales_outer_buttons_and_joystick_while_preserving_invariants()
    {
        // Uncapped tablet profile (2560x1600 @ 280 dpi): all four presets strictly increase both button and joystick sizes
        MobileViewportLayoutResult t85 = MobileViewportLayout.Compute(2560, 1600, null, MobileScaleMode.Fractional, dpi: 280f, hudScalePercent: 85);
        MobileViewportLayoutResult t100 = MobileViewportLayout.Compute(2560, 1600, null, MobileScaleMode.Fractional, dpi: 280f, hudScalePercent: 100);
        MobileViewportLayoutResult t115 = MobileViewportLayout.Compute(2560, 1600, null, MobileScaleMode.Fractional, dpi: 280f, hudScalePercent: 115);
        MobileViewportLayoutResult t130 = MobileViewportLayout.Compute(2560, 1600, null, MobileScaleMode.Fractional, dpi: 280f, hudScalePercent: 130);

        Assert.True(t85.ContextActionSlot.Width < t100.ContextActionSlot.Width);
        Assert.True(t100.ContextActionSlot.Width < t115.ContextActionSlot.Width);
        Assert.True(t115.ContextActionSlot.Width < t130.ContextActionSlot.Width);

        Assert.True(t85.InteractActionSlot.Width < t100.InteractActionSlot.Width);
        Assert.True(t100.InteractActionSlot.Width < t115.InteractActionSlot.Width);
        Assert.True(t115.InteractActionSlot.Width < t130.InteractActionSlot.Width);

        Assert.True(t85.LeftJoystick.OuterRadius < t100.LeftJoystick.OuterRadius);
        Assert.True(t100.LeftJoystick.OuterRadius < t115.LeftJoystick.OuterRadius);
        Assert.True(t115.LeftJoystick.OuterRadius < t130.LeftJoystick.OuterRadius);

        // 16:10 canvas geometry stays strictly invariant across HUD scale presets
        Assert.Equal(t100.GameRect, t85.GameRect);
        Assert.Equal(t100.GameRect, t115.GameRect);
        Assert.Equal(t100.GameRect, t130.GameRect);
        Assert.Equal(t100.Scale, t130.Scale);

        // Multi-device matrix: strict monotonic growth on mainstream phones (720p/1080p/2K) and tablets +
        // safe area containment + non-overlap + battle corner avoidance
        (int W, int H, MobileSafeArea? Safe, float Dpi, bool ExpectStrictGrowth)[] profiles =
        [
            (1600, 720, new MobileSafeArea(40, 0, 1560, 690), 300f, true),
            (1280, 720, new MobileSafeArea(40, 0, 1240, 700), 280f, true),
            (2340, 1080, new MobileSafeArea(110, 0, 2230, 1040), 420f, true),
            (2400, 1080, new MobileSafeArea(0, 0, 2400, 1080), 400f, true),
            (3200, 1440, new MobileSafeArea(140, 0, 3060, 1400), 520f, true),
            (3120, 1440, new MobileSafeArea(140, 0, 2980, 1400), 520f, true),
            (2560, 1600, null, 280f, true),
            (2048, 1536, new MobileSafeArea(0, 32, 2048, 1472), 264f, true),
            (1024, 768, new MobileSafeArea(0, 24, 1024, 720), 160f, true),
            (1024, 768, new MobileSafeArea(0, 24, 1024, 720), 264f, true),
            (800, 400, new MobileSafeArea(20, 10, 760, 380), 320f, false),
        ];

        int[] steps = [85, 100, 115, 130];
        foreach (var (w, h, safe, dpi, expectStrictGrowth) in profiles)
        {
            MobileViewportLayoutResult? prev = null;
            MobileViewportLayoutResult baseline = MobileViewportLayout.Compute(w, h, safe, MobileScaleMode.Fractional, dpi: dpi);
            foreach (int step in steps)
            {
                MobileViewportLayoutResult current = MobileViewportLayout.Compute(
                    w, h, safe, MobileScaleMode.Fractional, dpi: dpi, hudScalePercent: step);

                AssertControlsInsideSafeArea(current);
                Assert.Equal(baseline.GameRect, current.GameRect);
                Assert.Equal(baseline.Scale, current.Scale);

                if (prev is { } p)
                {
                    if (expectStrictGrowth)
                    {
                        Assert.True(current.ContextActionSlot.Width > p.ContextActionSlot.Width,
                            $"{w}x{h}@{dpi}dpi step {step}: ContextActionSlot.Width {current.ContextActionSlot.Width} <= {p.ContextActionSlot.Width}");
                        Assert.True(current.InteractActionSlot.Width > p.InteractActionSlot.Width,
                            $"{w}x{h}@{dpi}dpi step {step}: InteractActionSlot.Width {current.InteractActionSlot.Width} <= {p.InteractActionSlot.Width}");
                        Assert.True(current.LeftJoystick.OuterRadius > p.LeftJoystick.OuterRadius,
                            $"{w}x{h}@{dpi}dpi step {step}: LeftJoystick.OuterRadius {current.LeftJoystick.OuterRadius} <= {p.LeftJoystick.OuterRadius}");
                    }
                    else
                    {
                        Assert.True(current.ContextActionSlot.Width >= p.ContextActionSlot.Width);
                        Assert.True(current.InteractActionSlot.Width >= p.InteractActionSlot.Width);
                        Assert.True(current.LeftJoystick.OuterRadius >= p.LeftJoystick.OuterRadius);
                    }

                    Assert.True(current.SettingsGearSlot.Width >= p.SettingsGearSlot.Width);
                }

                if (!current.HasSidePillarbox)
                    AssertGearAvoidsBattleHud(current);

                prev = current;
            }
        }
    }

    [Fact]
    public void Phone_20_by_9_unnotched_joystick_transitions_cleanly_from_pillarbox_to_semi_overlay_across_hud_scale_tiers()
    {
        // Un-notched 20:9 phone (2400x1080 @ 400 dpi, full safe area): 16:10 GameRect is 1728x1080 at x=336 (leftPillarUsable=336px).
        var safeArea = new MobileSafeArea(0, 0, 2400, 1080);

        MobileViewportLayoutResult s85 = MobileViewportLayout.Compute(2400, 1080, safeArea, MobileScaleMode.Fractional, dpi: 400f, hudScalePercent: 85);
        MobileViewportLayoutResult s100 = MobileViewportLayout.Compute(2400, 1080, safeArea, MobileScaleMode.Fractional, dpi: 400f, hudScalePercent: 100);
        MobileViewportLayoutResult s115 = MobileViewportLayout.Compute(2400, 1080, safeArea, MobileScaleMode.Fractional, dpi: 400f, hudScalePercent: 115);
        MobileViewportLayoutResult s130 = MobileViewportLayout.Compute(2400, 1080, safeArea, MobileScaleMode.Fractional, dpi: 400f, hudScalePercent: 130);

        Assert.Equal(336f, s85.GameRect.X - s85.SafeArea.X, precision: 2);

        // At 85%, joystick fits cleanly centered inside the 336px left pillarbox with zero GameRect overlap
        Assert.Equal(s85.SafeArea.X + 336f * 0.5f, s85.LeftJoystick.DefaultCenter.X, precision: 2);
        Assert.True(s85.LeftJoystick.DefaultCenter.X + s85.LeftJoystick.OuterRadius <= s85.GameRect.X);
        Assert.True(s85.LeftJoystick.Zone.Right <= s85.GameRect.X + 0.01f);

        // At 100%/115%/130%, joystick transitions cleanly to semi-overlaying GameRect's left edge
        foreach (MobileViewportLayoutResult higher in new[] { s100, s115, s130 })
            Assert.True(higher.LeftJoystick.DefaultCenter.X + higher.LeftJoystick.OuterRadius > higher.GameRect.X);

        // All tiers stay strictly inside SafeArea, disjoint from right-side HUD, keep GameRect invariant, and grow strictly
        foreach (MobileViewportLayoutResult tier in new[] { s85, s100, s115, s130 })
        {
            AssertControlsInsideSafeArea(tier);
            Assert.Equal(s100.GameRect, tier.GameRect);
        }

        Assert.True(s85.LeftJoystick.OuterRadius < s100.LeftJoystick.OuterRadius);
        Assert.True(s100.LeftJoystick.OuterRadius < s115.LeftJoystick.OuterRadius);
        Assert.True(s115.LeftJoystick.OuterRadius < s130.LeftJoystick.OuterRadius);
    }

    [Theory]
    [InlineData(16, 16)]
    [InlineData(24, 24)]
    [InlineData(4, 4)]
    public void Extreme_tiny_safe_area_preserves_joystick_deadzone_knob_outer_radius_ordering(int safeWidth, int safeHeight)
    {
        var tinySafe = new MobileSafeArea(0, 0, safeWidth, safeHeight);

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            screenWidth: safeWidth,
            screenHeight: safeHeight,
            safeArea: tinySafe,
            scaleMode: MobileScaleMode.Fractional,
            dpi: 320f);

        MobileJoystickRegion joy = layout.LeftJoystick;
        Assert.True(joy.OuterRadius >= 1f);
        Assert.True(joy.DeadzoneRadius >= 0f);
        Assert.True(joy.DeadzoneRadius < joy.KnobRadius,
            $"DeadzoneRadius {joy.DeadzoneRadius} must be < KnobRadius {joy.KnobRadius}");
        Assert.True(joy.KnobRadius < joy.OuterRadius,
            $"KnobRadius {joy.KnobRadius} must be < OuterRadius {joy.OuterRadius}");
        Assert.True(joy.DefaultCenter.X - joy.OuterRadius >= layout.SafeArea.X - 0.01f);
        Assert.True(joy.DefaultCenter.X + joy.OuterRadius <= layout.SafeArea.Right + 0.01f);
        Assert.True(joy.DefaultCenter.Y - joy.OuterRadius >= layout.SafeArea.Y - 0.01f);
        Assert.True(joy.DefaultCenter.Y + joy.OuterRadius <= layout.SafeArea.Bottom + 0.01f);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-10, 100)]
    [InlineData(50, 85)]
    [InlineData(92, 85)]
    [InlineData(107, 100)]
    [InlineData(108, 115)]
    [InlineData(999, 130)]
    public void Hud_scale_percent_normalizes_invalid_or_off_step_values_deterministically(int rawScalePercent, int expectedCanonicalScale)
    {
        MobileViewportLayoutResult actual = MobileViewportLayout.Compute(
            2560, 1600, null, MobileScaleMode.Fractional, dpi: 280f, hudScalePercent: rawScalePercent);
        MobileViewportLayoutResult expected = MobileViewportLayout.Compute(
            2560, 1600, null, MobileScaleMode.Fractional, dpi: 280f, hudScalePercent: expectedCanonicalScale);

        Assert.Equal(expected, actual);
        AssertControlsInsideSafeArea(actual);
    }

    private static void AssertGearAvoidsBattleHud(MobileViewportLayoutResult layout)
    {
        // Battle HUD top-right elements in 320x200 logical space (MobileBattleHud.cs):
        // PartyCard[2] = (198, 2, 96, 22) -> x=198..294, y=2..24
        // DrawerBackRect = (288, 25, 28, 18) -> x=288..316, y=25..43
        var partyCard2 = new LayoutRect(198f, 2f, 96f, 22f);
        var drawerBack = new LayoutRect(288f, 25f, 28f, 18f);

        LayoutPoint topLeft = layout.MapScreenToGameCanvasUnclamped(layout.SettingsGearSlot.X, layout.SettingsGearSlot.Y);
        LayoutPoint bottomRight = layout.MapScreenToGameCanvasUnclamped(layout.SettingsGearSlot.Right, layout.SettingsGearSlot.Bottom);
        var gearLogical = new LayoutRect(topLeft.X, topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y);

        Assert.False(RectsOverlap(gearLogical, partyCard2),
            $"{layout.ScreenWidth}x{layout.ScreenHeight} {layout.ScaleMode}: gear logical {gearLogical} overlaps PartyCard[2] {partyCard2}");
        Assert.False(RectsOverlap(gearLogical, drawerBack),
            $"{layout.ScreenWidth}x{layout.ScreenHeight} {layout.ScaleMode}: gear logical {gearLogical} overlaps DrawerBack {drawerBack}");
    }

    private static bool RectsOverlap(LayoutRect a, LayoutRect b) =>
        a.X < b.Right - 0.01f && a.Right > b.X + 0.01f
        && a.Y < b.Bottom - 0.01f && a.Bottom > b.Y + 0.01f;

    private static void AssertControlsInsideSafeArea(MobileViewportLayoutResult layout)
    {
        AssertRectInside(layout.SettingsGearSlot, layout.SafeArea);
        AssertRectInside(layout.ContextActionSlot, layout.SafeArea);
        AssertRectInside(layout.InteractActionSlot, layout.SafeArea);
        Assert.True(layout.SettingsGearSlot.Bottom < layout.ContextActionSlot.Y);
        Assert.True(layout.ContextActionSlot.Bottom < layout.InteractActionSlot.Y);

        MobileJoystickRegion joy = layout.LeftJoystick;
        Assert.True(joy.DefaultCenter.X - joy.OuterRadius >= layout.SafeArea.X - 0.01f);
        Assert.True(joy.DefaultCenter.X + joy.OuterRadius <= layout.SafeArea.Right + 0.01f);
        Assert.True(joy.DefaultCenter.Y - joy.OuterRadius >= layout.SafeArea.Y - 0.01f);
        Assert.True(joy.DefaultCenter.Y + joy.OuterRadius <= layout.SafeArea.Bottom + 0.01f);
        Assert.True(joy.Zone.X >= layout.SafeArea.X - 0.01f);
        Assert.True(joy.Zone.Y >= layout.SafeArea.Y - 0.01f);
        Assert.True(joy.Zone.Right <= layout.SafeArea.Right + 0.01f);
        Assert.True(joy.Zone.Bottom <= layout.SafeArea.Bottom + 0.01f);

        // Trigger hotzone contains the default joystick outer ring
        Assert.True(joy.DefaultCenter.X - joy.OuterRadius >= joy.Zone.X - 0.01f,
            $"Joystick left edge {joy.DefaultCenter.X - joy.OuterRadius} < Zone.X {joy.Zone.X}");
        Assert.True(joy.DefaultCenter.X + joy.OuterRadius <= joy.Zone.Right + 0.01f,
            $"Joystick right edge {joy.DefaultCenter.X + joy.OuterRadius} > Zone.Right {joy.Zone.Right}");
        Assert.True(joy.DefaultCenter.Y - joy.OuterRadius >= joy.Zone.Y - 0.01f,
            $"Joystick top edge {joy.DefaultCenter.Y - joy.OuterRadius} < Zone.Y {joy.Zone.Y}");
        Assert.True(joy.DefaultCenter.Y + joy.OuterRadius <= joy.Zone.Bottom + 0.01f,
            $"Joystick bottom edge {joy.DefaultCenter.Y + joy.OuterRadius} > Zone.Bottom {joy.Zone.Bottom}");

        // Joystick ring and trigger zone must never collide with right-side HUD slots
        var joyRingBounds = new LayoutRect(
            joy.DefaultCenter.X - joy.OuterRadius,
            joy.DefaultCenter.Y - joy.OuterRadius,
            joy.OuterRadius * 2f,
            joy.OuterRadius * 2f);
        Assert.False(RectsOverlap(joyRingBounds, layout.SettingsGearSlot));
        Assert.False(RectsOverlap(joyRingBounds, layout.ContextActionSlot));
        Assert.False(RectsOverlap(joyRingBounds, layout.InteractActionSlot));
        Assert.False(RectsOverlap(joy.Zone, layout.SettingsGearSlot));
        Assert.False(RectsOverlap(joy.Zone, layout.ContextActionSlot));
        Assert.False(RectsOverlap(joy.Zone, layout.InteractActionSlot));
    }

    private static void AssertRectInside(LayoutRect inner, LayoutRect outer)
    {
        Assert.True(inner.Width > 0f && inner.Height > 0f);
        Assert.True(inner.X >= outer.X - 0.01f, $"inner.X={inner.X} < outer.X={outer.X}");
        Assert.True(inner.Y >= outer.Y - 0.01f, $"inner.Y={inner.Y} < outer.Y={outer.Y}");
        Assert.True(inner.Right <= outer.Right + 0.01f, $"inner.Right={inner.Right} > outer.Right={outer.Right}");
        Assert.True(inner.Bottom <= outer.Bottom + 0.01f, $"inner.Bottom={inner.Bottom} > outer.Bottom={outer.Bottom}");
    }
}
