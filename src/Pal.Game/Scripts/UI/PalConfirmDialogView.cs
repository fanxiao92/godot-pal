using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Menu;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.UI;

/// <summary>Route C authentic WIN95 0x000A confirm dialog (uigame.c PAL_ConfirmMenu, #416 / M14-5 Batch U1).
/// Renders two side-by-side single-line boxes (<c>gpSpriteUI 44..46</c>) with 6px drop shadow for
/// No (left) and Yes (right), with 0xF9..0xFE 6-color blinking selected text via shared LUT.</summary>
public sealed partial class PalConfirmDialogView : Node2D
{
    public const byte NormalTextPaletteIndex = 0x4F;
    public const int NoBoxX = 112;
    public const int YesBoxX = 184;
    public const int BoxY = 100;
    public const int BoxMidTiles = 2;
    private const int TextOffsetX = 12;
    private const int TextOffsetY = 9;

    private readonly PalUiLutContext lutContext;
    private readonly bool ownsLutContext;
    private readonly PalUiBoxLayer boxLayer;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;
    private readonly List<PalUiBoxDrawPlan> boxPlans = new(2);

    private bool isActive;
    private PalDialogueFont? font;
    private PalUiSpriteSheet? uiSheet;

    /// <summary>True while the confirm box is actively presented and visible.</summary>
    public bool IsShown => Visible && isActive;
    /// <summary>Currently highlighted choice (true = Yes, false = No).</summary>
    public bool SelectionIsYes { get; private set; } = true;
    /// <summary>Localized label rendered on the left No box.</summary>
    public string NoLabel { get; private set; } = "";
    /// <summary>Localized label rendered on the right Yes box.</summary>
    public string YesLabel { get; private set; } = "";
    /// <summary>Computed side-by-side 44..46 single-line box plans (empty when no UI sprite sheet is bound).</summary>
    public IReadOnlyList<PalUiBoxDrawPlan> BoxPlans => boxPlans;
    public PalUiLutContext LutContext => lutContext;
    public PalIndexedTextBuffer TextBuffer => textBuffer;
    public int SelectedBlinkSlot => lutContext.SelectedBlinkSlot;

    public PalConfirmDialogView() : this(null) { }

    public PalConfirmDialogView(PalUiLutContext? sharedLutContext)
    {
        Name = "PalConfirmDialogView";
        ZIndex = 210;
        TextureFilter = TextureFilterEnum.Nearest;
        Visible = false;

        ownsLutContext = sharedLutContext is null;
        lutContext = sharedLutContext ?? new PalUiLutContext();

        boxLayer = new PalUiBoxLayer { Name = "ConfirmBoxLayer" };
        boxLayer.BindLutContext(lutContext);
        AddChild(boxLayer);

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "ConfirmIndexedTextLayer",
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

    public void BindResources(PalUiSpriteSheet? uiSpriteSheet, PalLutPaletteController? externalPalette = null)
    {
        uiSheet = uiSpriteSheet;
        if (externalPalette is not null)
            lutContext.BindExternalPalette(externalPalette);
    }

    public void UpdateBlinkClock(uint nowMs)
    {
        lutContext.SetSelectedBlinkSlot(SelectedBlinkClock.ComputeSlot(nowMs));
    }

    /// <summary>Presents or updates the side-by-side 44..46 confirm boxes. Validates glyphs when a prepared
    /// dialogue font is supplied and routes all drawing through RG8 + shared 256x1 LUT.</summary>
    public void Present(
        bool selectionIsYes,
        string noLabel,
        string yesLabel,
        PalDialogueFont? font,
        Color[]? palette,
        PalUiSpriteSheet? uiSpriteSheet = null,
        uint nowMs = 0)
    {
        ArgumentNullException.ThrowIfNull(noLabel);
        ArgumentNullException.ThrowIfNull(yesLabel);

        this.font = font;
        if (uiSpriteSheet is not null)
            uiSheet = uiSpriteSheet;
        if (lutContext.UsesLocalFallbackLut && palette is { Length: 256 })
            lutContext.SetFallbackPalette(palette);
        lutContext.SetSelectedBlinkSlot(SelectedBlinkClock.ComputeSlot(nowMs));

        SelectionIsYes = selectionIsYes;
        NoLabel = noLabel;
        YesLabel = yesLabel;

        if (this.font is not null)
            PalMenuView.ValidateTexts(this.font, [noLabel, yesLabel]);

        boxPlans.Clear();
        if (uiSheet is not null)
        {
            boxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(uiSheet, new Vector2I(NoBoxX, BoxY), BoxMidTiles, PalUiBoxDrawer.DefaultShadowOffset));
            boxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(uiSheet, new Vector2I(YesBoxX, BoxY), BoxMidTiles, PalUiBoxDrawer.DefaultShadowOffset));
            boxLayer.SetPlans(boxPlans);
        }
        else
        {
            boxLayer.Clear();
        }

        textBuffer.Clear();
        if (this.font is not null)
        {
            if (SelectionIsYes)
            {
                textBuffer.DrawText(this.font, NoLabel, NoBoxX + TextOffsetX, BoxY + TextOffsetY, NormalTextPaletteIndex);
                textBuffer.DrawSelectedText(this.font, YesLabel, YesBoxX + TextOffsetX, BoxY + TextOffsetY);
            }
            else
            {
                textBuffer.DrawSelectedText(this.font, NoLabel, NoBoxX + TextOffsetX, BoxY + TextOffsetY);
                textBuffer.DrawText(this.font, YesLabel, YesBoxX + TextOffsetX, BoxY + TextOffsetY, NormalTextPaletteIndex);
            }
        }
        textBuffer.Commit();

        isActive = true;
        Visible = true;
    }

    /// <summary>Hides the confirm box immediately when the 0x000A prompt is confirmed or cancelled.</summary>
    public void HideDialog()
    {
        isActive = false;
        Visible = false;
        boxPlans.Clear();
        boxLayer.Clear();
        textBuffer.Clear();
        textBuffer.Commit();
    }

    internal static MenuWindowColors ResolveWindowColors(Color[]? palette)
    {
        if (palette is not { Length: 256 })
            return MenuWindowTheme.Resolve([]);
        Span<UiRgba> rgba = stackalloc UiRgba[256];
        for (int i = 0; i < 256; i++)
            rgba[i] = new UiRgba(palette[i].R, palette[i].G, palette[i].B, palette[i].A);
        return MenuWindowTheme.Resolve(rgba);
    }

    internal static Color ToColor(UiRgba rgba) => new(rgba.R, rgba.G, rgba.B, rgba.A);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            textBuffer.Dispose();
            if (ownsLutContext)
                lutContext.Dispose();
        }
        base.Dispose(disposing);
    }
}
