using System;
using System.Text;
using Godot;
using Pal.Game.Resources;

namespace Pal.Game.UI;

/// <summary>M10-A5 (#333) visible 98-style 0x000A confirm dialog (uigame.c PAL_ConfirmMenu).
/// Renders the two-row No/Yes box with selection highlight over the active scene and dialogue;
/// input and state remain owned by Main / TriggerScriptSession.</summary>
public sealed partial class PalConfirmDialogView : Node2D
{
    private static readonly Color FallbackBackground = new(0.08f, 0.08f, 0.16f, 0.94f);
    private static readonly Color FallbackBorder = new(0.95f, 0.95f, 0.92f, 1f);
    private static readonly Color FallbackHighlight = new(1.0f, 0.85f, 0.2f, 1f);

    private bool isActive;
    private PalDialogueFont? font;
    private Color[]? palette;

    /// <summary>True while the confirm box is actively presented and visible.</summary>
    public bool IsShown => Visible && isActive;
    /// <summary>Currently highlighted choice (true = Yes, false = No).</summary>
    public bool SelectionIsYes { get; private set; } = true;
    /// <summary>Localized label rendered on the No row (index 0).</summary>
    public string NoLabel { get; private set; } = "";
    /// <summary>Localized label rendered on the Yes row (index 1).</summary>
    public string YesLabel { get; private set; } = "";

    public PalConfirmDialogView()
    {
        ZIndex = 210;
        Visible = false;
    }

    /// <summary>Presents or updates the 98-style confirm box. Validates glyphs when a prepared
    /// dialogue font and 256-color palette are supplied.</summary>
    public void Present(
        bool selectionIsYes,
        string noLabel,
        string yesLabel,
        PalDialogueFont? font,
        Color[]? palette)
    {
        ArgumentNullException.ThrowIfNull(noLabel);
        ArgumentNullException.ThrowIfNull(yesLabel);

        this.font = font;
        this.palette = palette is { Length: 256 } ? (Color[])palette.Clone() : null;
        SelectionIsYes = selectionIsYes;
        NoLabel = noLabel;
        YesLabel = yesLabel;

        if (this.font is not null && this.palette is not null)
            PalMenuView.ValidateTexts(this.font, [noLabel, yesLabel]);

        isActive = true;
        Visible = true;
        QueueRedraw();
    }

    /// <summary>Hides the confirm box immediately when the 0x000A prompt is confirmed or cancelled.</summary>
    public void HideDialog()
    {
        isActive = false;
        Visible = false;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!isActive || !Visible) return;

        Color bg = palette is not null ? palette[0] : FallbackBackground;
        Color border = palette is not null ? palette[0x4F] : FallbackBorder;
        Color highlight = palette is not null ? palette[5] : FallbackHighlight;

        // uigame.c PAL_ConfirmMenu: centered two-row No/Yes box in 320x200 virtual space
        DrawRect(new Rect2(112, 96, 96, 40), bg, filled: true);
        DrawRect(new Rect2(112, 96, 96, 40), border, filled: false, width: 1);

        int selectedRow = SelectionIsYes ? 1 : 0;
        DrawRect(new Rect2(116, 106 + selectedRow * 18, 6, 6), highlight);

        if (font is not null && palette is not null)
        {
            DrawBitmapText(NoLabel, 126, 100, SelectionIsYes ? 0x4F : 5);
            DrawBitmapText(YesLabel, 126, 118, SelectionIsYes ? 5 : 0x4F);
        }
    }

    private void DrawBitmapText(string text, int x, int y, int colorIndex)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            PalDialogueGlyph glyph = font!.GetGlyph(rune.Value);
            for (int row = 0; row < glyph.Height; row++)
            for (int column = 0; column < glyph.Width; column++)
            {
                if (!glyph.IsSet(column, row)) continue;
                DrawRect(new Rect2(x + column + 1, y + row, 1, 1), palette![0]);
                DrawRect(new Rect2(x + column, y + row + 1, 1, 1), palette[0]);
                DrawRect(new Rect2(x + column + 1, y + row + 1, 1, 1), palette[0]);
                DrawRect(new Rect2(x + column, y + row, 1, 1), palette[colorIndex]);
            }
            x += glyph.Width;
        }
    }
}
