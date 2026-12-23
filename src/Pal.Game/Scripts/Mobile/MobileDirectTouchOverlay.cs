using System;
using System.Collections.Generic;
using Godot;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Mobile;

/// <summary>Contextual lightweight pixel-art pagination &amp; shop-tab strip rendered on Android (<c>320×200</c>
/// logical canvas) during system menu lists and shop lists (#665; top-right Back/Skip buttons migrated to
/// outer pure-graphic HD icons in <see cref="Pal.Game.UI.PalMobileOuterHud"/> in #709).</summary>
public sealed partial class MobileDirectTouchOverlay : Node2D
{
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte ActiveTextPaletteIndex = 0x2C;
    public const byte MutedTextPaletteIndex = 0x1A;

    /// <summary>Bottom-right pagination buttons for 256-slot bag, magic grid, and long shop lists.</summary>
    public static readonly Rect2I DefaultPagePrevRect = new(240, 178, 36, 18);
    public static readonly Rect2I DefaultPageNextRect = new(280, 178, 36, 18);

    /// <summary>Shop Buy/Sell mode tabs placed in the open band between item preview and cash box.</summary>
    public static readonly Rect2I DefaultShopBuyTabRect = new(8, 72, 36, 16);
    public static readonly Rect2I DefaultShopSellTabRect = new(48, 72, 36, 16);

    private readonly record struct ButtonVisual(Rect2I Rect, string Label, bool Highlighted, bool Enabled);

    private readonly PalUiLutContext lutContext;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;
    private readonly List<ButtonVisual> activeButtons = new(4);

    private PalDialogueFont? boundFont;
    private float hudAlpha = 0.8f;

    public bool ArePageButtonsVisible { get; private set; }
    public Rect2I PagePrevButtonRect => DefaultPagePrevRect;
    public Rect2I PageNextButtonRect => DefaultPageNextRect;

    public bool AreShopTabsVisible { get; private set; }
    public bool IsShopBuyTabActive { get; private set; }
    public bool IsShopBuyTabEnabled { get; private set; }
    public Rect2I ShopBuyTabRect => DefaultShopBuyTabRect;
    public Rect2I ShopSellTabRect => DefaultShopSellTabRect;

    public MobileDirectTouchOverlay(PalUiLutContext sharedLutContext)
    {
        ArgumentNullException.ThrowIfNull(sharedLutContext);
        Name = "MobileDirectTouchOverlay";
        ZIndex = 220;
        TextureFilter = TextureFilterEnum.Nearest;
        Visible = false;

        lutContext = sharedLutContext;
        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "MobileDirectTouchText",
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

    public void BindFont(PalDialogueFont? font) => boundFont = font;

    public void SetOpacityPercent(int opacityPercent)
    {
        float clamped = Math.Clamp(opacityPercent, 40, 100) / 100f;
        if (Math.Abs(hudAlpha - clamped) < 0.001f)
            return;
        hudAlpha = clamped;
        Modulate = new Color(1f, 1f, 1f, hudAlpha);
        QueueRedraw();
    }

    public void Present(
        bool showPageButtons = false,
        string pagePrevLabel = "PG-",
        string pageNextLabel = "PG+",
        bool showShopTabs = false,
        bool shopBuyActive = true,
        bool shopBuyEnabled = true,
        string shopBuyLabel = "BUY",
        string shopSellLabel = "SELL")
    {
        ArePageButtonsVisible = showPageButtons;
        AreShopTabsVisible = showShopTabs;
        IsShopBuyTabActive = shopBuyActive;
        IsShopBuyTabEnabled = shopBuyEnabled;

        activeButtons.Clear();
        textBuffer.Clear();

        if (showPageButtons)
        {
            AddButton(DefaultPagePrevRect, pagePrevLabel, highlighted: false, enabled: true);
            AddButton(DefaultPageNextRect, pageNextLabel, highlighted: false, enabled: true);
        }

        if (showShopTabs)
        {
            AddButton(DefaultShopBuyTabRect, shopBuyLabel, highlighted: shopBuyActive, enabled: shopBuyEnabled);
            AddButton(DefaultShopSellTabRect, shopSellLabel, highlighted: !shopBuyActive, enabled: true);
        }

        Visible = activeButtons.Count > 0;
        Modulate = new Color(1f, 1f, 1f, hudAlpha);
        textBuffer.Commit();
        QueueRedraw();
    }

    public void HideOverlay()
    {
        if (!Visible && activeButtons.Count == 0)
            return;
        ArePageButtonsVisible = false;
        AreShopTabsVisible = false;
        activeButtons.Clear();
        textBuffer.Clear();
        textBuffer.Commit();
        Visible = false;
        QueueRedraw();
    }

    public bool HitTestPagePrev(Vector2 point) =>
        ArePageButtonsVisible && DefaultPagePrevRect.HasPoint(new Vector2I((int)point.X, (int)point.Y));

    public bool HitTestPageNext(Vector2 point) =>
        ArePageButtonsVisible && DefaultPageNextRect.HasPoint(new Vector2I((int)point.X, (int)point.Y));

    public bool HitTestShopBuyTab(Vector2 point) =>
        AreShopTabsVisible && DefaultShopBuyTabRect.HasPoint(new Vector2I((int)point.X, (int)point.Y));

    public bool HitTestShopSellTab(Vector2 point) =>
        AreShopTabsVisible && DefaultShopSellTabRect.HasPoint(new Vector2I((int)point.X, (int)point.Y));

    public override void _Draw()
    {
        if (!Visible || activeButtons.Count == 0)
            return;

        for (int i = 0; i < activeButtons.Count; i++)
        {
            ButtonVisual btn = activeButtons[i];
            var rect = new Rect2(btn.Rect.Position.X, btn.Rect.Position.Y, btn.Rect.Size.X, btn.Rect.Size.Y);
            Color fill = btn.Highlighted
                ? new Color(0.18f, 0.14f, 0.05f, 0.82f)
                : new Color(0.06f, 0.08f, 0.14f, 0.72f);
            Color border = !btn.Enabled
                ? new Color(0.45f, 0.45f, 0.48f, 0.65f)
                : (btn.Highlighted
                    ? new Color(0.98f, 0.82f, 0.28f, 0.95f)
                    : new Color(0.84f, 0.88f, 0.96f, 0.85f));
            DrawRect(rect, fill, filled: true);
            DrawRect(rect, border, filled: false, width: 1f);
        }
    }

    private void AddButton(Rect2I rect, string label, bool highlighted, bool enabled)
    {
        activeButtons.Add(new ButtonVisual(rect, label, highlighted, enabled));
        if (boundFont is null || string.IsNullOrEmpty(label) || !CanRenderAllRunes(boundFont, label))
            return;

        int textWidth = MeasureWidth(boundFont, label);
        int textX = rect.Position.X + Math.Max(1, (rect.Size.X - textWidth) / 2);
        int textY = rect.Position.Y + Math.Max(0, (rect.Size.Y - boundFont.LineHeight) / 2);
        byte colorIndex = !enabled
            ? MutedTextPaletteIndex
            : (highlighted ? ActiveTextPaletteIndex : NormalTextPaletteIndex);
        textBuffer.DrawText(boundFont, label, textX, textY, colorIndex);
    }

    private static bool CanRenderAllRunes(PalDialogueFont font, string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (!font.HasGlyph(rune.Value))
                return false;
        }
        return true;
    }

    private static int MeasureWidth(PalDialogueFont font, string text)
    {
        int width = 0;
        foreach (var rune in text.EnumerateRunes())
            width += font.GetGlyph(rune.Value).Width;
        return width;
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
