using Pal.Core.Menu;
using Xunit;

namespace Pal.Core.Tests;

// #388 (M12-8c / L4-F03 & L4-F04): menu/shop/confirm window color resolution and windowed layout.
// Ensures selected items never fall back to dark scene palette[5] (contrast inversion) and that
// shop panels stay windowed, non-overlapping, and inside the 320x200 virtual viewport.
public class MenuWindowThemeTests
{
    [Fact]
    public void ResolveUsesBrightSelectedPaletteIndexAndNeverUsesDarkPaletteFive()
    {
        var palette = CreatePalette(
            index5: new UiRgba(0.12f, 0.12f, 0.14f, 1.0f),
            index4F: new UiRgba(0.92f, 0.88f, 0.78f, 1.0f),
            indexF9: new UiRgba(1.0f, 0.86f, 0.24f, 1.0f));

        MenuWindowColors colors = MenuWindowTheme.Resolve(palette);

        Assert.Equal(palette[0x4F], colors.NormalText);
        Assert.Equal(palette[0x4F], colors.Border);
        Assert.Equal(palette[0xF9], colors.SelectedText);
        Assert.Equal(palette[0xF9], colors.SelectedCursor);
        Assert.NotEqual(palette[5], colors.SelectedText);
        Assert.True(colors.PanelBackground.A < 1.0f, "Window panel should be translucent over the scene.");
        Assert.True(MenuWindowTheme.Luminance(colors.PanelBackground) < 0.2f);
        Assert.True(MenuWindowTheme.Luminance(colors.SelectedText) >= 0.55f);
        Assert.True(colors.SelectedRowFill.A is > 0.1f and < 0.4f);
    }

    [Fact]
    public void ResolveFallsBackToBrightGoldWhenSceneHighlightIsDarkOrIndistinguishable()
    {
        // Reproduces L4-F04: scene palette where palette[5] is dark gray and palette[0xF9] is dark.
        var darkHighlightPalette = CreatePalette(
            index5: new UiRgba(0.10f, 0.10f, 0.12f, 1.0f),
            index4F: new UiRgba(0.90f, 0.87f, 0.76f, 1.0f),
            indexF9: new UiRgba(0.15f, 0.14f, 0.12f, 1.0f));

        MenuWindowColors darkResolved = MenuWindowTheme.Resolve(darkHighlightPalette);

        Assert.Equal(MenuWindowTheme.DefaultSelectedHighlight, darkResolved.SelectedText);
        Assert.Equal(MenuWindowTheme.DefaultSelectedHighlight, darkResolved.SelectedCursor);
        Assert.True(MenuWindowTheme.Luminance(darkResolved.SelectedText) >= MenuWindowTheme.Luminance(darkResolved.NormalText) * 0.9f);

        // When palette[0xF9] is identical to palette[0x4F], fallback guarantees visual distinction.
        var sameColorPalette = CreatePalette(
            index5: new UiRgba(0.10f, 0.10f, 0.12f, 1.0f),
            index4F: new UiRgba(0.92f, 0.90f, 0.86f, 1.0f),
            indexF9: new UiRgba(0.92f, 0.90f, 0.86f, 1.0f));

        MenuWindowColors sameResolved = MenuWindowTheme.Resolve(sameColorPalette);

        Assert.Equal(MenuWindowTheme.DefaultSelectedHighlight, sameResolved.SelectedText);
        Assert.NotEqual(sameResolved.NormalText, sameResolved.SelectedText);
    }

    [Fact]
    public void ResolveHandlesEmptyOrDarkNormalPaletteWithHighContrastDefaults()
    {
        MenuWindowColors emptyResolved = MenuWindowTheme.Resolve([]);

        Assert.Equal(MenuWindowTheme.DefaultPanelBackground, emptyResolved.PanelBackground);
        Assert.Equal(MenuWindowTheme.DefaultBorderAndText, emptyResolved.NormalText);
        Assert.Equal(MenuWindowTheme.DefaultSelectedHighlight, emptyResolved.SelectedText);

        var darkAllPalette = CreatePalette(
            index5: new UiRgba(0.05f, 0.05f, 0.05f, 1.0f),
            index4F: new UiRgba(0.10f, 0.10f, 0.10f, 1.0f),
            indexF9: new UiRgba(0.10f, 0.10f, 0.10f, 1.0f));

        MenuWindowColors darkAllResolved = MenuWindowTheme.Resolve(darkAllPalette);

        Assert.Equal(MenuWindowTheme.DefaultBorderAndText, darkAllResolved.NormalText);
        Assert.Equal(MenuWindowTheme.DefaultSelectedHighlight, darkAllResolved.SelectedText);
    }

    [Fact]
    public void ShopLayoutIsWindowedNonOverlappingAndCentersItemPreview()
    {
        ShopWindowLayout layout = ShopWindowLayout.Compute(
            rowCount: 6,
            selectedIndex: 2,
            statusLineCount: 2,
            itemWidth: 32,
            itemHeight: 32);

        // Windowed overlay: none of the panels covers the full 320x200 viewport.
        Assert.True(layout.ListPanel.X > 0 && layout.ListPanel.Y > 0);
        Assert.True(layout.ListPanel.Width < ShopWindowLayout.VirtualWidth);
        Assert.True(layout.ListPanel.Height < ShopWindowLayout.VirtualHeight);
        Assert.True(layout.ListPanel.Right <= ShopWindowLayout.VirtualWidth);
        Assert.True(layout.ListPanel.Bottom <= ShopWindowLayout.VirtualHeight);

        Assert.NotNull(layout.PreviewPanel);
        UiRect preview = layout.PreviewPanel.Value;
        Assert.True(preview.X >= layout.ListPanel.Right, "Preview panel must not overlap item list.");
        Assert.True(preview.Right <= ShopWindowLayout.VirtualWidth);
        Assert.True(layout.ItemBitmapX >= preview.X && layout.ItemBitmapX + 32 <= preview.Right);
        Assert.True(layout.ItemBitmapY >= preview.Y && layout.ItemBitmapY + 32 <= preview.Bottom);

        Assert.True(layout.StatusPanel.X >= layout.ListPanel.Right, "Status panel must not overlap item list.");
        Assert.True(layout.StatusPanel.Y >= preview.Bottom, "Status panel must sit cleanly below preview panel.");
        Assert.True(layout.StatusPanel.Right <= ShopWindowLayout.VirtualWidth);
        Assert.True(layout.StatusPanel.Bottom <= ShopWindowLayout.VirtualHeight);

        Assert.Equal(0, layout.FirstVisibleRow);
        Assert.Equal(6, layout.VisibleRowCount);
    }

    [Fact]
    public void ShopLayoutScrollsWindowWhenRowsExceedMaxVisibleRows()
    {
        ShopWindowLayout layout = ShopWindowLayout.Compute(
            rowCount: 14,
            selectedIndex: 11,
            statusLineCount: 2,
            itemWidth: 0,
            itemHeight: 0);

        Assert.Null(layout.PreviewPanel);
        Assert.Equal(ShopWindowLayout.MaxVisibleRows, layout.VisibleRowCount);
        Assert.True(layout.FirstVisibleRow <= 11);
        Assert.True(11 < layout.FirstVisibleRow + layout.VisibleRowCount);
        Assert.True(layout.ListPanel.Bottom <= ShopWindowLayout.VirtualHeight);
        Assert.Equal(layout.ListPanel.Y, layout.StatusPanel.Y);
    }

    private static UiRgba[] CreatePalette(UiRgba index5, UiRgba index4F, UiRgba indexF9)
    {
        var palette = new UiRgba[256];
        for (int i = 0; i < palette.Length; i++)
            palette[i] = new UiRgba(0f, 0f, 0f, 1f);
        palette[5] = index5;
        palette[0x4F] = index4F;
        palette[0xF9] = indexF9;
        return palette;
    }
}
