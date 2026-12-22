using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Menu;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.UI;

/// <summary>Route C native shop presentation (#418 / M14-7 Batch U3).
/// Renders buy/sell lists via <c>gpSpriteUI 9..17</c> + cursor <c>69</c>, cash/owned/price boxes via
/// <c>gpSpriteUI 44..46</c> + yellow digits <c>19..28</c>, item preview via <c>gpSpriteUI 70</c> + RG8
/// <c>BALL</c> bitmap, and confirm sub-dialog via side-by-side <c>44..46</c> boxes with 6px shadow
/// and <c>0xF9..0xFE</c> blinking selection. Zero <c>DrawRect</c> placeholder borders or fallback fonts.</summary>
public sealed partial class PalShopView : Node2D
{
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte HighlightTextPaletteIndex = SelectedBlinkClock.SentinelPaletteIndex;

    private readonly PalUiLutContext lutContext;
    private readonly PalUiBoxLayer boxLayer;
    private readonly PalIndexedDrawLayer sliceLayer;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;

    private readonly List<PalUiBoxDrawPlan> activeBoxPlans = new();
    private readonly List<(int Index, Rect2I Rect)> visibleRowRects = new();
    private readonly Dictionary<int, ImageTexture> ballRg8Cache = new();

    private ExplorationShopSession? shop;
    private PalUiSpriteSheet? uiSpriteSheet;
    private IReadOnlyDictionary<int, PalSprite>? itemBitmaps;
    private (int ObjectId, int Bitmap, PalFrame Frame)? presentedItemBitmap;

    public IReadOnlyList<PalUiBoxDrawPlan> ActiveBoxPlans => activeBoxPlans;
    public int? RenderedCursorFrame { get; private set; }
    public bool HasItemPreviewBox70 { get; private set; }
    public int RenderedNumberDigitCount { get; private set; }
    public int ConfirmBoxCount { get; private set; }
    public int SelectedBlinkSlot { get; private set; }
    public PalUiLutContext LutContext => lutContext;
    public PalIndexedTextBuffer TextBuffer => textBuffer;
    /// <summary>Logical 320x200 hit-test rectangles for currently visible shop rows.</summary>
    public IReadOnlyList<(int Index, Rect2I Rect)> VisibleRowRects => visibleRowRects;
    /// <summary>Total row count of the currently presented buy or sell list.</summary>
    public int LastTotalRowCount { get; private set; }
    /// <summary>Logical 320x200 hit-test rectangle for the No confirm box.</summary>
    public Rect2I ConfirmNoRect => new(92, 118, 60, 26);
    /// <summary>Logical 320x200 hit-test rectangle for the Yes confirm box.</summary>
    public Rect2I ConfirmYesRect => new(166, 118, 60, 26);

    /// <summary>Hit-tests a logical 320x200 touch point against the visible shop rows.</summary>
    public bool TryHitTestVisibleRow(Vector2 point, out int index)
    {
        var pt = new Vector2I((int)point.X, (int)point.Y);
        for (int i = 0; i < visibleRowRects.Count; i++)
        {
            if (visibleRowRects[i].Rect.HasPoint(pt))
            {
                index = visibleRowRects[i].Index;
                return true;
            }
        }
        index = -1;
        return false;
    }

    /// <summary>The selected row's presented BALL bitmap (object id, bitmap word, frame size);
    /// null while no row is selected or the binding carries empty-chunk word 0.</summary>
    public (int ObjectId, int Bitmap, int Width, int Height)? PresentedItemBitmap =>
        presentedItemBitmap is { } bitmap ? (bitmap.ObjectId, bitmap.Bitmap, bitmap.Frame.Width, bitmap.Frame.Height) : null;

    public PalShopView(PalUiLutContext sharedLutContext)
    {
        ArgumentNullException.ThrowIfNull(sharedLutContext);
        Name = "PalShopView";
        TextureFilter = TextureFilterEnum.Nearest;

        lutContext = sharedLutContext;

        boxLayer = new PalUiBoxLayer { Name = "ShopBoxLayer" };
        boxLayer.BindLutContext(lutContext);
        AddChild(boxLayer);

        sliceLayer = new PalIndexedDrawLayer
        {
            Name = "ShopSliceLayer",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = lutContext.SharedDefaultMaterial,
        };
        AddChild(sliceLayer);

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "ShopIndexedText",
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

    public void BindResources(PalUiSpriteSheet? uiSheet)
    {
        uiSpriteSheet = uiSheet;
    }

    /// <summary>Publishes the shop session's current state into Route C layers. Composition and strict
    /// bitmap glyph validation happen here so any missing glyph fails closed before rendering.</summary>
    public void Present(
        ExplorationShopSession shop,
        PalDialogueFont font,
        Color[] palette,
        IReadOnlyDictionary<int, PalSprite>? itemBitmaps = null,
        uint nowMs = 0)
    {
        ArgumentNullException.ThrowIfNull(shop);
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(palette);
        if (palette.Length != 256)
            throw new InvalidDataException("Shop rendering requires the active 256-color scene palette.");

        this.shop = shop;
        this.itemBitmaps = itemBitmaps;
        SelectedBlinkSlot = SelectedBlinkClock.ComputeSlot(nowMs);
        lutContext.SetSelectedBlinkSlot(SelectedBlinkSlot);

        activeBoxPlans.Clear();
        visibleRowRects.Clear();
        LastTotalRowCount = 0;
        RenderedCursorFrame = null;
        HasItemPreviewBox70 = false;
        RenderedNumberDigitCount = 0;
        ConfirmBoxCount = 0;
        presentedItemBitmap = null;
        textBuffer.Clear();
        var slices = new List<(Texture2D Texture, Vector2 Position)>();

        if (shop.Mode == ExplorationShopMode.Closed)
        {
            CommitLayers(slices);
            return;
        }
        var sheet = uiSpriteSheet
            ?? throw new InvalidOperationException("PalShopView requires bound gpSpriteUI (PalUiSpriteSheet) before presenting.");

        bool isBuyMode = shop.Mode is ExplorationShopMode.BuyList or ExplorationShopMode.BuyConfirm;
        bool isConfirm = shop.Mode is ExplorationShopMode.BuyConfirm or ExplorationShopMode.SellConfirm;

        string[] lines;
        int selectedIndex;
        string[] statusLabels;
        int[] statusValues;

        if (isBuyMode)
        {
            var rows = shop.BuyRowsView();
            selectedIndex = shop.SelectedBuyItem;
            lines = rows.Select(r => $"{r.Name} {r.Price}").ToArray();
            var status = shop.BuyStatusView();
            statusLabels = [status.CashLabel, status.OwnedLabel];
            statusValues = [(int)Math.Min(status.Cash, int.MaxValue), status.Owned];
            presentedItemBitmap = ResolveItemBitmap(rows[selectedIndex].ObjectId, rows[selectedIndex].Bitmap);
        }
        else
        {
            var rows = shop.SellRowsView();
            selectedIndex = shop.SelectedSellItem;
            lines = rows.Select(r => $"{r.Name} X{r.Amount} {r.Price}").ToArray();
            var status = shop.SellStatusView();
            if (rows.Count == 0)
            {
                statusLabels = [status.CashLabel];
                statusValues = [(int)Math.Min(status.Cash, int.MaxValue)];
                presentedItemBitmap = null;
            }
            else
            {
                statusLabels = [status.CashLabel, status.PriceLabel];
                statusValues = [(int)Math.Min(status.Cash, int.MaxValue), status.Price];
                presentedItemBitmap = ResolveItemBitmap(rows[selectedIndex].ObjectId, rows[selectedIndex].Bitmap);
            }
        }

        string confirmNoText = "";
        string confirmYesText = "";
        int confirmIndex = 0;
        if (isConfirm)
        {
            var confirm = shop.ConfirmView();
            confirmNoText = confirm.NoLabel;
            confirmYesText = confirm.YesLabel;
            confirmIndex = confirm.SelectedIndex;
        }

        PalMenuView.ValidateTexts(font, lines.Concat(statusLabels).Append(confirmNoText).Append(confirmYesText));

        // 1. Buy/Sell list box (gpSpriteUI 9..17) + cursor 69
        activeBoxPlans.Add(PalUiBoxDrawer.BuildNineSlicePlan(sheet, new Vector2I(100, 8), rows: 9, columns: 12, style: 1));

        LastTotalRowCount = lines.Length;
        int firstVisible = Math.Max(0, selectedIndex - 4);
        int visibleCount = Math.Min(9, Math.Max(0, lines.Length - firstVisible));
        for (int v = 0; v < visibleCount; v++)
        {
            int idx = firstVisible + v;
            bool isSel = idx == selectedIndex;
            int y = 16 + v * 16;
            visibleRowRects.Add((idx, new Rect2I(100, y, 192, 16)));
            if (isSel)
            {
                RenderedCursorFrame = PalUiSpriteSheet.CursorActive;
                var cursor = sheet.GetSlice(PalUiSpriteSheet.CursorActive);
                slices.Add((cursor.Texture, new Vector2(108, y + 4)));
            }
            textBuffer.DrawText(font, lines[idx], 120, y, isSel ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
        }

        // 2. Item preview box (gpSpriteUI 70) + RG8 BALL bitmap
        var previewSlice = sheet.GetSlice(PalUiSpriteSheet.ItemPreviewBox);
        slices.Add((previewSlice.Texture, new Vector2(14, 12)));
        HasItemPreviewBox70 = true;
        if (presentedItemBitmap is { } itemBitmap)
            slices.Add((GetOrCreateBallTexture(itemBitmap.ObjectId, itemBitmap.Frame), new Vector2(22, 18)));

        // 3. Cash / Owned / Price single-line boxes (gpSpriteUI 44..46) + yellow digits (19..28)
        for (int i = 0; i < statusLabels.Length; i++)
        {
            int y = 96 + i * 34;
            // Both buy and sell put cash first; owned quantity and price retain their five slots.
            bool isCash = i == 0;
            activeBoxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(sheet, new Vector2I(8, y), length: isCash ? 5 : 4));
            textBuffer.DrawText(font, statusLabels[i], 14, y + 4, NormalTextPaletteIndex);
            EmitYellowDigits(statusValues[i], isCash ? 6 : 5, 50, y + 8, slices);
        }

        // 4. Side-by-side 44..46 confirm boxes with 6px shadow
        if (isConfirm)
        {
            var leftRect = new Rect2I(92, 118, 60, 26);
            var rightRect = new Rect2I(166, 118, 60, 26);
            activeBoxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(sheet, leftRect.Position, length: 3, PalUiBoxDrawer.DefaultShadowOffset));
            activeBoxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(sheet, rightRect.Position, length: 3, PalUiBoxDrawer.DefaultShadowOffset));
            ConfirmBoxCount = 2;
            textBuffer.DrawText(font, confirmNoText, leftRect.Position.X + 12, leftRect.Position.Y + 4,
                confirmIndex == 0 ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
            textBuffer.DrawText(font, confirmYesText, rightRect.Position.X + 12, rightRect.Position.Y + 4,
                confirmIndex == 1 ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
        }

        CommitLayers(slices);
    }

    private void CommitLayers(List<(Texture2D Texture, Vector2 Position)> slices)
    {
        boxLayer.SetPlans(activeBoxPlans);
        sliceLayer.SetCommands(slices.ToArray());
        textBuffer.Commit();
    }

    private void EmitYellowDigits(int value, int maxDigits, int originX, int originY, List<(Texture2D, Vector2)> slices)
    {
        var sheet = uiSpriteSheet
            ?? throw new InvalidOperationException("PalShopView requires bound gpSpriteUI (PalUiSpriteSheet).");
        int clamped = Math.Clamp(value, 0, maxDigits == 6 ? 999999 : 99999);
        Span<int> digits = stackalloc int[maxDigits];
        int count = 0;
        do
        {
            digits[count++] = clamped % 10;
            clamped /= 10;
        } while (clamped > 0 && count < maxDigits);

        int start = Math.Max(0, maxDigits - count);
        for (int i = 0; i < count; i++)
        {
            int d = digits[count - 1 - i];
            var slice = sheet.GetSlice(PalUiSpriteSheet.YellowDigitsStart + d);
            slices.Add((slice.Texture, new Vector2(originX + (start + i) * 6, originY)));
            RenderedNumberDigitCount++;
        }
    }

    private (int ObjectId, int Bitmap, PalFrame Frame)? ResolveItemBitmap(int objectId, int bitmap)
    {
        if (bitmap == 0) return null;
        if (itemBitmaps is null || !itemBitmaps.TryGetValue(objectId, out PalSprite? sprite))
            throw new InvalidDataException($"Shop object {objectId} bitmap {bitmap} has no prepared native item bitmap.");
        var frame = sprite.Frames.FirstOrDefault(candidate => candidate.Index == 0)
            ?? throw new InvalidDataException($"BALL chunk {bitmap} has no frame for shop object {objectId}.");
        return (objectId, bitmap, frame);
    }

    private ImageTexture GetOrCreateBallTexture(int objectId, PalFrame frame)
    {
        if (ballRg8Cache.TryGetValue(objectId, out var cached))
            return cached;
        var tex = PalIndexedTextureFactory.CreateRg8FromFrame(frame);
        ballRg8Cache[objectId] = tex;
        return tex;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ballRg8Cache.Clear();
            textBuffer.Dispose();
        }
        base.Dispose(disposing);
    }
}
