using System;
using System.IO;
using Godot;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Settings;
using Pal.Game.Mobile;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.UI;

/// <summary>
/// Android exploration in-canvas overhead target indicator on the native 320x200 pixel layer (#664;
/// joystick migrated to <see cref="PalMobileOuterJoystickHud"/> in #708, menu &amp; interact buttons migrated
/// to pure-graphic HD icons in <see cref="PalMobileOuterHud"/> in #709):
/// - Renders ONLY the overhead target pixel bubble ("!") above a nearby TriggerMode 1..3 searchable event object
/// - Zero in-canvas "菜单" or "对话"/"开启"/"调查" text-block buttons
/// - Multi-touch per-finger tracking, explicit emulated-mouse ignore, strict bitmap font (ADR-0015).
/// </summary>
public sealed partial class PalMobileExplorationHud : Node2D
{
    public const int HudZIndex = 220;
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte HighlightTextPaletteIndex = 0x2D;

    private const int BubbleWidth = 18;
    private const int BubbleHeight = 16;

    private static readonly Color PanelFillColor = new(0.06f, 0.08f, 0.14f, 0.62f);
    private static readonly Color PanelActiveFillColor = new(0.16f, 0.13f, 0.05f, 0.78f);
    private static readonly Color BorderNormalColor = new(0.86f, 0.90f, 0.96f, 0.85f);
    private static readonly Color BorderActiveColor = new(1.0f, 0.84f, 0.24f, 1.0f);

    private readonly LogicalInputState logicalInput;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;

    private PalDialogueFont? font;
    private MobileSettings mobileSettings = MobileSettings.Default;
    private bool isExplorationActive;
    private SearchTargetCandidate? activeSearchTarget;
    private Rect2? overheadBubbleRect;
    private int? overheadBubbleFinger;
    private bool textDirty = true;
    private bool disposed;

    public Rect2? OverheadBubbleRect => overheadBubbleRect;
    public SearchTargetCandidate? ActiveSearchTarget => activeSearchTarget;
    public bool IsHudActive => isExplorationActive && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden;
    public bool IsInteractPromptVisible => IsHudActive && activeSearchTarget is not null;
    public ExplorationInteractKind? ActiveInteractKind => activeSearchTarget?.InteractKind;
    public bool IsOverheadBubblePressed => overheadBubbleFinger.HasValue;
    public float AppliedOpacity => Modulate.A;
    public PalIndexedTextBuffer TextBuffer => textBuffer;

    public PalMobileExplorationHud(LogicalInputState logicalInput, PalUiLutContext sharedLutContext, PalDialogueFont? font)
    {
        ArgumentNullException.ThrowIfNull(logicalInput);
        ArgumentNullException.ThrowIfNull(sharedLutContext);

        Name = "PalMobileExplorationHud";
        ZIndex = HudZIndex;
        TextureFilter = TextureFilterEnum.Nearest;
        Visible = false;

        this.logicalInput = logicalInput;
        this.font = font;

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "MobileExplorationHudText",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Texture = textBuffer.Texture,
            Material = sharedLutContext.SharedTextMaterial,
        };
        AddChild(textRect);
    }

    public void BindFont(PalDialogueFont? dialogueFont)
    {
        if (ReferenceEquals(font, dialogueFont))
            return;
        font = dialogueFont;
        textDirty = true;
    }

    public void ApplySettings(MobileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        mobileSettings = settings.Normalize();
        float alpha = mobileSettings.TouchHudOpacity / 100f;
        Modulate = new Color(1f, 1f, 1f, alpha);

        bool shouldBeVisible = isExplorationActive
            && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden
            && activeSearchTarget is not null;
        if (!shouldBeVisible)
            ReleaseAllOwnedTouchSlots();

        if (Visible != shouldBeVisible)
        {
            Visible = shouldBeVisible;
            textDirty = true;
        }

        if (Visible)
        {
            RebuildTextBufferIfDirty();
            QueueRedraw();
        }
    }

    public void SyncState(bool explorationActive, SearchTargetCandidate? searchTarget, int cameraX, int cameraY)
    {
        bool wasActive = isExplorationActive;
        isExplorationActive = explorationActive;

        bool allowBubble = explorationActive && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden;
        if (!allowBubble || searchTarget is null)
        {
            if (wasActive || Visible || overheadBubbleFinger.HasValue)
                ReleaseAllOwnedTouchSlots();

            activeSearchTarget = null;
            overheadBubbleRect = null;
            if (Visible)
            {
                Visible = false;
                textDirty = true;
                RebuildTextBufferIfDirty();
            }
            return;
        }

        SearchTargetCandidate nextTarget = searchTarget;
        Rect2 nextBubble = ComputeOverheadBubbleRect(nextTarget, cameraX, cameraY);

        bool targetChanged = !Equals(activeSearchTarget, nextTarget) || overheadBubbleRect != nextBubble;
        activeSearchTarget = nextTarget;
        overheadBubbleRect = nextBubble;

        if (!Visible || targetChanged)
        {
            Visible = true;
            textDirty = true;
        }

        RebuildTextBufferIfDirty();
        QueueRedraw();
    }

    /// <summary>Processes native touch events for the overhead target bubble. Explicitly ignores emulated
    /// mouse events (<see cref="TouchInputGuard.IsEmulatedMouse"/>) to prevent double triggers.</summary>
    public bool HandleInput(InputEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (TouchInputGuard.IsEmulatedMouse(@event))
            return false;

        if (!Visible || !IsInteractPromptVisible)
            return false;

        if (@event is InputEventScreenTouch touch)
            return HandleScreenTouch(touch);

        return false;
    }

    public void ReleaseAllOwnedTouchSlots()
    {
        if (overheadBubbleFinger is int finger)
        {
            logicalInput.ReleaseTouchSlot(finger);
            overheadBubbleFinger = null;
            textDirty = true;
            QueueRedraw();
        }
    }

    private bool HandleScreenTouch(InputEventScreenTouch touch)
    {
        int finger = touch.Index;

        if (touch.Canceled)
        {
            if (overheadBubbleFinger == finger)
            {
                logicalInput.ReleaseTouchSlot(finger);
                overheadBubbleFinger = null;
                textDirty = true;
                RebuildTextBufferIfDirty();
                QueueRedraw();
                return true;
            }
            return false;
        }

        if (touch.Pressed)
        {
            if (activeSearchTarget is not null
                && !overheadBubbleFinger.HasValue
                && overheadBubbleRect is { } bubble
                && bubble.HasPoint(touch.Position))
            {
                overheadBubbleFinger = finger;
                TouchInputGuard.TryVibrateTap(mobileSettings.HapticsEnabled);
                logicalInput.Press(LogicalInputSlot.Touch(finger), LogicalKey.Confirm);
                textDirty = true;
                RebuildTextBufferIfDirty();
                QueueRedraw();
                return true;
            }
            return false;
        }

        if (overheadBubbleFinger == finger)
        {
            logicalInput.ReleaseTouchSlot(finger);
            overheadBubbleFinger = null;
            textDirty = true;
            RebuildTextBufferIfDirty();
            QueueRedraw();
            return true;
        }

        return false;
    }

    private static Rect2 ComputeOverheadBubbleRect(SearchTargetCandidate target, int cameraX, int cameraY)
    {
        int screenX = target.WorldX - cameraX - BubbleWidth / 2;
        int screenY = target.WorldY - cameraY + target.Layer * 8 - target.SpriteHeight - BubbleHeight - 4;
        int clampedX = Math.Clamp(screenX, 4, PalOffscreenCompositor.LogicalWidth - BubbleWidth - 4);
        int clampedY = Math.Clamp(screenY, 22, PalOffscreenCompositor.LogicalHeight - BubbleHeight - 8);
        return new Rect2(clampedX, clampedY, BubbleWidth, BubbleHeight);
    }

    private void RebuildTextBufferIfDirty()
    {
        if (!textDirty || disposed)
            return;

        textDirty = false;
        textBuffer.Clear();

        if (!Visible || font is null || activeSearchTarget is null || overheadBubbleRect is not { } bubble)
        {
            textBuffer.Commit();
            return;
        }

        byte interactColor = overheadBubbleFinger.HasValue ? HighlightTextPaletteIndex : NormalTextPaletteIndex;
        DrawCenteredText(bubble, "!", interactColor);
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
        if (!Visible || activeSearchTarget is null || overheadBubbleRect is not { } bubble)
            return;

        DrawPixelBox(bubble, overheadBubbleFinger.HasValue);
        float tipX = MathF.Round(bubble.Position.X + bubble.Size.X * 0.5f);
        float tipY = bubble.Position.Y + bubble.Size.Y;
        Color pointerColor = overheadBubbleFinger.HasValue ? BorderActiveColor : BorderNormalColor;
        DrawRect(new Rect2(tipX - 2f, tipY, 4f, 1f), pointerColor);
        DrawRect(new Rect2(tipX - 1f, tipY + 1f, 2f, 1f), pointerColor);
    }

    private void DrawPixelBox(Rect2 rect, bool active)
    {
        DrawRect(rect, active ? PanelActiveFillColor : PanelFillColor, filled: true);
        DrawRect(rect, active ? BorderActiveColor : BorderNormalColor, filled: false, width: 1f);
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
