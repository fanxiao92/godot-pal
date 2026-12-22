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
/// Minimal Android exploration touch HUD on the native 320x200 pixel layer (#664):
/// - Bottom-left semi-floating 4-way virtual joystick (110x95 zone, 22px outer ring, 8px knob, 6px deadzone)
/// - Top-right persistent "菜单" button (leaving x=303..318 clear for #668 settings gear)
/// - Bottom-right dynamic semantic interact button ("对话"/"开启"/"调查") + overhead target pixel bubble,
///   shown ONLY when approaching a TriggerMode 1..3 searchable event object
/// - Multi-touch concurrent per-finger tracking, explicit emulated-mouse ignore, strict bitmap font (ADR-0015).
/// </summary>
public sealed partial class PalMobileExplorationHud : Node2D
{
    public const int HudZIndex = 220;
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte HighlightTextPaletteIndex = 0x2D;

    /// <summary>Top-right persistent "菜单" button rect; reserves x=303..318 for #668's settings gear.</summary>
    public static readonly Rect2 DefaultMenuButtonRect = new(262f, 2f, 38f, 18f);

    /// <summary>Bottom-right dynamic semantic interact button rect (hidden during normal walking).</summary>
    public static readonly Rect2 DefaultInteractButtonRect = new(262f, 166f, 48f, 22f);

    private const int BubbleWidth = 18;
    private const int BubbleHeight = 16;

    private static readonly Color PanelFillColor = new(0.06f, 0.08f, 0.14f, 0.62f);
    private static readonly Color PanelActiveFillColor = new(0.16f, 0.13f, 0.05f, 0.78f);
    private static readonly Color BorderNormalColor = new(0.86f, 0.90f, 0.96f, 0.85f);
    private static readonly Color BorderActiveColor = new(1.0f, 0.84f, 0.24f, 1.0f);
    private static readonly Color RingFillColor = new(0.06f, 0.08f, 0.14f, 0.42f);
    private static readonly Color KnobFillColor = new(0.76f, 0.82f, 0.92f, 0.78f);
    private static readonly Color KnobActiveFillColor = new(1.0f, 0.86f, 0.30f, 0.92f);

    private readonly LogicalInputState logicalInput;
    private readonly TouchJoystickController joystick = new();
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;

    private PalDialogueFont? font;
    private MobileSettings mobileSettings = MobileSettings.Default;
    private bool isExplorationActive;
    private SearchTargetCandidate? activeSearchTarget;
    private Rect2? overheadBubbleRect;
    private int? menuButtonFinger;
    private int? interactButtonFinger;
    private bool textDirty = true;
    private bool disposed;

    public TouchJoystickController Joystick => joystick;
    public Rect2 MenuButtonRect => DefaultMenuButtonRect;
    public Rect2 InteractButtonRect => DefaultInteractButtonRect;
    public Rect2? OverheadBubbleRect => overheadBubbleRect;
    public SearchTargetCandidate? ActiveSearchTarget => activeSearchTarget;
    public bool IsHudActive => Visible && isExplorationActive && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden;
    public bool IsInteractPromptVisible => IsHudActive && activeSearchTarget is not null;
    public string? ActiveInteractLabel => activeSearchTarget is { } target ? LabelFor(target.InteractKind) : null;
    public bool IsMenuButtonPressed => menuButtonFinger.HasValue;
    public bool IsInteractButtonPressed => interactButtonFinger.HasValue;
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

    public static string LabelFor(ExplorationInteractKind kind) => kind switch
    {
        ExplorationInteractKind.Talk => "对话",
        ExplorationInteractKind.Open => "开启",
        _ => "调查",
    };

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

        bool shouldBeVisible = isExplorationActive && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden;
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

        bool shouldBeVisible = explorationActive && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden;
        if (!shouldBeVisible)
        {
            if (wasActive || Visible || joystick.IsActive || menuButtonFinger.HasValue || interactButtonFinger.HasValue)
                ReleaseAllOwnedTouchSlots();

            activeSearchTarget = null;
            overheadBubbleRect = null;
            Visible = false;
            return;
        }

        SearchTargetCandidate? nextTarget = searchTarget;
        Rect2? nextBubble = nextTarget is { } target
            ? ComputeOverheadBubbleRect(target, cameraX, cameraY)
            : null;

        if (nextTarget is null && interactButtonFinger is int interactFinger)
        {
            logicalInput.ReleaseTouchSlot(interactFinger);
            interactButtonFinger = null;
            textDirty = true;
        }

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

    /// <summary>Processes native touch events for the exploration HUD. Explicitly ignores emulated
    /// mouse events (<see cref="TouchInputGuard.IsEmulatedMouse"/>) to prevent double triggers.</summary>
    public bool HandleInput(InputEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (TouchInputGuard.IsEmulatedMouse(@event))
            return false;

        if (!IsHudActive)
            return false;

        if (@event is InputEventScreenTouch touch)
            return HandleScreenTouch(touch);

        if (@event is InputEventScreenDrag drag)
            return HandleScreenDrag(drag);

        return false;
    }

    public void ReleaseAllOwnedTouchSlots()
    {
        bool hadState = joystick.IsActive || menuButtonFinger.HasValue || interactButtonFinger.HasValue;
        joystick.Reset(logicalInput);

        if (menuButtonFinger is int menuFinger)
        {
            logicalInput.ReleaseTouchSlot(menuFinger);
            menuButtonFinger = null;
        }

        if (interactButtonFinger is int interactFinger)
        {
            logicalInput.ReleaseTouchSlot(interactFinger);
            interactButtonFinger = null;
        }

        if (hadState)
        {
            textDirty = true;
            QueueRedraw();
        }
    }

    private bool HandleScreenTouch(InputEventScreenTouch touch)
    {
        int finger = touch.Index;

        if (touch.Canceled)
        {
            bool released = false;
            if (joystick.HandleTouchCanceled(finger, logicalInput))
                released = true;
            if (menuButtonFinger == finger)
            {
                logicalInput.ReleaseTouchSlot(finger);
                menuButtonFinger = null;
                textDirty = true;
                released = true;
            }
            if (interactButtonFinger == finger)
            {
                logicalInput.ReleaseTouchSlot(finger);
                interactButtonFinger = null;
                textDirty = true;
                released = true;
            }
            if (released)
            {
                RebuildTextBufferIfDirty();
                QueueRedraw();
            }
            return released;
        }

        if (touch.Pressed)
        {
            Vector2 pos = touch.Position;

            if (!menuButtonFinger.HasValue && DefaultMenuButtonRect.HasPoint(pos))
            {
                menuButtonFinger = finger;
                TouchInputGuard.TryVibrateTap(mobileSettings.HapticsEnabled);
                logicalInput.Press(LogicalInputSlot.Touch(finger), LogicalKey.Cancel);
                textDirty = true;
                RebuildTextBufferIfDirty();
                QueueRedraw();
                return true;
            }

            if (activeSearchTarget is not null && !interactButtonFinger.HasValue &&
                (DefaultInteractButtonRect.HasPoint(pos) || (overheadBubbleRect is { } bubble && bubble.HasPoint(pos))))
            {
                interactButtonFinger = finger;
                TouchInputGuard.TryVibrateTap(mobileSettings.HapticsEnabled);
                logicalInput.Press(LogicalInputSlot.Touch(finger), LogicalKey.Confirm);
                textDirty = true;
                RebuildTextBufferIfDirty();
                QueueRedraw();
                return true;
            }

            if (joystick.HandleTouchDown(finger, pos.X, pos.Y, logicalInput))
            {
                QueueRedraw();
                return true;
            }

            return false;
        }

        // Finger released
        bool handled = false;
        if (joystick.HandleTouchUp(finger, logicalInput))
            handled = true;

        if (menuButtonFinger == finger)
        {
            logicalInput.ReleaseTouchSlot(finger);
            menuButtonFinger = null;
            textDirty = true;
            handled = true;
        }

        if (interactButtonFinger == finger)
        {
            logicalInput.ReleaseTouchSlot(finger);
            interactButtonFinger = null;
            textDirty = true;
            handled = true;
        }

        if (handled)
        {
            RebuildTextBufferIfDirty();
            QueueRedraw();
        }
        return handled;
    }

    private bool HandleScreenDrag(InputEventScreenDrag drag)
    {
        if (joystick.HandleTouchDrag(drag.Index, drag.Position.X, drag.Position.Y, logicalInput))
        {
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

        if (!Visible || font is null)
        {
            textBuffer.Commit();
            return;
        }

        // Top-right "菜单" label (32px wide for 2 CJK glyphs centered in 38x18 box)
        byte menuColor = menuButtonFinger.HasValue ? HighlightTextPaletteIndex : NormalTextPaletteIndex;
        DrawCenteredText(DefaultMenuButtonRect, "菜单", menuColor);

        if (activeSearchTarget is { } target)
        {
            byte interactColor = interactButtonFinger.HasValue ? HighlightTextPaletteIndex : NormalTextPaletteIndex;
            DrawCenteredText(DefaultInteractButtonRect, LabelFor(target.InteractKind), interactColor);

            if (overheadBubbleRect is { } bubble)
                DrawCenteredText(bubble, "!", interactColor);
        }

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
        if (!Visible)
            return;

        // 1. Bottom-left semi-floating virtual joystick
        var center = new Vector2(MathF.Round(joystick.CenterX), MathF.Round(joystick.CenterY));
        var knob = new Vector2(MathF.Round(joystick.KnobX), MathF.Round(joystick.KnobY));
        bool joyActive = joystick.IsActive;

        DrawCircle(center, TouchJoystickController.OuterRadius, RingFillColor);
        DrawArc(center, TouchJoystickController.OuterRadius, 0f, Mathf.Tau, 24,
            joyActive ? BorderActiveColor : BorderNormalColor, 1f, antialiased: false);

        DrawCircle(knob, TouchJoystickController.KnobRadius, joyActive ? KnobActiveFillColor : KnobFillColor);
        DrawArc(knob, TouchJoystickController.KnobRadius, 0f, Mathf.Tau, 16,
            joyActive ? BorderActiveColor : BorderNormalColor, 1f, antialiased: false);

        // 2. Top-right persistent "菜单" button
        DrawPixelBox(DefaultMenuButtonRect, menuButtonFinger.HasValue);

        // 3. Dynamic semantic interact button & overhead pixel bubble (only when TriggerMode 1..3 target in range)
        if (activeSearchTarget is not null)
        {
            DrawPixelBox(DefaultInteractButtonRect, interactButtonFinger.HasValue);
            if (overheadBubbleRect is { } bubble)
            {
                DrawPixelBox(bubble, interactButtonFinger.HasValue);
                // Small pixel pointer triangle under the bubble
                float tipX = MathF.Round(bubble.Position.X + bubble.Size.X * 0.5f);
                float tipY = bubble.Position.Y + bubble.Size.Y;
                Color pointerColor = interactButtonFinger.HasValue ? BorderActiveColor : BorderNormalColor;
                DrawRect(new Rect2(tipX - 2f, tipY, 4f, 1f), pointerColor);
                DrawRect(new Rect2(tipX - 1f, tipY + 1f, 2f, 1f), pointerColor);
            }
        }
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
