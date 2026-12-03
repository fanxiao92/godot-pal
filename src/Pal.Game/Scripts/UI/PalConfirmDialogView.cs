using System;
using System.Text;
using Godot;
using Pal.Core.Menu;
using Pal.Game.Resources;

namespace Pal.Game.UI;

/// <summary>M10-A5 (#333) visible 98-style 0x000A confirm dialog (uigame.c PAL_ConfirmMenu).
/// Renders the two-row No/Yes box with selection highlight over the active scene and dialogue;
/// input and state remain owned by Main / TriggerScriptSession.</summary>
public sealed partial class PalConfirmDialogView : Node2D
{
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

        if (this.font is not null)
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

        MenuWindowColors colors = ResolveWindowColors(palette);
        UiRect confirm = MenuWindowTheme.ConfirmPanel;
        var box = new Rect2(confirm.X, confirm.Y, confirm.Width, confirm.Height);

        // uigame.c PAL_ConfirmMenu: centered two-row No/Yes box in 320x200 virtual space
        DrawRect(box, ToColor(colors.PanelBackground), filled: true);
        DrawRect(box, ToColor(colors.Border), filled: false, width: 1);

        int selectedRow = SelectionIsYes ? 1 : 0;
        int selectedRowY = confirm.Y + 5 + selectedRow * MenuWindowTheme.RowHeight;
        DrawRect(new Rect2(confirm.X + 3, selectedRowY - 1, confirm.Width - 6, 16), ToColor(colors.SelectedRowFill), filled: true);
        DrawRect(new Rect2(confirm.X + 5, selectedRowY + 5, 6, 6), ToColor(colors.SelectedCursor), filled: true);

        if (font is not null)
        {
            Color normalText = ToColor(colors.NormalText);
            Color selectedText = ToColor(colors.SelectedText);
            Color shadow = ToColor(colors.TextShadow);
            DrawBitmapText(NoLabel, confirm.X + 14, confirm.Y + 5, SelectionIsYes ? normalText : selectedText, shadow);
            DrawBitmapText(YesLabel, confirm.X + 14, confirm.Y + 23, SelectionIsYes ? selectedText : normalText, shadow);
        }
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

    private void DrawBitmapText(string text, int x, int y, Color textColor, Color shadowColor)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            PalDialogueGlyph glyph = font!.GetGlyph(rune.Value);
            for (int row = 0; row < glyph.Height; row++)
            for (int column = 0; column < glyph.Width; column++)
            {
                if (!glyph.IsSet(column, row)) continue;
                DrawRect(new Rect2(x + column + 1, y + row, 1, 1), shadowColor);
                DrawRect(new Rect2(x + column, y + row + 1, 1, 1), shadowColor);
                DrawRect(new Rect2(x + column + 1, y + row + 1, 1, 1), shadowColor);
                DrawRect(new Rect2(x + column, y + row, 1, 1), textColor);
            }
            x += glyph.Width;
        }
    }
}
