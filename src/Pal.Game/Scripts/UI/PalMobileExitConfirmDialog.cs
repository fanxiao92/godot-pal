using System;
using System.IO;
using Godot;
using Pal.Core.Input;
using Pal.Game.Mobile;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.UI;

/// <summary>
/// Android system back-gesture exit confirmation modal on the native 320x200 pixel layer (#669):
/// - Topmost ZIndex = 250 (strictly above PalMobileSettingsPanel = 240 and HUD = 220)
/// - Centered pixel-art prompt "是否退出游戏？" with side-by-side "是" / "否" buttons
/// - Strict ADR-0015 bitmap font rendering (zero system fonts) and explicit emulated-mouse ignore.
/// </summary>
public sealed partial class PalMobileExitConfirmDialog : Node2D
{
    public const int DialogZIndex = 250;
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte HighlightTextPaletteIndex = 0x2D;

    /// <summary>Centered confirmation modal frame on the 320x200 logical canvas.</summary>
    public static readonly Rect2 DefaultDialogRect = new(64f, 62f, 192f, 76f);

    /// <summary>Left "是" confirm exit button hit area.</summary>
    public static readonly Rect2 DefaultYesButtonRect = new(82f, 102f, 68f, 24f);

    /// <summary>Right "否" cancel exit button hit area.</summary>
    public static readonly Rect2 DefaultNoButtonRect = new(170f, 102f, 68f, 24f);

    private static readonly Color BackdropColor = new(0.0f, 0.0f, 0.0f, 0.62f);
    private static readonly Color DialogFillColor = new(0.07f, 0.09f, 0.16f, 0.96f);
    private static readonly Color DialogBorderColor = new(0.92f, 0.95f, 1.0f, 0.98f);
    private static readonly Color DividerColor = new(0.45f, 0.52f, 0.64f, 0.75f);
    private static readonly Color YesFillColor = new(0.28f, 0.10f, 0.10f, 0.94f);
    private static readonly Color YesBorderColor = new(1.0f, 0.56f, 0.48f, 0.96f);
    private static readonly Color NoFillColor = new(0.11f, 0.15f, 0.25f, 0.94f);
    private static readonly Color NoBorderColor = new(0.76f, 0.84f, 0.96f, 0.95f);

    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;

    private PalDialogueFont? font;
    private Rect2 screenBackdropRect = new(0f, 0f, PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
    private Rect2 modalViewportRect = new(0f, 0f, PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
    private bool isOpen;
    private bool hapticsEnabled = true;
    private bool textDirty = true;
    private bool disposed;

    public Rect2 ScreenBackdropRect => screenBackdropRect;
    public Rect2 ModalViewportRect => modalViewportRect;
    public Rect2 DialogRect => DefaultDialogRect;
    public Rect2 YesButtonRect => DefaultYesButtonRect;
    public Rect2 NoButtonRect => DefaultNoButtonRect;
    public bool IsOpen => isOpen;
    public string PromptText => "是否退出游戏？";
    public string YesLabel => "是";
    public string NoLabel => "否";
    public PalIndexedTextBuffer TextBuffer => textBuffer;

    public event Action? YesRequested;
    public event Action? NoRequested;

    public PalMobileExitConfirmDialog(PalUiLutContext sharedLutContext, PalDialogueFont? font)
    {
        ArgumentNullException.ThrowIfNull(sharedLutContext);

        Name = "PalMobileExitConfirmDialog";
        ZIndex = DialogZIndex;
        TextureFilter = TextureFilterEnum.Nearest;
        Visible = false;

        this.font = font;

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "MobileExitConfirmText",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Texture = textBuffer.Texture,
            Material = sharedLutContext.SharedTextMaterial,
        };
        AddChild(textRect);
    }

    public void ApplyViewportLayout(MobileViewportLayoutResult layout)
    {
        screenBackdropRect = new Rect2(0f, 0f, layout.ScreenWidth, layout.ScreenHeight);
        modalViewportRect = new Rect2(layout.GameRect.X, layout.GameRect.Y, layout.GameRect.Width, layout.GameRect.Height);
        textRect.Position = modalViewportRect.Position;
        textRect.Size = modalViewportRect.Size;
        QueueRedraw();
    }

    public void BindFont(PalDialogueFont? dialogueFont)
    {
        if (ReferenceEquals(font, dialogueFont))
            return;
        font = dialogueFont;
        textDirty = true;
        RebuildTextBufferIfDirty();
    }

    public void SetHapticsEnabled(bool enabled)
    {
        hapticsEnabled = enabled;
    }

    public void SetOpen(bool open)
    {
        if (isOpen == open)
            return;
        isOpen = open;
        Visible = open;
        textDirty = true;
        RebuildTextBufferIfDirty();
        QueueRedraw();
    }

    /// <summary>Handles native touch events while open. Explicitly ignores emulated mouse events
    /// (<see cref="TouchInputGuard.IsEmulatedMouse"/>) and consumes all touch/drag input so nothing leaks underneath.</summary>
    public bool HandleInput(InputEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (TouchInputGuard.IsEmulatedMouse(@event))
            return false;

        if (!isOpen)
            return false;

        if (@event is not InputEventScreenTouch and not InputEventScreenDrag)
            return false;

        if (@event is InputEventScreenTouch { Pressed: true, Canceled: false } touch)
        {
            if (DefaultYesButtonRect.HasPoint(touch.Position))
            {
                TriggerHapticsIfEnabled();
                YesRequested?.Invoke();
            }
            else if (DefaultNoButtonRect.HasPoint(touch.Position))
            {
                TriggerHapticsIfEnabled();
                NoRequested?.Invoke();
            }
        }

        return true;
    }

    private void TriggerHapticsIfEnabled() =>
        TouchInputGuard.TryVibrateTap(hapticsEnabled);

    private void RebuildTextBufferIfDirty()
    {
        if (!textDirty || disposed)
            return;

        textDirty = false;
        textBuffer.Clear();

        if (!isOpen || font is null)
        {
            textBuffer.Commit();
            return;
        }

        var promptRect = new Rect2(DefaultDialogRect.Position.X, DefaultDialogRect.Position.Y + 6f, DefaultDialogRect.Size.X, 24f);
        DrawCenteredText(promptRect, PromptText, HighlightTextPaletteIndex);
        DrawCenteredText(DefaultYesButtonRect, YesLabel, HighlightTextPaletteIndex);
        DrawCenteredText(DefaultNoButtonRect, NoLabel, NormalTextPaletteIndex);

        textBuffer.Commit();
    }

    private void DrawCenteredText(Rect2 rect, string text, byte colorIndex)
    {
        if (font is null || string.IsNullOrEmpty(text))
            return;

        int textWidth = MeasureTextWidth(font, text);
        int x = (int)MathF.Floor(rect.Position.X + (rect.Size.X - textWidth) * 0.5f);
        int y = (int)MathF.Floor(rect.Position.Y + (rect.Size.Y - font.LineHeight) * 0.5f);
        textBuffer.DrawText(font, text, x, y, colorIndex, withShadow: true);
    }

    private static int MeasureTextWidth(PalDialogueFont dialogueFont, string text)
    {
        int width = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            try { width += dialogueFont.GetGlyph(rune.Value).Width; }
            catch (InvalidDataException error) { throw new InvalidDataException($"{dialogueFont.ResourcePath}: {error.Message}", error); }
        }
        return width;
    }

    public override void _Draw()
    {
        if (!Visible || !isOpen)
            return;

        // 1. Full-screen dim backdrop (uncropped across pillarbox/letterbox)
        DrawRect(screenBackdropRect, BackdropColor, filled: true);

        float scaleX = modalViewportRect.Size.X / PalOffscreenCompositor.LogicalWidth;
        float scaleY = modalViewportRect.Size.Y / PalOffscreenCompositor.LogicalHeight;
        DrawSetTransform(modalViewportRect.Position, 0f, new Vector2(scaleX, scaleY));

        // 2. Centered modal box + header divider
        DrawRect(DefaultDialogRect, DialogFillColor, filled: true);
        DrawRect(DefaultDialogRect, DialogBorderColor, filled: false, width: 1f);
        DrawLine(new Vector2(DefaultDialogRect.Position.X + 6f, DefaultDialogRect.Position.Y + 34f),
            new Vector2(DefaultDialogRect.End.X - 6f, DefaultDialogRect.Position.Y + 34f), DividerColor, width: 1f);

        // 3. "是" / "否" buttons
        DrawRect(DefaultYesButtonRect, YesFillColor, filled: true);
        DrawRect(DefaultYesButtonRect, YesBorderColor, filled: false, width: 1f);

        DrawRect(DefaultNoButtonRect, NoFillColor, filled: true);
        DrawRect(DefaultNoButtonRect, NoBorderColor, filled: false, width: 1f);

        DrawSetTransform(Vector2.Zero);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            textBuffer.Dispose();
        }
        base.Dispose(disposing);
    }
}
