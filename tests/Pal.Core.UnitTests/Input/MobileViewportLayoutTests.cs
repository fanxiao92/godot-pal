using Pal.Core.Input;
using Pal.Core.Settings;
using Xunit;

namespace Pal.Core.UnitTests.Input;

public sealed class MobileViewportLayoutTests
{
    [Fact]
    public void Phone_19_5_by_9_with_left_cutout_centers_16_10_game_rect_and_places_controls_in_safe_pillarboxes()
    {
        // Samsung S24-class 2340x1080 landscape with 110px left camera cutout and 40px bottom gesture bar.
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

        // Left joystick ring sits strictly inside left safe-area pillarbox (avoids 110px cutout, bottom bar, and game rect)
        MobileJoystickRegion joy = layout.LeftJoystick;
        Assert.True(joy.DefaultCenter.X - joy.OuterRadius >= safeArea.X);
        Assert.True(joy.DefaultCenter.X + joy.OuterRadius <= layout.GameRect.X);
        Assert.True(joy.DefaultCenter.Y - joy.OuterRadius >= safeArea.Y);
        Assert.True(joy.DefaultCenter.Y + joy.OuterRadius <= safeArea.Y + safeArea.Height);
        Assert.True(joy.Zone.X >= safeArea.X);
        Assert.True(joy.Zone.Bottom <= safeArea.Y + safeArea.Height);

        // Right-side icon slots sit strictly inside right safe-area pillarbox, non-overlapping, and avoid bottom bar
        AssertRectInside(layout.SettingsGearSlot, layout.SafeArea);
        AssertRectInside(layout.ContextActionSlot, layout.SafeArea);
        AssertRectInside(layout.InteractActionSlot, layout.SafeArea);
        Assert.True(layout.SettingsGearSlot.X >= layout.GameRect.Right);
        Assert.True(layout.ContextActionSlot.X >= layout.GameRect.Right);
        Assert.True(layout.InteractActionSlot.X >= layout.GameRect.Right);
        Assert.True(layout.SettingsGearSlot.Bottom < layout.ContextActionSlot.Y);
        Assert.True(layout.ContextActionSlot.Bottom < layout.InteractActionSlot.Y);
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

    private static void AssertControlsInsideSafeArea(MobileViewportLayoutResult layout)
    {
        AssertRectInside(layout.SettingsGearSlot, layout.SafeArea);
        AssertRectInside(layout.ContextActionSlot, layout.SafeArea);
        AssertRectInside(layout.InteractActionSlot, layout.SafeArea);
        Assert.True(layout.SettingsGearSlot.Bottom < layout.ContextActionSlot.Y);
        Assert.True(layout.ContextActionSlot.Bottom < layout.InteractActionSlot.Y);

        MobileJoystickRegion joy = layout.LeftJoystick;
        Assert.True(joy.DefaultCenter.X - joy.OuterRadius >= layout.SafeArea.X);
        Assert.True(joy.DefaultCenter.X + joy.OuterRadius <= layout.SafeArea.Right);
        Assert.True(joy.DefaultCenter.Y - joy.OuterRadius >= layout.SafeArea.Y);
        Assert.True(joy.DefaultCenter.Y + joy.OuterRadius <= layout.SafeArea.Bottom);
        Assert.True(joy.Zone.X >= layout.SafeArea.X);
        Assert.True(joy.Zone.Y >= layout.SafeArea.Y);
        Assert.True(joy.Zone.Right <= layout.SafeArea.Right);
        Assert.True(joy.Zone.Bottom <= layout.SafeArea.Bottom);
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
