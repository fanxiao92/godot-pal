using System;

namespace Pal.Core.Menu;

/// <summary>Engine-agnostic normalized RGBA color used by menu/shop/confirm window theming.</summary>
public readonly record struct UiRgba(float R, float G, float B, float A);

/// <summary>Engine-agnostic integer rectangle in the 320x200 PAL virtual viewport.</summary>
public readonly record struct UiRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>Resolved high-contrast 98-style window colors for shop and confirm overlays.</summary>
public readonly record struct MenuWindowColors(
    UiRgba PanelBackground,
    UiRgba Border,
    UiRgba NormalText,
    UiRgba SelectedText,
    UiRgba SelectedCursor,
    UiRgba SelectedRowFill,
    UiRgba TextShadow);

/// <summary>Resolves 98-style menu/shop/confirm window colors from the active 256-color scene
/// palette (reference ui.h MENUITEM_COLOR = 0x4F, MENUITEM_COLOR_SELECTED_FIRST = 0xF9) with
/// luminance and distinction guards so selected rows never invert contrast against dark panels
/// or fall back to dark scene indices like palette[5].</summary>
public static class MenuWindowTheme
{
    public const int NormalTextPaletteIndex = 0x4F;
    public const int SelectedTextPaletteIndex = 0xF9;
    public const int RowHeight = 18;

    public static readonly UiRect ConfirmPanel = new(112, 96, 96, 44);
    public static readonly UiRgba DefaultPanelBackground = new(0.08f, 0.09f, 0.18f, 0.90f);
    public static readonly UiRgba DefaultBorderAndText = new(0.95f, 0.95f, 0.92f, 1.0f);
    public static readonly UiRgba DefaultSelectedHighlight = new(1.0f, 0.85f, 0.2f, 1.0f);
    public static readonly UiRgba DefaultShadow = new(0.0f, 0.0f, 0.0f, 1.0f);

    private const float MinNormalLuminance = 0.45f;
    private const float MinSelectedLuminance = 0.55f;
    private const float MinSelectedToNormalLuminanceRatio = 0.85f;
    private const float MinHighlightColorDistance = 0.22f;
    private const float SelectedRowFillAlpha = 0.22f;

    public static float Luminance(UiRgba color) =>
        0.2126f * color.R + 0.7152f * color.G + 0.0722f * color.B;

    public static MenuWindowColors Resolve(ReadOnlySpan<UiRgba> palette)
    {
        UiRgba normalText = DefaultBorderAndText;
        if (palette.Length == 256)
        {
            UiRgba candidateNormal = palette[NormalTextPaletteIndex] with { A = 1.0f };
            if (Luminance(candidateNormal) >= MinNormalLuminance)
                normalText = candidateNormal;
        }

        UiRgba selectedText = DefaultSelectedHighlight;
        if (palette.Length == 256)
        {
            UiRgba candidateSelected = palette[SelectedTextPaletteIndex] with { A = 1.0f };
            float selectedLum = Luminance(candidateSelected);
            float normalLum = Luminance(normalText);
            if (selectedLum >= MinSelectedLuminance
                && selectedLum >= normalLum * MinSelectedToNormalLuminanceRatio
                && RgbDistance(candidateSelected, normalText) >= MinHighlightColorDistance)
            {
                selectedText = candidateSelected;
            }
        }

        UiRgba rowFill = selectedText with { A = SelectedRowFillAlpha };
        return new MenuWindowColors(
            PanelBackground: DefaultPanelBackground,
            Border: normalText,
            NormalText: normalText,
            SelectedText: selectedText,
            SelectedCursor: selectedText,
            SelectedRowFill: rowFill,
            TextShadow: DefaultShadow);
    }

    private static float RgbDistance(UiRgba a, UiRgba b)
    {
        float dr = a.R - b.R;
        float dg = a.G - b.G;
        float db = a.B - b.B;
        return MathF.Sqrt(dr * dr + dg * dg + db * db);
    }
}

/// <summary>Windowed multi-panel shop layout in the 320x200 virtual viewport. Leaves surrounding
/// scene space visible while separating the item list, optional item bitmap preview, cash/status
/// panel, and buy/sell confirm sub-box without overlap.</summary>
public readonly record struct ShopWindowLayout(
    UiRect ListPanel,
    UiRect? PreviewPanel,
    int ItemBitmapX,
    int ItemBitmapY,
    UiRect StatusPanel,
    int FirstVisibleRow,
    int VisibleRowCount)
{
    public const int VirtualWidth = 320;
    public const int VirtualHeight = 200;
    public const int MaxVisibleRows = 9;
    public const int RowHeight = MenuWindowTheme.RowHeight;

    public static ShopWindowLayout Compute(
        int rowCount,
        int selectedIndex,
        int statusLineCount,
        int itemWidth,
        int itemHeight)
    {
        int clampedRows = Math.Max(0, rowCount);
        int visibleCount = Math.Min(clampedRows, MaxVisibleRows);
        int maxFirst = Math.Max(0, clampedRows - MaxVisibleRows);
        int clampedSelected = clampedRows > 0 ? Math.Clamp(selectedIndex, 0, clampedRows - 1) : 0;
        int firstVisible = clampedRows > MaxVisibleRows
            ? Math.Clamp(clampedSelected - MaxVisibleRows + 1, 0, maxFirst)
            : 0;

        int listDisplayRows = Math.Max(visibleCount, 1);
        var listPanel = new UiRect(10, 10, 182, listDisplayRows * RowHeight + 12);

        const int rightColumnX = 200;
        const int rightColumnWidth = 110;

        UiRect? previewPanel = null;
        int bitmapX = 0;
        int bitmapY = 0;
        int statusY = 10;

        if (itemWidth > 0 && itemHeight > 0)
        {
            int previewHeight = Math.Max(52, itemHeight + 12);
            var preview = new UiRect(rightColumnX, 10, rightColumnWidth, previewHeight);
            previewPanel = preview;
            bitmapX = preview.X + (preview.Width - itemWidth) / 2;
            bitmapY = preview.Y + (preview.Height - itemHeight) / 2;
            statusY = preview.Bottom + 8;
        }

        int statusLines = Math.Max(statusLineCount, 1);
        var statusPanel = new UiRect(rightColumnX, statusY, rightColumnWidth, statusLines * RowHeight + 12);

        return new ShopWindowLayout(
            ListPanel: listPanel,
            PreviewPanel: previewPanel,
            ItemBitmapX: bitmapX,
            ItemBitmapY: bitmapY,
            StatusPanel: statusPanel,
            FirstVisibleRow: firstVisible,
            VisibleRowCount: visibleCount);
    }
}
